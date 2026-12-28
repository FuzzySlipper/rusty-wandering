using System.Buffers;
using CraftSurvive.Game.Modules.Survival;
using CraftSurvive.Game.Modules.World;
using Rusty.Engine.Persistence;

namespace CraftSurvive.Game.Modules.Inventory;

/// <summary>One worn or wielded item: which equipment slot it occupies and which catalog item sits there (#11804).</summary>
internal readonly record struct EquippedItem(EquipmentSlot Slot, CatalogItem Item);

/// <summary>
/// What the expedition owns and its survival tracks, persisted together as one atomic record
/// (#11804 R11804-2, #12503, #12510): each occupied pack or hotbar slot in slot order, each occupied
/// equipment slot in canonical order, one count per kind on the sled in the catalogue's order, and the
/// four persisted survival tracks (satiety, breath, wetness, chill). Saving them in one envelope
/// guarantees a stop after any write never leaves hunger and eaten rations disagreeing.
/// </summary>
internal sealed record CarriedItems(
    IReadOnlyList<SlotContents> Slots,
    IReadOnlyList<EquippedItem> Worn,
    IReadOnlyList<ItemCount> Sled,
    SurvivalState Survival)
{
    internal CarriedItems(IReadOnlyList<SlotContents> slots, IReadOnlyList<EquippedItem> worn, IReadOnlyList<ItemCount> sled)
        : this(slots, worn, sled, SurvivalState.Fresh) { }
}

/// <summary>
/// The stored form under <see cref="SaveManifest.PlayerInventory"/>: one shared header, one fingerprint,
/// and one fixed 12-byte record shape (<c>Place</c>, <c>First</c>, <c>Second</c>).
/// A place below <see cref="EquipmentRecordBase"/> is a pack or hotbar slot, one from there to
/// <see cref="SledRecord"/> an equipment slot, <see cref="SledRecord"/> the sled, and
/// <see cref="SurvivalRecordBase"/> through <c>SurvivalRecordBase + 3</c> the four survival tracks
/// (IEEE-754 double bits split across <c>First</c> and <c>Second</c>).
/// </summary>
internal sealed class InventoryCodec(SaveIdentity identity) : IProductStateCodec<CarriedItems>
{
    /// <summary>Three 32-bit integers: place plus item code/count or IEEE-754 double low/high bits.</summary>
    internal const int RecordBytes = sizeof(int) * 3;

    /// <summary>Where equipment's places start, apart from the pack and hotbar slots.</summary>
    internal const int EquipmentRecordBase = 1000;

    /// <summary>The place of everything on the sled.</summary>
    internal const int SledRecord = 2000;

    /// <summary>Where the four persisted survival track records sit (#12510).</summary>
    internal const int SurvivalRecordBase = 3000;

    /// <summary>Satiety, breath, wetness and chill.</summary>
    internal const int SurvivalTrackCount = 4;

    private const int SatietyRecord = SurvivalRecordBase + 0;
    private const int BreathRecord = SurvivalRecordBase + 1;
    private const int WetnessRecord = SurvivalRecordBase + 2;
    private const int ChillRecord = SurvivalRecordBase + 3;

    internal static SaveBounds Bounds { get; } = new(
        MaximumRecords: InventorySlots.Count + EquipmentSlots.Count + ItemCatalog.All.Count + SurvivalTrackCount,
        RecordBytes);

    private static SaveKey Key => SaveManifest.PlayerInventory;

    private readonly record struct RawRecord(int Place, int First, int Second);

    public void Encode(in CarriedItems state, IBufferWriter<byte> destination)
    {
        ArgumentNullException.ThrowIfNull(destination);
        destination.Write(Encode(state));
    }

    internal byte[] Encode(CarriedItems state)
    {
        ArgumentNullException.ThrowIfNull(state);
        Validate(state);
        RawRecord[] records = Records(state);
        byte[] bytes = SaveEnvelope.Allocate(Key, identity, Bounds, records.Length);
        SaveWriter writer = SaveEnvelope.Records(bytes);
        foreach (RawRecord record in records)
        {
            writer.Int32(record.Place);
            writer.Int32(record.First);
            writer.Int32(record.Second);
        }

        SaveEnvelope.Seal(bytes, Fingerprint(identity.Seed, records));
        return bytes;
    }

    public CarriedItems Decode(ReadOnlySpan<byte> payload)
    {
        int count = SaveEnvelope.Open(Key, identity, Bounds, payload);
        if (count < SurvivalTrackCount)
        {
            throw new InvalidOperationException($"{Key.Key} is missing survival track records.");
        }

        RawRecord[] records = new RawRecord[count];
        SaveReader reader = SaveEnvelope.Records(payload);
        for (int index = 0; index < records.Length; index++)
        {
            records[index] = new RawRecord(reader.Int32(), reader.Int32(), reader.Int32());
        }

        SaveEnvelope.Verify(Key, payload, Fingerprint(identity.Seed, records));

        List<SlotContents> slots = [];
        List<EquippedItem> worn = [];
        List<ItemCount> sled = [];
        double? satiety = null, breath = null, wetness = null, chill = null;

        foreach (RawRecord record in records)
        {
            if (record.Place < EquipmentRecordBase)
            {
                slots.Add(new SlotContents(record.Place, Item(record.First), record.Second));
            }
            else if (record.Place < SledRecord)
            {
                worn.Add(new EquippedItem((EquipmentSlot)(record.Place - EquipmentRecordBase), Item(record.First)));
            }
            else if (record.Place < SurvivalRecordBase)
            {
                if (record.Place != SledRecord)
                {
                    throw new InvalidOperationException($"{Key.Key} holds an unexpected place {record.Place}.");
                }

                sled.Add(new ItemCount(Item(record.First), record.Second));
            }
            else
            {
                double value = UnpackDouble(record.First, record.Second);
                switch (record.Place)
                {
                    case SatietyRecord when satiety is null: satiety = value; break;
                    case BreathRecord when breath is null: breath = value; break;
                    case WetnessRecord when wetness is null: wetness = value; break;
                    case ChillRecord when chill is null: chill = value; break;
                    default:
                        throw new InvalidOperationException($"{Key.Key} holds an invalid or duplicate survival record {record.Place}.");
                }
            }
        }

        if (satiety is null || breath is null || wetness is null || chill is null)
        {
            throw new InvalidOperationException($"{Key.Key} is missing one or more survival track records.");
        }

        SurvivalState survival = SurvivalState.Fresh with
        {
            Satiety = NormalizeZero(satiety.Value),
            Breath = NormalizeZero(breath.Value),
            Wetness = NormalizeZero(wetness.Value),
            Chill = NormalizeZero(chill.Value),
        };
        CarriedItems state = new(slots, worn, sled, survival);
        Validate(state);
        // Written again it is the same, or a record was out of its order or held something the state has no place for.
        return Records(state).SequenceEqual(records) ? state : throw new InvalidOperationException($"{Key.Key} holds a record out of place.");
    }

    private static RawRecord[] Records(CarriedItems state) =>
    [
        .. state.Slots.Select(held => new RawRecord(held.Slot, held.Item.Code, held.Count)),
        .. state.Worn.Select(entry => new RawRecord(EquipmentRecordBase + (int)entry.Slot, entry.Item.Code, 1)),
        .. state.Sled.Select(goods => new RawRecord(SledRecord, goods.Item.Code, goods.Count)),
        PackTrack(SatietyRecord, state.Survival.Satiety),
        PackTrack(BreathRecord, state.Survival.Breath),
        PackTrack(WetnessRecord, state.Survival.Wetness),
        PackTrack(ChillRecord, state.Survival.Chill),
    ];

    private static RawRecord PackTrack(int place, double value)
    {
        long bits = BitConverter.DoubleToInt64Bits(NormalizeZero(value));
        return new RawRecord(place, unchecked((int)bits), unchecked((int)(bits >> 32)));
    }

    private static double UnpackDouble(int low, int high) =>
        BitConverter.Int64BitsToDouble(((long)high << 32) | (uint)low);

    private static double NormalizeZero(double value) => value == 0d ? 0d : value;

    private static CatalogItem Item(int code) =>
        ItemCatalog.TryFind(code, out CatalogItem item) ? item : throw new InvalidOperationException($"{Key.Key} holds an unknown item code {code}.");

    /// <summary>Refuses a load no session could have produced: slots or kinds out of range or order, counts out of range, invalid worn gear, or invalid survival tracks.</summary>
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

        SurvivalState survival = state.Survival;
        if (!double.IsFinite(survival.Satiety) || survival.Satiety < 0d || survival.Satiety > SurvivalRules.MaximumSatiety
            || !double.IsFinite(survival.Breath) || survival.Breath < 0d || survival.Breath > SurvivalRules.MaximumBreathSeconds
            || !double.IsFinite(survival.Wetness) || survival.Wetness is < 0d or > 1d
            || !double.IsFinite(survival.Chill) || survival.Chill is < 0d or > 1d)
        {
            throw new InvalidOperationException($"{Key.Key} holds hunger, breath, wetness or chill out of range.");
        }
    }

    private static ulong Fingerprint(ulong seed, ReadOnlySpan<RawRecord> records)
    {
        SaveFingerprint hash = SaveFingerprint.Start(seed);
        foreach (RawRecord record in records)
        {
            hash.Mix((long)record.Place);
            hash.Mix((long)record.First);
            hash.Mix((long)record.Second);
        }

        return hash.Value;
    }
}
