using System.Numerics;
using CraftSurvive.Game.Modules.Actions;
using CraftSurvive.Game.Modules.Combat;
using CraftSurvive.Game.Modules.Content;
using CraftSurvive.Game.Modules.Debugging;
using CraftSurvive.Game.Modules.Terrain;
using CraftSurvive.Game.Modules.World;
using Rusty.Engine;
using TerrainVoxelAddress = CraftSurvive.Game.Modules.Terrain.VoxelAddress;

namespace CraftSurvive.Game.Tests;

/// <summary>
/// Focused firearm overhaul verification (#12145):
/// 1. Catalog parity across all 18 firearms (WeaponCatalog == FirearmSpecs == PowderWeaponSpecs).
/// 2. Resumable staged reloads across all 5 reload families (FlintlockMuzzle, PercussionMuzzle,
///    DoublePercussion, FallingBlockBreech, CapAndBallRevolver) with irreversible charge commitment,
///    weapon-swap/stow/melee interruption, no double-spend on resume, and partial chamber/barrel firing.
/// 3. Firearm context set (KeyQ reload, KeyT gun-melee, KeyB bayonet/stock), words commands,
///    HandResponse inertia zeroed in ADS, and SaveManifest.FirearmArmory save/load persistence.
/// </summary>
internal static class FirearmRuns
{
    private const float StepDt = 1f / 60f;

    internal static void ArmoryReloadsAndHandling(Stage stage)
    {
        // 1. Complete 18-firearm catalog parity & code uniqueness.
        WeaponDefinition[] catalogFirearms = [.. WeaponCatalog.All.Where(w => WeaponCatalog.IsFirearm(w.Id))];
        Check.Equal(18, catalogFirearms.Length, "WeaponCatalog defines all 18 firearms (#12145)");
        Check.Equal(18, FirearmSpecs.All.Count, "FirearmSpecs covers all 18 firearms 1:1");
        Check.Equal(18, FirearmSpecs.All.Select(s => s.Code).Distinct().Count(), "every FirearmSpec has a unique persistence code");
        foreach (WeaponDefinition def in catalogFirearms)
        {
            Check.That(FirearmSpecs.TryGet(def.Id, out FirearmSpec spec), $"FirearmSpecs contains '{def.Id}'");
            Check.That(PowderWeaponSpecs.TryGet(def.Id, out _), $"PowderWeaponSpecs contains '{def.Id}'");
            Check.That(spec.Capacity >= 1 && spec.ReloadSeconds > 0f && spec.MuzzleVelocityMetresPerSecond > 0f,
                $"FirearmSpec '{def.Id}' has valid capacity, reload duration, and muzzle velocity");
        }

        // 2. Pure Armory staged reload invariants across all 5 families (adapted from worlds-chaos ReloadTests).
        FirearmArmory armory = new();
        armory.Handling.EquipImmediate(WeaponCatalog.FlintlockMusketId);

        // Flintlock muzzleloader: fire -> empty refusal -> charge crosses irreversible threshold -> pause -> swap -> resume -> zero double-spend!
        int flintStart = armory.ReserveFor(FirearmAmmoPool.FlintlockBall);
        FirearmShotReceipt musketShot = armory.ConsumeShot(WeaponCatalog.FlintlockMusketId);
        Check.That(musketShot.Fired && musketShot.RemainingLoaded == 0, "flintlock musket fires its loaded round");
        Check.That(!armory.CanFire(WeaponCatalog.FlintlockMusketId, out string? emptyMsg) && emptyMsg!.Contains("unloaded", StringComparison.OrdinalIgnoreCase),
            $"empty musket refuses dry-fire ({emptyMsg})");

        Check.That(armory.BeginReload(WeaponCatalog.FlintlockMusketId) is null, "begin musket reload succeeds");
        // Advance past recovery (0.86s) + 35% of 5.40s reload (past 22% Charge->Ram crossing!).
        armory.Step(0.86f + (5.40f * 0.35f));
        Check.Equal(flintStart - 1, armory.ReserveFor(FirearmAmmoPool.FlintlockBall),
            "crossing Charge->Ram spends 1 flintlock ball irreversibly");
        FirearmReloadWork? midMusket = armory.CurrentReload;
        Check.That(midMusket is { UnitsCharged: 1 } && midMusket.Value.StageFor(FirearmReloadFamily.FlintlockMuzzle) == FirearmReloadStage.Ram,
            $"musket is mid-ram with 1 charge committed (stage={midMusket?.StageFor(FirearmReloadFamily.FlintlockMuzzle)})");

        // Swap to Sharps breech carbine -> musket reload pauses cleanly while preserving its charged barrel!
        armory.OnWeaponSelected(WeaponCatalog.BreechCarbineId);
        Check.That(!armory.IsReloading, "switching weapons pauses active reload");
        Check.That(armory.ReloadFor(WeaponCatalog.FlintlockMusketId) is { UnitsCharged: 1 },
            "paused musket keeps its committed charge while holstered");

        // Drain the rest of the shared flintlock pouch while musket is holstered — musket STILL resumes and finishes because its charge is already in the bore!
        armory.SetReserve(FirearmAmmoPool.FlintlockBall, 0);
        armory.OnWeaponSelected(WeaponCatalog.FlintlockMusketId);
        Check.That(armory.BeginReload(WeaponCatalog.FlintlockMusketId) is null,
            "musket resumes reload even with 0 reserve because its powder & ball are already seated");
        armory.Step(10.0f);
        Check.That(!armory.IsReloading && armory.LoadedFor(WeaponCatalog.FlintlockMusketId) == 1,
            "resumed musket finishes loading without double-spending reserve");

        // Falling-block Sharps breech carbine: faster reload stages (OpenBreech -> InsertCartridge -> CloseBreech -> Cap -> Cock).
        armory.RestockAll();
        armory.Handling.EquipImmediate(WeaponCatalog.BreechCarbineId);
        int percStart = armory.ReserveFor(FirearmAmmoPool.PercussionBall);
        Check.That(armory.ConsumeShot(WeaponCatalog.BreechCarbineId).Fired, "breech carbine fires");
        Check.That(armory.BeginReload(WeaponCatalog.BreechCarbineId) is null, "begin breech carbine reload");
        armory.Step(0.68f + (2.65f * 0.15f)); // OpenBreech
        Check.Equal(FirearmReloadStage.OpenBreech, armory.CurrentReload!.Value.StageFor(FirearmReloadFamily.FallingBlockBreech),
            "breech carbine enters OpenBreech stage");
        armory.Step(2.65f * 0.45f); // Past InsertCartridge into CloseBreech
        Check.Equal(FirearmReloadStage.CloseBreech, armory.CurrentReload!.Value.StageFor(FirearmReloadFamily.FallingBlockBreech),
            "breech carbine enters CloseBreech stage");
        armory.PauseReload();
        Check.That(armory.ReloadFor(WeaponCatalog.BreechCarbineId) is { Latched: true },
            "pausing breech carbine during CloseBreech marks breech latched for resume");
        Check.Equal(percStart - 1, armory.ReserveFor(FirearmAmmoPool.PercussionBall), "breech carbine spent 1 percussion cartridge");
        Check.That(armory.BeginReload(WeaponCatalog.BreechCarbineId) is null, "resume breech carbine reload");
        armory.Step(5.0f);
        Check.Equal(1, armory.LoadedFor(WeaponCatalog.BreechCarbineId), "breech carbine completes reload");

        // Double-barrel coach gun: right barrel (`fire`) then left barrel (`fire_left`), partial 1-barrel reload fireable immediately!
        armory.RestockAll();
        armory.Handling.EquipImmediate(WeaponCatalog.CoachGunId);
        FirearmShotReceipt rightBarrel = armory.ConsumeShot(WeaponCatalog.CoachGunId);
        FirearmShotReceipt leftBarrel = armory.ConsumeShot(WeaponCatalog.CoachGunId);
        Check.That(rightBarrel.Fired && !rightBarrel.UsedLeftBarrel && rightBarrel.RemainingLoaded == 1,
            "coach gun fires right barrel first (1 left)");
        Check.That(leftBarrel.Fired && leftBarrel.UsedLeftBarrel && leftBarrel.RemainingLoaded == 0,
            "coach gun fires left barrel second (0 left)");
        Check.That(armory.BeginReload(WeaponCatalog.CoachGunId) is null, "begin 2-barrel coach gun reload");
        // Advance through 1st barrel charge crossing (~25% of total 2-barrel reload) and pause early.
        armory.Step(0.58f + (5.80f * 0.30f));
        armory.PauseReload();
        Check.Equal(1, armory.LoadedFor(WeaponCatalog.CoachGunId),
            "interrupting coach gun after loading 1st barrel banks 1 ready barrel");
        Check.That(armory.ConsumeShot(WeaponCatalog.CoachGunId).Fired,
            "partially reloaded coach gun fires its 1 banked barrel immediately");

        // Cap-and-ball 6-shot Dragoon revolver & 5-shot Revolving Rifle: partial cylinder reload banks seated chambers.
        armory.RestockAll();
        armory.Handling.EquipImmediate(WeaponCatalog.DragoonRevolverId);
        for (int i = 0; i < 6; i++)
            Check.That(armory.ConsumeShot(WeaponCatalog.DragoonRevolverId).Fired, $"dragoon shot #{i + 1}");
        Check.Equal(0, armory.LoadedFor(WeaponCatalog.DragoonRevolverId), "dragoon cylinder empty after 6 shots");
        Check.That(armory.BeginReload(WeaponCatalog.DragoonRevolverId) is null, "begin 6-chamber dragoon reload");
        armory.Step(0.50f + (5.70f * 0.45f)); // ~2.7 chambers -> 2 chambers seated
        armory.PauseReload();
        int partialDragoon = armory.LoadedFor(WeaponCatalog.DragoonRevolverId);
        Check.That(partialDragoon is >= 2 and < 6, $"interrupted dragoon banks seated chambers ({partialDragoon}/6)");
        Check.That(armory.ConsumeShot(WeaponCatalog.DragoonRevolverId).Fired, "partially reloaded dragoon fires immediately");

        // HandResponse inertia spring: displaces under motion/landing, decays smoothly, and zeroes cleanly in ADS!
        HandResponse spring = new();
        spring.Impulse(landingSpeed: 4.5f, displacement: new Vector3(0.08f, -0.05f, 0f), forward: -Vector3.UnitZ);
        spring.Step(0.04f);
        Check.That(spring.Offset.Length() > 0.002f, $"HandResponse responds to motion/landing (offset={spring.Offset.Length():F4}m)");
        Check.Equal(Vector3.Zero, spring.CarryOffset(aimShare: 1f, motionScale: 1f),
            "HandResponse carry offset zeroes cleanly during Aim Down Sights");
        for (int i = 0; i < 60; i++) spring.Step(StepDt);
        Check.That(spring.Offset.Length() < 0.0005f, "HandResponse settles back to rest cleanly");

        // 3. Full live ProductHarness integration: Firearm context set (KeyQ/KeyT/KeyB), gun-melee preserving reload, save/load round-trip!
        using ProductHarness harness = new();
        harness.Call(p =>
        {
            p.ProbePlayer.EnterDebugRoom(DebugRoomCatalog.CombatLab);
            p.ProbeCombat.SelectWeaponFromCommand(WeaponCatalog.FlintlockMusketId);
        });
        for (int i = 0; i < 24; i++) harness.Update();

        // Toggle bayonet on musket via KeyY -> fixes socket bayonet!
        harness.Update(InputEvents.Key(KeyboardControl.KeyY, InputEdge.Pressed), InputEvents.Key(KeyboardControl.KeyY, InputEdge.Released));
        Check.That(harness.Product.ProbeCombat.HeldView.BayonetFixed && harness.Product.ProbeCombat.Armory.BayonetFixedFor(WeaponCatalog.FlintlockMusketId),
            "KeyY fixes socket bayonet on Flintlock Musket and records it in FirearmArmory (#12145)");

        // Fire 1 shot -> musket is now 0/1; pressing Primary again dry-fires without incrementing swing count.
        harness.Update(InputEvents.PointerButton(PointerButton.Primary, InputEdge.Pressed), InputEvents.PointerButton(PointerButton.Primary, InputEdge.Released));
        Check.Equal(1, harness.Product.ProbeCombat.Swing.SwingCount, "first shot fires loaded musket");
        Check.Equal(0, harness.Product.ProbeCombat.Armory.LoadedFor(WeaponCatalog.FlintlockMusketId), "musket is empty after firing");
        for (int i = 0; i < 55; i++) harness.Update();

        harness.Update(InputEvents.PointerButton(PointerButton.Primary, InputEdge.Pressed), InputEvents.PointerButton(PointerButton.Primary, InputEdge.Released));
        Check.Equal(1, harness.Product.ProbeCombat.Swing.SwingCount, "empty musket does not fire before reloading");

        // Start reload with KeyQ, advance past Charge->Ram, interrupt with bayonet thrust (KeyT) -> reload work survives!
        harness.Update(InputEvents.Key(KeyboardControl.KeyQ, InputEdge.Pressed), InputEvents.Key(KeyboardControl.KeyQ, InputEdge.Released));
        Check.That(harness.Product.ProbeCombat.Armory.IsReloading, "KeyQ starts staged reload on empty musket");
        for (int i = 0; i < 120; i++) harness.Update(); // 2.0s elapsed
        Check.That(harness.Product.ProbeCombat.Armory.CurrentReload is { ElapsedSeconds: > 0.5d },
            "staged reload advances while held ready");

        harness.Update(InputEvents.Key(KeyboardControl.KeyZ, InputEdge.Pressed), InputEvents.Key(KeyboardControl.KeyZ, InputEdge.Released));
        Check.Equal(2, harness.Product.ProbeCombat.Swing.SwingCount, "KeyZ executes bayonet thrust");
        Check.That(!harness.Product.ProbeCombat.Armory.IsReloading, "bayonet thrust pauses active reload");
        FirearmReloadWork? savedAfterMelee = harness.Product.ProbeCombat.Armory.ReloadFor(WeaponCatalog.FlintlockMusketId);
        Check.That(savedAfterMelee is { ElapsedSeconds: > 0.5d },
            "bayonet thrust preserves saved reload progress on the musket (#12145)");

        // Persist Armory to SaveManifest.FirearmArmory, reset in memory, restore -> paused reload & bayonet survive!
        Check.That(harness.Product.ProbeCombat.SaveArmoryNow(), "SaveArmoryNow persists FirearmArmory under SaveManifest.FirearmArmory");
        harness.Call(p => p.ProbeCombat.Armory.ResetToDefaults());
        Check.Equal(1, harness.Product.ProbeCombat.Armory.LoadedFor(WeaponCatalog.FlintlockMusketId), "reset clears in-memory state");
        harness.Call(p => p.ProbeCombat.RestoreArmoryNow());
        Check.Equal(0, harness.Product.ProbeCombat.Armory.LoadedFor(WeaponCatalog.FlintlockMusketId), "restored musket stays empty");
        Check.That(harness.Product.ProbeCombat.Armory.BayonetFixedFor(WeaponCatalog.FlintlockMusketId), "restored musket keeps fixed bayonet");
        Check.That(harness.Product.ProbeCombat.Armory.ReloadFor(WeaponCatalog.FlintlockMusketId) is { ElapsedSeconds: > 0.5d },
            "restored musket preserves paused reload progress across save/load (#12145)");

        // Resume reload with words `reload` and step to completion -> musket ready to fire again!
        for (int i = 0; i < 45; i++) harness.Update(); // let bayonet swing finish
        string resumeWord = harness.Call(p => p.ProbeActions.ExecuteWords("reload"));
        Check.That(!resumeWord.StartsWith("refused:", StringComparison.Ordinal), $"words 'reload' resumes paused reload ({resumeWord})");
        for (int i = 0; i < 360; i++) harness.Update(); // 6.0s -> completes remaining stages
        Check.Equal(1, harness.Product.ProbeCombat.Armory.LoadedFor(WeaponCatalog.FlintlockMusketId),
            "resumed musket finishes reload back to 1/1");

        // Overworld context set check: holding readied firearm outside CombatLab enters WanderingControls.Firearm!
        harness.Call(p =>
        {
            p.ProbePlayer.ReturnFromSeparateSpace();
            p.ProbeCombat.SelectWeaponFromCommand(WeaponCatalog.DragoonRevolverId);
        });
        harness.Update();
        Check.Equal(WanderingControls.Firearm, harness.Product.ProbePlayer.InputState.LiveSet,
            "holding a readied firearm in the overworld activates WanderingControls.Firearm context set (#12145)");
        harness.Update(InputEvents.Key(KeyboardControl.KeyY, InputEdge.Pressed), InputEvents.Key(KeyboardControl.KeyY, InputEdge.Released));
        Check.That(harness.Product.ProbeCombat.HeldView.ShoulderStockAttached,
            "KeyY attaches detachable shoulder stock on 1848 Dragoon Revolver");
    }

    private static DebugRoomSpec BallisticsRange { get; } = new(
        "ballistics-range",
        "Ballistics Range",
        "Editable test bay with timber planks, glass pane, and stone masonry wall for #12145 ballistics & penetration checks.",
        VoxelSurfaceMode.GreedyCubes,
        AllowEditing: true,
        () =>
        {
            DebugRoomBuilder room = new(32, 14, 32);
            room.AddEnclosedChamber(0, 0, 31, 31, BlockId.Stone, BlockId.Stone, 10);
            // Straight ahead (-Z from spawn z=22.5): timber plank partition at z=16, glass at x=19 z=16, stone masonry at x=13 z=16.
            room.FillBox(15, 2, 16, 17, 5, 16, BlockId.Planks);
            room.FillBox(19, 2, 16, 21, 5, 16, BlockId.Glass);
            room.FillBox(11, 2, 16, 13, 5, 16, BlockId.Stone);
            return room.Build(spawnFeet: new Vector3(16.5f, 2f, 22.5f));
        });

    internal static void BallisticsPenetrationAndEffects()
    {
        using ProductHarness harness = new();
        harness.Call(p =>
        {
            p.ProbePlayer.EnterDebugRoom(BallisticsRange);
            DebugRoomSession room = p.ProbePlayer.ActiveDebugRoom!;
            p.ProbeCreatures.SetSpacePassive(room.CreatureSpace, true, new Vector2(6f, 6f), new Vector2(26f, 26f));
            // Place a passive gaunt directly behind the timber plank wall at (16.5, 2, 14.0).
            int spawned = p.ProbeCreatures.SpawnInSpace(room.CreatureSpace, "gaunt", room.ToSession(new Vector3(16.5f, 2f, 14.0f)), 1, "idle");
            Check.Equal(1, spawned, "spawned passive gaunt behind timber plank cover (#12145)");
            p.ProbePlayer.LookTo(0d, 0d);
            p.ProbeCombat.SelectWeaponFromCommand(WeaponCatalog.FlintlockMusketId);
        });
        for (int i = 0; i < 10; i++) harness.Update();

        BallisticsModule ballistics = harness.Product.ProbeCombat.Ballistics
            ?? throw new InvalidOperationException("BallisticsModule must be wired on CombatModule (#12145)");

        // 1. Flintlock Musket: pan delay (~0.045 s) queues launch -> breaches timber planks -> penetrates to strike gaunt behind cover!
        TerrainVoxelAddress plankCell = new(16, 3 + DebugRoomSession.OriginY, 16);
        Check.Equal((ushort)BlockId.Planks, harness.Call(p => p.ProbePlayer.ActiveDebugRoom!.MaterialAt(plankCell)),
            "timber plank cover is intact before flintlock shot");

        harness.Update(InputEvents.PointerButton(PointerButton.Primary, InputEdge.Pressed), InputEvents.PointerButton(PointerButton.Primary, InputEdge.Released));
        Check.Equal(1, ballistics.PendingFlintlockCount, "flintlock musket holds ballistic launch during pan ignition delay (~0.045 s)");
        Check.Equal(0L, ballistics.ProjectilesLaunched, "flintlock ball does not launch before pan delay elapses");

        for (int i = 0; i < 20; i++) harness.Update(); // 0.33 s -> pan fires at 0.045 s, ball crosses ~6 m to wall and through to gaunt
        Check.Equal(0, ballistics.PendingFlintlockCount, "flintlock launch fired after pan delay");
        Check.Equal(1L, ballistics.ProjectilesLaunched, "flintlock musket launched 1 physical musket ball");
        Check.That(ballistics.VoxelsChipped >= 1, $"musket ball punched through timber plank cover (chipped={ballistics.VoxelsChipped})");
        Check.That(ballistics.Penetrations >= 1, $"musket ball registered cover penetration (penetrations={ballistics.Penetrations})");
        Check.That(ballistics.GlintsEmitted >= 1 && ballistics.ImpactsEmitted >= 1,
            $"BallEffects emitted flight glint and impact bursts (glints={ballistics.GlintsEmitted}, impacts={ballistics.ImpactsEmitted})");
        Check.Equal((ushort)BlockId.Air, harness.Call(p => p.ProbePlayer.ActiveDebugRoom!.MaterialAt(plankCell)),
            "aimed timber plank voxel is cleared by musket-ball penetration");
        Check.That(ballistics.ActorHits >= 1, $"penetrating musket ball struck the gaunt behind timber cover (actorHits={ballistics.ActorHits})");

        for (int i = 0; i < 45; i++) harness.Update(); // finish flintlock swing recovery before swapping
        // 2. Percussion Rifle vs Glass: instant ignition (0 pan delay), shatters glass cleanly and penetrates through!
        TerrainVoxelAddress glassCell = new(20, 3 + DebugRoomSession.OriginY, 16);
        harness.Call(p =>
        {
            p.ProbeCombat.SelectWeaponFromCommand(WeaponCatalog.PercussionRifleId);
            p.ProbePlayer.MoveWithinSeparateSpace(p.ProbePlayer.ActiveDebugRoom!.ToSession(new Vector3(20.5f, 2f, 21.5f)));
            p.ProbePlayer.LookTo(0d, 0d);
        });
        for (int i = 0; i < 6; i++) harness.Update();
        Check.Equal(WeaponCatalog.PercussionRifleId, harness.Product.ProbeCombat.Swing.Equipped.Id, "equipped Percussion Rifle");
        Check.Equal((ushort)BlockId.Glass, harness.Call(p => p.ProbePlayer.ActiveDebugRoom!.MaterialAt(glassCell)),
            "glass pane is intact before percussion rifle shot");

        long pensBeforeGlass = ballistics.Penetrations;
        harness.Update(InputEvents.PointerButton(PointerButton.Primary, InputEdge.Pressed), InputEvents.PointerButton(PointerButton.Primary, InputEdge.Released));
        Check.Equal(0, ballistics.PendingFlintlockCount, "percussion rifle has zero pan delay");
        for (int i = 0; i < 55; i++) harness.Update();
        Check.Equal((ushort)BlockId.Air, harness.Call(p => p.ProbePlayer.ActiveDebugRoom!.MaterialAt(glassCell)),
            "percussion rifle ball shatters glass pane");
        Check.That(ballistics.Penetrations > pensBeforeGlass, "rifle ball continues past shattered glass");

        // 3. Highest-penetration Rifled Musket vs Stone Masonry: NEVER breaks stone/masonry; emits Masonry sparks & stops!
        TerrainVoxelAddress stoneCell = new(12, 3 + DebugRoomSession.OriginY, 16);
        harness.Call(p =>
        {
            p.ProbeCombat.SelectWeaponFromCommand(WeaponCatalog.RifledMusketId);
            p.ProbePlayer.MoveWithinSeparateSpace(p.ProbePlayer.ActiveDebugRoom!.ToSession(new Vector3(12.5f, 2f, 21.5f)));
            p.ProbePlayer.LookTo(0d, 0d);
        });
        for (int i = 0; i < 6; i++) harness.Update();
        Check.Equal(WeaponCatalog.RifledMusketId, harness.Product.ProbeCombat.Swing.Equipped.Id, "equipped Rifled Musket");
        long chippedBeforeStone = ballistics.VoxelsChipped;
        long pensBeforeStone = ballistics.Penetrations;
        harness.Update(InputEvents.PointerButton(PointerButton.Primary, InputEdge.Pressed), InputEvents.PointerButton(PointerButton.Primary, InputEdge.Released));
        for (int i = 0; i < 55; i++) harness.Update();
        Check.Equal((ushort)BlockId.Stone, harness.Call(p => p.ProbePlayer.ActiveDebugRoom!.MaterialAt(stoneCell)),
            "stone masonry wall resists rifled musket ball completely (#11289 / #12145)");
        Check.Equal(chippedBeforeStone, ballistics.VoxelsChipped, "stone masonry impact removes zero voxels");
        Check.Equal(pensBeforeStone, ballistics.Penetrations, "stone masonry stops rifled musket ball with zero penetration");
        Check.That(ballistics.LastImpact is { Material: BallImpactMaterial.Masonry },
            $"stone impact reports Masonry material for sparks & chips (got {ballistics.LastImpact?.Material})");

        // 4. Double-barrel Coach Gun scatter pattern: launches 9 pellets on right barrel + 9 pellets on left barrel!
        harness.Call(p => p.ProbeCombat.SelectWeaponFromCommand(WeaponCatalog.CoachGunId));
        for (int i = 0; i < 6; i++) harness.Update();
        Check.Equal(WeaponCatalog.CoachGunId, harness.Product.ProbeCombat.Swing.Equipped.Id, "equipped Coach Gun");
        long ballsBeforeCoach = ballistics.ProjectilesLaunched;
        harness.Update(InputEvents.PointerButton(PointerButton.Primary, InputEdge.Pressed), InputEvents.PointerButton(PointerButton.Primary, InputEdge.Released));
        Check.Equal(ballsBeforeCoach + 9L, ballistics.ProjectilesLaunched, "coach gun right barrel launches 9 scatter pellets");
        for (int i = 0; i < 45; i++) harness.Update();
        harness.Update(InputEvents.PointerButton(PointerButton.Primary, InputEdge.Pressed), InputEvents.PointerButton(PointerButton.Primary, InputEdge.Released));
        Check.Equal(ballsBeforeCoach + 18L, ballistics.ProjectilesLaunched, "coach gun left barrel launches 9 more scatter pellets");
        for (int i = 0; i < 12; i++) harness.Update();
        Check.Equal(0, harness.Product.ProbeCombat.Armory.LoadedFor(WeaponCatalog.CoachGunId), "coach gun is empty after both barrels fire");
    }
}
