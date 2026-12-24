using System.Buffers;
using CraftSurvive.Game.Modules.World;
using Rusty.Engine.Persistence;

namespace CraftSurvive.Game.Modules.Inventory;

/// <summary>One worn or wielded item: which equipment slot it occupies and which catalog item sits there (#11804).</summary>
internal readonly record struct EquippedItem(EquipmentSlot Slot, CatalogItem Item);

/// <summary>
/// What the expedition owns, persisted together as one record (#11804 R11804-2, #12503): each occupied pack or hotbar slot in
/// slot order, each occupied equipment slot in canonical order, and one count per kind on the sled in the catalogue's order.
/// </summary>
internal sealed record CarriedItems(IReadOnlyList<SlotContents> Slots, IReadOnlyList<EquippedItem> Worn, IReadOnlyList<ItemCount> Sled);

/// <summary>
/// The stored form under <see cref="SaveManifest.PlayerInventory"/>: one shared header, one fingerprint, and one kind of record,
/// a place, an item's code and a count. A place below <see cref="EquipmentRecordBase"/> is a pack or hotbar slot, one from there
/// an equipment slot, and <see cref="SledRecord"/> the sled.
/// </summary>
internal sealed class InventoryCodec(SaveIdentity identity) : IProductStateCodec<CarriedItems>
{
    /// <summary>A 32-bit place, a 32-bit code and a 32-bit count.</summary>
    internal const int RecordBytes = sizeof(int) * 3;

    /// <summary>Where equipment's places start, apart from the pack and hotbar slots.</summary>
    internal const int EquipmentRecordBase = 1000;

    /// <summary>The place of everything on the sled.</summary>
    internal const int SledRecord = 2000;

    internal static SaveBounds Bounds { get; } = new(MaximumRecords: InventorySlots.Count + EquipmentSlots.Count + ItemCatalog.All.Count, RecordBytes);

    private static SaveKey Key => SaveManifest.PlayerInventory;

    private readonly record struct Record(int Place, CatalogItem Item, int Count);

    public void Encode(in CarriedItems state, IBufferWriter<byte> destination)
    {
        ArgumentNullException.ThrowIfNull(destination);
        destination.Write(Encode(state));
    }

    internal byte[] Encode(CarriedItems state)
    {
        ArgumentNullException.ThrowIfNull(state);
        Validate(state);
        Record[] records = Records(state);
        byte[] bytes = SaveEnvelope.Allocate(Key, identity, Bounds, records.Length);
        SaveWriter writer = SaveEnvelope.Records(bytes);
        foreach (Record record in records)
        {
            writer.Int32(record.Place);
            writer.Int32(record.Item.Code);
            writer.Int32(record.Count);
        }

        SaveEnvelope.Seal(bytes, Fingerprint(identity.Seed, records));
        return bytes;
    }

    public CarriedItems Decode(ReadOnlySpan<byte> payload)
    {
        Record[] records = new Record[SaveEnvelope.Open(Key, identity, Bounds, payload)];
        SaveReader reader = SaveEnvelope.Records(payload);
        for (int index = 0; index < records.Length; index++)
        {
            records[index] = new Record(reader.Int32(), Item(reader.Int32()), reader.Int32());
        }

        SaveEnvelope.Verify(Key, payload, Fingerprint(identity.Seed, records));
        CarriedItems state = new(
            [.. records.Where(record => record.Place < EquipmentRecordBase).Select(record => new SlotContents(record.Place, record.Item, record.Count))],
            [.. records.Where(record => record.Place is >= EquipmentRecordBase and < SledRecord).Select(record => new EquippedItem((EquipmentSlot)(record.Place - EquipmentRecordBase), record.Item))],
            [.. records.Where(record => record.Place >= SledRecord).Select(record => new ItemCount(record.Item, record.Count))]);
        Validate(state);
        // Written again it is the same, or a record was out of its order or held something the state has no place for.
        return Records(state).SequenceEqual(records) ? state : throw new InvalidOperationException($"{Key.Key} holds a record out of place.");
    }

    private static Record[] Records(CarriedItems state) =>
    [
        .. state.Slots.Select(held => new Record(held.Slot, held.Item, held.Count)),
        .. state.Worn.Select(entry => new Record(EquipmentRecordBase + (int)entry.Slot, entry.Item, 1)),
        .. state.Sled.Select(goods => new Record(SledRecord, goods.Item, goods.Count)),
    ];

    private static CatalogItem Item(int code) =>
        ItemCatalog.TryFind(code, out CatalogItem item) ? item : throw new InvalidOperationException($"{Key.Key} holds an unknown item code {code}.");

    /// <summary>Refuses a load no session could have produced: slots or kinds out of range or order, counts out of range, or invalid worn gear.</summary>
    private static void Validate(CarriedItems state)
    {
        IReadOnlyList<SlotContents> slots = state.Slots;
        for (int index = 0; index < slots.Count; index++)
        {
            SlotContents contents = slots[index];
            if (!InventorySlots.IsSlot(contents.Slot))
            {
                throw new InvalidOperationException($"{Key.Key} names slot {contents.Slot}.");
            }

            if (contents.Count <= 0 || (ulong)contents.Count > contents.Item.MaxStack)
            {
                throw new InvalidOperationException($"{Key.Key} holds {contents.Count} {contents.Item.Id}.");
            }

            if (index > 0 && slots[index - 1].Slot >= contents.Slot)
            {
                throw new InvalidOperationException($"{Key.Key} holds its slots out of order.");
            }
        }

        IReadOnlyList<EquippedItem> worn = state.Worn;
        for (int index = 0; index < worn.Count; index++)
        {
            EquippedItem entry = worn[index];
            if (!EquipmentSlots.IsValid(entry.Slot))
            {
                throw new InvalidOperationException($"{Key.Key} names invalid equipment slot {(int)entry.Slot}.");
            }

            if (entry.Item.Gear is not GearProfile gear)
            {
                throw new InvalidOperationException($"{Key.Key} equips non-wearable item {entry.Item.Id}.");
            }

            if (gear.Slot != entry.Slot)
            {
                throw new InvalidOperationException($"{Key.Key} puts {entry.Item.Id} ({gear.Slot}) into {entry.Slot}.");
            }

            if (index > 0 && (int)worn[index - 1].Slot >= (int)entry.Slot)
            {
                throw new InvalidOperationException($"{Key.Key} holds equipment slots out of order.");
            }
        }

        IReadOnlyList<ItemCount> goods = state.Sled;
        for (int index = 0; index < goods.Count; index++)
        {
            if (goods[index].Count is <= 0 or > ItemCatalog.SledLimit)
            {
                throw new InvalidOperationException($"{Key.Key} holds {goods[index].Count} {goods[index].Item.Id} on the sled.");
            }

            if (index > 0 && goods[index - 1].Item.Code >= goods[index].Item.Code)
            {
                throw new InvalidOperationException($"{Key.Key} holds the sled's kinds out of order.");
            }
        }

        if (goods.Sum(kind => kind.Count) > ItemCatalog.SledLimit)
        {
            throw new InvalidOperationException($"{Key.Key} holds more than a sled carries.");
        }
    }

    private static ulong Fingerprint(ulong seed, ReadOnlySpan<Record> records)
    {
        SaveFingerprint hash = SaveFingerprint.Start(seed);
        foreach (Record record in records)
        {
            hash.Mix((long)record.Place);
            hash.Mix((long)record.Item.Code);
            hash.Mix((long)record.Count);
        }

        return hash.Value;
    }
}
