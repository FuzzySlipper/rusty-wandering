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

        // Prepare the frozen sheet geometry (matching CaveWaterSurfaces.Build) and verify CaveFooting bounds (R11275-2, R11275-5).
        WaterZone largest = frozenZones.OrderByDescending(z => z.SurfaceColumns.Count).First();
        CaveWaterGeometry preparedSheet = BuildPreparedSheet(largest, CaveWaterShore.Columns(largest, layout.Shape), layout.Shape);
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

        // R11275-2: exposed rock 1.25 m beyond the outermost column of the prepared sheet (level or +0.50 m) keeps dry grip.
        float sheetMaxX = preparedSheet.Positions.Max(p => p.X);
        Vector2 edgeCol = largest.SurfaceColumns.MaxBy(c => c.X);
        Vector3 besideRock = new(sheetMaxX + 0.70f, largest.Surface + 0.02f, edgeCol.Y);
        Vector3 raisedBesideRock = new(sheetMaxX + 0.70f, largest.Surface + 0.50f, edgeCol.Y);
        Check.That(CaveFooting.InLayout(layout, besideRock, liveStreams: false, dripsActive: false).Kind == FootingKind.Normal
            && CaveFooting.InLayout(layout, raisedBesideRock, liveStreams: false, dripsActive: false).Kind == FootingKind.Normal,
            "rock 0.70 m outside prepared frozen sheet edge (level or +0.50 m raised) retains dry grip");

        // R11275-5: an open CaveWaterShore extension column adjacent to a raw SurfaceColumn (e.g. x=10.75 beside x=10.25)
        // must still receive cave-ice grip, while a purely rock-buried zero-alpha shore seal triangle stays Normal.
        VerifyPreparedSheetExtensionAndRockSeal();

        // R11275-1: active stalactite drip landings (layout.DripFalls) in a drained cave drive Wet footing,
        // while a dry rock spot beside the landing stays Normal.
        VerifyDrainedCaveDripLanding();

        // R11275-4: wet ruin kit floor retains its wet-kit footing cue after UnderCaves.Prepare (which clears Moisture)
        // and CaveCodec cache round-trip, while a dry kit floor stays Normal.
        VerifyPreparedWetKitFooting(iceSystem, frozenBox);

        // Verify base block & overworld frozen water classification with tightened height bounds.
        Check.That(PlayerFooting.FromBlock(BlockId.SlimyRock).Kind == FootingKind.Wet
            && PlayerFooting.FromBlock(BlockId.WashedRock).Kind == FootingKind.Wet
            && PlayerFooting.FromBlock(BlockId.Flowstone).Kind == FootingKind.Wet
            && PlayerFooting.FromBlock(BlockId.Stone).Kind == FootingKind.Normal,
            "wet cave rock blocks classify as Wet footing while dry stone is Normal");
        Check.That(PlayerFooting.FromOverworldWater(true, true, 10.0, 10.02).Kind == FootingKind.Ice
            && PlayerFooting.FromOverworldWater(true, true, 10.0, 10.50).Kind == FootingKind.Normal,
            "frozen overworld water reads Ice on the sheet and Normal on a +0.50 m raised bank");

        // R11275-7: surface rain wets exposed ground via WeatherExposure, but sheltered dry cave rock
        // stays Normal while local cave cues and local chemistry moisture still apply underground.
        Check.That(PlayerFooting.FromWalkingExternal(FootingSample.Normal, false, 0.85f, 0f, sheltered: false, 0f) == FootingSample.Wet("rain-wet"),
            "exposed ground under a storm reports wet(rain-wet)");
        Check.That(PlayerFooting.FromWalkingExternal(FootingSample.Normal, false, 0.85f, 0.75f, sheltered: false, 0f) == FootingSample.Wet("glazed-ground"),
            "exposed freezing wet ground reports wet(glazed-ground)");
        Check.That(PlayerFooting.FromWalkingExternal(FootingSample.Normal, false, 0.85f, 0f, sheltered: true, 0f).Kind == FootingKind.Normal,
            "sheltered dry cave rock under the same storm stays Normal");
        Check.That(PlayerFooting.FromWalkingExternal(FootingSample.Wet("cave-drip"), false, 0.85f, 0f, sheltered: true, 0f) == FootingSample.Wet("cave-drip"),
            "sheltered cave keeps local cave-drip wet footing under a storm");
        Check.That(PlayerFooting.FromWalkingExternal(FootingSample.Normal, false, 0.85f, 0f, sheltered: true, 0.80f) == FootingSample.Wet("chemistry-wet"),
            "sheltered ground still reports local chemistry moisture when wet");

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

    private static void VerifyPreparedSheetExtensionAndRockSeal()
    {
        // Row with raw open column centered at x=10.25 (cell 20) and an open CaveWaterShore extension at x=10.75 (cell 21),
        // plus a solid-rock shore seal cell at x=11.25 (cell 22, all corners zero coverage alpha) (R11275-5).
        const float SurfaceY = 12f;
        HashSet<int> cells = [WaterZone.CellKey(new(10.25f, SurfaceY - 0.5f, 10.25f)), WaterZone.CellKey(new(10.75f, SurfaceY - 0.5f, 10.25f))];
        WaterZone zone = new(WaterZoneKind.Pool, SurfaceY, cells, [new Vector2(10.25f, 10.25f)], [], [], Frozen: true);
        // Open water at x < 11.0 (covering both x=10.25 and extension x=10.75), solid rock at x >= 11.0.
        Func<Vector3, float> shape = p => p.X < 11.0f && p.Z >= 10.0f && p.Z < 10.5f ? 0.5f : -0.5f;
        HashSet<(int X, int Z)> cols = [(20, 20), (21, 20), (22, 20)];
        CaveWaterGeometry sheet = BuildPreparedSheet(zone, cols, shape);
        CaveWaterGeometry.Keep(zone, sheet);

        DungeonLayout synth = new("ice-extension", new DungeonVolume(1, 1, 1, BlockId.Air), Vector3.Zero, Vector3.Zero, [])
        {
            WaterZones = [zone],
            Frozen = true,
        };
        Check.That(CaveFooting.InLayout(synth, new(10.25f, SurfaceY + 0.02f, 10.25f), false, false).Kind == FootingKind.Ice,
            "original open column (x=10.25) reads cave-ice");
        Check.That(CaveFooting.InLayout(synth, new(10.75f, SurfaceY + 0.02f, 10.25f), false, false).Kind == FootingKind.Ice,
            "adjacent exposed CaveWaterShore extension column (x=10.75) preserves cave-ice grip (R11275-5)");
        Check.That(CaveFooting.InLayout(synth, new(11.35f, SurfaceY + 0.02f, 10.25f), false, false).Kind == FootingKind.Normal,
            "rock-buried shore seal column (zero water coverage alpha) retains dry Normal grip");
        Check.That(CaveFooting.InLayout(synth, new(10.75f, SurfaceY + 0.50f, 10.25f), false, false).Kind == FootingKind.Normal,
            "raised +0.50 m rock lip over extension column retains dry Normal grip");
    }

    private static void VerifyPreparedWetKitFooting(UndergroundSystem system, UndergroundBox box)
    {
        // Exercise the exact walking-world path: UnderCaves.Prepare clears layout.Moisture, then CaveCodec round-trips the cave.
        // KitPlacement.Wet must still drive wet-kit footing on a damp floor while a dry kit floor stays Normal (R11275-4).
        KitPlacement dampFloor = new(KitPiece.Floor, new Vector3(12f, 10f, 12f), 0f, new Vector2(8f / 6f, 8f / 6f), Vector2.Zero, Lit: false, Wet: 0.85f);
        KitPlacement dryFloor = new(KitPiece.Floor, new Vector3(28f, 10f, 12f), 0f, new Vector2(8f / 6f, 8f / 6f), Vector2.Zero, Lit: false, Wet: 0.20f);
        // Stretched 3 m south-facing damp Ledge2 (Stretch.Y = 1.5 -> inward deck runs +Z from 0..3 m) and turned east-facing
        // damp Ledge2 (Turn = +pi/2 -> local +Z points along +X inward from lip), plus adjacent dry Ledge2 control (R11275-6).
        KitPlacement dampStretchedLedge = new(KitPiece.Ledge2, new Vector3(44f, 10f, 20f), 0f, new Vector2(1f, 1.5f), Vector2.Zero, Lit: false, Wet: 0.85f);
        KitPlacement dampTurnedLedge = new(KitPiece.Ledge2, new Vector3(60f, 10f, 20f), MathF.PI / 2f, new Vector2(1f, 1.5f), Vector2.Zero, Lit: false, Wet: 0.85f);
        KitPlacement dryLedge = new(KitPiece.Ledge2, new Vector3(44f, 10f, 30f), 0f, new Vector2(1f, 1.5f), Vector2.Zero, Lit: false, Wet: 0.20f);
        DungeonVolume volume = new(CavePlacement.BoxChunksX, CavePlacement.BoxChunksY, CavePlacement.BoxChunksZ, BlockId.Stone);
        DungeonLayout raw = new("wet-kit-walk", volume, new(12f, 11f, 12f), new(28f, 11f, 12f), [])
        {
            Kit = [dampFloor, dryFloor, dampStretchedLedge, dampTurnedLedge, dryLedge],
            Moisture = null,
            Frozen = false,
        };
        DungeonCandidate candidate = new(0, 1UL, raw, new DungeonPlan(0, 1, default, 1, new(12, 11, 12), new(28, 11, 12), [], new(28, 11, 12)),
            new DungeonVerdict(true, "ok", 0), volume);
        CavePlacement placement = CavePlacement.ForPlanned(new PlannedBox(system, box), []);
        UndergroundCave prepared = UnderCaves.Prepare(candidate, placement);
        UndergroundCave? decoded = CaveCodec.Decode(CaveCodec.Encode(prepared));
        Check.That(decoded is not null && decoded.Layout.Moisture is null && decoded.Layout.Kit.Count == 5,
            "prepared and cached walking-world cave clears Moisture while preserving KitPlacement.Wet");
        if (decoded is null) return;

        FootingSample onDamp = CaveFooting.InLayout(decoded.Layout, new(12f, 11.02f, 12f), liveStreams: false, dripsActive: false);
        FootingSample onDry = CaveFooting.InLayout(decoded.Layout, new(28f, 11.02f, 12f), liveStreams: false, dripsActive: false);
        Check.That(onDamp.Kind == FootingKind.Wet && onDamp.Source == "wet-kit",
            $"damp ruin kit floor preserves wet-kit footing through preparation and cache load (got {onDamp})");
        Check.That(onDry.Kind == FootingKind.Normal,
            $"dry ruin kit floor retains Normal footing through preparation and cache load (got {onDry})");

        // R11275-6: stretched damp ledge (depth 3 m inward along +Z): 2.5 m inward is wet, air side (-0.5 m) is Normal, dry ledge is Normal.
        FootingSample onStretchedDeck = CaveFooting.InLayout(decoded.Layout, new(44f, 11.02f, 22.5f), liveStreams: false, dripsActive: false);
        FootingSample onAirSide = CaveFooting.InLayout(decoded.Layout, new(44f, 11.02f, 19.5f), liveStreams: false, dripsActive: false);
        FootingSample onTurnedDeck = CaveFooting.InLayout(decoded.Layout, new(62.5f, 11.02f, 20f), liveStreams: false, dripsActive: false);
        FootingSample onTurnedAirSide = CaveFooting.InLayout(decoded.Layout, new(59.5f, 11.02f, 20f), liveStreams: false, dripsActive: false);
        FootingSample onDryLedgeDeck = CaveFooting.InLayout(decoded.Layout, new(44f, 11.02f, 32.5f), liveStreams: false, dripsActive: false);
        Check.That(onStretchedDeck.Kind == FootingKind.Wet && onStretchedDeck.Source == "wet-kit"
            && onTurnedDeck.Kind == FootingKind.Wet && onTurnedDeck.Source == "wet-kit",
            $"stretched and turned damp ledges drive wet-kit footing 2.5 m inward on their deck (south={onStretchedDeck}, turned={onTurnedDeck})");
        Check.That(onAirSide.Kind == FootingKind.Normal && onTurnedAirSide.Kind == FootingKind.Normal && onDryLedgeDeck.Kind == FootingKind.Normal,
            $"ledge air sides and adjacent dry ledge control stay Normal (air={onAirSide}, turnedAir={onTurnedAirSide}, dryLedge={onDryLedgeDeck})");
    }

    private static CaveWaterGeometry BuildPreparedSheet(WaterZone zone, HashSet<(int X, int Z)> columns, Func<Vector3, float>? shape)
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
            Vector3 p = new(x * step, zone.Surface, z * step);
            positions.Add(DungeonCollision.InSession(p));
            normals.Add(Vector3.UnitY);
            float alpha = shape is null || shape(p - (Vector3.UnitY * 0.05f)) > 0f ? 1f : 0f;
            colours.Add(new Color(1f, 1f, 1f, alpha));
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
