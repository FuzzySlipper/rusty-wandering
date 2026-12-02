using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using CraftSurvive.Game.Modules.Content;
using CraftSurvive.Game.Modules.Dungeons;
using CraftSurvive.Game.Modules.WorldGen;

namespace GoldenSeed;

/// <summary>
/// The ruin canyons' structures (#11286, #11287): every city's, laid out as the game lays them out, each box built offline as the
/// walking session builds it, and walked: the portal to the passage's top, the hall's way in to every building's storeys and its
/// vault. Writes canyon-structures.json for the CMS (its plan, a floor map of each hall and the passage's profile).
/// </summary>
internal static class StructureCensus
{
    /// <summary>The hall's floor map samples this far over its walked floor (a body's chest).</summary>
    private const int MapOverFloor = 1;

    internal static int Run(TerrainRecipe recipe, WorldMap map, string output, Action<string> log)
    {
        if (recipe.Underground is not PlannedUnderground underground)
        {
            log("canyon structures: this world has no planned underground");
            return 1;
        }

        Stopwatch clock = Stopwatch.StartNew();
        JsonArray rows = [];
        int failing = 0;
        Dictionary<string, int> byKind = [];
        foreach (BuriedCity city in underground.Cities)
        {
            IReadOnlyList<PlannedUnderground.PlacedStructure> structures = underground.StructuresOf(city);
            log(FormattableString.Invariant($"city {city.Id}: {structures.Count} structures ({clock.Elapsed.TotalSeconds:F0} s)"));
            foreach (PlannedUnderground.PlacedStructure placed in structures)
            {
                (JsonObject row, bool passes) = Describe(placed);
                rows.Add(row);
                if (!passes) failing++;
                string kind = placed.Structure.Site.Kind.ToString();
                byKind[kind] = byKind.GetValueOrDefault(kind) + 1;
                log("  " + row["summary"]!.GetValue<string>());
            }
        }

        log(FormattableString.Invariant($"canyon structures: {rows.Count} ({string.Join(", ", byKind.Select(k => $"{k.Value} {k.Key}"))}) on {underground.Cities.Count} cities, {failing} failing their walk, {clock.Elapsed.TotalSeconds:F0} s"));
        JsonObject result = new()
        {
            ["$comment"] = "Ruin canyons' structures (#11286, #11287), from golden-seed canyon-structures: each structure's site, boxes and plan, its boxes built offline and walked.",
            ["generatorVersion"] = map.Configuration.GeneratorVersion,
            ["seed"] = map.Configuration.Seed,
            ["boxMetres"] = new JsonArray(CavePlacement.SizeX, CavePlacement.SizeY, CavePlacement.SizeZ),
            ["cities"] = new JsonArray([.. underground.Cities.Select(c => (JsonNode)new JsonObject
            {
                ["id"] = c.Id, ["x"] = Math.Round(c.X), ["z"] = Math.Round(c.Z), ["radius"] = Math.Round(c.Radius), ["cover"] = Math.Round(c.Cover, 1),
            })]),
            ["structures"] = rows,
        };
        Directory.CreateDirectory(output);
        string path = Path.Combine(output, "canyon-structures.json");
        File.WriteAllText(path, result.ToJsonString(new JsonSerializerOptions { WriteIndented = false }));
        log($"wrote {path}");
        return failing == 0 ? 0 : 2;
    }

    private static (JsonObject Row, bool Passes) Describe(PlannedUnderground.PlacedStructure placed)
    {
        CanyonStructure structure = placed.Structure;
        CanyonStructureSite site = structure.Site;
        JsonObject row = new()
        {
            ["id"] = structure.Id, ["index"] = structure.Index, ["kind"] = site.Kind.ToString().ToLowerInvariant(), ["city"] = site.City, ["gate"] = site.Gate,
            ["canyon"] = site.Canyon, ["origin"] = new JsonArray(site.OriginX, site.FootY, site.OriginZ), ["in"] = new JsonArray(site.InX, site.InZ),
            ["footY"] = site.FootY, ["oldGroundY"] = site.OldGroundY, ["rise"] = site.Rise, ["centreShare"] = Math.Round(site.CentreShare, 2),
            ["boxes"] = new JsonArray([.. placed.Boxes.Select((b, i) => (JsonNode)new JsonObject
            {
                ["index"] = i, ["role"] = structure.Boxes[i].Role.ToString().ToLowerInvariant(),
                ["min"] = new JsonArray(b.BoxMinimum.X, b.BoxMinimum.Y, b.BoxMinimum.Z), ["max"] = new JsonArray(b.BoxMaximum.X, b.BoxMaximum.Y, b.BoxMaximum.Z),
                ["offsetIn"] = structure.Boxes[i].OffsetIn, ["offsetAcross"] = structure.Boxes[i].OffsetAcross, ["baseY"] = structure.Boxes[i].BaseY,
            })]),
        };

        bool passes = true;
        StringBuilder summary = new(FormattableString.Invariant($"{structure.Id} city {site.City} at {site.OriginX},{site.FootY},{site.OriginZ} rise {site.Rise} m"));
        if (structure.Excavation is ExcavationPlan plan)
        {
            row["excavation"] = new JsonObject
            {
                ["hallHeight"] = plan.HallHeight, ["hallReach"] = plan.HallReach,
                ["buildings"] = new JsonArray([.. plan.Buildings.Select(b => (JsonNode)new JsonObject
                {
                    ["cellX"] = b.CellX, ["cellZ"] = b.CellZ, ["width"] = b.Width, ["depth"] = b.Depth, ["storeys"] = b.Storeys, ["halfDug"] = b.HalfDug, ["vault"] = b.Vault,
                })]),
                ["pillars"] = new JsonArray([.. plan.Pillars.Select(p => (JsonNode)new JsonArray(p.X, p.Z, p.Radius))]),
            };

            // The approach: walked from inside the portal to the passage's top.
            ExcavationBoxes.Built approach = ExcavationBoxes.Build(structure, 0);
            DungeonVolume a = approach.Voxels;
            DungeonCell portal = new((int)approach.Candidate.Layout.Arrival.X + 1, (int)approach.Candidate.Layout.Arrival.Y, (int)approach.Candidate.Layout.Arrival.Z);
            DungeonCell top = new(CavePlacement.SizeX - 1, (int)approach.Candidate.Layout.Exit.Y, (int)approach.Candidate.Layout.Exit.Z);
            HashSet<DungeonCell> walked = DungeonWalk.Reachable(a, portal);
            bool climbs = DungeonWalk.Nearest(walked, top) is not null;
            HashSet<DungeonCell> back = DungeonWalk.Reachable(a, top);
            bool returns = DungeonWalk.Nearest(back, portal) is not null;
            JsonArray profile = [];
            for (int x = 0; x < CavePlacement.SizeX; x++)
            {
                int y = Enumerable.Range(0, CavePlacement.SizeY).FirstOrDefault(y => approach.Authored[Index(x, y, CavePlacement.SizeZ / 2)] && a.At(x, y, CavePlacement.SizeZ / 2) == BlockId.Air, -1);
                profile.Add(y);
            }

            // The hall: from its way in to every building's storeys and the vault.
            ExcavationBoxes.Built hall = ExcavationBoxes.Build(structure, 1);
            DungeonLayout hallLayout = hall.Candidate.Layout;
            DungeonVolume h = hall.Voxels;
            DungeonCell arrival = new((int)hallLayout.Arrival.X, (int)hallLayout.Arrival.Y, (int)hallLayout.Arrival.Z);
            HashSet<DungeonCell> reached = DungeonWalk.Reachable(h, arrival);
            IReadOnlyList<DungeonCell> anchors = hall.Candidate.Plan.FloorAnchors;
            int anchorsReached = anchors.Count(c => DungeonWalk.Nearest(reached, c) is not null);
            bool vaultReached = hallLayout.RuinVault is not PlacedModule v || DungeonWalk.Nearest(reached, ModularDungeon.Floor(v, 0, 0)) is not null;
            passes = climbs && returns && anchorsReached == anchors.Count && vaultReached;
            row["walk"] = new JsonObject
            {
                ["passes"] = passes, ["passageClimbs"] = climbs, ["passageReturns"] = returns, ["rooms"] = anchors.Count, ["roomsReached"] = anchorsReached, ["vaultReached"] = vaultReached,
                ["unreached"] = new JsonArray([.. hallLayout.Modules.Where(m => DungeonWalk.Nearest(reached, ModularDungeon.Floor(m, 0, 0)) is null)
                    .Select(m => (JsonNode)$"{m.Shape.Name}@{m.X},{m.Y},{m.Z}t{m.Turns}")]),
            };
            row["approachReadout"] = approach.Readout;
            row["hallReadout"] = hall.Readout;
            row["passageProfile"] = profile;
            row["hallMap"] = FloorMap(hall, Excavations.HallFloorLocal + MapOverFloor);
            row["modules"] = hallLayout.Modules.Count;
            row["kitPieces"] = hallLayout.Kit.Count;
            row["ruinSize"] = hallLayout.RuinSize?.ToString();
            summary.Append(FormattableString.Invariant(
                $": hall {plan.HallHeight} m, {plan.Buildings.Count} buildings ({string.Join("/", plan.Buildings.Select(b => $"{b.Width}x{b.Depth}x{b.Storeys}{(b.HalfDug ? " half-dug" : "")}"))}), {plan.Pillars.Count} pillars; passage {(climbs && returns ? "walks" : "FAILS")}, rooms {anchorsReached}/{anchors.Count}, vault {(vaultReached ? "reached" : "NOT reached")}"));
        }

        row["summary"] = summary.ToString();
        return (row, passes);
    }

    /// <summary>A box's floor map at a height: '.' its air, '#' its building masonry, '%' its fill and rock, ' ' what passes through.</summary>
    private static JsonArray FloorMap(ExcavationBoxes.Built built, int y)
    {
        DungeonVolume volume = built.Voxels;
        JsonArray rows = [];
        for (int z = 0; z < CavePlacement.SizeZ; z++)
        {
            StringBuilder line = new(CavePlacement.SizeX);
            for (int x = 0; x < CavePlacement.SizeX; x++)
            {
                BlockId b = volume.At(x, y, z);
                line.Append(!built.Authored[Index(x, y, z)] ? ' ' : b == BlockId.Air ? '.' : b is BlockId.Dirt or BlockId.Gravel or BlockId.Rubble ? '%' : '#');
            }

            rows.Add(line.ToString());
        }

        return rows;
    }

    private static int Index(int x, int y, int z) => (((z * CavePlacement.SizeY) + y) * CavePlacement.SizeX) + x;
}
