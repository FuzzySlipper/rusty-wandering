using System.Buffers;
using System.Buffers.Binary;
using System.Text;
using CraftSurvive.Game.Modules.World;
using Rusty.Engine.Persistence;
using RustyWorlds.Actors;
using RustyWorlds.Living;
using RustyWorlds.Moving;

namespace CraftSurvive.Game.Modules.Survival;

/// <summary>
/// Persisted airway tracking and oxygen/drowning body condition under <see cref="SaveManifest.PlayerAirway"/> (#13244):
/// stores the body clock anchor, <see cref="AirwayState"/> (including <see cref="AirwayState.Submerged"/> and
/// <see cref="AirwayState.ActiveDrowning"/> <see cref="DrowningOf"/> entries), and the player's <see cref="ConditionState"/>
/// (oxygen gauge value, depletion mark, and active gradual drowning effect cadence) so saving before depletion or mid-drowning
/// reloads with identical remaining air, harm timestamps, and fate without firing a duplicate pulse.
/// </summary>
internal sealed record PlayerAirwaySnapshot(
    double ClockSeconds,
    AirwayState Airway,
    ConditionState? PlayerCondition = null)
{
    internal static PlayerAirwaySnapshot Empty { get; } = new(0d, new AirwayState([]), null);
}

/// <summary>
/// Fail-closed binary codec for <see cref="PlayerAirwaySnapshot"/> under <see cref="SaveManifest.PlayerAirway"/> (#13244).
/// Refuses unknown effect/gauge/mark names, duplicate or out-of-order actors, non-finite or out-of-range numbers, unknown flags,
/// truncated payloads, and trailing bytes.
/// </summary>
internal sealed class PlayerAirwayCodec(SaveIdentity identity) : IProductStateCodec<PlayerAirwaySnapshot>
{
    internal const int RecordBytes = 1;
    internal const int MaximumPayloadBytes = 256 * 1024;
    private const int MaximumTextBytes = 256;
    private const int MaximumActors = 4096;
    private const int MaximumEffects = 64;
    private const int MaximumGauges = 16;
    private const int MaximumMarks = 16;

    [Flags]
    private enum EffectFlags : byte
    {
        None = 0,
        HasLasts = 1 << 0,
        Begun = 1 << 1,
        HasBy = 1 << 2,
        HasFrom = 1 << 3,
        HasWaitsSince = 1 << 4,
    }

    private const EffectFlags AllEffectFlags =
        EffectFlags.HasLasts | EffectFlags.Begun | EffectFlags.HasBy | EffectFlags.HasFrom | EffectFlags.HasWaitsSince;

    [Flags]
    private enum GaugeFlags : byte
    {
        None = 0,
        HasQuietUntil = 1 << 0,
        HasAsked = 1 << 1,
    }

    private const GaugeFlags AllGaugeFlags = GaugeFlags.HasQuietUntil | GaugeFlags.HasAsked;

    internal static SaveBounds Bounds { get; } = new(MaximumRecords: MaximumPayloadBytes, RecordBytes);

    private static SaveKey Key => SaveManifest.PlayerAirway;

    public void Encode(in PlayerAirwaySnapshot state, IBufferWriter<byte> destination)
    {
        ArgumentNullException.ThrowIfNull(destination);
        destination.Write(Encode(state));
    }

    internal byte[] Encode(PlayerAirwaySnapshot state)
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

    public PlayerAirwaySnapshot Decode(ReadOnlySpan<byte> payload)
    {
        int length = SaveEnvelope.Open(Key, identity, Bounds, payload);
        ReadOnlySpan<byte> body = payload.Slice(SaveEnvelope.HeaderBytes, length);
        SaveEnvelope.Verify(Key, payload, Fingerprint(identity.Seed, body));
        PayloadReader reader = new(body);
        PlayerAirwaySnapshot state = Read(ref reader);
        if (!reader.AtEnd)
            throw new InvalidOperationException($"{Key.Key} has trailing bytes after airway state.");
        Validate(state);
        return state;
    }

    private static void Validate(PlayerAirwaySnapshot state)
    {
        static void Refuse(string why) => throw new InvalidOperationException($"{Key.Key} holds {why}.");

        if (!double.IsFinite(state.ClockSeconds) || state.ClockSeconds < 0d)
            Refuse("an invalid clock time");
        if (state.Airway is null)
            Refuse("a missing airway state");

        IReadOnlyList<ActorId> submerged = state.Airway!.Submerged ?? throw new InvalidOperationException($"{Key.Key} holds a null submerged list.");
        if (submerged.Count > MaximumActors)
            Refuse("too many submerged actors");
        for (int i = 0; i < submerged.Count; i++)
        {
            if (submerged[i].Value == 0UL) Refuse("a zero submerged actor id");
            if (i > 0 && submerged[i - 1].Value >= submerged[i].Value) Refuse("submerged actors out of order or duplicated");
        }

        if (state.Airway.ActiveDrowning is IReadOnlyList<DrowningOf> active)
        {
            if (active.Count > MaximumActors)
                Refuse("too many active drowning entries");
            for (int i = 0; i < active.Count; i++)
            {
                DrowningOf entry = active[i];
                if (entry.Who.Value == 0UL) Refuse("a zero drowning actor id");
                if (i > 0 && active[i - 1].Who.Value >= entry.Who.Value) Refuse("active drowning actors out of order or duplicated");
                if (string.IsNullOrWhiteSpace(entry.Effect) || !PlayerAirway.IsKnownEffectSame(entry.Effect))
                    Refuse($"an unknown active drowning effect '{entry.Effect}'");
            }
        }

        if (state.PlayerCondition is ConditionState cond)
        {
            if (cond.Count < 0L) Refuse("a negative condition effect count");
            IReadOnlyList<EffectState> effects = cond.Effects ?? throw new InvalidOperationException($"{Key.Key} holds a null condition effects list.");
            if (effects.Count > MaximumEffects) Refuse("too many condition effects");
            for (int i = 0; i < effects.Count; i++)
            {
                EffectState effect = effects[i] ?? throw new InvalidOperationException($"{Key.Key} holds a null effect state.");
                if (string.IsNullOrWhiteSpace(effect.Kind) || !PlayerAirway.IsKnownEffectName(effect.Kind))
                    Refuse($"an unknown condition effect kind '{effect.Kind}'");
                if (effect.Number < 0L || effect.Number >= cond.Count)
                    Refuse("an effect number outside the condition count");
                if (i > 0 && effects[i - 1].Number >= effect.Number)
                    Refuse("condition effects out of order or duplicated");
                if (!double.IsFinite(effect.Strength) || effect.Strength <= 0d)
                    Refuse("an invalid effect strength");
                if (!double.IsFinite(effect.First) || effect.First <= 0d)
                    Refuse("an invalid effect initial strength");
                if (!double.IsFinite(effect.Begins) || effect.Begins < 0d)
                    Refuse("an invalid effect begin time");
                if (effect.Lasts is double lasts && (!double.IsFinite(lasts) || lasts <= 0d))
                    Refuse("an invalid effect duration");
                if (effect.Times < 0L)
                    Refuse("a negative effect trigger count");
                if (effect.By is ActorId by && by.Value == 0UL)
                    Refuse("a zero effect source actor id");
                if (effect.From is string from && (from.Length == 0 || Encoding.UTF8.GetByteCount(from) > MaximumTextBytes))
                    Refuse("an invalid effect source label");
                if (effect.WaitsSince is double waits && (!double.IsFinite(waits) || waits < 0d))
                    Refuse("an invalid effect wait timestamp");
                if (!double.IsFinite(effect.Taken) || effect.Taken < 0d)
                    Refuse("an invalid effect harm total");
            }

            if (cond.Gauges is IReadOnlyList<GaugeState> gauges)
            {
                if (gauges.Count > MaximumGauges) Refuse("too many condition gauges");
                for (int i = 0; i < gauges.Count; i++)
                {
                    GaugeState gauge = gauges[i] ?? throw new InvalidOperationException($"{Key.Key} holds a null gauge state.");
                    if (!string.Equals(gauge.Kind, PlayerAirway.AirGauge.Name, StringComparison.Ordinal))
                        Refuse($"an unknown airway gauge '{gauge.Kind}'");
                    if (i > 0 && string.CompareOrdinal(gauges[i - 1].Kind, gauge.Kind) >= 0)
                        Refuse("condition gauges out of order or duplicated");
                    if (!double.IsFinite(gauge.Amount) || gauge.Amount < 0d || gauge.Amount > SurvivalRules.MaximumBreathSeconds)
                        Refuse("an airway gauge amount out of range");
                    IReadOnlyList<string> marks = gauge.Marks ?? throw new InvalidOperationException($"{Key.Key} holds a null gauge marks list.");
                    if (marks.Count > MaximumMarks) Refuse("too many gauge marks");
                    for (int m = 0; m < marks.Count; m++)
                    {
                        if (!string.Equals(marks[m], PlayerAirway.AirDepleted.Name, StringComparison.Ordinal))
                            Refuse($"an unknown airway gauge mark '{marks[m]}'");
                        if (m > 0 && string.CompareOrdinal(marks[m - 1], marks[m]) >= 0)
                            Refuse("gauge marks out of order or duplicated");
                    }
                    if (gauge.QuietUntil is double quiet && (!double.IsFinite(quiet) || quiet < 0d))
                        Refuse("an invalid gauge quiet timestamp");
                    if (gauge.Asked is double asked && (!double.IsFinite(asked) || asked < 0d))
                        Refuse("an invalid gauge asked timestamp");
                    if (!double.IsFinite(gauge.Rate))
                        Refuse("a non-finite gauge rate");
                    if (gauge.Asked is null && gauge.Rate != 0d)
                        Refuse("a non-zero cached gauge rate without Asked timestamp");
                }
            }
        }
    }

    private static void Write(IBufferWriter<byte> into, PlayerAirwaySnapshot state)
    {
        WriteDouble(into, NormalizeZero(state.ClockSeconds));

        IReadOnlyList<ActorId> submerged = state.Airway.Submerged;
        WriteInt32(into, submerged.Count);
        foreach (ActorId who in submerged)
            WriteUInt64(into, who.Value);

        IReadOnlyList<DrowningOf>? active = state.Airway.ActiveDrowning;
        int activeCount = active?.Count ?? 0;
        WriteInt32(into, activeCount);
        if (active is not null)
        {
            foreach (DrowningOf entry in active)
            {
                WriteUInt64(into, entry.Who.Value);
                WriteText(into, entry.Effect);
            }
        }

        if (state.PlayerCondition is not ConditionState cond)
        {
            WriteByte(into, 0);
            return;
        }

        WriteByte(into, 1);
        WriteInt64(into, cond.Count);

        WriteInt32(into, cond.Effects.Count);
        foreach (EffectState effect in cond.Effects)
        {
            WriteText(into, effect.Kind);
            WriteInt64(into, effect.Number);
            WriteDouble(into, NormalizeZero(effect.Strength));
            WriteDouble(into, NormalizeZero(effect.First));
            WriteDouble(into, NormalizeZero(effect.Begins));
            EffectFlags flags =
                (effect.Lasts is not null ? EffectFlags.HasLasts : EffectFlags.None)
                | (effect.Begun ? EffectFlags.Begun : EffectFlags.None)
                | (effect.By is not null ? EffectFlags.HasBy : EffectFlags.None)
                | (effect.From is not null ? EffectFlags.HasFrom : EffectFlags.None)
                | (effect.WaitsSince is not null ? EffectFlags.HasWaitsSince : EffectFlags.None);
            WriteByte(into, (byte)flags);
            if (effect.Lasts is double lasts) WriteDouble(into, NormalizeZero(lasts));
            WriteInt64(into, effect.Times);
            if (effect.By is ActorId by) WriteUInt64(into, by.Value);
            if (effect.From is string from) WriteText(into, from);
            if (effect.WaitsSince is double waits) WriteDouble(into, NormalizeZero(waits));
            WriteDouble(into, NormalizeZero(effect.Taken));
        }

        IReadOnlyList<GaugeState>? gauges = cond.Gauges;
        int gaugeCount = gauges?.Count ?? 0;
        WriteInt32(into, gaugeCount);
        if (gauges is not null)
        {
            foreach (GaugeState gauge in gauges)
            {
                WriteText(into, gauge.Kind);
                WriteDouble(into, NormalizeZero(gauge.Amount));
                WriteInt32(into, gauge.Marks.Count);
                foreach (string mark in gauge.Marks)
                    WriteText(into, mark);
                GaugeFlags gFlags =
                    (gauge.QuietUntil is not null ? GaugeFlags.HasQuietUntil : GaugeFlags.None)
                    | (gauge.Asked is not null ? GaugeFlags.HasAsked : GaugeFlags.None);
                WriteByte(into, (byte)gFlags);
                if (gauge.QuietUntil is double quiet) WriteDouble(into, NormalizeZero(quiet));
                if (gauge.Asked is double asked) WriteDouble(into, NormalizeZero(asked));
                WriteDouble(into, NormalizeZero(gauge.Rate));
            }
        }
    }

    private static PlayerAirwaySnapshot Read(ref PayloadReader reader)
    {
        double clockSeconds = reader.Double();

        int submergedCount = reader.Count(MaximumActors);
        ActorId[] submerged = submergedCount == 0 ? [] : new ActorId[submergedCount];
        for (int i = 0; i < submergedCount; i++)
            submerged[i] = new ActorId(reader.UInt64());

        int activeCount = reader.Count(MaximumActors);
        DrowningOf[]? active = activeCount == 0 ? null : new DrowningOf[activeCount];
        for (int i = 0; i < activeCount; i++)
            active![i] = new DrowningOf(new ActorId(reader.UInt64()), reader.Text());

        AirwayState airway = new(submerged, active);

        bool hasCondition = reader.Bool();
        if (!hasCondition)
            return new PlayerAirwaySnapshot(clockSeconds, airway, null);

        long count = reader.Int64();
        int effectCount = reader.Count(MaximumEffects);
        EffectState[] effects = effectCount == 0 ? [] : new EffectState[effectCount];
        for (int i = 0; i < effectCount; i++)
        {
            string kind = reader.Text();
            long number = reader.Int64();
            double strength = reader.Double();
            double first = reader.Double();
            double begins = reader.Double();
            EffectFlags flags = (EffectFlags)reader.Byte();
            if ((flags & ~AllEffectFlags) != 0)
                throw new InvalidOperationException($"{Key.Key} holds unknown effect flags 0x{(byte)flags:X2}.");
            double? lasts = flags.HasFlag(EffectFlags.HasLasts) ? reader.Double() : null;
            long times = reader.Int64();
            ActorId? by = flags.HasFlag(EffectFlags.HasBy) ? new ActorId(reader.UInt64()) : null;
            string? from = flags.HasFlag(EffectFlags.HasFrom) ? reader.Text() : null;
            double? waitsSince = flags.HasFlag(EffectFlags.HasWaitsSince) ? reader.Double() : null;
            double taken = reader.Double();
            effects[i] = new EffectState(kind, number, strength, first, begins, lasts, times, flags.HasFlag(EffectFlags.Begun))
            {
                By = by,
                From = from,
                WaitsSince = waitsSince,
                Taken = taken,
            };
        }

        int gaugeCount = reader.Count(MaximumGauges);
        GaugeState[]? gauges = gaugeCount == 0 ? null : new GaugeState[gaugeCount];
        for (int i = 0; i < gaugeCount; i++)
        {
            string kind = reader.Text();
            double amount = reader.Double();
            int markCount = reader.Count(MaximumMarks);
            string[] marks = markCount == 0 ? [] : new string[markCount];
            for (int m = 0; m < markCount; m++)
                marks[m] = reader.Text();
            GaugeFlags gFlags = (GaugeFlags)reader.Byte();
            if ((gFlags & ~AllGaugeFlags) != 0)
                throw new InvalidOperationException($"{Key.Key} holds unknown gauge flags 0x{(byte)gFlags:X2}.");
            double? quietUntil = gFlags.HasFlag(GaugeFlags.HasQuietUntil) ? reader.Double() : null;
            double? asked = gFlags.HasFlag(GaugeFlags.HasAsked) ? reader.Double() : null;
            double rate = reader.Double();
            gauges![i] = new GaugeState(kind, amount, marks)
            {
                QuietUntil = quietUntil,
                Asked = asked,
                Rate = rate,
            };
        }

        ConditionState condition = new(count, effects, gauges);
        return new PlayerAirwaySnapshot(clockSeconds, airway, condition);
    }

    private static double NormalizeZero(double value) => value == 0d ? 0d : value;

    private static ulong Fingerprint(ulong seed, ReadOnlySpan<byte> payload)
    {
        SaveFingerprint hash = SaveFingerprint.Start(seed);
        hash.Mix((long)payload.Length);
        for (; payload.Length >= sizeof(ulong); payload = payload[sizeof(ulong)..])
            hash.Mix(BinaryPrimitives.ReadUInt64LittleEndian(payload));
        foreach (byte left in payload)
            hash.Mix((ulong)left);
        return hash.Value;
    }

    private static void WriteByte(IBufferWriter<byte> into, byte value)
    {
        into.GetSpan(1)[0] = value;
        into.Advance(1);
    }

    private static void WriteInt32(IBufferWriter<byte> into, int value)
    {
        BinaryPrimitives.WriteInt32LittleEndian(into.GetSpan(sizeof(int)), value);
        into.Advance(sizeof(int));
    }

    private static void WriteInt64(IBufferWriter<byte> into, long value)
    {
        BinaryPrimitives.WriteInt64LittleEndian(into.GetSpan(sizeof(long)), value);
        into.Advance(sizeof(long));
    }

    private static void WriteUInt64(IBufferWriter<byte> into, ulong value)
    {
        BinaryPrimitives.WriteUInt64LittleEndian(into.GetSpan(sizeof(ulong)), value);
        into.Advance(sizeof(ulong));
    }

    private static void WriteDouble(IBufferWriter<byte> into, double value)
    {
        BinaryPrimitives.WriteDoubleLittleEndian(into.GetSpan(sizeof(double)), value);
        into.Advance(sizeof(double));
    }

    private static void WriteText(IBufferWriter<byte> into, string value)
    {
        byte[] utf8 = Encoding.UTF8.GetBytes(value);
        if (utf8.Length > MaximumTextBytes)
            throw new InvalidOperationException($"{Key.Key} takes text of at most {MaximumTextBytes} bytes.");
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
            byte other => throw new InvalidOperationException($"{Key.Key} holds invalid boolean byte {other}."),
        };

        internal int Int32() => BinaryPrimitives.ReadInt32LittleEndian(Take(sizeof(int)));

        internal long Int64() => BinaryPrimitives.ReadInt64LittleEndian(Take(sizeof(long)));

        internal ulong UInt64() => BinaryPrimitives.ReadUInt64LittleEndian(Take(sizeof(ulong)));

        internal double Double() => BinaryPrimitives.ReadDoubleLittleEndian(Take(sizeof(double)));

        internal int Count(int max)
        {
            int count = Int32();
            return count >= 0 && count <= max && count <= remaining.Length
                ? count
                : throw new InvalidOperationException($"{Key.Key} holds invalid count {count}.");
        }

        internal string Text()
        {
            int length = Int32();
            if (length is < 0 or > MaximumTextBytes)
                throw new InvalidOperationException($"{Key.Key} holds invalid text length {length}.");
            return Encoding.UTF8.GetString(Take(length));
        }

        private ReadOnlySpan<byte> Take(int length)
        {
            if (length > remaining.Length)
                throw new InvalidOperationException($"{Key.Key} ended unexpectedly.");
            ReadOnlySpan<byte> taken = remaining[..length];
            remaining = remaining[length..];
            return taken;
        }
    }
}
