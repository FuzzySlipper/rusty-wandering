using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using CraftSurvive.Game.Modules.Dungeons;
using CraftSurvive.Game.Modules.Terrain;
using CraftSurvive.Game.Modules.WorldGen;

namespace GoldenSeed;

/// <summary>
/// A planned system walked as the walking session's <c>craft.cave.plan way</c> walks it (#11417): its boxes generated as the
/// walking session generates them, laid on one grid of world cells with every mouth's tendril (the walker's measure of
/// openness, as GravityWay reads it), and the gravity walker (<see cref="CaveWalker"/>, no edits) run on it.
/// <list type="bullet">
/// <item>Each box's walker legs walked again on its finished voxels alone: a leg the carve made walkable that the stages after
/// it, or the touch-up's mending, left broken (#11417: box 0's legs to its resurgence port stopped 6 m under it). A leg broken
/// on the voxels is checked on the generator's own finished shape too: walkable there, the voxels differ (a ruin's kit is drawn
/// as meshes), and it is noted, not a fault.</item>
/// <item>Each shaft between two built boxes: from where the upper box's legs end beside its floor's hole, a body steps off and
/// falls; it must reach where the lower box's legs start under the hole or where they lead from it (#11417: L6 landed in a
/// 3-cell pocket over rock, and the lower box's legs started past that rock, in its body).</item>
/// <item>Each side mouth's reach, by box, and the way between every two side mouths.</item>
/// </list>
/// </summary>
internal static class SystemWalk
{
    /// <summary>Cells round the boxes the grid takes in, as GravityWay's.</summary>
    private const int Margin = 4;

    /// <summary>How near a mouth craft.cave.plan once looked for its passage's first point (#11480 replaced it), metres.</summary>
    private const float OldTendrilNearMouth = 12f;

    /// <summary>A built box: its index, placement, the cave the walking session admits, and the generator's report (its walker legs).</summary>
    internal sealed record Built(int Index, CavePlacement Box, UndergroundCave Cave, KarstCave.Report? Report, Func<Vector3, float>? Shape);

    /// <summary>A shaft walked: whether the fall from the upper box's end reaches where the lower box's legs start, and the cells it reaches in the lower box.</summary>
    internal sealed record Shaft(int Link, int Upper, int Lower, bool Landed, int LowerReach, string Detail);

    /// <summary>What a walk found.</summary>
    /// <param name="BrokenLegs">Legs broken on the generator's own finished shape: the carve or its touch-up failed them.</param>
    /// <param name="VoxelLegs">
    /// Legs that walk on the generator's shape and not on the admitted voxels: a ruin's kit is drawn as meshes the voxel walker
    /// cannot stand on (its floors and walls are air in the voxels), so these are noted, not faults.
    /// </param>
    internal sealed record Result(IReadOnlyList<string> Lines, IReadOnlyList<string> BrokenLegs, IReadOnlyList<string> VoxelLegs, IReadOnlyList<Shaft> Shafts)
    {
        internal bool Ok => BrokenLegs.Count == 0 && Shafts.All(s => s.Landed);
    }

    /// <summary>The boxes of a system built as the walking session builds them (all, or those listed).</summary>
    internal static List<Built> Build(PlannedUnderground.Placed placed, Func<double, double, double> ground, IEnumerable<int>? only = null)
    {
        List<Built> built = [];
        foreach (int index in only ?? Enumerable.Range(0, placed.System.Boxes.Count))
        {
            (ulong seed, CaveSetting setting, KarstCave.Settings settings) = PlannedCaveSettings.For(placed.System, index, UnderCaves.Settings(), ground);
            DungeonCandidate candidate = DungeonCandidates.Generate(DungeonApproach.Karst, seed, 0, 1d, null, setting, settings);
            built.Add(new Built(index, placed.Boxes[index], UnderCaves.Prepare(candidate, placed.Boxes[index]), candidate.Karst, candidate.Layout.Shape));
        }

        return built;
    }

    /// <summary>How open a cell of a box's interior is for the walker: its density where empty, rock (-1) where a block.</summary>
    private static float Openness(CaveInterior interior, int i, int j, int k)
    {
        int at = interior.Index(i, j, k);
        return interior.Materials[at] == TerrainConstants.EmptyMaterial ? interior.Densities[at] : -1f;
    }

    /// <summary>
    /// The legs of a box its finished voxels no longer walk (the box alone, as the generator's touch-up checks them), each with
    /// whether the generator's own shape fails it too (a carve fault) or only the voxels do.
    /// </summary>
    internal static List<(string Text, bool OnShape)> BrokenLegs(Built box)
    {
        CaveInterior interior = box.Cave.Interior;
        int sx = interior.SizeX, sy = interior.SizeY, sz = interior.SizeZ;
        bool[] solid = new bool[sx * sy * sz], rock = new bool[solid.Length];
        Parallel.For(0, sz, k =>
        {
            for (int j = 0; j < sy; j++)
            for (int i = 0; i < sx; i++)
            {
                float open = Openness(interior, i, j, k);
                int c = (((k * sy) + j) * sx) + i;
                solid[c] = open < CaveWalker.OpenAtLeast;
                rock[c] = open <= 0f;
            }
        });

        CaveWalker walker = new(sx, sy, sz, solid, rock: rock);
        // The generator's own finished shape, as its touch-up walked the legs: broken there too, the mending failed; else the voxels differ.
        CaveWalker? onShape = null;
        if (box.Shape is Func<Vector3, float> shape)
        {
            (bool[] shapeSolid, bool[] shapeRock) = CaveWalker.Cells(sx, sy, sz, shape);
            onShape = new CaveWalker(sx, sy, sz, shapeSolid, rock: shapeRock);
        }

        List<(string, bool)> broken = [];
        foreach (KarstCave.WalkerLeg leg in box.Report?.WalkerLegs ?? [])
        {
            if (!leg.Found || walker.Find(leg.From, leg.To, edits: false) is not null) continue;
            (int X, int Y, int Z) near = walker.Reach(leg.From).MinBy(c => Math.Abs(c.X - leg.To.X) + Math.Abs(c.Y - leg.To.Y) + Math.Abs(c.Z - leg.To.Z));
            bool onShapeToo = onShape is null || onShape.Find(leg.From, leg.To, edits: false) is null;
            // Where the shape fails it too: what the touch-up's mending would have to edit (none: no way even with edits).
            string mend = !onShapeToo || onShape is null ? "" : onShape.Find(leg.From, leg.To, edits: true) is CaveWalker.Way way
                ? $" (mendable on the shape: dig {string.Join(" ", way.Dug)} floor {string.Join(" ", way.Floored)})" : " (no way on the shape even with edits)";
            broken.Add(($"box {box.Index} leg {leg.Route}{(leg.Back ? " back" : "")} {leg.From}->{leg.To}: stops at {near}{mend}", onShapeToo));
        }

        return broken;
    }

    internal static Result Walk(PlannedUnderground.Placed placed, IReadOnlyList<Built> built)
    {
        UndergroundSystem system = placed.System;
        List<string> lines = [];
        List<(string Text, bool OnShape)> legs = [.. built.SelectMany(BrokenLegs)];
        List<string> broken = [.. legs.Where(l => l.OnShape).Select(l => l.Text)], voxelOnly = [.. legs.Where(l => !l.OnShape).Select(l => l.Text)];
        lines.AddRange(broken.Select(b => "BROKEN " + b));
        lines.AddRange(voxelOnly.Select(b => "voxels only (walks on the generator's shape) " + b));

        long x0 = built.Min(b => b.Box.BoxMinimum.X) - Margin, y0 = built.Min(b => b.Box.BoxMinimum.Y) - Margin, z0 = built.Min(b => b.Box.BoxMinimum.Z) - Margin;
        long x1 = built.Max(b => b.Box.BoxMaximum.X) + Margin, y1 = built.Max(b => b.Box.BoxMaximum.Y) + Margin, z1 = built.Max(b => b.Box.BoxMaximum.Z) + Margin;
        int sx = (int)(x1 - x0 + 1), sy = (int)(y1 - y0 + 1), sz = (int)(z1 - z0 + 1);
        bool[] solid = new bool[sx * sy * sz], rock = new bool[solid.Length];
        Parallel.For(0, sz, k =>
        {
            for (int j = 0; j < sy; j++)
            for (int i = 0; i < sx; i++)
            {
                long x = x0 + i, y = y0 + j, z = z0 + k;
                float openness = -1f;
                foreach (Built b in built)
                {
                    if (b.Box.InBox(x, y, z, out int bi, out int bj, out int bk))
                    {
                        openness = Openness(b.Cave.Interior, bi, bj, bk);
                        break;
                    }
                }

                if (openness < CaveWalker.OpenAtLeast)
                {
                    Vector3 centre = new(x + 0.5f, y + 0.5f, z + 0.5f);
                    openness = MathF.Max(openness, placed.Boxes.Max(p => p.TendrilOpen(centre)));
                }

                int cell = (((k * sy) + j) * sx) + i;
                solid[cell] = openness < CaveWalker.OpenAtLeast;
                rock[cell] = openness <= 0f;
            }
        });

        CaveWalker walker = new(sx, sy, sz, solid, rock: rock);
        (int, int, int) Cell(Vector3 p) => ((int)(MathF.Floor(p.X) - x0), (int)(MathF.Floor(p.Y) - y0), (int)(MathF.Floor(p.Z) - z0));
        (int, int, int) FromBox(Built b, (int X, int Y, int Z) local) => Cell(b.Box.ToWorld(new Vector3(local.X + 0.5f, local.Y + 0.5f, local.Z + 0.5f)));
        int BoxOf((int X, int Y, int Z) c)
        {
            foreach (Built b in built)
            {
                if (b.Box.InBox(c.X + x0, c.Y + y0, c.Z + z0, out _, out _, out _)) return b.Index;
            }

            return -1;
        }

        string Show(HashSet<(int X, int Y, int Z)> reach) =>
            string.Join(" ", reach.GroupBy(BoxOf).OrderBy(g => g.Key).Select(g => g.Key < 0 ? $"tendrils:{g.Count()}" : $"box{g.Key}:{g.Count()}"));

        // Each shaft between built boxes, from the upper box's floor-port end (where its legs bring a body to step off).
        List<Shaft> shafts = [];
        Dictionary<int, Built> byIndex = built.ToDictionary(b => b.Index);
        for (int l = 0; l < system.Links.Count; l++)
        {
            UndergroundLink link = system.Links[l];
            if (link.Kind != UndergroundLinkKind.Shaft || !byIndex.TryGetValue(link.FromBox, out Built? from) || !byIndex.TryGetValue(link.ToBox, out Built? to)) continue;
            (Built upper, Built lower) = link.FromFace == UndergroundFace.NegY ? (from, to) : (to, from);
            string upperRoute = "port:" + PlannedCaveSettings.LinkLabel(l, upper.Index, lower.Index), lowerRoute = "port:" + PlannedCaveSettings.LinkLabel(l, lower.Index, upper.Index);
            KarstCave.WalkerLeg? upperLeg = upper.Report?.WalkerLegs.FirstOrDefault(g => g.Route == upperRoute && !g.Back && g.Found);
            KarstCave.WalkerLeg? lowerLeg = lower.Report?.WalkerLegs.FirstOrDefault(g => g.Route == lowerRoute && !g.Back && g.Found);
            if (upperLeg is null || lowerLeg is null)
            {
                shafts.Add(new Shaft(l, upper.Index, lower.Index, false, 0, $"no walker leg for {(upperLeg is null ? upperRoute : lowerRoute)}"));
                lines.Add($"L{l} shaft {upper.Index}->{lower.Index}: {shafts[^1].Detail}");
                continue;
            }

            // Landed: the fall reaches where the lower box's legs start under the hole, or where they lead from it (the box's body).
            (int, int, int) start = FromBox(upper, upperLeg.To), landing = FromBox(lower, lowerLeg.To), body = FromBox(lower, lowerLeg.From);
            HashSet<(int X, int Y, int Z)> reach = walker.Reach(start);
            bool landed = reach.Contains(landing) || reach.Contains(body);
            shafts.Add(new Shaft(l, upper.Index, lower.Index, landed, reach.Count(c => BoxOf(c) == lower.Index),
                $"L{l} from {start} reach {Show(reach)}; box {lower.Index}'s legs start at {landing} and lead from {body}{(landed ? "" : ", NEITHER REACHED")}"));
            lines.Add($"L{l} shaft {upper.Index}->{lower.Index}: {shafts[^1].Detail}");
        }

        // Each side mouth's tendril's inner end, settled on the floor: where craft.cave.plan way starts and ends.
        Dictionary<int, (int, int, int)> mouthStarts = [];
        for (int m = 0; m < system.Mouths.Count; m++)
        {
            UndergroundMouth mouth = system.Mouths[m];
            if (mouth.Face == UndergroundFace.PosY || !byIndex.ContainsKey(mouth.BoxIndex)) continue;
            if (PlannedCaves.MouthTendril(system, placed.Boxes[mouth.BoxIndex], m) is not CaveTendril tendril)
            {
                lines.Add($"M{m} ({mouth.Kind}, box {mouth.BoxIndex}): no passage in its box's placement");
                continue;
            }

            (int fx, int fy, int fz) = Cell(tendril.Path[^1]);
            if (walker.Settle(fx, fy, fz, across: 3, down: 6) is not (int, int, int) start)
            {
                lines.Add($"M{m} ({mouth.Kind}, box {mouth.BoxIndex}): no floor near its tendril's end");
                continue;
            }

            mouthStarts[m] = start;
            lines.Add($"M{m} ({mouth.Kind}, box {mouth.BoxIndex}) from {start}: reach {Show(walker.Reach(start))}");
        }

        foreach (int a in mouthStarts.Keys)
        foreach (int b in mouthStarts.Keys)
        {
            if (a == b) continue;
            CaveWalker.Way? way = walker.Find(mouthStarts[a], mouthStarts[b], edits: false);
            lines.Add(string.Create(CultureInfo.InvariantCulture, $"way M{a}->M{b}: {(way is null ? "none" : $"{way.Cells.Count} cells, {way.Drops} drops, {way.Climbs} climbs")}"));
        }

        return new Result(lines, broken, voxelOnly, shafts);
    }

    /// <summary>system-walk: one system, all its boxes or those listed.</summary>
    internal static int Run(PlannedUnderground underground, string id, IEnumerable<int>? only, Action<string> log)
    {
        PlannedUnderground.Placed placed = underground.System(id) ?? throw new ArgumentException($"The plan has no system {id}.");
        UndergroundSystem system = placed.System;
        log($"{id}: {system.Boxes.Count} boxes, {system.Links.Count} links, {system.Mouths.Count} mouths");
        for (int l = 0; l < system.Links.Count; l++) log($"  L{l}: {system.Links[l]}");
        for (int m = 0; m < system.Mouths.Count; m++) log($"  M{m}: {system.Mouths[m]}");
        Stopwatch clock = Stopwatch.StartNew();
        List<Built> built = Build(placed, underground.Surface, only);
        log(FormattableString.Invariant($"built {built.Count} boxes in {clock.Elapsed.TotalSeconds:F0} s"));
        Result result = Walk(placed, built);
        foreach (string line in result.Lines) log(line);
        log(result.Ok ? "ok: every leg walks on the generator's finished shape and every shaft's fall reaches the box below's legs" : "FAILED");
        return result.Ok ? 0 : 1;
    }

    /// <summary>
    /// resurgence-shafts: every system whose resurgence box has a shaft (#11417), its resurgence box and the box at each shaft's
    /// other end built and walked. A fault is a leg broken on a box's finished voxels, or a shaft whose fall misses where the box
    /// below's legs start. --every N reads every Nth tile row and column; --limit N walks the first N systems by id.
    /// </summary>
    internal static int Census(WorldMap map, PlannedUnderground underground, int every, int limit, string output, Action<string> log, IReadOnlyList<string>? only = null)
    {
        UndergroundPlanner planner = underground.Planner;
        int half = (int)Math.Ceiling((map.Radius - (MapRegions.TileSpacing * 0.5)) / MapRegions.TileSpacing), side = (half * 2) + 1;
        Stopwatch clock = Stopwatch.StartNew();
        List<(string Id, int Box, int[] Boxes)> candidates = [];
        object gate = new();
        void Consider(UndergroundSystem system)
        {
                    foreach (UndergroundMouth mouth in system.Mouths.Where(m => m.Kind == UndergroundMouthKind.Resurgence && m.Face != UndergroundFace.PosY))
                    {
                        int r = mouth.BoxIndex;
                        int[] partners = [.. system.Links.Where(l => l.Kind == UndergroundLinkKind.Shaft && (l.FromBox == r || l.ToBox == r)).Select(l => l.FromBox == r ? l.ToBox : l.FromBox).Distinct()];
                        if (partners.Length > 0)
                        {
                            lock (gate) candidates.Add((system.Id, r, [r, .. partners]));
                        }
                    }
        }

        // Every side mouth's own passage, and those whose first point lies farther from the mouth than the old lookup by nearness
        // reached (#11480: a monumental entrance's passage starts at its port's height), which craft.cave.plan could not find.
        int sideMouths = 0;
        List<string> farStarts = [];
        void CountMouths(UndergroundSystem system)
        {
            IReadOnlyList<CavePlacement> placements = PlannedCaves.Placements(system);
            for (int m = 0; m < system.Mouths.Count; m++)
            {
                UndergroundMouth mouth = system.Mouths[m];
                if (mouth.Face == UndergroundFace.PosY) continue;
                Interlocked.Increment(ref sideMouths);
                Vector3 at = new((float)mouth.WorldX, (float)mouth.WorldY + PlannedCaves.StartAboveGround, (float)mouth.WorldZ);
                if (PlannedCaves.MouthTendril(system, placements[mouth.BoxIndex], m) is not CaveTendril tendril || Vector3.Distance(tendril.Path[0], at) >= OldTendrilNearMouth)
                {
                    lock (gate) farStarts.Add(FormattableString.Invariant($"{system.Id} M{m} ({mouth.Kind}{(mouth.Monumental ? ", monumental" : "")})"));
                }
            }
        }

        // --only: the systems named; else every system on the tiles read.
        foreach (string id in only ?? [])
        {
            if (underground.System(id)?.System is UndergroundSystem system) Consider(system);
        }

        for (int row = 0; row < side && only is null; row += every)
        {
            int tz = row - half;
            Parallel.For(0, (side + every - 1) / every, c =>
            {
                int tx = (c * every) - half;
                foreach (UndergroundSite site in planner.Skeleton(tx, tz).Sites)
                {
                    if (planner.SystemAt(site) is not UndergroundSystem plan) continue;
                    CountMouths(plan);
                    if (!plan.Links.Any(l => l.Kind == UndergroundLinkKind.Shaft)) continue;
                    if (underground.System(site.Id)?.System is UndergroundSystem system) Consider(system);
                }
            });
        }

        farStarts.Sort(StringComparer.Ordinal);
        log(FormattableString.Invariant($"side mouths: {sideMouths}; {farStarts.Count} whose passage starts {OldTendrilNearMouth:F0} m or more from the mouth (the old lookup by nearness missed them): {string.Join(", ", farStarts.Take(20))}{(farStarts.Count > 20 ? ", ..." : "")}"));
        candidates = [.. candidates.DistinctBy(c => (c.Id, c.Box)).OrderBy(c => c.Id, StringComparer.Ordinal)];
        log(FormattableString.Invariant($"resurgence boxes with a shaft: {candidates.Count} (every {every}), found in {clock.Elapsed.TotalSeconds:F0} s"));
        List<string> rows = ["system\tbox\tboxes\tshafts\tlanded\tlowerReach\tbrokenLegs\tvoxelOnlyLegs\tseconds"];
        int faults = 0, walked = 0;
        foreach ((string id, int box, int[] boxes) in candidates.Take(limit))
        {
            Stopwatch one = Stopwatch.StartNew();
            PlannedUnderground.Placed placed = underground.System(id)!;
            Result result = Walk(placed, Build(placed, underground.Surface, boxes));
            walked++;
            if (!result.Ok) faults++;
            rows.Add(string.Join('\t', id, box, string.Join(",", boxes), string.Join(",", result.Shafts.Select(s => $"L{s.Link}:{s.Upper}->{s.Lower}")),
                string.Join(",", result.Shafts.Select(s => s.Landed ? 1 : 0)), string.Join(",", result.Shafts.Select(s => s.LowerReach)), result.BrokenLegs.Count, result.VoxelLegs.Count,
                one.Elapsed.TotalSeconds.ToString("F0", CultureInfo.InvariantCulture)));
            log($"  {id} box {box} (boxes {string.Join(",", boxes)}): {(result.Ok ? "ok" : "FAULT")}; {string.Join("; ", result.Shafts.Select(s => s.Detail))}{(result.BrokenLegs.Count > 0 ? "; BROKEN " + string.Join("; ", result.BrokenLegs) : "")}{(result.VoxelLegs.Count > 0 ? $"; {result.VoxelLegs.Count} legs broken on the voxels only" : "")}");
        }

        Directory.CreateDirectory(output);
        string path = Path.Combine(output, "resurgence-shafts.tsv");
        File.WriteAllLines(path, rows);
        log(FormattableString.Invariant($"resurgence shafts: {walked} systems walked, {faults} with a fault, in {clock.Elapsed.TotalMinutes:F1} min; wrote {path}"));
        return faults == 0 ? 0 : 1;
    }
}
