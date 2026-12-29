using System.Buffers;
using System.Buffers.Binary;
using System.Text;
using CraftSurvive.Game.Modules.Inventory;
using CraftSurvive.Game.Modules.World;
using Rusty.Engine.Persistence;
using RustyWorlds.Containers;
using RustyWorlds.Trading;

namespace CraftSurvive.Game.Modules.Trading;

/// <summary>One persisted ownership mark on a stack in the player's pack (#13113).</summary>
internal readonly record struct SavedPackMark(int Slot, string OwnerGroup, Leave Leave);

/// <summary>One persisted ownership mark on a worn equipment slot (#13113 R13113-2).</summary>
internal readonly record struct SavedWornMark(EquipmentSlot Slot, string OwnerGroup, Leave Leave);

/// <summary>One persisted ownership mark on goods stowed on the expedition sled (#13113 R13113-2).</summary>
internal readonly record struct SavedSledMark(int ItemCode, int Count, string OwnerGroup, Leave Leave);

/// <summary>One persisted item stack on a shop counter shelf (#13113).</summary>
internal readonly record struct SavedShopItem(int ItemCode, int Count, string OwnerGroup = "");

/// <summary>One persisted town shop counter: its coin till and current shelf goods (#13113).</summary>
internal sealed record SavedShopState(
    string ShopKey,
    ulong TillCrowns,
    ulong TillSilvers,
    ulong TillCoppers,
    IReadOnlyList<SavedShopItem> Stock);

/// <summary>Complete persisted snapshot for <see cref="SaveManifest.TownTrade"/> (#13113).</summary>
internal sealed record TradeSaveSnapshot(
    ulong PurseCrowns,
    ulong PurseSilvers,
    ulong PurseCoppers,
    IReadOnlyList<SavedPackMark> PackMarks,
    IReadOnlyList<SavedShopState> Shops,
    IReadOnlyList<FlowState> Flows,
    IReadOnlyList<SavedWornMark>? WornMarks = null,
    IReadOnlyList<SavedSledMark>? SledMarks = null);

/// <summary>
/// Deterministic fixed-record binary codec for <see cref="TradeSaveSnapshot"/> under
/// <see cref="SaveManifest.TownTrade"/> (#13113), sealed with <see cref="SaveEnvelope"/>.
/// </summary>
internal sealed class TradeStateCodec(SaveIdentity identity) : IProductStateCodec<TradeSaveSnapshot>
{
    private const byte HeaderRecordKind = 0;
    private const byte PackMarkRecordKind = 1;
    private const byte ShopRecordKind = 2;
    private const byte ShopItemRecordKind = 3;
    private const byte FlowRecordKind = 4;
    private const byte WornMarkRecordKind = 5;
    private const byte SledMarkRecordKind = 6;

    private const byte FlagFlowWaiting = 1 << 0;

    private const int MaxPackMarks = InventorySlots.Count;
    private const int MaxWornMarks = 16;
    private const int MaxSledMarks = 256;
    private const int MaxShops = 1_024;
    private const int MaxShopItems = 16_384;
    private const int MaxFlows = 2_048;

    private const int MaxOwnerBytes = 72;
    private const int MaxSledOwnerBytes = 64;
    private const int MaxShopKeyBytes = 52;
    private const int MaxShopItemOwnerBytes = 60;
    private const int MaxFlowNameBytes = 56;

    /// <summary>Every record is 80 bytes fixed width.</summary>
    internal const int RecordBytes = 80;

    internal static SaveBounds Bounds { get; } = new(
        MaximumRecords: 1 + MaxPackMarks + MaxWornMarks + MaxSledMarks + MaxShops + MaxShopItems + MaxFlows,
        RecordBytes);

    private static SaveKey Key => SaveManifest.TownTrade;

    public void Encode(in TradeSaveSnapshot state, IBufferWriter<byte> destination)
    {
        ArgumentNullException.ThrowIfNull(destination);
        destination.Write(Encode(state));
    }

    internal byte[] Encode(TradeSaveSnapshot state)
    {
        ArgumentNullException.ThrowIfNull(state);

        SavedPackMark[] marks = [.. state.PackMarks.OrderBy(m => m.Slot)];
        SavedWornMark[] wornMarks = state.WornMarks is null ? [] : [.. state.WornMarks.OrderBy(m => (int)m.Slot)];
        SavedSledMark[] sledMarks = state.SledMarks is null
            ? []
            : [.. state.SledMarks.OrderBy(m => m.ItemCode).ThenBy(m => m.OwnerGroup, StringComparer.Ordinal).ThenBy(m => (int)m.Leave)];
        SavedShopState[] shops = [.. state.Shops.OrderBy(s => s.ShopKey, StringComparer.Ordinal)];
        FlowState[] flows = [.. state.Flows.OrderBy(f => f.Name, StringComparer.Ordinal)];

        Validate(state, marks, wornMarks, sledMarks, shops, flows);

        int itemRecords = 0;
        for (int i = 0; i < shops.Length; i++)
            itemRecords += shops[i].Stock.Count;

        int recordCount = 1 + marks.Length + wornMarks.Length + sledMarks.Length + shops.Length + itemRecords + flows.Length;
        byte[] bytes = SaveEnvelope.Allocate(Key, identity, Bounds, recordCount);
        SaveFingerprint fingerprint = SaveFingerprint.Start(identity.Seed);
        int cursor = SaveEnvelope.HeaderBytes;

        // Record 0: Header (player purse coins)
        Span<byte> header = bytes.AsSpan(cursor, RecordBytes);
        header[0] = HeaderRecordKind;
        BinaryPrimitives.WriteUInt64LittleEndian(header[8..], state.PurseCrowns);
        BinaryPrimitives.WriteUInt64LittleEndian(header[16..], state.PurseSilvers);
        BinaryPrimitives.WriteUInt64LittleEndian(header[24..], state.PurseCoppers);
        MixRecord(ref fingerprint, header);
        cursor += RecordBytes;

        // Pack ownership mark records
        foreach (SavedPackMark mark in marks)
        {
            byte[] ownerUtf8 = EncodeText(mark.OwnerGroup, MaxOwnerBytes, "pack mark owner");
            Span<byte> rec = bytes.AsSpan(cursor, RecordBytes);
            rec[0] = PackMarkRecordKind;
            rec[1] = (byte)mark.Leave;
            rec[2] = (byte)mark.Slot;
            rec[3] = (byte)ownerUtf8.Length;
            ownerUtf8.CopyTo(rec[4..]);
            MixRecord(ref fingerprint, rec);
            cursor += RecordBytes;
        }

        // Worn-gear ownership mark records (#13113 R13113-2)
        foreach (SavedWornMark mark in wornMarks)
        {
            byte[] ownerUtf8 = EncodeText(mark.OwnerGroup, MaxOwnerBytes, "worn mark owner");
            Span<byte> rec = bytes.AsSpan(cursor, RecordBytes);
            rec[0] = WornMarkRecordKind;
            rec[1] = (byte)mark.Leave;
            rec[2] = (byte)mark.Slot;
            rec[3] = (byte)ownerUtf8.Length;
            ownerUtf8.CopyTo(rec[4..]);
            MixRecord(ref fingerprint, rec);
            cursor += RecordBytes;
        }

        // Sled-cargo ownership mark records (#13113 R13113-2)
        foreach (SavedSledMark mark in sledMarks)
        {
            byte[] ownerUtf8 = EncodeText(mark.OwnerGroup, MaxSledOwnerBytes, "sled mark owner");
            Span<byte> rec = bytes.AsSpan(cursor, RecordBytes);
            rec[0] = SledMarkRecordKind;
            rec[1] = (byte)mark.Leave;
            rec[2] = (byte)ownerUtf8.Length;
            BinaryPrimitives.WriteInt32LittleEndian(rec[4..], mark.ItemCode);
            BinaryPrimitives.WriteInt32LittleEndian(rec[8..], mark.Count);
            ownerUtf8.CopyTo(rec[12..]);
            MixRecord(ref fingerprint, rec);
            cursor += RecordBytes;
        }

        // Shop counter records
        for (int sIdx = 0; sIdx < shops.Length; sIdx++)
        {
            SavedShopState shop = shops[sIdx];
            byte[] keyUtf8 = EncodeText(shop.ShopKey, MaxShopKeyBytes, "shop key");
            Span<byte> rec = bytes.AsSpan(cursor, RecordBytes);
            rec[0] = ShopRecordKind;
            rec[1] = (byte)keyUtf8.Length;
            BinaryPrimitives.WriteUInt64LittleEndian(rec[4..], shop.TillCrowns);
            BinaryPrimitives.WriteUInt64LittleEndian(rec[12..], shop.TillSilvers);
            BinaryPrimitives.WriteUInt64LittleEndian(rec[20..], shop.TillCoppers);
            keyUtf8.CopyTo(rec[28..]);
            MixRecord(ref fingerprint, rec);
            cursor += RecordBytes;
        }

        // Shop stock item records
        for (int sIdx = 0; sIdx < shops.Length; sIdx++)
        {
            foreach (SavedShopItem item in shops[sIdx].Stock
                .OrderBy(i => i.ItemCode)
                .ThenBy(i => i.OwnerGroup, StringComparer.Ordinal))
            {
                byte[] ownerUtf8 = string.IsNullOrEmpty(item.OwnerGroup)
                    ? []
                    : EncodeText(item.OwnerGroup, MaxShopItemOwnerBytes, "shop item owner");
                Span<byte> rec = bytes.AsSpan(cursor, RecordBytes);
                rec[0] = ShopItemRecordKind;
                BinaryPrimitives.WriteInt32LittleEndian(rec[4..], sIdx);
                BinaryPrimitives.WriteInt32LittleEndian(rec[8..], item.ItemCode);
                BinaryPrimitives.WriteInt32LittleEndian(rec[12..], item.Count);
                rec[16] = (byte)ownerUtf8.Length;
                ownerUtf8.CopyTo(rec[17..]);
                MixRecord(ref fingerprint, rec);
                cursor += RecordBytes;
            }
        }

        // Daily restock flow records
        foreach (FlowState flow in flows)
        {
            byte[] nameUtf8 = EncodeText(flow.Name, MaxFlowNameBytes, "flow name");
            Span<byte> rec = bytes.AsSpan(cursor, RecordBytes);
            rec[0] = FlowRecordKind;
            rec[1] = flow.Waiting.HasValue ? FlagFlowWaiting : (byte)0;
            rec[2] = (byte)nameUtf8.Length;
            BinaryPrimitives.WriteDoubleLittleEndian(rec[4..], flow.Reached);
            BinaryPrimitives.WriteDoubleLittleEndian(rec[12..], flow.Waiting ?? 0d);
            nameUtf8.CopyTo(rec[20..]);
            MixRecord(ref fingerprint, rec);
            cursor += RecordBytes;
        }

        SaveEnvelope.Seal(bytes, fingerprint.Value);
        return bytes;
    }

    public TradeSaveSnapshot Decode(ReadOnlySpan<byte> bytes)
    {
        int recordCount = SaveEnvelope.Open(Key, identity, Bounds, bytes);
        if (recordCount < 1)
            throw new InvalidOperationException($"{Key.Key} must contain at least a header record.");

        SaveFingerprint fingerprint = SaveFingerprint.Start(identity.Seed);
        int cursor = SaveEnvelope.HeaderBytes;

        ReadOnlySpan<byte> header = bytes.Slice(cursor, RecordBytes);
        if (header[0] != HeaderRecordKind)
            throw new InvalidOperationException($"{Key.Key} record 0 must be a header record.");
        ulong purseCrowns = BinaryPrimitives.ReadUInt64LittleEndian(header[8..]);
        ulong purseSilvers = BinaryPrimitives.ReadUInt64LittleEndian(header[16..]);
        ulong purseCoppers = BinaryPrimitives.ReadUInt64LittleEndian(header[24..]);
        ValidateCoinCounts("purse", purseCrowns, purseSilvers, purseCoppers);
        MixRecord(ref fingerprint, header);
        cursor += RecordBytes;

        List<SavedPackMark> marks = [];
        HashSet<int> seenMarkSlots = [];
        List<SavedWornMark> wornMarks = [];
        HashSet<EquipmentSlot> seenWornSlots = [];
        List<SavedSledMark> sledMarks = [];
        List<(string Key, ulong Crowns, ulong Silvers, ulong Coppers, List<SavedShopItem> Stock)> shops = [];
        HashSet<string> seenShopKeys = new(StringComparer.Ordinal);
        List<FlowState> flows = [];
        HashSet<string> seenFlowNames = new(StringComparer.Ordinal);

        for (int r = 1; r < recordCount; r++)
        {
            ReadOnlySpan<byte> rec = bytes.Slice(cursor, RecordBytes);
            MixRecord(ref fingerprint, rec);
            cursor += RecordBytes;

            byte kind = rec[0];
            if (kind == PackMarkRecordKind)
            {
                byte leaveRaw = rec[1];
                if (!Enum.IsDefined((Leave)leaveRaw))
                    throw new InvalidOperationException($"{Key.Key} pack mark has unknown Leave {leaveRaw}.");
                int slot = rec[2];
                if (!InventorySlots.IsSlot(slot) || !seenMarkSlots.Add(slot))
                    throw new InvalidOperationException($"{Key.Key} pack mark slot {slot} is invalid or duplicated.");
                int ownerLen = rec[3];
                if (ownerLen < 1 || ownerLen > MaxOwnerBytes)
                    throw new InvalidOperationException($"{Key.Key} pack mark owner length {ownerLen} is invalid.");
                string owner = Encoding.UTF8.GetString(rec.Slice(4, ownerLen));
                marks.Add(new SavedPackMark(slot, owner, (Leave)leaveRaw));
            }
            else if (kind == WornMarkRecordKind)
            {
                byte leaveRaw = rec[1];
                if (!Enum.IsDefined((Leave)leaveRaw))
                    throw new InvalidOperationException($"{Key.Key} worn mark has unknown Leave {leaveRaw}.");
                EquipmentSlot eqSlot = (EquipmentSlot)rec[2];
                if (!EquipmentSlots.IsValid(eqSlot) || !seenWornSlots.Add(eqSlot))
                    throw new InvalidOperationException($"{Key.Key} worn mark slot {eqSlot} is invalid or duplicated.");
                int ownerLen = rec[3];
                if (ownerLen < 1 || ownerLen > MaxOwnerBytes)
                    throw new InvalidOperationException($"{Key.Key} worn mark owner length {ownerLen} is invalid.");
                string owner = Encoding.UTF8.GetString(rec.Slice(4, ownerLen));
                wornMarks.Add(new SavedWornMark(eqSlot, owner, (Leave)leaveRaw));
            }
            else if (kind == SledMarkRecordKind)
            {
                byte leaveRaw = rec[1];
                if (!Enum.IsDefined((Leave)leaveRaw))
                    throw new InvalidOperationException($"{Key.Key} sled mark has unknown Leave {leaveRaw}.");
                int ownerLen = rec[2];
                int code = BinaryPrimitives.ReadInt32LittleEndian(rec[4..]);
                int count = BinaryPrimitives.ReadInt32LittleEndian(rec[8..]);
                if (ownerLen < 1 || ownerLen > MaxSledOwnerBytes || !ItemCatalog.TryFind(code, out _) || count <= 0)
                    throw new InvalidOperationException($"{Key.Key} invalid sled mark record (code={code}, count={count}, ownerLen={ownerLen}).");
                string owner = Encoding.UTF8.GetString(rec.Slice(12, ownerLen));
                sledMarks.Add(new SavedSledMark(code, count, owner, (Leave)leaveRaw));
            }
            else if (kind == ShopRecordKind)
            {
                int keyLen = rec[1];
                if (keyLen < 1 || keyLen > MaxShopKeyBytes)
                    throw new InvalidOperationException($"{Key.Key} shop key length {keyLen} is invalid.");
                ulong crowns = BinaryPrimitives.ReadUInt64LittleEndian(rec[4..]);
                ulong silvers = BinaryPrimitives.ReadUInt64LittleEndian(rec[12..]);
                ulong coppers = BinaryPrimitives.ReadUInt64LittleEndian(rec[20..]);
                string shopKey = Encoding.UTF8.GetString(rec.Slice(28, keyLen));
                ValidateCoinCounts(shopKey, crowns, silvers, coppers);
                if (!seenShopKeys.Add(shopKey))
                    throw new InvalidOperationException($"{Key.Key} duplicate shop key '{shopKey}'.");
                shops.Add((shopKey, crowns, silvers, coppers, []));
            }
            else if (kind == ShopItemRecordKind)
            {
                int sIdx = BinaryPrimitives.ReadInt32LittleEndian(rec[4..]);
                int code = BinaryPrimitives.ReadInt32LittleEndian(rec[8..]);
                int count = BinaryPrimitives.ReadInt32LittleEndian(rec[12..]);
                int ownerLen = rec[16];
                if (sIdx < 0 || sIdx >= shops.Count || !ItemCatalog.TryFind(code, out _) || count <= 0 || ownerLen > MaxShopItemOwnerBytes)
                    throw new InvalidOperationException($"{Key.Key} invalid shop item record (sIdx={sIdx}, code={code}, count={count}, ownerLen={ownerLen}).");
                string owner = ownerLen == 0 ? "" : Encoding.UTF8.GetString(rec.Slice(17, ownerLen));
                shops[sIdx].Stock.Add(new SavedShopItem(code, count, owner));
            }
            else if (kind == FlowRecordKind)
            {
                byte flags = rec[1];
                if ((flags & ~FlagFlowWaiting) != 0)
                    throw new InvalidOperationException($"{Key.Key} flow record has unknown flags 0x{flags:X2}.");
                int nameLen = rec[2];
                if (nameLen < 1 || nameLen > MaxFlowNameBytes)
                    throw new InvalidOperationException($"{Key.Key} flow name length {nameLen} is invalid.");
                double reached = BinaryPrimitives.ReadDoubleLittleEndian(rec[4..]);
                double waitingRaw = BinaryPrimitives.ReadDoubleLittleEndian(rec[12..]);
                if (!double.IsFinite(reached) || ((flags & FlagFlowWaiting) != 0 && !double.IsFinite(waitingRaw)))
                    throw new InvalidOperationException($"{Key.Key} flow timestamps must be finite.");
                string name = Encoding.UTF8.GetString(rec.Slice(20, nameLen));
                if (!seenFlowNames.Add(name))
                    throw new InvalidOperationException($"{Key.Key} duplicate flow name '{name}'.");
                flows.Add(new FlowState(name, reached, (flags & FlagFlowWaiting) != 0 ? waitingRaw : null));
            }
            else
            {
                throw new InvalidOperationException($"{Key.Key} unknown record kind {kind}.");
            }
        }

        SaveEnvelope.Verify(Key, bytes, fingerprint.Value);

        List<SavedShopState> builtShops = new(shops.Count);
        foreach (var s in shops)
            builtShops.Add(new SavedShopState(s.Key, s.Crowns, s.Silvers, s.Coppers, s.Stock));

        return new TradeSaveSnapshot(purseCrowns, purseSilvers, purseCoppers, marks, builtShops, flows, wornMarks, sledMarks);
    }

    private static void Validate(
        TradeSaveSnapshot state,
        SavedPackMark[] marks,
        SavedWornMark[] wornMarks,
        SavedSledMark[] sledMarks,
        SavedShopState[] shops,
        FlowState[] flows)
    {
        ValidateCoinCounts("purse", state.PurseCrowns, state.PurseSilvers, state.PurseCoppers);
        HashSet<int> markSlots = [];
        foreach (SavedPackMark mark in marks)
        {
            if (!InventorySlots.IsSlot(mark.Slot) || !markSlots.Add(mark.Slot))
                throw new InvalidOperationException($"Invalid or duplicate pack mark slot {mark.Slot}.");
            if (!Enum.IsDefined(mark.Leave))
                throw new InvalidOperationException($"Unknown Leave value {mark.Leave}.");
            if (string.IsNullOrEmpty(mark.OwnerGroup))
                throw new InvalidOperationException("Pack mark OwnerGroup must not be empty.");
        }

        HashSet<EquipmentSlot> wornSlots = [];
        foreach (SavedWornMark mark in wornMarks)
        {
            if (!EquipmentSlots.IsValid(mark.Slot) || !wornSlots.Add(mark.Slot))
                throw new InvalidOperationException($"Invalid or duplicate worn mark slot {mark.Slot}.");
            if (!Enum.IsDefined(mark.Leave))
                throw new InvalidOperationException($"Unknown Leave value {mark.Leave}.");
            if (string.IsNullOrEmpty(mark.OwnerGroup))
                throw new InvalidOperationException("Worn mark OwnerGroup must not be empty.");
        }

        if (sledMarks.Length > MaxSledMarks)
            throw new InvalidOperationException($"Too many sled marks ({sledMarks.Length} > {MaxSledMarks}).");
        foreach (SavedSledMark mark in sledMarks)
        {
            if (!ItemCatalog.TryFind(mark.ItemCode, out _) || mark.Count <= 0)
                throw new InvalidOperationException($"Invalid sled mark code={mark.ItemCode} count={mark.Count}.");
            if (!Enum.IsDefined(mark.Leave))
                throw new InvalidOperationException($"Unknown Leave value {mark.Leave}.");
            if (string.IsNullOrEmpty(mark.OwnerGroup))
                throw new InvalidOperationException("Sled mark OwnerGroup must not be empty.");
        }

        HashSet<string> shopKeys = new(StringComparer.Ordinal);
        foreach (SavedShopState shop in shops)
        {
            if (string.IsNullOrEmpty(shop.ShopKey) || !shopKeys.Add(shop.ShopKey))
                throw new InvalidOperationException($"Invalid or duplicate shop key '{shop.ShopKey}'.");
            ValidateCoinCounts(shop.ShopKey, shop.TillCrowns, shop.TillSilvers, shop.TillCoppers);
            foreach (SavedShopItem item in shop.Stock)
            {
                if (!ItemCatalog.TryFind(item.ItemCode, out _) || item.Count <= 0)
                    throw new InvalidOperationException($"Invalid shop item code={item.ItemCode} count={item.Count} in '{shop.ShopKey}'.");
            }
        }

        HashSet<string> flowNames = new(StringComparer.Ordinal);
        foreach (FlowState flow in flows)
        {
            if (string.IsNullOrEmpty(flow.Name) || !flowNames.Add(flow.Name))
                throw new InvalidOperationException($"Invalid or duplicate flow name '{flow.Name}'.");
            if (!double.IsFinite(flow.Reached) || (flow.Waiting.HasValue && !double.IsFinite(flow.Waiting.Value)))
                throw new InvalidOperationException($"Flow '{flow.Name}' has non-finite timestamps.");
        }
    }

    private static void ValidateCoinCounts(string label, ulong crowns, ulong silvers, ulong coppers)
    {
        if (crowns > FrontierCurrency.CoinStackMaximum
            || silvers > FrontierCurrency.CoinStackMaximum
            || coppers > FrontierCurrency.CoinStackMaximum)
        {
            throw new InvalidOperationException($"{Key.Key} {label} coin count exceeds CoinStackMaximum.");
        }
    }

    private static byte[] EncodeText(string value, int maxBytes, string label)
    {
        if (string.IsNullOrEmpty(value))
            throw new InvalidOperationException($"Trade {label} must not be empty.");
        byte[] utf8 = Encoding.UTF8.GetBytes(value);
        if (utf8.Length > maxBytes)
            throw new InvalidOperationException($"Trade {label} '{value}' exceeds {maxBytes} UTF-8 bytes.");
        return utf8;
    }

    private static void MixRecord(ref SaveFingerprint fingerprint, ReadOnlySpan<byte> rec)
    {
        for (int i = 0; i < RecordBytes; i += sizeof(ulong))
            fingerprint.Mix(BinaryPrimitives.ReadUInt64LittleEndian(rec.Slice(i, sizeof(ulong))));
    }
}
