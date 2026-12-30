using System.Buffers;
using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using CraftSurvive.Game.Modules.World;
using Rusty.Engine.Persistence;
using RustyWorlds.Actors;

namespace CraftSurvive.Game.Modules.Actors;

/// <summary>
/// The stored form of everyone something has happened to, under <see cref="SaveManifest.ActorLedger"/> (#12607): the shared
/// header, then the entries in order of their numbers, and the herds that have lost or borne animals in order of their keys.
/// An animal, a herd or a person nothing has happened to is worked out from the world again and isn't here. A ledger out of
/// order, cut short or with anything unknown in it is refused.
/// </summary>
internal sealed class ActorLedgerCodec(SaveIdentity identity) : IProductStateCodec<LedgerState<ActorChanges, string>>
{
    /// <summary>The header counts bytes, because the entries have no one size.</summary>
    internal const int RecordBytes = 1;

    /// <summary>The largest ledger, in bytes: some fifty thousand animals or herds.</summary>
    internal const int MaximumPayloadBytes = 8 * 1024 * 1024;

    private const int MaximumTextBytes = 512;

    [Flags]
    private enum Has : ushort
    {
        Protected = 1 << 0,
        Where = 1 << 1,
        WorkedOut = 1 << 2,
        HereUntil = 1 << 3,
        StoodSince = 1 << 4,
        Health = 1 << 5,
        Notes = 1 << 6,
        Used = 1 << 7,
        Afraid = 1 << 8,
        Mind = 1 << 9,
    }

    /// <summary>Every part an entry can have.</summary>
    private const Has Everything = (Has)((1 << 10) - 1);

    internal static SaveBounds Bounds { get; } = new(MaximumRecords: MaximumPayloadBytes, RecordBytes);

    private static SaveKey Key => SaveManifest.ActorLedger;

    public void Encode(in LedgerState<ActorChanges, string> state, IBufferWriter<byte> destination)
    {
        ArgumentNullException.ThrowIfNull(destination);
        destination.Write(Encode(state));
    }

    internal byte[] Encode(LedgerState<ActorChanges, string> state)
    {
        ArgumentNullException.ThrowIfNull(state);
        Validate(state);
        ArrayBufferWriter<byte> payload = new();
        Write(payload, state);
        byte[] bytes = SaveEnvelope.Allocate(Key, identity, Bounds, payload.WrittenCount);
        payload.WrittenSpan.CopyTo(bytes.AsSpan(SaveEnvelope.HeaderBytes));
        SaveEnvelope.Seal(bytes, Fingerprint(identity.Seed, payload.WrittenSpan));
        return bytes;
    }

    public LedgerState<ActorChanges, string> Decode(ReadOnlySpan<byte> payload)
    {
        int length = SaveEnvelope.Open(Key, identity, Bounds, payload);
        ReadOnlySpan<byte> body = payload.Slice(SaveEnvelope.HeaderBytes, length);
        SaveEnvelope.Verify(Key, payload, Fingerprint(identity.Seed, body));
        PayloadReader reader = new(body);
        LedgerState<ActorChanges, string> state = Read(ref reader);
        if (!reader.AtEnd) throw new InvalidOperationException($"{Key.Key} goes on after its last herd.");
        Validate(state);
        return state;
    }

    /// <summary>Refuses a ledger no session could have written: anyone or any herd twice or out of order, a time off the clock, a herd whose animals were never born.</summary>
    private static void Validate(LedgerState<ActorChanges, string> state)
    {
        static void Refuse(string why) => throw new InvalidOperationException($"{Key.Key} holds {why}.");
        static bool Off(double? time) => time is double at && !(double.IsFinite(at) && at >= 0);
        for (int index = 0; index < state.Entries.Count; index++)
        {
            LedgerEntry<ActorChanges, string> entry = state.Entries[index];
            if (index > 0 && state.Entries[index - 1].Id.CompareTo(entry.Id) >= 0) Refuse("its entries out of order");
            if (Off(entry.FateSince) || Off(entry.WorkedOut) || Off(entry.HereUntil) || Off(entry.StoodSince)) Refuse("a time off the clock");
            if (entry.Kept is { Health: < 0 }) Refuse("a health below nothing");
            if (entry.Kept?.Used is UsedUp used && (used.Count <= 0 || Off(used.At))) Refuse("something used up that never was");
            if (Off(entry.Kept?.AfraidUntil)) Refuse("a fear that ends off the clock");
            if (entry.Kept?.Mind is MindSave mind)
            {
                if (mind.DiceState == 0u) Refuse("an actor's dice stuck at zero");
                if (Off(mind.ForSeconds) || Off(mind.QuarryForSeconds)) Refuse("a mind duration off the clock");
                if (Off(mind.LooksInSeconds)) Refuse("a mind look timer off the clock");
                if (Off(mind.QuarryLooksInSeconds)) Refuse("a quarry look timer off the clock");
                if (mind.SeesSeconds.Length > MindSave.MaxSeesCount || mind.SeesSeconds.Any(t => !(double.IsFinite(t) && t >= 0))) Refuse("an invalid mind reaction queue");
                if (mind.Courage is CourageSave courage) ValidateCourage(courage, Refuse, Off);
            }
        }

        for (int index = 0; index < state.Herds.Count; index++)
        {
            HerdEntry herd = state.Herds[index];
            if (index > 0 && string.CompareOrdinal(state.Herds[index - 1].Key, herd.Key) >= 0) Refuse("its herds out of order");
            if (herd.Began < 0 || herd.Born < (ulong)herd.Began || Off(herd.Since) || Off(herd.LastBorn)) Refuse("a herd that never was");
            if (herd.Members.Any(number => number >= herd.Born) || herd.Members.Distinct().Count() != herd.Members.Count) Refuse("a herd of animals that were never born");
        }
    }

    private static void ValidateCourage(CourageSave courage, Action<string> refuse, Func<double?, bool> off)
    {
        if (courage.Heart > CourageSave.MaxHeartValue) refuse("an unknown courage heart state");
        if (off(courage.ForSeconds) || off(courage.SafeSeconds) || off(courage.LookInSeconds)) refuse("a courage timer off the clock");
        if (courage.Sum is float sum && !float.IsFinite(sum)) refuse("a non-finite courage sum");
        if (courage.Broke < 0) refuse("a negative courage break count");
        if (courage.FightsOn && courage.Heart != CourageSave.HeartSteady) refuse("a cornered fighter whose heart is not steady");
        if (courage.Seen is null || courage.Seen.Length != CourageSave.LossKindCount || courage.Seen.Any(static count => count < 0))
            refuse("an invalid courage loss count array");
        if (courage.Coming is null || courage.Coming.Length > CourageSave.MaxComingCount
            || courage.Coming.Any(static item => item.Loss > CourageSave.MaxLossValue || !(double.IsFinite(item.InSeconds) && item.InSeconds >= 0)))
            refuse("an invalid courage pending loss queue");
        if (courage.KnownLostActors is ulong[] knownLost)
        {
            if (knownLost.Length > CourageSave.MaxKnownLostCount || knownLost.Any(static id => id == 0UL) || knownLost.Distinct().Count() != knownLost.Length)
                refuse("an invalid courage known-lost packmate list");
        }
        if (courage.PendingLostActors is SavedPendingPackLoss[] pendingLost)
        {
            if (pendingLost.Length > CourageSave.MaxPendingLostCount
                || pendingLost.Any(static p => p.ActorId == 0UL || !(double.IsFinite(p.InSeconds) && p.InSeconds >= 0))
                || pendingLost.Select(static p => p.ActorId).Distinct().Count() != pendingLost.Length)
                refuse("an invalid courage pending-lost packmate list");
        }
        if (courage.FearCauses is SavedFearCause[] fears)
        {
            if (fears.Length > CourageSave.MaxFearCauseCount) refuse("too many saved courage fear causes");
            foreach (SavedFearCause fear in fears)
            {
                if (string.IsNullOrWhiteSpace(fear.Toward) || string.IsNullOrWhiteSpace(fear.What)) refuse("a blank courage fear cause");
                if (off(fear.SinceSeconds)) refuse("a courage fear timestamp off the clock");
                if (!(double.IsFinite(fear.Fear) && fear.Fear > 0d)) refuse("a non-positive courage fear value");
                if (!(double.IsFinite(fear.FadesSeconds) && fear.FadesSeconds > 0d)) refuse("a non-positive courage fear fade duration");
            }
        }
        if (courage.FleeFromX.HasValue != courage.FleeFromZ.HasValue) refuse("a half-populated courage flee origin");
        if ((courage.FleeFromX is float fx && !float.IsFinite(fx)) || (courage.FleeFromZ is float fz && !float.IsFinite(fz)))
            refuse("a non-finite courage flee origin");
    }

    private static void Write(IBufferWriter<byte> into, LedgerState<ActorChanges, string> state)
    {
        WriteUInt64(into, state.Made);
        WriteInt32(into, state.Entries.Count);
        foreach (LedgerEntry<ActorChanges, string> entry in state.Entries)
        {
            WriteUInt64(into, entry.Id.Value);
            WriteByte(into, (byte)entry.Origin.Kind);
            WriteText(into, entry.Origin.Name);
            WriteText(into, entry.Origin.Place ?? "");
            WriteUInt64(into, entry.Origin.Seed);
            WriteByte(into, (byte)entry.Fate);
            WriteDouble(into, entry.FateSince);
            Has has = (entry.Protected is null ? 0 : Has.Protected) | (entry.Where is null ? 0 : Has.Where) | (entry.WorkedOut is null ? 0 : Has.WorkedOut)
                | (entry.HereUntil is null ? 0 : Has.HereUntil) | (entry.StoodSince is null ? 0 : Has.StoodSince)
                | (entry.Kept?.Health is null ? 0 : Has.Health) | (entry.Notes is null ? 0 : Has.Notes) | (entry.Kept?.Used is null ? 0 : Has.Used)
                | (entry.Kept?.AfraidUntil is null ? 0 : Has.Afraid) | (entry.Kept?.Mind is null ? 0 : Has.Mind);
            WriteUInt16(into, (ushort)has);
            if (entry.Protected is bool guarded) WriteByte(into, guarded ? (byte)1 : (byte)0);
            if (entry.Where is Whereabouts where) WriteWhere(into, where);
            if (entry.WorkedOut is double workedOut) WriteDouble(into, workedOut);
            if (entry.HereUntil is double hereUntil) WriteDouble(into, hereUntil);
            if (entry.StoodSince is double stoodSince) WriteDouble(into, stoodSince);
            if (entry.Kept?.Health is int health) WriteInt32(into, health);
            if (entry.Kept?.Used is UsedUp used)
            {
                WriteInt32(into, used.Count);
                WriteDouble(into, used.At);
            }

            if (entry.Kept?.AfraidUntil is double afraidUntil) WriteDouble(into, afraidUntil);
            if (entry.Kept?.Mind is MindSave mind) WriteMind(into, mind);
            if (entry.Notes is string notes) WriteText(into, notes);
            WriteInt32(into, entry.Grudges.Count);
            foreach (Grudge grudge in entry.Grudges)
            {
                WriteUInt64(into, grudge.Toward.Value);
                WriteByte(into, (byte)grudge.Attitude);
            }
        }

        WriteInt32(into, state.Herds.Count);
        foreach (HerdEntry herd in state.Herds)
        {
            WriteText(into, herd.Key);
            WriteInt32(into, herd.Began);
            WriteUInt64(into, herd.Born);
            WriteInt32(into, herd.Members.Count);
            foreach (ulong number in herd.Members) WriteUInt64(into, number);
            WriteTime(into, herd.Since);
            WriteTime(into, herd.LastBorn);
        }
    }

    private static LedgerState<ActorChanges, string> Read(ref PayloadReader reader)
    {
        ulong made = reader.UInt64();
        LedgerEntry<ActorChanges, string>[] entries = new LedgerEntry<ActorChanges, string>[reader.Count()];
        for (int index = 0; index < entries.Length; index++)
        {
            ActorId id = new(reader.UInt64());
            OriginKind kind = reader.Known<OriginKind>();
            string name = reader.Text(), place = reader.Text();
            ActorOrigin origin = new(kind, name, place.Length == 0 ? null : place, reader.UInt64());
            Fate fate = reader.Known<Fate>();
            double since = reader.Double();
            Has has = (Has)reader.UInt16();
            if ((has & ~Everything) != 0) throw new InvalidOperationException($"{Key.Key} holds someone with parts nobody knows.");
            entries[index] = new LedgerEntry<ActorChanges, string>(id, origin)
            {
                Fate = fate,
                FateSince = since,
                Protected = has.HasFlag(Has.Protected) ? reader.Bool() : null,
                Where = has.HasFlag(Has.Where) ? ReadWhere(ref reader) : null,
                WorkedOut = has.HasFlag(Has.WorkedOut) ? reader.Double() : null,
                HereUntil = has.HasFlag(Has.HereUntil) ? reader.Double() : null,
                StoodSince = has.HasFlag(Has.StoodSince) ? reader.Double() : null,
                Kept = (has & (Has.Health | Has.Used | Has.Afraid | Has.Mind)) != 0
                    ? new ActorChanges(
                        has.HasFlag(Has.Health) ? reader.Int32() : null,
                        has.HasFlag(Has.Used) ? new UsedUp(reader.Int32(), reader.Double()) : null,
                        has.HasFlag(Has.Afraid) ? reader.Double() : null,
                        has.HasFlag(Has.Mind) ? ReadMind(ref reader) : null)
                    : null,
                Notes = has.HasFlag(Has.Notes) ? reader.Text() : null,
                Grudges = ReadGrudges(ref reader),
            };
        }

        HerdEntry[] herds = new HerdEntry[reader.Count()];
        for (int index = 0; index < herds.Length; index++)
        {
            string key = reader.Text();
            int began = reader.Int32();
            ulong born = reader.UInt64();
            ulong[] members = new ulong[reader.Count()];
            for (int member = 0; member < members.Length; member++) members[member] = reader.UInt64();
            herds[index] = new HerdEntry(key, began, born, members, reader.Time()) { LastBorn = reader.Time() };
        }

        return new LedgerState<ActorChanges, string>(made, entries) { Herds = herds };
    }

    private static Grudge[] ReadGrudges(ref PayloadReader reader)
    {
        Grudge[] grudges = new Grudge[reader.Count()];
        for (int index = 0; index < grudges.Length; index++) grudges[index] = new Grudge(new ActorId(reader.UInt64()), reader.Known<Attitude>());
        return grudges;
    }

    private static void WriteWhere(IBufferWriter<byte> into, Whereabouts where)
    {
        WriteByte(into, (byte)where.Kind);
        WriteByte(into, (byte)((where.Spot is null ? 0 : 1) | (where.With is null ? 0 : 2) | (where.Why is null ? 0 : 4)));
        if (where.Spot is Spot spot)
        {
            WriteText(into, spot.Place);
            foreach (float number in (ReadOnlySpan<float>)[spot.Feet.X, spot.Feet.Y, spot.Feet.Z, spot.Turn.X, spot.Turn.Y, spot.Turn.Z, spot.Turn.W]) WriteSingle(into, number);
        }

        if (where.With is ActorId with) WriteUInt64(into, with.Value);
        if (where.Why is string why) WriteText(into, why);
    }

    private static Whereabouts ReadWhere(ref PayloadReader reader)
    {
        WhereKind kind = reader.Known<WhereKind>();
        byte has = reader.Byte();
        if (has > 7) throw new InvalidOperationException($"{Key.Key} holds a place with parts nobody knows.");
        Spot? spot = null;
        if ((has & 1) != 0)
        {
            string place = reader.Text();
            Vector3 feet = new(reader.Single(), reader.Single(), reader.Single());
            spot = new Spot(place, feet, new Quaternion(reader.Single(), reader.Single(), reader.Single(), reader.Single()));
        }

        return new Whereabouts(kind, spot, (has & 2) != 0 ? new ActorId(reader.UInt64()) : null, (has & 4) != 0 ? reader.Text() : null);
    }

    private static ulong Fingerprint(ulong seed, ReadOnlySpan<byte> payload)
    {
        SaveFingerprint hash = SaveFingerprint.Start(seed);
        hash.Mix((long)payload.Length);
        for (; payload.Length >= sizeof(ulong); payload = payload[sizeof(ulong)..]) hash.Mix(BinaryPrimitives.ReadUInt64LittleEndian(payload));
        foreach (byte left in payload) hash.Mix((ulong)left);
        return hash.Value;
    }

    private static void WriteByte(IBufferWriter<byte> into, byte value)
    {
        into.GetSpan(1)[0] = value;
        into.Advance(1);
    }

    private static void WriteUInt16(IBufferWriter<byte> into, ushort value)
    {
        BinaryPrimitives.WriteUInt16LittleEndian(into.GetSpan(sizeof(ushort)), value);
        into.Advance(sizeof(ushort));
    }

    private static void WriteMind(IBufferWriter<byte> into, MindSave mind)
    {
        WriteUInt32(into, mind.DiceState);
        WriteByte(into, mind.Chosen is null ? (byte)0 : (byte)1);
        if (mind.Chosen is string chosen) WriteText(into, chosen);
        WriteDouble(into, mind.ForSeconds);
        WriteTime(into, mind.LooksInSeconds);
        WriteInt32(into, mind.SeesSeconds.Length);
        for (int i = 0; i < mind.SeesSeconds.Length; i++) WriteDouble(into, mind.SeesSeconds[i]);
        WriteByte(into, mind.QuarryChosen is null ? (byte)0 : (byte)1);
        if (mind.QuarryChosen is string quarryChosen) WriteText(into, quarryChosen);
        WriteDouble(into, mind.QuarryForSeconds);
        WriteTime(into, mind.QuarryLooksInSeconds);
        WriteByte(into, mind.Courage is null ? (byte)0 : (byte)1);
        if (mind.Courage is CourageSave courage) WriteCourage(into, courage);
    }

    private static MindSave ReadMind(ref PayloadReader reader)
    {
        uint dice = reader.UInt32();
        string? chosen = reader.Bool() ? reader.Text() : null;
        double forSeconds = reader.Double();
        double? looksIn = reader.Time();
        int seesCount = reader.Count();
        if (seesCount > MindSave.MaxSeesCount) throw new InvalidOperationException($"{Key.Key} holds too many pending mind reactions ({seesCount}).");
        double[] sees = seesCount == 0 ? [] : new double[seesCount];
        for (int i = 0; i < seesCount; i++) sees[i] = reader.Double();
        string? quarryChosen = reader.Bool() ? reader.Text() : null;
        double quarryForSeconds = reader.Double();
        double? quarryLooksIn = reader.Time();
        CourageSave? courage = reader.Bool() ? ReadCourage(ref reader) : null;
        return new MindSave(dice, chosen, forSeconds, looksIn, sees, quarryChosen, quarryForSeconds, quarryLooksIn, courage);
    }

    private static void WriteCourage(IBufferWriter<byte> into, CourageSave courage)
    {
        WriteByte(into, courage.Heart);
        WriteDouble(into, courage.ForSeconds);
        WriteByte(into, courage.Sum.HasValue ? (byte)1 : (byte)0);
        if (courage.Sum is float sum) WriteSingle(into, sum);
        WriteInt32(into, courage.Broke);
        WriteByte(into, courage.FightsOn ? (byte)1 : (byte)0);
        WriteDouble(into, courage.SafeSeconds);
        WriteInt32(into, courage.Seen.Length);
        for (int i = 0; i < courage.Seen.Length; i++) WriteInt32(into, courage.Seen[i]);
        WriteInt32(into, courage.Coming.Length);
        for (int i = 0; i < courage.Coming.Length; i++)
        {
            WriteByte(into, courage.Coming[i].Loss);
            WriteDouble(into, courage.Coming[i].InSeconds);
        }
        WriteDouble(into, courage.LookInSeconds);
        ulong[] known = courage.KnownLostActors ?? [];
        WriteInt32(into, known.Length);
        for (int i = 0; i < known.Length; i++) WriteUInt64(into, known[i]);
        SavedPendingPackLoss[] pending = courage.PendingLostActors ?? [];
        WriteInt32(into, pending.Length);
        for (int i = 0; i < pending.Length; i++)
        {
            WriteUInt64(into, pending[i].ActorId);
            WriteDouble(into, pending[i].InSeconds);
        }
        SavedFearCause[] fears = courage.FearCauses ?? [];
        WriteInt32(into, fears.Length);
        for (int i = 0; i < fears.Length; i++)
        {
            WriteText(into, fears[i].Toward);
            WriteText(into, fears[i].What);
            WriteDouble(into, fears[i].SinceSeconds);
            WriteDouble(into, fears[i].Fear);
            WriteDouble(into, fears[i].FadesSeconds);
        }
        WriteByte(into, courage.FleeFromX.HasValue && courage.FleeFromZ.HasValue ? (byte)1 : (byte)0);
        if (courage.FleeFromX is float fx && courage.FleeFromZ is float fz)
        {
            WriteSingle(into, fx);
            WriteSingle(into, fz);
        }
    }

    private static CourageSave ReadCourage(ref PayloadReader reader)
    {
        byte heart = reader.Byte();
        if (heart > CourageSave.MaxHeartValue) throw new InvalidOperationException($"{Key.Key} holds an unknown courage heart ({heart}).");
        double forSeconds = reader.Double();
        float? sum = reader.Bool() ? reader.Single() : null;
        int broke = reader.Int32();
        bool fightsOn = reader.Bool();
        double safeSeconds = reader.Double();
        int seenCount = reader.Count();
        if (seenCount != CourageSave.LossKindCount) throw new InvalidOperationException($"{Key.Key} holds unexpected courage loss count ({seenCount}).");
        int[] seen = new int[seenCount];
        for (int i = 0; i < seenCount; i++) seen[i] = reader.Int32();
        int comingCount = reader.Count();
        if (comingCount > CourageSave.MaxComingCount) throw new InvalidOperationException($"{Key.Key} holds too many pending courage losses ({comingCount}).");
        SavedLossToCome[] coming = comingCount == 0 ? [] : new SavedLossToCome[comingCount];
        for (int i = 0; i < comingCount; i++) coming[i] = new SavedLossToCome(reader.Byte(), reader.Double());
        double lookInSeconds = reader.Double();
        int knownCount = reader.Count();
        if (knownCount > CourageSave.MaxKnownLostCount) throw new InvalidOperationException($"{Key.Key} holds too many known-lost packmates ({knownCount}).");
        ulong[]? known = knownCount == 0 ? null : new ulong[knownCount];
        if (known is not null)
            for (int i = 0; i < knownCount; i++) known[i] = reader.UInt64();
        int pendingCount = reader.Count();
        if (pendingCount > CourageSave.MaxPendingLostCount) throw new InvalidOperationException($"{Key.Key} holds too many pending-lost packmates ({pendingCount}).");
        SavedPendingPackLoss[]? pending = pendingCount == 0 ? null : new SavedPendingPackLoss[pendingCount];
        if (pending is not null)
            for (int i = 0; i < pendingCount; i++) pending[i] = new SavedPendingPackLoss(reader.UInt64(), reader.Double());
        int fearCount = reader.Count();
        if (fearCount > CourageSave.MaxFearCauseCount) throw new InvalidOperationException($"{Key.Key} holds too many courage fear causes ({fearCount}).");
        SavedFearCause[]? fears = fearCount == 0 ? null : new SavedFearCause[fearCount];
        if (fears is not null)
            for (int i = 0; i < fearCount; i++)
                fears[i] = new SavedFearCause(reader.Text(), reader.Text(), reader.Double(), reader.Double(), reader.Double());
        float? fleeX = null, fleeZ = null;
        if (reader.Bool())
        {
            fleeX = reader.Single();
            fleeZ = reader.Single();
        }
        return new CourageSave(heart, forSeconds, sum, broke, fightsOn, safeSeconds, seen, coming, lookInSeconds, known, pending, fears, fleeX, fleeZ);
    }

    private static void WriteInt32(IBufferWriter<byte> into, int value)
    {
        BinaryPrimitives.WriteInt32LittleEndian(into.GetSpan(sizeof(int)), value);
        into.Advance(sizeof(int));
    }

    private static void WriteUInt32(IBufferWriter<byte> into, uint value)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(into.GetSpan(sizeof(uint)), value);
        into.Advance(sizeof(uint));
    }

    private static void WriteUInt64(IBufferWriter<byte> into, ulong value)
    {
        BinaryPrimitives.WriteUInt64LittleEndian(into.GetSpan(sizeof(ulong)), value);
        into.Advance(sizeof(ulong));
    }

    private static void WriteSingle(IBufferWriter<byte> into, float value)
    {
        BinaryPrimitives.WriteSingleLittleEndian(into.GetSpan(sizeof(float)), value);
        into.Advance(sizeof(float));
    }

    private static void WriteDouble(IBufferWriter<byte> into, double value)
    {
        BinaryPrimitives.WriteDoubleLittleEndian(into.GetSpan(sizeof(double)), value);
        into.Advance(sizeof(double));
    }

    private static void WriteTime(IBufferWriter<byte> into, double? time)
    {
        WriteByte(into, time is null ? (byte)0 : (byte)1);
        if (time is double at) WriteDouble(into, at);
    }

    private static void WriteText(IBufferWriter<byte> into, string value)
    {
        byte[] utf8 = Encoding.UTF8.GetBytes(value);
        if (utf8.Length > MaximumTextBytes) throw new InvalidOperationException($"{Key.Key} takes names of at most {MaximumTextBytes} bytes.");
        WriteInt32(into, utf8.Length);
        into.Write(utf8);
    }

    private ref struct PayloadReader(ReadOnlySpan<byte> source)
    {
        private ReadOnlySpan<byte> remaining = source;

        internal readonly bool AtEnd => remaining.IsEmpty;

        internal byte Byte() => Take(1)[0];

        internal bool Bool() => Byte() switch
        {
            0 => false,
            1 => true,
            byte other => throw new InvalidOperationException($"{Key.Key} answers yes or no with {other}."),
        };

        internal ushort UInt16() => BinaryPrimitives.ReadUInt16LittleEndian(Take(sizeof(ushort)));

        internal int Int32() => BinaryPrimitives.ReadInt32LittleEndian(Take(sizeof(int)));

        internal uint UInt32() => BinaryPrimitives.ReadUInt32LittleEndian(Take(sizeof(uint)));

        internal ulong UInt64() => BinaryPrimitives.ReadUInt64LittleEndian(Take(sizeof(ulong)));

        internal float Single() => BinaryPrimitives.ReadSingleLittleEndian(Take(sizeof(float)));

        internal double Double() => BinaryPrimitives.ReadDoubleLittleEndian(Take(sizeof(double)));

        internal double? Time() => Bool() ? Double() : null;

        /// <summary>How many of something follow: each takes a byte at least, so no more than are left.</summary>
        internal int Count()
        {
            int count = Int32();
            return count >= 0 && count <= remaining.Length ? count : throw new InvalidOperationException($"{Key.Key} can't hold {count} of anything.");
        }

        internal TKind Known<TKind>() where TKind : struct, Enum
        {
            TKind kind = (TKind)Enum.ToObject(typeof(TKind), Byte());
            return Enum.IsDefined(kind) ? kind : throw new InvalidOperationException($"{Key.Key} holds a {typeof(TKind).Name} nobody knows.");
        }

        internal string Text()
        {
            int length = Int32();
            if (length is < 0 or > MaximumTextBytes) throw new InvalidOperationException($"{Key.Key} takes names of at most {MaximumTextBytes} bytes.");
            return Encoding.UTF8.GetString(Take(length));
        }

        private ReadOnlySpan<byte> Take(int length)
        {
            if (length > remaining.Length) throw new InvalidOperationException($"{Key.Key} ends too soon.");
            ReadOnlySpan<byte> taken = remaining[..length];
            remaining = remaining[length..];
            return taken;
        }
    }
}
