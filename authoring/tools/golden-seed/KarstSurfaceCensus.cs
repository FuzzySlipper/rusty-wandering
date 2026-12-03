using System.Globalization;
using CraftSurvive.Game.Modules.WorldGen;

namespace GoldenSeed;

/// <summary>
/// Karst on the surface (#11331), from the plan alone: how thin the roofs of the systems' top boxes are, by style, so a rule for
/// which boxes collapse open to the sky can be chosen; and, once the plan decides them, the sinkholes that have a doline and the
/// boxes it opened. The roof is the walked ground over a box less its top, read on a lattice over the box. Writes
/// karst-surface.tsv (a row a top box) into the export folder and logs the summary.
/// </summary>
internal static class KarstSurfaceCensus
{
    /// <summary>How far apart the roof is read over a box, metres.</summary>
    private const int RoofProbeMetres = 8;

    /// <summary>The roof thicknesses a rule might open boxes under, metres: the summary counts the top boxes under each.</summary>
    private static readonly double[] Thresholds = [13, 14, 16, 18, 20, 24];

    private sealed record Row(string Id, UndergroundStyle Style, int Box, int Levels, double Thinnest, double Mean, double ThinX, double ThinZ, bool Water,
        bool Gate, bool Mouths, UndergroundOpening? Opening);

    /// <summary>A mouth that opens from above (a sinkhole or a swallet) and the doline the plan gave it, if any.</summary>
    private sealed record Spring(string Id, UndergroundSpringKind Kind, bool WalkIn, bool Grotto, int Runnel);

    private sealed record Hole(string Id, UndergroundStyle Style, bool Swallet, UndergroundDoline? Doline, double Ground, double Bottom);

    internal static int Run(TerrainRecipe recipe, WorldMap map, string output, int workers, int every, Action<string> log)
    {
        if (recipe.Underground is not PlannedUnderground underground)
        {
            log("karst surface: this world has no planned underground");
            return 1;
        }

        UndergroundPlanner planner = underground.Planner;
        Func<double, double, double> ground = underground.Ground;
        int half = (int)Math.Ceiling((map.Radius - (MapRegions.TileSpacing * 0.5)) / MapRegions.TileSpacing), side = (half * 2) + 1;
        List<Row> rows = [];
        List<Hole> holes = [];
        List<Spring> springs = [];
        object gate = new();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        for (int row = 0; row < side; row++)
        {
            if (row % every != 0) continue;
            int tz = row - half;
            Parallel.For(0, side, new ParallelOptions { MaxDegreeOfParallelism = workers }, col =>
            {
                if (col % every != 0) return;
                int tx = col - half;
                List<Row> mine = [];
                List<Hole> myHoles = [];
                List<Spring> mySprings = [];
                foreach (UndergroundSite site in planner.Skeleton(tx, tz).Sites)
                {
                    if (planner.SystemAt(site) is not UndergroundSystem system) continue;
                    if (system.Spring is UndergroundSpring sp) mySprings.Add(new Spring(system.Id, sp.Kind, sp.Mouth >= 0, sp.Grotto is not null, sp.Runnel.Count));
                    foreach (UndergroundMouth m in system.Mouths.Where(m => m.Face == UndergroundFace.PosY || m.Swallet))
                    {
                        myHoles.Add(new Hole(system.Id, system.Style, m.Swallet, m.Doline, ground(m.WorldX, m.WorldZ), m.WorldY));
                    }

                    int topLevel = system.Boxes.Max(b => b.GridY);
                    foreach (UndergroundBox box in system.Boxes.Where(b => b.GridY == topLevel))
                    {
                        mine.Add(Read(system, box, ground, recipe));
                    }
                }

                lock (gate)
                {
                    rows.AddRange(mine);
                    holes.AddRange(myHoles);
                    springs.AddRange(mySprings);
                }
            });
            log(FormattableString.Invariant($"  row {row + 1}/{side}: {rows.Count} top boxes, {clock.Elapsed.TotalSeconds:F0} s"));
        }

        using (StreamWriter tsv = new(Path.Combine(output, "karst-surface.tsv")))
        {
            tsv.WriteLine("id\tstyle\tbox\tlevels\tthinnest\tmean\tthinX\tthinZ\twater\tgate\tmouths\topening");
            foreach (Row r in rows.OrderBy(r => r.Id, StringComparer.Ordinal).ThenBy(r => r.Box))
            {
                tsv.WriteLine(string.Join('\t', r.Id, r.Style, r.Box, r.Levels, F(r.Thinnest), F(r.Mean), F(r.ThinX), F(r.ThinZ), r.Water, r.Gate, r.Mouths,
                    r.Opening is UndergroundOpening o ? FormattableString.Invariant($"{o.X:F0},{o.Z:F0} r{o.Radius:F0} floor {o.FloorY:F0}") : "-"));
            }
        }

        log(FormattableString.Invariant($"karst surface: {rows.Count} top boxes of {rows.Select(r => r.Id).Distinct().Count()} systems"));
        foreach (UndergroundStyle style in Enum.GetValues<UndergroundStyle>())
        {
            Row[] mine = [.. rows.Where(r => r.Style == style)];
            if (mine.Length == 0) continue;
            double[] thin = [.. mine.Select(r => r.Thinnest).Order()];
            string under = string.Join(", ", Thresholds.Select(t => FormattableString.Invariant(
                $"<{t:F0} m {mine.Count(r => r.Thinnest < t)} ({mine.Count(r => r.Thinnest < t && !r.Water && !r.Gate)} dry, no gate)")));
            log(FormattableString.Invariant($"  {style}: {mine.Length} top boxes; thinnest roof median {thin[thin.Length / 2]:F1} m, tenth {thin[thin.Length / 10]:F1} m; {under}"));
        }

        // The plan's karst (#11331): dolines round the ways in from above, and collapses by style.
        foreach (bool swallet in new[] { false, true })
        {
            Hole[] kind = [.. holes.Where(h => h.Swallet == swallet)];
            Hole[] with = [.. kind.Where(h => h.Doline is not null)];
            double[] radii = [.. with.Select(h => (double)h.Doline!.Radius).Order()];
            double[] depths = [.. with.Select(h => h.Ground - h.Bottom).Order()];
            log(FormattableString.Invariant($"  {(swallet ? "swallets" : "sinkholes")}: {kind.Length}, with a doline {with.Length}; radius median {(radii.Length > 0 ? radii[radii.Length / 2] : 0):F1} m (most {(radii.Length > 0 ? radii[^1] : 0):F1}), depth at the mouth median {(depths.Length > 0 ? depths[depths.Length / 2] : 0):F1} m (most {(depths.Length > 0 ? depths[^1] : 0):F1})"));
        }

        // Springs' looks (#11352): grottos by kind, and the runnels drawn.
        foreach (UndergroundSpringKind kind in Enum.GetValues<UndergroundSpringKind>())
        {
            Spring[] mine = [.. springs.Where(s => s.Kind == kind)];
            log(FormattableString.Invariant($"  springs {kind}: {mine.Length}; walk-in {mine.Count(s => s.WalkIn)}, grotto {mine.Count(s => s.Grotto)}, none (low, flat bank) {mine.Count(s => !s.WalkIn && !s.Grotto)}; with a runnel {mine.Count(s => s.Runnel > 1)}"));
        }

        foreach (UndergroundStyle style in Enum.GetValues<UndergroundStyle>())
        {
            Row[] opened = [.. rows.Where(r => r.Style == style && r.Opening is not null)];
            int systems = rows.Where(r => r.Style == style).Select(r => r.Id).Distinct().Count();
            double[] depth = [.. opened.Select(r => ground(r.Opening!.X, r.Opening.Z) - r.Opening.FloorY).Order()];
            log(FormattableString.Invariant($"  collapses {style}: {opened.Length} of {systems} systems; depth from the ground median {(depth.Length > 0 ? depth[depth.Length / 2] : 0):F0} m (least {(depth.Length > 0 ? depth[0] : 0):F0}, most {(depth.Length > 0 ? depth[^1] : 0):F0})"));
        }

        return 0;
    }

    /// <summary>One system's dolines and collapse (#11331), with the ground before and after the karst at each.</summary>
    internal static int Show(TerrainRecipe recipe, string id, Action<string> log)
    {
        if (recipe.Underground.System(id) is not PlannedUnderground.Placed placed)
        {
            log($"no system {id}");
            return 1;
        }

        UndergroundSystem system = placed.System;
        string F1(double v) => v.ToString("F1", CultureInfo.InvariantCulture);
        log($"{id}: {system.Style}, {MapBiomes.Name(system.Biome)}, {system.Levels} levels, anchor {F1(system.AnchorX)},{F1(system.AnchorZ)}");
        foreach (UndergroundMouth m in system.Mouths)
        {
            string doline = m.Doline is UndergroundDoline d ? $"doline r{F1(d.Radius)} bottom {F1(d.Bottom)}" : "no doline";
            log($"mouth {m.Kind} box {m.BoxIndex} face {m.Face} at {F1(m.WorldX)},{F1(m.WorldY)},{F1(m.WorldZ)} swallet={m.Swallet} {doline}; ground before {F1(recipe.BaseContinuousHeightAt((long)Math.Floor(m.WorldX), (long)Math.Floor(m.WorldZ)))} after {F1(recipe.ContinuousHeightAt((long)Math.Floor(m.WorldX), (long)Math.Floor(m.WorldZ)))}");
        }

        if (system.Spring is UndergroundSpring sp)
        {
            string grotto = sp.Grotto is UndergroundGrotto g ? $"grotto at {F1(g.FaceX)},{F1(g.FaceZ)} toward {g.DirX:F2},{g.DirZ:F2} {F1(g.Length)} m, floor {F1(g.FloorY)}" : "no grotto";
            log($"spring {sp.Kind} at {F1(sp.X)},{F1(sp.Y)},{F1(sp.Z)} mouth={sp.Mouth} {grotto}; runnel {sp.Runnel.Count} points{(sp.Runnel.Count > 0 ? $" to {F1(sp.Runnel[^1].X)},{F1(sp.Runnel[^1].Z)}" : "")}; ground there {F1(recipe.ContinuousHeightAt((long)Math.Floor(sp.X), (long)Math.Floor(sp.Z)))}");
        }

        foreach (UndergroundBox b in system.Boxes)
        {
            if (b.Opening is not UndergroundOpening o) continue;
            log($"collapse box {b.Index} (top {F1(b.TopY)}) at {F1(o.X)},{F1(o.Z)} r{F1(o.Radius)} floor {F1(o.FloorY)}; ground before {F1(recipe.BaseContinuousHeightAt((long)Math.Floor(o.X), (long)Math.Floor(o.Z)))} after {F1(recipe.ContinuousHeightAt((long)Math.Floor(o.X), (long)Math.Floor(o.Z)))}");
        }

        return 0;
    }

    /// <summary>
    /// The karst's plan-side shapes (#11331): the walked ground's pit and the cave's shaft share one wall (the plan's opening and
    /// KarstCave's sky opening agree in every direction), and a doline is a closed bowl on a slope (its rim's lowest point stands
    /// above its bottom, and it lowers nothing outside its radius).
    /// </summary>
    internal static bool Check(Action<string> log)
    {
        bool ok = true;
        for (int i = 0; i < 64; i++)
        {
            float phaseA = i * 0.37f, phaseB = i * 1.13f, radius = 9f + (i % 6);
            for (int k = 0; k < 90; k++)
            {
                float angle = (k * MathF.Tau / 90f) - MathF.PI;
                float plan = UndergroundOpening.RadiusAt(radius, phaseA, phaseB, angle);
                float cave = CraftSurvive.Game.Modules.Dungeons.KarstCave.SkyOpening.RadiusAt(radius, phaseA, phaseB, angle);
                if (MathF.Abs(plan - cave) > 1e-4f) ok = false;
            }
        }

        if (!ok) log("karst: the plan's collapse and the cave's shaft disagree on their wall");

        // A doline on ground rising 1 in 5 toward +x: the bowl's bottom under its lowest rim, nothing lowered past its radius.
        static double Slope(double x, double z) => 100 + (0.2 * x);
        UndergroundDoline doline = new(0, 0, 15, 100, 0.2f, 0, 100 - 3 - 4.2f, 0);
        doline = doline with { Rise = (float)(100 + (0.2 * 15) - doline.Bottom + 0.3) };
        double centre = Slope(0, 0) - doline.Drop(0, 0), lowRim = Slope(-15, 0) - doline.Drop(-15, 0);
        bool closed = centre < lowRim - 1 && doline.Drop(16, 0) == 0 && doline.Drop(0, -15.01) == 0;
        if (!closed) log(FormattableString.Invariant($"karst: a doline on a slope is not closed (bottom {centre:F1}, lowest rim {lowRim:F1})"));
        if (ok && closed) log("karst: collapse walls agree; a doline on a slope is closed");

        // A spring's runnel runs downhill only (R11352-1): into a hollow (ground x²) from x = 0.5 and from x = 20 it descends at
        // every step, never revisits a point, and stops in the hollow; on level ground it runs nowhere (R11352-2's case).
        bool runnels = true;
        foreach (double from in new[] { 0.5, 20.0 })
        {
            static double Hollow(double x, double z) => (x * x) + (0.01 * z * z);
            List<(double X, double Z)> way = UndergroundPlan.DownhillRunnel(Hollow, from, 3, null);
            double last = Hollow(from, 3);
            HashSet<(double, double)> seen = [];
            foreach ((double x, double z) in way)
            {
                double h = Hollow(x, z);
                if (h >= last + 0.02 || !seen.Add((x, z))) runnels = false;
                last = h;
            }

            if (way.Count > 0 && Math.Abs(way[^1].X) > 1.5) runnels = false;
        }

        if (UndergroundPlan.DownhillRunnel((_, _) => 100, 0, 0, null).Count != 0) runnels = false;
        log(runnels ? "karst: a spring's runnel runs downhill into a hollow and stops there; on level ground it runs nowhere"
            : "karst: a spring's runnel climbs, revisits its way or runs on level ground");
        return ok && closed && runnels;
    }

    private static Row Read(UndergroundSystem system, UndergroundBox box, Func<double, double, double> ground, TerrainRecipe recipe)
    {
        double thinnest = double.MaxValue, sum = 0, thinX = 0, thinZ = 0;
        int count = 0;
        bool water = false;
        int sx = box.ChunksX * 16, sz = box.ChunksZ * 16;
        for (int z = 0; z <= sz; z += RoofProbeMetres)
            for (int x = 0; x <= sx; x += RoofProbeMetres)
            {
                double wx = box.OriginX + x, wz = box.OriginZ + z;
                double g = ground(wx, wz), roof = g - box.TopY;
                water |= recipe.WaterSurfaceAt((long)Math.Floor(wx), (long)Math.Floor(wz)) > g;
                sum += roof;
                count++;
                if (roof < thinnest)
                {
                    thinnest = roof;
                    thinX = x;
                    thinZ = z;
                }
            }

        bool gate = system.Mouths.Any(m => m.Monumental && m.BoxIndex == box.Index);
        bool mouths = system.Mouths.Any(m => m.BoxIndex == box.Index);
        return new Row(system.Id, system.Style, box.Index, system.Levels, thinnest, sum / count, thinX, thinZ, water, gate, mouths, box.Opening);
    }

    private static string F(double value) => value.ToString("F1", CultureInfo.InvariantCulture);
}
