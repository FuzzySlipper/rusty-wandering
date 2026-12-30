using System.Buffers;
using System.Numerics;
using System.Text;
using CraftSurvive.Game.Modules.World;
using Rusty.Engine.Persistence;
using RustyWorlds.Actors;
using RustyWorlds.Containers;
using RustyWorlds.Handling;

namespace CraftSurvive.Game.Modules.Inventory;

/// <summary>Where a live followed item currently sits for persistence across reloads (#13247).</summary>
internal enum FollowedBindingLocation : byte
{
    PackSlot = 0,
    WornSlot = 1,
    Sled = 2,
    WorldContainer = 3,
    ShopShelf = 4,
}

/// <summary>
/// Persisted live binding associating a followed item's provenance name (<see cref="Histories"/>) with
/// the container slot/item that holds it on reload (#13247).
/// </summary>
internal sealed record SavedFollowedBinding(
    string Name,
    FollowedBindingLocation Location,
    string ContainerId,
    int SlotIndex,
    int ItemCode,
    bool IsUnique);

/// <summary>
/// Complete persisted snapshot for <see cref="SaveManifest.ItemHistories"/> (#13247):
/// every <see cref="History"/> from <see cref="Histories.Read"/> plus every live followed item binding
/// across pack, worn gear, sled, world containers, and shop counters.
/// </summary>
internal sealed record ItemHistoriesSnapshot(
    IReadOnlyList<History> Histories,
    IReadOnlyList<SavedFollowedBinding> Bindings)
{
    internal static ItemHistoriesSnapshot Empty { get; } = new([], []);
}

/// <summary>
/// Strict fail-closed binary codec for <see cref="ItemHistoriesSnapshot"/> sealed under
/// <see cref="SaveManifest.ItemHistories"/> with <see cref="SaveEnvelope"/> integrity checks (#13247).
/// </summary>
internal sealed class ItemHistoriesCodec(SaveIdentity identity) : IProductStateCodec<ItemHistoriesSnapshot>
{
    private const int MaxPayloadBytes = 512 * 1024;
    private const int MaxHistories = 2_048;
    private const int MaxLinesPerHistory = 128;
    private const int MaxBindings = 2_048;
    private const int MaxStringBytes = 512;

    private const byte FlagIsEnd = 1 << 0;
    private const byte FlagHasIn = 1 << 1;
    private const byte FlagHasInName = 1 << 2;
    private const byte FlagHasWhere = 1 << 3;
    private const byte FlagHasWhereName = 1 << 4;
    private const byte FlagHasBy = 1 << 5;
    private const byte FlagHasByName = 1 << 6;
    private const byte FlagHasBecause = 1 << 7;

    internal static SaveBounds Bounds { get; } = new(MaximumRecords: MaxPayloadBytes, RecordBytes: 1);

    private static SaveKey Key => SaveManifest.ItemHistories;

    public void Encode(in ItemHistoriesSnapshot state, IBufferWriter<byte> destination)
    {
        ArgumentNullException.ThrowIfNull(destination);
        destination.Write(Encode(state));
    }

    internal byte[] Encode(ItemHistoriesSnapshot state)
    {
        ArgumentNullException.ThrowIfNull(state);
        Validate(state);

        History[] histories = [.. state.Histories.OrderBy(h => h.Name, StringComparer.Ordinal)];
        SavedFollowedBinding[] bindings =
        [
            .. state.Bindings
                .OrderBy(b => b.Name, StringComparer.Ordinal)
                .ThenBy(b => (byte)b.Location)
                .ThenBy(b => b.ContainerId, StringComparer.Ordinal)
                .ThenBy(b => b.SlotIndex),
        ];

        using MemoryStream payload = new();
        using (BinaryWriter w = new(payload, Encoding.UTF8, leaveOpen: true))
        {
            w.Write(histories.Length);
            foreach (History h in histories)
            {
                WriteString(w, h.Name);
                w.Write(h.Missing);
                w.Write(h.IsAwaited);
                w.Write(h.Lines.Count);
                foreach (Happened line in h.Lines)
                    WriteHappened(w, line);
            }

            w.Write(bindings.Length);
            foreach (SavedFollowedBinding b in bindings)
            {
                WriteString(w, b.Name);
                w.Write((byte)b.Location);
                WriteString(w, b.ContainerId);
                w.Write(b.SlotIndex);
                w.Write(b.ItemCode);
                w.Write(b.IsUnique);
            }
        }

        byte[] body = payload.ToArray();
        byte[] bytes = SaveEnvelope.Allocate(Key, identity, Bounds, body.Length);
        body.CopyTo(bytes.AsSpan(SaveEnvelope.HeaderBytes));
        SaveEnvelope.Seal(bytes, Fingerprint(identity.Seed, body));
        return bytes;
    }

    public ItemHistoriesSnapshot Decode(ReadOnlySpan<byte> payload)
    {
        int length = SaveEnvelope.Open(Key, identity, Bounds, payload);
        ReadOnlySpan<byte> body = payload.Slice(SaveEnvelope.HeaderBytes, length);
        SaveEnvelope.Verify(Key, payload, Fingerprint(identity.Seed, body));

        using MemoryStream ms = new(body.ToArray(), writable: false);
        using BinaryReader r = new(ms, Encoding.UTF8, leaveOpen: true);

        int historyCount = ReadCount(r, MaxHistories, "histories");
        List<History> histories = new(historyCount);
        HashSet<string> seenNames = new(StringComparer.Ordinal);
        for (int i = 0; i < historyCount; i++)
        {
            string name = ReadRequiredString(r, "history name");
            if (!seenNames.Add(name))
                throw new InvalidOperationException($"{Key.Key} holds duplicate history '{name}'.");
            int missing = r.ReadInt32();
            if (missing < 0)
                throw new InvalidOperationException($"{Key.Key} history '{name}' has negative missing count {missing}.");
            bool awaited = ReadBool(r, "history awaited");
            int lineCount = ReadCount(r, MaxLinesPerHistory, "history lines");
            if (lineCount < 1)
                throw new InvalidOperationException($"{Key.Key} history '{name}' has no lines.");
            List<Happened> lines = new(lineCount);
            for (int l = 0; l < lineCount; l++)
                lines.Add(ReadHappened(r));
            histories.Add(new History(name, lines) { Missing = missing, IsAwaited = awaited });
        }

        int bindingCount = ReadCount(r, MaxBindings, "bindings");
        List<SavedFollowedBinding> bindings = new(bindingCount);
        HashSet<string> seenBindings = new(StringComparer.Ordinal);
        for (int i = 0; i < bindingCount; i++)
        {
            string name = ReadRequiredString(r, "binding name");
            if (!seenBindings.Add(name))
                throw new InvalidOperationException($"{Key.Key} holds duplicate binding '{name}'.");
            byte rawLoc = r.ReadByte();
            if (rawLoc > (byte)FollowedBindingLocation.ShopShelf)
                throw new InvalidOperationException($"{Key.Key} binding '{name}' has unknown location {rawLoc}.");
            string containerId = ReadString(r, "binding container id");
            int slotIndex = r.ReadInt32();
            int itemCode = r.ReadInt32();
            bool isUnique = ReadBool(r, "binding unique");
            bindings.Add(new SavedFollowedBinding(name, (FollowedBindingLocation)rawLoc, containerId, slotIndex, itemCode, isUnique));
        }

        if (ms.Position != ms.Length)
            throw new InvalidOperationException($"{Key.Key} contains trailing bytes.");

        ItemHistoriesSnapshot decoded = new(histories, bindings);
        Validate(decoded);
        return decoded;
    }

    private static void Validate(ItemHistoriesSnapshot state)
    {
        if (state.Histories.Count > MaxHistories)
            throw new InvalidOperationException($"{Key.Key} holds {state.Histories.Count} histories (max {MaxHistories}).");
        if (state.Bindings.Count > MaxBindings)
            throw new InvalidOperationException($"{Key.Key} holds {state.Bindings.Count} bindings (max {MaxBindings}).");

        HashSet<string> names = new(StringComparer.Ordinal);
        foreach (History h in state.Histories)
        {
            ValidateString(h.Name, required: true, "history name");
            if (!names.Add(h.Name))
                throw new InvalidOperationException($"{Key.Key} holds duplicate history '{h.Name}'.");
            if (h.Missing < 0)
                throw new InvalidOperationException($"{Key.Key} history '{h.Name}' has negative missing count.");
            if (h.Lines.Count is < 1 or > MaxLinesPerHistory)
                throw new InvalidOperationException($"{Key.Key} history '{h.Name}' has invalid line count {h.Lines.Count}.");
            foreach (Happened line in h.Lines)
            {
                ValidateString(line.What, required: true, "happened what");
                if (!double.IsFinite(line.At))
                    throw new InvalidOperationException($"{Key.Key} history '{h.Name}' has non-finite timestamp.");
                if (line.In is Holder holder && holder.Thing is not null)
                    ValidateString(holder.Thing, required: false, "holder thing");
                if (line.InName is not null) ValidateString(line.InName, required: false, "in name");
                if (line.Where is Spot spot)
                {
                    ValidateString(spot.Place, required: true, "spot place");
                    if (!IsFinite(spot.Feet) || !IsFinite(spot.Turn))
                        throw new InvalidOperationException($"{Key.Key} history '{h.Name}' has non-finite spot.");
                }
                if (line.WhereName is not null) ValidateString(line.WhereName, required: false, "where name");
                if (line.ByName is not null) ValidateString(line.ByName, required: false, "by name");
                if (line.Because is not null) ValidateString(line.Because, required: false, "because");
            }
        }

        HashSet<string> boundNames = new(StringComparer.Ordinal);
        foreach (SavedFollowedBinding b in state.Bindings)
        {
            ValidateString(b.Name, required: true, "binding name");
            if (!boundNames.Add(b.Name))
                throw new InvalidOperationException($"{Key.Key} holds duplicate binding '{b.Name}'.");
            if (!Enum.IsDefined(b.Location))
                throw new InvalidOperationException($"{Key.Key} binding '{b.Name}' has unknown location.");
            ValidateString(b.ContainerId, required: false, "binding container id");
            if (!ItemCatalog.TryFind(b.ItemCode, out _))
                throw new InvalidOperationException($"{Key.Key} binding '{b.Name}' names unknown item code {b.ItemCode}.");
            if (b.Location == FollowedBindingLocation.PackSlot && !b.IsUnique && !InventorySlots.IsSlot(b.SlotIndex))
                throw new InvalidOperationException($"{Key.Key} binding '{b.Name}' names invalid pack slot {b.SlotIndex}.");
            if (b.Location == FollowedBindingLocation.WornSlot && !EquipmentSlots.IsValid((EquipmentSlot)b.SlotIndex))
                throw new InvalidOperationException($"{Key.Key} binding '{b.Name}' names invalid worn slot {b.SlotIndex}.");
            if (b.Location is FollowedBindingLocation.WorldContainer or FollowedBindingLocation.ShopShelf && string.IsNullOrWhiteSpace(b.ContainerId))
                throw new InvalidOperationException($"{Key.Key} binding '{b.Name}' is missing its container id.");
        }
    }

    private static void WriteHappened(BinaryWriter w, Happened line)
    {
        byte flags = 0;
        if (line.IsEnd) flags |= FlagIsEnd;
        if (line.In is not null) flags |= FlagHasIn;
        if (line.InName is not null) flags |= FlagHasInName;
        if (line.Where is not null) flags |= FlagHasWhere;
        if (line.WhereName is not null) flags |= FlagHasWhereName;
        if (line.By is not null) flags |= FlagHasBy;
        if (line.ByName is not null) flags |= FlagHasByName;
        if (line.Because is not null) flags |= FlagHasBecause;

        w.Write(flags);
        WriteString(w, line.What);
        w.Write(line.At);

        if (line.In is Holder holder)
        {
            w.Write(holder.Thing is not null);
            if (holder.Thing is not null) WriteString(w, holder.Thing);
            w.Write(holder.Person is not null);
            if (holder.Person is ActorId person) w.Write(person.Value);
        }
        if (line.InName is not null) WriteString(w, line.InName);
        if (line.Where is Spot spot)
        {
            WriteString(w, spot.Place);
            w.Write(spot.Feet.X);
            w.Write(spot.Feet.Y);
            w.Write(spot.Feet.Z);
            w.Write(spot.Turn.X);
            w.Write(spot.Turn.Y);
            w.Write(spot.Turn.Z);
            w.Write(spot.Turn.W);
        }
        if (line.WhereName is not null) WriteString(w, line.WhereName);
        if (line.By is ActorId by) w.Write(by.Value);
        if (line.ByName is not null) WriteString(w, line.ByName);
        if (line.Because is not null) WriteString(w, line.Because);
    }

    private static Happened ReadHappened(BinaryReader r)
    {
        byte flags = r.ReadByte();
        string what = ReadRequiredString(r, "happened what");
        double at = r.ReadDouble();
        if (!double.IsFinite(at))
            throw new InvalidOperationException($"{Key.Key} happened timestamp is non-finite.");

        Holder? @in = null;
        if ((flags & FlagHasIn) != 0)
        {
            string? thing = ReadBool(r, "holder has thing") ? ReadString(r, "holder thing") : null;
            ActorId? person = ReadBool(r, "holder has person") ? new ActorId(r.ReadUInt64()) : null;
            @in = new Holder(thing, person);
        }
        string? inName = (flags & FlagHasInName) != 0 ? ReadString(r, "in name") : null;

        Spot? where = null;
        if ((flags & FlagHasWhere) != 0)
        {
            string place = ReadRequiredString(r, "spot place");
            Vector3 feet = new(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
            Quaternion turn = new(r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
            if (!IsFinite(feet) || !IsFinite(turn))
                throw new InvalidOperationException($"{Key.Key} happened spot is non-finite.");
            where = new Spot(place, feet, turn);
        }
        string? whereName = (flags & FlagHasWhereName) != 0 ? ReadString(r, "where name") : null;
        ActorId? by = (flags & FlagHasBy) != 0 ? new ActorId(r.ReadUInt64()) : null;
        string? byName = (flags & FlagHasByName) != 0 ? ReadString(r, "by name") : null;
        string? because = (flags & FlagHasBecause) != 0 ? ReadString(r, "because") : null;

        return new Happened(what, at)
        {
            IsEnd = (flags & FlagIsEnd) != 0,
            In = @in,
            InName = inName,
            Where = where,
            WhereName = whereName,
            By = by,
            ByName = byName,
            Because = because,
        };
    }

    private static void WriteString(BinaryWriter w, string value)
    {
        byte[] utf8 = Encoding.UTF8.GetBytes(value);
        if (utf8.Length > MaxStringBytes)
            throw new InvalidOperationException($"{Key.Key} string exceeds {MaxStringBytes} UTF-8 bytes.");
        w.Write(utf8.Length);
        w.Write(utf8);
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

    private static bool IsFinite(Vector3 v) => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);
    private static bool IsFinite(Quaternion q) => float.IsFinite(q.X) && float.IsFinite(q.Y) && float.IsFinite(q.Z) && float.IsFinite(q.W);

    private static ulong Fingerprint(ulong seed, ReadOnlySpan<byte> payload)
    {
        SaveFingerprint hash = SaveFingerprint.Start(seed);
        for (int i = 0; i < payload.Length; i++)
            hash.Mix((ulong)payload[i]);
        return hash.Value;
    }
}
