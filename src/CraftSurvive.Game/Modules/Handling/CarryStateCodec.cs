using System.Buffers;
using System.Numerics;
using System.Text;
using CraftSurvive.Game.Modules.World;
using Rusty.Engine.Persistence;
using RustyWorlds.Actors;
using RustyWorlds.Handling;

namespace CraftSurvive.Game.Modules.Handling;

/// <summary>
/// Strict fail-closed binary codec for <see cref="CarryState"/> under <see cref="SaveManifest.WorldCarrying"/> (#13267),
/// preserving held, airborne, settling, and settled loose physical objects plus impact-deduplication state across reloads.
/// </summary>
internal sealed class CarryStateCodec(SaveIdentity identity) : IProductStateCodec<CarryState>
{
    internal const int RecordBytes = 1;

    private const int MaxPayloadBytes = 512 * 1024;
    private const int MaxCarryObjects = 4_096;
    private const int MaxStringBytes = 256;

    private const byte FlagHasCarrier = 1 << 0;
    private const byte FlagHasThrownBy = 1 << 1;
    private const byte FlagHasSupportId = 1 << 2;
    private const byte FlagReachedHold = 1 << 3;
    private const byte FlagThrowImpactReported = 1 << 4;
    private const byte FlagHasLiftedFrom = 1 << 5;
    private const byte FlagHasLastImpactTarget = 1 << 6;
    private const byte KnownFlagsMask = FlagHasCarrier | FlagHasThrownBy | FlagHasSupportId
        | FlagReachedHold | FlagThrowImpactReported | FlagHasLiftedFrom | FlagHasLastImpactTarget;

    internal static SaveBounds Bounds { get; } = new(MaximumRecords: MaxPayloadBytes, RecordBytes: 1);

    private static SaveKey Key => SaveManifest.WorldCarrying;

    public void Encode(in CarryState state, IBufferWriter<byte> destination)
    {
        ArgumentNullException.ThrowIfNull(destination);
        destination.Write(Encode(state));
    }

    internal byte[] Encode(CarryState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        Validate(state);

        CarriedObjectState[] sorted = [.. state.Objects.OrderBy(o => o.Id, StringComparer.Ordinal)];

        using MemoryStream payload = new();
        using (BinaryWriter w = new(payload, Encoding.UTF8, leaveOpen: true))
        {
            w.Write(state.NextImpactId);
            w.Write(sorted.Length);
            for (int i = 0; i < sorted.Length; i++)
            {
                CarriedObjectState obj = sorted[i];
                byte flags = 0;
                if (obj.Carrier.HasValue) flags |= FlagHasCarrier;
                if (obj.ThrownBy.HasValue) flags |= FlagHasThrownBy;
                if (obj.SupportId is not null) flags |= FlagHasSupportId;
                if (obj.ReachedHold) flags |= FlagReachedHold;
                if (obj.ThrowImpactReported) flags |= FlagThrowImpactReported;
                if (obj.LiftedFrom.HasValue) flags |= FlagHasLiftedFrom;
                if (obj.LastImpactTarget is not null) flags |= FlagHasLastImpactTarget;

                WriteString(w, obj.Id);
                w.Write((byte)obj.Phase);
                w.Write((byte)obj.OccupiedHands);
                w.Write(flags);
                WriteSpot(w, obj.Spot);
                WriteQuaternion(w, obj.Rotation);
                WriteVector3(w, obj.LinearVelocity);
                WriteVector3(w, obj.AngularVelocity);
                WriteSpot(w, obj.LastSafeSpot);
                w.Write(obj.ImpactCooldown);
                w.Write(obj.ThrowGrace);

                if (obj.Carrier is ActorId carrier) w.Write(carrier.Value);
                if (obj.ThrownBy is ActorId thrownBy) w.Write(thrownBy.Value);
                if (obj.SupportId is string supportId) WriteString(w, supportId);
                if (obj.LiftedFrom is Spot liftedFrom) WriteSpot(w, liftedFrom);
                if (obj.LastImpactTarget is string target) WriteString(w, target);
            }
        }

        byte[] body = payload.ToArray();
        byte[] bytes = SaveEnvelope.Allocate(Key, identity, Bounds, body.Length);
        body.CopyTo(bytes.AsSpan(SaveEnvelope.HeaderBytes));
        SaveEnvelope.Seal(bytes, Fingerprint(identity.Seed, body));
        return bytes;
    }

    public CarryState Decode(ReadOnlySpan<byte> payload)
    {
        int length = SaveEnvelope.Open(Key, identity, Bounds, payload);
        ReadOnlySpan<byte> body = payload.Slice(SaveEnvelope.HeaderBytes, length);
        SaveEnvelope.Verify(Key, payload, Fingerprint(identity.Seed, body));

        using MemoryStream ms = new(body.ToArray(), writable: false);
        using BinaryReader r = new(ms, Encoding.UTF8, leaveOpen: true);

        ulong nextImpactId = r.ReadUInt64();
        int objectCount = ReadCount(r, MaxCarryObjects, "carry objects");
        List<CarriedObjectState> objects = new(objectCount);
        HashSet<string> seenIds = new(StringComparer.Ordinal);

        for (int i = 0; i < objectCount; i++)
        {
            string id = ReadRequiredString(r, "carry object id");
            if (!seenIds.Add(id))
                throw new InvalidOperationException($"{Key.Key} holds duplicate carry object id '{id}'.");

            byte phaseRaw = r.ReadByte();
            if (phaseRaw > (byte)CarryPhase.Settling)
                throw new InvalidOperationException($"{Key.Key} carry object '{id}' has unknown phase {phaseRaw}.");
            CarryPhase phase = (CarryPhase)phaseRaw;

            byte handsRaw = r.ReadByte();
            if ((handsRaw & ~(byte)Hands.Both) != 0)
                throw new InvalidOperationException($"{Key.Key} carry object '{id}' has invalid OccupiedHands 0x{handsRaw:X2}.");
            Hands occupiedHands = (Hands)handsRaw;

            byte flags = r.ReadByte();
            if ((flags & ~KnownFlagsMask) != 0)
                throw new InvalidOperationException($"{Key.Key} carry object '{id}' has unknown flags 0x{flags:X2}.");

            Spot spot = ReadSpot(r, id, "spot");
            Quaternion rotation = ReadQuaternion(r, id, "rotation");
            Vector3 linearVelocity = ReadVector3(r, id, "linear velocity");
            Vector3 angularVelocity = ReadVector3(r, id, "angular velocity");
            Spot lastSafeSpot = ReadSpot(r, id, "last safe spot");
            float impactCooldown = r.ReadSingle();
            float throwGrace = r.ReadSingle();

            ActorId? carrier = (flags & FlagHasCarrier) != 0 ? new ActorId(r.ReadUInt64()) : null;
            ActorId? thrownBy = (flags & FlagHasThrownBy) != 0 ? new ActorId(r.ReadUInt64()) : null;
            string? supportId = (flags & FlagHasSupportId) != 0 ? ReadRequiredString(r, "support id") : null;
            Spot? liftedFrom = (flags & FlagHasLiftedFrom) != 0 ? ReadSpot(r, id, "lifted from") : null;
            string? lastImpactTarget = (flags & FlagHasLastImpactTarget) != 0 ? ReadRequiredString(r, "last impact target") : null;

            objects.Add(new CarriedObjectState(
                Id: id,
                Phase: phase,
                Spot: spot,
                Rotation: rotation,
                LinearVelocity: linearVelocity,
                AngularVelocity: angularVelocity,
                LastSafeSpot: lastSafeSpot,
                Carrier: carrier,
                OccupiedHands: occupiedHands,
                ThrownBy: thrownBy,
                SupportId: supportId,
                ReachedHold: (flags & FlagReachedHold) != 0,
                ThrowImpactReported: (flags & FlagThrowImpactReported) != 0,
                ImpactCooldown: impactCooldown,
                LiftedFrom: liftedFrom,
                ThrowGrace: throwGrace,
                LastImpactTarget: lastImpactTarget));
        }

        if (ms.Position != ms.Length)
            throw new InvalidOperationException($"{Key.Key} contains trailing bytes.");

        CarryState decoded = new(nextImpactId, objects);
        Validate(decoded);
        return decoded;
    }

    private static void Validate(CarryState state)
    {
        if (state.NextImpactId < 1UL)
            throw new InvalidOperationException($"{Key.Key} NextImpactId must be at least 1 (got {state.NextImpactId}).");
        if (state.Objects is null)
            throw new InvalidOperationException($"{Key.Key} Objects must not be null.");
        if (state.Objects.Count > MaxCarryObjects)
            throw new InvalidOperationException($"{Key.Key} holds {state.Objects.Count} carry objects (max {MaxCarryObjects}).");

        HashSet<string> seen = new(StringComparer.Ordinal);
        for (int i = 0; i < state.Objects.Count; i++)
        {
            CarriedObjectState obj = state.Objects[i]
                ?? throw new InvalidOperationException($"{Key.Key} carry object at index {i} is null.");
            ValidateString(obj.Id, "carry object id");
            if (!seen.Add(obj.Id))
                throw new InvalidOperationException($"{Key.Key} holds duplicate carry object id '{obj.Id}'.");

            if (!Enum.IsDefined(obj.Phase))
                throw new InvalidOperationException($"{Key.Key} carry object '{obj.Id}' has unknown phase '{obj.Phase}'.");

            if (((byte)obj.OccupiedHands & ~(byte)Hands.Both) != 0)
                throw new InvalidOperationException($"{Key.Key} carry object '{obj.Id}' has invalid OccupiedHands '{obj.OccupiedHands}'.");

            ValidateSpot(obj.Spot, obj.Id, "spot");
            ValidateQuaternion(obj.Rotation, obj.Id, "rotation");
            ValidateVector3(obj.LinearVelocity, obj.Id, "linear velocity");
            ValidateVector3(obj.AngularVelocity, obj.Id, "angular velocity");
            ValidateSpot(obj.LastSafeSpot, obj.Id, "last safe spot");

            if (!float.IsFinite(obj.ImpactCooldown) || obj.ImpactCooldown < 0f)
                throw new InvalidOperationException($"{Key.Key} carry object '{obj.Id}' has invalid ImpactCooldown {obj.ImpactCooldown}.");
            if (!float.IsFinite(obj.ThrowGrace) || obj.ThrowGrace < 0f)
                throw new InvalidOperationException($"{Key.Key} carry object '{obj.Id}' has invalid ThrowGrace {obj.ThrowGrace}.");

            if (obj.Phase == CarryPhase.Held)
            {
                if (obj.Carrier is not ActorId c || c.Value == 0UL)
                    throw new InvalidOperationException($"{Key.Key} held object '{obj.Id}' must record a non-zero Carrier.");
                if (obj.OccupiedHands == Hands.None)
                    throw new InvalidOperationException($"{Key.Key} held object '{obj.Id}' must occupy at least one hand.");
            }
            else
            {
                if (obj.Carrier.HasValue)
                    throw new InvalidOperationException($"{Key.Key} non-held object '{obj.Id}' ({obj.Phase}) must not record Carrier.");
                if (obj.OccupiedHands != Hands.None)
                    throw new InvalidOperationException($"{Key.Key} non-held object '{obj.Id}' ({obj.Phase}) must not occupy hands.");
                if (obj.LiftedFrom.HasValue)
                    throw new InvalidOperationException($"{Key.Key} non-held object '{obj.Id}' ({obj.Phase}) must not record LiftedFrom.");
            }

            if (obj.LiftedFrom is Spot lifted)
                ValidateSpot(lifted, obj.Id, "lifted from");

            if (obj.ThrownBy is ActorId thrower && thrower.Value == 0UL)
                throw new InvalidOperationException($"{Key.Key} carry object '{obj.Id}' has zero ThrownBy ActorId.");

            if (obj.SupportId is string support)
            {
                ValidateString(support, "support id");
                if (string.Equals(support, obj.Id, StringComparison.Ordinal))
                    throw new InvalidOperationException($"{Key.Key} carry object '{obj.Id}' cannot support itself.");
            }

            if (obj.LastImpactTarget is string target)
                ValidateString(target, "last impact target");
        }
    }

    private static void ValidateString(string? value, string field)
    {
        if (string.IsNullOrWhiteSpace(value))
            throw new InvalidOperationException($"{Key.Key} {field} must not be blank.");
        int byteCount = Encoding.UTF8.GetByteCount(value);
        if (byteCount > MaxStringBytes)
            throw new InvalidOperationException($"{Key.Key} {field} exceeds {MaxStringBytes} UTF-8 bytes.");
    }

    private static void ValidateVector3(Vector3 v, string id, string field)
    {
        if (!float.IsFinite(v.X) || !float.IsFinite(v.Y) || !float.IsFinite(v.Z))
            throw new InvalidOperationException($"{Key.Key} carry object '{id}' has non-finite {field}.");
    }

    private static void ValidateQuaternion(Quaternion q, string id, string field)
    {
        if (!float.IsFinite(q.X) || !float.IsFinite(q.Y) || !float.IsFinite(q.Z) || !float.IsFinite(q.W))
            throw new InvalidOperationException($"{Key.Key} carry object '{id}' has non-finite {field}.");
        if (q.LengthSquared() <= 1e-6f)
            throw new InvalidOperationException($"{Key.Key} carry object '{id}' has zero-length {field}.");
    }

    private static void ValidateSpot(in Spot spot, string id, string field)
    {
        ValidateString(spot.Place, $"{field} place");
        ValidateVector3(spot.Feet, id, $"{field} feet");
        ValidateQuaternion(spot.Turn, id, $"{field} turn");
    }

    private static void WriteString(BinaryWriter w, string value)
    {
        byte[] utf8 = Encoding.UTF8.GetBytes(value);
        w.Write((ushort)utf8.Length);
        w.Write(utf8);
    }

    private static string ReadRequiredString(BinaryReader r, string field)
    {
        ushort length = r.ReadUInt16();
        if (length == 0 || length > MaxStringBytes)
            throw new InvalidOperationException($"{Key.Key} {field} length {length} is invalid.");
        byte[] bytes = r.ReadBytes(length);
        if (bytes.Length != length)
            throw new InvalidOperationException($"{Key.Key} truncated while reading {field}.");
        string decoded = Encoding.UTF8.GetString(bytes);
        if (string.IsNullOrWhiteSpace(decoded))
            throw new InvalidOperationException($"{Key.Key} {field} must not be blank.");
        return decoded;
    }

    private static void WriteVector3(BinaryWriter w, Vector3 v)
    {
        w.Write(v.X);
        w.Write(v.Y);
        w.Write(v.Z);
    }

    private static Vector3 ReadVector3(BinaryReader r, string id, string field)
    {
        Vector3 v = new(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
        ValidateVector3(v, id, field);
        return v;
    }

    private static void WriteQuaternion(BinaryWriter w, Quaternion q)
    {
        w.Write(q.X);
        w.Write(q.Y);
        w.Write(q.Z);
        w.Write(q.W);
    }

    private static Quaternion ReadQuaternion(BinaryReader r, string id, string field)
    {
        Quaternion q = new(r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
        ValidateQuaternion(q, id, field);
        return q;
    }

    private static void WriteSpot(BinaryWriter w, in Spot spot)
    {
        WriteString(w, spot.Place);
        WriteVector3(w, spot.Feet);
        WriteQuaternion(w, spot.Turn);
    }

    private static Spot ReadSpot(BinaryReader r, string id, string field)
    {
        string place = ReadRequiredString(r, $"{field} place");
        Vector3 feet = ReadVector3(r, id, $"{field} feet");
        Quaternion turn = ReadQuaternion(r, id, $"{field} turn");
        return new Spot(place, feet, turn);
    }

    private static int ReadCount(BinaryReader r, int max, string label)
    {
        int count = r.ReadInt32();
        if (count < 0 || count > max)
            throw new InvalidOperationException($"{Key.Key} {label} count {count} is outside [0, {max}].");
        return count;
    }

    private static ulong Fingerprint(ulong seed, ReadOnlySpan<byte> body)
    {
        SaveFingerprint fp = SaveFingerprint.Start(seed);
        int i = 0;
        for (; i + sizeof(ulong) <= body.Length; i += sizeof(ulong))
        {
            fp.Mix(System.Buffers.Binary.BinaryPrimitives.ReadUInt64LittleEndian(body.Slice(i, sizeof(ulong))));
        }
        ulong tail = 0UL;
        for (int shift = 0; i < body.Length; i++, shift += 8)
            tail |= (ulong)body[i] << shift;
        if (body.Length % sizeof(ulong) != 0)
            fp.Mix(tail);
        fp.Mix((ulong)body.Length);
        return fp.Value;
    }
}
