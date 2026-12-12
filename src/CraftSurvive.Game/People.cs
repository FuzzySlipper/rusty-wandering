using System.Globalization;
using System.Text;
using CraftSurvive.Game.Modules.People;
using CraftSurvive.Game.Modules.Towns;
using CraftSurvive.Game.Modules.World;
using CraftSurvive.Game.Modules.WorldGen;
using Rusty.Engine;

namespace CraftSurvive.Game;

/// <summary>
/// Deterministic lazy human residents for walked settlements (#11637): loads <see cref="TownCulture"/> and
/// <see cref="PeopleCatalog"/> once from staged product content, resolves any settlement's roster on demand from the world
/// seed and its stood <see cref="TownSite"/>, and exposes live census/inspection debug commands.
/// </summary>
public sealed partial class CraftSurviveProduct
{
    private const string CultureCatalogPath = "culture/catalog.json";

    private readonly TownCulture townCulture;
    private readonly PeopleCatalog peopleCatalog;

    private static TownCulture ReadTownCulture(ProductContent content) =>
        TownCulture.Read(content.ReadText(CultureCatalogPath));

    /// <summary>Computes a settlement's valley key using the world's walked drainage, matching <see cref="WorldExport"/>.</summary>
    private string ValleyOf(Modules.WorldGen.Settlement settlement)
    {
        WorldMap map = worlds.Current.Map;
        MapDrainage? drainage = map.Scale.Continental ? MapRegions.For(map).Drainage : null;
        if (drainage is null)
            return TownCulture.Valley(-1, _ => -1, _ => 0, _ => "", 0, settlement.X, settlement.Z);

        IReadOnlyList<Reach> reaches = drainage.Network.Reaches;
        return TownCulture.Valley(
            settlement.Reach,
            index => reaches[index].Downstream,
            index => reaches[index].CatchmentSquareKilometres,
            index => WorldExport.ReachKey(drainage, reaches[index]),
            reaches.Count,
            settlement.X,
            settlement.Z);
    }

    /// <summary>Resolves one stood town's human population lazily from the current world seed.</summary>
    private TownRoster ResolvePeople(TownSite site)
    {
        ulong worldSeed = unchecked((ulong)worlds.Current.Map.Configuration.Seed);
        return TownPopulation.Resolve(worldSeed, site, townContent, ValleyOf(site.Settlement), townCulture, peopleCatalog);
    }

    private TownSite? ResolveTownForPeople(string name) =>
        name is "" or "near" ? townPresence?.Site ?? NearestTown() : TownNamed(name);

    /// <summary>Live readout for <c>craft.people.census</c>: settlement totals, roles, shadings, traditions and households.</summary>
    private string PeopleCensusReadout(string townName)
    {
        if (!worldBuilt) return "no world";
        if (ResolveTownForPeople(townName) is not TownSite site) return $"No town '{townName}'.";
        TownRoster roster = ResolvePeople(site);

        string roles = string.Join(", ", roster.People
            .GroupBy(p => p.RoleId)
            .OrderByDescending(g => g.Count())
            .ThenBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => $"{g.Key}:{g.Count()}"));
        string shadings = string.Join(", ", roster.People
            .GroupBy(p => p.Shading)
            .OrderByDescending(g => g.Count())
            .ThenBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => $"{g.Key}:{g.Count()}"));
        string traditions = string.Join(", ", roster.People
            .GroupBy(p => p.TraditionId)
            .OrderByDescending(g => g.Count())
            .ThenBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => $"{g.Key}:{g.Count()}"));
        int filledPosts = roster.WorkPosts.Count(p => p.AssigneeId is not null);

        StringBuilder sb = new();
        sb.AppendLine(string.Create(CultureInfo.InvariantCulture,
            $"{roster.SettlementKey} kind={roster.Kind} valley={roster.Valley} wealth={roster.Wealth} fortune={roster.Fortune} " +
            $"people={roster.People.Count} households={roster.Households.Count} workposts={filledPosts}/{roster.WorkPosts.Count}"));
        sb.AppendLine($"roles: {(roles.Length > 0 ? roles : "none")}");
        sb.AppendLine($"shadings: {(shadings.Length > 0 ? shadings : "none")}");
        sb.AppendLine($"traditions: {(traditions.Length > 0 ? traditions : "none")}");
        foreach (PersonRecord person in roster.People)
        {
            string work = person.Work is { } w ? w.Key : "none";
            sb.AppendLine(string.Create(CultureInfo.InvariantCulture,
                $"  {person.Id.ShortHex[..8]} {person.FullName} ({person.Gender.ToString().ToLowerInvariant()}/{PeopleCatalog.AgeBandName(person.AgeBand)}) " +
                $"role={person.RoleId} sched={person.ScheduleId} shading={person.Shading} trad={person.TraditionId} home={person.Home.Key} work={work} look={person.Look.ProfileId}/{person.Look.PaletteId}"));
        }

        return sb.ToString().TrimEnd();
    }

    /// <summary>Live readout for <c>craft.people.inspect</c>: full breakdown of one resolved resident.</summary>
    private string InspectPersonReadout(string query, string townName)
    {
        if (!worldBuilt) return "no world";
        if (ResolveTownForPeople(townName) is not TownSite site) return $"No town '{townName}'.";
        TownRoster roster = ResolvePeople(site);
        if (roster.FindByQuery(query) is not PersonRecord person)
            return $"No resident matching '{query}' in {roster.SettlementKey} ({roster.People.Count} residents).";

        string garments = person.Look.GarmentSlots.Count == 0
            ? "none"
            : string.Join(", ", person.Look.GarmentSlots.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => $"{kv.Key}={kv.Value}"));

        return string.Create(CultureInfo.InvariantCulture,
            $"id={person.Id.ShortHex} origin={person.Origin} town={person.SettlementKey} slot={person.SlotKey}\n" +
            $"name={person.FullName} household={person.HouseholdId} ({person.HouseholdKind}) gender={person.Gender} age={PeopleCatalog.AgeBandName(person.AgeBand)}\n" +
            $"role={person.RoleId} schedule={person.ScheduleId} wealth={person.Wealth} shading={person.Shading} tradition={person.TraditionId}\n" +
            $"home={person.Home.Key} ({person.Home.ContainerKey}/{person.Home.KitPiece ?? "none"}) work={(person.Work?.Key ?? "none")}\n" +
            $"traits=[{string.Join(", ", person.TraitTags)}] nudges=(evening={person.EveningSocialNudge:+0.00;-0.00;0.00}, devotional={person.DevotionalNudge:+0.00;-0.00;0.00})\n" +
            $"look={person.Look.ProfileId} archetype={person.Look.ArchetypeId} skinMode={person.Look.SkinMode} irisPx={person.Look.IrisPx} " +
            $"height={person.Look.HeightMetres:F3}m ageParam={person.Look.AgeParam:F3} muscle={person.Look.MuscleParam:F3} fat={person.Look.FatParam:F3}\n" +
            $"colours=(skin={person.Look.SkinTone}, hair={person.Look.HairColour}, eyes={person.Look.EyeColour}, palette={person.Look.PaletteId}:{person.Look.AccentColour})\n" +
            $"garments=[{garments}] tags=[{string.Join(", ", person.Look.WardrobeTags)}] recipeSeed={person.RecipeSeed:x16}");
    }
}
