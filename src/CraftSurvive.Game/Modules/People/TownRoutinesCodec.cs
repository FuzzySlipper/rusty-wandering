using System.Buffers;
using System.Text;
using CraftSurvive.Game.Modules.World;
using Rusty.Engine.Persistence;
using RustyWorlds.Actors;
using RustyWorlds.Days;

namespace CraftSurvive.Game.Modules.People;

/// <summary>Persisted live <see cref="SetOut"/> errand record for one resident in the active settlement (#13422).</summary>
internal sealed record SavedErrandEntry(
    ActorId Who,
    string What,
    double SinceSeconds,
    string Activity,
    double UntilSeconds,
    string DestinationAnchorId,
    bool Indoors,
    string ReasonTag);

/// <summary>
/// Persisted living-world routine snapshot for <see cref="SaveManifest.TownRoutines"/> (#13422):
/// preserves <see cref="WeatherShelterState"/> (active-spell shelter retention), post-rain linger end timestamp,
/// and active <see cref="SetOut"/> errands cleanly across save/reload.
/// </summary>
internal sealed record TownRoutinesSnapshot(
    string? TownKey,
    WeatherShelterState WeatherShelter,
    double? LastBadWeatherEndedSeconds,
    IReadOnlyList<SavedErrandEntry> Errands)
{
    internal static TownRoutinesSnapshot Empty { get; } =
        new(null, new WeatherShelterState(null, []), null, []);

    internal bool IsEmpty =>
        string.IsNullOrEmpty(TownKey)
        && WeatherShelter.SpellSince is null
        && WeatherShelter.Sheltering.Count == 0
        && LastBadWeatherEndedSeconds is null
        && Errands.Count == 0;
}

/// <summary>
/// Strict fail-closed binary codec for <see cref="TownRoutinesSnapshot"/> under <see cref="SaveManifest.TownRoutines"/> (#13422),
/// sealed with <see cref="SaveEnvelope"/>.
/// </summary>
internal sealed class TownRoutinesCodec(SaveIdentity identity) : IProductStateCodec<TownRoutinesSnapshot>
{
    internal const int RecordBytes = 1;

    private const int MaxPayloadBytes = 64 * 1024;
    private const int MaxShelteringActors = 512;
    private const int MaxErrands = 256;
    private const int MaxStringBytes = 256;

    internal static SaveBounds Bounds { get; } = new(MaximumRecords: MaxPayloadBytes, RecordBytes: 1);

    private static SaveKey Key => SaveManifest.TownRoutines;

    public void Encode(in TownRoutinesSnapshot state, IBufferWriter<byte> destination)
    {
        ArgumentNullException.ThrowIfNull(destination);
        destination.Write(Encode(state));
    }

    internal byte[] Encode(TownRoutinesSnapshot state)
    {
        ArgumentNullException.ThrowIfNull(state);
        Validate(state);

        using MemoryStream payload = new();
        using (BinaryWriter w = new(payload, Encoding.UTF8, leaveOpen: true))
        {
            WriteOptionalString(w, state.TownKey);
            WriteOptionalDouble(w, state.WeatherShelter.SpellSince);
            w.Write(state.WeatherShelter.Sheltering.Count);
            for (int i = 0; i < state.WeatherShelter.Sheltering.Count; i++)
                w.Write(state.WeatherShelter.Sheltering[i].Value);

            WriteOptionalDouble(w, state.LastBadWeatherEndedSeconds);

            w.Write(state.Errands.Count);
            for (int i = 0; i < state.Errands.Count; i++)
            {
                SavedErrandEntry e = state.Errands[i];
                w.Write(e.Who.Value);
                WriteRequiredString(w, e.What);
                w.Write(e.SinceSeconds);
                WriteRequiredString(w, e.Activity);
                w.Write(e.UntilSeconds);
                WriteRequiredString(w, e.DestinationAnchorId);
                w.Write(e.Indoors);
                WriteRequiredString(w, e.ReasonTag);
            }
        }

        byte[] body = payload.ToArray();
        byte[] bytes = SaveEnvelope.Allocate(Key, identity, Bounds, body.Length);
        body.CopyTo(bytes.AsSpan(SaveEnvelope.HeaderBytes));
        SaveEnvelope.Seal(bytes, Fingerprint(identity.Seed, body));
        return bytes;
    }

    public TownRoutinesSnapshot Decode(ReadOnlySpan<byte> payload)
    {
        int length = SaveEnvelope.Open(Key, identity, Bounds, payload);
        ReadOnlySpan<byte> body = payload.Slice(SaveEnvelope.HeaderBytes, length);
        SaveEnvelope.Verify(Key, payload, Fingerprint(identity.Seed, body));

        using MemoryStream ms = new(body.ToArray(), writable: false);
        using BinaryReader r = new(ms, Encoding.UTF8, leaveOpen: true);

        string? townKey = ReadOptionalString(r, "town key");
        double? spellSince = ReadOptionalDouble(r, "weather shelter spellSince");
        int shelterCount = ReadCount(r, MaxShelteringActors, "sheltering actors");
        ActorId[] sheltering = new ActorId[shelterCount];
        for (int i = 0; i < shelterCount; i++)
            sheltering[i] = new ActorId(r.ReadUInt64());

        double? lastEnded = ReadOptionalDouble(r, "lastBadWeatherEndedSeconds");

        int errandCount = ReadCount(r, MaxErrands, "errands");
        SavedErrandEntry[] errands = new SavedErrandEntry[errandCount];
        for (int i = 0; i < errandCount; i++)
        {
            ActorId who = new(r.ReadUInt64());
            string what = ReadRequiredString(r, "errand name");
            double since = r.ReadDouble();
            string activity = ReadRequiredString(r, "errand activity");
            double until = r.ReadDouble();
            string destId = ReadRequiredString(r, "errand destination anchor");
            bool indoors = ReadBool(r, "errand indoors flag");
            string reasonTag = ReadRequiredString(r, "errand reason tag");
            errands[i] = new SavedErrandEntry(who, what, since, activity, until, destId, indoors, reasonTag);
        }

        if (ms.Position != ms.Length)
            throw new InvalidOperationException($"{Key.Key} has {ms.Length - ms.Position} unexpected trailing bytes.");

        TownRoutinesSnapshot snapshot = new(
            townKey,
            new WeatherShelterState(spellSince, sheltering),
            lastEnded,
            errands);
        Validate(snapshot);
        return snapshot;
    }

    private static void Validate(TownRoutinesSnapshot state)
    {
        if (state.WeatherShelter is null)
            throw new InvalidOperationException($"{Key.Key} holds a null WeatherShelterState.");
        if (state.WeatherShelter.Sheltering is null)
            throw new InvalidOperationException($"{Key.Key} holds a null sheltering list.");
        if (state.Errands is null)
            throw new InvalidOperationException($"{Key.Key} holds a null errands list.");

        if (state.TownKey is not null)
            ValidateRequiredString(state.TownKey, "town key");

        if (state.WeatherShelter.SpellSince is double since && !double.IsFinite(since))
            throw new InvalidOperationException($"{Key.Key} holds a non-finite weather shelter SpellSince.");
        if (state.LastBadWeatherEndedSeconds is double ended && !double.IsFinite(ended))
            throw new InvalidOperationException($"{Key.Key} holds a non-finite LastBadWeatherEndedSeconds.");

        if (state.WeatherShelter.Sheltering.Count > MaxShelteringActors)
            throw new InvalidOperationException($"{Key.Key} holds {state.WeatherShelter.Sheltering.Count} sheltering actors (max {MaxShelteringActors}).");

        ulong prevActor = 0;
        for (int i = 0; i < state.WeatherShelter.Sheltering.Count; i++)
        {
            ulong val = state.WeatherShelter.Sheltering[i].Value;
            if (val == 0)
                throw new InvalidOperationException($"{Key.Key} holds a zero sheltering ActorId.");
            if (i > 0 && val <= prevActor)
                throw new InvalidOperationException($"{Key.Key} sheltering ActorIds must be strictly ascending without duplicates.");
            prevActor = val;
        }

        if (state.Errands.Count > MaxErrands)
            throw new InvalidOperationException($"{Key.Key} holds {state.Errands.Count} errands (max {MaxErrands}).");

        HashSet<(ulong Who, string What)> seenErrands = [];
        for (int i = 0; i < state.Errands.Count; i++)
        {
            SavedErrandEntry e = state.Errands[i];
            if (e.Who.Value == 0)
                throw new InvalidOperationException($"{Key.Key} holds an errand with zero ActorId.");
            ValidateRequiredString(e.What, "errand name");
            ValidateRequiredString(e.Activity, "errand activity");
            ValidateRequiredString(e.DestinationAnchorId, "errand destination anchor");
            ValidateRequiredString(e.ReasonTag, "errand reason tag");
            if (!double.IsFinite(e.SinceSeconds) || !double.IsFinite(e.UntilSeconds) || e.UntilSeconds <= e.SinceSeconds)
                throw new InvalidOperationException($"{Key.Key} holds invalid errand timestamps for '{e.What}'.");
            if (!seenErrands.Add((e.Who.Value, e.What)))
                throw new InvalidOperationException($"{Key.Key} holds duplicate errand '{e.What}' for actor {e.Who.Value}.");
        }
    }

    private static void ValidateRequiredString(string value, string label)
    {
        if (string.IsNullOrWhiteSpace(value))
            throw new InvalidOperationException($"{Key.Key} holds an empty {label}.");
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
            w.Write((byte)0);
            return;
        }
        w.Write((byte)1);
        WriteRequiredString(w, value);
    }

    private static void WriteOptionalDouble(BinaryWriter w, double? value)
    {
        if (value is double d)
        {
            w.Write((byte)1);
            w.Write(d);
        }
        else
        {
            w.Write((byte)0);
        }
    }

    private static int ReadCount(BinaryReader r, int max, string label)
    {
        int count = r.ReadInt32();
        if (count < 0 || count > max)
            throw new InvalidOperationException($"{Key.Key} declares {count} {label} (max {max}).");
        return count;
    }

    private static string ReadRequiredString(BinaryReader r, string label)
    {
        int byteCount = r.ReadInt32();
        if (byteCount <= 0 || byteCount > MaxStringBytes)
            throw new InvalidOperationException($"{Key.Key} has invalid {label} length {byteCount}.");
        byte[] bytes = r.ReadBytes(byteCount);
        if (bytes.Length != byteCount)
            throw new InvalidOperationException($"{Key.Key} ended unexpectedly while reading {label}.");
        string decoded = Encoding.UTF8.GetString(bytes);
        if (string.IsNullOrWhiteSpace(decoded))
            throw new InvalidOperationException($"{Key.Key} holds a blank {label}.");
        return decoded;
    }

    private static string? ReadOptionalString(BinaryReader r, string label) => ReadBool(r, $"{label} presence")
        ? ReadRequiredString(r, label)
        : null;

    private static double? ReadOptionalDouble(BinaryReader r, string label) => ReadBool(r, $"{label} presence")
        ? r.ReadDouble()
        : null;

    private static bool ReadBool(BinaryReader r, string label) => r.ReadByte() switch
    {
        0 => false,
        1 => true,
        byte other => throw new InvalidOperationException($"{Key.Key} has invalid boolean byte {other} for {label}."),
    };

    private static ulong Fingerprint(ulong seed, ReadOnlySpan<byte> body)
    {
        SaveFingerprint hash = SaveFingerprint.Start(seed);
        hash.Mix((ulong)body.Length);
        for (int i = 0; i < body.Length; i++)
            hash.Mix(body[i]);
        return hash.Value;
    }
}
