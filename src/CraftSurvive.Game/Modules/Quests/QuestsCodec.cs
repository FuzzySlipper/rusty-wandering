using System.Buffers;
using System.Text;
using CraftSurvive.Game.Modules.World;
using Rusty.Engine.Persistence;
using RustyWorlds.Questing;
using RustyWorlds.Time;

namespace CraftSurvive.Game.Modules.Quests;

/// <summary>
/// Complete persisted snapshot for <see cref="SaveManifest.Quests"/> (#13247):
/// the quest <see cref="ClockState"/>, <see cref="QuestsState"/> from <see cref="RustyWorlds.Questing.Quests.Read"/>,
/// per-ask frontier context (<see cref="FrontierAskState"/>), and plain-prose Journal field notes (<see cref="FrontierAskNote"/>).
/// </summary>
internal sealed record QuestsSaveSnapshot(
    ClockState Clock,
    QuestsState Quests,
    IReadOnlyList<FrontierAskState> Asks,
    IReadOnlyList<FrontierAskNote> Notes)
{
    internal static QuestsSaveSnapshot Empty(double now) =>
        new(new ClockState(now), new QuestsState(0L, []), [], []);
}

/// <summary>
/// Strict fail-closed binary codec for <see cref="QuestsSaveSnapshot"/> sealed under
/// <see cref="SaveManifest.Quests"/> with <see cref="SaveEnvelope"/> integrity checks (#13247).
/// </summary>
internal sealed class QuestsCodec(SaveIdentity identity) : IProductStateCodec<QuestsSaveSnapshot>
{
    private const int MaxPayloadBytes = 512 * 1024;
    private const int MaxPassages = 32;
    private const int MaxQuests = 512;
    private const int MaxStepsPerQuest = 64;
    private const int MaxAsks = 512;
    private const int MaxNotes = 512;
    private const int MaxStringBytes = 2048;

    internal static SaveBounds Bounds { get; } = new(MaximumRecords: MaxPayloadBytes, RecordBytes: 1);

    private static SaveKey Key => SaveManifest.Quests;

    public void Encode(in QuestsSaveSnapshot state, IBufferWriter<byte> destination)
    {
        ArgumentNullException.ThrowIfNull(destination);
        destination.Write(Encode(state));
    }

    internal byte[] Encode(QuestsSaveSnapshot state)
    {
        ArgumentNullException.ThrowIfNull(state);
        Validate(state);

        using MemoryStream payload = new();
        using (BinaryWriter w = new(payload, Encoding.UTF8, leaveOpen: true))
        {
            WriteClockState(w, state.Clock);
            WriteQuestsState(w, state.Quests);

            FrontierAskState[] asks = [.. state.Asks.OrderBy(a => a.QuestName, StringComparer.Ordinal)];
            w.Write(asks.Length);
            foreach (FrontierAskState ask in asks)
            {
                WriteString(w, ask.QuestName);
                WriteString(w, ask.OriginTownKey);
                WriteString(w, ask.OriginTownName);
                WriteString(w, ask.OriginService);
                WriteString(w, ask.AskerName);
                WriteString(w, ask.DestinationTownKey);
                WriteString(w, ask.DestinationTownName);
                WriteString(w, ask.DispatchName);
                w.Write(ask.DeadlineSeconds);
                w.Write((byte)ask.Answer);
                WriteNullableDouble(w, ask.AnsweredAtSeconds);
                w.Write(ask.DeliveryHandedOver);
                w.Write(ask.AskerInformed);
            }

            w.Write(state.Notes.Count);
            foreach (FrontierAskNote note in state.Notes)
            {
                WriteString(w, note.Id);
                WriteString(w, note.QuestName);
                WriteString(w, note.Heading);
                WriteString(w, note.Speaker);
                w.Write(note.RecordedAtSeconds);
                WriteString(w, note.Body);
                w.Write(note.Settled);
            }
        }

        byte[] body = payload.ToArray();
        byte[] bytes = SaveEnvelope.Allocate(Key, identity, Bounds, body.Length);
        body.CopyTo(bytes.AsSpan(SaveEnvelope.HeaderBytes));
        SaveEnvelope.Seal(bytes, Fingerprint(identity.Seed, body));
        return bytes;
    }

    public QuestsSaveSnapshot Decode(ReadOnlySpan<byte> payload)
    {
        int length = SaveEnvelope.Open(Key, identity, Bounds, payload);
        ReadOnlySpan<byte> body = payload.Slice(SaveEnvelope.HeaderBytes, length);
        SaveEnvelope.Verify(Key, payload, Fingerprint(identity.Seed, body));

        using MemoryStream ms = new(body.ToArray(), writable: false);
        using BinaryReader r = new(ms, Encoding.UTF8, leaveOpen: true);

        ClockState clock = ReadClockState(r);
        QuestsState quests = ReadQuestsState(r);

        int askCount = ReadCount(r, MaxAsks, "asks");
        List<FrontierAskState> asks = new(askCount);
        for (int i = 0; i < askCount; i++)
        {
            asks.Add(new FrontierAskState(
                QuestName: ReadRequiredString(r, "ask quest name"),
                OriginTownKey: ReadRequiredString(r, "ask origin town key"),
                OriginTownName: ReadRequiredString(r, "ask origin town name"),
                OriginService: ReadRequiredString(r, "ask origin service"),
                AskerName: ReadRequiredString(r, "ask asker name"),
                DestinationTownKey: ReadRequiredString(r, "ask destination town key"),
                DestinationTownName: ReadRequiredString(r, "ask destination town name"),
                DispatchName: ReadRequiredString(r, "ask dispatch name"),
                DeadlineSeconds: ReadFiniteDouble(r, "ask deadline"),
                Answer: ReadAskAnswer(r),
                AnsweredAtSeconds: ReadNullableFiniteDouble(r, "ask answeredAt"),
                DeliveryHandedOver: ReadBool(r, "ask delivered"),
                AskerInformed: ReadBool(r, "ask informed")));
        }

        int noteCount = ReadCount(r, MaxNotes, "notes");
        List<FrontierAskNote> notes = new(noteCount);
        for (int i = 0; i < noteCount; i++)
        {
            notes.Add(new FrontierAskNote(
                Id: ReadRequiredString(r, "note id"),
                QuestName: ReadRequiredString(r, "note quest name"),
                Heading: ReadRequiredString(r, "note heading"),
                Speaker: ReadString(r, "note speaker"),
                RecordedAtSeconds: ReadFiniteDouble(r, "note recorded at"),
                Body: ReadRequiredString(r, "note body"),
                Settled: ReadBool(r, "note settled")));
        }

        if (ms.Position != ms.Length)
            throw new InvalidOperationException($"{Key.Key} contains trailing bytes.");

        QuestsSaveSnapshot decoded = new(clock, quests, asks, notes);
        Validate(decoded);
        return decoded;
    }

    private static void Validate(QuestsSaveSnapshot state)
    {
        if (state.Clock is null || !double.IsFinite(state.Clock.Now) || !double.IsFinite(state.Clock.Played) || state.Clock.Played < 0d)
            throw new InvalidOperationException($"{Key.Key} holds an invalid ClockState.");
        if (state.Clock.Passages.Count > MaxPassages)
            throw new InvalidOperationException($"{Key.Key} exceeds clock passage bounds.");
        foreach (PassageState p in state.Clock.Passages)
        {
            ValidateString(p.Doing, required: true, "passage doing");
            if (!double.IsFinite(p.Began) || !double.IsFinite(p.Waited) || p.Waited < 0d
                || (p.Length is double len && (!double.IsFinite(len) || len < 0d))
                || (p.WaitingSince is double ws && !double.IsFinite(ws)))
                throw new InvalidOperationException($"{Key.Key} holds an invalid PassageState.");
        }
        if (state.Clock.StoppedBy is Interruption stopped)
        {
            ValidateString(stopped.By, required: false, "stoppedBy by");
            ValidateString(stopped.Why, required: false, "stoppedBy why");
        }

        if (state.Quests is null || state.Quests.Taken < 0 || state.Quests.Quests.Count > MaxQuests)
            throw new InvalidOperationException($"{Key.Key} holds an invalid QuestsState.");

        HashSet<string> questNames = new(StringComparer.Ordinal);
        foreach (QuestState q in state.Quests.Quests)
        {
            ValidateString(q.Name, required: true, "quest name");
            if (!questNames.Add(q.Name))
                throw new InvalidOperationException($"{Key.Key} duplicates quest '{q.Name}'.");
            ValidateString(q.Kind, required: true, "quest kind");
            if (!double.IsFinite(q.Began))
                throw new InvalidOperationException($"{Key.Key} quest '{q.Name}' has non-finite Began.");
            if (q.Waits.Count > MaxStepsPerQuest || q.Limits.Count > MaxStepsPerQuest || q.Came.Count > MaxStepsPerQuest)
                throw new InvalidOperationException($"{Key.Key} quest '{q.Name}' exceeds step bounds.");
            foreach (QuestWaits wait in q.Waits)
            {
                ValidateString(wait.Name, required: true, "wait name");
                if (!double.IsFinite(wait.Since))
                    throw new InvalidOperationException($"{Key.Key} wait '{wait.Name}' has non-finite Since.");
            }
            foreach (QuestRuns limit in q.Limits)
            {
                ValidateString(limit.Name, required: true, "limit name");
                if (!double.IsFinite(limit.Until) || !double.IsFinite(limit.Since))
                    throw new InvalidOperationException($"{Key.Key} limit '{limit.Name}' has non-finite timestamps.");
            }
            foreach (QuestCame came in q.Came)
            {
                ValidateString(came.Name, required: true, "came name");
                if (!double.IsFinite(came.At))
                    throw new InvalidOperationException($"{Key.Key} came '{came.Name}' has non-finite At.");
            }
            if (q.End is not null) ValidateString(q.End, required: true, "quest end");
            if (q.EndedAt is double endedAt && !double.IsFinite(endedAt))
                throw new InvalidOperationException($"{Key.Key} quest '{q.Name}' has non-finite EndedAt.");
            if (q.Fault is not null) ValidateString(q.Fault, required: true, "quest fault");
            if (q.Asker is not null) ValidateString(q.Asker, required: true, "quest asker");
            if (q.AskedAt is double askedAt && !double.IsFinite(askedAt))
                throw new InvalidOperationException($"{Key.Key} quest '{q.Name}' has non-finite AskedAt.");
            if (!Enum.IsDefined(q.Answer))
                throw new InvalidOperationException($"{Key.Key} quest '{q.Name}' has unknown QuestAnswer {q.Answer}.");
            if (q.AnsweredAt is double answeredAt && !double.IsFinite(answeredAt))
                throw new InvalidOperationException($"{Key.Key} quest '{q.Name}' has non-finite AnsweredAt.");
        }

        if (state.Asks.Count > MaxAsks)
            throw new InvalidOperationException($"{Key.Key} exceeds ask bounds.");
        HashSet<string> askNames = new(StringComparer.Ordinal);
        foreach (FrontierAskState ask in state.Asks)
        {
            ValidateString(ask.QuestName, required: true, "ask quest name");
            if (!askNames.Add(ask.QuestName))
                throw new InvalidOperationException($"{Key.Key} duplicates ask '{ask.QuestName}'.");
            ValidateString(ask.OriginTownKey, required: true, "ask origin town key");
            ValidateString(ask.OriginTownName, required: true, "ask origin town name");
            ValidateString(ask.OriginService, required: true, "ask origin service");
            ValidateString(ask.AskerName, required: true, "ask asker name");
            ValidateString(ask.DestinationTownKey, required: true, "ask destination town key");
            ValidateString(ask.DestinationTownName, required: true, "ask destination town name");
            ValidateString(ask.DispatchName, required: true, "ask dispatch name");
            if (!double.IsFinite(ask.DeadlineSeconds) || ask.DeadlineSeconds < 0d)
                throw new InvalidOperationException($"{Key.Key} ask '{ask.QuestName}' has invalid deadline {ask.DeadlineSeconds}.");
            if (!Enum.IsDefined(ask.Answer))
                throw new InvalidOperationException($"{Key.Key} ask '{ask.QuestName}' has invalid answer {ask.Answer}.");
            if (ask.AnsweredAtSeconds is double ansAt && !double.IsFinite(ansAt))
                throw new InvalidOperationException($"{Key.Key} ask '{ask.QuestName}' has non-finite AnsweredAtSeconds.");
        }

        if (state.Notes.Count > MaxNotes)
            throw new InvalidOperationException($"{Key.Key} exceeds note bounds.");
        HashSet<string> noteIds = new(StringComparer.Ordinal);
        foreach (FrontierAskNote note in state.Notes)
        {
            ValidateString(note.Id, required: true, "note id");
            if (!noteIds.Add(note.Id))
                throw new InvalidOperationException($"{Key.Key} duplicates note '{note.Id}'.");
            ValidateString(note.QuestName, required: true, "note quest name");
            ValidateString(note.Heading, required: true, "note heading");
            ValidateString(note.Speaker, required: false, "note speaker");
            ValidateString(note.Body, required: true, "note body");
            if (!double.IsFinite(note.RecordedAtSeconds))
                throw new InvalidOperationException($"{Key.Key} note '{note.Id}' has non-finite timestamp.");
        }
    }

    private static void WriteClockState(BinaryWriter w, ClockState clock)
    {
        w.Write(clock.Now);
        w.Write(clock.Played);
        w.Write(clock.Passages.Count);
        foreach (PassageState p in clock.Passages)
        {
            WriteString(w, p.Doing);
            w.Write(p.Began);
            WriteNullableDouble(w, p.Length);
            w.Write(p.Waited);
            WriteNullableDouble(w, p.WaitingSince);
            w.Write(p.Inside);
        }
        w.Write(clock.StoppedBy.HasValue);
        if (clock.StoppedBy is Interruption stopped)
        {
            WriteString(w, stopped.By);
            WriteString(w, stopped.Why);
        }
    }

    private static ClockState ReadClockState(BinaryReader r)
    {
        double now = ReadFiniteDouble(r, "clock now");
        double played = ReadFiniteDouble(r, "clock played");
        int passageCount = ReadCount(r, MaxPassages, "clock passages");
        List<PassageState> passages = new(passageCount);
        for (int i = 0; i < passageCount; i++)
        {
            string doing = ReadRequiredString(r, "passage doing");
            double began = ReadFiniteDouble(r, "passage began");
            double? length = ReadNullableFiniteDouble(r, "passage length");
            double waited = ReadFiniteDouble(r, "passage waited");
            double? waitingSince = ReadNullableFiniteDouble(r, "passage waitingSince");
            bool inside = ReadBool(r, "passage inside");
            passages.Add(new PassageState(doing, began, length, waited, waitingSince, inside));
        }

        Interruption? stoppedBy = null;
        if (ReadBool(r, "clock hasStoppedBy"))
            stoppedBy = new Interruption(ReadString(r, "stoppedBy by"), ReadString(r, "stoppedBy why"));

        return new ClockState(now, played) { Passages = passages, StoppedBy = stoppedBy };
    }

    private static void WriteQuestsState(BinaryWriter w, QuestsState quests)
    {
        w.Write(quests.Taken);
        w.Write(quests.Quests.Count);
        foreach (QuestState q in quests.Quests)
        {
            WriteString(w, q.Name);
            WriteString(w, q.Kind);
            w.Write(q.Began);

            w.Write(q.Waits.Count);
            foreach (QuestWaits wait in q.Waits)
            {
                WriteString(w, wait.Name);
                w.Write(wait.Since);
                w.Write(wait.Asks);
            }

            w.Write(q.Limits.Count);
            foreach (QuestRuns limit in q.Limits)
            {
                WriteString(w, limit.Name);
                w.Write(limit.Until);
                w.Write(limit.Since);
            }

            w.Write(q.Came.Count);
            foreach (QuestCame came in q.Came)
            {
                WriteString(w, came.Name);
                w.Write(came.At);
            }

            WriteNullableString(w, q.End);
            WriteNullableDouble(w, q.EndedAt);
            WriteNullableString(w, q.Fault);
            WriteNullableString(w, q.Asker);
            WriteNullableDouble(w, q.AskedAt);
            w.Write((byte)q.Answer);
            WriteNullableDouble(w, q.AnsweredAt);
        }
    }

    private static QuestsState ReadQuestsState(BinaryReader r)
    {
        long taken = r.ReadInt64();
        if (taken < 0)
            throw new InvalidOperationException($"{Key.Key} taken count {taken} is negative.");
        int count = ReadCount(r, MaxQuests, "quests");
        List<QuestState> list = new(count);
        for (int i = 0; i < count; i++)
        {
            string name = ReadRequiredString(r, "quest name");
            string kind = ReadRequiredString(r, "quest kind");
            double began = ReadFiniteDouble(r, "quest began");

            int waitCount = ReadCount(r, MaxStepsPerQuest, "quest waits");
            List<QuestWaits> waits = new(waitCount);
            for (int j = 0; j < waitCount; j++)
                waits.Add(new QuestWaits(ReadRequiredString(r, "wait name"), ReadFiniteDouble(r, "wait since"), ReadBool(r, "wait asks")));

            int limitCount = ReadCount(r, MaxStepsPerQuest, "quest limits");
            List<QuestRuns> limits = new(limitCount);
            for (int j = 0; j < limitCount; j++)
                limits.Add(new QuestRuns(ReadRequiredString(r, "limit name"), ReadFiniteDouble(r, "limit until"), ReadFiniteDouble(r, "limit since")));

            int cameCount = ReadCount(r, MaxStepsPerQuest, "quest came");
            List<QuestCame> came = new(cameCount);
            for (int j = 0; j < cameCount; j++)
                came.Add(new QuestCame(ReadRequiredString(r, "came name"), ReadFiniteDouble(r, "came at")));

            string? end = ReadNullableString(r, "quest end");
            double? endedAt = ReadNullableFiniteDouble(r, "quest endedAt");
            string? fault = ReadNullableString(r, "quest fault");
            string? asker = ReadNullableString(r, "quest asker");
            double? askedAt = ReadNullableFiniteDouble(r, "quest askedAt");
            QuestAnswer answer = ReadQuestAnswer(r);
            double? answeredAt = ReadNullableFiniteDouble(r, "quest answeredAt");

            list.Add(new QuestState(name, kind, began)
            {
                Waits = waits,
                Limits = limits,
                Came = came,
                End = end,
                EndedAt = endedAt,
                Fault = fault,
                Asker = asker,
                AskedAt = askedAt,
                Answer = answer,
                AnsweredAt = answeredAt,
            });
        }
        return new QuestsState(taken, list);
    }

    private static QuestAnswer ReadQuestAnswer(BinaryReader r)
    {
        byte raw = r.ReadByte();
        QuestAnswer answer = (QuestAnswer)raw;
        if (!Enum.IsDefined(answer))
            throw new InvalidOperationException($"{Key.Key} has unknown QuestAnswer {raw}.");
        return answer;
    }

    private static FrontierAskAnswer ReadAskAnswer(BinaryReader r)
    {
        byte raw = r.ReadByte();
        FrontierAskAnswer answer = (FrontierAskAnswer)raw;
        if (!Enum.IsDefined(answer))
            throw new InvalidOperationException($"{Key.Key} has unknown FrontierAskAnswer {raw}.");
        return answer;
    }

    private static void WriteString(BinaryWriter w, string value)
    {
        byte[] utf8 = Encoding.UTF8.GetBytes(value);
        if (utf8.Length > MaxStringBytes)
            throw new InvalidOperationException($"{Key.Key} string exceeds {MaxStringBytes} UTF-8 bytes.");
        w.Write(utf8.Length);
        w.Write(utf8);
    }

    private static void WriteNullableString(BinaryWriter w, string? value)
    {
        w.Write(value is not null);
        if (value is not null) WriteString(w, value);
    }

    private static void WriteNullableDouble(BinaryWriter w, double? value)
    {
        w.Write(value.HasValue);
        if (value is double d) w.Write(d);
    }

    private static string ReadString(BinaryReader r, string field)
    {
        int len = r.ReadInt32();
        if (len < 0 || len > MaxStringBytes)
            throw new InvalidOperationException($"{Key.Key} {field} length {len} is out of bounds.");
        if (len == 0) return string.Empty;
        byte[] bytes = r.ReadBytes(len);
        if (bytes.Length != len)
            throw new InvalidOperationException($"{Key.Key} truncated reading {field}.");
        return Encoding.UTF8.GetString(bytes);
    }

    private static string ReadRequiredString(BinaryReader r, string field)
    {
        string value = ReadString(r, field);
        if (string.IsNullOrWhiteSpace(value))
            throw new InvalidOperationException($"{Key.Key} {field} must not be empty.");
        return value;
    }

    private static string? ReadNullableString(BinaryReader r, string field) =>
        ReadBool(r, $"has {field}") ? ReadString(r, field) : null;

    private static double ReadFiniteDouble(BinaryReader r, string field)
    {
        double v = r.ReadDouble();
        if (!double.IsFinite(v))
            throw new InvalidOperationException($"{Key.Key} {field} is non-finite.");
        return v;
    }

    private static double? ReadNullableFiniteDouble(BinaryReader r, string field) =>
        ReadBool(r, $"has {field}") ? ReadFiniteDouble(r, field) : null;

    private static int ReadCount(BinaryReader r, int max, string field)
    {
        int count = r.ReadInt32();
        if (count < 0 || count > max)
            throw new InvalidOperationException($"{Key.Key} {field} count {count} exceeds {max}.");
        return count;
    }

    private static bool ReadBool(BinaryReader r, string field) => r.ReadByte() switch
    {
        0 => false,
        1 => true,
        byte bad => throw new InvalidOperationException($"{Key.Key} {field} has invalid boolean {bad}."),
    };

    private static void ValidateString(string value, bool required, string field)
    {
        if (value is null)
            throw new InvalidOperationException($"{Key.Key} {field} must not be null.");
        if (required && string.IsNullOrWhiteSpace(value))
            throw new InvalidOperationException($"{Key.Key} {field} must not be empty.");
        if (Encoding.UTF8.GetByteCount(value) > MaxStringBytes)
            throw new InvalidOperationException($"{Key.Key} {field} exceeds {MaxStringBytes} UTF-8 bytes.");
    }

    private static ulong Fingerprint(ulong seed, ReadOnlySpan<byte> payload)
    {
        SaveFingerprint hash = SaveFingerprint.Start(seed);
        for (int i = 0; i < payload.Length; i++)
            hash.Mix((ulong)payload[i]);
        return hash.Value;
    }
}
