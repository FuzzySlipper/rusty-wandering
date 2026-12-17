using System.Buffers;
using CraftSurvive.Game.Modules.World;
using Rusty.Engine.Persistence;

namespace CraftSurvive.Game.Modules.Inventory;

/// <summary>One worn or wielded item: which equipment slot it occupies and which catalog item sits there (#11804).</summary>
internal readonly record struct EquippedItem(EquipmentSlot Slot, CatalogItem Item);

/// <summary>What the player wears, as stored: each occupied equipment slot in canonical slot order (#11804).</summary>
internal sealed record EquippedGear(IReadOnlyList<EquippedItem> Items);

/// <summary>
/// The equipped gear's stored form under <see cref="SaveManifest.PlayerEquipment"/> (#11804): the shared
/// <see cref="SaveEnvelope"/> header and one record per occupied equipment slot (32-bit slot ordinal +
/// 32-bit item code). Validates slot ordering, valid catalog codes, and that each item belongs to its slot.
/// </summary>
internal sealed class EquipmentCodec(SaveIdentity identity) : IProductStateCodec<EquippedGear>
{
    /// <summary>A 32-bit equipment slot ordinal and a 32-bit catalog item code.</summary>
    internal const int RecordBytes = sizeof(int) * 2;

    internal static SaveBounds Bounds { get; } = new(MaximumRecords: EquipmentSlots.Count, RecordBytes);

    private static SaveKey Key => SaveManifest.PlayerEquipment;

    public void Encode(in EquippedGear state, IBufferWriter<byte> destination)
    {
        ArgumentNullException.ThrowIfNull(destination);
        destination.Write(Encode(state));
    }

    internal byte[] Encode(EquippedGear state)
    {
        ArgumentNullException.ThrowIfNull(state);
        Validate(state.Items);
        byte[] bytes = SaveEnvelope.Allocate(Key, identity, Bounds, state.Items.Count);
        SaveWriter writer = SaveEnvelope.Records(bytes);
        foreach (EquippedItem entry in state.Items)
        {
            writer.Int32((int)entry.Slot);
            writer.Int32(entry.Item.Code);
        }

        SaveEnvelope.Seal(bytes, Fingerprint(identity.Seed, state.Items));
        return bytes;
    }

    public EquippedGear Decode(ReadOnlySpan<byte> payload)
    {
        int count = SaveEnvelope.Open(Key, identity, Bounds, payload);
        SaveReader reader = SaveEnvelope.Records(payload);
        List<EquippedItem> items = new(count);
        for (int index = 0; index < count; index++)
        {
            EquipmentSlot slot = (EquipmentSlot)reader.Int32();
            CatalogItem item = Item(reader.Int32());
            items.Add(new EquippedItem(slot, item));
        }

        SaveEnvelope.Verify(Key, payload, Fingerprint(identity.Seed, items));
        Validate(items);
        return new EquippedGear(items);
    }

    private static CatalogItem Item(int code) =>
        ItemCatalog.TryFind(code, out CatalogItem item)
            ? item
            : throw new InvalidOperationException($"{Key.Key} holds an unknown item code {code}.");

    /// <summary>Refuses saves with invalid slots, out-of-order/duplicate slots, or items that do not fit their slot.</summary>
    private static void Validate(IReadOnlyList<EquippedItem> items)
    {
        for (int index = 0; index < items.Count; index++)
        {
            EquippedItem entry = items[index];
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

            if (index > 0 && (int)items[index - 1].Slot >= (int)entry.Slot)
            {
                throw new InvalidOperationException($"{Key.Key} holds equipment slots out of order.");
            }
        }
    }

    private static ulong Fingerprint(ulong seed, IReadOnlyList<EquippedItem> items)
    {
        SaveFingerprint hash = SaveFingerprint.Start(seed);
        foreach (EquippedItem entry in items)
        {
            hash.Mix((long)entry.Slot);
            hash.Mix((long)entry.Item.Code);
        }

        return hash.Value;
    }
}
