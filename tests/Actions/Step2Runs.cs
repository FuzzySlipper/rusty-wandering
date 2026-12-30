using System.Globalization;
using System.Numerics;
using CraftSurvive.Game.Modules.Actions;
using CraftSurvive.Game.Modules.Combat;
using CraftSurvive.Game.Modules.Content;
using CraftSurvive.Game.Modules.Debugging;
using CraftSurvive.Game.Modules.Dungeons;
using CraftSurvive.Game.Modules.Inventory;
using CraftSurvive.Game.Modules.Player;
using CraftSurvive.Game.Modules.Terrain;
using Rusty.Engine;
using Rusty.Engine.Input;
using RustyWorlds.Playing;
using TerrainVoxelAddress = CraftSurvive.Game.Modules.Terrain.VoxelAddress;

namespace CraftSurvive.Game.Tests;

/// <summary>
/// Step 2 (#12727) focused verification runs covering:
/// 1. Context-set completeness &amp; zero intra-set clashes across every Wandering context set (#12724 msg 55868).
/// 2. All 5 Wandering key bug fixes from docs/actions.md (KeyX clash, sub-step jump, dual Shift/Ctrl,
///    stowed firearm RMB never placing terrain, and Held/Released edges on E/F/R/Button12/Button14).
/// 3. Retired prototype controls (KeyF dig, KeyG place, KeyB, KeyT/Button13, KeyQ/KeyZ, KeyL, bare-handed
///    LMB/RMB/Button7/Button6 edits, and "buildmode" payload) doing nothing.
/// 4. Pickaxe digging (single press, hold-to-repeat PlayerKey.While, words `dig`/`dig down`, early-strike
///    buffer, refusal without pickaxe in hand) and starting pack (Pickaxe + BlacksmithHammer in pack, Blade in hand).
/// 5. Words grammar for spot actions (`dig`, `place wall`, `place floor`, `place torch`, `undo`).
/// 6. #11308 Use key move (KeyE / controller X) with press-and-hold WanderingUseKey underneath, covering
///    debug buttons, town keepers, tower gates (inside vs outside), and dungeon enter/leave.
/// </summary>
internal static class Step2Runs
{
    private const float StepDt = 1f / 60f;

    /// <summary>Compact editable dig room with a dirt/stone wall directly ahead of the player at z = 14 (face z = 15.0).</summary>
    private static DebugRoomSpec DigHall { get; } = new(
        "dig-hall",
        "Dig Hall",
        "Deterministic editable wall for pickaxe digging and spot-action words tests (#12727).",
        VoxelSurfaceMode.GreedyCubes,
        AllowEditing: true,
        () =>
        {
            DebugRoomBuilder room = new(32, 16, 32);
            room.AddEnclosedChamber(0, 0, 31, 31, BlockId.Stone, BlockId.Stone, 10);
            room.FillBox(12, 2, 14, 20, 6, 14, BlockId.Dirt);
            return room.Build(spawnFeet: new Vector3(16f, 2f, 16.5f));
        });

    internal static void ContextSetsAndKeyFixes(Stage stage)
    {
        // 1. Context-set completeness & zero intra-set clashes across ALL context sets.
        foreach (string set in WanderingControls.AllSets)
        {
            Dictionary<string, string> keysInSet = new(StringComparer.Ordinal);
            Dictionary<ControllerButton, string> buttonsInSet = [];

            foreach (InputAction action in WanderingControls.All)
            {
                if (!WanderingControls.IsLiveIn(action, set))
                    continue;

                void CheckControl(ActionControl ctrl)
                {
                    if (ctrl == default) return;
                    string key = $"{ctrl.Keyboard}:{ctrl.PointerButton}:{ctrl.Wheel}:{ctrl.ControllerButton}";
                    Check.That(!keysInSet.TryGetValue(key, out string? existing),
                        $"context set '{set}': '{action.Name}' clashes on control {key} with '{existing}'");
                    keysInSet[key] = action.Name;
                }

                CheckControl(action.Key);
                CheckControl(action.SecondKey);

                if (action.Button != ControllerButton.None)
                {
                    Check.That(!buttonsInSet.TryGetValue(action.Button, out string? existingBtn),
                        $"context set '{set}': '{action.Name}' clashes on controller {action.Button} with '{existingBtn}'");
                    buttonsInSet[action.Button] = action.Name;
                }
            }

            if (WanderingControls.PlaySets.Contains(set, StringComparer.Ordinal))
            {
                foreach (InputAction req in WanderingControls.RequiredInEveryPlaySet)
                {
                    Check.That(WanderingControls.IsLiveIn(req, set),
                        $"play context set '{set}' keeps required action '{req.Name}' live (#12724)");
                }

                if (set == WanderingControls.CombatLab)
                {
                    foreach (InputAction cw in WanderingControls.CombatLabWeapons)
                        Check.That(WanderingControls.IsLiveIn(cw, set), $"CombatLab enables '{cw.Name}'");
                }
                else
                {
                    for (int i = 0; i < 4; i++)
                        Check.That(WanderingControls.IsLiveIn(WanderingControls.HotbarSlots[i], set),
                            $"play context set '{set}' enables '{WanderingControls.HotbarSlots[i].Name}'");
                }
            }
        }

        // 2. All 5 Wandering key bug fixes tested through real PlayerInputState / PlayerControls.
        using PlayerInputState input = stage.Call(engine => new PlayerInputState(engine));

        // Fix A: KeyX belongs solely to Command Radial; KeyV toggles weapon ready (zero clash).
        PlayerInputFrame xFrame = input.Consume([InputEvents.Key(KeyboardControl.KeyX, InputEdge.Pressed)], StepDt);
        Check.That(xFrame.RadialRequested && !xFrame.ReadyWeaponToggleRequested,
            "KeyX triggers RadialRequested and never toggles weapon ready (#11308)");
        input.Consume([InputEvents.Key(KeyboardControl.KeyX, InputEdge.Released)], StepDt);

        PlayerInputFrame vFrame = input.Consume([InputEvents.Key(KeyboardControl.KeyV, InputEdge.Pressed)], StepDt);
        Check.That(vFrame.ReadyWeaponToggleRequested && !vFrame.RadialRequested,
            "KeyV toggles ReadyWeapon and never opens Command Radial (#11308)");
        input.Consume([InputEvents.Key(KeyboardControl.KeyV, InputEdge.Released)], StepDt);

        // Also verify KeyX, MenuOpen context switching, and Start unpause through real CraftSurviveProduct.Update (R12727-1).
        using (ProductHarness harness = new())
        {
            Check.Equal(WanderingControls.Afoot, harness.Product.ProbePlayer.InputState.LiveSet,
                "live gameplay runs in Afoot context set");
            harness.Update(InputEvents.Key(KeyboardControl.KeyW, InputEdge.Pressed));
            harness.Update(InputEvents.Key(KeyboardControl.KeyX, InputEdge.Pressed));
            harness.Update(InputEvents.Key(KeyboardControl.KeyX, InputEdge.Released));
            Check.Equal(1L, harness.Product.ProbeRadialOpenSequence,
                "KeyX opens Command Radial through shared WanderingActions -> RequestRadialOpen (#11308, R12727-1)");

            // Pause via Start (Button9) -> switches context set to MenuOpen; play actions (KeyX/Y/Select) are inactive.
            harness.Update(InputEvents.ControllerButton(ControllerButton.Button9, InputEdge.Pressed));
            Check.That(harness.Product.ProbePaused, "Start (Button9) pauses gameplay through shared Pause control");
            harness.Update(InputEvents.ControllerButton(ControllerButton.Button9, InputEdge.Released));
            Check.Equal(WanderingControls.MenuOpen, harness.Product.ProbePlayer.InputState.LiveSet,
                "paused menu selects WanderingControls.MenuOpen context set (R12727-1)");

            harness.Update(
                InputEvents.Key(KeyboardControl.KeyX, InputEdge.Pressed),
                InputEvents.ControllerButton(ControllerButton.Button3, InputEdge.Pressed),
                InputEvents.ControllerButton(ControllerButton.Button8, InputEdge.Pressed));
            Check.Equal(1L, harness.Product.ProbeRadialOpenSequence,
                "radial controls are blocked while WanderingControls.MenuOpen is active (R12727-1)");

            // Press Start (Button9) again inside MenuOpen -> ConsumeMenuControls resumes play & returns to Afoot.
            harness.Update(InputEvents.ControllerButton(ControllerButton.Button9, InputEdge.Pressed));
            Check.That(!harness.Product.ProbePaused, "Start (Button9) inside MenuOpen unpauses gameplay (R12727-1)");
            harness.Update(InputEvents.ControllerButton(ControllerButton.Button9, InputEdge.Released));
            Check.Equal(WanderingControls.Afoot, harness.Product.ProbePlayer.InputState.LiveSet,
                "resuming from pause switches context set back to Afoot (R12727-1)");

            // Verify Climb (KeyF and Button14) dispatches through shared WanderingActions pre-step on ClimbHall wall,
            // including same-update Pressed+Released taps without losing the tap or leaving a lingering hold (R12727-1, R12727-6).
            harness.Call(p => p.ProbePlayer.LookTo(0d, 0d));
            harness.Update(InputEvents.Key(KeyboardControl.KeyW, InputEdge.Pressed));
            for (int i = 0; i < 45; i++)
                harness.Update(InputEvents.Key(KeyboardControl.KeyW, InputEdge.Held));
            harness.Update(InputEvents.Key(KeyboardControl.KeyW, InputEdge.Released));

            // Same-update KeyF Pressed+Released tap attaches cleanly and leaves no Climb key hold.
            harness.Update(
                InputEvents.Key(KeyboardControl.KeyF, InputEdge.Pressed),
                InputEvents.Key(KeyboardControl.KeyF, InputEdge.Released));
            Check.That(harness.Product.ProbePlayer.ClimbState.Held,
                "same-update KeyF Pressed+Released tap takes hold of the ClimbHall wall via shared WanderingActions (R12727-6)");
            Check.That(!harness.Product.ProbePlayer.InputState.Controls.Held(WanderingControls.Climb),
                "same-update KeyF Pressed+Released tap leaves no lingering Climb input hold (R12727-6)");

            // Same-update KeyF Pressed+Released tap lets go cleanly (proving it acted once on attach and once on detach).
            harness.Update(
                InputEvents.Key(KeyboardControl.KeyF, InputEdge.Pressed),
                InputEvents.Key(KeyboardControl.KeyF, InputEdge.Released));
            Check.That(!harness.Product.ProbePlayer.ClimbState.Held,
                "second same-update KeyF Pressed+Released tap lets go cleanly (R12727-6)");

            // Same-update Button14 (D-pad Left) Pressed+Released tap also attaches once and leaves no hold.
            harness.Update(
                InputEvents.ControllerButton(ControllerButton.Button14, InputEdge.Pressed),
                InputEvents.ControllerButton(ControllerButton.Button14, InputEdge.Released));
            Check.That(harness.Product.ProbePlayer.ClimbState.Held,
                "same-update Button14 Pressed+Released tap takes hold of the ClimbHall wall (R12727-6)");
            Check.That(!harness.Product.ProbePlayer.InputState.Controls.Held(WanderingControls.Climb),
                "same-update Button14 Pressed+Released tap leaves no lingering Climb input hold (R12727-6)");
            harness.Update(
                InputEvents.ControllerButton(ControllerButton.Button14, InputEdge.Pressed),
                InputEvents.ControllerButton(ControllerButton.Button14, InputEdge.Released));
            Check.That(!harness.Product.ProbePlayer.ClimbState.Held,
                "second same-update Button14 Pressed+Released tap lets go cleanly (R12727-6)");
        }

        // Verify retired prototype key hints are absent from all debug room descriptions & markers (R12727-2).
        foreach (DebugRoomSpec lab in DebugRoomCatalog.All)
        {
            Check.That(!lab.Description.Contains("(L)", StringComparison.OrdinalIgnoreCase),
                $"room '{lab.Id}' description must not advertise retired (L) key (R12727-2)");
            DebugRoomBlueprint bp = lab.BuildBlueprint();
            foreach (DebugRoomMarker marker in bp.Markers)
            {
                Check.That(!marker.Label.Contains("PRESS F", StringComparison.OrdinalIgnoreCase)
                    && !marker.Label.Contains("PRESS L", StringComparison.OrdinalIgnoreCase),
                    $"room '{lab.Id}' marker '{marker.Label}' must not advertise retired F/L prototype keys (R12727-2)");
            }
        }

        // Fix B: Sub-step jump (Pressed + Released within the same update) is preserved via JumpPressed.
        PlayerInputFrame subStepJump = input.Consume(
        [
            InputEvents.Key(KeyboardControl.Space, InputEdge.Pressed),
            InputEvents.Key(KeyboardControl.Space, InputEdge.Released),
        ], StepDt);
        Check.That(subStepJump.JumpPressed && !subStepJump.JumpHeld,
            "sub-step keyboard Space tap sets JumpPressed even when released in the same update (#12727)");

        PlayerInputFrame subStepPadJump = input.Consume(
        [
            InputEvents.ControllerButton(ControllerButton.Button0, InputEdge.Pressed),
            InputEvents.ControllerButton(ControllerButton.Button0, InputEdge.Released),
        ], StepDt);
        Check.That(subStepPadJump.JumpPressed && !subStepPadJump.JumpHeld,
            "sub-step controller A tap sets JumpPressed even when released in the same update (#12727)");

        // Fix C: Dual Shift and Dual Ctrl independence (releasing left keeps right held, and vice versa).
        input.Consume(
        [
            InputEvents.Key(KeyboardControl.ShiftLeft, InputEdge.Pressed),
            InputEvents.Key(KeyboardControl.ShiftRight, InputEdge.Pressed),
            InputEvents.Key(KeyboardControl.ControlLeft, InputEdge.Pressed),
            InputEvents.Key(KeyboardControl.ControlRight, InputEdge.Pressed),
        ], StepDt);
        PlayerInputFrame leftReleased = input.Consume(
        [
            InputEvents.Key(KeyboardControl.ShiftLeft, InputEdge.Released),
            InputEvents.Key(KeyboardControl.ControlLeft, InputEdge.Released),
        ], StepDt);
        Check.That(leftReleased.SprintRequested && leftReleased.CrouchRequested,
            "releasing ShiftLeft/ControlLeft while ShiftRight/ControlRight remain held keeps sprint and crouch active (#12727)");
        PlayerInputFrame rightReleased = input.Consume(
        [
            InputEvents.Key(KeyboardControl.ShiftRight, InputEdge.Released),
            InputEvents.Key(KeyboardControl.ControlRight, InputEdge.Released),
        ], StepDt);
        Check.That(!rightReleased.SprintRequested && !rightReleased.CrouchRequested,
            "releasing the remaining ShiftRight/ControlRight drops sprint and crouch cleanly");

        // Fix E: Held and Released edges preserved on KeyE (Use), KeyF (Climb), KeyR (HotbarUse), Button2, Button12, Button14.
        PlayerInputFrame eDown = input.Consume([InputEvents.Key(KeyboardControl.KeyE, InputEdge.Pressed)], StepDt);
        PlayerInputFrame eHeld = input.Consume([InputEvents.Key(KeyboardControl.KeyE, InputEdge.Held)], StepDt);
        PlayerInputFrame eUp = input.Consume([InputEvents.Key(KeyboardControl.KeyE, InputEdge.Released)], StepDt);
        Check.That(eDown.UseRequested && eDown.UseHeld && !eDown.UseReleased, "KeyE Pressed edge");
        Check.That(!eHeld.UseRequested && eHeld.UseHeld && !eHeld.UseReleased, "KeyE Held state preserved (#12727)");
        Check.That(!eUp.UseRequested && !eUp.UseHeld && eUp.UseReleased, "KeyE Released edge preserved (#12727)");

        PlayerInputFrame fDown = input.Consume([InputEvents.Key(KeyboardControl.KeyF, InputEdge.Pressed)], StepDt);
        PlayerInputFrame fHeld = input.Consume([InputEvents.Key(KeyboardControl.KeyF, InputEdge.Held)], StepDt);
        PlayerInputFrame fUp = input.Consume([InputEvents.Key(KeyboardControl.KeyF, InputEdge.Released)], StepDt);
        Check.That(fDown.ClimbRequested && fDown.ClimbHeld && !fDown.ClimbReleased, "KeyF Pressed edge");
        Check.That(!fHeld.ClimbRequested && fHeld.ClimbHeld && !fHeld.ClimbReleased, "KeyF Held state preserved (#12727)");
        Check.That(!fUp.ClimbRequested && !fUp.ClimbHeld && fUp.ClimbReleased, "KeyF Released edge preserved (#12727)");

        PlayerInputFrame rDown = input.Consume([InputEvents.Key(KeyboardControl.KeyR, InputEdge.Pressed)], StepDt);
        PlayerInputFrame rHeld = input.Consume([InputEvents.Key(KeyboardControl.KeyR, InputEdge.Held)], StepDt);
        PlayerInputFrame rUp = input.Consume([InputEvents.Key(KeyboardControl.KeyR, InputEdge.Released)], StepDt);
        Check.That(rDown.HotbarUseRequested && rDown.HotbarUseHeld && !rDown.HotbarUseReleased, "KeyR Pressed edge");
        Check.That(!rHeld.HotbarUseRequested && rHeld.HotbarUseHeld && !rHeld.HotbarUseReleased, "KeyR Held state preserved (#12727)");
        Check.That(!rUp.HotbarUseRequested && !rUp.HotbarUseHeld && rUp.HotbarUseReleased, "KeyR Released edge preserved (#12727)");

        // Same for controller Button2 (X = Use), Button12 (D-pad Up = HotbarUse), Button14 (D-pad Left = Climb).
        PlayerInputFrame padDown = input.Consume(
        [
            InputEvents.ControllerButton(ControllerButton.Button2, InputEdge.Pressed),
            InputEvents.ControllerButton(ControllerButton.Button12, InputEdge.Pressed),
            InputEvents.ControllerButton(ControllerButton.Button14, InputEdge.Pressed),
        ], StepDt);
        PlayerInputFrame padHeld = input.Consume(
        [
            InputEvents.ControllerButton(ControllerButton.Button2, InputEdge.Held),
            InputEvents.ControllerButton(ControllerButton.Button12, InputEdge.Held),
            InputEvents.ControllerButton(ControllerButton.Button14, InputEdge.Held),
        ], StepDt);
        PlayerInputFrame padUp = input.Consume(
        [
            InputEvents.ControllerButton(ControllerButton.Button2, InputEdge.Released),
            InputEvents.ControllerButton(ControllerButton.Button12, InputEdge.Released),
            InputEvents.ControllerButton(ControllerButton.Button14, InputEdge.Released),
        ], StepDt);
        Check.That(padDown.UseRequested && padDown.HotbarUseRequested && padDown.ClimbRequested, "Pad Button2/12/14 Pressed edges");
        Check.That(padHeld.UseHeld && padHeld.HotbarUseHeld && padHeld.ClimbHeld, "Pad Button2/12/14 Held states preserved (#12727)");
        Check.That(padUp.UseReleased && padUp.HotbarUseReleased && padUp.ClimbReleased, "Pad Button2/12/14 Released edges preserved (#12727)");

        // Fix D & retired prototype controls: stowed firearm right-click NEVER places terrain, and retired keys do nothing.
        using ActionSession session = new(stage);
        stage.Call(_ =>
        {
            session.Player.EnterDebugRoom(DigHall);
            session.Player.LookTo(0d, 0d); // Facing dirt wall directly ahead
            session.Combat.SelectWeaponFromCommand(WeaponCatalog.PercussionRifleId);
        });
        session.StepPlay(); // Sync AimForward
        TerrainVoxelAddress aimedWall = stage.Call(_ => session.Player.Aim().Target);
        ushort matBefore = stage.Call(_ => session.Player.ActiveDebugRoom!.MaterialAt(aimedWall));
        Check.That(matBefore == (ushort)BlockId.Dirt, $"DigHall wall aimed voxel is Dirt (got {(BlockId)matBefore})");

        // Stow firearm with KeyV, then right-click hold -> readies & aims down sights, ZERO terrain placed!
        session.StepPlay(InputEvents.Key(KeyboardControl.KeyV, InputEdge.Pressed));
        Check.That(!session.Combat.HeldView.WeaponReady, "KeyV stows firearm");
        session.StepPlay(InputEvents.PointerButton(PointerButton.Secondary, InputEdge.Pressed));
        for (int i = 0; i < 10; i++) session.StepPlay(InputEvents.PointerButton(PointerButton.Secondary, InputEdge.Held));
        Check.That(session.Combat.HeldView.WeaponReady && session.Combat.HeldView.IsAimingDownSights,
            "right-clicking stowed firearm readies and enters ADS");
        Check.Equal("outcome=none", session.Player.TerrainEditReadout(),
            "right-clicking a stowed firearm never places terrain (#12727)");
        session.StepPlay(InputEvents.PointerButton(PointerButton.Secondary, InputEdge.Released));

        // Retired prototype keys (KeyG, KeyB, KeyT, Button13, KeyQ, KeyZ, KeyL) + bare-handed / blade LMB/RMB never edit terrain!
        stage.Call(_ => session.Combat.SelectWeaponFromCommand(WeaponCatalog.BladeId));
        session.StepPlay(
            InputEvents.Key(KeyboardControl.KeyG, InputEdge.Pressed),
            InputEvents.Key(KeyboardControl.KeyB, InputEdge.Pressed),
            InputEvents.Key(KeyboardControl.KeyT, InputEdge.Pressed),
            InputEvents.ControllerButton(ControllerButton.Button13, InputEdge.Pressed),
            InputEvents.Key(KeyboardControl.KeyQ, InputEdge.Pressed),
            InputEvents.Key(KeyboardControl.KeyZ, InputEdge.Pressed),
            InputEvents.Key(KeyboardControl.KeyL, InputEdge.Pressed),
            InputEvents.PointerButton(PointerButton.Primary, InputEdge.Pressed),
            InputEvents.PointerButton(PointerButton.Secondary, InputEdge.Pressed));
        for (int i = 0; i < 40; i++) session.StepPlay();
        Check.Equal("outcome=none", session.Player.TerrainEditReadout(),
            "retired prototype keys and swinging a non-pickaxe blade never dig or place terrain (#12727)");
        Check.Equal(matBefore, stage.Call(_ => session.Player.ActiveDebugRoom!.MaterialAt(aimedWall)),
            "aimed dirt block remains untouched without a pickaxe in hand");

        // Retired "buildmode" UI payload is refused cleanly.
        session.StepPlay(InputEvents.UiAction("""{"action":"buildmode"}"""));
        Check.That(session.Actions.Readout().Contains("not an action", StringComparison.Ordinal),
            "retired Command Radial 'buildmode' payload is refused cleanly (#12727)");
    }

    internal static void PickaxeDigAndWords(Stage stage)
    {
        using ActionSession session = new(stage);

        // 1. Verify starting pack contents: Blade in hand; Pickaxe & BlacksmithHammer in pack (not hotbar).
        Check.Equal(ItemCatalog.Blade, session.Inventory.Equipped().First(e => e.Slot == EquipmentSlot.MainHand).Item,
            "new game starts with Frontier Blade in hand");
        Check.Equal(1, session.Inventory.Count(ItemCatalog.Pickaxe), "new game starts with Miner's Pickaxe in pack (#12727)");
        Check.Equal(1, session.Inventory.Count(ItemCatalog.BlacksmithHammer), "new game starts with Blacksmith's Hammer in pack (#12727)");
        Check.That(session.Inventory.Held().All(s => s.Slot >= InventorySlots.HotbarSlots),
            "starting tools live in the pack, not hotbar slots 0..8");

        stage.Call(_ =>
        {
            session.Player.EnterDebugRoom(DigHall);
            session.Player.LookTo(0d, 0d);
        });
        session.StepPlay();

        // 2. Without pickaxe in hand, `dig` in words refuses with the exact settled message.
        string noPickaxe = stage.Call(_ => session.Actions.ExecuteWords("dig"));
        Check.Equal($"refused: {WanderingActions.NeedPickaxeRefusal}", noPickaxe,
            "typing 'dig' without a pickaxe in hand refuses with settled message (#12727)");

        // 3. Equip Pickaxe from pack -> allow draw transition to finish, then single press starts swing and digs at the strike window (NOT on windup frame 0).
        int pickaxeSlot = session.Inventory.Held().First(s => s.Item == ItemCatalog.Pickaxe).Slot;
        stage.Call(_ => session.Inventory.Equip(pickaxeSlot));
        Check.That(session.Combat.HasPickaxeInHand, "equipping Miner's Pickaxe puts pickaxe in hand");
        for (int i = 0; i < 24; i++) session.StepPlay(); // finish HeldHands lower/raise draw (#13194)

        TerrainVoxelAddress firstTarget = stage.Call(_ => session.Player.Aim().Target);
        Check.Equal((ushort)BlockId.Dirt, stage.Call(_ => session.Player.ActiveDebugRoom!.MaterialAt(firstTarget)),
            "first target block is Dirt before pickaxe swing");

        session.StepPlay(InputEvents.PointerButton(PointerButton.Primary, InputEdge.Pressed));
        Check.Equal(1, session.Combat.Swing.SwingCount, "Primary press begins pickaxe swing #1");
        Check.Equal((ushort)BlockId.Dirt, stage.Call(_ => session.Player.ActiveDebugRoom!.MaterialAt(firstTarget)),
            "block is not dug during windup — digging occurs at the strike window");
        session.StepPlay(InputEvents.PointerButton(PointerButton.Primary, InputEdge.Released));

        // Step through windup into active window (~0.28 s -> ~18 frames at 60 Hz) and finish swing.
        for (int i = 0; i < 55; i++) session.StepPlay();
        Check.Equal((ushort)BlockId.Air, stage.Call(_ => session.Player.ActiveDebugRoom!.MaterialAt(firstTarget)),
            "pickaxe swing digs the aimed voxel at the strike window (#12727)");
        Check.Equal(1, session.Combat.Swing.SwingCount, "single press+release stops after 1 pickaxe swing");

        // 4. Holding Primary with pickaxe in hand repeats digging swing-by-swing (PlayerKey.While, #12724 msg 55868).
        session.StepPlay(InputEvents.PointerButton(PointerButton.Primary, InputEdge.Pressed));
        for (int i = 0; i < 65; i++)
        {
            session.StepPlay(InputEvents.PointerButton(PointerButton.Primary, InputEdge.Held));
        }
        int swingsWhileHeld = session.Combat.Swing.SwingCount;
        Check.That(swingsWhileHeld >= 3 && session.Combat.IsHoldingDig,
            $"holding Primary with pickaxe continues digging swing-by-swing via PlayerKey.While (swings={swingsWhileHeld})");
        session.StepPlay(InputEvents.PointerButton(PointerButton.Primary, InputEdge.Released));
        Check.That(!session.Combat.IsHoldingDig, "releasing Primary ends continuous pickaxe digging");
        for (int i = 0; i < 60; i++) session.StepPlay();
        Check.Equal(swingsWhileHeld, session.Combat.Swing.SwingCount, "no extra pickaxe swing starts after releasing Primary");

        // 5. Typing `dig` in words starts the same pickaxe swing & digs at the strike window; out-of-reach refuses cleanly.
        stage.Call(_ => session.Player.LookTo(0.85d, 0d)); // Turn ~49° right onto intact dirt beside the dug hole
        session.StepPlay();
        TerrainVoxelAddress wordTarget = stage.Call(_ => session.Player.Aim().Target);
        Check.Equal((ushort)BlockId.Dirt, stage.Call(_ => session.Player.ActiveDebugRoom!.MaterialAt(wordTarget)),
            "intact dirt block aimed for words `dig`");
        int beforeWordSwing = session.Combat.Swing.SwingCount;
        string wordDig = stage.Call(_ => session.Actions.ExecuteWords("dig"));
        Check.That(!wordDig.StartsWith("refused:", StringComparison.Ordinal), $"words 'dig' starts pickaxe swing ({wordDig})");
        Check.Equal(beforeWordSwing + 1, session.Combat.Swing.SwingCount, "words 'dig' triggers the exact same pickaxe swing");
        for (int i = 0; i < 55; i++) session.StepPlay();
        Check.Equal((ushort)BlockId.Air, stage.Call(_ => session.Player.ActiveDebugRoom!.MaterialAt(wordTarget)),
            "words 'dig' clears the aimed voxel at the strike window");

        // Aim at sky (out of reach) -> `dig` refuses cleanly.
        stage.Call(_ => session.Player.LookTo(0d, 1.35d));
        session.StepPlay();
        string skyDig = stage.Call(_ => session.Actions.ExecuteWords("dig"));
        Check.Equal($"refused: {WanderingActions.NothingToDigRefusal}", skyDig,
            "words 'dig' out of reach refuses cleanly");

        // `dig down` overrides direction downward to the stone floor under feet and starts a swing.
        int beforeDownSwing = session.Combat.Swing.SwingCount;
        string downDig = stage.Call(_ => session.Actions.ExecuteWords("dig down"));
        Check.That(!downDig.StartsWith("refused:", StringComparison.Ordinal) && session.Combat.Swing.SwingCount == beforeDownSwing + 1,
            $"words 'dig down' starts pickaxe swing aimed downward ({downDig})");
        for (int i = 0; i < 55; i++) session.StepPlay();

        // 6a. R12727-4: Quick pickaxe tap+release during recovery (0.15 s left inside the 0.30 s Presses buffer)
        // fires EXACTLY ONE follow-up swing once recovery finishes, and NO further repeats!
        stage.Call(_ => session.Player.LookTo(0d, 0d));
        int pickaxeBeforeBuffer = session.Combat.Swing.SwingCount;
        session.StepPlay(InputEvents.PointerButton(PointerButton.Primary, InputEdge.Pressed));
        session.StepPlay(InputEvents.PointerButton(PointerButton.Primary, InputEdge.Released));
        Check.Equal(pickaxeBeforeBuffer + 1, session.Combat.Swing.SwingCount, "pickaxe swing #1 begins on tap");
        // Pickaxe swing = 0.28 + 0.14 + 0.36 = 0.78 s (~47 frames at 60 Hz). Step to frame 38 (~0.15 s left in recovery).
        for (int i = 0; i < 36; i++) session.StepPlay();
        Check.That(session.Combat.Swing.Busy, "pickaxe is still in recovery with ~0.15 s remaining (R12727-4)");
        session.StepPlay(InputEvents.PointerButton(PointerButton.Primary, InputEdge.Pressed));
        session.StepPlay(InputEvents.PointerButton(PointerButton.Primary, InputEdge.Released));
        Check.Equal(pickaxeBeforeBuffer + 1, session.Combat.Swing.SwingCount,
            "buffered pickaxe tap waits until recovery completes (R12727-4)");
        Check.That(!session.Combat.IsHoldingDig, "pickaxe hold flag is cleared immediately on release (R12727-4)");
        for (int i = 0; i < 20; i++) session.StepPlay();
        Check.Equal(pickaxeBeforeBuffer + 2, session.Combat.Swing.SwingCount,
            "buffered pickaxe tap fires exactly one follow-up swing when recovery finishes (R12727-4)");
        for (int i = 0; i < 60; i++) session.StepPlay();
        Check.Equal(pickaxeBeforeBuffer + 2, session.Combat.Swing.SwingCount,
            "released buffered pickaxe tap stops after that one follow-up with zero further repeats (R12727-4)");

        // 6b. Early-strike buffer via Presses for blade as well: pressing KeyJ slightly before swing ends buffers & fires once idle.
        stage.Call(_ => session.Combat.SelectWeaponFromCommand(WeaponCatalog.BladeId));
        for (int i = 0; i < 24; i++) session.StepPlay(); // finish HeldHands lower/raise draw (#13194)
        session.StepPlay(InputEvents.Key(KeyboardControl.KeyJ, InputEdge.Pressed));
        session.StepPlay(InputEvents.Key(KeyboardControl.KeyJ, InputEdge.Released));
        int swingStartCount = session.Combat.Swing.SwingCount;
        // Blade total swing = 0.16 + 0.12 + 0.26 = 0.54 s (~33 frames). Press again at frame 24 (0.15 s before end, inside 0.30 s buffer!).
        for (int i = 0; i < 23; i++) session.StepPlay();
        Check.That(session.Combat.Swing.Busy, "blade is still in recovery when early strike arrives");
        session.StepPlay(InputEvents.Key(KeyboardControl.KeyJ, InputEdge.Pressed));
        session.StepPlay(InputEvents.Key(KeyboardControl.KeyJ, InputEdge.Released));
        Check.Equal(swingStartCount, session.Combat.Swing.SwingCount, "early strike waits until current swing completes");
        for (int i = 0; i < 20; i++) session.StepPlay();
        Check.Equal(swingStartCount + 1, session.Combat.Swing.SwingCount,
            "Presses early-strike buffer fires the buffered strike as soon as swing finishes (#12727)");

        // 7. Words grammar for spot actions including material-first and dimensioned forms (R12727-3).
        Check.Equal($"refused: {WanderingActions.NeedBuildToolRefusal}", stage.Call(_ => session.Actions.ExecuteWords("place wall")),
            "'place wall' refuses without a build tool in hand");
        Check.Equal(new SpotPlacementRequest("wall", null, 1, 1, null), session.Actions.Unified.LastPlacementRequest,
            "'place wall' parses default 1x1 wall");

        Check.Equal($"refused: {WanderingActions.NeedBuildToolRefusal}", stage.Call(_ => session.Actions.ExecuteWords("place stone wall")),
            "'place stone wall' reaches missing-tool refusal (R12727-3)");
        Check.Equal(new SpotPlacementRequest("wall", "stone", 1, 1, null), session.Actions.Unified.LastPlacementRequest,
            "'place stone wall' preserves material-first form (R12727-3)");

        Check.Equal($"refused: {WanderingActions.NeedBuildToolRefusal}", stage.Call(_ => session.Actions.ExecuteWords("place 3x3 floor")),
            "'place 3x3 floor' reaches missing-tool refusal (R12727-3)");
        Check.Equal(new SpotPlacementRequest("floor", null, 3, 3, null), session.Actions.Unified.LastPlacementRequest,
            "'place 3x3 floor' preserves 3x3 dimensions (R12727-3)");

        Check.Equal($"refused: {WanderingActions.NeedBuildToolRefusal}", stage.Call(_ => session.Actions.ExecuteWords("place 4x2 wall")),
            "'place 4x2 wall' reaches missing-tool refusal (R12727-3)");
        Check.Equal(new SpotPlacementRequest("wall", null, 4, 2, null), session.Actions.Unified.LastPlacementRequest,
            "'place 4x2 wall' preserves width=4 height=2 (R12727-3)");

        Check.Equal($"refused: {WanderingActions.NeedBuildToolRefusal}", stage.Call(_ => session.Actions.ExecuteWords("place stone 4x2 wall ahead")),
            "'place stone 4x2 wall ahead' reaches missing-tool refusal (R12727-3)");
        Check.Equal(new SpotPlacementRequest("wall", "stone", 4, 2, "ahead"), session.Actions.Unified.LastPlacementRequest,
            "'place stone 4x2 wall ahead' preserves material, both dimensions, and direction (R12727-3)");

        Check.Equal($"refused: {WanderingActions.NeedBuildToolRefusal}", stage.Call(_ => session.Actions.ExecuteWords("place floor stone 2")),
            "'place floor stone 2' refuses without a build tool in hand");
        Check.Equal(new SpotPlacementRequest("floor", "stone", 2, 2, null), session.Actions.Unified.LastPlacementRequest,
            "'place floor stone 2' preserves square floor dimension");

        Check.Equal($"refused: {WanderingActions.NoTorchRefusal}", stage.Call(_ => session.Actions.ExecuteWords("place torch")),
            "'place torch' refuses when carrying no torch");
        Check.Equal($"refused: {WanderingActions.NothingToUndoRefusal}", stage.Call(_ => session.Actions.ExecuteWords("undo")),
            "'undo' refuses cleanly when nothing has been built");

        // 8. R12727-5: A pickaxe swing that strikes a creature standing against a diggable wall must NOT excavate
        // the backing voxel on subsequent active ticks of the same swing!
        using (ProductHarness combatWallHarness = new())
        {
            TerrainVoxelAddress backingWall = default;
            combatWallHarness.Call(p =>
            {
                p.ProbePlayer.EnterDebugRoom(DigHall);
                p.ProbePlayer.LookTo(0d, 0d);
                int slot = p.ProbeInventory.Held().First(s => s.Item == ItemCatalog.Pickaxe).Slot;
                p.ProbeInventory.Equip(slot);
                DebugRoomSession room = p.ProbePlayer.ActiveDebugRoom!;
                p.ProbeCreatures.SetSpacePassive(room.CreatureSpace, true, new Vector2(10f, 10f), new Vector2(22f, 22f));
                int spawned = p.ProbeCreatures.SpawnInSpace(room.CreatureSpace, "gaunt", room.ToSession(new Vector3(16f, 2f, 15.35f)), 1, "idle");
                Check.Equal(1, spawned, "spawned passive gaunt directly in front of DigHall dirt wall (R12727-5)");
            });
            combatWallHarness.Update();
            combatWallHarness.Update();
            combatWallHarness.Call(p =>
            {
                backingWall = p.ProbePlayer.Aim().Target;
                Check.Equal((ushort)BlockId.Dirt, p.ProbePlayer.ActiveDebugRoom!.MaterialAt(backingWall),
                    "backing wall behind gaunt is intact Dirt before pickaxe swing (R12727-5)");
            });

            // Swing pickaxe across the entire active window (~9 active frames) + recovery.
            combatWallHarness.Update(InputEvents.PointerButton(PointerButton.Primary, InputEdge.Pressed));
            combatWallHarness.Update(InputEvents.PointerButton(PointerButton.Primary, InputEdge.Released));
            for (int i = 0; i < 55; i++) combatWallHarness.Update();

            combatWallHarness.Call(p =>
            {
                Check.That(p.ProbeCreatures.LastStrike.Length > 0 && !p.ProbeCreatures.LastStrike.Contains("miss", StringComparison.OrdinalIgnoreCase),
                    $"pickaxe swing landed a melee hit on the creature in front of the wall (strike='{p.ProbeCreatures.LastStrike}') (R12727-5)");
                Check.Equal((ushort)BlockId.Dirt, p.ProbePlayer.ActiveDebugRoom!.MaterialAt(backingWall),
                    "backing dirt wall stays completely intact across every active tick after hitting the creature (R12727-5)");

                // Now clear the creature and verify a clean pickaxe swing DOES dig the exact same wall block.
                p.ProbeCreatures.ClearSpace(p.ProbePlayer.ActiveDebugRoom.CreatureSpace);
            });
            combatWallHarness.Update(InputEvents.PointerButton(PointerButton.Primary, InputEdge.Pressed));
            combatWallHarness.Update(InputEvents.PointerButton(PointerButton.Primary, InputEdge.Released));
            for (int i = 0; i < 55; i++) combatWallHarness.Update();
            combatWallHarness.Call(p =>
            {
                Check.Equal((ushort)BlockId.Air, p.ProbePlayer.ActiveDebugRoom!.MaterialAt(backingWall),
                    "with the creature gone, the exact same backing wall block digs normally (R12727-5)");
            });
        }

        // Return to overworld and verify `place torch` needs NO build tool in hand (only a torch in pack) and `undo` works.
        stage.Call(_ => session.Player.ReturnFromSeparateSpace());
        session.WaitForSpawnGround();
        stage.Call(_ => session.Inventory.Grant("torch", 1));
        stage.Call(_ => session.Player.LookTo(0d, 1.35d)); // Sky -> out of reach
        session.StepPlay();
        Check.Equal($"refused: {WanderingActions.NothingForTorchRefusal}", stage.Call(_ => session.Actions.ExecuteWords("place torch")),
            "'place torch' aiming at sky refuses out-of-reach cleanly and keeps torch");
        Check.Equal(1, session.Inventory.Count(ItemCatalog.Torch), "torch kept after out-of-reach refusal");

        stage.Call(_ => session.Player.LookTo(0d, -0.75d)); // Aim at ground ahead of feet
        session.StepPlay();
        string torchPlaced = stage.Call(_ => session.Actions.ExecuteWords("place torch"));
        Check.That(!torchPlaced.StartsWith("refused:", StringComparison.Ordinal) && session.Inventory.Count(ItemCatalog.Torch) == 0 && session.Build.EntitiesPlaced == 1,
            $"'place torch' places torch without a build tool and spends 1 torch ({torchPlaced})");

        // Verify `undo` via words reverses a placed build stamp cleanly.
        stage.Call(_ =>
        {
            var stampAim = session.Player.Aim();
            Check.That(stampAim.Outcome == TerrainPickOutcome.Picked, "aim hits ground for undo stamp");
            session.Build.Plate(stampAim.Adjacent.X, stampAim.Adjacent.Y, stampAim.Adjacent.Z, 1, 1, (long)BlockId.Stone);
            Check.That(session.Build.CanUndo, "build stamp enables undo");
        });
        string undone = stage.Call(_ => session.Actions.ExecuteWords("undo"));
        Check.That(!undone.StartsWith("refused:", StringComparison.Ordinal) && !session.Build.CanUndo,
            $"'undo' reverses the last placement cleanly ({undone})");
    }

    internal static void UseKeyAndInteractions(Stage stage)
    {
        using ActionSession session = new(stage);
        session.WaitForSpawnGround();

        // 1. Real RustyWorlds.Handling.UseKey tap vs hold vs LetGo contract through shared WanderingActions (R12727-1).
        Check.That(session.Actions.Unified.UseKey.Underlying is RustyWorlds.Handling.UseKey,
            "WanderingUseKey wraps the real RustyWorlds.Handling.UseKey (R12727-1)");

        Vector3 eyes = new(0f, 1.65f, 0f);
        Vector3 forward = -Vector3.UnitZ;
        int singleRuns = 0, tapRuns = 0;
        UseOffer[] singleOffer = [new("boat", "Board boat", () => { singleRuns++; return "boarded"; })];
        UseOffer[] multiOffers =
        [
            new("open", "Open chest", () => { tapRuns++; return "opened"; }),
            new("take", "Take all", () => "took all"),
        ];

        WanderingUseKey useKey = session.Actions.Unified.UseKey;

        // Single offer fires immediately on press via shared WanderingActions.Catalog ("use").
        (bool actedSingle, string? singleOutcome) = stage.Call(_ => useKey.Update(isDown: true, StepDt, eyes, forward, () => singleOffer));
        Check.That(actedSingle && singleRuns == 1 && singleOutcome == "boarded" && !useKey.ShowingList,
            "single use fires immediately on press via real RustyWorlds.Handling.UseKey + shared Catalog (R12727-1)");
        stage.Call(_ => useKey.Update(isDown: false, StepDt, eyes, forward, () => singleOffer));

        // Multi offer: quick tap fires first offer on release.
        (bool downMulti, _) = stage.Call(_ => useKey.Update(isDown: true, StepDt, eyes, forward, () => multiOffers));
        Check.That(!downMulti && tapRuns == 0 && !useKey.ShowingList, "multi-use waits on press to distinguish tap from hold");
        (bool upMulti, string? tapOutcome) = stage.Call(_ => useKey.Update(isDown: false, 0.05f, eyes, forward, () => multiOffers));
        Check.That(upMulti && tapRuns == 1 && tapOutcome == "opened" && !useKey.ShowingList,
            "quick release on multi-use fires first offer via shared Catalog (R12727-1)");

        // Multi offer: LetGo cancels a pending hold before the list opens without firing a tap on release.
        stage.Call(_ => useKey.Update(isDown: true, StepDt, eyes, forward, () => multiOffers));
        stage.Call(_ => useKey.LetGo());
        stage.Call(_ => useKey.Update(isDown: false, StepDt, eyes, forward, () => multiOffers));
        Check.Equal(1, tapRuns, "LetGo on focus loss cancels pending tap without firing");

        // Multi offer: holding >= HoldFor (0.35 s) reveals the full offer list via RustyWorlds.Handling.UseKey,
        // and Choose(1) dispatches the second offer ('take') through the shared Catalog and closes the list.
        int takeRuns = 0;
        UseOffer[] multiOffersWithTake =
        [
            new("open", "Open chest", () => { tapRuns++; return "opened"; }),
            new("take", "Take all", () => { takeRuns++; return "took all"; }),
        ];
        stage.Call(_ => useKey.Update(isDown: true, StepDt, eyes, forward, () => multiOffersWithTake));
        stage.Call(_ => useKey.Update(isDown: true, 0.20f, eyes, forward, () => multiOffersWithTake));
        Check.That(!useKey.ShowingList, "holding below HoldFor does not open list yet");
        stage.Call(_ => useKey.Update(isDown: true, 0.20f, eyes, forward, () => multiOffersWithTake));
        Check.That(useKey.ShowingList && useKey.Shown.Count == 2,
            "holding past HoldFor reveals multi-use list through real RustyWorlds.Handling.UseKey (R12727-1)");
        stage.Call(_ => useKey.Update(isDown: false, StepDt, eyes, forward, () => multiOffersWithTake));
        stage.Call(_ => useKey.Underlying.Choose(1));
        Check.That(takeRuns == 1 && !useKey.ShowingList,
            "Choose(1) on open UseKey list dispatches second offer through shared Catalog and closes list (R12727-1)");

        // 1b. #13195 / #13243: WanderingUseKey unified radial CommandsPage (worlds.commands): 8-direction Radial.OfUses, rule-9 check, minded hold-to-confirm, and act=back.
        int stealRuns = 0;
        UseOffer[] pagedOffers =
        [
            new("open", "Open chest", () => { tapRuns++; return "opened"; }),
            new("steal", "Take owned goods", () => { stealRuns++; return "taken"; }, Minded: true),
            new("pry", "Pry lock", () => "pried", WhyNot: "Needs a crowbar."),
        ];
        stage.Call(_ => useKey.Update(isDown: true, StepDt, eyes, forward, () => pagedOffers));
        stage.Call(_ => useKey.Update(isDown: true, 0.40f, eyes, forward, () => pagedOffers));
        Check.That(useKey.ShowingList && useKey.Shown.Count == 3 && useKey.Ring.IsOpen,
            "CommandsPage test opens 3-offer hold radial (#13195, #13243)");
        string useJson = stage.Call(_ =>
        {
            Rusty.Engine.UiValueBuilder b = new();
            useKey.WriteUseMenu(b, "Supply chest");
            return System.Text.Encoding.UTF8.GetString(b.Utf8);
        });
        Check.That(useJson.Contains("Supply chest", StringComparison.Ordinal)
            && useJson.Contains("Take owned goods", StringComparison.Ordinal)
            && useJson.Contains("Needs a crowbar.", StringComparison.Ordinal),
            "CommandsPage writes title, minded line, and refusal note (#13195, #13243)");

        static ProductInputEvent CommandsPayload(object data) => new()
        {
            Kind = InputEventKind.DirectProductPayload,
            ValueKind = InputValueKind.ProductPayload,
            Intent = System.Text.Encoding.UTF8.GetBytes("worlds.commands"),
            PayloadContract = System.Text.Encoding.UTF8.GetBytes("worlds.commands.v1"),
            PayloadData = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(data),
        };

        // Fixed verb clock placement from WorldThingsModule.UseVerbPlaces: steal sits at slot 3.
        int stealSlot = CraftSurvive.Game.Modules.Things.WorldThingsModule.UseVerbPlaces["steal"];

        // Rule-9 mismatch (wrong words) refuses without running and keeps radial open.
        (bool staleHandled, string? staleOut) = stage.Call(_ =>
        {
            bool ok = useKey.HandleUseInput([CommandsPayload(new { act = "choose", line = stealSlot, words = "Stale label", held = true })], out string? o);
            return (ok, o);
        });
        Check.That(staleHandled && stealRuns == 0 && useKey.ShowingList && useKey.Ring.IsOpen && !string.IsNullOrEmpty(staleOut),
            "CommandsPage refuses stale rule-9 label mismatch without acting (#13195, #13243)");

        // Minded action without held=true refuses with HoldForIt and keeps radial open.
        (bool tapRefused, string? tapWhy) = stage.Call(_ =>
        {
            bool ok = useKey.HandleUseInput([CommandsPayload(new { act = "choose", line = stealSlot, words = "Take owned goods", held = false })], out string? o);
            return (ok, o);
        });
        Check.That(tapRefused && stealRuns == 0 && useKey.ShowingList && useKey.Ring.IsOpen && !string.IsNullOrEmpty(tapWhy),
            "CommandsPage refuses unheld click on minded offer (#13195, #13243)");

        // Minded action WITH held=true executes and closes radial.
        (bool heldRan, string? heldOut) = stage.Call(_ =>
        {
            bool ok = useKey.HandleUseInput([CommandsPayload(new { act = "choose", line = stealSlot, words = "Take owned goods", held = true })], out string? o);
            return (ok, o);
        });
        Check.That(heldRan && stealRuns == 1 && !useKey.ShowingList && !useKey.Ring.IsOpen && heldOut == "taken",
            "CommandsPage executes minded offer when held=true and closes radial (#13195, #13243)");

        // Reopen and verify act=back closes radial cleanly.
        stage.Call(_ => useKey.Update(isDown: false, StepDt, eyes, forward, () => pagedOffers));
        stage.Call(_ => useKey.Update(isDown: true, StepDt, eyes, forward, () => pagedOffers));
        stage.Call(_ => useKey.Update(isDown: true, 0.40f, eyes, forward, () => pagedOffers));
        Check.That(useKey.ShowingList && useKey.Ring.IsOpen, "hold radial reopened for act=back (#13195, #13243)");
        stage.Call(_ => useKey.HandleUseInput([CommandsPayload(new { act = "back" })], out string? _));
        Check.That(!useKey.ShowingList && !useKey.Ring.IsOpen, "CommandsPage act=back closes radial cleanly (#13195, #13243)");
        stage.Call(_ => useKey.Update(isDown: false, StepDt, eyes, forward, () => pagedOffers));

        // 2. #11308 Use key move (KeyE / controller X) across keeper talk, tower gate, and dungeon enter/leave.
        int talkCalls = 0, gateCalls = 0, dungeonCalls = 0;
        bool talkActive = true;
        bool gateInside = false;
        session.Player.TalkHandler = () => { if (!talkActive) return false; talkCalls++; return true; };
        session.Player.UseGateHandler = _ =>
        {
            gateCalls++;
            return (true, gateInside ? TowerGates.GateOpenedMessage : TowerGates.OutsideGateRefusal);
        };
        session.Player.UseDungeonHandler = () => { dungeonCalls++; return "entered dungeon"; };

        // KeyE talks to town keeper when one is faced; KeyR does NOT steal talk (KeyR uses chosen hotbar slot!).
        session.StepPlay(InputEvents.Key(KeyboardControl.KeyR, InputEdge.Pressed));
        Check.Equal(0, talkCalls, "KeyR no longer steals town keeper talk — KeyR is HotbarUse (#11308)");
        session.StepPlay(InputEvents.Key(KeyboardControl.KeyR, InputEdge.Released));

        session.StepPlay(InputEvents.Key(KeyboardControl.KeyE, InputEdge.Pressed));
        Check.Equal(1, talkCalls, "KeyE talks to faced town keeper via real UseKey + shared Catalog (#11308, R12727-1)");
        session.StepPlay(InputEvents.Key(KeyboardControl.KeyE, InputEdge.Released));

        // Controller X (Button2) also triggers Use -> talks to keeper.
        session.StepPlay(InputEvents.ControllerButton(ControllerButton.Button2, InputEdge.Pressed));
        Check.Equal(2, talkCalls, "Controller X (Button2) triggers Use to talk (#11308)");
        session.StepPlay(InputEvents.ControllerButton(ControllerButton.Button2, InputEdge.Released));

        // R12727-6: Same-update Pressed+Released taps on KeyE and Button2 act EXACTLY ONCE and leave no lingering hold!
        session.StepPlay(
            InputEvents.Key(KeyboardControl.KeyE, InputEdge.Pressed),
            InputEvents.Key(KeyboardControl.KeyE, InputEdge.Released));
        Check.Equal(3, talkCalls, "same-update KeyE Pressed+Released tap triggers Use exactly once (R12727-6)");
        Check.That(!session.Player.InputState.Controls.Held(WanderingControls.Use) && !useKey.ShowingList,
            "same-update KeyE Pressed+Released tap leaves no lingering Use hold or list (R12727-6)");
        session.StepPlay(); // Subsequent idle frame must not re-fire or open a hold list.
        Check.Equal(3, talkCalls, "idle frame after same-update KeyE tap does not re-fire Use (R12727-6)");

        session.StepPlay(
            InputEvents.ControllerButton(ControllerButton.Button2, InputEdge.Pressed),
            InputEvents.ControllerButton(ControllerButton.Button2, InputEdge.Released));
        Check.Equal(4, talkCalls, "same-update Button2 (X) Pressed+Released tap triggers Use exactly once (R12727-6)");
        Check.That(!session.Player.InputState.Controls.Held(WanderingControls.Use) && !useKey.ShowingList,
            "same-update Button2 (X) Pressed+Released tap leaves no lingering Use hold or list (R12727-6)");
        session.StepPlay();
        Check.Equal(4, talkCalls, "idle frame after same-update Button2 tap does not re-fire Use (R12727-6)");

        // When no keeper is faced, KeyE checks tower gate (outside -> refusal notice; inside -> open notice).
        talkActive = false;
        session.StepPlay(InputEvents.Key(KeyboardControl.KeyE, InputEdge.Pressed));
        session.StepPlay(InputEvents.Key(KeyboardControl.KeyE, InputEdge.Released));
        Check.Equal(1, gateCalls, "KeyE reaches tower gate handler when aiming at gate");
        Check.Equal(TowerGates.OutsideGateRefusal, session.Player.LastEditNotice,
            "KeyE on tower gate from outside publishes outside refusal notice (#11308)");

        gateInside = true;
        session.StepPlay(InputEvents.Key(KeyboardControl.KeyE, InputEdge.Pressed));
        session.StepPlay(InputEvents.Key(KeyboardControl.KeyE, InputEdge.Released));
        Check.Equal(2, gateCalls, "KeyE on tower gate from inside opens gate");
        Check.Equal(TowerGates.GateOpenedMessage, session.Player.LastEditNotice,
            "KeyE on tower gate from inside publishes opened message (#11308)");

        // When no keeper and no gate, KeyE falls through to dungeon enter/leave.
        session.Player.UseGateHandler = null;
        session.StepPlay(InputEvents.Key(KeyboardControl.KeyE, InputEdge.Pressed));
        session.StepPlay(InputEvents.Key(KeyboardControl.KeyE, InputEdge.Released));
        Check.Equal(1, dungeonCalls, "KeyE triggers dungeon enter/leave when standing at entrance/exit (#11308)");

        // 3. Shared catalog dispatch for bound hotbar ('rest') and UI ('talk') actions (R12727-1).
        session.StepPlay(InputEvents.UiAction("""{"action":"bind","slot":0,"kind":"action","id":"rest"}"""));
        session.StepPlay(InputEvents.Key(KeyboardControl.KeyR, InputEdge.Pressed));
        session.StepPlay(InputEvents.Key(KeyboardControl.KeyR, InputEdge.Released));
        Check.That(session.Actions.Readout().Contains("rest:", StringComparison.Ordinal),
            "bound hotbar 'rest' action dispatches through shared WanderingActions.Catalog (R12727-1)");

        int catalogTalkCalls = 0;
        session.Actions.Talk = () => { catalogTalkCalls++; return true; };
        session.StepPlay(InputEvents.UiAction("""{"action":"talk"}"""));
        Check.Equal(1, catalogTalkCalls, "UI 'talk' action dispatches through shared WanderingActions.Catalog (R12727-1)");
        Check.Equal(4, talkCalls, "UI 'talk' uses Actions.Talk without re-firing KeyE faced-use");
    }
}
