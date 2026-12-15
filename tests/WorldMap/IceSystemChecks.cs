using System.Globalization;
using System.Numerics;
using CraftSurvive.Game.Modules.Content;
using CraftSurvive.Game.Modules.Dungeons;
using CraftSurvive.Game.Modules.Player;
using CraftSurvive.Game.Modules.WorldGen;
using CraftSurvive.Game.Tests;

/// <summary>
/// Offline walk check on a real continental <see cref="UndergroundStyle.Ice"/> system (#11275):
/// finds an ice system on the golden continent, generates its frozen box with frozen water zones,
/// verifies the offline <see cref="CaveWalker"/> walks its required routes without stalling, and
/// checks slippery footing classification on ice and wet rock.
/// </summary>
internal static class IceSystemChecks
{
    internal static void Walk(WorldMap map)
    {
        UndergroundPlanner planner = new(map, UndergroundPlan.Preset(PlannedUnderground.Level));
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
                    (ulong seed, CaveSetting setting, KarstCave.Settings settings) = PlannedCaveSettings.Switches(system, box.Index, KarstCave.Next);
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

        // Offline gravity-aware CaveWalker check across the ice box's 1 m voxels.
        int sx = frozenBox.ChunksX * 16, sy = frozenBox.ChunksY * 16, sz = frozenBox.ChunksZ * 16;
        (bool[] solid, bool[] rock) = CaveWalker.Cells(sx, sy, sz, layout.Shape!);
        CaveWalker walker = new(sx, sy, sz, solid, rock: rock);
        int legsChecked = 0, legsPassed = 0;
        foreach (KarstCave.WalkerLeg leg in report.WalkerLegs)
        {
            if (!leg.Found) continue;
            legsChecked++;
            if (KarstCave.SettledEnd(walker, leg.FromPoint) is (int fx, int fy, int fz)
                && KarstCave.SettledEnd(walker, leg.ToPoint) is (int tx, int ty, int tz))
            {
                if (walker.Find((fx, fy, fz), (tx, ty, tz), edits: false) is not null)
                    legsPassed++;
            }
        }

        Check.That(legsChecked > 0 && legsPassed == legsChecked,
            $"{iceSystem.Id} box {frozenBoxIndex}: offline CaveWalker walks every required leg ({legsPassed}/{legsChecked})");

        // Verify slippery footing classification for wet cave rock and frozen water.
        Check.That(PlayerFooting.FromBlock(BlockId.SlimyRock).Kind == FootingKind.Wet
            && PlayerFooting.FromBlock(BlockId.WashedRock).Kind == FootingKind.Wet
            && PlayerFooting.FromBlock(BlockId.Flowstone).Kind == FootingKind.Wet
            && PlayerFooting.FromBlock(BlockId.Stone).Kind == FootingKind.Normal,
            "wet cave rock blocks classify as Wet footing while dry stone is Normal");
        Check.That(PlayerFooting.FromOverworldWater(true, true, 10.0, 10.02).Kind == FootingKind.Ice,
            "frozen water surface classifies as Ice footing");

        WaterZone largest = frozenZones.OrderByDescending(z => z.SurfaceColumns.Count).First();
        Vector3 sampleWorld = new(
            (float)(frozenBox.OriginX + largest.SurfaceColumns[0].X + 0.5),
            (float)(frozenBox.OriginY + largest.Surface),
            (float)(frozenBox.OriginZ + largest.SurfaceColumns[0].Y + 0.5));
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"ice system walk: {iceSystem.Id} box {frozenBoxIndex} ({frozenBox.OriginX:F0},{frozenBox.OriginY:F0},{frozenBox.OriginZ:F0}) frozenZones={frozenZones.Length} iceCols={totalIceColumns} sampleIce={sampleWorld.X:F1},{sampleWorld.Y:F1},{sampleWorld.Z:F1} legs={legsPassed}/{legsChecked}"));
    }
}
