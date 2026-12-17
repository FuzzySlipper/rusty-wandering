using System.Buffers;
using CraftSurvive.Game.Modules.World;
using Rusty.Engine.Persistence;

namespace CraftSurvive.Game.Modules.Inventory;

/// <summary>One worn or wielded item: which equipment slot it occupies and which catalog item sits there (#11804).</summary>
internal readonly record struct EquippedItem(EquipmentSlot Slot, CatalogItem Item);

/// <summary>
/// What the player carries and wears, persisted together as one atomic save record (#11804 R11804-2):
/// each occupied pack/hotbar slot in slot order plus each occupied equipment slot in canonical slot order.
/// <see cref="HasEquipment"/> is false only for legacy schema 1/2 saves that predate wearable equipment.
/// </summary>
internal sealed record CarriedItems(
    IReadOnlyList<SlotContents> Slots,
    IReadOnlyList<EquippedItem>? Equipped = null,
    bool HasEquipment = true)
{
    internal IReadOnlyList<EquippedItem> Worn => Equipped ?? [];
}

/// <summary>
/// The carried items and equipped gear stored atomically under <see cref="SaveManifest.PlayerInventory"/>
/// (schema 3, #11804 R11804-2): one shared header, one fingerprint, pack/hotbar records first (slot 0..35),
/// then equipment records (slot <see cref="EquipmentRecordBase"/> + ordinal, count 1). Legacy schema 1
/// (per-kind counts) and schema 2 (pack/hotbar slots only) still decode cleanly.
/// </summary>
internal sealed class InventoryCodec(SaveIdentity identity) : IProductStateCodec<CarriedItems>
{
    /// <summary>A 32-bit slot, a 32-bit code and a 32-bit count.</summary>
    internal const int RecordBytes = sizeof(int) * 3;

    /// <summary>Schema 1's record: a 32-bit code and a 32-bit count, one per kind carried.</summary>
    internal const int KindRecordBytes = sizeof(int) * 2;

    /// <summary>Slot-number offset distinguishing equipment records from pack/hotbar slots inside the atomic envelope.</summary>
    internal const int EquipmentRecordBase = 1000;

    internal static SaveBounds Bounds { get; } = new(MaximumRecords: InventorySlots.Count + EquipmentSlots.Count, RecordBytes);

    private static SaveBounds SlotsOnlyBounds { get; } = new(MaximumRecords: InventorySlots.Count, RecordBytes);

    private static SaveBounds KindBounds { get; } = new(MaximumRecords: ItemCatalog.All.Count, KindRecordBytes);

    private static SaveKey Key => SaveManifest.PlayerInventory;

    /// <summary>The same key as it was before slots (schema 1).</summary>
    private static SaveKey KindKey => Key with { Schema = 1 };

    /// <summary>The same key as it was before equipment (schema 2).</summary>
    private static SaveKey SlotsOnlyKey => Key with { Schema = 2 };

    public void Encode(in CarriedItems state, IBufferWriter<byte> destination)
    {
        ArgumentNullException.ThrowIfNull(destination);
        destination.Write(Encode(state));
    }

    internal byte[] Encode(CarriedItems state)
    {
        ArgumentNullException.ThrowIfNull(state);
        IReadOnlyList<EquippedItem> worn = state.Worn;
        Validate(state.Slots, worn);
        byte[] bytes = SaveEnvelope.Allocate(Key, identity, Bounds, state.Slots.Count + worn.Count);
        SaveWriter writer = SaveEnvelope.Records(bytes);
        foreach (SlotContents contents in state.Slots)
        {
            writer.Int32(contents.Slot);
            writer.Int32(contents.Item.Code);
            writer.Int32(contents.Count);
        }

        foreach (EquippedItem entry in worn)
        {
            writer.Int32(EquipmentRecordBase + (int)entry.Slot);
            writer.Int32(entry.Item.Code);
            writer.Int32(1);
        }

        SaveEnvelope.Seal(bytes, Fingerprint(identity.Seed, state.Slots, worn));
        return bytes;
    }

    public CarriedItems Decode(ReadOnlySpan<byte> payload)
    {
        int? schema = SaveEnvelope.SchemaOf(payload);
        if (schema == KindKey.Schema)
        {
            return new CarriedItems(InventorySlots.LayOut(DecodeKinds(payload)), [], HasEquipment: false);
        }

        if (schema == SlotsOnlyKey.Schema)
        {
            return new CarriedItems(DecodeSlotsOnly(payload), [], HasEquipment: false);
        }

        int count = SaveEnvelope.Open(Key, identity, Bounds, payload);
        SaveReader reader = SaveEnvelope.Records(payload);
        List<SlotContents> slots = [];
        List<EquippedItem> worn = [];
        bool seenEquipment = false;
        for (int index = 0; index < count; index++)
        {
            int rawSlot = reader.Int32();
            CatalogItem item = Item(reader.Int32());
            int qty = reader.Int32();
            if (rawSlot >= EquipmentRecordBase)
            {
                seenEquipment = true;
                if (qty != 1)
                {
                    throw new InvalidOperationException($"{Key.Key} holds equipped count {qty} for {item.Id}.");
                }

                worn.Add(new EquippedItem((EquipmentSlot)(rawSlot - EquipmentRecordBase), item));
            }
            else
            {
                if (seenEquipment)
                {
                    throw new InvalidOperationException($"{Key.Key} holds pack slots after equipment slots.");
                }

                slots.Add(new SlotContents(rawSlot, item, qty));
            }
        }

        SaveEnvelope.Verify(Key, payload, Fingerprint(identity.Seed, slots, worn));
        Validate(slots, worn);
        return new CarriedItems(slots, worn, HasEquipment: true);
    }

    /// <summary>Reads a legacy schema 2 save: pack/hotbar slots only, no equipment records.</summary>
    private List<SlotContents> DecodeSlotsOnly(ReadOnlySpan<byte> payload)
    {
        int count = SaveEnvelope.Open(SlotsOnlyKey, identity, SlotsOnlyBounds, payload);
        SaveReader reader = SaveEnvelope.Records(payload);
        List<SlotContents> slots = new(count);
        for (int index = 0; index < count; index++)
        {
            int slot = reader.Int32();
            CatalogItem item = Item(reader.Int32());
            slots.Add(new SlotContents(slot, item, reader.Int32()));
        }

        SaveEnvelope.Verify(SlotsOnlyKey, payload, Fingerprint(identity.Seed, slots, []));
        Validate(slots, []);
        return slots;
    }

    /// <summary>Reads a schema 1 save: one count per kind, in catalogue-code order.</summary>
    private List<ItemCount> DecodeKinds(ReadOnlySpan<byte> payload)
    {
        int count = SaveEnvelope.Open(KindKey, identity, KindBounds, payload);
        SaveReader reader = SaveEnvelope.Records(payload);
        List<ItemCount> items = new(count);
        for (int index = 0; index < count; index++)
        {
            CatalogItem item = Item(reader.Int32());
            items.Add(new ItemCount(item, reader.Int32()));
        }

        SaveFingerprint hash = SaveFingerprint.Start(identity.Seed);
        foreach (ItemCount carried in items)
        {
            hash.Mix((long)carried.Item.Code);
            hash.Mix((long)carried.Count);
        }

        SaveEnvelope.Verify(KindKey, payload, hash.Value);
        if (items.Any(carried => carried.Count <= 0 || (ulong)carried.Count > carried.Item.MaxStack))
        {
            throw new InvalidOperationException($"{Key.Key} holds a count out of range.");
        }

        return items;
    }

    private static CatalogItem Item(int code) =>
        ItemCatalog.TryFind(code, out CatalogItem item) ? item : throw new InvalidOperationException($"{Key.Key} holds an unknown item code {code}.");

    /// <summary>Refuses a load no session could have produced: slots out of range or order, counts out of range, or invalid worn gear.</summary>
    private static void Validate(IReadOnlyList<SlotContents> slots, IReadOnlyList<EquippedItem> worn)
    {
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
    }

    private static ulong Fingerprint(ulong seed, IReadOnlyList<SlotContents> slots, IReadOnlyList<EquippedItem> worn)
    {
        SaveFingerprint hash = SaveFingerprint.Start(seed);
        foreach (SlotContents contents in slots)
        {
            hash.Mix((long)contents.Slot);
            hash.Mix((long)contents.Item.Code);
            hash.Mix((long)contents.Count);
        }

        foreach (EquippedItem entry in worn)
        {
            hash.Mix((long)(EquipmentRecordBase + (int)entry.Slot));
            hash.Mix((long)entry.Item.Code);
            hash.Mix(1L);
        }

        return hash.Value;
    }
}
