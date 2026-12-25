using CraftSurvive.Game.Modules.Water;
using CraftSurvive.Game.Modules.Weather;
using CraftSurvive.Game.Modules.WorldGen;
using CraftSurvive.Game.Tests;
using RustyWorlds.Land;
using Lake = CraftSurvive.Game.Modules.WorldGen.Lake;

/// <summary>
/// The river stage (#9878), on the default continent: deterministic for a time, a year about each reach's
/// mean, frozen in winter more than in summer, dry only where a small stream fails, floods rare; and the
/// water owner standing a river at its reach's stage, bare when dry, frozen when iced.
/// </summary>
internal static class StageChecks
{
    /// <summary>The year is walked in steps this long (hours).</summary>
    private const double YearStepHours = 6;

    /// <summary>Where the checks start: a year in, so the calibration year lies wholly after the clock's start.</summary>
    private const double StartHours = Seasons.YearDays * 24;

    internal static void TheYearTurns()
    {
        double midsummer = 0.3 * Seasons.YearDays * 24, midwinter = 0.8 * Seasons.YearDays * 24;
        Check.That(Math.Abs(Seasons.Offset(midsummer) - Seasons.Swing) < 1e-9 && Math.Abs(Seasons.Offset(midwinter) + Seasons.Swing) < 1e-9,
            "the air is warmest at midsummer and coldest half a year on");
        Check.That(Seasons.At(midsummer) == Season.Summer && Seasons.At(midwinter) == Season.Winter
            && Seasons.At(0.55 * Seasons.YearDays * 24) == Season.Autumn && Seasons.At(0.05 * Seasons.YearDays * 24) == Season.Spring,
            "the seasons follow the year: spring, summer, autumn, winter");
        Check.That(Seasons.Offset(midsummer + (Seasons.YearDays * 24)) == Seasons.Offset(midsummer), "each year turns the same");
    }

    internal static void Run(WorldMap continent, TerrainRecipe recipe)
    {
        Waterways network = MapRegions.For(continent).Drainage.Network;
        RiverStage stage = new(network, continent, WeatherField.For(continent));
        System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();

        // A second stage started for the same time agrees with the first exactly: nothing but the seed, the map and the clock.
        const double DeterminismClimateDays = 15;
        RiverStage shortA = new(network, continent, WeatherField.For(continent));
        RiverStage shortB = new(network, continent, WeatherField.For(continent));
        shortA.Start(StartHours, warmupDays: 5, climateDays: DeterminismClimateDays);
        double startMs = clock.Elapsed.TotalMilliseconds;
        Check.That(shortA.Hours == StartHours, "the stage stands at the time it was started for");
        shortB.Start(StartHours, warmupDays: 5, climateDays: DeterminismClimateDays);
        Check.That(Enumerable.Range(0, network.Reaches.Count).All(r => shortA.At(r) == shortB.At(r)), "the stage is the same for the same world and time");

        // Carried, not rebuilt (#9878 review): a stage saved and restored, then brought on in ragged steps, stands
        // where one carried on in a single call does - flow, stage, frost and ice alike.
        const double CarriedHours = 48;
        RiverStage restored = new(network, continent, WeatherField.For(continent));
        Check.That(restored.StartFrom(shortA.Capture(), DeterminismClimateDays) && restored.Hours == StartHours, "a saved stage restores at its hour");
        shortB.AdvanceTo(StartHours + CarriedHours);
        int[] ragged = [1, 2, 3, 5, 7, 11, 13];
        for (int i = 0; restored.Hours < StartHours + CarriedHours; i++) restored.AdvanceTo(Math.Min(StartHours + CarriedHours, restored.Hours + ragged[i % ragged.Length] + 0.37));
        Check.That(restored.Hours == shortB.Hours && Enumerable.Range(0, network.Reaches.Count).All(r => restored.At(r) == shortB.At(r)),
            "a stage restored from a save and carried on in ragged steps matches one carried on in one call");
        Check.That(!restored.StartFrom(shortA.Capture() with { Storage = [1, 2, 3] }, DeterminismClimateDays), "a save that does not fit the network is refused");

        // Sample midsummer and midwinter (two days each, calibrated against the full year) so great-river mean,
        // winter-vs-summer ice, dry streams and rare floods are all exercised without stepping every hour of a year.
        Reach great = network.Reaches.MaxBy(r => r.Flow)!;
        int count = network.Reaches.Count;
        const int SeasonWindowDays = 2;
        int windowSteps = (int)(SeasonWindowDays * 24 / YearStepHours);
        double[] seasonFractions = [0.30, 0.80];
        double greatMean = 0, mostFlood = 0;
        double winterIce = 0, summerIce = 0;
        int winterDays = 0, summerDays = 0, totalSteps = 0;
        bool anyDry = false, anyFlood = false, smallOnlyDry = true, stageFollowsFlow = true;
        clock.Restart();
        foreach (double fraction in seasonFractions)
        {
            double windowStart = StartHours + (fraction * Seasons.YearDays * 24);
            stage.Start(windowStart, warmupDays: 10, climateDays: Seasons.YearDays);
            for (int step = 1; step <= windowSteps; step++)
            {
                stage.AdvanceTo(windowStart + (step * YearStepHours));
                greatMean += stage.At(great.Id).Ratio;
                totalSteps++;
                int iced = 0, flooded = 0;
                for (int r = 0; r < count; r++)
                {
                    ReachStage s = stage.At(r);
                    if (s.Ice) iced++;
                    if (s.Overbank) { flooded++; anyFlood = true; }
                    if (s.Dry) { anyDry = true; smallOnlyDry &= network.Reaches[r].Flow < RiverStage.DryStreamFlow; }
                    if (Math.Abs(s.Ratio - 1) > 0.05) stageFollowsFlow &= Math.Sign(s.Stage) == Math.Sign(s.Ratio - 1);
                }

                mostFlood = Math.Max(mostFlood, flooded / (double)count);
                switch (Seasons.At(stage.Hours))
                {
                    case Season.Winter: winterIce += iced / (double)count; winterDays++; break;
                    case Season.Summer: summerIce += iced / (double)count; summerDays++; break;
                }
            }
        }

        greatMean /= Math.Max(1, totalSteps);
        double stepMs = clock.Elapsed.TotalMilliseconds / Math.Max(1, totalSteps * YearStepHours);
        winterIce /= Math.Max(1, winterDays);
        summerIce /= Math.Max(1, summerDays);
        Console.WriteLine($"river stage: {count} reaches, {stage.CellCount} cells; start {startMs:F0} ms, {stepMs:F2} ms a game hour; great river {greatMean:F2}x its mean over the year; ice winter {winterIce:P0} summer {summerIce:P0}; most in flood {mostFlood:P1}");
        Check.That(greatMean is > 0.7 and < 1.4, $"over a year the great river runs about its mean ({greatMean:F2}x)");
        Check.That(winterIce > summerIce + 0.05, $"more of the network is frozen in winter than in summer ({winterIce:P0} vs {summerIce:P0})");
        Check.That(anyDry && smallOnlyDry, "some streams run dry, and only small ones");
        Check.That(anyFlood && mostFlood < 0.2, $"floods come, but never to most of the network at once (at most {mostFlood:P1})");
        Check.That(stageFollowsFlow, "a reach stands above its usual surface when it runs above its mean, and below when below");

        WaterOwnerFollowsTheStage(network, recipe);
        BodiesAreTold(network, recipe);
        ModuleFollowsTheClock(continent);
    }

    /// <summary>
    /// The water owner says which body it sampled (#9877 review): a river's reach, a lake's id, the sea; two
    /// reaches or two lakes are told apart, and a batch query says what point queries do.
    /// </summary>
    private static void BodiesAreTold(Waterways network, TerrainRecipe recipe)
    {
        WaterModel water = new(recipe);
        List<(long X, long Z)> columns = [];
        List<WaterBodyId> found = [];
        void Look(double cx, double cz, WaterBody kind, int span)
        {
            for (int d = 0; d < span * span; d++)
            {
                long x = (long)cx + (d % span) - (span / 2), z = (long)cz + (d / span) - (span / 2);
                WaterSample sample = water.Sample(x, z);
                if (sample.Body != kind || found.Contains(sample.Identity)) continue;
                columns.Add((x, z));
                found.Add(sample.Identity);
                return;
            }
        }

        foreach (Reach reach in network.Reaches.Where(r => r.Flow > RiverShaping.Waterways.CanoeFlow).OrderByDescending(r => r.Flow).Take(12))
        {
            if (found.Count(id => id.Kind == WaterBody.River) >= 2) break;
            int node = reach.Nodes[reach.Nodes.Length / 2];
            Look(network.Grid.X(node), network.Grid.Z(node), WaterBody.River, 24);
        }

        foreach (Lake lake in recipe.Map.Lakes.Take(12))
        {
            if (found.Count(id => id.Kind == WaterBody.Lake) >= 2) break;
            int node = lake.Nodes[lake.Nodes.Length / 2];
            Look(recipe.Map.Grid.X(node), recipe.Map.Grid.Z(node), WaterBody.Lake, 24);
        }

        int rivers = found.Count(id => id.Kind == WaterBody.River), lakes = found.Count(id => id.Kind == WaterBody.Lake);
        bool resolved = columns.Zip(found).All(pair => pair.Second.Kind == WaterBody.River
            ? recipe.GroundAt(pair.First.X, pair.First.Z).Geography.RiverReach == pair.Second.Id
            : recipe.Map.LakeAt(pair.First.X + 0.5, pair.First.Z + 0.5)?.Id == pair.Second.Id);
        Check.That(rivers >= 2 && lakes >= 2 && resolved, $"two reaches and two lakes are told apart, each by its own id ({rivers} reaches, {lakes} lakes)");
        WaterSample[] batch = new WaterSample[columns.Count];
        water.Sample([.. columns], batch);
        Check.That(batch.Select(b => b.Identity).SequenceEqual(found), "a batch query names the same bodies as point queries");
    }

    /// <summary>
    /// The module in play (#9878 review): after a long gap - a camp, a journey over land - a crossing's
    /// catch-up brings the published stage to within hours of the clock; the stage is saved when the world
    /// closes and carried on, not rebuilt, when it opens again.
    /// </summary>
    private static void ModuleFollowsTheClock(WorldMap continent)
    {
        const double GapHours = 48, CrossingLagHours = 3;
        double clockHours = StartHours + 500;
        MemoryArchive archive = new();
        List<WaterBounds> announced = [];
        RiverStageModule module = new(continent, () => clockHours, announced.AddRange, archive);
        module.Start();
        Ready(module);
        WaterIsRedrawnWhereItIs(MapRegions.For(continent).Drainage.Network, module, announced);
        clockHours += GapHours;
        module.CatchUp(CrossingLagHours);
        Check.That(clockHours - module.PublishedHours <= CrossingLagHours, $"a crossing's catch-up brings the stage near the clock after a long gap ({clockHours - module.PublishedHours:F1} h behind)");
        RiverStageState? before = null;
        module.Dispose();
        before = archive.Saved;
        Check.That(before is not null && before.Hours == Math.Floor(clockHours), "closing the world saves the stage where it stands");

        RiverStageModule reopened = new(continent, () => clockHours, _ => { }, archive);
        reopened.Start();
        Ready(reopened);
        Check.That(reopened.Readout().Contains("restore=restored@", StringComparison.Ordinal) && reopened.PublishedHours == before!.Hours,
            $"opening the world again carries the saved stage on ({reopened.Readout()})");
        reopened.Dispose();
    }

    /// <summary>
    /// What the module says to redraw at its first stage has an area close around each river that is frozen or dry then. An area that
    /// is only large enough to have it in it somewhere is a wrong one.
    /// </summary>
    private static void WaterIsRedrawnWhereItIs(Waterways network, RiverStageModule module, List<WaterBounds> announced)
    {
        LandGrid grid = network.Grid;
        double most = 2 * grid.Spacing;
        bool Close(double outside, double inside) => outside >= inside && outside <= inside + most;
        Reach[] changed = [.. network.Reaches.Where(reach => module.At(reach.Id) is { } now && (now.Ice || now.Dry)).Take(200)];
        int missed = changed.Count(reach =>
        {
            (double minX, double maxX) = (reach.Nodes.Min(grid.X), reach.Nodes.Max(grid.X));
            (double minZ, double maxZ) = (reach.Nodes.Min(grid.Z), reach.Nodes.Max(grid.Z));
            return !announced.Any(area => Close(-area.MinX, -minX) && Close(area.MaxX, maxX) && Close(-area.MinZ, -minZ) && Close(area.MaxZ, maxZ));
        });
        Check.That(changed.Length > 0 && missed == 0, $"frozen and dry rivers are redrawn where they are ({missed} of {changed.Length} missed)");
    }

    /// <summary>Processor time the stage's first pass may take.</summary>
    private static readonly TimeSpan ReadyWork = TimeSpan.FromMinutes(5);

    private static void Ready(RiverStageModule module)
    {
        Work.Wait ready = Work.Until(() =>
        {
            if (!module.Ready) module.Follow();
            return module.Ready;
        }, ReadyWork);
        Check.That(ready.Done, $"the river stage is made ready off the update ({ready})");
    }

    private sealed class MemoryArchive : IRiverStageArchive
    {
        internal RiverStageState? Saved { get; private set; }

        public RiverStageState? Restore() => Saved;

        public void Save(RiverStageState state) => Saved = state;
    }

    /// <summary>The water owner puts a river at its reach's stage, bares it when dry and freezes it when iced.</summary>
    private static void WaterOwnerFollowsTheStage(Waterways network, TerrainRecipe recipe)
    {
        WaterModel water = new(recipe);
        (long X, long Z)? column = null;
        int reach = -1;
        foreach (Reach candidate in network.Reaches.Where(r => r.Flow > RiverShaping.Waterways.CanoeFlow).OrderByDescending(r => r.Flow).Take(40))
        {
            int node = candidate.Nodes[candidate.Nodes.Length / 2];
            long cx = (long)network.Grid.X(node), cz = (long)network.Grid.Z(node);
            for (int d = 0; d < 400 && column is null; d++)
            {
                long x = cx + (d % 20) - 10, z = cz + (d / 20) - 10;
                (double ground, MapSample geography) = recipe.GroundAt(x, z);
                if (geography.RiverReach >= 0 && WaterRules.Body(geography, ground) == WaterBody.River) { column = (x, z); reach = geography.RiverReach; }
            }

            if (column is not null) break;
        }

        Check.That(column is not null, "a river column is found to stage");
        if (column is not (long X, long Z) at) return;
        WaterSample still = water.Sample(at.X, at.Z);
        Check.That(still.Stage == 0 && !still.Ice && still.Wet, "with no stage a river stands at its usual surface");
        StubStage stub = new(reach);
        water.Stages = stub;
        stub.Now = new(10, 2, 0.7, 0.6, false, false);
        WaterSample high = water.Sample(at.X, at.Z);
        Check.That(Math.Abs(high.Top - (still.Surface + 0.6)) < 1e-9 && high.Depth > still.Depth, "a river stands at its reach's stage over its usual surface");
        stub.Now = new(0.01, 0.01, 0.002, -0.2, false, true);
        WaterSample dry = water.Sample(at.X, at.Z);
        Check.That(!dry.Wet && dry.Depth == 0 && dry.Body == WaterBody.River, "a dry reach leaves its bed bare");
        stub.Now = new(2, 0.4, 0.15, -0.1, true, false);
        Check.That(water.Sample(at.X, at.Z).Ice, "a frozen reach's water is ice");
        stub.Now = null;
        Check.That(water.Sample(at.X, at.Z) == still, "a reach with no stage yet stands as usual");
    }

    private sealed class StubStage(int reach) : IWaterStage
    {
        internal ReachStage? Now { get; set; }

        public ReachStage? At(int asked) => asked == reach ? Now : null;

        public bool LakeIce(Lake lake) => false;
    }
}
