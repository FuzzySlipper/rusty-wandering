using System.Numerics;
using CraftSurvive.Game.Modules.Chemistry;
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

        // Exercise GrassFireLook (GPU FirePresentation + burning/charred/burnt ground decals + origin rebase).
        bool fogVolumeFlag = true;
        using GrassFireLook look = new(engine, frame, on => fogVolumeFlag = on, _ => false);
        look.Bind(fire, session);
        Check.That(!fogVolumeFlag, "GPU FirePresentation keeps outdoor volumetric fog volumes off");

        FireChange[] synthetic =
        [
            new(new Rusty.Engine.VoxelAddress(4, 1, 4), default, default, default, new Vector3(4.5f, 1.5f, 4.5f), 1f, FireEvent.Caught, (uint)BlockId.DryGrass, Solid: true, Ground: false),
            new(new Rusty.Engine.VoxelAddress(6, 2, 4), default, default, default, new Vector3(6.5f, 2.5f, 4.5f), 1f, FireEvent.Charred, WorldFireMatters.CharredTimberSlot, Solid: true, Ground: false),
            new(new Rusty.Engine.VoxelAddress(3, 1, 4), default, default, default, new Vector3(3.5f, 1.5f, 4.5f), 1f, FireEvent.Burnt, (uint)BlockId.BurntGround, Solid: true, Ground: false),
        ];
        look.Observe(synthetic, new Vector3(4f, 2f, 4f));
        look.Tick(0.1);
        Check.Equal(1, look.BurningDecals, "Caught event places a burning ground decal");
        Check.Equal(1, look.CharredTimberDecals, "Charred event places a charred timber decal");
        Check.Equal(2, look.BurntDecals, "Burnt ground + charred timber decals occupy burnt decal pool");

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

Console.WriteLine("Chemistry / engine.Fire checks passed.");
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
