using System.Buffers;
using System.Numerics;
using System.Text;
using CraftSurvive.Game.Modules.Terrain;
using CraftSurvive.Game.Modules.World;
using Rusty.Engine.Persistence;
using RustyWorlds.Actors;
using RustyWorlds.Handling;

namespace CraftSurvive.Game.Modules.Handling;

/// <summary>
/// Strict fail-closed binary codec for <see cref="UseBridgeState"/> under <see cref="SaveManifest.WorldUseBridge"/> (#13417),
/// preserving active pending timed screen-to-world uses (<see cref="UseBridge.Read"/> / <see cref="UseBridge.Restore"/>) across reloads.
/// </summary>
internal sealed class UseBridgeStateCodec(SaveIdentity identity) : IProductStateCodec<UseBridgeState>
{
    internal const int RecordBytes = 1;

    private const int MaxPayloadBytes = 64 * 1024;
    private const int MaxPending = 64;
    private const int MaxStringBytes = 256;
    private const float MaxUseDurationSeconds = 3600f;

    internal static SaveBounds Bounds { get; } = new(MaximumRecords: MaxPayloadBytes, RecordBytes: 1);

    private static SaveKey Key => SaveManifest.WorldUseBridge;

    public void Encode(in UseBridgeState state, IBufferWriter<byte> destination)
    {
        ArgumentNullException.ThrowIfNull(destination);
        destination.Write(Encode(state));
    }

    internal byte[] Encode(UseBridgeState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        Validate(state);

        using MemoryStream payload = new();
        using (BinaryWriter w = new(payload, Encoding.UTF8, leaveOpen: true))
        {
            w.Write(state.NextId);
            w.Write(state.Pending.Count);
            for (int i = 0; i < state.Pending.Count; i++)
            {
                PendingUseState one = state.Pending[i];
                w.Write(one.Id);
                w.Write(one.Who.Value);
                WriteRequiredString(w, one.Thing);
                WriteRequiredString(w, one.Verb);
                WriteOptionalString(w, one.Words);
                w.Write(one.Minded);
                w.Write(one.Into);
                w.Write(one.Takes);
                w.Write(one.Where.X);
                w.Write(one.Where.Y);
                w.Write(one.Where.Z);
                w.Write(one.Everything);
                WriteOptionalString(w, one.Item);
                w.Write(one.Many);
                w.Write(one.Onto.HasValue);
                if (one.Onto.HasValue) w.Write(one.Onto.Value);
                WriteOptionalString(w, one.Worn);
                WriteOptionalString(w, one.Stack);
                w.Write(one.IsUnique);
                w.Write(one.FromOwnPack);
                w.Write(one.LotIndex);
                w.Write(one.SameKindCount);
            }
        }

        byte[] body = payload.ToArray();
        byte[] bytes = SaveEnvelope.Allocate(Key, identity, Bounds, body.Length);
        body.CopyTo(bytes.AsSpan(SaveEnvelope.HeaderBytes));
        SaveEnvelope.Seal(bytes, Fingerprint(identity.Seed, body));
        return bytes;
    }

    public UseBridgeState Decode(ReadOnlySpan<byte> payload)
    {
        int length = SaveEnvelope.Open(Key, identity, Bounds, payload);
        ReadOnlySpan<byte> body = payload.Slice(SaveEnvelope.HeaderBytes, length);
        SaveEnvelope.Verify(Key, payload, Fingerprint(identity.Seed, body));

        using MemoryStream ms = new(body.ToArray(), writable: false);
        using BinaryReader r = new(ms, Encoding.UTF8, leaveOpen: true);

        long nextId = r.ReadInt64();
        int count = r.ReadInt32();
        if (nextId < 0)
            throw new InvalidOperationException($"{Key.Key} holds negative NextId {nextId}.");
        if (count < 0 || count > MaxPending)
            throw new InvalidOperationException($"{Key.Key} declares {count} pending uses (max {MaxPending}).");

        List<PendingUseState> pending = new(count);
        for (int i = 0; i < count; i++)
        {
            long id = r.ReadInt64();
            ActorId who = new(r.ReadUInt64());
            string thing = ReadRequiredString(r, "thing");
            string verb = ReadRequiredString(r, "verb");
            string words = ReadOptionalString(r, "words") ?? string.Empty;
            bool minded = r.ReadBoolean();
            float into = r.ReadSingle();
            float takes = r.ReadSingle();
            Vector3 where = new(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
            bool everything = r.ReadBoolean();
            string? item = ReadOptionalString(r, "item");
            ulong many = r.ReadUInt64();
            int? onto = r.ReadBoolean() ? r.ReadInt32() : null;
            string? worn = ReadOptionalString(r, "worn");
            string? stack = ReadOptionalString(r, "stack");
            bool isUnique = r.ReadBoolean();
            bool fromOwnPack = r.ReadBoolean();
            int lotIndex = r.ReadInt32();
            int sameKindCount = r.ReadInt32();

            pending.Add(new PendingUseState(
                id,
                who,
                thing,
                verb,
                words,
                minded,
                into,
                takes,
                where,
                everything,
                item,
                many,
                onto,
                worn,
                stack,
                isUnique,
                fromOwnPack,
                lotIndex,
                sameKindCount));
        }

        if (ms.Position != ms.Length)
            throw new InvalidOperationException($"{Key.Key} has {ms.Length - ms.Position} unexpected trailing bytes.");

        UseBridgeState state = new(nextId, pending);
        Validate(state);
        return state;
    }

    private static void Validate(UseBridgeState state)
    {
        if (state.NextId < 0)
            throw new InvalidOperationException($"{Key.Key} holds negative NextId {state.NextId}.");
        if (state.Pending is null)
            throw new InvalidOperationException($"{Key.Key} holds a null pending list.");
        if (state.Pending.Count > MaxPending)
            throw new InvalidOperationException($"{Key.Key} holds {state.Pending.Count} pending uses (max {MaxPending}).");

        HashSet<long> seenIds = [];
        for (int i = 0; i < state.Pending.Count; i++)
        {
            PendingUseState one = state.Pending[i];
            if (one.Id <= 0)
                throw new InvalidOperationException($"{Key.Key} holds non-positive pending use id {one.Id}.");
            if (!seenIds.Add(one.Id))
                throw new InvalidOperationException($"{Key.Key} holds duplicate pending use id {one.Id}.");
            if (one.Who.Value == 0UL)
                throw new InvalidOperationException($"{Key.Key} pending use {one.Id} has zero ActorId.");
            ValidateRequiredString(one.Thing, "thing");
            ValidateRequiredString(one.Verb, "verb");
            ValidateOptionalString(one.Words, "words");
            if (!float.IsFinite(one.Into) || !float.IsFinite(one.Takes) || one.Takes <= 0f || one.Takes > MaxUseDurationSeconds || one.Into < 0f || one.Into > one.Takes)
                throw new InvalidOperationException($"{Key.Key} pending use {one.Id} has invalid progress ({one.Into}/{one.Takes}).");
            if (!float.IsFinite(one.Where.X) || !float.IsFinite(one.Where.Y) || !float.IsFinite(one.Where.Z)
                || Math.Abs(one.Where.X) > TerrainConstants.MaximumCoordinateMagnitude
                || Math.Abs(one.Where.Y) > TerrainConstants.MaximumCoordinateMagnitude
                || Math.Abs(one.Where.Z) > TerrainConstants.MaximumCoordinateMagnitude)
                throw new InvalidOperationException($"{Key.Key} pending use {one.Id} has invalid Where coordinates.");
            if (one.Everything && !string.IsNullOrEmpty(one.Item))
                throw new InvalidOperationException($"{Key.Key} pending use {one.Id} cannot specify both Everything and Item.");
            ValidateOptionalString(one.Item, "item");
            ValidateOptionalString(one.Worn, "worn");
            ValidateOptionalString(one.Stack, "stack");
            if (one.Onto is < 0)
                throw new InvalidOperationException($"{Key.Key} pending use {one.Id} has negative Onto {one.Onto}.");
            if (one.LotIndex < -1)
                throw new InvalidOperationException($"{Key.Key} pending use {one.Id} has invalid LotIndex {one.LotIndex}.");
            if (one.SameKindCount < 0)
                throw new InvalidOperationException($"{Key.Key} pending use {one.Id} has negative SameKindCount {one.SameKindCount}.");
        }
    }

    private static void ValidateRequiredString(string? value, string label)
    {
        if (string.IsNullOrWhiteSpace(value))
            throw new InvalidOperationException($"{Key.Key} holds an empty {label}.");
        if (Encoding.UTF8.GetByteCount(value) > MaxStringBytes)
            throw new InvalidOperationException($"{Key.Key} {label} exceeds {MaxStringBytes} UTF-8 bytes.");
    }

    private static void ValidateOptionalString(string? value, string label)
    {
        if (value is null) return;
        if (Encoding.UTF8.GetByteCount(value) > MaxStringBytes)
            throw new InvalidOperationException($"{Key.Key} {label} exceeds {MaxStringBytes} UTF-8 bytes.");
    }

    private static void WriteRequiredString(BinaryWriter w, string value)
    {
        byte[] utf8 = Encoding.UTF8.GetBytes(value);
        w.Write(utf8.Length);
        w.Write(utf8);
    }

    private static void WriteOptionalString(BinaryWriter w, string? value)
    {
        if (value is null)
        {
            w.Write(-1);
            return;
        }
        byte[] utf8 = Encoding.UTF8.GetBytes(value);
        w.Write(utf8.Length);
        w.Write(utf8);
    }

    private static string ReadRequiredString(BinaryReader r, string label)
    {
        int len = r.ReadInt32();
        if (len <= 0 || len > MaxStringBytes)
            throw new InvalidOperationException($"{Key.Key} has invalid {label} length {len}.");
        byte[] bytes = r.ReadBytes(len);
        if (bytes.Length != len)
            throw new InvalidOperationException($"{Key.Key} ended unexpectedly while reading {label}.");
        string decoded = Encoding.UTF8.GetString(bytes);
        if (string.IsNullOrWhiteSpace(decoded))
            throw new InvalidOperationException($"{Key.Key} holds a blank {label}.");
        return decoded;
    }

    private static string? ReadOptionalString(BinaryReader r, string label)
    {
        int len = r.ReadInt32();
        if (len == -1) return null;
        if (len < 0 || len > MaxStringBytes)
            throw new InvalidOperationException($"{Key.Key} has invalid {label} length {len}.");
        if (len == 0) return string.Empty;
        byte[] bytes = r.ReadBytes(len);
        if (bytes.Length != len)
            throw new InvalidOperationException($"{Key.Key} ended unexpectedly while reading {label}.");
        return Encoding.UTF8.GetString(bytes);
    }

    private static ulong Fingerprint(ulong seed, ReadOnlySpan<byte> body)
    {
        SaveFingerprint hash = SaveFingerprint.Start(seed);
        hash.Mix((ulong)body.Length);
        for (int i = 0; i < body.Length; i++)
            hash.Mix(body[i]);
        return hash.Value;
    }
}
