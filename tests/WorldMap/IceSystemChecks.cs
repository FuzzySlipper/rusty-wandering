using System.Globalization;
using System.Numerics;
using CraftSurvive.Game.Modules.Content;
using CraftSurvive.Game.Modules.Dungeons;
using CraftSurvive.Game.Modules.Player;
using CraftSurvive.Game.Modules.WorldGen;
using CraftSurvive.Game.Tests;
using Rusty.Engine;

/// <summary>
/// Offline walk check and footing verification on real continental caves (#11275, R11275-1, R11275-2, R11275-3):
/// 1. Generates an <see cref="UndergroundStyle.Ice"/> system box using the live walking recipe
///    (<see cref="PlannedCaveSettings.For"/>, including live overburden), verifies EVERY required walker leg
///    is found and walked by <see cref="CaveWalker"/> with zero skipped legs, and checks prepared frozen-sheet
///    footing against raised rock lips and adjacent exposed rock.
/// 2. Verifies active stalactite drip landings (<see cref="DungeonLayout.DripFalls"/>) in a drained cave drive
///    <see cref="FootingKind.Wet"/> while dry rock beside the landing stays <see cref="FootingKind.Normal"/>.
/// </summary>
internal static class IceSystemChecks
{
    internal static void Walk(WorldMap map)
    {
        UndergroundPlanner planner = new(map, UndergroundPlan.Preset(PlannedUnderground.Level));
        Func<double, double, double> ground = (x, z) => map.Sample(x, z).Elevation;
        UndergroundSystem? iceSystem = null;
        int frozenBoxIndex = -1;
        DungeonLayout? layout = null;
        KarstCave.Report? report = null;

        // Scan only cold tiles on the golden continent so we find a real Ice system without building warm systems.
        int half = (int)Math.Ceiling(map.Radius / MapRegions.TileSpacing);
        for (int tz = -half; tz <= half && layout is null; tz++)
        for (int tx = -half; tx <= half && layout is null; tx++)
        {
            double cx = (tx + 0.5) * MapRegions.TileSpacing, cz = (tz + 0.5) * MapRegions.TileSpacing;
            if (map.Sample(cx, cz).Temperature >= MapBiomes.TundraTemperature + 0.12) continue;

            foreach (UndergroundSite site in planner.Skeleton(tx, tz).Sites)
            {
                if (map.Sample(site.X, site.Z).Temperature >= MapBiomes.TundraTemperature) continue;
                if (planner.SystemAt(site) is not UndergroundSystem system || system.Style != UndergroundStyle.Ice)
                    continue;

                foreach (UndergroundBox box in system.Boxes)
                {
                    if (!PlannedCaveSettings.Frozen(system, box.Index)) continue;
                    // Use the live walking recipe including overburden (R11275-3).
                    (ulong seed, CaveSetting setting, KarstCave.Settings settings) = PlannedCaveSettings.For(system, box.Index, KarstCave.Next, ground);
                    var candidate = KarstCave.Generate(seed, 1d, null, setting, settings);
                    if (candidate.Layout.WaterZones.Any(z => z.Frozen && z.SurfaceColumns.Count >= 4))
                    {
                        iceSystem = system;
                        frozenBoxIndex = box.Index;
                        layout = candidate.Layout;
                        report = candidate.Report;
                        break;
                    }
                }

                if (layout is not null) break;
            }
        }

        Check.That(iceSystem is not null && layout is not null && report is not null, "golden continent has a planned ice system with a frozen water pool");
        if (iceSystem is null || layout is null || report is null) return;

        UndergroundBox frozenBox = iceSystem.Boxes[frozenBoxIndex];
        WaterZone[] frozenZones = [.. layout.WaterZones.Where(z => z.Frozen)];
        int totalIceColumns = frozenZones.Sum(z => z.SurfaceColumns.Count);
        Check.That(layout.Frozen && frozenZones.Length > 0 && totalIceColumns >= 4,
            $"{iceSystem.Id} box {frozenBoxIndex} generates frozen ice pools ({frozenZones.Length} zones, {totalIceColumns} columns)");

        // Offline gravity-aware CaveWalker check across ALL required legs — never skip a leg where Found=false (R11275-3).
        int totalLegs = report.WalkerLegs.Count;
        int generatorFoundLegs = report.WalkerLegs.Count(l => l.Found);
        Check.That(totalLegs > 0 && generatorFoundLegs == totalLegs,
            $"{iceSystem.Id} box {frozenBoxIndex}: generator resolved every required walker leg ({generatorFoundLegs}/{totalLegs})");

        int sx = frozenBox.ChunksX * 16, sy = frozenBox.ChunksY * 16, sz = frozenBox.ChunksZ * 16;
        (bool[] solid, bool[] rock) = CaveWalker.Cells(sx, sy, sz, layout.Shape!);
        CaveWalker walker = new(sx, sy, sz, solid, rock: rock);
        int legsPassed = 0;
        foreach (KarstCave.WalkerLeg leg in report.WalkerLegs)
        {
            if (KarstCave.SettledEnd(walker, leg.FromPoint) is (int fx, int fy, int fz)
                && KarstCave.SettledEnd(walker, leg.ToPoint) is (int tx, int ty, int tz)
                && walker.Find((fx, fy, fz), (tx, ty, tz), edits: false) is not null)
            {
                legsPassed++;
            }
        }

        Check.That(totalLegs > 0 && legsPassed == totalLegs,
            $"{iceSystem.Id} box {frozenBoxIndex}: offline CaveWalker walks every required leg ({legsPassed}/{totalLegs})");

        // Prepare the frozen sheet geometry (matching CaveWaterSurfaces.Build) and verify CaveFooting bounds (R11275-2).
        WaterZone largest = frozenZones.OrderByDescending(z => z.SurfaceColumns.Count).First();
        CaveWaterGeometry preparedSheet = BuildPreparedSheet(largest, CaveWaterShore.Columns(largest, layout.Shape));
        CaveWaterGeometry.Keep(largest, preparedSheet);

        Vector2 onCol = largest.SurfaceColumns[0];
        Vector3 onIceFeet = new(onCol.X, largest.Surface + 0.02f, onCol.Y);
        FootingSample onIce = CaveFooting.InLayout(layout, onIceFeet, liveStreams: false, dripsActive: false);
        Check.That(onIce.Kind == FootingKind.Ice && onIce.Source == "cave-ice",
            $"{iceSystem.Id} box {frozenBoxIndex}: standing on prepared frozen pool sheet reads cave-ice (got {onIce})");

        // R11275-2: a raised rock lip +0.50 m above the pool must NOT receive ice grip even over/beside an edge column.
        Vector3 raisedLip = new(onCol.X, largest.Surface + 0.50f, onCol.Y);
        FootingSample raisedLipFooting = CaveFooting.InLayout(layout, raisedLip, liveStreams: false, dripsActive: false);
        Check.That(raisedLipFooting.Kind == FootingKind.Normal,
            $"raised rock lip +0.50 m above frozen pool keeps dry grip (got {raisedLipFooting})");

        // R11275-2: exposed rock 0.70 m horizontally beyond the pool edge (at pool height or +0.50 m) must NOT receive ice grip.
        Vector2 edgeCol = largest.SurfaceColumns.MaxBy(c => c.X);
        Vector3 besideRock = new(edgeCol.X + 0.70f, largest.Surface + 0.02f, edgeCol.Y);
        Vector3 raisedBesideRock = new(edgeCol.X + 0.70f, largest.Surface + 0.50f, edgeCol.Y);
        Check.That(CaveFooting.InLayout(layout, besideRock, liveStreams: false, dripsActive: false).Kind == FootingKind.Normal
            && CaveFooting.InLayout(layout, raisedBesideRock, liveStreams: false, dripsActive: false).Kind == FootingKind.Normal,
            "rock 0.70 m outside frozen pool edge (level or +0.50 m raised) retains dry grip");

        // R11275-1: active stalactite drip landings (layout.DripFalls) in a drained cave drive Wet footing,
        // while a dry rock spot beside the landing stays Normal.
        VerifyDrainedCaveDripLanding();

        // Verify base block & overworld frozen water classification with tightened height bounds.
        Check.That(PlayerFooting.FromBlock(BlockId.SlimyRock).Kind == FootingKind.Wet
            && PlayerFooting.FromBlock(BlockId.WashedRock).Kind == FootingKind.Wet
            && PlayerFooting.FromBlock(BlockId.Flowstone).Kind == FootingKind.Wet
            && PlayerFooting.FromBlock(BlockId.Stone).Kind == FootingKind.Normal,
            "wet cave rock blocks classify as Wet footing while dry stone is Normal");
        Check.That(PlayerFooting.FromOverworldWater(true, true, 10.0, 10.02).Kind == FootingKind.Ice
            && PlayerFooting.FromOverworldWater(true, true, 10.0, 10.50).Kind == FootingKind.Normal,
            "frozen overworld water reads Ice on the sheet and Normal on a +0.50 m raised bank");

        Vector3 sampleWorld = new(
            (float)(frozenBox.OriginX + onCol.X),
            (float)(frozenBox.OriginY + largest.Surface),
            (float)(frozenBox.OriginZ + onCol.Y));
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"ice system walk: {iceSystem.Id} box {frozenBoxIndex} ({frozenBox.OriginX:F0},{frozenBox.OriginY:F0},{frozenBox.OriginZ:F0}) frozenZones={frozenZones.Length} iceCols={totalIceColumns} sampleIce={sampleWorld.X:F1},{sampleWorld.Y:F1},{sampleWorld.Z:F1} legs={legsPassed}/{totalLegs}"));
    }

    private static void VerifyDrainedCaveDripLanding()
    {
        // Generate a drained (Relict, no ruin) karst box so layout.Drips (ruin decals) is empty and streams are inactive,
        // confirming that layout.DripFalls landings (Tip - Fall) drive wet footing directly (R11275-1).
        KarstCave.Settings drainedSettings = KarstCave.Next with
        {
            ChunksX = 6, ChunksY = 4, ChunksZ = 6, Underground = true, NoRuin = true,
            Style = KarstCave.CaveStyle.Relict, Frozen = false,
        };
        DungeonLayout? drainedLayout = null;
        DripFall? rockLanding = null;
        for (ulong s = 1; s <= 12 && rockLanding is null; s++)
        {
            var generated = KarstCave.Generate(0xD121_0000UL + s, 1d, null, CaveSetting.Temperate, drainedSettings);
            foreach (DripFall fall in generated.Layout.DripFalls)
            {
                if (!fall.OnWater)
                {
                    drainedLayout = generated.Layout;
                    rockLanding = fall;
                    break;
                }
            }
        }

        Check.That(drainedLayout is not null && rockLanding is not null,
            "drained karst cave without a ruin generates active stalactite drip landings on rock");
        if (drainedLayout is null || rockLanding is not DripFall landingFall) return;

        Check.That(drainedLayout.Drips.Count == 0, "ruin-free karst box has empty ruin decal list (layout.Drips)");
        Vector3 landing = new(landingFall.Tip.X, landingFall.Tip.Y - landingFall.Fall, landingFall.Tip.Z);
        FootingSample atLanding = CaveFooting.InLayout(drainedLayout, landing, liveStreams: false, dripsActive: true);
        Check.That(atLanding.Kind == FootingKind.Wet && atLanding.Source == "cave-drip",
            $"active stalactite drip landing in drained cave drives Wet footing (got {atLanding})");

        FootingSample whenDripsOff = CaveFooting.InLayout(drainedLayout, landing, liveStreams: false, dripsActive: false);
        Check.That(whenDripsOff.Kind == FootingKind.Normal,
            $"disabling cave drips restores Normal footing at landing (got {whenDripsOff})");

        // Find a dry spot nearby that is outside every drip landing radius.
        Vector3? drySpot = null;
        for (int angle = 0; angle < 12 && drySpot is null; angle++)
        {
            float rad = angle * MathF.PI / 6f;
            Vector3 probe = landing + new Vector3(MathF.Cos(rad) * 3.5f, 0f, MathF.Sin(rad) * 3.5f);
            bool nearAny = drainedLayout.DripFalls.Any(f =>
                !f.OnWater && MathF.Abs(probe.Y - (f.Tip.Y - f.Fall)) <= 0.7f
                && Vector2.Distance(new(probe.X, probe.Z), new(f.Tip.X, f.Tip.Z)) <= CaveFooting.DripLandingRadius + 0.5f);
            if (!nearAny) drySpot = probe;
        }

        Check.That(drySpot is not null, "drained cave has a dry spot beside the drip landing");
        if (drySpot is Vector3 dry)
        {
            FootingSample beside = CaveFooting.InLayout(drainedLayout, dry, liveStreams: false, dripsActive: true);
            Check.That(beside.Kind == FootingKind.Normal,
                $"dry rock beside active drip landing retains Normal footing (got {beside})");
        }
    }

    private static CaveWaterGeometry BuildPreparedSheet(WaterZone zone, HashSet<(int X, int Z)> columns)
    {
        float step = CaveWaterShore.Column;
        List<Vector3> positions = [];
        List<Vector3> normals = [];
        List<Color> colours = [];
        List<uint> indices = [];
        Dictionary<(int X, int Z), uint> corners = [];
        uint Corner(int x, int z)
        {
            if (corners.TryGetValue((x, z), out uint at)) return at;
            at = (uint)positions.Count;
            corners[(x, z)] = at;
            positions.Add(DungeonCollision.InSession(new Vector3(x * step, zone.Surface, z * step)));
            normals.Add(Vector3.UnitY);
            colours.Add(new Color(1f, 1f, 1f, 1f));
            return at;
        }

        foreach ((int x, int z) in columns)
        {
            uint a = Corner(x, z), b = Corner(x + 1, z), c = Corner(x + 1, z + 1), d = Corner(x, z + 1);
            indices.AddRange([a, c, b, a, d, c]);
        }

        return new CaveWaterGeometry(
            positions.ToArray(),
            normals.ToArray(),
            positions.Select(p => new Vector2(p.X, p.Z)).ToArray(),
            colours.ToArray(),
            indices.ToArray());
    }
}
