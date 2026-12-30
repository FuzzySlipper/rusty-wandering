using CraftSurvive.Game.Modules.Content;
using CraftSurvive.Game.Modules.Terrain;
using CraftSurvive.Game.Modules.Water;
using CraftSurvive.Game.Modules.Weather;
using CraftSurvive.Game.Modules.WorldGen;
using CraftSurvive.Game.Tests;
using Rusty.Engine;

/// <summary>
/// The snow cover (#10068), on synthetic worlds of one climate: snow builds under a snowstorm and lies on in
/// freezing air, melts where it is warm, is the same for the same weather, and carries on from its saved cells
/// exactly as it would have run on.
/// </summary>
internal static class SnowChecks
{
    private const ulong Seed = 0x5_0A0_10068UL;
    private const double WindAngle = 0.4, WorldMetres = 100_000, Peak = 400;
    /// <summary>A polar climate, and a temperate one, in product temperature units.</summary>
    private const double Polar = 0.05, Temperate = 0.6;
    /// <summary>The checks start a year and a half in, at midwinter; the storm is summoned there.</summary>
    private const double StartHours = (1.3 * Seasons.YearDays * 24) + (0.5 * Seasons.YearDays * 24);
    private const double StormHours = 6;

    private static Func<double, double, MapSample> Climate(double temperature) =>
        (_, _) => new MapSample(Elevation: 50, Temperature: temperature, Moisture: 0.5, Rock: 0, Detail: 0);

    /// <summary>Frozen ground keeps its painted drifts in view under the cover shown, until fresh snow whitens them (#10629).</summary>
    private static void FrozenGround()
    {
        const double Lying = 0.1, Fresh = 1, Settled = 0, Whole = 1, Thin = 0.01;
        MapSample Sample(double temperature) => Climate(temperature)(0, 0);
        double deep = SnowCover.FrozenShare(Sample(0.1)), edge = SnowCover.FrozenShare(Sample(MapBiomes.TundraTemperature - (SnowCover.FrozenEdgeTemperature / 2)));
        Check.That(deep == 1, $"well inside frozen country the ground is wholly frozen, was {deep}");
        Check.That(edge is > 0 and < 1, $"frozen ground comes in gradually from its edge, was {edge}");
        Check.That(SnowCover.FrozenShare(Sample(0.4)) == 0, "warm country is not frozen ground");
        Check.That(SnowCover.FrozenShare(Climate(0.2)(0, 0) with { Elevation = -50 }) == 0, "the sea is not frozen ground");

        Check.That(SnowCover.ShownDepth(Lying, Whole, Settled) == SnowCover.FrozenShownMetres, "settled snow on frozen ground shows only a dusting");
        Check.That(SnowCover.ShownDepth(Lying, Whole, Fresh) == Lying, "fresh snow on frozen ground shows whole");
        Check.That(SnowCover.ShownDepth(Lying, 0, Settled) == Lying, "snow on other ground shows whole");
        Check.That(SnowCover.ShownDepth(Thin, Whole, Settled) == Thin, "the dusting never shows more than lies");
        double half = SnowCover.ShownDepth(Lying, 0.5, Settled);
        Check.That(half > SnowCover.FrozenShownMetres && half < Lying, "the cover shown eases across frozen ground's edge");
    }

    internal static void Run()
    {
        FrozenGround();
        WeatherField polar = new(Seed, WindAngle, WorldMetres, Peak, Climate(Polar));
        SnowCover cover = new(polar);
        cover.Lay(0, 0, StartHours, -SnowCover.MostDepth);
        double before = cover.DepthAt(0, 0, StartHours);
        polar.Summon(WeatherKinds.Snowstorm, 0, 0, StartHours);
        double during = cover.DepthAt(0, 0, StartHours + StormHours);
        Check.That(during > before + (SnowCover.DepthPerHour * StormHours * 0.3), $"snow builds under a snowstorm ({before:F3} m to {during:F3} m in {StormHours} h)");
        Check.That(during <= SnowCover.MostDepth, "snow lies no deeper than its most");

        polar.ClearSummoned();
        double dayLater = cover.DepthAt(0, 0, StartHours + StormHours + 24);
        Check.That(dayLater > during * 0.8, $"in polar air the snow is still there a day later ({dayLater:F3} m of {during:F3} m)");

        WeatherField temperate = new(Seed, WindAngle, WorldMetres, Peak, Climate(Temperate));
        SnowCover warm = new(temperate);
        warm.Lay(0, 0, StartHours, 0.4);
        double laid = warm.DepthAt(0, 0, StartHours);
        double thawed = warm.DepthAt(0, 0, StartHours + 24);
        Check.That(laid > 0.3 && thawed < laid * 0.2, $"in warm air laid snow melts within a day ({laid:F3} m to {thawed:F3} m)");

        WeatherField near = new(Seed, WindAngle, WorldMetres, Peak, Climate(Seasons.Freezing + Seasons.Swing));
        SnowCover asked = new(near), carried = new(near);
        asked.DepthAt(1200, -800, StartHours + 10);
        for (double hours = StartHours + 10; hours <= StartHours + 30; hours += 0.25) asked.DepthAt(1200, -800, hours);
        double reference = asked.DepthAt(1200, -800, StartHours + 30);
        carried.DepthAt(1200, -800, StartHours + 10);
        SnowCover restored = new(near);
        restored.Restore(carried.Capture(), StartHours + 10);
        double resumed = restored.DepthAt(1200, -800, StartHours + 30);
        double continued = carried.DepthAt(1200, -800, StartHours + 30);
        SnowCover budgeted = new(near), direct = new(near);
        int calls = 0;
        do { budgeted.FollowAround(1200, -800, StartHours + 40); calls++; } while (budgeted.Settled < 9 && calls < 1000);
        double spread = budgeted.DepthAt(1200, -800, StartHours + 40), atOnce = direct.DepthAt(1200, -800, StartHours + 40);
        Check.That(calls > 1 && budgeted.Settled == 9, $"cells coming into reach settle over several updates, not at once ({calls} calls)");
        Check.That(Math.Abs(spread - atOnce) < 0.02, $"settling a little each update lays the same snow as at once ({spread:F4} m and {atOnce:F4} m)");

        // A full store (R10068-2): with every kept cell visited recently, walking on into new ground keeps the party's cells
        // and forgets old ones, never the cell just needed.
        SnowCover full = new(near);
        List<SnowCell> kept = [];
        for (int i = 0; i < SnowCell.MostCells; i++) kept.Add(new SnowCell(i % 32, 1000 + (i / 32), 0.2, StartHours + 39));
        full.Restore([.. kept.OrderBy(cell => cell.CellZ).ThenBy(cell => cell.CellX)], StartHours + 40);
        bool walked = true;
        for (int step = 0; step < 12; step++)
        {
            try { full.FollowAround(-50_000 + (step * SnowCover.CellMetres), 0, StartHours + 40 + step); full.DepthAt(-50_000 + (step * SnowCover.CellMetres), 0, StartHours + 40 + step); }
            catch (KeyNotFoundException) { walked = false; }
        }

        Check.That(walked && full.Count <= SnowCell.MostCells, $"a full store keeps walking into new ground within its bound ({full.Count} cells)");

        // Tracks fill in at the cap (R10068-4) and follow pixel-step policy (#12498): with snow at its cap,
        // a storm's fresh snowfall fills a pressed print back to level within hours.
        SnowCover capped = new(polar);
        capped.Lay(0, 0, StartHours + 100, SnowCover.MostDepth);
        double atStamp = capped.FallenAt(0, 0, StartHours + 100);
        polar.Summon(WeatherKinds.Snowstorm, 0, 0, StartHours + 100);
        (_, float initialSink) = GroundTrackPolicy.ResolvePress(BlockId.Grass, capped.DepthAt(0, 0, StartHours + 100), groundWetness: 0f, isFreezing: true);
        double filledAfter = double.NaN;
        for (double later = 0.5; later <= 6; later += 0.5)
        {
            double fallen = capped.FallenAt(0, 0, StartHours + 100 + later) - atStamp;
            if (GroundTrackPolicy.SnowFillMetres(fallen, later) >= initialSink)
            {
                filledAfter = later;
                break;
            }
        }

        polar.ClearSummoned();
        Check.That(!double.IsNaN(filledAfter) && capped.DepthAt(0, 0, StartHours + 106) >= SnowCover.MostDepth - 0.01,
            $"at the depth's cap a storm still fills a print, level after {filledAfter} h, the depth staying at its cap");

        // Pixel-step ground-marks policy (#12498): 32 texels/m grid, snow/mud/sand resolution, mud water, paw stamp.
        Check.That(GroundTrackPolicy.TexelsPerMetre == 32f && MathF.Abs(GroundTrackPolicy.CellSizeMetres - (1f / 32f)) < 1e-6f,
            "ground marks align to Wandering's 32 texels/m ground grid");
        (uint snowId, float snowSink) = GroundTrackPolicy.ResolvePress(BlockId.Grass, 0.2, groundWetness: 0f, isFreezing: true);
        Check.That(snowId == GroundTrackPolicy.SnowGroundId && snowSink >= GroundTrackPolicy.MinSnowSink,
            $"deep snow presses Snow ground ({snowId}, {snowSink:F3} m)");
        (uint frozenSnowId, float frozenSnowSink) = GroundTrackPolicy.ResolvePress(BlockId.Snow, 0.0, groundWetness: 0f, isFreezing: true);
        Check.That(frozenSnowId == GroundTrackPolicy.SnowGroundId && frozenSnowSink >= GroundTrackPolicy.MinSnowSink,
            $"permanent BlockId.Snow presses Snow ground even when weather cover is thin ({frozenSnowId}, {frozenSnowSink:F3} m)");
        (uint mudId, float mudSink) = GroundTrackPolicy.ResolvePress(BlockId.Grass, 0.0, groundWetness: 0.85f, isFreezing: false);
        Check.That(mudId == GroundTrackPolicy.MudGroundId && mudSink > GroundTrackPolicy.MinMudSink,
            $"wet unfrozen grass presses Mud ground ({mudId}, {mudSink:F3} m)");
        (uint trodMudId, float trodMudSink) = GroundTrackPolicy.ResolvePress(BlockId.TrodEarth, 0.0, groundWetness: 0.7f, isFreezing: false);
        Check.That(trodMudId == GroundTrackPolicy.MudGroundId && trodMudSink >= GroundTrackPolicy.MinMudSink,
            $"wet town trodden earth presses Mud ground ({trodMudId}, {trodMudSink:F3} m)");
        (uint dryId, _) = GroundTrackPolicy.ResolvePress(BlockId.Grass, 0.0, groundWetness: 0.0f, isFreezing: false);
        (uint stoneId, _) = GroundTrackPolicy.ResolvePress(BlockId.Stone, 0.0, groundWetness: 1.0f, isFreezing: false);
        (uint pavingId, _) = GroundTrackPolicy.ResolvePress(BlockId.Paving, 0.0, groundWetness: 1.0f, isFreezing: false);
        (uint frozenEarthId, _) = GroundTrackPolicy.ResolvePress(BlockId.Dirt, 0.0, groundWetness: 0.9f, isFreezing: true);
        Check.That(dryId == 0u && stoneId == 0u && pavingId == 0u && frozenEarthId == 0u,
            "dry grass, wet bare stone, wet paving, and frozen mud without snow leave no mark");
        (uint sandId, float sandSink) = GroundTrackPolicy.ResolvePress(BlockId.Sand, 0.0, groundWetness: 0.0f, isFreezing: false);
        Check.That(sandId == GroundTrackPolicy.SandGroundId && sandSink == GroundTrackPolicy.BootSandSink,
            $"sand presses Sand ground ({sandId}, {sandSink:F3} m)");
        Check.That(GroundTrackPolicy.MudDepth(0.0f, false) == 0f
            && GroundTrackPolicy.MudDepth(0.9f, true) == 0f
            && GroundTrackPolicy.MudDepth(0.85f, false) > GroundTrackPolicy.MinMudDepth,
            "mud depth stays zero when dry or freezing (no dry-grass deformation under canopies) and softens when wet");
        Check.That(GroundTrackPolicy.MudWaterLevel(0.2f, false) == 0f
            && GroundTrackPolicy.MudWaterLevel(0.9f, false) > 0.04f
            && GroundTrackPolicy.MudWaterLevel(0.9f, true) == 0f,
            "standing water gathers in mud prints only when soaked and unfrozen");
        Check.That(GroundTrackPolicy.MudFillMetres(1.0, 0.0f, false) > GroundTrackPolicy.MudFillMetres(1.0, 0.9f, false)
            && GroundTrackPolicy.MudFillMetres(1.0, 0.9f, true) == 0f,
            "drying mud fills faster than wet mud and frozen mud holds");
        IReadOnlyList<(uint Layer, uint GroundId)> layerBindings = GroundTrackPolicy.SoftLayerBindings();
        Check.That(layerBindings.Any(b => b.Layer == (uint)TerrainLayers.Layer(BlockId.Grass) && b.GroundId == GroundTrackPolicy.MudGroundId)
            && layerBindings.Any(b => b.Layer == (uint)TerrainLayers.Layer(BlockId.SproutingGround) && b.GroundId == GroundTrackPolicy.MudGroundId)
            && GroundTrackPolicy.IsMuddyBlock(BlockId.SproutingGround)
            && layerBindings.Any(b => b.Layer == (uint)TerrainLayers.AnyLayer(BlockId.TrodEarth) && b.GroundId == GroundTrackPolicy.MudGroundId)
            && layerBindings.All(b => b.Layer != (uint)TerrainLayers.Layer(BlockId.Stone) && b.Layer != (uint)TerrainLayers.Layer(BlockId.Paving)),
            "soft surface layer bindings include soil, sprouting ground and town earth and exclude bare stone and paving");
        GroundSole paw = GroundTrackPolicy.PawSole();
        Check.That(paw.Across == 16 && paw.Along == 16 && paw.Relief.Span.ToArray().Any(float.IsFinite) && paw.Relief.Span.ToArray().Any(float.IsNaN),
            "paw sole relief has both pressing pads and empty background cells");

        Console.WriteLine(FormattableString.Invariant($"snow cover: storm {before:F3}->{during:F3} m, a day later {dayLater:F3} m; warm {laid:F3}->{thawed:F3} m; near freezing {reference:F4}/{continued:F4} m"));
        Check.That(Math.Abs(continued - resumed) < 1e-12, $"saved cells carry on exactly as they would have ({continued:F4} m, restored {resumed:F4} m)");
        Check.That(Math.Abs(reference - continued) < 0.01, $"the cover follows the weather, not how often it is asked ({reference:F4} m and {continued:F4} m)");
    }
}
