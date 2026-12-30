using System.Numerics;
using CraftSurvive.Game.Modules.Chemistry;
using CraftSurvive.Game.Modules.Combat;
using CraftSurvive.Game.Modules.Content;
using CraftSurvive.Game.Modules.Terrain;
using CraftSurvive.Game.Modules.World;
using CraftSurvive.Game.Tests;
using Rusty.Engine;
using Rusty.Engine.Testing;
using RustyChemistry.Casting;
using RustyChemistry.Content;
using RustyChemistry.Simulation;
using VoxelAddress = CraftSurvive.Game.Modules.Terrain.VoxelAddress;

// 1. Pure matter table checks: Default vs Wandering still-air pace, charred timber isolation, non-burning BurntGround.
{
    FireMatter[] defaults = WorldFireMatters.For(FirePace.Default);
    FireMatter[] wandering = WorldFireMatters.For(FirePace.Wandering);

    FireMatter defaultDry = defaults.Single(m => m.MaterialSlot == (uint)BlockId.DryGrass);
    FireMatter wanderingDry = wandering.Single(m => m.MaterialSlot == (uint)BlockId.DryGrass);
    Check.That(defaultDry.Remains == FireRemains.Slot && defaultDry.RemainsSlot == (uint)BlockId.BurntGround,
        "DryGrass leaves BurntGround on Default pace");
    Check.That(wanderingDry.Remains == FireRemains.Slot && wanderingDry.RemainsSlot == (uint)BlockId.BurntGround,
        "DryGrass leaves BurntGround on Wandering pace");
    Check.That(wanderingDry.Skin < defaultDry.Skin && wanderingDry.Creeps > defaultDry.Creeps,
        "Wandering pace tunes DryGrass with lower Skin and higher Creeps for livelier still-air spread");

    FireMatter defaultGreen = defaults.Single(m => m.MaterialSlot == (uint)BlockId.Grass);
    FireMatter wanderingGreen = wandering.Single(m => m.MaterialSlot == (uint)BlockId.Grass);
    Check.That(wanderingGreen.Skin < defaultGreen.Skin && wanderingGreen.Creeps > defaultGreen.Creeps,
        "Wandering pace tunes green Grass with lower Skin and higher Creeps");

    Check.That(defaults.All(m => m.MaterialSlot != (uint)BlockId.BurntGround)
        && wandering.All(m => m.MaterialSlot != (uint)BlockId.BurntGround),
        "BurntGround never burns again");

    // SproutingGround (#10400): sparse young shoots scorch back to BurntGround under direct flame, harder to catch and
    // below self-sustaining spread compared to full living Grass.
    FireMatter defaultSprouting = defaults.Single(m => m.MaterialSlot == (uint)BlockId.SproutingGround);
    FireMatter wanderingSprouting = wandering.Single(m => m.MaterialSlot == (uint)BlockId.SproutingGround);
    Check.That(defaultSprouting.Remains == FireRemains.Slot && defaultSprouting.RemainsSlot == (uint)BlockId.BurntGround
        && wanderingSprouting.Remains == FireRemains.Slot && wanderingSprouting.RemainsSlot == (uint)BlockId.BurntGround,
        "SproutingGround scorches back to BurntGround on both fire paces");
    Check.That(defaultSprouting.Skin > defaultGreen.Skin && defaultSprouting.Power < defaultGreen.Power
        && defaultSprouting.Sustains < 1f && defaultSprouting.Creeps < defaultGreen.Creeps,
        "Default-pace SproutingGround is harder to ignite, weaker, and non-self-sustaining compared to Grass");
    Check.That(wanderingSprouting.Skin > wanderingGreen.Skin && wanderingSprouting.Power < wanderingGreen.Power
        && wanderingSprouting.Sustains < 1f && wanderingSprouting.Creeps < wanderingGreen.Creeps,
        "Wandering-pace SproutingGround is harder to ignite, weaker, and non-self-sustaining compared to Grass");
    Check.That(WorldFireMatters.IsFlammableCover(BlockId.SproutingGround) && !WorldFireMatters.IsFlammableCover(BlockId.BurntGround),
        "SproutingGround is sparse flammable cover while BurntGround is bare");
    Check.That(WorldFireMatters.CharredTimberSlot > TerrainConstants.MaximumMaterial,
        "CharredTimberSlot stays above valid BlockId slots");

    FireMatter planks = wandering.Single(m => m.MaterialSlot == (uint)BlockId.Planks);
    Check.That(planks.Chars && planks.CharSlot == WorldFireMatters.CharredTimberSlot && planks.Remains == FireRemains.Nothing,
        "Planks char to CharredTimberSlot and burn away");
    FireMatter glass = wandering.Single(m => m.MaterialSlot == (uint)BlockId.Glass);
    Check.That(glass.Breaks, "Glass cracks under fire heat");
    FireMatter tree = wandering.Single(m => m.MaterialSlot == (uint)BlockId.TreeCore);
    Check.That(tree.Remains == FireRemains.Nothing, "TreeCore burns away so TreeFelling removes the tree");
}

// 2. Pure weather & snow damping rules.
{
    WorldFireWeather calm = WorldFireWeather.From(0, 0, Vector2.UnitX, 0);
    Check.That(calm.Wind == Vector3.Zero && calm.EffectiveRainMmPerHour == 0f, "calm dry weather has zero wind and rain");

    WorldFireWeather breezy = WorldFireWeather.From(0.5, 0, Vector2.UnitX, 0);
    Check.That(breezy.Wind.X > 3.5f && breezy.Wind.X < 4.5f, $"half wind channel maps to ~4 m/s (got {breezy.Wind.X})");
    Check.That(breezy.Differs(calm), "breeze differs from calm");

    WorldFireWeather snowy = WorldFireWeather.From(0, 0, Vector2.UnitX, 0.8);
    Check.That(snowy.RainMmPerHour == 0f && snowy.EffectiveRainMmPerHour > 20f,
        $"snow cover damps open ground via sky-open wetting (effectiveRain={snowy.EffectiveRainMmPerHour})");
    Check.That(snowy.Differs(calm), "snow cover change triggers weather update");

    WorldFireWeather overridden = WorldFireWeather.From(0, 0, Vector2.UnitX, 0, new Vector3(2.6f, 0, 0.4f));
    Check.That(MathF.Abs(overridden.Wind.X - 2.6f) < 1e-4f && MathF.Abs(overridden.Wind.Z - 0.4f) < 1e-4f,
        "diagnostic wind override takes precedence over weather flow");
}

// 3. FireWriteBack budget, player-edit protection, grass+dirt pairing, timber clearing, and glass breaking.
{
    WriteBackBudgetSetting budget = new(KeepFreeEntries: 32768, CellsPerWrite: 4, WriteSeconds: 1f);
    Check.Equal(4, WriteBack.Allowed(0, 65536, budget), "full write allowance when overlay is empty");
    Check.Equal(0, WriteBack.Allowed(32768, 65536, budget), "zero allowance once reserve floor is reached");
    Check.Equal(2, WriteBack.Allowed(32766, 65536, budget), "clamped allowance right above reserve floor");

    FireChange[] raw =
    [
        new(new Rusty.Engine.VoxelAddress(1, 10, 1), default, default, default, Vector3.Zero, 1f, FireEvent.Burnt, (uint)BlockId.BurntGround, Solid: true, Ground: false),
        new(new Rusty.Engine.VoxelAddress(2, 10, 1), default, default, default, Vector3.Zero, 1f, FireEvent.Burnt, (uint)BlockId.BurntGround, Solid: true, Ground: false),
        new(new Rusty.Engine.VoxelAddress(3, 11, 1), default, default, default, Vector3.Zero, 1f, FireEvent.Burnt, 0, Solid: false, Ground: false),
        new(new Rusty.Engine.VoxelAddress(4, 11, 1), default, default, default, Vector3.Zero, 1f, FireEvent.Broke, 0, Solid: false, Ground: false),
        new(new Rusty.Engine.VoxelAddress(5, 10, 1), default, default, default, Vector3.Zero, 1f, FireEvent.Bared, (uint)BlockId.DryGrass, Solid: true, Ground: true),
    ];
    List<(VoxelAddress Cell, FireWriteBackRule Rule)> queued = [.. FireWriteBack.Wanted(raw)];
    Check.Equal(5, queued.Count, "all 5 voxel & open-ground changes queue for write-back");

    Dictionary<VoxelAddress, BlockId> world = new()
    {
        [new(1, 10, 1)] = BlockId.DryGrass,
        [new(1, 9, 1)] = BlockId.Dirt,
        [new(2, 10, 1)] = BlockId.Stone, // Player replaced grass with stone -> must be skipped!
        [new(3, 11, 1)] = BlockId.Planks,
        [new(4, 11, 1)] = BlockId.Glass,
        [new(5, 10, 1)] = BlockId.Grass,
    };
    Dictionary<BlockId, List<VoxelAddress>> chosen = FireWriteBack.Choose(queued,
        c => (ushort)world.GetValueOrDefault(c, BlockId.Air), allowed: 10, out int consumed);
    Check.Equal(5, consumed, "all 5 entries consumed");
    Check.That(chosen[BlockId.BurntGround].Contains(new(1, 10, 1)) && chosen[BlockId.BurntGround].Contains(new(1, 9, 1)),
        "burnt grass writes BurntGround over grass and Dirt beneath");
    Check.That(chosen[BlockId.BurntGround].Contains(new(5, 10, 1)), "open-ground bared grass writes BurntGround");
    Check.That(!chosen[BlockId.BurntGround].Contains(new(2, 10, 1)), "player Stone edit wins over queued grass burn");
    Check.That(chosen[BlockId.Air].Contains(new(3, 11, 1)) && chosen[BlockId.Air].Contains(new(4, 11, 1)),
        "burnt Planks and broken Glass clear to Air");

    // Non-resident chunks must never be handed to TryEditCells (would create sparse Engine chunks that block admission).
    Dictionary<BlockId, List<VoxelAddress>> residentOnly = FireWriteBack.Choose(queued,
        c => (ushort)world.GetValueOrDefault(c, BlockId.Air), allowed: 10, out int residentConsumed,
        isResident: c => c.X == 1 && c.Y >= 10);
    Check.Equal(5, residentConsumed, "non-resident queued entries are consumed without stalling the queue");
    Check.That(residentOnly.Count == 1 && residentOnly[BlockId.BurntGround].SequenceEqual([new VoxelAddress(1, 10, 1)]),
        "only resident burnt cells write back, skipping non-resident cells and non-resident Dirt beneath a chunk boundary");

    // Re-burning SproutingGround (#10400) writes BurntGround over both the sprouting surface and subsurface SproutingGround.
    FireChange[] sproutingBurn =
    [
        new(new Rusty.Engine.VoxelAddress(7, 10, 2), default, default, default, Vector3.Zero, 1f, FireEvent.Burnt, (uint)BlockId.BurntGround, Solid: true, Ground: false),
        new(new Rusty.Engine.VoxelAddress(8, 10, 2), default, default, default, Vector3.Zero, 1f, FireEvent.Bared, (uint)BlockId.SproutingGround, Solid: true, Ground: true),
    ];
    Dictionary<VoxelAddress, BlockId> sproutingWorld = new()
    {
        [new(7, 10, 2)] = BlockId.SproutingGround,
        [new(7, 9, 2)] = BlockId.SproutingGround,
        [new(8, 10, 2)] = BlockId.SproutingGround,
        [new(8, 9, 2)] = BlockId.Dirt,
    };
    Dictionary<BlockId, List<VoxelAddress>> reburnt = FireWriteBack.Choose(FireWriteBack.Wanted(sproutingBurn),
        c => (ushort)sproutingWorld.GetValueOrDefault(c, BlockId.Air), allowed: 10, out int reburntConsumed);
    Check.Equal(2, reburntConsumed, "both SproutingGround burn events consumed");
    Check.That(reburnt[BlockId.BurntGround].Contains(new(7, 10, 2)) && reburnt[BlockId.BurntGround].Contains(new(7, 9, 2))
        && reburnt[BlockId.BurntGround].Contains(new(8, 10, 2)) && reburnt[BlockId.BurntGround].Contains(new(8, 9, 2)),
        "re-burning SproutingGround writes BurntGround over both surface and subsurface SproutingGround/Dirt");
}

// 4. Bagua casting content check: zero combustion transforms remain in pack.json, while all 64 hexagrams & torch formula still compile.
{
    string contentRoot = FindContentRoot();
    ChemistrySettings settings = ChemistrySettings.Parse(File.ReadAllText(Path.Combine(contentRoot, ChemistrySettings.ContentPath)));
    ChemistryPack pack = ChemistryPack.Read(File.ReadAllText(Path.Combine(contentRoot, settings.PackPath)));
    Check.Equal(0, pack.Transforms.Length, "rusty-chemistry pack.json carries zero fire/burn transforms (all fire is on engine.Fire)");
    Check.Equal(0, settings.Fires.Materials.Count, "adapter.json declares zero C# kernel burning materials");
    BaguaGrammar grammar = BaguaGrammar.Read(File.ReadAllText(Path.Combine(contentRoot, settings.Casting.GrammarPath)), pack, settings.Casting.GrammarPath);
    Check.Equal(64, grammar.Hexagrams.Length, "all 64 Bagua hexagrams still load cleanly");
    foreach (var hex in grammar.Hexagrams)
    {
        Formula compiled = grammar.Compile(hex);
        Check.That(compiled.Steps.Length > 0, $"hexagram {hex.Number} compiles to at least one step");
    }

    IReadOnlyList<Formula> formulas = Formula.ReadList(File.ReadAllText(Path.Combine(contentRoot, settings.Casting.FormulasPath)), pack, settings.Casting.FormulasPath);
    Check.That(formulas.Any(f => f.Id == "torch"), "shipped 'torch' formula still loads cleanly");

    // 4b. Delayed Bagua cadence check (R12405-2): Hexagram 3 (water over thunder) schedules 3 lightning discharges at
    //     0.5s, 1.5s, and 2.5s. Fire effects must land once per scheduled strike via Caster.Advance, never collapsed at t=0.
    int heatQ = pack.Quantity("heat");
    int moistureQ = pack.Quantity("moisture");
    int chargeQ = pack.Quantity("charge");
    int gustQ = pack.Quantity("gust");
    var hex3 = grammar.Hexagrams.Single(h => h.Number == 3);
    Formula hex3Formula = grammar.Compile(hex3);
    ChemistryField castField = new(pack, new ChemistryFieldSettings(pack.Materials[0].Id, 0.1f, 19));
    Cell origin = new(0, 0, 0);
    castField.LoadChunk(origin, new ushort[ChemistryField.ChunkSize * ChemistryField.ChunkSize * ChemistryField.ChunkSize]);
    Caster testCaster = new();
    CastTarget castTarget = new(new Cell(4, 2, 4), new Cell(4, 3, 4));
    _ = testCaster.Cast(castField, new FormulaTool(hex3Formula, pack), castTarget, CastFeel.Plain);
    Check.That(testCaster.Pending >= 3, "hexagram 3 queues delayed operations on the caster instead of applying at t=0");

    List<(double Time, CastFireEffect Effect)> landedEffects = [];
    List<CastOperation> stepLanded = [];
    for (int step = 1; step <= 30; step++)
    {
        stepLanded.Clear();
        testCaster.Advance(castField, 0.1d, stepLanded);
        foreach (CastOperation op in stepLanded)
        {
            if (CastFireBridge.FromLanded(op, heatQ, moistureQ, chargeQ) is CastFireEffect effect)
            {
                landedEffects.Add((Math.Round(testCaster.Now, 2), effect));
            }
        }
    }

    Check.Equal(3, landedEffects.Count, "hexagram 3 produces exactly 3 delayed fire strikes across 3.0s");
    Check.That(Math.Abs(landedEffects[0].Time - 0.5d) < 0.05d, $"strike 1 lands at 0.5s (got {landedEffects[0].Time})");
    Check.That(Math.Abs(landedEffects[1].Time - 1.5d) < 0.05d, $"strike 2 lands at 1.5s (got {landedEffects[1].Time})");
    Check.That(Math.Abs(landedEffects[2].Time - 2.5d) < 0.05d, $"strike 3 lands at 2.5s (got {landedEffects[2].Time})");
    Check.That(landedEffects.All(e => e.Effect.Kind == CastFireEffectKind.TorchAndFlare),
        "each landed charge discharge yields a lightning TorchAndFlare");

    // Verify Emit (heat/moisture/drain), Front (heat), and non-fire (gust) translations.
    CastFireEffect? wetEffect = CastFireBridge.FromLanded(
        new EmitOperation(new EmitterSpec(EmitterShape.Sphere(new Vector3(4.5f, 2.5f, 4.5f), 2f), moistureQ, 2f, 0f, 3f)),
        heatQ, moistureQ, chargeQ);
    Check.That(wetEffect is { Kind: CastFireEffectKind.Wet }, "moisture emit maps to Wet");
    CastFireEffect? heatFront = CastFireBridge.FromLanded(
        new FrontOperation(new Cell(4, 2, 4), heatQ, 3f, 2f, 0.1f, 10f), heatQ, moistureQ, chargeQ);
    Check.That(heatFront is { Kind: CastFireEffectKind.Flare }, "positive heat front maps to Flare");
    CastFireEffect? gustEmit = CastFireBridge.FromLanded(
        new EmitOperation(new EmitterSpec(EmitterShape.Sphere(Vector3.Zero, 2f), gustQ, 2f, 0f, 3f)),
        heatQ, moistureQ, chargeQ);
    Check.That(gustEmit is null, "non-fire quantity emits produce no engine.Fire effect");
}

// 5. Headless EngineTestHost contract check: engine.Fire creation, OpenGround SetGround, SetMatters (both paces),
//    SetWeather (wind/rain/snow), SetTorch/Flare/Wet/Sample, GrassFireLook decal lifecycle, and WorldFrame +1024 m rebase (#12604).
{
    using EngineTestHost host = EngineTestHost.Create();
    host.Call(engine =>
    {
        WorldFrame frame = new();
        using SpatialSession session = engine.Spatial.CreateSession(new SpatialSessionConfig(1d, 16u, VoxelSurfaceMode.DualContouring));
        using Fire fire = engine.Fire.Create(new FireCreateRequest(session) with { Seed = 99, OpenGround = true });
        engine.Fire.SetMatters(fire, WorldFireMatters.For(FirePace.Default));
        engine.Fire.SetMatters(fire, WorldFireMatters.For(FirePace.Wandering));
        engine.Fire.SetWeather(fire, new Vector3(2.6f, 0f, 0.4f), 0f);

        // OpenGround tile submission (16x16 = 256 columns)
        float[] heights = Enumerable.Repeat(2f, 256).ToArray();
        uint[] slots = [(uint)BlockId.Dirt];
        uint[] covers = Enumerable.Repeat((uint)BlockId.DryGrass, 256).ToArray();
        engine.Fire.SetGround(new FireGroundRequest(fire, new FireTile(0, 0), heights, slots, covers));

        engine.Fire.SetTorch(fire, 1UL, new Vector3(4.5f, 2.15f, 4.5f), 35_000f);
        engine.Fire.Flare(fire, new Vector3(4.5f, 2.15f, 4.5f), new Vector3(0.6f, 0.6f, 0.6f), 45_000f);
        engine.Fire.Wet(fire, new Vector3(8.5f, 2.15f, 4.5f), new Vector3(1.5f, 1.0f, 1.5f), 2.0f);
        _ = engine.Fire.Sample(fire, new Vector3(4.5f, 2.5f, 4.5f));
        _ = engine.Fire.Read(fire);
        _ = engine.Fire.ReadBurning(fire);

        // Exercise GrassFireLook (GPU FirePresentation + burning/charred/burnt ground decals + scarred handoff + ClearBurntGroundDecals + origin rebase).
        bool fogVolumeFlag = true;
        HashSet<VoxelAddress> scarredCells = [];
        using GrassFireLook look = new(engine, frame, on => fogVolumeFlag = on, scarredCells.Contains);
        look.Bind(fire, session);
        Check.That(!fogVolumeFlag, "GPU FirePresentation keeps outdoor volumetric fog volumes off");

        FireChange[] synthetic =
        [
            new(new Rusty.Engine.VoxelAddress(4, 1, 4), default, default, default, new Vector3(4.5f, 1.5f, 4.5f), 1f, FireEvent.Caught, (uint)BlockId.DryGrass, Solid: true, Ground: false),
            new(new Rusty.Engine.VoxelAddress(6, 2, 4), default, default, default, new Vector3(6.5f, 2.5f, 4.5f), 1f, FireEvent.Charred, WorldFireMatters.CharredTimberSlot, Solid: true, Ground: false),
            new(new Rusty.Engine.VoxelAddress(3, 1, 4), default, default, default, new Vector3(3.5f, 1.5f, 4.5f), 1f, FireEvent.Burnt, (uint)BlockId.BurntGround, Solid: true, Ground: false),
            new(new Rusty.Engine.VoxelAddress(5, 1, 4), default, default, default, new Vector3(5.5f, 1.5f, 4.5f), 1f, FireEvent.Burnt, (uint)BlockId.BurntGround, Solid: true, Ground: false),
        ];
        look.Observe(synthetic, new Vector3(4f, 2f, 4f));
        look.Tick(0.1);
        Check.Equal(1, look.BurningDecals, "Caught event places a burning ground decal");
        Check.Equal(1, look.CharredTimberDecals, "Charred event places a charred timber decal");
        Check.Equal(3, look.BurntDecals, "burnt ground + charred timber decals occupy burnt decal pool");

        // ClearBurntGroundDecals immediately releases a ground decal when BurnScars transitions a cell without touching timber char.
        look.ClearBurntGroundDecals([new VoxelAddress(5, 1, 4)]);
        Check.Equal(2, look.BurntDecals, "ClearBurntGroundDecals removes targeted ground burnt decal immediately");
        Check.Equal(1, look.CharredTimberDecals, "ClearBurntGroundDecals leaves charred timber decals intact");

        // Cooling expiry releases ground decal cleanly when scarred() matches (e.g. BurntGround or SproutingGround).
        scarredCells.Add(new VoxelAddress(3, 1, 4));
        look.Tick(26.0);
        Check.Equal(1, look.BurntDecals, "cooling expiry releases ground decal once terrain holds burnt or sprouting scar block");
        Check.Equal(1, look.CharredTimberDecals, "timber char decal remains after ground scar handoff");

        // WorldFrame +1024 m origin rebase (#12604): decals re-anchor and FirePresentation recreates cleanly.
        using (WorldOriginPrepared prepared = engine.WorldOrigin.Prepare(new WorldOriginPrepareRequest(
            session, 1024, 0, 0, Array.Empty<WorldOriginEntityRow>())))
        {
            _ = engine.WorldOrigin.Commit(new WorldOriginCommitRequest(prepared));
        }

        frame.Commit(1024, 0, 0);
        look.Tick(0.1);
        Check.Equal(1, look.RebaseCount, "GrassFireLook handles WorldFrame.Rebased cleanly");
        Check.Equal(1, look.BurningDecals, "burning decals remain tracked across rebase");
        Check.Equal(1, look.CharredTimberDecals, "charred timber decals remain tracked across rebase");

        // Burnt timber clears its charred timber decal.
        FireChange[] timberGone =
        [
            new(new Rusty.Engine.VoxelAddress(6, 2, 4), default, default, default, new Vector3(6.5f - 1024f, 2.5f, 4.5f), 1f, FireEvent.Burnt, 0, Solid: false, Ground: false),
        ];
        look.Observe(timberGone, new Vector3(4f, 2f, 4f));
        Check.Equal(0, look.CharredTimberDecals, "Burnt timber removes its charred timber decal");

        engine.Fire.RemoveTorch(fire, 1UL);
        look.Hide();
        Check.Equal(0, look.BurningDecals, "Hide clears all fire decals");
        Check.Equal(0, look.BurntDecals, "Hide clears all burnt/char decals");
    });
}

// 6. Pure IndoorSmokeRules policy checks (#12339): thermal materials, OpenSlots, overworld structure fitting, cave bounds, weather coupling.
{
    Check.That(IndoorSmokeMaterials.All.Any(m => m.MaterialSlot == (uint)BlockId.Planks && m.Conductivity > 0f && m.HeatCapacity > 0f),
        "Planks has wood thermal properties");
    Check.That(IndoorSmokeMaterials.All.Any(m => m.MaterialSlot == (uint)BlockId.Log && m.Conductivity > 0f),
        "Log has wood thermal properties");
    Check.That(IndoorSmokeMaterials.All.Any(m => m.MaterialSlot == (uint)BlockId.Glass && m.Conductivity > 0f),
        "Glass has thermal properties");
    Check.That(IndoorSmokeMaterials.All.Any(m => m.MaterialSlot == (uint)BlockId.Stone && m.Conductivity > 0f),
        "Stone has thermal properties");
    Check.That(IndoorSmokeMaterials.All.Any(m => m.MaterialSlot == (uint)BlockId.SproutingGround && m.Conductivity > 0f && m.HeatCapacity > 0f),
        "SproutingGround has earth thermal properties in IndoorSmokeMaterials");
    Check.That(IndoorSmokeMaterials.OpenSlots.Contains((uint)BlockId.TreeCore),
        "TreeCore is in OpenSlots so exterior trees do not seal doorways");
    Check.That(IndoorSmokeMaterials.IsStructuralBurnBlock(BlockId.Planks)
        && IndoorSmokeMaterials.IsStructuralBurnBlock(BlockId.Log)
        && IndoorSmokeMaterials.IsStructuralBurnBlock(BlockId.Glass)
        && !IndoorSmokeMaterials.IsStructuralBurnBlock(BlockId.DryGrass),
        "only structural blocks trigger automatic indoor VoxelPlace");

    // Structure cluster fitting: a 6x4x6 cabin at (10..15, 20..23, 10..15) gets enclosed with 4 m outdoor margin.
    IndoorSmokeBox fitted = IndoorSmokeBox.ForOverworldPoint(12, 21, 12, cell =>
        cell.X is >= 10 and <= 15 && cell.Y is >= 20 and <= 23 && cell.Z is >= 10 and <= 15
            ? (ushort)BlockId.Planks
            : (ushort)BlockId.Air);
    Check.Equal(IndoorSmokeDefaults.SubdivideMetreVoxel, fitted.Subdivide, "1 m voxels use Subdivide=4 (25 cm fine voxels)");
    Check.Equal(IndoorSmokeDefaults.CellFineVoxels, fitted.Cell, "1 m voxels use Cell=4 (1 m smoke cells)");
    Check.That(fitted.MinX <= 10 - IndoorSmokeDefaults.OverworldOutdoorMarginVoxels
        && fitted.MinX + fitted.SizeX >= 16 + IndoorSmokeDefaults.OverworldOutdoorMarginVoxels,
        "fitted overworld box includes outdoor margin on X");
    Check.That(fitted.MinZ <= 10 - IndoorSmokeDefaults.OverworldOutdoorMarginVoxels
        && fitted.MinZ + fitted.SizeZ >= 16 + IndoorSmokeDefaults.OverworldOutdoorMarginVoxels,
        "fitted overworld box includes outdoor margin on Z");
    Check.That(fitted.ContainsVoxel(12, 21, 12), "fitted box contains anchor voxel");

    // R12339-2 offset anchor case: anchor at (0, 1, 0) with 4 planks at x=8, y=1, z=0..3 and no other envelope blocks.
    // The fitted box MUST still contain the anchor (0, 1, 0) with emission margin so puffs/sources land inside and are found again.
    IndoorSmokeBox offsetFitted = IndoorSmokeBox.ForOverworldPoint(0, 1, 0, cell =>
        cell.X == 8 && cell.Y == 1 && cell.Z is >= 0 and <= 3
            ? (ushort)BlockId.Planks
            : (ushort)BlockId.Air);
    Check.That(offsetFitted.ContainsVoxel(0, 1, 0),
        $"R12339-2 offset anchor (0,1,0) must lie inside fitted box (got min={offsetFitted.MinX},{offsetFitted.MinY},{offsetFitted.MinZ} size={offsetFitted.SizeX}x{offsetFitted.SizeY}x{offsetFitted.SizeZ})");
    Check.That(offsetFitted.ContainsWithMargin(0, 1, 0, IndoorSmokeDefaults.AnchorEmissionMarginVoxels),
        "R12339-2 offset anchor keeps emission margin inside fitted box");
    Check.That(offsetFitted.ContainsSessionPoint(new Vector3(0.5f, 1.5f, 0.5f), TerrainConstants.VoxelSize),
        "R12339-2 offset anchor point is found by ContainsSessionPoint");
    Check.That(offsetFitted.SizeX <= IndoorSmokeDefaults.OverworldMaxHorizontal
        && offsetFitted.SizeY <= IndoorSmokeDefaults.OverworldMaxVertical
        && offsetFitted.SizeZ <= IndoorSmokeDefaults.OverworldMaxHorizontal,
        "R12339-2 fitted box stays within overworld dimension caps");

    // Edge-clamp case: dense structure spanning full scan radius [-10..10] with anchor at (0, 1, 0) still preserves anchor + margin.
    IndoorSmokeBox wideClamped = IndoorSmokeBox.ForOverworldPoint(0, 1, 0, cell =>
        (cell.X == -10 || cell.X == 10) && cell.Y is >= -4 and <= 10 && cell.Z is >= -10 and <= 10
            ? (ushort)BlockId.Planks
            : (ushort)BlockId.Air);
    Check.That(wideClamped.ContainsWithMargin(0, 1, 0, IndoorSmokeDefaults.AnchorEmissionMarginVoxels),
        "wide-structure clamped box preserves anchor and emission margin");
    Check.That(wideClamped.SizeX <= IndoorSmokeDefaults.OverworldMaxHorizontal
        && wideClamped.SizeY <= IndoorSmokeDefaults.OverworldMaxVertical
        && wideClamped.SizeZ <= IndoorSmokeDefaults.OverworldMaxHorizontal,
        "wide-structure clamped box respects max dimensions");

    // Cave chamber bounds clamping.
    Vector3 caveOrigin = new(0f, -2048f, 0f);
    IndoorSmokeBox caveBox = IndoorSmokeBox.ForCavePoint(caveOrigin + new Vector3(10f, 4f, 10f), 1.0,
        (caveOrigin, caveOrigin + new Vector3(32f, 16f, 32f)));
    Check.That(caveBox.MinX >= 0 && caveBox.MinY >= -2048 && caveBox.MinZ >= 0, "cave box clamps to separate-space min bounds");
    Check.That(caveBox.MinX + caveBox.SizeX <= 32 && caveBox.MinY + caveBox.SizeY <= -2048 + 16 && caveBox.MinZ + caveBox.SizeZ <= 32,
        "cave box clamps to separate-space max bounds");
    Check.That(caveBox.ContainsSessionPoint(caveOrigin + new Vector3(10f, 4f, 10f), 1.0), "cave box contains anchor point");

    // Weather warmth delta coupling.
    WorldFireWeather coldBreeze = WorldFireWeather.From(0.5, 0.5, Vector2.UnitX, 0.0);
    IndoorSmokeWeather indoorWeather = IndoorSmokeWeather.From(coldBreeze, coldChannel: 0.75);
    Check.That(indoorWeather.Wind.X > 3.5f && indoorWeather.WarmthKelvin > 10f && indoorWeather.RainMmPerHour > 15f,
        "indoor weather maps wind, cold-driven warmth delta, and rain cleanly");
}

// 7. Headless EngineTestHost contract checks for engine.VoxelPlace + engine.Smoke + engine.Fire.SetPlaces (#12339):
//    two-room enclosure pocket reading, doorway opening re-read, Fire.SetPlaces wiring, SmokePresentation,
//    cave separate-session place + clean disposal, and WorldOrigin +1024 m rebase stability.
{
    using EngineTestHost host = EngineTestHost.Create();
    SpatialSession? overworldSession = null;
    VoxelPlace? housePlace = null;
    Fire? houseFire = null;
    SmokePresentation? houseDrift = null;

    try
    {
        host.Call(engine =>
        {
            overworldSession = engine.Spatial.CreateSession(new SpatialSessionConfig(1d, 16u, VoxelSurfaceMode.GreedyCubes));
            // Build a two-room timber cabin (x: 0..10, y: 0..4, z: 0..6) with an interior solid partition wall at x=5.
            // Room A interior: x=1..4, y=1..3, z=1..5. Room B interior (sealed adjacent room): x=6..9, y=1..3, z=1..5.
            List<VoxelEdit> edits = [];
            for (long z = 0; z <= 6; z++)
            {
                for (long y = 0; y <= 4; y++)
                {
                    for (long x = 0; x <= 10; x++)
                    {
                        bool shell = x is 0 or 10 || y is 0 or 4 || z is 0 or 6;
                        bool partition = x == 5;
                        if (shell || partition)
                        {
                            uint slot = (y == 0) ? (uint)BlockId.Stone : (uint)BlockId.Planks;
                            edits.Add(new VoxelEdit(0, VoxelEditKind.Set, new Rusty.Engine.VoxelAddress(x, y, z), slot));
                        }
                    }
                }
            }

            engine.Voxel.ApplyEdits(new VoxelEditTransaction(overworldSession, edits.ToArray()));

            // Create bounded VoxelPlace around the cabin with 3 m outdoor margin and Subdivide=4, Cell=4 (1 m cells).
            IndoorSmokeBox box = new(-3, -1, -3, 17, 8, 13, IndoorSmokeDefaults.SubdivideMetreVoxel, IndoorSmokeDefaults.CellFineVoxels);
            housePlace = engine.VoxelPlace.Create(new VoxelPlaceCreateRequest(
                overworldSession, box.MinVoxel, box.SizeX, box.SizeY, box.SizeZ,
                box.Cell, box.Subdivide, IndoorSmokeMaterials.OpenSlots));
            engine.VoxelPlace.SetWeather(housePlace, new Vector3(3f, 0f, 0f), warmth: 10f, rain: 0f);
            engine.Smoke.SetMaterials(new SmokeMaterialsRequest(housePlace, IndoorSmokeMaterials.All));
            engine.Smoke.SetPolicy(new SmokePolicyRequest(housePlace, IndoorSmokeDefaults.SmokeHalfLifeSeconds));
            engine.Smoke.Show(housePlace, ProductIds.IndoorSmokeFogRegionBase, IndoorSmokeLooks.Overworld);
            houseDrift = new SmokePresentation(engine, housePlace, IndoorSmokeLooks.Drift(ProductIds.IndoorSmokePresentationBase));

            // Wire engine.Fire.SetPlaces to the timber cabin place (no manual SmokeSource/Puff masking Fire coupling).
            houseFire = engine.Fire.Create(new FireCreateRequest(overworldSession) with { Seed = 42, OpenGround = false });
            engine.Fire.SetMatters(houseFire, WorldFireMatters.For(FirePace.Wandering));
            engine.Fire.SetPlaces(houseFire, housePlace);
            engine.Fire.SetTorch(houseFire, 1UL, new Vector3(2.5f, 1.5f, 3.5f), 25_000f);
            engine.Fire.Flare(houseFire, new Vector3(2.5f, 1.5f, 3.5f), new Vector3(0.6f, 0.6f, 0.6f), 45_000f);
        });

        // Wait for the VoxelPlace reader worker to complete its initial reading of the two-room cabin.
        VoxelPlaceReadout initialRead = default;
        for (int attempt = 0; attempt < 200; attempt++)
        {
            initialRead = host.Call(engine => engine.VoxelPlace.Read(housePlace!));
            if (initialRead.Reads >= 1)
            {
                break;
            }

            Thread.Sleep(5);
        }

        Check.That(initialRead.Reads >= 1, $"VoxelPlace completed initial reading (reads={initialRead.Reads})");
        Check.That(initialRead.Pockets > 0 && initialRead.Openings > 0,
            $"VoxelPlace discovered air pockets and openings (pockets={initialRead.Pockets}, openings={initialRead.Openings})");
        Check.That(MathF.Abs(initialRead.CellSize - 1f) < 0.05f,
            $"Subdivide=4, Cell=4 yields 1.0 m smoke cells (got {initialRead.CellSize:F2} m)");

        // Verify query surfaces (Sample, ReadRoom, ReadAlong, Read, ReadLeaving, SmokePresentation.Update).
        host.Call(engine =>
        {
            SmokeSample roomACeiling = engine.Smoke.Sample(housePlace!, new Vector3(2.5f, 3.4f, 3.5f));
            SmokeSample roomB = engine.Smoke.Sample(housePlace!, new Vector3(7.5f, 2.5f, 3.5f));
            Check.That(roomACeiling.Inside && !roomACeiling.Solid, "Room A ceiling sample is inside air");
            Check.That(roomB.Inside && !roomB.Solid, "Room B interior sample is inside air");
            SmokeSample wallSample = engine.Smoke.Sample(housePlace!, new Vector3(5.5f, 2.5f, 3.5f));
            Check.That(wallSample.Inside && wallSample.Solid, "solid plank partition wall reads as solid");

            SmokeRoom roomARead = engine.Smoke.ReadRoom(new SmokeRoomRequest(housePlace!, new Vector3(1.1f, 1.1f, 1.1f), new Vector3(4.9f, 3.9f, 5.9f)));
            Check.That(roomARead.Volume > 30f, $"Room A air volume is ~60 m3 (got {roomARead.Volume:F1} m3)");

            SmokeLine acrossRoomA = engine.Smoke.ReadAlong(new SmokeLineRequest(housePlace!, new Vector3(1.5f, 2.5f, 1.5f), new Vector3(4.5f, 2.5f, 5.5f)));
            Check.That(acrossRoomA.Seen >= 0f && acrossRoomA.Seen <= 1f, $"ReadAlong transmittance is normalized (got {acrossRoomA.Seen:F3})");

            _ = engine.Smoke.Read(housePlace!);
            _ = engine.Smoke.ReadLeaving(housePlace!);
            houseDrift!.Update(0.2f, new Vector3(3f, 0f, 0f));
        });

        // Open a doorway in Room A's west outer wall (x=0, y=1..2, z=3) and verify VoxelPlace re-reads the edit cleanly.
        ulong readsBeforeDoor = initialRead.Reads;
        uint openingsBeforeDoor = initialRead.Openings;
        host.Call(engine =>
        {
            engine.Voxel.ApplyEdits(new VoxelEditTransaction(overworldSession!, new VoxelEdit[]
            {
                new(0, VoxelEditKind.Clear, new Rusty.Engine.VoxelAddress(0, 1, 3), 0),
                new(0, VoxelEditKind.Clear, new Rusty.Engine.VoxelAddress(0, 2, 3), 0),
            }));
            // Puff nudges an immediate re-read without waiting for the debounce timer.
            engine.Smoke.Puff(housePlace!, new SmokePuff(new Vector3(2.5f, 2.5f, 3.5f), new Vector3(0.5f), 5f, 10_000f));
        });

        VoxelPlaceReadout afterDoor = default;
        for (int attempt = 0; attempt < 200; attempt++)
        {
            afterDoor = host.Call(engine => engine.VoxelPlace.Read(housePlace!));
            if (afterDoor.Reads > readsBeforeDoor)
            {
                break;
            }

            Thread.Sleep(5);
        }

        Check.That(afterDoor.Reads > readsBeforeDoor,
            $"opening a doorway triggers incremental VoxelPlace re-read ({readsBeforeDoor} -> {afterDoor.Reads})");
        Check.That(afterDoor.Openings > openingsBeforeDoor,
            $"opening a doorway increases VoxelPlace openings ({openingsBeforeDoor} -> {afterDoor.Openings})");

        // Overworld WorldOrigin +1024 m rebase: VoxelPlace shifts its local frame cleanly with no crashes or stale handles.
        host.Call(engine =>
        {
            WorldFrame frame = new();
            using (WorldOriginPrepared prepared = engine.WorldOrigin.Prepare(new WorldOriginPrepareRequest(
                overworldSession!, 1024, 0, 0, Array.Empty<WorldOriginEntityRow>())))
            {
                _ = engine.WorldOrigin.Commit(new WorldOriginCommitRequest(prepared));
            }

            frame.Commit(1024, 0, 0);
            Vector3 roomALocalAfterRebase = frame.ToLocal(2.5, 2.5, 3.5);
            SmokeSample rebasedSample = engine.Smoke.Sample(housePlace!, roomALocalAfterRebase);
            Check.That(rebasedSample.Inside && !rebasedSample.Solid,
                $"VoxelPlace sample at rebased local coords {roomALocalAfterRebase} stays inside Room A air");
            SmokeSample rebasedWall = engine.Smoke.Sample(housePlace!, frame.ToLocal(5.5, 2.5, 3.5));
            Check.That(rebasedWall.Inside && rebasedWall.Solid,
                "VoxelPlace partition wall stays solid at rebased local coords");
            houseDrift!.Update(0.2f, new Vector3(3f, 0f, 0f));
        });

        // R12339-1: Separate cave/dungeon session with its own session-matched engine.Fire + VoxelPlace via SetPlaces,
        // zero manual SmokeSource/SmokePuff injections, FirePresentation, and strict detach+dispose ordering before session close.
        SpatialSession? caveSession = null;
        VoxelPlace? cavePlace = null;
        Fire? caveFire = null;
        FirePresentation? caveFirePresentation = null;
        try
        {
            const long caveY0 = -2048;
            host.Call(engine =>
            {
                caveSession = engine.Spatial.CreateSession(new SpatialSessionConfig(1d, 16u, VoxelSurfaceMode.GreedyCubes));
                List<VoxelEdit> rockAndFuel = [];
                for (long z = 0; z <= 10; z++)
                {
                    for (long y = 0; y <= 6; y++)
                    {
                        for (long x = 0; x <= 10; x++)
                        {
                            bool rockWall = x is 0 or 10 || y is 0 or 6 || z is 0 or 10;
                            if (rockWall)
                            {
                                rockAndFuel.Add(new VoxelEdit(0, VoxelEditKind.Set, new Rusty.Engine.VoxelAddress(x, caveY0 + y, z), (uint)BlockId.CaveLimestone));
                            }
                        }
                    }
                }

                // Burnable cave campfire logs on the floor.
                rockAndFuel.Add(new VoxelEdit(0, VoxelEditKind.Set, new Rusty.Engine.VoxelAddress(5, caveY0 + 1, 5), (uint)BlockId.Log));
                rockAndFuel.Add(new VoxelEdit(0, VoxelEditKind.Set, new Rusty.Engine.VoxelAddress(6, caveY0 + 1, 5), (uint)BlockId.Log));
                engine.Voxel.ApplyEdits(new VoxelEditTransaction(caveSession, rockAndFuel.ToArray()));

                IndoorSmokeBox caveBox = IndoorSmokeBox.ForCavePoint(new Vector3(5.5f, caveY0 + 2.5f, 5.5f), 1.0,
                    (new Vector3(0f, caveY0, 0f), new Vector3(11f, caveY0 + 7f, 11f)));
                cavePlace = engine.VoxelPlace.Create(new VoxelPlaceCreateRequest(
                    caveSession, caveBox.MinVoxel, caveBox.SizeX, caveBox.SizeY, caveBox.SizeZ,
                    caveBox.Cell, caveBox.Subdivide, IndoorSmokeMaterials.OpenSlots));
                engine.Smoke.SetMaterials(new SmokeMaterialsRequest(cavePlace, IndoorSmokeMaterials.All));
                engine.Smoke.SetPolicy(new SmokePolicyRequest(cavePlace, IndoorSmokeDefaults.SmokeHalfLifeSeconds));
                engine.Smoke.Show(cavePlace, ProductIds.IndoorSmokeFogRegionBase + 1u, IndoorSmokeLooks.Underground);

                caveFire = engine.Fire.Create(new FireCreateRequest(caveSession) with { Seed = 77, OpenGround = false });
                engine.Fire.SetMatters(caveFire, WorldFireMatters.For(FirePace.Wandering));
                engine.Fire.SetPlaces(caveFire, cavePlace);
                caveFirePresentation = new FirePresentation(engine, caveFire, new FireLook
                {
                    Open = false,
                    FirstId = ProductIds.SeparateFirePresentationBase,
                    Lamps = 4,
                    ShadowedLamps = 1,
                    LampReach = 12f,
                    Height = 1.0f,
                    Session = caveSession,
                    VoxelSize = 1f,
                }, seed: 2);
                engine.Fire.SetTorch(caveFire, 1UL, new Vector3(5.5f, caveY0 + 1.8f, 5.5f), 35_000f);
                engine.Fire.Flare(caveFire, new Vector3(5.5f, caveY0 + 1.8f, 5.5f), new Vector3(0.8f), 80_000f);
            });

            VoxelPlaceReadout caveRead = default;
            for (int attempt = 0; attempt < 200; attempt++)
            {
                caveRead = host.Call(engine => engine.VoxelPlace.Read(cavePlace!));
                if (caveRead.Reads >= 1)
                {
                    break;
                }

                Thread.Sleep(5);
            }

            Check.That(caveRead.Reads >= 1 && caveRead.Pockets > 0,
                $"separate cave VoxelPlace read chamber geometry cleanly (reads={caveRead.Reads}, pockets={caveRead.Pockets})");

            host.Call(engine =>
            {
                SmokeSample caveAir = engine.Smoke.Sample(cavePlace!, new Vector3(5.5f, caveY0 + 4.5f, 5.5f));
                SmokeSample caveWall = engine.Smoke.Sample(cavePlace!, new Vector3(0.5f, caveY0 + 3.5f, 5.5f));
                Check.That(caveAir.Inside && !caveAir.Solid, "cave chamber upper air sample is inside air");
                Check.That(caveWall.Inside && caveWall.Solid, "cave limestone wall reads as solid");
                caveFirePresentation!.Update(0.1f);
                _ = engine.Fire.Read(caveFire!);
                _ = engine.Smoke.Read(cavePlace!);
            });
        }
        finally
        {
            host.Call(engine =>
            {
                // Strict R12339-1 teardown order: detach places from caveFire -> dispose presentation -> dispose caveFire -> hide & dispose cavePlace -> dispose caveSession.
                if (caveFire is not null)
                {
                    engine.Fire.SetPlaces(caveFire);
                }

                caveFirePresentation?.Dispose();
                caveFire?.Dispose();
                if (cavePlace is not null)
                {
                    engine.Smoke.Hide(cavePlace);
                    cavePlace.Dispose();
                }

                caveSession?.Dispose();
            });
        }

        // R12339-2 EngineTestHost verification: offset anchor (0,1,0) beside 4 planks at x=8, y=1, z=0..3 creates a VoxelPlace that contains (0.5, 1.5, 0.5).
        host.Call(engine =>
        {
            using SpatialSession offsetSession = engine.Spatial.CreateSession(new SpatialSessionConfig(1d, 16u, VoxelSurfaceMode.GreedyCubes));
            VoxelEdit[] planks =
            [
                new(0, VoxelEditKind.Set, new Rusty.Engine.VoxelAddress(8, 1, 0), (uint)BlockId.Planks),
                new(0, VoxelEditKind.Set, new Rusty.Engine.VoxelAddress(8, 1, 1), (uint)BlockId.Planks),
                new(0, VoxelEditKind.Set, new Rusty.Engine.VoxelAddress(8, 1, 2), (uint)BlockId.Planks),
                new(0, VoxelEditKind.Set, new Rusty.Engine.VoxelAddress(8, 1, 3), (uint)BlockId.Planks),
            ];
            engine.Voxel.ApplyEdits(new VoxelEditTransaction(offsetSession, planks));
            IndoorSmokeBox offsetBox = IndoorSmokeBox.ForOverworldPoint(0, 1, 0, cell =>
                cell.X == 8 && cell.Y == 1 && cell.Z is >= 0 and <= 3 ? (ushort)BlockId.Planks : (ushort)BlockId.Air);
            using VoxelPlace offsetPlace = engine.VoxelPlace.Create(new VoxelPlaceCreateRequest(
                offsetSession, offsetBox.MinVoxel, offsetBox.SizeX, offsetBox.SizeY, offsetBox.SizeZ,
                offsetBox.Cell, offsetBox.Subdivide, IndoorSmokeMaterials.OpenSlots));
            engine.Smoke.Puff(offsetPlace, new SmokePuff(new Vector3(0.5f, 1.5f, 0.5f), new Vector3(0.5f), 10f, 20_000f));
            SmokeSample anchorSample = engine.Smoke.Sample(offsetPlace, new Vector3(0.5f, 1.5f, 0.5f));
            Check.That(anchorSample.Inside && !anchorSample.Solid,
                "R12339-2 offset anchor point (0.5, 1.5, 0.5) is inside the created VoxelPlace");
        });
    }
    finally
    {
        host.Call(engine =>
        {
            if (houseFire is not null)
            {
                engine.Fire.SetPlaces(houseFire);
                houseFire.Dispose();
            }

            houseDrift?.Dispose();
            if (housePlace is not null)
            {
                engine.Smoke.Hide(housePlace);
                housePlace.Dispose();
            }

            overworldSession?.Dispose();
        });
    }
}

Console.WriteLine("Chemistry / engine.Fire / engine.Smoke checks passed.");

// 8. Black-powder smoke, all 18 firearm specs, ReadAlong sight-blocking, +1024 m Shift, PowderSmokeCodec round-trip & Restore (#12436).
{
    // 8a. Every firearm in WeaponCatalog maps to a valid non-zero PowderWeaponSpec; every non-firearm maps to none.
    WeaponDefinition[] firearms = [.. WeaponCatalog.All.Where(w => WeaponCatalog.IsFirearm(w.Id))];
    WeaponDefinition[] nonFirearms = [.. WeaponCatalog.All.Where(w => !WeaponCatalog.IsFirearm(w.Id))];
    Check.Equal(18, firearms.Length, "WeaponCatalog defines all 18 black-powder firearms");
    Check.Equal(firearms.Length, PowderWeaponSpecs.All.Count, "PowderWeaponSpecs covers every firearm 1-to-1");
    foreach (WeaponDefinition firearm in firearms)
    {
        Check.That(PowderWeaponSpecs.TryGet(firearm.Id, out PowderWeaponSpec spec), $"firearm '{firearm.Id}' has a powder spec");
        Check.That(spec.BarrelGrams > 0f && spec.FlashSizeMetres > 0f && spec.SparkCount > 0u && spec.MuzzleForwardMetres > 0f && spec.IndoorHeatJoules > 0f,
            $"firearm '{firearm.Id}' has valid non-zero powder/flash/spark/heat spec");
    }

    foreach (WeaponDefinition melee in nonFirearms)
    {
        Check.That(!PowderWeaponSpecs.TryGet(melee.Id, out _), $"non-firearm '{melee.Id}' has no powder spec");
    }

    // Flintlocks (including Naval Brass Blunderbuss) have priming pan + delayed barrel ignition; percussion/revolver/pepperbox do not.
    foreach (string flintId in new[] { WeaponCatalog.FlintlockPistolId, WeaponCatalog.DuelingPistolId, WeaponCatalog.FlintlockMusketId, WeaponCatalog.KentuckyRifleId, WeaponCatalog.BrassBlunderbussId })
    {
        Check.That(PowderWeaponSpecs.TryGet(flintId, out PowderWeaponSpec flint) && flint.HasFlintlockPan && flint.PanGrams > 0f && flint.PanDelaySeconds > 0f,
            $"flintlock '{flintId}' specifies priming pan puff + delayed barrel discharge");
    }

    foreach (string capId in new[] { WeaponCatalog.PercussionPistolId, WeaponCatalog.PercussionRifleId, WeaponCatalog.RifledMusketId, WeaponCatalog.PercussionRevolverId, WeaponCatalog.PepperboxRevolverId, WeaponCatalog.PocketDerringerId, WeaponCatalog.CoachGunId })
    {
        Check.That(PowderWeaponSpecs.TryGet(capId, out PowderWeaponSpec cap) && !cap.HasFlintlockPan,
            $"percussion/revolver arm '{capId}' fires crisply without a flintlock pan delay");
    }

    // Scatter arms fan out across multiple plume lobes with heavier charges.
    foreach (string scatterId in new[] { WeaponCatalog.BrassBlunderbussId, WeaponCatalog.DoubleBarrelFowlerId, WeaponCatalog.CoachGunId })
    {
        Check.That(PowderWeaponSpecs.TryGet(scatterId, out PowderWeaponSpec scatter) && scatter.Ignition == PowderIgnitionKind.Scatter && scatter.PlumeLobes >= 2 && scatter.BarrelGrams >= 11f,
            $"scatter arm '{scatterId}' emits a broad multi-lobe heavy powder plume");
    }

    // 8b. Headless EngineTestHost contract for engine.PowderSmoke: pre-warm, Fire, ReadAlong sight blocking, +1024 m Shift, Read -> Codec -> Restore across changed WorldFrame origin.
    using EngineTestHost powderHost = EngineTestHost.Create();
    powderHost.Call(engine =>
    {
        engine.PowderSmoke.SetPolicy(new PowderSmokePolicy(
            PowderSmokeRules.DefaultHidesPerGram,
            PowderSmokeRules.DefaultHalfLifeSeconds,
            PowderSmokeRules.DefaultMostClouds));
        engine.PowderSmoke.SetLook(default);
        engine.PowderSmoke.Clear();

        Vector3 eyes = new(0f, 1.5f, 0f);
        Vector3 target = new(0f, 1.5f, -12f);
        float clearSeen = engine.PowderSmoke.ReadAlong(eyes, target);
        Check.That(clearSeen > 0.99f && !PowderSmokeRules.HidesTarget(clearSeen),
            $"open air starts clear before firing (seen={clearSeen:F3})");

        // Fire a dense black-powder charge + musket bank directly across the sightline at z = -5 m.
        PowderShot[] volley =
        [
            new(new Vector3(0f, 1.4f, -5f), Vector3.Zero, PowderSmokeRules.ChargeGramsForRadius(2f), 1.4f),
            new(new Vector3(-1f, 1.4f, -5f), -Vector3.UnitZ, 9.5f, 1.4f),
            new(new Vector3(1f, 1.4f, -5f), -Vector3.UnitZ, 9.5f, 1.4f),
        ];
        engine.PowderSmoke.Fire(new PowderShotsRequest(volley));

        // Step a few ticks so clouds expand & jet out across the sightline.
        ReadOnlyMemory<PowderSmokeCloud> afterFire = engine.PowderSmoke.Read();
        Check.That(afterFire.Length >= 3, $"firing created powder smoke clouds (count={afterFire.Length})");
        float blockedSeen = engine.PowderSmoke.ReadAlong(eyes, target);
        Check.That(blockedSeen < clearSeen && PowderSmokeRules.HidesTarget(blockedSeen),
            $"dense black-powder smoke blocks line of sight below {PowderSmokeRules.SightHiddenBelow:F2} (seen={blockedSeen:F3})");

        // WorldFrame +1024 m origin rebase shift: clouds and ReadAlong move together by (-1024, 0, 0).
        Vector3 shiftOffset = new(-1024f, 0f, 0f);
        Vector3 beforeFirstPos = afterFire.Span[0].At;
        engine.PowderSmoke.Shift(shiftOffset);
        ReadOnlyMemory<PowderSmokeCloud> afterShift = engine.PowderSmoke.Read();
        Check.Equal(afterFire.Length, afterShift.Length, "PowderSmoke.Shift preserves every cloud");
        Check.That(Vector3.Distance(afterShift.Span[0].At, beforeFirstPos + shiftOffset) < 1e-3f,
            $"PowderSmoke.Shift moves cloud position by {shiftOffset} (got {afterShift.Span[0].At} vs {beforeFirstPos + shiftOffset})");
        float shiftedSeen = engine.PowderSmoke.ReadAlong(eyes + shiftOffset, target + shiftOffset);
        Check.That(PowderSmokeRules.HidesTarget(shiftedSeen),
            $"shifted sightline remains occluded after +1024 m origin rebase (seen={shiftedSeen:F3})");
        float oldSpotSeen = engine.PowderSmoke.ReadAlong(eyes, target);
        Check.That(oldSpotSeen > 0.99f, $"pre-shift coordinates are clear once clouds shifted away (seen={oldSpotSeen:F3})");

        // Save/restore round-trip through PowderSmokeCodec across a DIFFERENT WorldFrame origin.
        WorldFrame saveFrame = new();
        saveFrame.Commit(1024, 0, 0);
        SaveIdentity saveId = new(1u, 0x12436UL);
        PowderSmokeCodec codec = new(saveId);
        SavedPowderCloud[] serialized = [.. afterShift.ToArray().Select(c => SavedPowderCloud.FromLocal(c, saveFrame))];
        byte[] payload = codec.Encode(serialized);
        IReadOnlyList<SavedPowderCloud> decoded = codec.Decode(payload);
        Check.Equal(serialized.Length, decoded.Count, "PowderSmokeCodec round-trips every saved cloud");

        engine.PowderSmoke.Clear();
        Check.Equal(0, engine.PowderSmoke.Read().Length, "PowderSmoke.Clear empties all clouds");
        Check.That(engine.PowderSmoke.ReadAlong(eyes + shiftOffset, target + shiftOffset) > 0.99f,
            "clearing smoke restores clear sightline");

        WorldFrame reloadFrame = new();
        reloadFrame.Commit(2048, 0, 0);
        PowderSmokeCloud[] restored = [.. decoded.Select(c => c.ToLocal(reloadFrame))];
        engine.PowderSmoke.Restore(new PowderSmokeCloudsRequest(restored));
        ReadOnlyMemory<PowderSmokeCloud> afterRestore = engine.PowderSmoke.Read();
        Check.Equal(afterShift.Length, afterRestore.Length, "PowderSmoke.Restore reinstates all saved clouds");
        Vector3 reloadOffset = new(-2048f, 0f, 0f);
        float restoredSeen = engine.PowderSmoke.ReadAlong(eyes + reloadOffset, target + reloadOffset);
        Check.That(PowderSmokeRules.HidesTarget(restoredSeen),
            $"restored clouds block sight at their world position in the reloaded frame (seen={restoredSeen:F3})");

        engine.PowderSmoke.Clear();
    });
}

Console.WriteLine("PowderSmoke (#12436) checks passed.");

// 9. Multi-stage burn-scar regrowth (#10400): ScarHealing stages, ChemistrySettings validation, BurnScars
//    BurntGround -> SproutingGround -> GeneratedAt transitions, vertical column coherence, zero extra overlay
//    entries during sprouting, full overlay release at 100%, lost-ledger recovery for burnt & sprouting scars,
//    and re-burning during sprouting.
{
    // 9a. Adapter settings & validation.
    string contentRoot = FindContentRoot();
    string adapterJson = File.ReadAllText(Path.Combine(contentRoot, ChemistrySettings.ContentPath));
    ChemistrySettings parsed = ChemistrySettings.Parse(adapterJson);
    ScarSetting liveScar = parsed.Scars;
    Check.Equal(BlockId.BurntGround, liveScar.Block, "adapter scars.block is BurntGround");
    Check.Equal(BlockId.SproutingGround, liveScar.SproutBlock, "adapter scars.sproutBlock is SproutingGround");
    Check.That(liveScar.SproutEarliest > 0f && liveScar.SproutEarliest < liveScar.Earliest
        && liveScar.SproutLatest > liveScar.SproutEarliest && liveScar.SproutLatest < 1f,
        $"adapter scar stage shares form an ordered multi-stage window ({liveScar.SproutEarliest}..{liveScar.SproutLatest}, heal {liveScar.Earliest}..1)");
    Check.That(parsed.Blocks.ContainsKey(BlockId.SproutingGround), "adapter blocks maps SproutingGround");

    Check.Throws<InvalidDataException>(() => ChemistrySettings.Parse(adapterJson.Replace("\"SproutingGround\"", "\"BurntGround\"", StringComparison.Ordinal)),
        "scars.sproutBlock equal to scars.block is rejected");
    Check.Throws<InvalidDataException>(() => ChemistrySettings.Parse(adapterJson.Replace("\"sproutLatest\": 0.65", "\"sproutLatest\": 0.1", StringComparison.Ordinal)),
        "scars.sproutLatest below sproutEarliest is rejected");
    Check.Throws<InvalidDataException>(() => ChemistrySettings.Parse(adapterJson.Replace("\"earliest\": 0.5", "\"earliest\": 0.1", StringComparison.Ordinal)),
        "scars.earliest below sproutEarliest is rejected");

    // 9b. Pure ScarHealing.Stage progression across 0%, 40%, 70%, 100% and strict monotonicity.
    double regrowHours = liveScar.RegrowDays * 24d;
    (int Burnt, int Sprouting, int Healed) CountStages(double share)
    {
        int b = 0, s = 0, h = 0;
        for (long z = -10; z < 10; z++)
        for (long x = -10; x < 10; x++)
        {
            switch (ScarHealing.Stage(x, z, 100d, 100d + (regrowHours * share), regrowHours,
                liveScar.SproutEarliest, liveScar.SproutLatest, liveScar.Earliest))
            {
                case ScarStage.Burnt: b++; break;
                case ScarStage.Sprouting: s++; break;
                case ScarStage.Healed: h++; break;
            }
        }

        return (b, s, h);
    }

    var at0 = CountStages(0d);
    var at40 = CountStages(0.40d);
    var at70 = CountStages(0.70d);
    var at100 = CountStages(1.00d);
    Check.That(at0 == (400, 0, 0), $"0% regrowth is 100% burnt (got {at0})");
    Check.That(at40.Burnt > 40 && at40.Sprouting > 40 && at40.Healed == 0,
        $"40% regrowth mixes burnt and sprouting with zero abrupt meadow jumps (got {at40})");
    Check.That(at70.Burnt == 0 && at70.Sprouting > 40 && at70.Healed > 40,
        $"70% regrowth mixes sprouting shoots and returning meadow with no bare char left (got {at70})");
    Check.That(at100 == (0, 0, 400), $"100% regrowth is 100% healed (got {at100})");

    for (long z = -8; z <= 8; z++)
    for (long x = -8; x <= 8; x++)
    {
        ScarStage prev = ScarStage.Burnt;
        bool sawSprouting = false;
        for (int step = 0; step <= 40; step++)
        {
            ScarStage next = ScarHealing.Stage(x, z, 0d, regrowHours * (step / 40d), regrowHours,
                liveScar.SproutEarliest, liveScar.SproutLatest, liveScar.Earliest);
            Check.That(next >= prev, $"ScarHealing.Stage is monotonic at ({x},{z}) step {step}: {prev} -> {next}");
            if (next == ScarStage.Sprouting) sawSprouting = true;
            prev = next;
        }

        Check.That(sawSprouting && prev == ScarStage.Healed, $"every column ({x},{z}) passes through Sprouting before Healed");
    }

    // 9c. Real BurnScars + real TerrainOverlayState + EngineTestHost persistence:
    //     multi-stage transitions, vertical Grass+Dirt coherence under tight CellsPerHeal, zero extra overlay entries
    //     during sprouting, full release at 100%, lost-ledger recovery for both BurntGround & SproutingGround, and re-burn.
    string scarPersistDir = Path.Combine(Path.GetTempPath(), $"rw-scars-{Guid.NewGuid():N}");
    Directory.CreateDirectory(scarPersistDir);
    try
    {
    using EngineTestHost scarHost = EngineTestHost.Create(new EngineTestHostOptions { PersistenceRoot = scarPersistDir });
    scarHost.Call(engine =>
    {
        ulong seed = TerrainConstants.DefaultSeed;
        static ushort Generated(VoxelAddress cell) => cell.Y >= 10 ? (ushort)BlockId.Grass : (ushort)BlockId.Dirt;

        TerrainOverlayState overlay = new(seed, Generated);
        OverlayScarTerrain surface = new(overlay, Generated);
        // Tight CellsPerHeal=5 forces multi-tick batching and proves vertical (surface+subsurface) stacks never split.
        ScarSetting tight = liveScar with { HealSeconds = 1f, CellsPerHeal = 5, HealReach = 160f };

        using ProductStore store = new(engine);
        SaveIdentity id = new(1u, seed);
        List<VoxelAddress> transitioned = [];
        BurnScars scars = new(engine, store, id, surface, tight, cells => transitioned.AddRange(cells));
        scars.Start();
        Check.Equal(0, overlay.Count, "overlay starts at 0 entries before ignition");

        // Burn a 10x10 patch of Grass (y=10) + subsurface Dirt (y=9) = 200 cells.
        List<VoxelAddress> burntPatch = [];
        for (long z = 0; z < 10; z++)
        for (long x = 0; x < 10; x++)
        {
            burntPatch.Add(new VoxelAddress(x, 10, z));
            burntPatch.Add(new VoxelAddress(x, 9, z));
        }

        Check.That(surface.TrySetCells(burntPatch, (ushort)BlockId.BurntGround, out _), "initial burn writes 200 BurntGround cells");
        scars.Burnt(burntPatch, 100d);
        Check.Equal(200, overlay.Count, "charred patch holds 200 overlay entries");
        Check.Equal(1, scars.Columns, "16x16 ledger tracks the burnt column");
        Check.That(scars.Readout().Contains("burnt=200 sprouting=0", StringComparison.Ordinal),
            $"Readout exposes burnt/sprouting counts ({scars.Readout()})");

        void AssertVerticalCoherence(string phase)
        {
            for (long z = 0; z < 10; z++)
            for (long x = 0; x < 10; x++)
            {
                ushort top = surface.MaterialAt(new VoxelAddress(x, 10, z));
                ushort under = surface.MaterialAt(new VoxelAddress(x, 9, z));
                if (top == (ushort)BlockId.BurntGround)
                {
                    Check.Equal((ushort)BlockId.BurntGround, under, $"{phase}: BurntGround surface ({x},{z}) keeps BurntGround beneath");
                }
                else if (top == (ushort)BlockId.SproutingGround)
                {
                    Check.Equal((ushort)BlockId.SproutingGround, under, $"{phase}: SproutingGround surface ({x},{z}) keeps SproutingGround beneath (no char bleed)");
                }
                else
                {
                    Check.That(top == (ushort)BlockId.Grass && under == (ushort)BlockId.Dirt,
                        $"{phase}: healed column ({x},{z}) restores Grass and Dirt together (got {top}/{under})");
                }
            }
        }

        // Advance to 40% regrowth across multiple small-budget ticks: verify zero extra overlay entries & vertical coherence every tick.
        double hours40 = 100d + (regrowHours * 0.40d);
        for (int tick = 0; tick < 50; tick++)
        {
            scars.Update(1.0, hours40, new Vector3(5f, 10f, 5f));
            Check.Equal(200, overlay.Count, $"40% tick {tick}: BurntGround -> SproutingGround adds ZERO extra overlay entries");
            AssertVerticalCoherence($"40% tick {tick}");
        }

        int burntAt40 = surface.EditedTo((ushort)BlockId.BurntGround).Count();
        int sproutingAt40 = surface.EditedTo((ushort)BlockId.SproutingGround).Count();
        Check.That(burntAt40 > 0 && sproutingAt40 > 0 && burntAt40 + sproutingAt40 == 200,
            $"40% regrowth splits 200 scar cells between burnt ({burntAt40}) and sprouting ({sproutingAt40})");
        Check.Equal(1, scars.Columns, "ledger stays alive while burnt/sprouting cells remain at 40%");
        Check.That(transitioned.Count == sproutingAt40, "onTransitioned fired for every sprouted cell");
        Check.That(scars.Readout().Contains($"burnt={burntAt40} sprouting={sproutingAt40}", StringComparison.Ordinal),
            $"Readout reports live 40% burnt/sprouting counts ({scars.Readout()})");

        // Advance to 70% regrowth: all char sprouts, partial meadow heals & releases overlay entries, ledger stays alive for sprouting cells.
        double hours70 = 100d + (regrowHours * 0.70d);
        for (int tick = 0; tick < 60; tick++)
        {
            scars.Update(1.0, hours70, new Vector3(5f, 10f, 5f));
            AssertVerticalCoherence($"70% tick {tick}");
        }

        int burntAt70 = surface.EditedTo((ushort)BlockId.BurntGround).Count();
        int sproutingAt70 = surface.EditedTo((ushort)BlockId.SproutingGround).Count();
        Check.Equal(0, burntAt70, "70% regrowth has zero bare char cells remaining");
        Check.That(sproutingAt70 > 0 && sproutingAt70 < 200, $"70% regrowth has both sprouting ({sproutingAt70}) and healed ({200 - sproutingAt70}) cells");
        Check.Equal(sproutingAt70, overlay.Count, "healed cells released their overlay entries at 70%");
        Check.Equal(1, scars.Columns, "ledger stays alive while sprouting cells remain at 70%");

        // Re-burn one 2x2 sprouting corner back to BurntGround at 70% and verify unburnt sprouting cells never regress.
        List<VoxelAddress> reburnCorner = [];
        for (long z = 0; z < 10 && reburnCorner.Count < 4; z++)
        for (long x = 0; x < 10 && reburnCorner.Count < 4; x++)
        {
            if (surface.MaterialAt(new VoxelAddress(x, 10, z)) == (ushort)BlockId.SproutingGround)
            {
                reburnCorner.Add(new VoxelAddress(x, 10, z));
                reburnCorner.Add(new VoxelAddress(x, 9, z));
            }
        }

        Check.That(reburnCorner.Count >= 2, "found sprouting stack to re-burn");
        Check.That(surface.TrySetCells(reburnCorner, (ushort)BlockId.BurntGround, out _), "re-burn sets corner back to BurntGround");
        scars.Burnt(reburnCorner, hours70);
        scars.Update(1.0, hours70 + 1d, new Vector3(5f, 10f, 5f));
        Check.Equal(sproutingAt70 - reburnCorner.Count, surface.EditedTo((ushort)BlockId.SproutingGround).Count(),
            "re-burning a corner restarts column clock without regressing surviving SproutingGround cells back to BurntGround");

        // Advance to 100% past the re-burn timestamp: every burnt and sprouting cell heals and overlay returns to 0.
        double hoursDone = hours70 + regrowHours + 1d;
        for (int tick = 0; tick < 60; tick++)
        {
            scars.Update(1.0, hoursDone, new Vector3(5f, 10f, 5f));
            AssertVerticalCoherence($"100% tick {tick}");
        }

        Check.Equal(0, overlay.Count, "100% regrowth releases ALL terrain overlay entries back to 0");
        Check.Equal(0, scars.Columns, "100% regrowth prunes finished column from ledger");
        Check.That(scars.Readout().Contains("burnt=0 sprouting=0", StringComparison.Ordinal),
            $"Readout confirms zero burnt and zero sprouting at 100% ({scars.Readout()})");

        // 9d. Lost-ledger recovery for BOTH BurntGround and SproutingGround-only columns.
        TerrainOverlayState lostOverlay = new(seed + 1, Generated);
        OverlayScarTerrain lostSurface = new(lostOverlay, Generated);
        VoxelAddress[] orphanSprout = [new(32, 10, 0), new(32, 9, 0)];
        VoxelAddress[] orphanBurnt = [new(64, 10, 0), new(64, 9, 0)];
        Check.That(lostSurface.TrySetCells(orphanSprout, (ushort)BlockId.SproutingGround, out _), "seeded orphan SproutingGround column");
        Check.That(lostSurface.TrySetCells(orphanBurnt, (ushort)BlockId.BurntGround, out _), "seeded orphan BurntGround column");
        Check.Equal(4, lostOverlay.Count, "lost-ledger overlay starts with 4 scar cells across 2 columns");

        store.WorldGeneration = 99;
        BurnScars recovered = new(engine, store, new SaveIdentity(1u, seed + 1), lostSurface, liveScar with { HealSeconds = 1f });
        recovered.Start();
        Check.Equal(0, recovered.Columns, "fresh lost ledger starts empty");

        // First heal tick recovers both columns without regressing orphanSprout back to BurntGround.
        recovered.Update(1.0, 500d, new Vector3(48f, 10f, 0f));
        Check.Equal(2, recovered.Columns, "lost-ledger recovery adopts both SproutingGround and BurntGround columns");
        Check.Equal((ushort)BlockId.SproutingGround, lostSurface.MaterialAt(orphanSprout[0]),
            "recovered SproutingGround cell does not regress to BurntGround");

        // After remaining sprouting time (1 - sproutEarliest) * regrowHours, the orphan SproutingGround heals completely.
        double afterRemainingSprout = 500d + (regrowHours * (1d - liveScar.SproutEarliest)) + 0.1d;
        recovered.Update(1.0, afterRemainingSprout, new Vector3(48f, 10f, 0f));
        Check.Equal((ushort)BlockId.Grass, lostSurface.MaterialAt(orphanSprout[0]), "orphan SproutingGround heals back to Grass");
        Check.Equal((ushort)BlockId.Dirt, lostSurface.MaterialAt(orphanSprout[1]), "orphan SproutingGround subsurface heals back to Dirt");
        Check.Equal(1, recovered.Columns, "healed orphan sprouting column leaves the ledger while burnt column remains");

        // After full regrowHours from recovery, the orphan BurntGround column finishes healing too.
        recovered.Update(1.0, 500d + regrowHours + 0.1d, new Vector3(48f, 10f, 0f));
        Check.Equal(0, lostOverlay.Count, "both lost-ledger scar columns heal and release every overlay entry");
        Check.Equal(0, recovered.Columns, "ledger is empty once all recovered scars heal");
    });
    }
    finally
    {
        try { Directory.Delete(scarPersistDir, recursive: true); } catch { }
    }
}

Console.WriteLine("Burn-scar sprouting regrowth (#10400) checks passed.");
return;

static string FindContentRoot()
{
    for (DirectoryInfo? at = new(AppContext.BaseDirectory); at is not null; at = at.Parent)
    {
        string root = Path.Combine(at.FullName, "content", "game");
        if (Directory.Exists(root)) return root;
    }

    throw new DirectoryNotFoundException("No content/game folder found above test binary.");
}

file sealed class OverlayScarTerrain(TerrainOverlayState overlay, Func<VoxelAddress, ushort> generated) : IScarTerrain
{
    public IEnumerable<VoxelAddress> EditedTo(ushort material)
    {
        ReadOnlyMemory<TerrainOverlayEntry> entries = overlay.Snapshot().View;
        for (int index = 0; index < entries.Length; index++)
        {
            TerrainOverlayEntry entry = entries.Span[index];
            if (entry.Material == material) yield return entry.Address;
        }
    }

    public bool IsResident(VoxelAddress cell) => true;

    public ushort GeneratedAt(VoxelAddress cell) => generated(cell);

    public ushort MaterialAt(VoxelAddress cell) => overlay.TryGetMaterial(cell, out ushort mat) ? mat : generated(cell);

    public bool TrySetCells(IReadOnlyList<VoxelAddress> cells, ushort material, out string? refusal)
    {
        TerrainVoxelEdit[] edits = [.. cells.Select(cell => new TerrainVoxelEdit(cell, material))];
        if (!overlay.Admits(edits))
        {
            refusal = "overlay full";
            return false;
        }

        overlay.Apply(new TerrainEditAccepted(edits));
        refusal = null;
        return true;
    }
}
