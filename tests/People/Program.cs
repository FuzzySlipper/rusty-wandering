using System.Text;
using CraftSurvive.Game.Modules.People;
using CraftSurvive.Game.Modules.Towns;
using CraftSurvive.Game.Modules.WorldGen;
using CraftSurvive.Game.Tests;
using Rusty.Engine;

const ulong TestWorldSeed = 19UL;
const double PadHeight = 10;

string directory = Path.Combine(AppContext.BaseDirectory, "Content");
Dictionary<string, ReadOnlyMemory<byte>> files = Directory.GetFiles(directory, "*", SearchOption.AllDirectories)
    .ToDictionary(file => Path.GetRelativePath(directory, file).Replace('\\', '/'), file => (ReadOnlyMemory<byte>)File.ReadAllBytes(file));
ProductContent content = new(files.Select(file => new ProductContentFile(Encoding.UTF8.GetBytes(file.Key), file.Value)).ToArray());

TownContent towns = TownContent.Read(content);
TownCulture culture = TownCulture.Read(content.ReadText("culture/catalog.json"));
PeopleCatalog people = PeopleCatalog.Read(content, culture);

static Settlement Seated(string name, SettlementKind kind, double x, double z, bool capital = false, bool farmed = true, bool inland = false)
{
    Settlement settlement = new(name, kind, x, z, 0, SettlementReason.Mouth, 1)
    {
        Capital = capital && kind == SettlementKind.Port,
        Farmed = farmed,
        Walked = true,
    };
    return settlement with
    {
        Ground = TownGround.Stood(kind, settlement.Key, x, z, 1, 0, PadHeight) with
        {
            Inland = inland,
            WheelWater = inland ? 0 : ulong.MaxValue,
        },
    };
}

static double Flat(double x, double z) => PadHeight;

Check.Section("people catalogs load and cross-validate cleanly against TownCulture", () =>
{
    Check.That(people.Roles.Count >= 15, "expected at least 15 defined roles");
    Check.That(people.Roles.ContainsKey("keeper"), "expected counter keeper role");
    Check.That(!people.Roles["reckoner"].Placed && !people.Roles["traveller"].Placed, "reckoner and traveller stay unplaced until #11642");
    Check.That(people.Cultures.Shadings.ContainsKey("english")
        && people.Cultures.Shadings.ContainsKey("french")
        && people.Cultures.Shadings.ContainsKey("spanish"), "expected english, french and spanish shadings");
    Check.That(people.Looks.SkinMode == "amiga-pixel" && people.Looks.IrisPx == 9, "looks.json should match parahuman pixel/iris defaults");

    string settlementsJson = content.ReadText(PeopleCatalog.SettlementsFile);
    string rolesJson = content.ReadText(PeopleCatalog.RolesFile);
    string culturesJson = content.ReadText(PeopleCatalog.CulturesFile);
    string looksJson = content.ReadText(PeopleCatalog.LooksFile);

    // Reject referencing an unplaced role inside settlements.json.
    Check.Throws<InvalidDataException>(() =>
        PeopleCatalog.Read(settlementsJson.Replace("\"dockhand\"", "\"reckoner\""), rolesJson, culturesJson, looksJson, culture),
        "settlements referencing placed=false role must fail");

    // Reject unknown TownCulture tradition in cultures.json.
    Check.Throws<InvalidDataException>(() =>
        PeopleCatalog.Read(settlementsJson, rolesJson, culturesJson.Replace("\"steady-glass\"", "\"no-such-tradition\""), looksJson, culture),
        "cultures referencing unknown tradition must fail");

    // Reject unknown palette in cultures.json.
    Check.Throws<InvalidDataException>(() =>
        PeopleCatalog.Read(settlementsJson, rolesJson, culturesJson.Replace("\"slate-blue\"", "\"neon-pink\""), looksJson, culture),
        "cultures referencing unknown palette must fail");

    // Reject missing reserved 'child' band in roles.json.
    Check.Throws<InvalidDataException>(() =>
        PeopleCatalog.Read(settlementsJson, rolesJson.Replace("\"child\",", ""), culturesJson, looksJson, culture),
        "roles missing reserved child age band must fail");

    // Reject invalid hex colour in looks.json.
    Check.Throws<InvalidDataException>(() =>
        PeopleCatalog.Read(settlementsJson, rolesJson, culturesJson, looksJson.Replace("#4c6278", "not-a-color"), culture),
        "looks with invalid hex colour must fail");
});

Check.Section("lazy town resolution is deterministic and covers every walkable settlement kind", () =>
{
    Settlement[] sample =
    [
        Seated("Port Lee", SettlementKind.Port, -183_800, 133_400, capital: true, farmed: false),
        Seated("Stonebridge", SettlementKind.Town, -122_780, 110_810, farmed: true),
        Seated("Cedar Run", SettlementKind.Village, -90_000, 75_000, farmed: true),
        Seated("Clover Hill", SettlementKind.Hamlet, -75_000, 62_000, farmed: true),
        Seated("Long Acre", SettlementKind.Farmstead, -72_000, 60_000, farmed: true),
        Seated("Cairn Post", SettlementKind.TradingPost, 45_000, -15_000, farmed: false, inland: true),
    ];

    foreach (Settlement settlement in sample)
    {
        TownSite site = TownSite.For(settlement, towns, Flat)
            ?? throw new InvalidOperationException($"Expected laid town plan for {settlement.Key}.");
        TownRoster first = TownPopulation.Resolve(TestWorldSeed, site, towns, $"valley:{settlement.Name}", culture, people);
        TownRoster second = TownPopulation.Resolve(TestWorldSeed, site, towns, $"valley:{settlement.Name}", culture, people);

        Check.That(first.People.Count > 0, $"{settlement.Key} should have at least one resident");
        Check.That(first.Households.Count > 0, $"{settlement.Key} should have at least one household");
        Check.That(first.People.Count == second.People.Count, $"{settlement.Key} resolution must be deterministic");
        Check.That(first.People.Select(p => p.Id).Distinct().Count() == first.People.Count, $"{settlement.Key} PersonIds must be unique");
        foreach (IGrouping<string, PersonRecord> house in first.People.GroupBy(p => p.HouseholdId))
            Check.That(house.Select(p => p.GivenName).Distinct(StringComparer.OrdinalIgnoreCase).Count() == house.Count(),
                $"{settlement.Key} household {house.Key} must not repeat given names");

        for (int i = 0; i < first.People.Count; i++)
        {
            PersonRecord a = first.People[i], b = second.People[i];
            Check.That(a.Id == b.Id && a.FullName == b.FullName && a.RoleId == b.RoleId && a.Look.ProfileId == b.Look.ProfileId
                && a.RecipeSeed == b.RecipeSeed, $"repeated resolution for {settlement.Key} must match exactly");
            Check.That(a.AgeBand != PersonAgeBand.Child, "Phase 1 adult stream must never produce Child");
            Check.That(people.Roles[a.RoleId].Placed, $"assigned role '{a.RoleId}' must be marked placed=true");
            Check.That(first.Find(a.Id) == a, "Find(PersonId) must locate resident");
        }
    }

    // TradingPost has no house slot — must still populate live-in traders in its trading house.
    TownSite postSite = TownSite.For(Seated("Shard Post", SettlementKind.TradingPost, 60_000, 10_000, farmed: false, inland: true), towns, Flat)!;
    TownRoster postRoster = TownPopulation.Resolve(TestWorldSeed, postSite, towns, "valley:frontier", culture, people);
    Check.That(postRoster.People.Count >= 1 && postRoster.People.Any(p => p.RoleId is "trader" or "provisioner"),
        "TradingPost without house slots must populate live-in trader/provisioner");
});

Check.Section("cross-bucket composition produces distinct valley/shading variety and respects fortune density", () =>
{
    // Pick two valleys whose regional traditions have different shadings (e.g., spanish salt-saints vs french foul-lamps).
    string? spanishValley = null, frenchValley = null;
    for (int v = 0; v < 500 && (spanishValley is null || frenchValley is null); v++)
    {
        string valley = $"reach:{v * 1000}:0";
        CultureTradition[] vars = culture.VarietiesOf(valley);
        if (spanishValley is null && vars.Length > 0 && vars[0].Shading == "spanish") spanishValley = valley;
        if (frenchValley is null && vars.Length > 0 && vars[0].Shading == "french") frenchValley = valley;
    }

    Check.That(spanishValley is not null && frenchValley is not null, "expected to find valleys with spanish and french primary regional traditions");

    TownSite villageSite = TownSite.For(Seated("Birch Glen", SettlementKind.Village, -40_000, 20_000, farmed: true), towns, Flat)!;
    TownRoster spanishRoster = TownPopulation.Resolve(TestWorldSeed, villageSite, towns, spanishValley!, culture, people);
    TownRoster frenchRoster = TownPopulation.Resolve(TestWorldSeed, villageSite, towns, frenchValley!, culture, people);

    int spanishCount = spanishRoster.People.Count(p => p.Shading == "spanish");
    int frenchCount = frenchRoster.People.Count(p => p.Shading == "french");
    Check.That(spanishCount > 0, "village in a spanish-shaded valley should have spanish-shaded residents");
    Check.That(frenchCount > 0, "village in a french-shaded valley should have french-shaded residents");
    Check.That(spanishRoster.People.Select(p => p.FullName).SequenceEqual(frenchRoster.People.Select(p => p.FullName)) == false,
        "different valley traditions must change resolved resident names/cultural composition");
});

Check.Section("block swaps (#11407) preserve existing residents' PersonIds and adult/child slot keys stay disjoint", () =>
{
    // Verify adult slot key vs reserved child slot key never collide.
    PersonId adult0 = TownPopulation.TownSlotId("town:Port Lee", TownPopulation.AdultSlotKey(1, 0, "house-north", 0));
    PersonId child0 = TownPopulation.TownSlotId("town:Port Lee", TownPopulation.ChildSlotKey(1, 0, "house-north", 0));
    Check.That(adult0 != child0, "adult and child slot keys must hash to distinct PersonIds");

    // Take a town with a house-lot block (or swap a houses block to its -lot variant) and verify surviving houses keep identical IDs/names.
    Settlement townSettlement = Seated("Alder Reach", SettlementKind.Town, -50_000, 35_000, farmed: true);
    TownSite baseSite = TownSite.For(townSettlement, towns, Flat)!;
    (int Column, int Row, PlanCell Cell, string SwapTo)? target = null;
    foreach ((int col, int row, PlanCell cell) in baseSite.Plan.All())
    {
        if (!towns.SwapGroups.TryGetValue(cell.Variant, out string[]? alternatives) || alternatives is null) continue;
        string? swapVariant = alternatives.FirstOrDefault(v =>
            towns.Variants[v].Buildings.Count(b => b.Type == "house") != towns.Variants[cell.Variant].Buildings.Count(b => b.Type == "house"));
        if (swapVariant is not null)
        {
            target = (col, row, cell, swapVariant);
            break;
        }
    }

    Check.That(target is not null, "expected at least one swappable houses/houses-lot cell in a river town");
    (int sCol, int sRow, _, string swappedVariant) = target!.Value;
    TownSite swappedSite = TownSite.For(townSettlement, towns, Flat, swaps: [new TownSwap(sCol, sRow, swappedVariant, 10)])!;

    TownRoster before = TownPopulation.Resolve(TestWorldSeed, baseSite, towns, "valley:alder", culture, people);
    TownRoster after = TownPopulation.Resolve(TestWorldSeed, swappedSite, towns, "valley:alder", culture, people);

    Check.That(before.People.Count != after.People.Count, "swapping between houses and houses-lot should add or remove the lot's residents");

    // Every resident whose home building still exists after the swap keeps the exact same PersonId, surname, given name, gender, age and recipe seed.
    HashSet<string> sharedHomeKeys = before.Households.Select(h => h.Home.Key).Intersect(after.Households.Select(h => h.Home.Key), StringComparer.Ordinal).ToHashSet(StringComparer.Ordinal);
    Check.That(sharedHomeKeys.Count > 0, "expected surviving houses after single-cell swap");
    foreach (PersonRecord pBefore in before.People.Where(p => sharedHomeKeys.Contains(p.Home.Key)))
    {
        PersonRecord? pAfter = after.Find(pBefore.Id);
        Check.That(pAfter is not null, $"surviving resident {pBefore.FullName} ({pBefore.SlotKey}) must keep PersonId across block swap");
        Check.That(pAfter!.FullName == pBefore.FullName && pAfter.Gender == pBefore.Gender
            && pAfter.AgeBand == pBefore.AgeBand && pAfter.RecipeSeed == pBefore.RecipeSeed,
            $"surviving resident {pBefore.FullName} must keep identity & recipe seed across block swap");
    }
});

Check.Section("WorldNotable contract builds stable notable IDs without requiring a fixed settlement key", () =>
{
    PersonId id = TownPopulation.NotablePersonId("port-lee-reckoner-chief");
    WorldNotable notable = new(
        "port-lee-reckoner-chief",
        id,
        "Gideon",
        "Caldwell",
        PersonGender.Male,
        PersonAgeBand.MiddleAged,
        "reckoner",
        "scholar",
        "english",
        "steady-glass",
        SettlementKind.Port,
        HomeSettlementKey: null,
        people.Roles["reckoner"].Placed
            ? throw new InvalidOperationException("reckoner should remain unplaced")
            : new PersonLookSpec("townsman-merchant", "wy-townsman", people.Looks.SkinMode, people.Looks.IrisPx,
                1.78, 0.56, 0.35, 0.25, "#ddb496", "#3b2a1e", "#4d6a7a", "charcoal", "#35393e",
                new Dictionary<string, string>(), ["dark-coat"]),
        TownPopulation.NonZeroHash("notable|port-lee-reckoner-chief"));

    Check.That(notable.Id == TownPopulation.NotablePersonId("port-lee-reckoner-chief") && notable.FullName == "Gideon Caldwell",
        "WorldNotable contract should produce stable ID and full name");
});

return Check.Finish("People");
