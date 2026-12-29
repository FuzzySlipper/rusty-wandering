using System.Globalization;
using System.Numerics;
using CraftSurvive.Game.Modules.Travel;
using CraftSurvive.Game.Modules.Water;
using CraftSurvive.Game.Modules.WorldGen;
using CraftSurvive.Game.Tests;
using Rusty.Engine;
using RustyWorlds.Land;
using Lake = CraftSurvive.Game.Modules.WorldGen.Lake;
using LakeKind = CraftSurvive.Game.Modules.WorldGen.LakeKind;

/// <summary>
/// Sea state, ocean coast grid, lake windbinding, and boat riding (#9902, #12715):
/// verifies that custom Gerstner wave arithmetic has been retired from the product shader in favor of
/// <c>engine.Ocean</c>, that <see cref="OceanCoast"/> deepens the shelf, blends river mouths, isolates
/// inland lakes, skips inland allocations, and snaps streaming continent windows cleanly, that
/// <see cref="SeaState"/> maps weather wind into <see cref="OceanConditions"/>, and that boats ride
/// surfaces and respect lake windbinding.
/// </summary>
internal static class SeaWaveChecks
{
    internal static void Run()
    {
        ShaderRetiredGerstnerWaves();
        Growth();
        OceanConditionsMapping();
        CoastGrid();
        Riding();
        Windbinding();
    }

    /// <summary>The product water shader no longer performs custom Gerstner displacement; open-sea waves belong to engine.Ocean.</summary>
    private static void ShaderRetiredGerstnerWaves()
    {
        string? directory = AppContext.BaseDirectory;
        while (directory is not null && !File.Exists(Path.Combine(directory, "content", "game", "shaders", "water-flow.wgsl"))) directory = Path.GetDirectoryName(directory);
        Check.That(directory is not null, "the water shader is found");
        if (directory is null) return;
        string wgsl = File.ReadAllText(Path.Combine(directory, "content", "game", "shaders", "water-flow.wgsl"));
        Check.That(!wgsl.Contains("fn displace(", StringComparison.Ordinal)
            && !wgsl.Contains("WAVELENGTHS", StringComparison.Ordinal)
            && !wgsl.Contains("wave_sum", StringComparison.Ordinal)
            && !wgsl.Contains("WHITECAP_", StringComparison.Ordinal),
            "water-flow.wgsl no longer implements custom Gerstner wave trains or vertex displacement (#12715)");
        Check.That(wgsl.Contains("fn shade(", StringComparison.Ordinal)
            && wgsl.Contains("#ifdef FAR", StringComparison.Ordinal)
            && wgsl.Contains("#ifdef VELOCITY", StringComparison.Ordinal)
            && wgsl.Contains("#ifdef BASELINE", StringComparison.Ordinal),
            "water-flow.wgsl retains inland flow ripples, FAR heightfield channel, VELOCITY and BASELINE modes");
    }

    /// <summary>Analytical fetch-limited growth for lake windbinding and shore coverage.</summary>
    private static void Growth()
    {
        double pond = SeaWaves.SignificantHeight(SeaState.CalmWind, 300), gale = SeaState.WindFor(1);
        double smallLake = SeaWaves.SignificantHeight(gale, SeaWaves.LakeFetchMetres(1));
        double greatLake = SeaWaves.SignificantHeight(gale, SeaWaves.LakeFetchMetres(286));
        double river = SeaWaves.SignificantHeight(gale, WaterModel.RiverFetchWidths * 30);
        Console.WriteLine(FormattableString.Invariant(
            $"sea state: calm pond {pond:F2} m; gale over 1 km2 {smallLake:F2} m, 286 km2 {greatLake:F2} m, a 30 m river {river:F2} m; peak {SeaWaves.PeakWavelength(gale, SeaWaves.LakeFetchMetres(286)):F0} m"));
        Check.That(pond < 0.05, "a calm pond stands flat");
        Check.That(smallLake < greatLake && greatLake == SeaWaves.MaximumHeight && river < 0.2,
            "a gale raises lake waves with fetch: a river keeps to a chop, a great lake reaches the cap");
        Check.That(SeaWaves.PeakWavelength(gale, 1000) < SeaWaves.PeakWavelength(gale, 20_000)
            && SeaWaves.PeakWavelength(SeaState.CalmWind, 20_000) < SeaWaves.PeakWavelength(gale, 20_000),
            "longer fetch and stronger wind lengthen peak wavelength");

        double[] depths = [-1, 0, 0.1, WaterWaveSettings.ShoreClearance, 0.25, 0.5, 1, 2, 4];
        float previous = 0;
        bool smooth = true, ice = true, pinned = true;
        foreach (double depth in depths)
        {
            float coverage = WaterWaveSettings.Coverage(depth, false);
            smooth &= coverage >= previous && coverage <= 1;
            ice &= WaterWaveSettings.Coverage(depth, true) == 0;
            pinned &= depth > WaterWaveSettings.ShoreClearance || coverage == 0;
            previous = coverage;
        }

        Check.That(smooth && ice && pinned && WaterWaveSettings.Coverage(WaterWaveSettings.FullDepth, false) == 1,
            "shore coverage rises smoothly into deep water; ice and the shoreline stay pinned");
    }

    /// <summary>SeaState eases live weather wind and maps it into Engine OceanConditions cleanly.</summary>
    private static void OceanConditionsMapping()
    {
        SeaState sea = new();
        sea.Advance(0.1, 0, windChannel: 0.0, new Vector2(0.6f, 0.8f));
        OceanConditions calm = sea.ToOceanConditions();
        Check.That(MathF.Abs(calm.Level) < 1e-6f, "OceanConditions.Level stays 0 relative to sea-level anchor");
        Check.That(MathF.Abs(calm.Wind.Length() - (float)SeaState.CalmWind) < 0.05f, $"calm wind maps to {SeaState.CalmWind} m/s");
        Check.That(calm.Fetch == SeaState.SeaFetchMetres && calm.Chop == SeaState.WaveChop, "fetch and chop match SeaState constants");

        // Weather wind channel eases toward gale over game hours.
        sea.Advance(0.5, 1.0, windChannel: 1.0, new Vector2(-1f, 0f));
        OceanConditions building = sea.ToOceanConditions();
        Check.That(building.Wind.Length() > calm.Wind.Length() + 8f && building.SwellHeight > calm.SwellHeight,
            $"gale weather builds wind ({building.Wind.Length():F1} m/s) and swell ({building.SwellHeight:F2} m)");

        // HeldWind overrides immediately for diagnostics and captures.
        sea.HeldWind = 18;
        sea.Advance(0.1, 1.01, windChannel: 0.0, new Vector2(1f, 0f));
        OceanConditions gale = sea.ToOceanConditions();
        Check.That(MathF.Abs(gale.Wind.Length() - 18f) < 1e-3f && gale.SwellHeight > building.SwellHeight,
            $"HeldWind=18 sets OceanConditions wind immediately ({gale.Wind.Length():F1} m/s, swell={gale.SwellHeight:F2} m)");
    }

    /// <summary>OceanCoast bed deepening, inland skip, river-mouth blending, border-lake isolation, and streaming windows.</summary>
    private static void CoastGrid()
    {
        // 1. Shelf deepening preserves wading/surf zone (0..1 m) and reaches -OpenSeaDepth at full map sea depth.
        Check.That(MathF.Abs(OceanCoast.DeepenBed(1.5, inLake: false) - 1.5f) < 1e-5f, "dry shore bed is untouched");
        Check.That(MathF.Abs(OceanCoast.DeepenBed(-0.5, inLake: false) - (-0.5f)) < 1e-5f, "wading/surf depth <= 1 m keeps exact drawn bed");
        Check.That(MathF.Abs(OceanCoast.DeepenBed(-1.0, inLake: false) - (-1.0f)) < 1e-5f, "shelf break at 1 m stays continuous");
        float mid = OceanCoast.DeepenBed(-2.0, inLake: false);
        float deep = OceanCoast.DeepenBed(-OceanCoast.MapSeaDepth, inLake: false);
        Check.That(mid < -2.0f && mid > -OceanCoast.OpenSeaDepth, $"shelf deepens smoothly past 1 m ({mid:F2} m)");
        Check.That(MathF.Abs(deep - (-OceanCoast.OpenSeaDepth)) < 1e-4f, $"full sea floor reaches -{OceanCoast.OpenSeaDepth} m ({deep:F2} m)");
        Check.That(MathF.Abs(OceanCoast.DeepenBed(-2.5, inLake: true) - (-2.5f)) < 1e-5f, "inland lake bed is never deepened");

        // 2. Mouth dip starts at MouthDipStartShare and reaches MouthDipMetres at share == 1.
        Check.That(OceanCoast.MouthDip(0f) == 0f && OceanCoast.MouthDip(OceanCoast.MouthDipStartShare) == 0f, "no mouth dip below 0.9 share");
        float midDip = OceanCoast.MouthDip(0.95f);
        Check.That(midDip > 0f && midDip < OceanCoast.MouthDipMetres, $"mouth dips smoothly at share=0.95 ({midDip:F2} m)");
        Check.That(MathF.Abs(OceanCoast.MouthDip(1f) - OceanCoast.MouthDipMetres) < 1e-5f, "mouth reaches full dip at share=1");

        // 3. Wholly inland window skips full grid allocation and sets HasSea == false.
        CoastWindow smallWindow = new(-128, -128, 33, 33, OceanCoast.Spacing, WholeWorld: false);
        OceanCoast inland = OceanCoast.Build(smallWindow, (_, _) =>
            new CoastCell(DrawnGround: 35, DrawnGroundWithoutRivers: 35, WaterSurface: WaterRules.SeaSurface, InLake: false, River: null, Approximate: false));
        Check.That(!inland.HasSea && inland.Bed.IsEmpty && inland.Share.IsEmpty && inland.ShareAt(0, 0) == 0f,
            "wholly inland coast window skips full grid allocation and reports HasSea=false");

        // 4. Synthetic beach + river mouth + elevated deep lake touching the eastern border:
        //    - West (x < 0): sloping sea bed from y=2 at x=0 down to y=-1 at x=-60.
        //    - East (x > 0): land rising to y=8, except a river channel along z=0 running down to the sea at x=0
        //      and an elevated deep lake at x >= 72, z >= 40 (LakeSurface=12, bed=0 < SeaSurface!) touching the east border.
        OceanCoast coast = OceanCoast.Build(smallWindow, (x, z) =>
        {
            bool inLake = x >= 72 && z >= 40;
            if (inLake)
            {
                return new CoastCell(DrawnGround: 0.0, DrawnGroundWithoutRivers: 0.0, WaterSurface: 12.0, InLake: true, River: null, Approximate: false);
            }

            double beach = WaterRules.SeaSurface + (x * 0.05); // 0 at x=-40, 2 at x=0, 6 at x=80
            bool nearRiver = x >= -16 && Math.Abs(z) <= 18;
            if (nearRiver)
            {
                double riverSurface = x <= 8 ? WaterRules.SeaSurface : WaterRules.SeaSurface + ((x - 8) * 0.05);
                NearRiver river = new(Reach: 1, Distance: Math.Abs(z), Surface: riverSurface, HalfWidth: 6.0,
                    Depth: 1.2, Bank: 1.5, DownX: -1.0, DownZ: 0.0, Full: 1.0);
                // River banks stand 1.5 m above the beach, which would block the mouth if passed to Bed!
                double cutGround = Math.Abs(z) <= 6.0 ? riverSurface - 1.2 : beach + 1.5;
                return new CoastCell(DrawnGround: cutGround, DrawnGroundWithoutRivers: beach, WaterSurface: riverSurface,
                    InLake: false, River: river, Approximate: false);
            }

            return new CoastCell(DrawnGround: beach, DrawnGroundWithoutRivers: beach, WaterSurface: WaterRules.SeaSurface,
                InLake: false, River: null, Approximate: false);
        });

        Check.That(coast.HasSea, "coastal grid detects open sea");
        Check.That(coast.ShareAt(-80, -40) == 1f, $"open sea has share=1 ({coast.ShareAt(-80, -40):F2})");
        Check.That(coast.BedAt(-80, -40) < -10f, $"deep open sea bed is deepened for swell ({coast.BedAt(-80, -40):F1} m)");
        Check.That(coast.ShareAt(80, -40) == 0f, $"dry inland hills have share=0 ({coast.ShareAt(80, -40):F2})");
        Check.That(coast.ShareAt(80, 0) == 0f, $"upstream river above mouth has share=0 ({coast.ShareAt(80, 0):F2})");
        float mouthShare = coast.ShareAt(-4, 0);
        Check.That(mouthShare > 0.1f && mouthShare < 0.99f, $"river mouth smoothly blends share between 0 and 1 ({mouthShare:F2})");
        Check.That(coast.BedAt(-8, 0) < 0f, $"river mouth uses riverless bed rather than raised banks ({coast.BedAt(-8, 0):F2} m)");
        Check.That(coast.ShareAt(96, 80) == 0f && coast.BedAt(96, 80) > 0f,
            $"deep elevated lake touching window border stays share=0 and positive bed ({coast.ShareAt(96, 80):F2}, bed={coast.BedAt(96, 80):F1})");

        // 4b. Common sea-vs-flood ownership rule (OceanCoast.EffectiveSeaShare, #12715 R12715-1):
        //     FindSea gives dry coastal beaches (0 <= bed < RunsUp) share == 1 for wave run-up,
        //     but a winning flood or raised inland surface owns the column (effective share == 0) until recession.
        Check.That(coast.ShareAt(10, -40) >= 0.99f && coast.BedAt(10, -40) > 0f,
            $"dry coastal bank at x=10 carries full static beach run-up share ({coast.ShareAt(10, -40):F2}, bed={coast.BedAt(10, -40):F2})");
        Check.Equal(1f, OceanCoast.EffectiveSeaShare(1f, WaterBody.Sea, WaterRules.SeaSurface, 0.5, frozen: false),
            "open sea keeps full ocean ownership");
        Check.Equal(0.65f, OceanCoast.EffectiveSeaShare(0.65f, WaterBody.River, WaterRules.SeaSurface, 1.0, frozen: false),
            "sea-level river mouth keeps smooth ocean share blending");
        Check.Equal(0f, OceanCoast.EffectiveSeaShare(1f, WaterBody.River, 3.5, 2.5, frozen: false),
            "flooded full-share coastal bank (Y=2.5, flood=3.5) yields to flood (share=0, R12715-1)");
        Check.Equal(0f, OceanCoast.EffectiveSeaShare(1f, WaterBody.River, 2.08, 2.05, frozen: false),
            "shallow flood on dry coastal bank above calm sea yields to flood (share=0, R12715-1)");
        Check.Equal(0f, OceanCoast.EffectiveSeaShare(1f, WaterBody.River, 3.5, 1.0, frozen: false),
            "raised flood over wet coastal seabed yields to flood rather than sea level (share=0, R12715-1)");
        Check.Equal(0f, OceanCoast.EffectiveSeaShare(1f, WaterBody.Lake, 12.0, 0.0, frozen: false),
            "elevated lake yields to inland surface (share=0, R12715-1)");
        Check.Equal(0f, OceanCoast.EffectiveSeaShare(1f, WaterBody.Sea, WaterRules.SeaSurface, 0.5, frozen: true),
            "frozen ice never yields to liquid ocean");

        // 5. Window planning: regional world is whole-world; continent snaps to 256 m and recenters past 512 m.
        CoastWindow regional = OceanCoast.PlanWindow(4096, 300, -500, 1664);
        Check.That(regional.WholeWorld && regional.CornerX == -2048 && regional.CornerZ == -2048 && regional.Width == 513
            && !regional.NeedsRecenter(1900, -1900),
            "4 km regional world uses one whole-world coast grid that never recenters");

        CoastWindow continent = OceanCoast.PlanWindow(551_000, 12_345, -67_890, 1664);
        Check.That(!continent.WholeWorld
            && continent.CornerX % OceanCoast.WindowSnapMetres == 0
            && continent.CornerZ % OceanCoast.WindowSnapMetres == 0
            && continent.CornerX % OceanCoast.Spacing == 0
            && !continent.NeedsRecenter(continent.CenterX + 400, continent.CenterZ - 400)
            && continent.NeedsRecenter(continent.CenterX + OceanCoast.RecenterStepMetres, continent.CenterZ),
            $"continent window snaps cleanly to {OceanCoast.WindowSnapMetres} m and recenters at {OceanCoast.RecenterStepMetres} m");
    }

    /// <summary>A boat rides the surface under it: bow up where the water rises ahead, rolled toward the lower side, heaving as it rises.</summary>
    private static void Riding()
    {
        FloatWater Sloped(double x, double z, double alongX, double alongZ) => new(10, 2, 0, 0, false, (alongX * x) + (alongZ * z));
        BoatFloat bow = new(Boats.Canoe, 0, 0, 0) { Moored = false };
        bow.Step(0.01, (x, z) => Sloped(x, z, 0.1, 0), Vector2.Zero, laden: false);
        Check.That(bow.Pitch > 0 && bow.Pitch < Math.Atan(0.1) / 2, "it leans into the water's slope with a little inertia, not at once");
        for (int i = 0; i < 300; i++) bow.Step(0.01, (x, z) => Sloped(x, z, 0.1, 0), Vector2.Zero, laden: false);
        Check.That(Math.Abs(bow.Pitch - Math.Atan(0.1)) < 1e-3 && Math.Abs(bow.Roll) < 1e-9,
            $"water rising ahead lifts the bow ({bow.Pitch * 180 / Math.PI:F1} deg)");
        BoatFloat side = new(Boats.Raft, 0, 0, 0) { Moored = false };
        for (int i = 0; i < 600; i++) side.Step(0.01, (x, z) => Sloped(x, z, 0, 0.1), Vector2.Zero, laden: false);
        Check.That(Math.Abs(side.Roll - Math.Atan(0.1)) < 1e-3 && Math.Abs(side.Pitch) < 1e-9,
            "water rising to the bow's left rolls it up on that side");
        Vector3 left = Vector3.Transform(Vector3.UnitZ, side.Attitude), nose = Vector3.Transform(Vector3.UnitX, bow.Attitude);
        Check.That(left.Y > 0 && nose.Y > 0, "its drawn attitude lifts the side and the bow the water lifts");
        BoatFloat rising = new(Boats.Canoe, 0, 0, 0);
        double lift = 0;
        rising.Step(0.1, (_, _) => new(10, 2, 0, 0, false, lift), Vector2.Zero, laden: false);
        lift = 0.05;
        rising.Step(0.1, (_, _) => new(10, 2, 0, 0, false, lift), Vector2.Zero, laden: false);
        Check.That(Math.Abs(rising.Y - 10.05) < 1e-9 && Math.Abs(rising.Heave - 0.5) < 1e-9,
            "even moored it heaves with the waves, saying how fast so what stands aboard is carried");
        rising.Step(0.1, (_, _) => new(10, 2, 0, 0, false, lift), Vector2.Zero, laden: true);
        Check.That(rising.Y < 10.05 && rising.Heave == 0, "settling as someone boards is not heave: nothing aboard is flung");
    }

    /// <summary>A boat is windbound where the wind raises the lake's waves past its limit, and waits for the wind to drop.</summary>
    private static void Windbinding()
    {
        Lake small = Synthetic(1), great = Synthetic(286);
        Check.That(!Windbound.Holds(Boats.Canoe, small, 1), "a gale does not hold a canoe off a small lake");
        Check.That(Windbound.Holds(Boats.Canoe, great, 0.4) && !Windbound.Holds(Boats.Canoe, great, 0),
            "a rain front's wind holds a canoe off a great lake; still air does not");
        Check.That(Boats.Raft.WaveLimit > Boats.Canoe.WaveLimit, "a raft rides higher waves than a canoe");
        Check.That(Windbound.Wait(Boats.Canoe, great, h => h < 6 ? 0.8 : 0.05, 48) == 6 && Windbound.Wait(Boats.Canoe, great, _ => 1, 48) is null,
            "the party waits until the wind drops, or is told it holds");
        // Only pressing on lets the party across (#9902 review): a wait, cut short or refused, is judged again.
        WindboundCrossings crossings = new();
        Check.That(crossings.Holds(great, false, Boats.Canoe, 1), "a gale holds a canoe at a great lake");
        crossings.Raised(great);
        crossings.Answered(pressedOn: false);
        Check.That(crossings.Holds(great, false, Boats.Canoe, 1), "after a wait that ends - or is refused - in the same gale, it is held again");
        Check.That(!crossings.Holds(great, false, Boats.Canoe, 0), "after a wait into calm, it crosses");
        crossings.Raised(great);
        crossings.Answered(pressedOn: true);
        Check.That(!crossings.Holds(great, false, Boats.Canoe, 1), "pressing on lets it across that lake in the gale");
        crossings.Answered(pressedOn: false);
        Check.That(!crossings.Holds(great, false, Boats.Canoe, 1), "another event answered on the way does not undo the crossing");
        Check.That(!crossings.Holds(null, false, Boats.Canoe, 1) && crossings.Holds(great, false, Boats.Canoe, 1),
            "leaving the lake ends the crossing: the next time it is judged again");
        Check.That(!crossings.Holds(great, true, Boats.Canoe, 1) && !crossings.Holds(great, false, null, 1), "a frozen lake, or no boat, holds no one");
        Check.That(Windbound.Name(small) == "the lake" && Windbound.Name(great with { Name = "Greatwater" }) == "Greatwater", "a lake is named to the party");
    }

    private static Lake Synthetic(double km2) => new(0, LakeKind.Basin, "", [0], [0], 10, 10, false, -1, km2, 5, 1, 1, [(10, km2)]);
}
