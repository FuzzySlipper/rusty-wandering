using System.Numerics;
using CraftSurvive.Game.Modules.Actions;
using CraftSurvive.Game.Modules.Actors;
using CraftSurvive.Game.Modules.Combat;
using CraftSurvive.Game.Modules.Content;
using CraftSurvive.Game.Modules.Creatures;
using CraftSurvive.Game.Modules.Debugging;
using CraftSurvive.Game.Modules.Feedback;
using CraftSurvive.Game.Modules.People;
using CraftSurvive.Game.Modules.Terrain;
using CraftSurvive.Game.Modules.Wildlife;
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

        // Double-barrel coach gun & fowler (R12145-3): separate irreversible reserve commitment from barrel readiness!
        foreach (string doubleId in new[] { WeaponCatalog.CoachGunId, WeaponCatalog.DoubleBarrelFowlerId })
        {
            FirearmSpec dSpec = FirearmSpecs.Get(doubleId);
            float perBarrel = dSpec.SecondsPerUnit; // 2.90 s on coach gun, 3.20 s on fowler
            armory.RestockAll();
            armory.Handling.EquipImmediate(doubleId);
            int scatterStart = armory.ReserveFor(FirearmAmmoPool.ScatterShot);

            FirearmShotReceipt rightBarrel = armory.ConsumeShot(doubleId);
            FirearmShotReceipt leftBarrel = armory.ConsumeShot(doubleId);
            Check.That(rightBarrel.Fired && !rightBarrel.UsedLeftBarrel && rightBarrel.RemainingLoaded == 1,
                $"{doubleId} fires right barrel first (1 left)");
            Check.That(leftBarrel.Fired && leftBarrel.UsedLeftBarrel && leftBarrel.RemainingLoaded == 0,
                $"{doubleId} fires left barrel second (0 left)");

            // Let post-shot recovery finish cleanly, then start 2-barrel reload.
            armory.Step(dSpec.RecoverySeconds + 0.05f);
            Check.That(armory.BeginReload(doubleId) is null, $"begin 2-barrel {doubleId} reload");

            // 1. At start of ramming (just past 24% Charge->Ram, e.g. 0.70 s on coach gun): powder is committed,
            //    but barrel 1 is NOT seated or capped yet -> MUST NOT be fireable (R12145-3)!
            float startOfRam = (perBarrel * FirearmReloadWork.PercChargeEnd) + 0.02f;
            armory.Step(startOfRam);
            Check.Equal(scatterStart - 1, armory.ReserveFor(FirearmAmmoPool.ScatterShot),
                $"{doubleId} commits 1 scatter charge at start of ramming");
            Check.Equal(0, armory.LoadedFor(doubleId),
                $"{doubleId} barrel 1 cannot fire at the start of ramming (R12145-3)");
            Check.That(!armory.CanFire(doubleId, out _), $"{doubleId} refuses shot at start of ramming (R12145-3)");
            Check.That(!armory.ConsumeShot(doubleId).Fired, $"{doubleId} ConsumeShot refuses unrammed charge (R12145-3)");

            // Pause at start of ram -> spent powder stays committed across pause; resume does not double-spend.
            armory.PauseReload();
            Check.Equal(0, armory.LoadedFor(doubleId), $"{doubleId} stays unloaded while paused at start of ram");
            Check.That(armory.ReloadFor(doubleId) is { UnitsCharged: 1, UnitsReady: 0 },
                $"{doubleId} preserves UnitsCharged=1, UnitsReady=0 across pause");
            Check.That(armory.BeginReload(doubleId) is null, $"resume {doubleId} reload from ramming");
            armory.Step(FirearmHandling.RegripSeconds);

            // 2. Immediately BEFORE first ram completes (~54% of barrel 1): still NOT fireable!
            float beforeRamEnd = (perBarrel * (FirearmReloadWork.PercRamEnd - 0.02f)) - startOfRam;
            armory.Step(beforeRamEnd);
            Check.Equal(0, armory.LoadedFor(doubleId),
                $"{doubleId} barrel 1 still cannot fire immediately before first ram completes (R12145-3)");

            // 3. Immediately AFTER first ram completes (~60% of barrel 1, still returning rod & uncapped): still NOT fireable!
            float afterRamEnd = perBarrel * 0.06f;
            armory.Step(afterRamEnd);
            Check.Equal(0, armory.LoadedFor(doubleId),
                $"{doubleId} barrel 1 stays unfireable while ramrod is out and nipple uncapped (R12145-3)");
            Check.Equal(scatterStart - 1, armory.ReserveFor(FirearmAmmoPool.ScatterShot),
                $"{doubleId} did not double-spend barrel 1 reserve on resume");

            // 4. Advance past barrel 1 cap completion (PercCapEnd = 88%) and into barrel 2's ramming:
            //    barrel 1 IS now seated & capped and CAN fire while barrel 2 is being loaded!
            float intoBarrel2Ram = (perBarrel * (1.28f - 0.60f));
            armory.Step(intoBarrel2Ram);
            Check.Equal(1, armory.LoadedFor(doubleId),
                $"{doubleId} banks 1 ready barrel once barrel 1 is rammed & capped (while barrel 2 is ramming)");
            Check.Equal(scatterStart - 2, armory.ReserveFor(FirearmAmmoPool.ScatterShot),
                $"{doubleId} committed barrel 2's charge at start of barrel 2 ram");
            Check.That(armory.CurrentReload is { UnitsCharged: 2, UnitsReady: 1 },
                $"{doubleId} tracks UnitsCharged=2, UnitsReady=1 while barrel 2 rams");

            // Pause & verify save/restore preserves UnitsReady=1 so resuming finishes at 2/2 without double-loading.
            armory.PauseReload();
            FirearmArmorySnapshot midDoubleSnap = armory.Save();
            FirearmArmory restoredDouble = new();
            restoredDouble.Restore(midDoubleSnap);
            Check.Equal(1, restoredDouble.LoadedFor(doubleId), $"{doubleId} restored keeps 1 ready barrel");
            Check.That(restoredDouble.ReloadFor(doubleId) is { UnitsCharged: 2, UnitsReady: 1 },
                $"{doubleId} restored preserves UnitsCharged=2, UnitsReady=1");
            Check.That(restoredDouble.BeginReload(doubleId) is null, $"{doubleId} restored resumes barrel 2");
            restoredDouble.Step(dSpec.ReloadSeconds);
            Check.Equal(2, restoredDouble.LoadedFor(doubleId), $"{doubleId} restored finishes cleanly at 2/2");
            Check.Equal(scatterStart - 2, restoredDouble.ReserveFor(FirearmAmmoPool.ScatterShot),
                $"{doubleId} restored never double-spends reserve");

            // Firing the paused armory fires ONLY the already-seated barrel 1 (never barrel 2!), while preserving
            // barrel 2's already-paid unrammed charge so resuming with ZERO reserve yields exactly 1 more shot (R12145-4)!
            armory.SetReserve(FirearmAmmoPool.ScatterShot, 0);
            Check.That(armory.ConsumeShot(doubleId).Fired, $"{doubleId} fires already-seated barrel 1 while barrel 2 was loading");
            Check.Equal(0, armory.LoadedFor(doubleId), $"{doubleId} has 0 ready barrels left after firing barrel 1");
            Check.That(armory.ReloadFor(doubleId) is { UnitsTarget: 1, UnitsCharged: 1, UnitsReady: 0 },
                $"{doubleId} preserves barrel 2's paid charge after firing barrel 1 (R12145-4)");
            Check.That(!armory.CanFire(doubleId, out _),
                $"{doubleId} cannot fire preserved barrel 2 before ramming & capping finish (R12145-4)");
            Check.That(armory.BeginReload(doubleId) is null,
                $"{doubleId} resumes preserved barrel 2 with 0 reserve without another debit (R12145-4)");
            armory.Step(dSpec.RecoverySeconds + dSpec.SecondsPerUnit + 0.1f);
            Check.That(!armory.IsReloading, $"{doubleId} finishes preserved barrel 2 cleanly (R12145-4)");
            Check.Equal(1, armory.LoadedFor(doubleId), $"{doubleId} yields exactly 1 ready shot from preserved charge (R12145-4)");
            Check.Equal(0, armory.ReserveFor(FirearmAmmoPool.ScatterShot), $"{doubleId} spent zero extra reserve (R12145-4)");
            Check.That(armory.ConsumeShot(doubleId).Fired, $"{doubleId} fires the resumed barrel 2 shot (R12145-4)");
            Check.Equal(0, armory.LoadedFor(doubleId), $"{doubleId} is empty after firing both paid charges (R12145-4)");
            Check.That(armory.BeginReload(doubleId) is not null, $"{doubleId} refuses a 3rd reload with 0 reserve (R12145-4)");

            // Exact R12145-4 repro: empty double-barrel with exactly 2 reserve -> 1.28 cycles -> fire ready barrel
            // directly while actively reloading -> resume with 0 reserve -> yields exactly 1 more shot (2 charges == 2 shots).
            armory.SetLoadedAndReserve(doubleId, loaded: 0, reserve: 2);
            armory.Step(dSpec.RecoverySeconds + 0.05f);
            Check.That(armory.BeginReload(doubleId) is null, $"{doubleId} 2-reserve reload starts (R12145-4)");
            armory.Step(perBarrel * 1.28f);
            Check.Equal(0, armory.ReserveFor(FirearmAmmoPool.ScatterShot), $"{doubleId} spent both charges by 1.28 cycles (R12145-4)");
            Check.Equal(1, armory.LoadedFor(doubleId), $"{doubleId} has 1 ready barrel by 1.28 cycles (R12145-4)");
            Check.That(armory.ConsumeShot(doubleId).Fired, $"{doubleId} fires ready barrel mid-reload (R12145-4)");
            Check.Equal(0, armory.LoadedFor(doubleId), $"{doubleId} ready count drops to 0 after firing ready barrel (R12145-4)");
            Check.That(armory.ReloadFor(doubleId) is { UnitsTarget: 1, UnitsCharged: 1, UnitsReady: 0 },
                $"{doubleId} active mid-reload shot preserves barrel 2's paid charge (R12145-4)");
            // Save/restore right after partial fire preserves the paid unrammed charge too.
            FirearmArmory restoredAfterPartial = new();
            restoredAfterPartial.Restore(armory.Save());
            Check.That(restoredAfterPartial.BeginReload(doubleId) is null,
                $"{doubleId} restored post-shot resumes barrel 2 with 0 reserve (R12145-4)");
            restoredAfterPartial.Step(FirearmHandling.RegripSeconds + dSpec.SecondsPerUnit + 0.1f);
            Check.Equal(1, restoredAfterPartial.LoadedFor(doubleId),
                $"{doubleId} restored post-shot yields exactly 1 ready shot (R12145-4)");
            Check.That(armory.BeginReload(doubleId) is null, $"{doubleId} resumes barrel 2 with 0 reserve (R12145-4)");
            armory.Step(dSpec.RecoverySeconds + FirearmHandling.RegripSeconds + dSpec.SecondsPerUnit + 0.1f);
            Check.Equal(1, armory.LoadedFor(doubleId), $"{doubleId} finishes with exactly 1 more ready shot (R12145-4)");
            Check.That(armory.ConsumeShot(doubleId).Fired, $"{doubleId} fires the 2nd paid shot (R12145-4)");
            Check.Equal(0, armory.LoadedFor(doubleId), $"{doubleId} empty after 2nd paid shot (R12145-4)");
            Check.That(armory.BeginReload(doubleId) is not null, $"{doubleId} no free 3rd shot with 0 reserve (R12145-4)");
        }

        // Cap-and-ball 6-shot Dragoon revolver: chamber only banks ready after seating & capping (RevolverCapEnd = 92%),
        // and firing ready chambers mid-seating preserves the paid unseated chamber with zero reserve (R12145-4).
        armory.RestockAll();
        armory.Handling.EquipImmediate(WeaponCatalog.DragoonRevolverId);
        FirearmSpec dragSpec = FirearmSpecs.Get(WeaponCatalog.DragoonRevolverId);
        for (int i = 0; i < 6; i++)
            Check.That(armory.ConsumeShot(WeaponCatalog.DragoonRevolverId).Fired, $"dragoon shot #{i + 1}");
        Check.Equal(0, armory.LoadedFor(WeaponCatalog.DragoonRevolverId), "dragoon cylinder empty after 6 shots");
        armory.SetReserve(FirearmAmmoPool.RevolverBall, 3);
        armory.Step(dragSpec.RecoverySeconds + 0.05f);
        Check.That(armory.BeginReload(WeaponCatalog.DragoonRevolverId) is null, "begin 3-chamber dragoon reload (R12145-4)");
        armory.Step(dragSpec.SecondsPerUnit * 2.60f); // 2 ready, 3rd mid-seating (SeatBall: 0.48..0.78), 0 reserve
        Check.Equal(0, armory.ReserveFor(FirearmAmmoPool.RevolverBall), "dragoon committed all 3 revolver charges by 2.60 chambers");
        Check.Equal(2, armory.LoadedFor(WeaponCatalog.DragoonRevolverId), "dragoon banked 2 fully capped chambers");
        Check.Equal(FirearmReloadStage.SeatBall, armory.CurrentReload!.Value.StageFor(FirearmReloadFamily.CapAndBallRevolver),
            "dragoon chamber 3 is actively in SeatBall before partial fire (R12145-4)");
        Check.That(armory.ConsumeShot(WeaponCatalog.DragoonRevolverId).Fired, "dragoon fires 1st ready chamber mid-seating (R12145-4)");
        Check.That(armory.ConsumeShot(WeaponCatalog.DragoonRevolverId).Fired, "dragoon fires 2nd ready chamber mid-seating (R12145-4)");
        Check.Equal(0, armory.LoadedFor(WeaponCatalog.DragoonRevolverId), "dragoon has 0 ready chambers left after firing both ready ones");
        Check.That(armory.ReloadFor(WeaponCatalog.DragoonRevolverId) is { UnitsTarget: 1, UnitsCharged: 1, UnitsReady: 0 },
            "dragoon preserves the 3rd paid unseated chamber across both shots (R12145-4)");
        Check.Equal(FirearmReloadStage.SeatBall, armory.ReloadFor(WeaponCatalog.DragoonRevolverId)!.Value.StageFor(FirearmReloadFamily.CapAndBallRevolver),
            "preserved dragoon chamber 3 stays at SeatBall stage after firing ready chambers (R12145-4)");
        Check.That(!armory.CanFire(WeaponCatalog.DragoonRevolverId, out _), "unseated 3rd dragoon chamber cannot fire yet (R12145-4)");
        Check.That(armory.BeginReload(WeaponCatalog.DragoonRevolverId) is null, "dragoon resumes 3rd paid chamber with 0 reserve (R12145-4)");
        armory.Step(dragSpec.RecoverySeconds + FirearmHandling.RegripSeconds + dragSpec.SecondsPerUnit + 0.1f);
        Check.Equal(1, armory.LoadedFor(WeaponCatalog.DragoonRevolverId), "dragoon finishes with exactly 1 more ready chamber (R12145-4)");
        Check.That(armory.ConsumeShot(WeaponCatalog.DragoonRevolverId).Fired, "dragoon fires the 3rd paid chamber (R12145-4)");
        Check.Equal(0, armory.LoadedFor(WeaponCatalog.DragoonRevolverId), "dragoon empty after 3 paid shots (R12145-4)");
        Check.That(armory.BeginReload(WeaponCatalog.DragoonRevolverId) is not null, "dragoon refuses 4th reload with 0 reserve (R12145-4)");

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
        for (int i = 0; i < 24; i++) harness.Update(); // finish HeldHands draw (#13194)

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
        for (int i = 0; i < 24; i++) harness.Update(); // finish HeldHands draw (#13194)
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
        for (int i = 0; i < 24; i++) harness.Update(); // finish HeldHands draw (#13194)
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
        for (int i = 0; i < 24; i++) harness.Update(); // finish HeldHands draw (#13194)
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

    private static DebugRoomSpec OpenBallisticsHall { get; } = new(
        "open-ballistics-hall",
        "Open Ballistics Hall",
        "Open test bay for Holds (shut bower / seizing holder) and Bystander protection verification (#12145 R12145-1, R12145-2).",
        VoxelSurfaceMode.GreedyCubes,
        AllowEditing: false,
        () =>
        {
            DebugRoomBuilder room = new(32, 14, 32);
            room.AddEnclosedChamber(0, 0, 31, 31, BlockId.Stone, BlockId.Stone, 10);
            return room.Build(spawnFeet: new Vector3(16.5f, 2f, 22.5f));
        });

    internal static void HoldsAndBystanderProtection()
    {
        using ProductHarness harness = new();
        List<bool> townHeard = [];
        TownFolk folk = null!;

        harness.Call(p =>
        {
            p.ProbePlayer.EnterDebugRoom(OpenBallisticsHall);
            DebugRoomSession room = p.ProbePlayer.ActiveDebugRoom!;
            folk = new TownFolk(p.ProbeActors.Ledger, () => p.ProbeActors.Roster, p.ProbeActors.PlaceOf(room.CreatureSpace));
            p.ProbeActors.Folk = folk;
            TownBlows blows = new(p.ProbeActors, p.ProbeFrame, new Cues(), (_, landed) => townHeard.Add(landed));
            folk.Came = (one, actor) => blows.Attach(one, actor);
        });

        PersonRecord MakeKeeper(string name, ulong id) => new(
            new PersonId(id), PersonOriginKind.TownSlot, "test", name, name, "", "none", HouseholdKind.None,
            PersonGender.Female, PersonAgeBand.Adult, "keeper", "keeper", "", "", Wealth: default,
            Home: new PersonAnchorRef(0, 0, "hall", "", "", null, null), Work: null, TraitTags: [], 0, 0,
            new PersonLookSpec("", "", "", 0, HeightMetres: 1.7, 0, 0, 0, "", "", "", "", "", new Dictionary<string, string>(), []), 0);

        Townsperson PlaceKeeper(string name, ulong id, float rx, float rz) => harness.Call(p =>
        {
            Vector3 at = p.ProbePlayer.ActiveDebugRoom!.ToSession(new Vector3(rx, 2f, rz));
            TownAnchor spot = new("hall", TownAnchorKind.StreetStroll, (at.X, at.Y, at.Z), 0, 0, 0, "hall", Service: null, Covered: false);
            Townsperson one = new(MakeKeeper(name, id), spot) { State = TownPersonState.Anchored, WorldPos = at };
            folk.Call([one]);
            return one;
        });

        // --- R12145-1A: Firing horizontally inside a shut folding-bower hits the bower's Holds membrane and cuts it open! ---
        harness.Call(p =>
        {
            DebugRoomSession room = p.ProbePlayer.ActiveDebugRoom!;
            p.ProbeCreatures.SetSpacePassive(room.CreatureSpace, false, new Vector2(4f, 4f), new Vector2(28f, 28f));
            int spawned = p.ProbeCreatures.SpawnInSpace(room.CreatureSpace, "folding-bower", room.ToSession(new Vector3(16.5f, 2f, 22.5f)), 1, "default");
            Check.Equal(1, spawned, "spawned folding-bower at player feet (R12145-1)");
            p.ProbePlayer.LookTo(0d, 0d); // Strictly horizontal at eye height (well above feet + 0.8 m BowerRound point!)
            p.ProbeCombat.SelectWeaponFromCommand(WeaponCatalog.DragoonRevolverId);
        });

        bool HasHoldTarget() => harness.Call(p =>
        {
            StrikeReach reach = new(p.ProbePlayer.WorldEyePosition, p.ProbePlayer.AimForward, p.ProbePlayer.WorldFeetPosition);
            foreach (RustyWorlds.Actors.ActorId who in p.ProbeActors.Roster.Awake)
            {
                if (p.ProbeActors.Roster.TryGet(who, out Rusty.Engine.Entities.Actor? actor)
                    && actor.TryGet(out Strikable? one)
                    && one.Find(reach) is { Holds: true })
                {
                    return true;
                }
            }
            return false;
        });

        // Step until the bower finishes its 1.5 s creak tell and snaps shut around the player (BowerRound supplies Holds=true, Radius=0).
        bool bowerShut = false;
        for (int i = 0; i < 240; i++)
        {
            harness.Update();
            if (HasHoldTarget())
            {
                bowerShut = true;
                break;
            }
        }
        Check.That(bowerShut, "folding-bower closed around the player and supplies a Holds=true target (R12145-1)");

        BallisticsModule ballistics = harness.Product.ProbeCombat.Ballistics!;
        long actorHitsBeforeBower = ballistics.ActorHits;
        // 3 horizontal shots at eye height hit the membrane and cut the bower open (blows=3 in kinds.json)!
        for (int shot = 0; shot < 3; shot++)
        {
            harness.Update(InputEvents.PointerButton(PointerButton.Primary, InputEdge.Pressed), InputEvents.PointerButton(PointerButton.Primary, InputEdge.Released));
            for (int f = 0; f < 40; f++) harness.Update();
        }
        Check.Equal(actorHitsBeforeBower + 3L, ballistics.ActorHits,
            $"3 horizontal shots inside shut bower all hit the Holds membrane (actorHits {actorHitsBeforeBower} -> {ballistics.ActorHits}, R12145-1)");
        Check.That(harness.Product.ProbeCreatures.LastStrike.Contains("bower", StringComparison.OrdinalIgnoreCase),
            $"bower membrane received the firearm strikes (lastStrike='{harness.Product.ProbeCreatures.LastStrike}', R12145-1)");
        Check.That(!HasHoldTarget(), "3 firearm shots cut through the shut bower membrane and opened it (R12145-1)");

        // --- R12145-1B: Firing a flintlock AWAY from a seizing niche-unfolder behind aim still hits the seizing holder and frees the player! ---
        harness.Call(p =>
        {
            DebugRoomSession room = p.ProbePlayer.ActiveDebugRoom!;
            p.ProbeCreatures.ClearSpace(room.CreatureSpace);
            p.ProbePlayer.Vitals.Restore(p.ProbePlayer.Vitals.MaximumHealth, 0);
            p.ProbePlayer.MoveWithinSeparateSpace(room.ToSession(new Vector3(16.5f, 2f, 22.5f)));
            p.ProbePlayer.LookTo(0d, 0d); // Facing -Z (away from unfolder placed behind at z = 24.3!)
            int spawned = p.ProbeCreatures.SpawnInSpace(room.CreatureSpace, "niche-unfolder", room.ToSession(new Vector3(16.5f, 2f, 24.3f)), 1, "default");
            Check.Equal(1, spawned, "spawned niche-unfolder behind the player (R12145-1)");
            p.ProbeCombat.SelectWeaponFromCommand(WeaponCatalog.FlintlockPistolId);
            p.ProbeCombat.Armory.RestockAll();
        });

        bool seized = false;
        for (int i = 0; i < 180; i++)
        {
            harness.Update();
            if (harness.Product.ProbePlayer.Hazards.SeizedBy is not null)
            {
                seized = true;
                break;
            }
        }
        Check.That(seized, "niche-unfolder behind the player seized them (R12145-1)");
        Check.That(HasHoldTarget(), "seizing niche-unfolder exposes Holds=true even while behind player aim (R12145-1)");

        // Keep firing straight forward (180 degrees opposite the seizing unfolder!) until the roll lands and breaks the hold.
        long hitsBeforeUnfolder = ballistics.ActorHits;
        for (int attempt = 0; attempt < 4 && harness.Product.ProbePlayer.Hazards.SeizedBy is not null; attempt++)
        {
            harness.Call(p =>
            {
                p.ProbePlayer.LookTo(0d, 0d);
                p.ProbeCombat.Armory.RestockAll();
            });
            harness.Update(InputEvents.PointerButton(PointerButton.Primary, InputEdge.Pressed), InputEvents.PointerButton(PointerButton.Primary, InputEdge.Released));
            for (int f = 0; f < 45; f++) harness.Update();
        }
        Check.That(ballistics.ActorHits > hitsBeforeUnfolder,
            $"flintlock fired away from seizing niche-unfolder still hit the holder via Holds priority (actorHits {hitsBeforeUnfolder} -> {ballistics.ActorHits}, R12145-1)");
        Check.That(harness.Product.ProbePlayer.Hazards.SeizedBy is null,
            $"striking seizing niche-unfolder with firearm broke its hold (lastStrike='{harness.Product.ProbeCreatures.LastStrike}', R12145-1)");

        // Clear the fixtures and restore player vitals for bystander tests.
        harness.Call(p =>
        {
            DebugRoomSession room = p.ProbePlayer.ActiveDebugRoom!;
            p.ProbeCreatures.ClearSpace(room.CreatureSpace);
            p.ProbePlayer.Vitals.Restore(p.ProbePlayer.Vitals.MaximumHealth, 0);
            p.ProbeCreatures.SetSpacePassive(room.CreatureSpace, true, new Vector2(4f, 4f), new Vector2(28f, 28f));
        });
        for (int i = 0; i < 40; i++) harness.Update();

        // --- R12145-2A: Over-penetrating Flintlock Musket (Penetration 4.6 > 3.0) through a creature spares the keeper directly behind it! ---
        Townsperson keeperBehind = PlaceKeeper("keeper-behind", 9001UL, 16.5f, 14.0f);
        harness.Call(p =>
        {
            DebugRoomSession room = p.ProbePlayer.ActiveDebugRoom!;
            p.ProbePlayer.MoveWithinSeparateSpace(room.ToSession(new Vector3(16.5f, 2f, 22.5f)));
            int spawned = p.ProbeCreatures.SpawnInSpace(room.CreatureSpace, "gaunt", room.ToSession(new Vector3(16.5f, 2f, 18.0f)), 1, "idle");
            Check.Equal(1, spawned, "spawned gaunt directly in front of keeper (R12145-2)");
            p.ProbePlayer.LookTo(0d, 0d);
            p.ProbeCombat.SelectWeaponFromCommand(WeaponCatalog.FlintlockMusketId);
            p.ProbeCombat.Armory.RestockAll();
        });
        for (int i = 0; i < 24; i++) harness.Update(); // finish HeldHands draw (#13194)

        long hitsBeforeOverpen = ballistics.ActorHits;
        townHeard.Clear();
        harness.Update(InputEvents.PointerButton(PointerButton.Primary, InputEdge.Pressed), InputEvents.PointerButton(PointerButton.Primary, InputEdge.Released));
        for (int i = 0; i < 55; i++) harness.Update();

        Check.That(ballistics.ActorHits > hitsBeforeOverpen,
            $"flintlock musket struck the gaunt in front of the keeper (R12145-2)");
        Check.Equal(TownFolk.MostHealth, (int)keeperBehind.Health!.Current,
            "over-penetrating flintlock musket ball spares protected bystander keeper behind the creature (R12145-2)");
        Check.Equal(0, townHeard.Count,
            "keeper behind creature takes zero attack roll and town hears nothing even on miss (R12145-2)");

        // --- R12145-2B: Scatter Coach Gun (9 pellets) aimed at a creature spares a keeper standing beside/behind it! ---
        Townsperson keeperBeside = PlaceKeeper("keeper-beside", 9002UL, 17.4f, 17.8f);
        harness.Call(p =>
        {
            DebugRoomSession room = p.ProbePlayer.ActiveDebugRoom!;
            p.ProbeCreatures.ClearSpace(room.CreatureSpace);
            p.ProbeCreatures.SpawnInSpace(room.CreatureSpace, "gaunt", room.ToSession(new Vector3(16.5f, 2f, 18.0f)), 1, "idle");
            p.ProbePlayer.LookTo(0d, 0d);
            p.ProbeCombat.SelectWeaponFromCommand(WeaponCatalog.CoachGunId);
            p.ProbeCombat.Armory.RestockAll();
        });
        for (int i = 0; i < 24; i++) harness.Update(); // finish HeldHands draw (#13194)

        townHeard.Clear();
        harness.Update(InputEvents.PointerButton(PointerButton.Primary, InputEdge.Pressed), InputEvents.PointerButton(PointerButton.Primary, InputEdge.Released));
        for (int i = 0; i < 50; i++) harness.Update();

        Check.Equal(TownFolk.MostHealth, (int)keeperBeside.Health!.Current,
            "incidental scatter coach gun pellets spare bystander beside the intended creature (R12145-2)");
        Check.Equal(TownFolk.MostHealth, (int)keeperBehind.Health!.Current,
            "incidental scatter coach gun pellets spare bystander behind the intended creature (R12145-2)");
        Check.Equal(0, townHeard.Count,
            "no bystander hears incidental scatter pellets when aimed at a creature (R12145-2)");

        // --- R12145-2C: Remove the creature and aim directly at keeperBehind with scatter Coach Gun ->
        //     directly targeted keeperBehind CAN be hit (once per trigger pull), while neighboring keeperBeside stays spared! ---
        harness.Call(p =>
        {
            DebugRoomSession room = p.ProbePlayer.ActiveDebugRoom!;
            p.ProbeCreatures.ClearSpace(room.CreatureSpace);
            keeperBeside.WorldPos = room.ToSession(new Vector3(17.5f, 2f, 14.0f));
            p.ProbePlayer.LookTo(0d, -0.02d); // Straight at keeperBehind's torso at (16.5, 2..3.7, 14.0)
            p.ProbeCombat.SelectWeaponFromCommand(WeaponCatalog.CoachGunId);
        });
        for (int i = 0; i < 24; i++) harness.Update(); // finish HeldHands draw (#13194)

        townHeard.Clear();
        for (int attempt = 0; attempt < 6 && (int)keeperBehind.Health!.Current == TownFolk.MostHealth; attempt++)
        {
            harness.Call(p => p.ProbeCombat.Armory.RestockAll());
            harness.Update(InputEvents.PointerButton(PointerButton.Primary, InputEdge.Pressed), InputEvents.PointerButton(PointerButton.Primary, InputEdge.Released));
            for (int i = 0; i < 55; i++) harness.Update();
        }

        Check.That(townHeard.Count > 0, "directly targeted keeper receives firearm shot roll and alerts town (R12145-2)");
        Check.That((int)keeperBehind.Health!.Current < TownFolk.MostHealth,
            $"directly targeted keeper can still be hit and hurt ({keeperBehind.Health!.Current}/{TownFolk.MostHealth}, R12145-2)");
        Check.Equal(TownFolk.MostHealth, (int)keeperBeside.Health!.Current,
            "second bystander standing beside directly aimed keeper is still spared by scatter ShotGroup (R12145-2)");
    }

    internal static void LiveStrikesMeleeAndStagger()
    {
        using ProductHarness harness = new();
        List<bool> townHeard = [];
        TownFolk folk = null!;

        harness.Call(p =>
        {
            p.ProbePlayer.EnterDebugRoom(OpenBallisticsHall);
            DebugRoomSession room = p.ProbePlayer.ActiveDebugRoom!;
            p.ProbeCreatures.SetSpacePassive(room.CreatureSpace, true, new Vector2(4f, 4f), new Vector2(28f, 28f));
            folk = new TownFolk(p.ProbeActors.Ledger, () => p.ProbeActors.Roster, p.ProbeActors.PlaceOf(room.CreatureSpace));
            p.ProbeActors.Folk = folk;
            TownBlows blows = new(p.ProbeActors, p.ProbeFrame, new Cues(), (_, landed) => townHeard.Add(landed));
            folk.Came = (one, actor) => blows.Attach(one, actor);
            p.ProbeCombat.SelectWeaponFromCommand(WeaponCatalog.BladeId);
            p.ProbeCombat.Swing.Log.Switch(true);
        });

        // --- R13109-3: Bound StrikeLog.Now advances 1:1 with simulation time (NOT 2x) ---
        double logNowStart = harness.Call(p => p.ProbeCombat.Swing.Log.Now);
        for (int i = 0; i < 60; i++) harness.Update();
        double logNowElapsed = harness.Call(p => p.ProbeCombat.Swing.Log.Now - logNowStart);
        Check.That(Math.Abs(logNowElapsed - 1.0d) < 0.05d,
            $"bound StrikeLog.Now advances 1.0 s over 60 ticks rather than 2x (got {logNowElapsed:F3} s, R13109-3)");

        // --- R13109-1: Normal live melee swing runs through RustyWorlds.Actors.Strikes and resolves ONCE ---
        RustyWorlds.Actors.ActorId targetActorId = default;
        int initialHp = 0;
        harness.Call(p =>
        {
            DebugRoomSession room = p.ProbePlayer.ActiveDebugRoom!;
            int spawned = p.ProbeCreatures.SpawnInSpace(room.CreatureSpace, "gaunt", room.ToSession(new Vector3(16.5f, 2f, 20.8f)), 1, "default");
            Check.Equal(1, spawned, "spawned gaunt 1.7 m north of player (R13109-1)");
            p.ProbePlayer.LookTo(0d, 0d);
            // Locate the spawned gaunt in the live Roster and give it high health so we can observe exact single-swing damage.
            foreach (RustyWorlds.Actors.ActorId who in p.ProbeActors.Roster.Awake)
            {
                if (who == p.ProbeActors.Player) continue;
                if (p.ProbeActors.Roster.TryGet(who, out Rusty.Engine.Entities.Actor? actor) && actor.TryGet(out Creature? c))
                {
                    targetActorId = who;
                    initialHp = c.HealthLeft;
                    break;
                }
            }
        });
        Check.That(initialHp > 0, $"found live gaunt in Roster with HP={initialHp} (R13109-1)");
        harness.Update(); // sync Roster.Walk positions before swinging

        int logCountBefore = harness.Call(p => p.ProbeCombat.Swing.Log.Last.Count);
        harness.Update(InputEvents.PointerButton(PointerButton.Primary, InputEdge.Pressed), InputEvents.PointerButton(PointerButton.Primary, InputEdge.Released));

        (bool strikesOwns, RustyWorlds.Actors.DoingIs doingIs, string? attackName) = harness.Call(p =>
        {
            p.ProbeActors.Roster.TryGet(p.ProbeActors.Player, out Rusty.Engine.Entities.Actor? pa);
            pa!.TryGet(out RustyWorlds.Actors.Doing? pd);
            return (p.ProbeCombat.Swing.StrikesOwnsActiveSwing, pd!.Is, pd.Attack?.Name);
        });
        Check.That(strikesOwns, "live melee swing is owned by RustyWorlds.Actors.Strikes (R13109-1)");
        Check.That(doingIs is RustyWorlds.Actors.DoingIs.Warning or RustyWorlds.Actors.DoingIs.Committed or RustyWorlds.Actors.DoingIs.Strike,
            $"player roster Doing enters attack phase under Strikes (got {doingIs}, R13109-1)");
        Check.Equal(WeaponCatalog.BladeId, attackName, "player roster Doing.Attack names the swung blade (R13109-1)");

        // Step through the swing and verify it resolves ONCE in StrikeLog and finishes back to DoingIs.Free.
        for (int i = 0; i < 45; i++) harness.Update();

        (RustyWorlds.Actors.DoingIs afterDoing, int logDelta, int hpAfterOneSwing) = harness.Call(p =>
        {
            p.ProbeActors.Roster.TryGet(p.ProbeActors.Player, out Rusty.Engine.Entities.Actor? pa);
            pa!.TryGet(out RustyWorlds.Actors.Doing? pd);
            int hp = p.ProbeActors.Roster.TryGet(targetActorId, out Rusty.Engine.Entities.Actor? ta)
                ? (int)Math.Round(GameActors.HealthOf(ta).Current)
                : 0;
            return (pd!.Is, p.ProbeCombat.Swing.Log.Last.Count - logCountBefore, hp);
        });
        Check.Equal(RustyWorlds.Actors.DoingIs.Free, afterDoing, "player roster Doing returns to Free after recovery (R13109-1)");
        Check.Equal(1, logDelta, $"one live melee swing logs exactly 1 entry in StrikeLog (got {logDelta}, R13109-1)");

        // Confirm blade deals damage across at most 6 swings (guaranteed hit even if first roll misses) and each hit deals single-blow damage, never double.
        int maxSingleBlow = WeaponCatalog.Blade.AttackFor(harness.Product.ProbePlayer.Sheet.Attributes, harness.Product.ProbePlayer.Sheet.Unarmed).Power * 2;
        Check.That(initialHp - hpAfterOneSwing <= maxSingleBlow,
            $"single swing never double-hits target (lost {initialHp - hpAfterOneSwing} <= maxCrit {maxSingleBlow}, R13109-1)");
        for (int attempt = 0; attempt < 5 && hpAfterOneSwing == initialHp; attempt++)
        {
            harness.Update(InputEvents.PointerButton(PointerButton.Primary, InputEdge.Pressed), InputEvents.PointerButton(PointerButton.Primary, InputEdge.Released));
            for (int i = 0; i < 45; i++) harness.Update();
            hpAfterOneSwing = harness.Call(p => p.ProbeActors.Roster.TryGet(targetActorId, out Rusty.Engine.Entities.Actor? ta)
                ? (int)Math.Round(GameActors.HealthOf(ta).Current)
                : 0);
        }
        Check.That(hpAfterOneSwing < initialHp, $"live Strikes melee swing harms roster gaunt ({initialHp} -> {hpAfterOneSwing}, R13109-1)");

        // --- R13109-1B: Bystander protection (#12612) & only intended deaths under live Strikes ---
        PersonRecord MakeKeeper(string name, ulong id) => new(
            new PersonId(id), PersonOriginKind.TownSlot, "test", name, name, "", "none", HouseholdKind.None,
            PersonGender.Female, PersonAgeBand.Adult, "keeper", "keeper", "", "", Wealth: default,
            Home: new PersonAnchorRef(0, 0, "hall", "", "", null, null), Work: null, TraitTags: [], 0, 0,
            new PersonLookSpec("", "", "", 0, HeightMetres: 1.7, 0, 0, 0, "", "", "", "", "", new Dictionary<string, string>(), []), 0);

        Townsperson bystander = harness.Call(p =>
        {
            DebugRoomSession room = p.ProbePlayer.ActiveDebugRoom!;
            p.ProbeCreatures.ClearSpace(room.CreatureSpace);
            // Place off-center inside blade's wide sweep arc, not on player's crosshair ray.
            Vector3 at = room.ToSession(new Vector3(17.3f, 2f, 21.1f));
            TownAnchor spot = new("hall", TownAnchorKind.StreetStroll, (at.X, at.Y, at.Z), 0, 0, 0, "hall", Service: null, Covered: false);
            Townsperson one = new(MakeKeeper("Ada", 99109UL), spot) { State = TownPersonState.Anchored, WorldPos = at };
            folk.Call([one]);
            p.ProbePlayer.LookTo(0d, 0d);
            return one;
        });
        harness.Update();
        townHeard.Clear();
        harness.Update(InputEvents.PointerButton(PointerButton.Primary, InputEdge.Pressed), InputEvents.PointerButton(PointerButton.Primary, InputEdge.Released));
        for (int i = 0; i < 45; i++) harness.Update();
        Check.Equal(TownFolk.MostHealth, (int)bystander.Health!.Current, "off-aim townsperson bystander is spared by live Strikes melee sweep (R13109-1)");
        Check.Equal(0, townHeard.Count, "spared off-aim bystander does not take fright (R13109-1)");

        // --- R13109-1C: Firearms still fly physically through BallisticsModule (#12145) ---
        long shotsBefore = harness.Product.ProbeCombat.Ballistics!.ProjectilesLaunched;
        harness.Call(p =>
        {
            p.ProbeCombat.SelectWeaponFromCommand(WeaponCatalog.FlintlockPistolId);
            p.ProbeCombat.Armory.RestockAll();
        });
        for (int i = 0; i < 24; i++) harness.Update(); // finish HeldHands draw (#13194)
        harness.Update(InputEvents.PointerButton(PointerButton.Primary, InputEdge.Pressed), InputEvents.PointerButton(PointerButton.Primary, InputEdge.Released));
        Check.That(!harness.Product.ProbeCombat.Swing.StrikesOwnsActiveSwing, "firearm shot uses BallisticsModule rather than melee Strikes (R13109-1)");
        // Step past the flintlock ignition lock delay (~0.10 s) and firearm recovery before switching to Hatchet.
        for (int i = 0; i < 45; i++) harness.Update();
        Check.Equal(shotsBefore + 1L, harness.Product.ProbeCombat.Ballistics!.ProjectilesLaunched, "firearm still launches physical musket ball (R13109-1)");

        // --- R13109-2: Staggering a hunter mid-bite-windup cancels its pending blow; a later bite lands after recovery ---
        harness.Call(p =>
        {
            DebugRoomSession room = p.ProbePlayer.ActiveDebugRoom!;
            p.ProbeCreatures.ClearSpace(room.CreatureSpace);
            p.ProbeCreatures.SetSpacePassive(room.CreatureSpace, false, new Vector2(4f, 4f), new Vector2(28f, 28f));
            // axe-beak has 110 HP (survives a heavy Hatchet blow nonlethally), 4.5 m reach, and 0.46 s windup with no display delay.
            int spawned = p.ProbeCreatures.SpawnInSpace(room.CreatureSpace, "axe-beak", room.ToSession(new Vector3(16.5f, 2f, 20.9f)), 1, "default");
            Check.Equal(1, spawned, "spawned hostile axe-beak in bite reach (R13109-2)");
            p.ProbePlayer.LookTo(0d, 0d);
            p.ProbeCombat.SelectWeaponFromCommand(WeaponCatalog.HatchetId);
        });
        for (int i = 0; i < 24; i++) harness.Update(); // finish HeldHands draw (#13194)

        // Find the live hostile axe-beak and prime a bite windup directly, then stagger it with a heavy Hatchet blow!
        Creature hostileGaunt = harness.Call(p =>
        {
            foreach (RustyWorlds.Actors.ActorId who in p.ProbeActors.Roster.Awake)
            {
                if (who != p.ProbeActors.Player
                    && p.ProbeActors.Roster.TryGet(who, out Rusty.Engine.Entities.Actor? actor)
                    && actor.TryGet(out Creature? c))
                    return c;
            }
            throw new InvalidOperationException("Hostile axe-beak not found in Roster");
        });

        int playerHpBefore = harness.Call(p =>
        {
            p.ProbePlayer.Vitals.Restore(p.ProbePlayer.Vitals.MaximumHealth, 0);
            HunterRules.Bite(hostileGaunt.Hunter, hostileGaunt.Kind.Attack, 0.70d);
            Check.That(hostileGaunt.Hunter.Blow is not null && hostileGaunt.Hunter.BlowInSeconds > 0d,
                "hunter has an active pending bite blow before stagger (R13109-2)");
            return p.ProbePlayer.Vitals.State.Health;
        });

        bool staggeredByLiveHit = false;
        for (int attempt = 0; attempt < 6 && !staggeredByLiveHit; attempt++)
        {
            int hpBeforeHit = hostileGaunt.HealthLeft;
            harness.Call(p =>
            {
                p.ProbeActors.SetHealth(hostileGaunt.Who, hostileGaunt.MostHealth);
                p.ProbePlayer.Vitals.Restore(p.ProbePlayer.Vitals.MaximumHealth, 0);
                HunterRules.Bite(hostileGaunt.Hunter, hostileGaunt.Kind.Attack, 0.70d);
                // Keep BlowInSeconds long enough to outlast Hatchet windup (0.24s) so the hit lands mid-windup!
                hostileGaunt.Hunter.BlowInSeconds = 0.45d;
            });
            playerHpBefore = harness.Product.ProbePlayer.Vitals.State.Health;
            harness.Update(InputEvents.PointerButton(PointerButton.Primary, InputEdge.Pressed), InputEvents.PointerButton(PointerButton.Primary, InputEdge.Released));
            for (int tick = 0; tick < 20; tick++) harness.Update(); // ~0.33s: Hatchet strike lands while hunter is still mid-windup!
            if (hostileGaunt.HealthLeft < hpBeforeHit)
            {
                staggeredByLiveHit = true;
                Check.That(hostileGaunt.HealthLeft > 0, "heavy Hatchet blow is nonlethal on full-health axe-beak (R13109-2)");
                Check.That(hostileGaunt.Hunter.Blow is null && hostileGaunt.Hunter.BlowInSeconds <= 0d && hostileGaunt.Hunter.BiteSeconds <= 0d,
                    "heavy melee stagger clears Hunter.Blow, BlowInSeconds, and BiteSeconds mid-windup (R13109-2)");
                Check.That(harness.Product.ProbeCombat.Swing.IsCreatureStaggered(hostileGaunt.Id, hostileGaunt.Who),
                    "staggered axe-beak reports IsCreatureStaggered=true on live Roster Doing (R13109-2)");
            }
            else
            {
                for (int tick = 0; tick < 35; tick++) harness.Update();
            }
        }
        Check.That(staggeredByLiveHit, "heavy Hatchet blow landed mid-windup to stagger axe-beak (R13109-2)");

        // Advance past the original BlowInSeconds (0.45s -> 25 more ticks ~0.75s total while still staggered) -> ZERO damage to player!
        for (int tick = 0; tick < 25; tick++) harness.Update();
        Check.Equal(playerHpBefore, harness.Product.ProbePlayer.Vitals.State.Health,
            "advancing past staggered hunter's original bite contact time causes zero damage (R13109-2)");

        // Advance past stagger recovery (~1.2s) and confirm a subsequent bite CAN land normally once recovered!
        for (int tick = 0; tick < 60; tick++) harness.Update();
        Check.That(!harness.Product.ProbeCombat.Swing.IsCreatureStaggered(hostileGaunt.Id, hostileGaunt.Who),
            "axe-beak recovers from stagger on Strikes clock (R13109-2)");
        bool laterBiteLanded = false;
        // Allow up to 4 axe-beak cooldown cycles (180 ticks each) so a single keyed evasion miss after knockback cannot flake CI.
        for (int tick = 0; tick < 720; tick++)
        {
            harness.Update();
            if (harness.Product.ProbePlayer.Vitals.State.Health < playerHpBefore)
            {
                laterBiteLanded = true;
                break;
            }
        }
        Check.That(laterBiteLanded, "recovered hunter lands a subsequent bite after stagger ends (R13109-2)");

        // --- R13109-5: Live Strikes melee preserves Holds targeting for seizing fixtures (behind aim & beyond short weapon reach) ---
        harness.Call(p =>
        {
            DebugRoomSession room = p.ProbePlayer.ActiveDebugRoom!;
            p.ProbeCreatures.ClearSpace(room.CreatureSpace);
            p.ProbeCreatures.SetSpacePassive(room.CreatureSpace, false, new Vector2(4f, 4f), new Vector2(28f, 28f));
            p.ProbePlayer.Vitals.Restore(p.ProbePlayer.Vitals.MaximumHealth, 0);
            p.ProbePlayer.MoveWithinSeparateSpace(room.ToSession(new Vector3(16.5f, 2f, 22.5f)));
            p.ProbePlayer.LookTo(0d, 0d); // Facing -Z (180 degrees away from seizing unfolder behind at z=25.05!)
            // Place niche-unfolder 2.55 m behind player: within unfolder's 2.9 m grab reach, BEYOND Bowie Knife's 2.05 m normal reach!
            int spawned = p.ProbeCreatures.SpawnInSpace(room.CreatureSpace, "niche-unfolder", room.ToSession(new Vector3(16.5f, 2f, 25.05f)), 1, "default");
            Check.Equal(1, spawned, "spawned niche-unfolder 2.55 m behind player (R13109-5)");
            p.ProbeCombat.SelectWeaponFromCommand(WeaponCatalog.BowieId);
        });

        bool seizedByUnfolder = false;
        for (int i = 0; i < 180; i++)
        {
            harness.Update();
            if (harness.Product.ProbePlayer.Hazards.SeizedBy is not null)
            {
                seizedByUnfolder = true;
                break;
            }
        }
        Check.That(seizedByUnfolder, "niche-unfolder 2.55 m behind player seized them (R13109-5)");

        // Place a closer gaunt directly in front of player's nose (1.4 m ahead) so only Holds priority chooses the unfolder behind!
        (Creature unfolder, Creature frontGaunt) = harness.Call(p =>
        {
            DebugRoomSession room = p.ProbePlayer.ActiveDebugRoom!;
            Vector3 feetNow = p.ProbePlayer.WorldFeetPosition;
            int spawned = p.ProbeCreatures.SpawnInSpace(room.CreatureSpace, "gaunt", new Vector3(feetNow.X, feetNow.Y, feetNow.Z - 1.4f), 1, "default");
            Check.Equal(1, spawned, "spawned closer gaunt directly in front of seized player (R13109-5)");
            Creature? foundUnfolder = null;
            Creature? foundGaunt = null;
            foreach (RustyWorlds.Actors.ActorId who in p.ProbeActors.Roster.Awake)
            {
                if (who == p.ProbeActors.Player) continue;
                if (p.ProbeActors.Roster.TryGet(who, out Rusty.Engine.Entities.Actor? actor) && actor.TryGet(out Creature? c))
                {
                    if (c.Hunter.Kind.Id == "niche-unfolder") foundUnfolder = c;
                    else if (c.Hunter.Kind.Id == "gaunt") foundGaunt = c;
                }
            }
            return (foundUnfolder!, foundGaunt!);
        });
        harness.Update(); // sync Roster positions

        int unfolderHpBefore = unfolder.HealthLeft;
        int frontGauntHpBefore = frontGaunt.HealthLeft;
        bool sawStrikesOwnBreakFree = false;
        for (int attempt = 0; attempt < 6 && harness.Product.ProbePlayer.Hazards.SeizedBy is not null; attempt++)
        {
            harness.Call(p => p.ProbePlayer.LookTo(0d, 0d)); // Keep facing 180° away from unfolder!
            harness.Update(InputEvents.PointerButton(PointerButton.Primary, InputEdge.Pressed), InputEvents.PointerButton(PointerButton.Primary, InputEdge.Released));
            if (harness.Product.ProbeCombat.Swing.StrikesOwnsActiveSwing) sawStrikesOwnBreakFree = true;
            for (int f = 0; f < 30; f++) harness.Update();
        }
        Check.That(sawStrikesOwnBreakFree, "break-free Bowie swing runs through live RustyWorlds.Actors.Strikes (R13109-5)");
        Check.That(harness.Product.ProbePlayer.Hazards.SeizedBy is null,
            "live Strikes Bowie swing facing 180° away broke niche-unfolder's hold beyond normal weapon reach (R13109-5)");
        Check.That(unfolder.HealthLeft < unfolderHpBefore,
            $"seizing niche-unfolder behind player took melee damage ({unfolderHpBefore} -> {unfolder.HealthLeft}, R13109-5)");
        Check.Equal(frontGauntHpBefore, frontGaunt.HealthLeft,
            "closer gaunt directly in front took zero damage while Holds targeted the seizing unfolder (R13109-5)");

        // Also verify shut folding-bower membrane cuts open under live Strikes melee regardless of horizontal aim.
        harness.Call(p =>
        {
            DebugRoomSession room = p.ProbePlayer.ActiveDebugRoom!;
            p.ProbeCreatures.ClearSpace(room.CreatureSpace);
            p.ProbePlayer.Vitals.Restore(p.ProbePlayer.Vitals.MaximumHealth, 0);
            p.ProbePlayer.MoveWithinSeparateSpace(room.ToSession(new Vector3(16.5f, 2f, 22.5f)));
            p.ProbePlayer.LookTo(0d, 0d);
            int spawned = p.ProbeCreatures.SpawnInSpace(room.CreatureSpace, "folding-bower", room.ToSession(new Vector3(16.5f, 2f, 22.5f)), 1, "default");
            Check.Equal(1, spawned, "spawned folding-bower at player feet for live Strikes melee check (R13109-5)");
            p.ProbeCombat.SelectWeaponFromCommand(WeaponCatalog.BladeId);
        });
        bool HasBowerHold() => harness.Call(p =>
        {
            StrikeReach r = new(p.ProbePlayer.WorldEyePosition, p.ProbePlayer.AimForward, p.ProbePlayer.WorldFeetPosition);
            foreach (RustyWorlds.Actors.ActorId who in p.ProbeActors.Roster.Awake)
            {
                if (p.ProbeActors.Roster.TryGet(who, out Rusty.Engine.Entities.Actor? actor)
                    && actor.TryGet(out Strikable? one)
                    && one.Find(r) is { Holds: true })
                    return true;
            }
            return false;
        });
        bool meleeBowerShut = false;
        for (int i = 0; i < 240; i++)
        {
            harness.Update();
            if (HasBowerHold())
            {
                meleeBowerShut = true;
                break;
            }
        }
        Check.That(meleeBowerShut, "folding-bower closed around player for live Strikes melee test (R13109-5)");
        for (int cut = 0; cut < 3; cut++)
        {
            harness.Update(InputEvents.PointerButton(PointerButton.Primary, InputEdge.Pressed), InputEvents.PointerButton(PointerButton.Primary, InputEdge.Released));
            Check.That(harness.Product.ProbeCombat.Swing.StrikesOwnsActiveSwing, "shut bower melee swing runs through live Strikes (R13109-5)");
            for (int f = 0; f < 45; f++) harness.Update();
        }
        Check.That(!HasBowerHold(), "3 live Strikes melee swings cut shut folding-bower membrane open (R13109-5)");

        // --- R13109-4: Live Strikes melee skips invisible submerged wildlife (no damage, no target slot consumed) and hits once surfaced ---
        harness.Call(p =>
        {
            p.ProbePlayer.ReturnFromSeparateSpace();
            p.ProbeWildlife.SleepAll();
            p.ProbePlayer.Vitals.Restore(p.ProbePlayer.Vitals.MaximumHealth, 0);
            p.ProbeCombat.SelectWeaponFromCommand(WeaponCatalog.BowieId); // MaxTargetsPerSwing == 1!
        });
        for (int i = 0; i < 24; i++) harness.Update(); // finish HeldHands draw (#13194)

        (RustyWorlds.Actors.ActorId subId, WildlifeMember subMember, RustyWorlds.Actors.ActorId surfId, WildlifeMember surfMember) = harness.Call(p =>
        {
            string spawnedText = p.ProbeWildlife.Spawn("giant-beaver", east: 0, south: -1.6, size: 2, pressed: PressedResponse.Stand);
            Check.That(!spawnedText.Contains("sanctuary", StringComparison.OrdinalIgnoreCase) && !spawnedText.Contains("no kind", StringComparison.OrdinalIgnoreCase),
                $"spawned 2 calm giant beavers in overworld ({spawnedText}, R13109-4)");
            List<(RustyWorlds.Actors.ActorId Id, WildlifeMember Member)> beavers = [];
            foreach (RustyWorlds.Actors.ActorId who in p.ProbeActors.Roster.Awake)
            {
                if (p.ProbeActors.Roster.TryGet(who, out Rusty.Engine.Entities.Actor? actor) && actor.TryGet(out WildlifeMember? m))
                    beavers.Add((who, m));
            }
            Check.Equal(2, beavers.Count, "2 giant beavers registered in live Roster (R13109-4)");
            Vector3 feet = p.ProbePlayer.WorldFeetPosition;
            // Place submerged beaver closer (1.2 m ahead) and surfaced beaver behind it (1.75 m ahead), both inside Bowie's 2.05 m reach!
            Vector2 subPos = new(feet.X, feet.Z - 1.2f);
            Vector2 surfPos = new(feet.X, feet.Z - 1.75f);
            beavers[0].Member.Position = subPos;
            beavers[0].Member.Under = true;
            beavers[0].Member.Struck = false;
            p.ProbeActors.Roster.Walk(beavers[0].Id, new Vector3(subPos.X, feet.Y, subPos.Y), 0f);
            beavers[1].Member.Position = surfPos;
            beavers[1].Member.Under = false;
            beavers[1].Member.Struck = false;
            p.ProbeActors.Roster.Walk(beavers[1].Id, new Vector3(surfPos.X, feet.Y, surfPos.Y), 0f);
            p.ProbePlayer.LookTo(0d, 0d);
            return (beavers[0].Id, beavers[0].Member, beavers[1].Id, beavers[1].Member);
        });
        harness.Update();

        double BeaverHp(RustyWorlds.Actors.ActorId id) => harness.Call(p =>
            p.ProbeActors.Roster.TryGet(id, out Rusty.Engine.Entities.Actor? a) ? GameActors.HealthOf(a).Current : 0d);

        double subHpInitial = BeaverHp(subId);
        double surfHpInitial = BeaverHp(surfId);
        Check.That(subHpInitial > 0d && surfHpInitial > 0d, "both giant beavers start alive with positive health (R13109-4)");

        // Swing single-target Bowie (MaxTargetsPerSwing=1) with submerged beaver closer in front ->
        // submerged beaver MUST take zero damage and MUST NOT consume the 1 target slot, so surfaced beaver behind it IS struck!
        bool surfHitThroughSubmerged = false;
        for (int attempt = 0; attempt < 6 && !surfHitThroughSubmerged; attempt++)
        {
            harness.Call(p =>
            {
                Vector3 feet = p.ProbePlayer.WorldFeetPosition;
                Vector2 subPos = new(feet.X, feet.Z - 1.2f);
                Vector2 surfPos = new(feet.X, feet.Z - 1.75f);
                subMember.Position = subPos;
                subMember.Under = true;
                p.ProbeActors.Roster.Walk(subId, new Vector3(subPos.X, feet.Y, subPos.Y), 0f);
                surfMember.Position = surfPos;
                surfMember.Under = false;
                p.ProbeActors.Roster.Walk(surfId, new Vector3(surfPos.X, feet.Y, surfPos.Y), 0f);
                p.ProbePlayer.LookTo(0d, 0d);
            });
            harness.Update();
            harness.Update(InputEvents.PointerButton(PointerButton.Primary, InputEdge.Pressed), InputEvents.PointerButton(PointerButton.Primary, InputEdge.Released));
            Check.That(harness.Product.ProbeCombat.Swing.StrikesOwnsActiveSwing, "overworld wildlife Bowie swing runs through live Strikes (R13109-4)");
            for (int f = 0; f < 30; f++) harness.Update();
            if (BeaverHp(surfId) < surfHpInitial)
                surfHitThroughSubmerged = true;
        }
        Check.Equal(subHpInitial, BeaverHp(subId), "submerged giant beaver takes zero damage from live Strikes melee (R13109-4)");
        Check.That(!subMember.Struck, "submerged giant beaver is never marked Struck by live Strikes melee (R13109-4)");
        Check.That(surfHitThroughSubmerged,
            $"surfaced giant beaver behind closer submerged beaver still receives single-target Bowie blow ({surfHpInitial} -> {BeaverHp(surfId)}, R13109-4)");

        // Now surface the first beaver (Under = false) -> live Strikes melee CAN strike and harm it normally!
        bool surfacedNowHit = false;
        for (int attempt = 0; attempt < 6 && !surfacedNowHit; attempt++)
        {
            harness.Call(p =>
            {
                Vector3 feet = p.ProbePlayer.WorldFeetPosition;
                Vector2 subPos = new(feet.X, feet.Z - 1.2f);
                subMember.Position = subPos;
                subMember.Under = false;
                p.ProbeActors.Roster.Walk(subId, new Vector3(subPos.X, feet.Y, subPos.Y), 0f);
                p.ProbePlayer.LookTo(0d, 0d);
            });
            harness.Update();
            harness.Update(InputEvents.PointerButton(PointerButton.Primary, InputEdge.Pressed), InputEvents.PointerButton(PointerButton.Primary, InputEdge.Released));
            for (int f = 0; f < 30; f++) harness.Update();
            if (BeaverHp(subId) < subHpInitial)
                surfacedNowHit = true;
        }
        Check.That(surfacedNowHit, $"once surfaced (Under=false), giant beaver is struck normally by live Strikes melee ({subHpInitial} -> {BeaverHp(subId)}, R13109-4)");
    }
}
