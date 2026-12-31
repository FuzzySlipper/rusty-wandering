using System.Buffers;
using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using CraftSurvive.Game.Modules.World;
using Rusty.Engine.Persistence;

namespace CraftSurvive.Game.Modules.Things;

/// <summary>
/// Deterministic fixed-record binary codec for <see cref="WorldThingsSnapshot"/> under
/// <see cref="SaveManifest.WorldThings"/> (#13108), sealed with <see cref="SaveEnvelope"/>.
/// </summary>
internal sealed class WorldThingsCodec(SaveIdentity identity) : IProductStateCodec<WorldThingsSnapshot>
{
    private const byte HeaderRecordKind = 0;
    private const byte DoorRecordKind = 1;
    private const byte ContainerRecordKind = 2;
    private const byte ItemRecordKind = 3;
    private const byte ContainerOwnerRecordKind = 4;
    private const byte CarriedOffRecordKind = 5;
    private const byte SeededTownRecordKind = 6;

    private const byte FlagDoorOpen = 1 << 0;
    private const byte FlagContainerOpened = 1 << 0;
    private const byte FlagContainerPendingSettle = 1 << 1;
    private const byte FlagContainerKnownMask = FlagContainerOpened | FlagContainerPendingSettle;

    private const int MaximumDoors = 16_384;
    private const int MaximumContainers = 16_384;
    private const int MaximumItems = 65_536;
    private const int MaximumCarriedOff = 4_096;
    private const int MaximumSeededTowns = 4_096;
    private const int MaxDoorIdBytes = 77;
    private const int MaxContainerIdBytes = 48;
    private const int MaxOwnerGroupBytes = 72;
    private const int MaxCarriedOffKeyBytes = 77;
    private const int MaxSeededTownKeyBytes = 77;

    /// <summary>Every record is 80 bytes fixed width (header, door, container, container item, container owner, carried-off key, or seeded town key).</summary>
    internal const int RecordBytes = 80;

    internal static SaveBounds Bounds { get; } = new(MaximumRecords: 1 + MaximumDoors + (MaximumContainers * 2) + MaximumItems + MaximumCarriedOff + MaximumSeededTowns, RecordBytes);

    private static SaveKey Key => SaveManifest.WorldThings;

    public void Encode(in WorldThingsSnapshot state, IBufferWriter<byte> destination)
    {
        ArgumentNullException.ThrowIfNull(destination);
        destination.Write(Encode(state));
    }

    internal byte[] Encode(WorldThingsSnapshot state)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (state.NextBagSequence < 1)
            throw new InvalidOperationException("WorldThingsSnapshot.NextBagSequence must be positive.");

        SavedDoorState[] doors = [.. state.Doors.OrderBy(d => d.Id, StringComparer.Ordinal)];
        SavedContainerThing[] containers = [.. state.Containers.OrderBy(c => c.Id, StringComparer.Ordinal)];
        string[] carriedOff = state.CarriedOff is { Count: > 0 } rawCarried
            ? [.. rawCarried.OrderBy(k => k, StringComparer.Ordinal)]
            : [];
        if (carriedOff.Length > MaximumCarriedOff)
            throw new InvalidOperationException($"{Key.Key} holds {carriedOff.Length} carried-off keys (max {MaximumCarriedOff}).");
        HashSet<string> seenCarriedOff = new(StringComparer.Ordinal);
        for (int i = 0; i < carriedOff.Length; i++)
        {
            ValidateCarriedOffKey(carriedOff[i]);
            if (!seenCarriedOff.Add(carriedOff[i]))
                throw new InvalidOperationException($"{Key.Key} holds duplicate carried-off key '{carriedOff[i]}'.");
        }
        string[] seededTowns = state.SeededTowns is { Count: > 0 } rawSeeded
            ? [.. rawSeeded.OrderBy(k => k, StringComparer.Ordinal)]
            : [];
        if (seededTowns.Length > MaximumSeededTowns)
            throw new InvalidOperationException($"{Key.Key} holds {seededTowns.Length} seeded town keys (max {MaximumSeededTowns}).");
        HashSet<string> seenSeededTowns = new(StringComparer.Ordinal);
        for (int i = 0; i < seededTowns.Length; i++)
        {
            ValidateSeededTownKey(seededTowns[i]);
            if (!seenSeededTowns.Add(seededTowns[i]))
                throw new InvalidOperationException($"{Key.Key} holds duplicate seeded town key '{seededTowns[i]}'.");
        }
        int itemRecords = 0;
        int ownerRecords = 0;
        for (int i = 0; i < containers.Length; i++)
        {
            itemRecords += containers[i].Items.Count(item => item.Count > 0);
            if (containers[i].OwnerGroup is not null)
                ownerRecords++;
        }

        int recordCount = 1 + doors.Length + containers.Length + itemRecords + ownerRecords + carriedOff.Length + seededTowns.Length;
        byte[] bytes = SaveEnvelope.Allocate(Key, identity, Bounds, recordCount);
        SaveFingerprint fingerprint = SaveFingerprint.Start(identity.Seed);
        int cursor = SaveEnvelope.HeaderBytes;

        // Record 0: Header
        Span<byte> header = bytes.AsSpan(cursor, RecordBytes);
        header[0] = HeaderRecordKind;
        BinaryPrimitives.WriteInt64LittleEndian(header[8..], state.NextBagSequence);
        MixRecord(ref fingerprint, header);
        cursor += RecordBytes;

        // Door records
        foreach (SavedDoorState door in doors)
        {
            byte[] utf8 = EncodeId(door.Id, MaxDoorIdBytes);
            Span<byte> rec = bytes.AsSpan(cursor, RecordBytes);
            rec[0] = DoorRecordKind;
            rec[1] = door.Open ? FlagDoorOpen : (byte)0;
            rec[2] = (byte)utf8.Length;
            utf8.CopyTo(rec[3..]);
            MixRecord(ref fingerprint, rec);
            cursor += RecordBytes;
        }

        // Container records
        for (int cIdx = 0; cIdx < containers.Length; cIdx++)
        {
            SavedContainerThing container = containers[cIdx];
            if (!double.IsFinite(container.WorldX) || !double.IsFinite(container.WorldY)
                || !double.IsFinite(container.WorldZ) || !float.IsFinite(container.YawRadians))
                throw new InvalidOperationException($"World container '{container.Id}' has non-finite coordinates.");

            byte[] utf8 = EncodeId(container.Id, MaxContainerIdBytes);
            Span<byte> rec = bytes.AsSpan(cursor, RecordBytes);
            rec[0] = ContainerRecordKind;
            rec[1] = (byte)container.Kind;
            byte containerFlags = 0;
            if (container.Opened) containerFlags |= FlagContainerOpened;
            if (container.PendingSettle) containerFlags |= FlagContainerPendingSettle;
            rec[2] = containerFlags;
            rec[3] = (byte)utf8.Length;
            BinaryPrimitives.WriteDoubleLittleEndian(rec[4..], container.WorldX);
            BinaryPrimitives.WriteDoubleLittleEndian(rec[12..], container.WorldY);
            BinaryPrimitives.WriteDoubleLittleEndian(rec[20..], container.WorldZ);
            BinaryPrimitives.WriteSingleLittleEndian(rec[28..], container.YawRadians);
            utf8.CopyTo(rec[32..]);
            MixRecord(ref fingerprint, rec);
            cursor += RecordBytes;
        }

        // Container item records (referencing 0-based container index)
        for (int cIdx = 0; cIdx < containers.Length; cIdx++)
        {
            foreach (SavedWorldItem item in containers[cIdx].Items.Where(i => i.Count > 0).OrderBy(i => i.ItemCode))
            {
                if (item.ItemCode <= 0 || item.Count <= 0)
                    throw new InvalidOperationException($"Invalid world item record code={item.ItemCode} count={item.Count}.");

                Span<byte> rec = bytes.AsSpan(cursor, RecordBytes);
                rec[0] = ItemRecordKind;
                BinaryPrimitives.WriteInt32LittleEndian(rec[4..], cIdx);
                BinaryPrimitives.WriteInt32LittleEndian(rec[8..], item.ItemCode);
                BinaryPrimitives.WriteInt32LittleEndian(rec[12..], item.Count);
                MixRecord(ref fingerprint, rec);
                cursor += RecordBytes;
            }
        }

        // Container owner records (optional, referencing 0-based container index)
        for (int cIdx = 0; cIdx < containers.Length; cIdx++)
        {
            if (containers[cIdx].OwnerGroup is not string ownerGroup) continue;
            if (string.IsNullOrWhiteSpace(ownerGroup))
                throw new InvalidOperationException($"World container '{containers[cIdx].Id}' has blank OwnerGroup.");
            byte[] utf8 = EncodeId(ownerGroup, MaxOwnerGroupBytes);
            Span<byte> rec = bytes.AsSpan(cursor, RecordBytes);
            rec[0] = ContainerOwnerRecordKind;
            rec[1] = (byte)utf8.Length;
            BinaryPrimitives.WriteInt32LittleEndian(rec[4..], cIdx);
            utf8.CopyTo(rec[8..]);
            MixRecord(ref fingerprint, rec);
            cursor += RecordBytes;
        }

        // Carried-off witness deduplication keys (#13273)
        for (int i = 0; i < carriedOff.Length; i++)
        {
            byte[] utf8 = EncodeId(carriedOff[i], MaxCarriedOffKeyBytes);
            Span<byte> rec = bytes.AsSpan(cursor, RecordBytes);
            rec[0] = CarriedOffRecordKind;
            rec[1] = 0;
            rec[2] = (byte)utf8.Length;
            utf8.CopyTo(rec[3..]);
            MixRecord(ref fingerprint, rec);
            cursor += RecordBytes;
        }

        // Seeded town owned-goods keys (#13273 R13273-2)
        for (int i = 0; i < seededTowns.Length; i++)
        {
            byte[] utf8 = EncodeId(seededTowns[i], MaxSeededTownKeyBytes);
            Span<byte> rec = bytes.AsSpan(cursor, RecordBytes);
            rec[0] = SeededTownRecordKind;
            rec[1] = 0;
            rec[2] = (byte)utf8.Length;
            utf8.CopyTo(rec[3..]);
            MixRecord(ref fingerprint, rec);
            cursor += RecordBytes;
        }

        SaveEnvelope.Seal(bytes, fingerprint.Value);
        return bytes;
    }

    public WorldThingsSnapshot Decode(ReadOnlySpan<byte> bytes)
    {
        int recordCount = SaveEnvelope.Open(Key, identity, Bounds, bytes);
        if (recordCount < 1)
            throw new InvalidOperationException($"{Key.Key} must contain at least a header record.");

        SaveFingerprint fingerprint = SaveFingerprint.Start(identity.Seed);
        int cursor = SaveEnvelope.HeaderBytes;

        // Record 0: Header
        ReadOnlySpan<byte> header = bytes.Slice(cursor, RecordBytes);
        if (header[0] != HeaderRecordKind)
            throw new InvalidOperationException($"{Key.Key} record 0 must be a header record.");
        long nextBagSequence = BinaryPrimitives.ReadInt64LittleEndian(header[8..]);
        if (nextBagSequence < 1)
            throw new InvalidOperationException($"{Key.Key} next bag sequence {nextBagSequence} is invalid.");
        MixRecord(ref fingerprint, header);
        cursor += RecordBytes;

        List<SavedDoorState> doors = [];
        HashSet<string> seenDoorIds = new(StringComparer.Ordinal);
        List<(string Id, WorldContainerKind Kind, double X, double Y, double Z, float Yaw, bool Opened, bool PendingSettle, List<SavedWorldItem> Items)> containers = [];
        Dictionary<int, string> ownersByContainerIndex = [];
        HashSet<string> seenContainerIds = new(StringComparer.Ordinal);
        List<string> carriedOff = [];
        HashSet<string> seenCarriedOff = new(StringComparer.Ordinal);
        List<string> seededTowns = [];
        HashSet<string> seenSeededTowns = new(StringComparer.Ordinal);

        for (int r = 1; r < recordCount; r++)
        {
            ReadOnlySpan<byte> rec = bytes.Slice(cursor, RecordBytes);
            MixRecord(ref fingerprint, rec);
            cursor += RecordBytes;

            byte kind = rec[0];
            if (kind == DoorRecordKind)
            {
                byte flags = rec[1];
                if ((flags & ~FlagDoorOpen) != 0)
                    throw new InvalidOperationException($"{Key.Key} door record has unknown flags 0x{flags:X2}.");
                int idLen = rec[2];
                if (idLen < 1 || idLen > MaxDoorIdBytes)
                    throw new InvalidOperationException($"{Key.Key} door id length {idLen} is invalid.");
                string id = Encoding.UTF8.GetString(rec.Slice(3, idLen));
                if (!seenDoorIds.Add(id))
                    throw new InvalidOperationException($"{Key.Key} duplicate door id '{id}'.");
                doors.Add(new SavedDoorState(id, (flags & FlagDoorOpen) != 0));
            }
            else if (kind == ContainerRecordKind)
            {
                byte containerKindRaw = rec[1];
                if (containerKindRaw > (byte)WorldContainerKind.LooseGoods)
                    throw new InvalidOperationException($"{Key.Key} container kind {containerKindRaw} is unknown.");
                byte flags = rec[2];
                if ((flags & ~FlagContainerKnownMask) != 0)
                    throw new InvalidOperationException($"{Key.Key} container flags 0x{flags:X2} are unknown.");
                int idLen = rec[3];
                if (idLen < 1 || idLen > MaxContainerIdBytes)
                    throw new InvalidOperationException($"{Key.Key} container id length {idLen} is invalid.");
                double wx = BinaryPrimitives.ReadDoubleLittleEndian(rec[4..]);
                double wy = BinaryPrimitives.ReadDoubleLittleEndian(rec[12..]);
                double wz = BinaryPrimitives.ReadDoubleLittleEndian(rec[20..]);
                float yaw = BinaryPrimitives.ReadSingleLittleEndian(rec[28..]);
                if (!double.IsFinite(wx) || !double.IsFinite(wy) || !double.IsFinite(wz) || !float.IsFinite(yaw))
                    throw new InvalidOperationException($"{Key.Key} container coordinates are non-finite.");
                string id = Encoding.UTF8.GetString(rec.Slice(32, idLen));
                if (!seenContainerIds.Add(id))
                    throw new InvalidOperationException($"{Key.Key} duplicate container id '{id}'.");
                containers.Add((id, (WorldContainerKind)containerKindRaw, wx, wy, wz, yaw, (flags & FlagContainerOpened) != 0, (flags & FlagContainerPendingSettle) != 0, []));
            }
            else if (kind == ItemRecordKind)
            {
                int cIdx = BinaryPrimitives.ReadInt32LittleEndian(rec[4..]);
                int code = BinaryPrimitives.ReadInt32LittleEndian(rec[8..]);
                int count = BinaryPrimitives.ReadInt32LittleEndian(rec[12..]);
                if (cIdx < 0 || cIdx >= containers.Count || code <= 0 || count <= 0)
                    throw new InvalidOperationException($"{Key.Key} invalid container item record (cIdx={cIdx}, code={code}, count={count}).");
                containers[cIdx].Items.Add(new SavedWorldItem(code, count));
            }
            else if (kind == ContainerOwnerRecordKind)
            {
                int len = rec[1];
                int cIdx = BinaryPrimitives.ReadInt32LittleEndian(rec[4..]);
                if (cIdx < 0 || cIdx >= containers.Count || len < 1 || len > MaxOwnerGroupBytes)
                    throw new InvalidOperationException($"{Key.Key} invalid container owner record (cIdx={cIdx}, len={len}).");
                string ownerGroup = Encoding.UTF8.GetString(rec.Slice(8, len));
                if (string.IsNullOrWhiteSpace(ownerGroup))
                    throw new InvalidOperationException($"{Key.Key} container owner group must not be blank.");
                if (!ownersByContainerIndex.TryAdd(cIdx, ownerGroup))
                    throw new InvalidOperationException($"{Key.Key} duplicate owner record for container index {cIdx}.");
            }
            else if (kind == CarriedOffRecordKind)
            {
                byte flags = rec[1];
                if (flags != 0)
                    throw new InvalidOperationException($"{Key.Key} carried-off record has unknown flags 0x{flags:X2}.");
                int len = rec[2];
                if (len < 3 || len > MaxCarriedOffKeyBytes)
                    throw new InvalidOperationException($"{Key.Key} carried-off key length {len} is invalid.");
                if (carriedOff.Count >= MaximumCarriedOff)
                    throw new InvalidOperationException($"{Key.Key} exceeds maximum carried-off records ({MaximumCarriedOff}).");
                string key = Encoding.UTF8.GetString(rec.Slice(3, len));
                ValidateCarriedOffKey(key);
                if (!seenCarriedOff.Add(key))
                    throw new InvalidOperationException($"{Key.Key} duplicate carried-off key '{key}'.");
                carriedOff.Add(key);
            }
            else if (kind == SeededTownRecordKind)
            {
                byte flags = rec[1];
                if (flags != 0)
                    throw new InvalidOperationException($"{Key.Key} seeded town record has unknown flags 0x{flags:X2}.");
                int len = rec[2];
                if (len < 1 || len > MaxSeededTownKeyBytes)
                    throw new InvalidOperationException($"{Key.Key} seeded town key length {len} is invalid.");
                if (seededTowns.Count >= MaximumSeededTowns)
                    throw new InvalidOperationException($"{Key.Key} exceeds maximum seeded town records ({MaximumSeededTowns}).");
                string townKey = Encoding.UTF8.GetString(rec.Slice(3, len));
                ValidateSeededTownKey(townKey);
                if (!seenSeededTowns.Add(townKey))
                    throw new InvalidOperationException($"{Key.Key} duplicate seeded town key '{townKey}'.");
                seededTowns.Add(townKey);
            }
            else
            {
                throw new InvalidOperationException($"{Key.Key} unknown record kind {kind}.");
            }
        }

        SaveEnvelope.Verify(Key, bytes, fingerprint.Value);

        List<SavedContainerThing> builtContainers = new(containers.Count);
        for (int i = 0; i < containers.Count; i++)
        {
            var entry = containers[i];
            ownersByContainerIndex.TryGetValue(i, out string? ownerGroup);
            builtContainers.Add(new SavedContainerThing(entry.Id, entry.Kind, entry.X, entry.Y, entry.Z, entry.Yaw, entry.Opened, entry.Items, entry.PendingSettle, ownerGroup));
        }

        return new WorldThingsSnapshot(nextBagSequence, doors, builtContainers, carriedOff, seededTowns);
    }

    private static void ValidateSeededTownKey(string key)
    {
        if (string.IsNullOrWhiteSpace(key) || !key.Trim().Equals(key, StringComparison.Ordinal))
            throw new InvalidOperationException($"{Key.Key} seeded town key must not be blank or padded.");
        if (Encoding.UTF8.GetByteCount(key) > MaxSeededTownKeyBytes)
            throw new InvalidOperationException($"{Key.Key} seeded town key '{key}' exceeds {MaxSeededTownKeyBytes} UTF-8 bytes.");
    }

    private static void ValidateCarriedOffKey(string key)
    {
        if (string.IsNullOrWhiteSpace(key))
            throw new InvalidOperationException($"{Key.Key} carried-off key must not be blank.");
        if (Encoding.UTF8.GetByteCount(key) > MaxCarriedOffKeyBytes)
            throw new InvalidOperationException($"{Key.Key} carried-off key '{key}' exceeds {MaxCarriedOffKeyBytes} UTF-8 bytes.");
        int colon = key.IndexOf(':');
        if (colon <= 0 || colon >= key.Length - 1)
            throw new InvalidOperationException($"{Key.Key} carried-off key '{key}' must be '<carrier>:<thingId>'.");
        ReadOnlySpan<char> carrierSpan = key.AsSpan(0, colon);
        if (!ulong.TryParse(carrierSpan, NumberStyles.None, CultureInfo.InvariantCulture, out ulong carrierId)
            || carrierId == 0UL
            || !string.Equals(carrierId.ToString(CultureInfo.InvariantCulture), key[..colon], StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"{Key.Key} carried-off key '{key}' has invalid carrier id.");
        }
        ReadOnlySpan<char> thingSpan = key.AsSpan(colon + 1);
        if (thingSpan.IsWhiteSpace() || !thingSpan.Trim().SequenceEqual(thingSpan))
            throw new InvalidOperationException($"{Key.Key} carried-off key '{key}' has blank or untrimmed thing id.");
    }

    private static byte[] EncodeId(string id, int maxBytes)
    {
        if (string.IsNullOrEmpty(id))
            throw new InvalidOperationException("World thing id must not be empty.");
        byte[] utf8 = Encoding.UTF8.GetBytes(id);
        if (utf8.Length > maxBytes)
            throw new InvalidOperationException($"World thing id '{id}' exceeds {maxBytes} UTF-8 bytes.");
        return utf8;
    }

    private static void MixRecord(ref SaveFingerprint fingerprint, ReadOnlySpan<byte> rec)
    {
        for (int i = 0; i < RecordBytes; i += sizeof(ulong))
            fingerprint.Mix(BinaryPrimitives.ReadUInt64LittleEndian(rec.Slice(i, sizeof(ulong))));
    }
}
