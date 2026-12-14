using System.Globalization;
using CraftSurvive.Game.Modules.Towns;
using CraftSurvive.Game.Modules.WorldGen;

namespace CraftSurvive.Game.Modules.People;

/// <summary>
/// Stable, globally addressable identity for a human person (#11637): a keyed 64-bit hash of their canonical origin
/// (for a town resident, <c>settlementKey|slotKey</c>; for a world notable, <c>notable|id</c>). Never zero.
/// </summary>
internal readonly record struct PersonId(ulong Value) : IComparable<PersonId>
{
    internal string ShortHex => string.Create(CultureInfo.InvariantCulture, $"{Value:x16}");

    public int CompareTo(PersonId other) => Value.CompareTo(other.Value);

    public override string ToString() => ShortHex;
}

/// <summary>How a human person comes to exist (#11637; sparse ledger in #11638).</summary>
internal enum PersonOriginKind
{
    /// <summary>Deterministic resident anchored to a building container slot in a settlement.</summary>
    TownSlot,

    /// <summary>Cross-world notable or fellow explorer resolved at world scope rather than one town's plan.</summary>
    Notable,

    /// <summary>Runtime-minted person not derived from a deterministic town slot or notable entry.</summary>
    Minted,
}

/// <summary>
/// Broad life stage of a human person (#11637). <see cref="Child"/> is reserved in the schema from Phase 1 (weight 0 on
/// adult roles; future children draw on a separate keyed <c>/child/{index}</c> stream so enabling them never shifts adult IDs).
/// </summary>
internal enum PersonAgeBand
{
    Child,
    YoungAdult,
    Adult,
    MiddleAged,
    Elder,
}

/// <summary>Body/naming gender selection for runtime <c>rusty-parahuman</c> recipes (#11637).</summary>
internal enum PersonGender
{
    Female,
    Male,
}

/// <summary>What kind of household a building container houses (#11637).</summary>
internal enum HouseholdKind
{
    None,
    Family,
    Boarding,
    LiveIn,
}

/// <summary>A town building or block container that anchors a resident's home or workplace (#11637).</summary>
internal sealed record PersonAnchorRef(
    int Column,
    int Row,
    string Slot,
    string ContainerKey,
    string BuildingType,
    string? KitPiece,
    string? Service,
    string? PostId = null)
{
    internal string Key => PostId is { Length: > 0 }
        ? string.Create(CultureInfo.InvariantCulture, $"{Column},{Row}/{Slot}/{PostId}")
        : string.Create(CultureInfo.InvariantCulture, $"{Column},{Row}/{Slot}");
}

/// <summary>
/// Decoupled visual and <c>rusty-parahuman</c> recipe inputs resolved for one person (#11637).
/// Phase 5 (<c>PeoplePresence</c>) turns this into a ~1 KB <c>parahuman/1</c> JSON recipe without branching on gameplay roles;
/// missing garment/wardrobe assets in the active bundle are cleanly omitted.
/// </summary>
internal sealed record PersonLookSpec(
    string ProfileId,
    string ArchetypeId,
    string SkinMode,
    int IrisPx,
    double HeightMetres,
    double AgeParam,
    double MuscleParam,
    double FatParam,
    string SkinTone,
    string HairColour,
    string EyeColour,
    string PaletteId,
    string AccentColour,
    IReadOnlyDictionary<string, string> GarmentSlots,
    string[] WardrobeTags,
    string? EnsembleId = null);

/// <summary>One resolved household anchored to a housing building container in a settlement (#11637).</summary>
internal sealed record HouseholdRecord(
    string Id,
    string SettlementKey,
    PersonAnchorRef Home,
    HouseholdKind Kind,
    string Surname,
    string TraditionId,
    string Shading,
    PersonId[] Members);

/// <summary>One workplace post spawned by a building or work-anchor block in a settlement (#11637).</summary>
internal sealed record WorkPostRecord(
    string Id,
    PersonAnchorRef Anchor,
    string RoleId,
    bool PrefersLiveIn,
    PersonId? AssigneeId);

/// <summary>One deterministic human resident resolved for a settlement (#11637).</summary>
internal sealed record PersonRecord(
    PersonId Id,
    PersonOriginKind Origin,
    string SettlementKey,
    string SlotKey,
    string GivenName,
    string Surname,
    string HouseholdId,
    HouseholdKind HouseholdKind,
    PersonGender Gender,
    PersonAgeBand AgeBand,
    string RoleId,
    string ScheduleId,
    string Shading,
    string TraditionId,
    Wealth Wealth,
    PersonAnchorRef Home,
    PersonAnchorRef? Work,
    string[] TraitTags,
    double EveningSocialNudge,
    double DevotionalNudge,
    PersonLookSpec Look,
    ulong RecipeSeed)
{
    internal string FullName => Surname.Length > 0 ? $"{GivenName} {Surname}" : GivenName;
}

/// <summary>
/// Contract for a world-scope notable individual or wandering fellow explorer (#11637; populated in #11642).
/// Never assumes a settlement key is immutable across renames or generator bumps: <see cref="HomeSettlementKey"/> is optional
/// and resolves lazily against the current world's settlements.
/// </summary>
internal sealed record WorldNotable(
    string NotableId,
    PersonId Id,
    string GivenName,
    string Surname,
    PersonGender Gender,
    PersonAgeBand AgeBand,
    string RoleId,
    string ScheduleId,
    string Shading,
    string TraditionId,
    SettlementKind? PreferredSettlementKind,
    string? HomeSettlementKey,
    PersonLookSpec Look,
    ulong RecipeSeed)
{
    internal string FullName => Surname.Length > 0 ? $"{GivenName} {Surname}" : GivenName;
}

/// <summary>Complete deterministic resident census resolved lazily for one settlement (#11637).</summary>
internal sealed record TownRoster(
    ulong WorldSeed,
    string SettlementKey,
    string SettlementName,
    SettlementKind Kind,
    string Valley,
    Wealth Wealth,
    Fortune Fortune,
    IReadOnlyList<HouseholdRecord> Households,
    IReadOnlyList<PersonRecord> People,
    IReadOnlyList<WorkPostRecord> WorkPosts)
{
    /// <summary>Primary settler shading of the valley/region (#11726).</summary>
    internal string ValleyShading { get; init; } = "english";

    /// <summary>Climate/geography traits of the valley/region (#11726).</summary>
    internal ValleyGeography Geography { get; init; } = ValleyGeography.None;

    internal PersonRecord? Find(PersonId id)
    {
        foreach (PersonRecord person in People)
            if (person.Id == id) return person;
        return null;
    }

    /// <summary>Finds one resident by exact hex ID, unique hex prefix, slot key, or case-insensitive name match.</summary>
    internal PersonRecord? FindByQuery(string query)
    {
        string trimmed = (query ?? "").Trim();
        if (trimmed.Length == 0) return null;
        foreach (PersonRecord person in People)
            if (string.Equals(person.Id.ShortHex, trimmed, StringComparison.OrdinalIgnoreCase)
                || string.Equals(person.SlotKey, trimmed, StringComparison.OrdinalIgnoreCase)
                || string.Equals(person.FullName, trimmed, StringComparison.OrdinalIgnoreCase))
                return person;
        PersonRecord[] prefix = [.. People.Where(p => p.Id.ShortHex.StartsWith(trimmed, StringComparison.OrdinalIgnoreCase))];
        if (prefix.Length == 1) return prefix[0];
        PersonRecord[] named = [.. People.Where(p => p.FullName.Contains(trimmed, StringComparison.OrdinalIgnoreCase))];
        return named.Length == 1 ? named[0] : null;
    }
}
