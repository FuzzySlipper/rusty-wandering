using System.Diagnostics;
using System.Globalization;
using System.Numerics;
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
        // STRUCTURE_ONLY=excavation:113,megastructure:112 censuses just those (their cities alone are laid out).
        HashSet<string>? only = Environment.GetEnvironmentVariable("STRUCTURE_ONLY") is string o ? [.. o.Split(',', StringSplitOptions.RemoveEmptyEntries)] : null;
        HashSet<int>? onlyCities = only is null ? null : [.. only.Select(id => int.Parse(id[(id.IndexOf(':') + 1)..], CultureInfo.InvariantCulture) / CanyonStructure.PerCityStride)];
        using ControllerWalk walker = new();
        foreach (BuriedCity city in underground.Cities)
        {
            if (onlyCities is not null && !onlyCities.Contains(city.Id)) continue;
            List<string> reasons = [];
            IReadOnlyList<PlannedUnderground.PlacedStructure> structures = underground.LayOut(city, reasons.Add);
            foreach (string reason in reasons) log("  turned down: " + reason);
            log(FormattableString.Invariant($"city {city.Id}: {structures.Count} structures ({clock.Elapsed.TotalSeconds:F0} s)"));
            foreach (PlannedUnderground.PlacedStructure placed in structures)
            {
                if (only is not null && !only.Contains(placed.Structure.Id)) continue;
                (JsonObject row, bool passes) = placed.Structure.Megastructure is not null ? DescribeMegastructure(placed, underground.Ground) : Describe(placed, underground.Ground);
                // The way in from the canyon's floor, walked by the live controller (#11385).
                ControllerWalk.Result walkIn = WalkIn(placed, recipe, underground.Ground, walker);
                row["walkIn"] = new JsonObject
                {
                    ["reached"] = walkIn.Reached, ["along"] = Math.Round(walkIn.Along, 1), ["stop"] = walkIn.Stop,
                    ["end"] = new JsonArray(Math.Round(walkIn.End.X, 1), Math.Round(walkIn.End.Y, 1), Math.Round(walkIn.End.Z, 1)),
                    ["heights"] = new JsonArray([.. walkIn.Heights.Select(h => (JsonNode)h)]),
                };
                row["summary"] = row["summary"]!.GetValue<string>() + "; walk in from the canyon's floor " + walkIn;
                passes &= walkIn.Reached;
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

    private static (JsonObject Row, bool Passes) Describe(PlannedUnderground.PlacedStructure placed, Func<double, double, double> ground)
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
        string water = "";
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

            // The diggers' water works above it (#11398): its dam and flume, or why it has none.
            if (structure.Water is DiggerWaterWorks works)
            {
                int Spans(FlumeState state) => works.Flume.Count(f => f.State == state);
                Vector3 end = works.Flume[^1].From;
                row["water"] = new JsonObject
                {
                    ["reach"] = works.Reach, ["gate"] = new JsonArray(Math.Round(works.Gate.X, 1), Math.Round(works.Gate.Y, 1), Math.Round(works.Gate.Z, 1)),
                    ["crestOverBed"] = Math.Round(works.Crest - works.Gate.Y, 1), ["damLength"] = Math.Round(works.DamLength, 1),
                    ["damFromPortal"] = Math.Round(Math.Sqrt(((works.Gate.X - site.OriginX) * (works.Gate.X - site.OriginX)) + ((works.Gate.Z - site.OriginZ) * (works.Gate.Z - site.OriginZ)))),
                    ["flumeMetres"] = Math.Round(works.FlumeMetres), ["spans"] = works.Flume.Count, ["sagging"] = Spans(FlumeState.Sagging),
                    ["fallen"] = Spans(FlumeState.Fallen), ["hanging"] = Spans(FlumeState.Hanging),
                    ["blocks"] = works.Boxes.Count(b => b.Material == WorksMaterial.Masonry), ["silt"] = works.Boxes.Count(b => b.Material == WorksMaterial.Silt),
                    ["posts"] = works.Boxes.Count(b => b.Material == WorksMaterial.Timber && b.Collides),
                    ["tallestPost"] = Math.Round(works.Boxes.Where(b => b.Material == WorksMaterial.Timber).Select(b => 2 * b.Half.Y).DefaultIfEmpty(0).Max(), 1),
                    ["flumeEnd"] = new JsonArray(Math.Round(end.X, 1), Math.Round(end.Y, 1), Math.Round(end.Z, 1)),
                };
                water = FormattableString.Invariant(
                    $"; dam {works.Crest - works.Gate.Y:F0} m by {works.DamLength:F0} m on {(works.Reach < 0 ? "a dry gully" : $"reach {works.Reach}")}, {Math.Sqrt(((works.Gate.X - site.OriginX) * (works.Gate.X - site.OriginX)) + ((works.Gate.Z - site.OriginZ) * (works.Gate.Z - site.OriginZ))):F0} m from the portal, flume {works.FlumeMetres:F0} m in {works.Flume.Count} spans");
            }
            else
            {
                row["water"] = new JsonObject { ["none"] = structure.NoWater };
                water = "; no water works: " + structure.NoWater;
            }

            // The approach: walked from inside the portal to the passage's top.
            ExcavationBoxes.Built approach = ExcavationBoxes.Build(structure, 0, ground);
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
            ExcavationBoxes.Built hall = ExcavationBoxes.Build(structure, 1, ground);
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

            // The spoil fan (#11327), where its box was kept: how many columns it raises and how thick it lies at most.
            string fan = "no spoil box";
            int spoilBox = structure.Boxes.ToList().FindIndex(b => b.Role == StructureBoxRole.Spoil);
            if (spoilBox >= 0)
            {
                ExcavationBoxes.Built spoil = ExcavationBoxes.Build(structure, spoilBox, ground);
                int columns = 0, thickest = 0;
                for (int z = 0; z < CavePlacement.SizeZ; z++)
                for (int x = 0; x < CavePlacement.SizeX; x++)
                {
                    int deep = Enumerable.Range(0, CavePlacement.SizeY).Count(y => spoil.Authored[Index(x, y, z)]);
                    if (deep == 0) continue;
                    columns++;
                    thickest = Math.Max(thickest, deep - 1);
                }

                row["spoil"] = new JsonObject { ["columns"] = columns, ["thickest"] = thickest, ["readout"] = spoil.Readout };
                fan = FormattableString.Invariant($"spoil fan {columns} columns, {thickest} m at most");
            }

            summary.Append(FormattableString.Invariant(
                $": hall {plan.HallHeight} m, {plan.Buildings.Count} buildings ({string.Join("/", plan.Buildings.Select(b => $"{b.Width}x{b.Depth}x{b.Storeys}{(b.HalfDug ? " half-dug" : "")}"))}), {plan.Pillars.Count} pillars; passage {(climbs && returns ? "walks" : "FAILS")}, rooms {anchorsReached}/{anchors.Count}, vault {(vaultReached ? "reached" : "NOT reached")}; {fan}"));
        }

        summary.Append(water);
        row["summary"] = summary.ToString();
        return (row, passes);
    }

    /// <summary>
    /// A megastructure: its plan, the whole building built offline and walked from the talus's foot on the canyon's floor (the
    /// building's voxels, and the ground's air or rock wherever it holds none) to every space and the vault; each box built too.
    /// </summary>
    private static (JsonObject Row, bool Passes) DescribeMegastructure(PlannedUnderground.PlacedStructure placed, Func<double, double, double> ground)
    {
        CanyonStructure structure = placed.Structure;
        CanyonStructureSite site = structure.Site;
        MegastructurePlan plan = structure.Megastructure!;
        (JsonObject row, bool _) = Describe(placed, ground);
        MegastructureBoxes.Whole whole = MegastructureBoxes.WholeOf(structure, ground);
        int sx = whole.SizeX, sz = whole.SizeZ;
        DungeonVolume walk = new(sx / 16, CavePlacement.BoxChunksY, sz / 16, BlockId.Stone);
        for (int z = 0; z < sz; z++)
        for (int y = 0; y < CavePlacement.SizeY; y++)
        for (int x = 0; x < sx; x++)
        {
            int at = whole.Index(x, y, z);
            BlockId b = whole.Authored[at] ? whole.Volume.At(x, y, z) : y + 0.5f > whole.Ground[(z * sx) + x] ? BlockId.Air : BlockId.Stone;
            walk.Set(x, y, z, b);
        }

        if (Environment.GetEnvironmentVariable("STRUCTURE_DEBUG") == structure.Id)
        {
            int zl = whole.Opening.Z;
            Console.WriteLine($"debug {structure.Id}: base {structure.Boxes[0].BaseY} foot {site.FootY} sill(local) {whole.SillY} opening {whole.Opening} talus {whole.TalusFoot} acrossStart {plan.AcrossStart} gate z {zl}");
            for (int x = 0; x < 30; x++)
            {
                StringBuilder col = new();
                for (int y = 0; y < 30; y++)
                {
                    int at = whole.Index(x, y, zl);
                    BlockId b = whole.Volume.At(x, y, zl);
                    col.Append(!whole.Authored[at] ? (y + 0.5f > whole.Ground[(zl * sx) + x] ? ',' : ' ') : b == BlockId.Air ? '.' : b is BlockId.Dirt or BlockId.Gravel or BlockId.Rubble ? '%' : b == BlockId.Flowstone ? '~' : '#');
                }

                Console.WriteLine(FormattableString.Invariant($"  x{x,2} g{whole.Ground[(zl * sx) + x],6:F1} {col}"));
            }
        }

        // From the canyon's floor at the talus's foot.
        (int fx, int fz) = whole.TalusFoot;
        // The first cell a body stands in over the canyon's floor there (on the talus, where it lies over the ground).
        int fy = Math.Clamp((int)Math.Floor(whole.Ground[(fz * sx) + fx]), 1, CavePlacement.SizeY - 3);
        while (fy < CavePlacement.SizeY - 3 && !DungeonWalk.Standable(walk, fx, fy, fz)) fy++;
        DungeonCell start = new(fx, fy, fz);
        HashSet<DungeonCell> reached = DungeonWalk.Reachable(walk, start);
        if (Environment.GetEnvironmentVariable("STRUCTURE_DEBUG") == structure.Id)
        {
            Console.WriteLine($"walk start {start} standable {DungeonWalk.Standable(walk, start.X, start.Y, start.Z)} reached {reached.Count}");
            foreach (int z in new[] { whole.Opening.Z - 2, whole.Opening.Z, whole.Opening.Z + 2 })
            {
                Console.WriteLine($"  z{z}: " + string.Join(" ", Enumerable.Range(0, 20).Select(x =>
                {
                    DungeonCell? c = reached.Where(r => r.X == x && r.Z == z).Select(r => (DungeonCell?)r).FirstOrDefault();
                    int top = Enumerable.Range(0, 20).LastOrDefault(y => walk.At(x, y, z) != BlockId.Air, -1);
                    return $"{x}:{(c is DungeonCell cc ? cc.Y.ToString() : "-")}/{top}";
                })));
            }
        }
        int spacesReached = 0;
        JsonArray unreached = [];
        // Spaces the canyon took whole (every cell cut away) are not the building's any more: counted apart.
        HashSet<(int, int, int)> standing = [];
        for (int s = 0; s < plan.Storeys; s++)
        for (int i = 0; i < plan.CellsIn; i++)
        for (int j = 0; j < plan.CellsAcross; j++)
        {
            // Standing: its floor still under its middle, and air over it (the canyon did not take it).
            int x = (i * 8) + 4, y = MegastructureBoxes.Walked(s), z = (j * 8) + 4;
            if (whole.Authored[whole.Index(x, y - 1, z)] && whole.Volume.At(x, y - 1, z) != BlockId.Air && whole.Authored[whole.Index(x, y + 1, z)]) standing.Add((s, i, j));
        }

        foreach (MegaSpace space in plan.Spaces)
        {
            bool any = space.Cells.Where(c => c.S == space.Floor).Any(c =>
                DungeonWalk.Nearest(reached, new DungeonCell((c.I * 8) + 4, MegastructureBoxes.Walked(c.S), (c.J * 8) + 4)) is not null);
            // A space counts while it has a cell standing whole (not ragged: the canyon took its front, it is open to the canyon).
            if (!space.Cells.Any(c => standing.Contains((c.S, c.I, c.J)) && plan.Ragged?.Contains(c) != true)) continue;
            if (any) spacesReached++;
            else if (unreached.Count < 40) unreached.Add($"{space.Kind}#{space.Id}@{space.Cells[0].S},{space.Cells[0].I},{space.Cells[0].J}");
        }

        // The same from just inside the way in: what the building's own joins reach, apart from the climb from the canyon.
        int insideReached = 0;
        JsonObject unreachedKinds = [];
        if (whole.SillY >= 0)
        {
            DungeonCell inside = new(whole.Opening.X + 6, whole.SillY, whole.Opening.Z);
            HashSet<DungeonCell> within = DungeonWalk.Reachable(walk, DungeonWalk.Settle(walk, inside) ?? inside);
            if (Environment.GetEnvironmentVariable("STRUCTURE_DEBUG") == structure.Id)
            {
                Console.WriteLine($"inside start {inside} settled {DungeonWalk.Settle(walk, inside)} reached {within.Count}");
                int open = 0, shut = 0;
                foreach (MegaDoor d in plan.Doors)
                {
                    (int di, int dj) = d.Face switch { 0 => (1, 0), 1 => (-1, 0), 2 => (0, 1), _ => (0, -1) };
                    int x = (d.I * 8) + 4 + (di * 4), z = (d.J * 8) + 4 + (dj * 4), y = MegastructureBoxes.Walked(d.S) + 1;
                    if (x < 0 || z < 0 || x >= sx || z >= sz) continue;
                    if (whole.Volume.At(x, y, z) == BlockId.Air || whole.Volume.At(x - Math.Abs(dj), y, z - Math.Abs(di)) == BlockId.Air) open++;
                    else
                    {
                        shut++;
                        if (shut <= 12)
                        {
                            string k(int ss, int ii, int jj) => plan.Spaces.FirstOrDefault(sp => sp.Cells.Contains((ss, ii, jj)))?.Kind.ToString() ?? "none";
                            string dmg = string.Join(",", plan.Damage.Where(g => g.Cells.Contains((d.S, d.I, d.J)) || g.Cells.Contains((d.S, d.I + di, d.J + dj))).Select(g => g.Kind));
                            Console.WriteLine($"  shut {d} {k(d.S, d.I, d.J)}->{k(d.S, d.I + di, d.J + dj)} block {whole.Volume.At(x, y, z)} authored {whole.Authored[whole.Index(x, y, z)]} damage [{dmg}]");
                        }
                    }
                }

                Console.WriteLine($"doors {plan.Doors.Count}: open {open} shut {shut}; stairs {plan.Stairs.Count}; modules stairs {whole.Modules.Count(m => m.Shape == DungeonModules.Stair)}");
                // The plan's own reach, from the front row.
                Dictionary<(int, int, int), int> own = [];
                foreach (MegaSpace sp in plan.Spaces) foreach (var c in sp.Cells) own[c] = sp.Id;
                Dictionary<int, List<int>> links = [];
                void L(int a, int b) { if (!links.ContainsKey(a)) links[a] = []; if (!links.ContainsKey(b)) links[b] = []; links[a].Add(b); links[b].Add(a); }
                foreach (MegaDoor d in plan.Doors)
                {
                    (int di, int dj) = d.Face switch { 0 => (1, 0), 1 => (-1, 0), 2 => (0, 1), _ => (0, -1) };
                    if (own.TryGetValue((d.S, d.I, d.J), out int a) && own.TryGetValue((d.S, d.I + di, d.J + dj), out int b)) L(a, b);
                }

                foreach (MegaStair st in plan.Stairs) if (own.TryGetValue((st.S, st.FromI, st.FromJ), out int a) && own.TryGetValue((st.S + 1, st.ToI, st.ToJ), out int b)) L(a, b);
                HashSet<int> seen = [.. plan.Spaces.Where(sp => sp.Cells.Contains(plan.Entry)).Select(sp => sp.Id)];
                Queue<int> q = new(seen);
                while (q.Count > 0) { int a = q.Dequeue(); if (links.TryGetValue(a, out var ns)) foreach (int n in ns) if (seen.Add(n)) q.Enqueue(n); }
                Console.WriteLine($"plan reach {seen.Count}/{plan.Spaces.Count}");
                // The plan's links the walk did not cross: from a space it reached to one it did not.
                HashSet<int> walked = [.. plan.Spaces.Where(sp => sp.Cells.Where(c => c.S == sp.Floor).Any(c =>
                    DungeonWalk.Nearest(within, new DungeonCell((c.I * 8) + 4, MegastructureBoxes.Walked(c.S), (c.J * 8) + 4)) is not null)).Select(sp => sp.Id)];
                int shown = 0;
                foreach (MegaDoor d in plan.Doors)
                {
                    (int di, int dj) = d.Face switch { 0 => (1, 0), 1 => (-1, 0), 2 => (0, 1), _ => (0, -1) };
                    if (!own.TryGetValue((d.S, d.I, d.J), out int a) || !own.TryGetValue((d.S, d.I + di, d.J + dj), out int b)) continue;
                    if (walked.Contains(a) == walked.Contains(b) || shown++ > 10) continue;
                    int x = (d.I * 8) + 4 + (di * 4), z = (d.J * 8) + 4 + (dj * 4), w = MegastructureBoxes.Walked(d.S);
                    StringBuilder col = new();
                    foreach (int t in new[] { -2, -1, 0, 1 })
                    {
                        int xx = x + (di * t) - (dj != 0 ? 0 : 0), zz = z + (dj * t);
                        col.Append($" [{t}:");
                        for (int y = w - 1; y <= w + 3; y++) col.Append(walk.At(xx - (di == 0 ? 1 : 0), y, zz - (dj == 0 ? 1 : 0)) switch { BlockId.Air => '.', var bb => bb.ToString()[0] });
                        col.Append(']');
                    }

                    string kk(int id) => plan.Spaces[id].Kind.ToString();
                    Console.WriteLine($"  broken {d} {kk(a)}({walked.Contains(a)})->{kk(b)}({walked.Contains(b)}){col}");
                }

                string? cellEnv = Environment.GetEnvironmentVariable("STRUCTURE_CELL");
                if (cellEnv is not null)
                {
                    int[] c = [.. cellEnv.Split(',').Select(int.Parse)];
                    int w = MegastructureBoxes.Walked(c[0]);
                    for (int y = w + 3; y >= w - 1; y--)
                    {
                        Console.WriteLine($"  y{y - w,2}");
                        for (int z = (c[2] * 8) - 1; z <= (c[2] * 8) + 8; z++)
                        {
                            StringBuilder line = new("    ");
                            for (int x = (c[1] * 8) - 1; x <= (c[1] * 8) + 8; x++)
                            {
                                BlockId bb = walk.At(x, y, z);
                                line.Append(within.Contains(new DungeonCell(x, y, z)) ? '*' : bb == BlockId.Air ? '.' : bb.ToString()[0]);
                            }

                            Console.WriteLine(line.ToString());
                        }
                    }
                }

                foreach (MegaStair st in plan.Stairs)
                {
                    if (own.TryGetValue((st.S, st.FromI, st.FromJ), out int a) && own.TryGetValue((st.S + 1, st.ToI, st.ToJ), out int b) && walked.Contains(a) != walked.Contains(b))
                        Console.WriteLine($"  broken stair {st}");
                }
                HashSet<(int, int)> at = [.. within.Where(c => c.Y >= whole.SillY - 1 && c.Y <= whole.SillY + 1).Select(c => (c.X, c.Z))];
                for (int z = Math.Max(0, whole.Opening.Z - 30); z < Math.Min(sz, whole.Opening.Z + 30); z++)
                {
                    StringBuilder line = new();
                    for (int x = 0; x < Math.Min(sx, 110); x++)
                    {
                        BlockId b = walk.At(x, whole.SillY + 1, z);
                        line.Append(at.Contains((x, z)) ? '*' : b == BlockId.Air ? '.' : '#');
                    }

                    Console.WriteLine(line.ToString());
                }
            }
            foreach (MegaSpace space in plan.Spaces)
            {
                bool any = space.Cells.Where(c => c.S == space.Floor).Any(c =>
                    DungeonWalk.Nearest(within, new DungeonCell((c.I * 8) + 4, MegastructureBoxes.Walked(c.S), (c.J * 8) + 4)) is not null);
                if (any) insideReached++;
                else unreachedKinds[space.Kind.ToString()] = (unreachedKinds[space.Kind.ToString()]?.GetValue<int>() ?? 0) + 1;
            }
        }

        bool vaultReached = whole.Vault is not PlacedModule v || DungeonWalk.Nearest(reached, ModularDungeon.Floor(v, 0, 0)) is not null;
        bool sillReached = whole.SillY >= 0 && DungeonWalk.Nearest(reached, new DungeonCell(whole.Opening.X + 2, whole.SillY, whole.Opening.Z)) is not null;
        int spacesStanding = plan.Spaces.Count(sp => sp.Cells.Any(c => standing.Contains((c.S, c.I, c.J)) && plan.Ragged?.Contains(c) != true));
        double share = spacesStanding == 0 ? 0 : spacesReached / (double)spacesStanding;
        bool passes = sillReached && vaultReached && share >= MegastructureReachShare;
        JsonObject kinds = [];
        foreach (var group in plan.Spaces.GroupBy(sp => sp.Kind)) kinds[group.Key.ToString()] = group.Count();
        JsonObject damage = [];
        foreach (var group in plan.Damage.GroupBy(d => d.Kind)) damage[group.Key.ToString()] = group.Count();
        int kitPieces = 0;
        for (int b = 0; b < placed.Boxes.Count; b++) kitPieces += MegastructureBoxes.Build(structure, b, ground).Candidate.Layout.Kit.Count;
        row["megastructure"] = new JsonObject
        {
            ["kind"] = plan.Kind.ToString(), ["cellsIn"] = plan.CellsIn, ["cellsAcross"] = plan.CellsAcross, ["storeys"] = plan.Storeys,
            ["groundStorey"] = plan.GroundStorey, ["spaces"] = plan.Spaces.Count, ["spaceKinds"] = kinds, ["doors"] = plan.Doors.Count, ["stairs"] = plan.Stairs.Count,
            ["damage"] = damage, ["damagedShare"] = Math.Round(plan.DamagedShare, 2), ["tornCells"] = whole.TornCells, ["sillY"] = plan.TornSillY,
            ["faceIn"] = plan.TornFaceIn, ["talusRise"] = plan.TornSillY - site.FootY, ["kitPieces"] = kitPieces,
        };
        row["walk"] = new JsonObject
        {
            ["passes"] = passes, ["sillReached"] = sillReached, ["spaces"] = plan.Spaces.Count, ["spacesStanding"] = spacesStanding, ["spacesReached"] = spacesReached,
            ["vaultReached"] = vaultReached, ["unreached"] = unreached, ["insideReached"] = insideReached, ["insideUnreachedKinds"] = unreachedKinds,
        };
        JsonArray maps = [];
        for (int s = 0; s < plan.Storeys; s++)
        {
            JsonArray rows = [];
            int y = MegastructureBoxes.Walked(s) + 1;
            for (int z = 0; z < sz; z++)
            {
                StringBuilder line = new(sx);
                for (int x = 0; x < sx; x++)
                {
                    int at = whole.Index(x, y, z);
                    BlockId b = whole.Volume.At(x, y, z);
                    line.Append(!whole.Authored[at] ? (y + 0.5f > whole.Ground[(z * sx) + x] ? ',' : ' ') : b == BlockId.Air ? '.'
                        : b is BlockId.Dirt or BlockId.Gravel or BlockId.Rubble ? '%' : b == BlockId.Flowstone ? '~' : '#');
                }

                rows.Add(line.ToString());
            }

            maps.Add(rows);
        }

        row["storeyMaps"] = maps;
        row["summary"] = FormattableString.Invariant(
            $"{structure.Id} city {site.City} at {site.OriginX},{site.FootY},{site.OriginZ}: {plan.Kind} {plan.CellsIn}x{plan.CellsAcross} cells, {plan.Storeys} storeys, {plan.Spaces.Count} spaces, damage {plan.DamagedShare:P0}, torn {whole.TornCells} cells, talus {plan.TornSillY - site.FootY} m; sill {(sillReached ? "reached" : "NOT reached")}, spaces {spacesReached}/{spacesStanding} (inside {insideReached}), vault {(vaultReached ? "reached" : "NOT reached")}");
        return (row, passes);
    }

    /// <summary>A walk in from the canyon's floor is given this long, and has reached the inside within this of its goal.</summary>
    private const float WalkInSeconds = 30f, WalkInReach = 2.5f;

    /// <summary>
    /// The way in walked as a player walks it (#11385): every box of the structure admitted as the walking session admits it,
    /// the live controller walked in, steered at the goal, from where <c>craft.canyon.structure goto</c> stands a player, to the first
    /// box's inside.
    /// </summary>
    private static ControllerWalk.Result WalkIn(PlannedUnderground.PlacedStructure placed, TerrainRecipe recipe, Func<double, double, double> ground, ControllerWalk walker)
    {
        CanyonStructure structure = placed.Structure;
        List<(CavePlacement, UndergroundCave)> boxes = [.. placed.Boxes.Select((placement, i) => (placement, structure.Megastructure is not null
            ? MegastructureBoxes.Prepare(structure, i, placement, ground, preKit: true) : ExcavationBoxes.Prepare(structure, i, placement, ground, preKit: true)))];
        return walker.Walk(recipe, boxes, structure.ApproachStand, structure.InwardHeading, structure.Inside, WalkInReach, WalkInSeconds);
    }

    /// <summary>A megastructure passes its walk when at least this share of its standing spaces is reached from the canyon's floor.</summary>
    private const double MegastructureReachShare = 0.95;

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
