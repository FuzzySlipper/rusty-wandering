using System.Numerics;
using CraftSurvive.Game.Modules.Actions;
using CraftSurvive.Game.Modules.Combat;
using CraftSurvive.Game.Modules.Content;
using CraftSurvive.Game.Modules.Debugging;
using CraftSurvive.Game.Modules.Inventory;
using CraftSurvive.Game.Modules.Options;
using CraftSurvive.Game.Modules.Player;
using CraftSurvive.Game.Modules.Terrain;
using Rusty.Engine;
using Rusty.Engine.Input;
using Rusty.Engine.Interaction;
using TerrainVoxelAddress = CraftSurvive.Game.Modules.Terrain.VoxelAddress;

namespace CraftSurvive.Game.Tests;

/// <summary>
/// Step 4 (#12728) focused verification runs covering:
/// 1. Engine RadialDeadzone + smooth quadratic right-stick curve, stick swap, and real host-frame delta
///    turning while world simulation time is paused or waiting (zero admitted steps).
/// 2. Configurable Engine AimAssist (AimHelp 0%..100%) assisting both foes and world targets (console
///    buttons &amp; pickaxe dig blocks) strictly on controller without disrupting mouse look.
/// 3. Action completeness audit over every WanderingControls action and every gameplay context set:
///    zero intra-set clashes, core actions live in every play set, and keyboard + controller + word/menu
///    reachability for every action (except explicitly documented debug exceptions).
/// 4. Scripted real-game controller combat and traversal encounter fought end-to-end strictly with
///    controller inputs (Left Stick, Right Stick + AimAssist, Command Radial ready/stow, RT strike &amp;
///    pickaxe hold-dig, LT+RT firearm ADS shot, X use, LB/RB + D-pad Up hotbar, D-pad Left climb, Start pause).
/// </summary>
internal static class Step4Runs
{
    private const float StepDt = 1f / 60f;

    internal static void StickCurveAndPausedTurning()
    {
        // 1. Engine RadialDeadzone + smooth quadratic look curve vs linear move remap.
        Vector2 insideDeadzone = PlayerInputState.ApplyLookStickCurve(new Vector2(0.10f, 0.10f), PlayerConstants.ControllerStickDeadzone);
        Check.Equal(Vector2.Zero, insideDeadzone, "stick inside 0.15 radial deadzone produces zero look");

        float halfRemap = PlayerConstants.ControllerStickDeadzone + (0.5f * (1f - PlayerConstants.ControllerStickDeadzone));
        Vector2 linearHalf = PlayerInputState.ApplyRadialDeadzone(new Vector2(halfRemap, 0f), PlayerConstants.ControllerStickDeadzone);
        Vector2 curvedHalf = PlayerInputState.ApplyLookStickCurve(new Vector2(halfRemap, 0f), PlayerConstants.ControllerStickDeadzone);
        Vector2 curvedFull = PlayerInputState.ApplyLookStickCurve(new Vector2(1f, 0f), PlayerConstants.ControllerStickDeadzone);
        Check.That(MathF.Abs(linearHalf.X - 0.5f) < 0.01f, $"move stick remaps linearly (~0.5, got {linearHalf.X:F3})");
        Check.That(MathF.Abs(curvedHalf.X - 0.25f) < 0.01f, $"look stick uses smooth quadratic curve (~0.25 at mid-deflection, got {curvedHalf.X:F3})");
        Check.That(MathF.Abs(curvedFull.X - 1f) < 0.01f, $"look stick reaches full speed at rim (1.0, got {curvedFull.X:F3})");

        // 2. Real host-frame delta turns right stick while world simulation time is paused AND on zero-step waiting frames!
        using ProductHarness harness = new();
        harness.Call(p =>
        {
            p.ProbePlayer.LookTo(0d, 0d);
            p.ProbePlayer.AimAssist.Strength = 0f;
            p.ProbeSetWorldTimePaused(true);
        });

        double yawBeforePauseTurn = harness.Product.ProbePlayer.Observe().YawDegrees;
        Vector3 feetBeforePauseTurn = harness.Product.ProbePlayer.WorldFeetPosition;
        for (int i = 0; i < 15; i++)
        {
            harness.UpdateWithHostTime(
                hostElapsedSeconds: StepDt,
                admittedSteps: 0U,
                InputEvents.ControllerAxis(ControllerAxis.Axis0, 0.9f), // Left stick must NOT move player while world time is paused
                InputEvents.ControllerAxis(ControllerAxis.Axis2, 0.85f)); // Right stick MUST turn view via HostElapsedSeconds!
        }

        double yawAfterPauseTurn = harness.Product.ProbePlayer.Observe().YawDegrees;
        Vector3 feetAfterPauseTurn = harness.Product.ProbePlayer.WorldFeetPosition;
        Check.That(Math.Abs(yawAfterPauseTurn - yawBeforePauseTurn) > 5d,
            $"right stick turns view using real frame delta while world time is paused (before={yawBeforePauseTurn:F2}, after={yawAfterPauseTurn:F2})");
        Check.That(Vector3.Distance(feetBeforePauseTurn, feetAfterPauseTurn) < 0.001f,
            "world-paused look-only update keeps player position stationary");

        // 3. Zero-admitted-step waiting frame during live play also turns right stick via HostElapsedSeconds.
        harness.Call(p => p.ProbeSetWorldTimePaused(false));
        harness.UpdateWithHostTime(StepDt, 0U, InputEvents.ControllerAxis(ControllerAxis.Axis2, 0f));
        double yawBeforeWait = harness.Product.ProbePlayer.Observe().YawDegrees;
        for (int i = 0; i < 10; i++)
        {
            harness.UpdateWithHostTime(StepDt, 0U, InputEvents.ControllerAxis(ControllerAxis.Axis2, -0.85f));
        }

        double yawAfterWait = harness.Product.ProbePlayer.Observe().YawDegrees;
        Check.That(Math.Abs(yawAfterWait - yawBeforeWait) > 3d,
            $"right stick turns cleanly during zero-step waiting frames via HostElapsedSeconds (before={yawBeforeWait:F2}, after={yawAfterWait:F2})");

        // 4. Stick swap works with smooth look curve (left stick Axis0 turns smoothly while right stick Axis2/3 moves).
        harness.Call(p =>
        {
            p.ProbePlayer.InputState.ApplyLookOptions(new PlayerLookReadout(1f, false, 1f, false, true, 0.15f, 70f, 1f));
            PlayerInputFrame swapped = p.ProbePlayer.InputState.Consume(
            [
                InputEvents.ControllerAxis(ControllerAxis.Axis0, halfRemap),
                InputEvents.ControllerAxis(ControllerAxis.Axis2, 0.8f),
            ], StepDt);
            Check.That(swapped.PlanarIntent.X > 0.7f, "sticksSwapped routes right stick to movement");
            float expectedHalfCurvedDelta = 0.25f * PlayerConstants.ControllerLookInputUnitsPerSecond * StepDt;
            Check.That(MathF.Abs(swapped.ControllerLookDelta.X - expectedHalfCurvedDelta) < 0.5f,
                $"sticksSwapped routes left stick through quadratic look curve (expected ~{expectedHalfCurvedDelta:F2}, got {swapped.ControllerLookDelta.X:F2})");
            p.ProbePlayer.InputState.Reset();
            p.ProbePlayer.InputState.ApplyLookOptions(p.ProbeOptions.Look);
        });

        // 5. R12728-1: Holding RT with Pickaxe, pausing world time (scale 0), releasing RT during pause while
        //    holding a sustained right stick must clear hold-digging cleanly on resume while the sustained stick still turns!
        DebugRoomSpec pauseDigHall = new(
            "step4-pause-dig-hall",
            "Step 4 Pause Dig Hall",
            "Dirt wall for RT release-during-pause regression check (R12728-1).",
            VoxelSurfaceMode.GreedyCubes,
            AllowEditing: true,
            () =>
            {
                DebugRoomBuilder room = new(24, 14, 24);
                room.AddEnclosedChamber(0, 0, 23, 23, BlockId.Stone, BlockId.Stone, 8);
                room.FillBox(6, 2, 9, 17, 6, 10, BlockId.Dirt);
                return room.Build(spawnFeet: new Vector3(12f, 2f, 12.8f));
            });
        harness.Call(p =>
        {
            p.ProbePlayer.EnterDebugRoom(pauseDigHall);
            p.ProbePlayer.LookTo(0d, 0d);
            int pickSlot = p.ProbeInventory.Held().First(s => s.Item == ItemCatalog.Pickaxe).Slot;
            p.ProbeInventory.Equip(pickSlot);
        });
        int swingsBeforePauseDig = harness.Product.ProbeCombat.Swing.SwingCount;
        // Start holding RT to dig + tilt right stick before entering world pause.
        harness.UpdateWithHostTime(StepDt, 1U,
            InputEvents.ControllerButton(ControllerButton.Button7, InputEdge.Pressed),
            InputEvents.ControllerAxis(ControllerAxis.Axis2, 0.75f));
        for (int i = 0; i < 6; i++)
        {
            harness.UpdateWithHostTime(StepDt, 1U, InputEvents.ControllerButton(ControllerButton.Button7, InputEdge.Held));
        }
        Check.Equal(swingsBeforePauseDig + 1, harness.Product.ProbeCombat.Swing.SwingCount,
            "RT hold begins pickaxe swing before world pause (R12728-1)");
        Check.That(harness.Product.ProbeCombat.IsHoldingDig, "pickaxe hold-digging is active before world pause (R12728-1)");

        // Pause world time (debug.time.scale 0), release RT during pause while keeping right stick tilted (no new Axis2 event!).
        harness.Call(p => p.ProbeSetWorldTimePaused(true));
        double yawAtPauseRelease = harness.Product.ProbePlayer.Observe().YawDegrees;
        harness.UpdateWithHostTime(StepDt, 0U, InputEvents.ControllerButton(ControllerButton.Button7, InputEdge.Released));
        Check.That(!harness.Product.ProbeCombat.IsHoldingDig,
            "world pause clears pickaxe hold-digging immediately so RT release is never lost (R12728-1)");
        // Sustained right stick (without resending Axis2) keeps turning across subsequent paused frames!
        for (int i = 0; i < 8; i++)
        {
            harness.UpdateWithHostTime(StepDt, 0U);
        }
        double yawAfterSustainedPauseStick = harness.Product.ProbePlayer.Observe().YawDegrees;
        Check.That(Math.Abs(yawAfterSustainedPauseStick - yawAtPauseRelease) > 5d,
            $"sustained right stick keeps turning across paused frames after clearing gameplay holds (before={yawAtPauseRelease:F2}, after={yawAfterSustainedPauseStick:F2}, R12728-1)");
        harness.UpdateWithHostTime(StepDt, 0U, InputEvents.ControllerAxis(ControllerAxis.Axis2, 0f));

        // Resume world time (scale 1): let the first swing finish and verify NO repeat pickaxe swing fires!
        harness.Call(p => p.ProbeSetWorldTimePaused(false));
        for (int i = 0; i < 70; i++)
        {
            harness.UpdateWithHostTime(StepDt, 1U);
        }
        Check.Equal(swingsBeforePauseDig + 1, harness.Product.ProbeCombat.Swing.SwingCount,
            "releasing RT during world pause stops repeat pickaxe swings on resume (R12728-1)");
        Check.That(!harness.Product.ProbeCombat.IsHoldingDig,
            "pickaxe hold-digging stays cleared after resume (R12728-1)");
    }

    internal static void AimAssistFoesAndWorldTargets()
    {
        using ProductHarness harness = new();

        // 1. AimHelp option is exposed in Engine PlayerOptions, defaults to 50%, and tunes cleanly down to 0% and up to 100%.
        harness.Call(p =>
        {
            Check.Equal(50, p.ProbeOptions.AimHelpPercent, "Aim help defaults to 50% (#12728)");
            Check.That(MathF.Abs(p.ProbePlayer.AimAssist.Strength - 0.5f) < 0.001f, "PlayerAimAssist.Strength mirrors default 50%");
            Check.That(p.ProbeOptions.TryChange("aimHelp", "0", out string r0), $"aimHelp accepts 0 ({r0})");
        });
        harness.Update();
        harness.Call(p => Check.Equal(0f, p.ProbePlayer.AimAssist.Strength, "aimHelp=0% disables AimAssist strength live"));

        // Enter CombatLab and clear existing creatures so we can place one deterministic foe right in front of the player.
        Vector3 foePoint = default;
        harness.Call(p =>
        {
            p.ProbePlayer.EnterDebugRoom(DebugRoomCatalog.CombatLab);
            DebugRoomSession room = p.ProbePlayer.ActiveDebugRoom!;
            p.ProbeCreatures.ClearSpace(room.CreatureSpace);
            Vector3 playerFeet = p.ProbePlayer.WorldFeetPosition;
            Vector3 spawnFeet = playerFeet + new Vector3(0.45f, 0f, -5.0f); // slightly right of straight ahead (-Z)
            p.ProbeCreatures.SpawnInSpace(room.CreatureSpace, "gaunt", spawnFeet, 1, "idle");
            foePoint = spawnFeet + new Vector3(0f, 1.0f, 0f);
            p.ProbePlayer.LookTo(0d, 0d);
        });
        harness.Update();

        // 2. With AimHelp = 0%, controller turn across the foe produces ZERO slowdown and ZERO shot correction!
        harness.Update(InputEvents.ControllerAxis(ControllerAxis.Axis2, 0.45f));
        harness.Call(p =>
        {
            Vector3 rawDir = p.ProbePlayer.AimForward;
            Vector3 resolved = p.ProbePlayer.ResolveShotAim(rawDir);
            Check.That(Vector3.Dot(Vector3.Normalize(rawDir), resolved) > 0.99999f,
                "aimHelp=0% leaves controller shot aim completely uncorrected (#12728)");
        });
        harness.Update(InputEvents.ControllerAxis(ControllerAxis.Axis2, 0f));

        // 3. With AimHelp = 100%, controller turn toward the foe engages Engine AimAssist (slowdown < 1, focus selected, shot nudged toward foe)!
        harness.Call(p =>
        {
            Check.That(p.ProbeOptions.TryChange("aimHelp", "100", out string r100), $"aimHelp accepts 100 ({r100})");
            p.ProbePlayer.LookTo(0d, 0d);
        });
        harness.Update();
        Check.Equal(1f, harness.Product.ProbePlayer.AimAssist.Strength, "aimHelp=100% updates AimAssist strength live");

        // Deflect right stick gently toward the slightly-right foe so Engine AimAssist acquires and slows over the foe.
        harness.Update(InputEvents.ControllerAxis(ControllerAxis.Axis2, 0.35f));
        harness.Call(p =>
        {
            AimAssistReadout? lookReadout = p.ProbePlayer.AimAssist.LastLookReadout;
            Check.That(lookReadout is not null && lookReadout.Active, "AimAssist activates on controller look near foe (#12728)");
            Check.That(lookReadout!.Focus.Selected.HasValue, "AimAssist acquires combat foe candidate");
            Check.That(lookReadout.SlowdownScale < 1f,
                $"AimAssist slows look speed across foe (scale={lookReadout.SlowdownScale:F3})");

            Vector3 eye = p.ProbePlayer.WorldEyePosition;
            Vector3 toFoe = Vector3.Normalize(foePoint - eye);
            Vector3 raw = Vector3.Normalize(p.ProbePlayer.AimForward);
            Vector3 corrected = p.ProbePlayer.ResolveShotAim(raw);
            Check.That(p.ProbePlayer.AimAssist.LastShotReadout.Assisted, "AimAssist.CorrectShot assists controller shot toward foe");
            Check.That(Vector3.Dot(corrected, toFoe) > Vector3.Dot(raw, toFoe),
                "AimAssist.CorrectShot nudges controller shot closer to the foe");
        });
        harness.Update(InputEvents.ControllerAxis(ControllerAxis.Axis2, 0f));

        // 4. Mouse look is NEVER slowed or pulled by controller AimAssist even at AimHelp = 100%!
        harness.Call(p =>
        {
            p.ProbePlayer.LookTo(0d, 0d);
            p.ProbePlayer.AimAssist.Clear();
        });
        double yawBeforeMouse = harness.Product.ProbePlayer.Observe().YawDegrees;
        harness.Update(InputEvents.PointerDelta(25f, 0f));
        double yawAfterMouse = harness.Product.ProbePlayer.Observe().YawDegrees;
        double expectedMouseDelta = 25d * PlayerConstants.LookDegreesPerPointerUnit;
        Check.That(Math.Abs((yawAfterMouse - yawBeforeMouse) - expectedMouseDelta) < 0.05d,
            $"mouse look is untouched by controller AimAssist (expected +{expectedMouseDelta:F2} deg, got +{yawAfterMouse - yawBeforeMouse:F2} deg)");
        Check.That(harness.Product.ProbePlayer.AimAssist.LastLookReadout is null,
            "mouse pointer look never invokes controller AimAssist");

        // 5. World targets: CombatLab console button AND aimed pickaxe dig block are assisted on controller!
        harness.Call(p =>
        {
            DebugRoomSession room = p.ProbePlayer.ActiveDebugRoom!;
            p.ProbeCreatures.ClearSpace(room.CreatureSpace);
            // Stand 2.2 m south of button index 3 (at x=17, z=31.5), looking slightly left of it (in radians).
            DebugRoomButton btn = room.Blueprint.Buttons[3];
            Vector3 btnPos = room.ToSession(btn.Position + (Vector3.UnitY * 0.9f));
            Vector3 standFeet = room.ToSession(btn.Position + new Vector3(0f, 0f, 2.2f));
            p.ProbePlayer.MoveWithinSeparateSpace(standFeet);
            Vector3 toBtn = Vector3.Normalize(btnPos - p.ProbePlayer.WorldEyePosition);
            double yawRad = Math.Atan2(toBtn.X, -toBtn.Z);
            double pitchRad = Math.Asin(Math.Clamp(toBtn.Y, -0.99f, 0.99f));
            p.ProbePlayer.LookTo(yawRad - 0.06d, pitchRad);
            p.ProbePlayer.AimAssist.Clear();
        });
        harness.Update(InputEvents.ControllerAxis(ControllerAxis.Axis2, 0.35f));
        harness.Call(p =>
        {
            AimAssistReadout? btnReadout = p.ProbePlayer.AimAssist.LastLookReadout;
            Check.That(btnReadout is not null && btnReadout.Active && btnReadout.Focus.Selected.HasValue,
                "AimAssist acquires world target (Combat Lab console button) on controller (#12728)");
            Check.That(btnReadout!.SlowdownScale < 1f,
                $"AimAssist slows across world console button (scale={btnReadout.SlowdownScale:F3})");
        });
        harness.Update(InputEvents.ControllerAxis(ControllerAxis.Axis2, 0f));

        // Pickaxe aimed dig-block world target in DigHall.
        DebugRoomSpec digHall = new(
            "step4-dig-hall",
            "Step 4 Dig Hall",
            "Dirt wall ahead for pickaxe AimAssist world-target check.",
            VoxelSurfaceMode.GreedyCubes,
            AllowEditing: true,
            () =>
            {
                DebugRoomBuilder room = new(24, 14, 24);
                room.AddEnclosedChamber(0, 0, 23, 23, BlockId.Stone, BlockId.Stone, 8);
                room.FillBox(6, 2, 9, 17, 6, 10, BlockId.Dirt);
                return room.Build(spawnFeet: new Vector3(12f, 2f, 12.8f));
            });
        harness.Call(p =>
        {
            p.ProbePlayer.EnterDebugRoom(digHall);
            p.ProbePlayer.LookTo(0d, 0d);
            int pickSlot = p.ProbeInventory.Held().First(s => s.Item == ItemCatalog.Pickaxe).Slot;
            p.ProbeInventory.Equip(pickSlot);
            p.ProbePlayer.AimAssist.Clear();
        });
        harness.Update(InputEvents.ControllerAxis(ControllerAxis.Axis2, 0.30f));
        harness.Call(p =>
        {
            AimAssistReadout? digReadout = p.ProbePlayer.AimAssist.LastLookReadout;
            Check.That(digReadout is not null && digReadout.Active && digReadout.Focus.Selected.HasValue,
                "AimAssist acquires aimed diggable block world target when holding Pickaxe (#12728)");
        });
        harness.Update(InputEvents.ControllerAxis(ControllerAxis.Axis2, 0f));
    }

    internal static void ActionCompletenessAudit(Stage stage)
    {
        // Load real Command Radial definitions from src/ui/command-radial.ts so indirect radial/screen controller
        // paths are verified against actual live UI code rather than hardcoded trust lists (#12728 R12728-2).
        string repoRoot = LocateRepoRoot();
        string radialSource = File.ReadAllText(Path.Combine(repoRoot, "src", "ui", "command-radial.ts"));
        HashSet<string> realRadialClaimActions = ExtractRadialClaimActions(radialSource);
        HashSet<string> realRadialScreenTabs = ExtractRadialScreenTabs(radialSource);
        Check.That(realRadialClaimActions.Count >= 6,
            $"parsed real Command Radial claimed actions from command-radial.ts (found {realRadialClaimActions.Count})");
        Check.That(realRadialScreenTabs.Count == 4,
            $"parsed all 4 real Command Radial screen tabs from command-radial.ts (found {realRadialScreenTabs.Count})");

        // Documented, explicit exceptions on WanderingControls.All:
        // - impulse: diagnostic-only sidestep test action (hidden in Options menu).
        // - combat-weapon-1..4: Combat Lab debug-room quick weapon rack (controller uses Switch Weapon console button).
        HashSet<string> debugOnlyControlExceptions = new(StringComparer.Ordinal)
        {
            "impulse",
            "combat-weapon-1",
            "combat-weapon-2",
            "combat-weapon-3",
            "combat-weapon-4",
        };

        // Pad-only shortcut aliases whose keyboard/mouse equivalent is wheel / digits / KeyX.
        HashSet<string> padAliasForKeyboardWheelOrRadial = new(StringComparer.Ordinal)
        {
            "hotbar-prev", "hotbar-next", "radial-select",
        };

        // Continuous locomotion / menu-chrome controls that intentionally do not expose a chat-style word command.
        HashSet<string> continuousOrMenuWordExceptions = new(StringComparer.Ordinal)
        {
            "move-forward", "move-backward", "move-left", "move-right",
            "jump", "crouch", "sprint", "pause",
            "hotbar-prev", "hotbar-next",
            "hotbar-1", "hotbar-2", "hotbar-3", "hotbar-4", "hotbar-5",
            "hotbar-6", "hotbar-7", "hotbar-8", "hotbar-9",
            "radial-select",
        };

        // Map InputAction name -> canonical RustyWorlds.Playing.Actions catalog word name.
        Dictionary<string, string> controlToCatalogWord = new(StringComparer.Ordinal)
        {
            ["primary"] = "strike",
            ["aim"] = "aim-start",
            ["use"] = "use",
            ["climb"] = "climb",
            ["ready-weapon"] = "ready-weapon",
            ["reload"] = "reload",
            ["gun-melee"] = "gun-melee",
            ["bayonet"] = "bayonet",
            ["cast"] = "cast",
            ["build-cycle-piece"] = "build-cycle-piece",
            ["build-cycle-material"] = "build-cycle-material",
            ["build-undo"] = "undo",
            ["hotbar-use"] = "hotbar-use",
            ["radial"] = "radial",
            ["pack"] = "screen",
            ["character"] = "screen",
            ["fieldcraft"] = "screen",
            ["journal"] = "screen",
        };

        // 1. Context-set completeness & zero intra-set clashes across EVERY play set.
        foreach (string set in WanderingControls.PlaySets)
        {
            foreach (InputAction required in WanderingControls.RequiredInEveryPlaySet)
            {
                Check.That(WanderingControls.IsLiveIn(required, set),
                    $"Core action '{required.Name}' must remain active in play set '{set}' (#12728)");
            }

            Dictionary<ActionControl, string> seen = [];
            Dictionary<ControllerButton, string> seenButtons = [];
            foreach (InputAction action in WanderingControls.All)
            {
                if (!WanderingControls.IsLiveIn(action, set)) continue;
                foreach (ActionControl control in new[] { action.Key, action.SecondKey })
                {
                    if (control.Equals(default)) continue;
                    Check.That(!seen.ContainsKey(control),
                        $"No intra-set clash in '{set}' for control '{control}' (between '{seen.GetValueOrDefault(control)}' and '{action.Name}')");
                    seen[control] = action.Name;
                }

                if (action.Button != ControllerButton.None)
                {
                    Check.That(!seenButtons.ContainsKey(action.Button),
                        $"No intra-set clash in '{set}' for button '{action.Button}' (between '{seenButtons.GetValueOrDefault(action.Button)}' and '{action.Name}')");
                    seenButtons[action.Button] = action.Name;
                }
            }
        }

        // 2. Audit EVERY declared InputAction in WanderingControls.All against real keyboard, controller, radial/screen, and catalog definitions.
        using ActionSession catalogSession = new(stage);
        Dictionary<string, RustyWorlds.Playing.PlayerAction> catalogByName = catalogSession.Actions.Unified.Catalog.All
            .ToDictionary(a => a.Name, StringComparer.OrdinalIgnoreCase);
        HashSet<string> controlNames = WanderingControls.All.Select(a => a.Name).ToHashSet(StringComparer.Ordinal);
        bool radialHasControllerButton = WanderingControls.Radial.Button != ControllerButton.None
            || WanderingControls.RadialSelect.Button != ControllerButton.None;
        bool radialHasKeyboardOrMouse = !WanderingControls.Radial.Key.Equals(default)
            || !WanderingControls.Radial.SecondKey.Equals(default);
        bool hotbarStepHasControllerButtons = WanderingControls.HotbarPrev.Button != ControllerButton.None
            && WanderingControls.HotbarNext.Button != ControllerButton.None
            && WanderingControls.HotbarUse.Button != ControllerButton.None;

        // Anti-rot check: every documented control exception must still exist in WanderingControls.All.
        foreach (string name in debugOnlyControlExceptions.Concat(padAliasForKeyboardWheelOrRadial).Concat(continuousOrMenuWordExceptions))
        {
            Check.That(controlNames.Contains(name), $"Documented control exception '{name}' still exists in WanderingControls.All (anti-rot, R12728-2)");
        }

        foreach (InputAction action in WanderingControls.All)
        {
            if (debugOnlyControlExceptions.Contains(action.Name))
                continue;

            bool hasKeyboardOrMouse = !action.Key.Equals(default)
                || !action.SecondKey.Equals(default)
                || padAliasForKeyboardWheelOrRadial.Contains(action.Name);

            bool hasDirectControllerButton = action.Button != ControllerButton.None;
            bool isLeftStickMovement = action.Name is "move-forward" or "move-backward" or "move-left" or "move-right";
            bool isHotbarSlotViaBumpers = action.Name.StartsWith("hotbar-", StringComparison.Ordinal)
                && action.Name.Length == "hotbar-1".Length
                && hotbarStepHasControllerButtons;
            bool isRealRadialClaim = radialHasControllerButton && realRadialClaimActions.Contains(action.Name);
            bool isRealRadialScreen = radialHasControllerButton && realRadialScreenTabs.Contains(action.Name);
            bool hasVerifiedControllerPath = hasDirectControllerButton
                || isLeftStickMovement
                || isHotbarSlotViaBumpers
                || isRealRadialClaim
                || isRealRadialScreen;

            bool hasWordOrDocumentedException = continuousOrMenuWordExceptions.Contains(action.Name)
                || (controlToCatalogWord.TryGetValue(action.Name, out string? word) && catalogByName.ContainsKey(word));

            Check.That(hasKeyboardOrMouse, $"Control '{action.Name}' has a keyboard/mouse binding or wheel/radial equivalent (#12728)");
            Check.That(hasVerifiedControllerPath,
                $"Control '{action.Name}' has a verified controller path (direct button, left stick, bumpers, or real command-radial.ts entry, #12728 R12728-2)");
            Check.That(hasWordOrDocumentedException,
                $"Control '{action.Name}' has a shared catalog word command or sits on the documented locomotion/UI exception list (#12728)");
        }

        // 3. Audit EVERY action in WanderingActions.Catalog (catches catalog-only actions like rest/talk/enter/leave/place-torch/undo, #12728 R12728-2, #12729).
        // Explicit, documented catalog exceptions:
        // - Internal PlayerKey.While / buffer helper pairs owned by another public catalog action (`dig` / `aim-start`).
        HashSet<string> internalHelperCatalogActions = new(StringComparer.Ordinal)
        {
            "dig-swing",
            "dig-hold-begin",
            "dig-hold-end",
            "aim-end",
        };
        // - Debug-room only Combat Lab quick weapon rack (`Digit1..Digit4`; controller uses Combat Lab Switch Weapon button).
        HashSet<string> debugOnlyCatalogActions = new(StringComparer.Ordinal)
        {
            "combat-weapon",
        };

        // Anti-rot check: every documented catalog exception must actually exist in WanderingActions.Catalog.
        foreach (string name in internalHelperCatalogActions.Concat(debugOnlyCatalogActions))
        {
            Check.That(catalogByName.ContainsKey(name),
                $"Documented catalog exception '{name}' still exists in WanderingActions.Catalog (anti-rot, R12728-2)");
        }

        // Direct gameplay control lookup by catalog word name (including dig/build-place/place* -> Primary, build-remove -> Aim, talk/enter/leave -> Use, hotbar actions -> HotbarUse).
        Dictionary<string, InputAction> directControlForCatalogAction = new(StringComparer.Ordinal)
        {
            ["strike"] = WanderingControls.Primary,
            ["dig"] = WanderingControls.Primary,
            ["build-place"] = WanderingControls.Primary,
            ["place"] = WanderingControls.Primary,
            ["place-wall"] = WanderingControls.Primary,
            ["place-floor"] = WanderingControls.Primary,
            ["build-remove"] = WanderingControls.Aim,
            ["build-cycle-piece"] = WanderingControls.BuildCyclePiece,
            ["build-cycle-material"] = WanderingControls.BuildCycleMaterial,
            ["aim-start"] = WanderingControls.Aim,
            ["use"] = WanderingControls.Use,
            ["climb"] = WanderingControls.Climb,
            ["ready-weapon"] = WanderingControls.ReadyWeapon,
            ["reload"] = WanderingControls.ReloadFirearm,
            ["gun-melee"] = WanderingControls.FirearmMelee,
            ["bayonet"] = WanderingControls.ToggleBayonet,
            ["cast"] = WanderingControls.Cast,
            ["radial"] = WanderingControls.Radial,
            ["hotbar-use"] = WanderingControls.HotbarUse,
            ["use-slot"] = WanderingControls.HotbarUse,
            ["use-item"] = WanderingControls.HotbarUse,
            ["formula"] = WanderingControls.HotbarUse,
            ["technique"] = WanderingControls.HotbarUse,
            ["talk"] = WanderingControls.Use,
            ["enter"] = WanderingControls.Use,
            ["leave"] = WanderingControls.Use,
            ["place-torch"] = WanderingControls.HotbarUse, // Torch is an ordinary usable item in hotbar/pack (KeyR / D-pad Up)
            ["eat"] = WanderingControls.HotbarUse,         // Food (meat/ration) is an ordinary usable pack/hotbar item (#12730)
            ["bandage"] = WanderingControls.HotbarUse,     // Bandage is an ordinary usable pack/hotbar item (#12730)
            ["put-down"] = WanderingControls.Use,          // Tap E / Hold E carry radial (#13267)
            ["release"] = WanderingControls.Use,           // Hold E carry radial ("Let go", #13267)
            ["throw"] = WanderingControls.Aim,             // Right-click / LT or Hold E carry radial (#13267)
        };

        foreach (string catalogName in catalogByName.Keys)
        {
            if (internalHelperCatalogActions.Contains(catalogName)
                || debugOnlyCatalogActions.Contains(catalogName))
            {
                continue;
            }

            bool hasDirectKb = false;
            bool hasDirectPad = false;
            if (directControlForCatalogAction.TryGetValue(catalogName, out InputAction? bound))
            {
                hasDirectKb = !bound.Key.Equals(default) || !bound.SecondKey.Equals(default);
                hasDirectPad = bound.Button != ControllerButton.None;
            }

            bool hasRadialClaim = realRadialClaimActions.Contains(catalogName);
            if (hasRadialClaim)
            {
                // Verify the C# PlayerAction parser actually accepts the JSON claim emitted by command-radial.ts!
                PlayerAction parsed = PlayerAction.Parse(System.Text.Encoding.UTF8.GetBytes($"{{\"action\":\"{catalogName}\"}}"));
                Check.That(parsed.Kind != default,
                    $"Command Radial claim '{catalogName}' parses cleanly in PlayerAction.Parse (kind={parsed.Kind}, R12728-2)");
            }

            bool hasScreenPath = catalogName == "screen"
                && realRadialScreenTabs.SetEquals(["pack", "character", "fieldcraft", "journal"])
                && !WanderingControls.Pack.Key.Equals(default)
                && !WanderingControls.Character.Key.Equals(default)
                && !WanderingControls.Fieldcraft.Key.Equals(default)
                && !WanderingControls.Journal.Key.Equals(default);

            bool kbPath = hasDirectKb || (hasRadialClaim && radialHasKeyboardOrMouse) || hasScreenPath;
            bool padPath = hasDirectPad || (hasRadialClaim && radialHasControllerButton) || (hasScreenPath && radialHasControllerButton);

            Check.That(kbPath,
                $"Catalog action '{catalogName}' has a verified keyboard/mouse path (direct binding, real command-radial.ts claim, or screen shortcut, R12728-2)");
            Check.That(padPath,
                $"Catalog action '{catalogName}' has a verified controller path (direct button, real command-radial.ts claim, or real radial screen sector, R12728-2)");
        }

        // Verify torch is truly usable via the hotbar/pack path cited for `place-torch` above.
        Check.That(ItemCatalog.Torch.Use != ItemUse.None, "ItemCatalog.Torch has a live pack/hotbar Use rule backing place-torch (R12728-2)");
    }

    private static string LocateRepoRoot()
    {
        DirectoryInfo? dir = new(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "src", "ui", "command-radial.ts")))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("Could not locate repository root containing src/ui/command-radial.ts.");
    }

    private static HashSet<string> ExtractRadialClaimActions(string source)
    {
        HashSet<string> actions = new(StringComparer.Ordinal);
        foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(
            source, @"claim\(\{\s*action:\s*'([^']+)'"))
        {
            actions.Add(m.Groups[1].Value);
        }
        foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(
            source, @"claim\(\{\s*action:\s*[^?]+\?\s*'([^']+)'\s*:\s*'([^']+)'"))
        {
            actions.Add(m.Groups[1].Value);
            actions.Add(m.Groups[2].Value);
        }
        return actions;
    }

    private static HashSet<string> ExtractRadialScreenTabs(string source)
    {
        HashSet<string> tabs = new(StringComparer.Ordinal);
        if (source.Contains("callbacks.openPack()", StringComparison.Ordinal)) tabs.Add("pack");
        if (source.Contains("callbacks.openCharacter()", StringComparison.Ordinal)) tabs.Add("character");
        if (source.Contains("callbacks.openFieldcraft()", StringComparison.Ordinal)) tabs.Add("fieldcraft");
        if (source.Contains("callbacks.openJournal()", StringComparison.Ordinal)) tabs.Add("journal");
        return tabs;
    }

    internal static void ControllerCombatEncounterRun()
    {
        using ProductHarness harness = new();

        // Start in Combat Lab with AimHelp = 75% and switch targets to HOSTILE using controller only!
        harness.Call(p =>
        {
            p.ProbeOptions.TryChange("aimHelp", "75", out _);
            p.ProbePlayer.EnterDebugRoom(DebugRoomCatalog.CombatLab);
            DebugRoomSession room = p.ProbePlayer.ActiveDebugRoom!;
            p.ProbeCreatures.ClearSpace(room.CreatureSpace);
            // Spawn one live enemy directly ahead of the player at melee/approach distance (5 m ahead).
            Vector3 playerFeet = p.ProbePlayer.WorldFeetPosition;
            p.ProbeCreatures.SpawnInSpace(room.CreatureSpace, "gaunt", playerFeet + new Vector3(0.4f, 0f, -4.8f), 1, "idle");
            // Stand near the AI Passive/Hostile console button (button index 4) to flip AI via controller X (Button2)!
            DebugRoomButton aggroBtn = room.Blueprint.Buttons[4];
            Vector3 btnPos = room.ToSession(aggroBtn.Position + (Vector3.UnitY * 0.9f));
            Vector3 standFeet = room.ToSession(aggroBtn.Position + new Vector3(0f, 0f, 2.0f));
            p.ProbePlayer.MoveWithinSeparateSpace(standFeet);
            Vector3 toBtn = Vector3.Normalize(btnPos - p.ProbePlayer.WorldEyePosition);
            double yawRad = Math.Atan2(toBtn.X, -toBtn.Z);
            double pitchRad = Math.Asin(Math.Clamp(toBtn.Y, -0.99f, 0.99f));
            p.ProbePlayer.LookTo(yawRad, pitchRad);
        });
        harness.Update();

        // 1. Controller X (Button2) presses the Combat Lab AI toggle console button -> space flips to HOSTILE!
        Check.That(harness.Product.ProbeCreatures.IsSpacePassive(harness.Product.ProbePlayer.ActiveDebugRoom!.CreatureSpace),
            "Combat Lab starts passive");
        harness.Update(InputEvents.ControllerButton(ControllerButton.Button2, InputEdge.Pressed),
            InputEvents.ControllerButton(ControllerButton.Button2, InputEdge.Released));
        Check.That(!harness.Product.ProbeCreatures.IsSpacePassive(harness.Product.ProbePlayer.ActiveDebugRoom!.CreatureSpace),
            "Controller X (Button2) presses console button to switch Combat Lab AI to HOSTILE (#12728)");
        Check.That(harness.Product.ProbePlayer.LastGameplayOnController, "gameplay device is controller");

        // 2. Command Radial (Y Button3 -> ready-weapon claim) puts weapon away and readies it again on controller!
        long radialBefore = harness.Product.ProbeRadialOpenSequence;
        harness.Update(InputEvents.ControllerButton(ControllerButton.Button3, InputEdge.Pressed),
            InputEvents.ControllerButton(ControllerButton.Button3, InputEdge.Released));
        Check.Equal(radialBefore + 1, harness.Product.ProbeRadialOpenSequence, "Controller Y opens Command Radial");
        harness.Update(
            InputEvents.WorldAction("""{"action":"menu-screen-focus","owner":""}"""),
            InputEvents.UiAction("{\"action\":\"ready-weapon\"}"));
        Check.That(!harness.Product.ProbeCombat.WeaponReady, "Command Radial ready-weapon stows weapon on controller (#12728)");
        harness.Update(InputEvents.UiAction("{\"action\":\"ready-weapon\"}"));
        Check.That(harness.Product.ProbeCombat.WeaponReady, "Command Radial ready-weapon draws weapon back out on controller (#12728)");

        // 3. Real controller melee fight: walk up with Left Stick + Sprint (LS Button10), steer with Right Stick + AimAssist,
        //    and strike with RT (Button7) until the live hostile gaunt is defeated!
        int killsBefore = harness.Product.ProbeCombat.TotalKills;
        harness.Call(p =>
        {
            DebugRoomSession room = p.ProbePlayer.ActiveDebugRoom!;
            p.ProbeCreatures.ClearSpace(room.CreatureSpace);
            Vector3 feet = p.ProbePlayer.WorldFeetPosition;
            p.ProbeCreatures.SpawnInSpace(room.CreatureSpace, "gaunt", feet + new Vector3(0.25f, 0f, -3.2f), 1, "idle");
            p.ProbePlayer.LookTo(0d, -0.08d);
        });
        harness.Update();

        // Approach with Left Stick forward (Axis1 = -0.95) + Sprint (LS Button10) and turn right slightly with Right Stick (Axis2 = 0.25).
        harness.Update(
            InputEvents.ControllerAxis(ControllerAxis.Axis1, -0.95f),
            InputEvents.ControllerAxis(ControllerAxis.Axis2, 0.20f),
            InputEvents.ControllerButton(ControllerButton.Button10, InputEdge.Pressed));
        for (int i = 0; i < 16; i++)
        {
            harness.Update(
                InputEvents.ControllerAxis(ControllerAxis.Axis1, -0.95f),
                InputEvents.ControllerAxis(ControllerAxis.Axis2, 0.05f),
                InputEvents.ControllerButton(ControllerButton.Button10, InputEdge.Held));
        }
        harness.Update(
            InputEvents.ControllerAxis(ControllerAxis.Axis1, 0f),
            InputEvents.ControllerAxis(ControllerAxis.Axis2, 0f),
            InputEvents.ControllerButton(ControllerButton.Button10, InputEdge.Released));

        // Fight using RT (Button7) strikes until the gaunt falls!
        for (int volley = 0; volley < 12 && harness.Product.ProbeCombat.TotalKills == killsBefore; volley++)
        {
            // Keep nudging view toward any remaining foe with Right Stick if needed.
            harness.Update(InputEvents.ControllerButton(ControllerButton.Button7, InputEdge.Pressed));
            harness.Update(InputEvents.ControllerButton(ControllerButton.Button7, InputEdge.Released));
            for (int tick = 0; tick < 36 && harness.Product.ProbeCombat.TotalKills == killsBefore; tick++)
            {
                harness.Update();
            }
        }
        Check.That(harness.Product.ProbeCombat.TotalHits > 0, "Controller RT (Button7) lands melee hits on live foe (#12728)");
        Check.That(harness.Product.ProbeCombat.TotalKills > killsBefore, "Controller RT combat run defeats the live foe (#12728)");

        // 4. Firearm ADS on controller: move to ClimbHall (non-CombatLab), equip firearm, let swap finish,
        //    hold LT (Button6) to aim down sights, verify Aiming context set activates, and fire RT (Button7) while aiming!
        harness.Call(p =>
        {
            p.ProbePlayer.EnterDebugRoom(Stage.ClimbHall);
            p.ProbeCombat.SelectWeaponFromCommand(WeaponCatalog.PercussionRevolverId);
            p.ProbePlayer.LookTo(0d, 0d);
        });
        for (int i = 0; i < 24; i++) harness.Update();
        harness.Update(InputEvents.ControllerButton(ControllerButton.Button6, InputEdge.Pressed));
        for (int i = 0; i < 25; i++)
            harness.Update(InputEvents.ControllerButton(ControllerButton.Button6, InputEdge.Held));
        Check.That(harness.Product.ProbePlayer.AimingThroughSights, "Controller LT (Button6) aims readied firearm down sights (#12728)");
        Check.Equal(WanderingControls.Aiming, harness.Product.ProbePlayer.InputState.LiveSet, "LT aiming activates Aiming context set (#12728)");
        harness.Update(
            InputEvents.ControllerButton(ControllerButton.Button6, InputEdge.Held),
            InputEvents.ControllerButton(ControllerButton.Button7, InputEdge.Pressed));
        Check.That(harness.Product.ProbeCombat.Swing.Busy, "Controller RT fires readied firearm while LT aiming (#12728)");
        harness.Update(
            InputEvents.ControllerButton(ControllerButton.Button7, InputEdge.Released),
            InputEvents.ControllerButton(ControllerButton.Button6, InputEdge.Released));
        for (int i = 0; i < 20; i++) harness.Update();

        // 4b. LT (Button6) obeys the Hold-or-Switch option on Engine PlayerControls just like RMB (#12728)!
        harness.Call(p => Check.That(p.ProbePlayer.InputState.Controls.TrySwitch(WanderingControls.Aim.Name, true, out string msg),
            $"PlayerControls.TrySwitch sets Aim to Switch mode ({msg})"));
        harness.Update(InputEvents.ControllerButton(ControllerButton.Button6, InputEdge.Pressed),
            InputEvents.ControllerButton(ControllerButton.Button6, InputEdge.Released));
        Check.That(harness.Product.ProbePlayer.InputState.IsAimSwitched, "IsAimSwitched reflects Switch mode");
        for (int i = 0; i < 20; i++) harness.Update();
        Check.That(harness.Product.ProbePlayer.AimingThroughSights, "LT tap toggles ADS ON when Aim is in Switch mode (#12728)");
        harness.Update(InputEvents.ControllerButton(ControllerButton.Button6, InputEdge.Pressed),
            InputEvents.ControllerButton(ControllerButton.Button6, InputEdge.Released));
        for (int i = 0; i < 20; i++) harness.Update();
        Check.That(!harness.Product.ProbePlayer.AimingThroughSights, "second LT tap toggles ADS OFF when Aim is in Switch mode (#12728)");
        harness.Call(p => Check.That(p.ProbePlayer.InputState.Controls.TrySwitch(WanderingControls.Aim.Name, false, out string msg),
            $"PlayerControls.TrySwitch restores Aim to Hold mode ({msg})"));

        // 5. Pickaxe hold-to-dig on RT (Button7): triggers follow held item (holding RT digs consecutive blocks)!
        DebugRoomSpec digHall = new(
            "step4-rt-dig-hall",
            "Step 4 RT Dig Hall",
            "Two-deep dirt wall for RT hold-to-dig check.",
            VoxelSurfaceMode.GreedyCubes,
            AllowEditing: true,
            () =>
            {
                DebugRoomBuilder room = new(24, 14, 24);
                room.AddEnclosedChamber(0, 0, 23, 23, BlockId.Stone, BlockId.Stone, 8);
                room.FillBox(6, 2, 9, 17, 6, 10, BlockId.Dirt);
                return room.Build(spawnFeet: new Vector3(12f, 2f, 12.8f));
            });
        TerrainVoxelAddress firstBlock = default;
        TerrainVoxelAddress secondBlock = default;
        harness.Call(p =>
        {
            p.ProbePlayer.EnterDebugRoom(digHall);
            p.ProbePlayer.LookTo(0d, 0d);
            int pickSlot = p.ProbeInventory.Held().First(s => s.Item == ItemCatalog.Pickaxe).Slot;
            p.ProbeInventory.Equip(pickSlot);
            firstBlock = p.ProbePlayer.Aim().Target;
            secondBlock = new TerrainVoxelAddress(firstBlock.X, firstBlock.Y, firstBlock.Z - 1);
            Check.Equal((ushort)BlockId.Dirt, p.ProbePlayer.ActiveDebugRoom!.MaterialAt(firstBlock), "first dirt block intact before RT hold");
            Check.Equal((ushort)BlockId.Dirt, p.ProbePlayer.ActiveDebugRoom!.MaterialAt(secondBlock), "second dirt block intact before RT hold");
        });
        for (int i = 0; i < 24; i++) harness.Update(); // finish HeldHands draw (#13194)
        harness.Update(InputEvents.ControllerButton(ControllerButton.Button7, InputEdge.Pressed));
        for (int i = 0; i < 120; i++)
            harness.Update(InputEvents.ControllerButton(ControllerButton.Button7, InputEdge.Held));
        harness.Update(InputEvents.ControllerButton(ControllerButton.Button7, InputEdge.Released));
        Check.Equal((ushort)BlockId.Air, harness.Product.ProbePlayer.ActiveDebugRoom!.MaterialAt(firstBlock),
            "holding RT with Pickaxe digs first block (#12728)");
        Check.Equal((ushort)BlockId.Air, harness.Product.ProbePlayer.ActiveDebugRoom!.MaterialAt(secondBlock),
            "continuing to hold RT with Pickaxe digs second block swing-by-swing (#12728)");

        // 5b. Quick RT recovery tap buffers cleanly via NotReady (1 follow-up swing, no further repeats)
        //     and bare-handed RT/LT never digs or places terrain (#12728).
        for (int i = 0; i < 60 && harness.Product.ProbeCombat.Swing.Busy; i++) harness.Update();
        int swingsBeforeBuffer = harness.Product.ProbeCombat.Swing.SwingCount;
        harness.Update(InputEvents.ControllerButton(ControllerButton.Button7, InputEdge.Pressed),
            InputEvents.ControllerButton(ControllerButton.Button7, InputEdge.Released));
        Check.Equal(swingsBeforeBuffer + 1, harness.Product.ProbeCombat.Swing.SwingCount, "initial RT tap starts pickaxe swing");
        // Pickaxe swing = 0.28 + 0.14 + 0.36 = 0.78 s (~47 frames at 60 Hz). Step ~36 frames (~0.15 s left in recovery) and tap+release RT.
        for (int i = 0; i < 36; i++) harness.Update();
        Check.That(harness.Product.ProbeCombat.Swing.Busy, "pickaxe is still in recovery with ~0.15 s remaining");
        harness.Update(InputEvents.ControllerButton(ControllerButton.Button7, InputEdge.Pressed));
        harness.Update(InputEvents.ControllerButton(ControllerButton.Button7, InputEdge.Released));
        Check.Equal(swingsBeforeBuffer + 1, harness.Product.ProbeCombat.Swing.SwingCount, "buffered RT tap waits until recovery ends");
        for (int i = 0; i < 70; i++) harness.Update();
        Check.Equal(swingsBeforeBuffer + 2, harness.Product.ProbeCombat.Swing.SwingCount,
            "quick RT tap during pickaxe recovery buffers via NotReady for exactly 1 follow-up swing (#12728)");

        // Unequip pickaxe (bare-handed): RT and LT must NOT dig or place any terrain block!
        TerrainVoxelAddress bareTarget = default;
        TerrainVoxelAddress bareAdjacent = default;
        harness.Call(p =>
        {
            p.ProbeInventory.Unequip(EquipmentSlot.MainHand);
            p.ProbePlayer.MoveWithinSeparateSpace(p.ProbePlayer.ActiveDebugRoom!.ToSession(new Vector3(12f, 2f, 12.8f)));
            p.ProbePlayer.LookTo(0d, 0d);
            TerrainPick pick = p.ProbePlayer.Aim(TerrainConstants.EditReach);
            if (pick.Outcome == TerrainPickOutcome.Picked)
            {
                bareTarget = pick.Target;
                bareAdjacent = pick.Adjacent;
            }
        });
        ushort targetBeforeBare = harness.Product.ProbePlayer.ActiveDebugRoom!.MaterialAt(bareTarget);
        ushort adjacentBeforeBare = harness.Product.ProbePlayer.ActiveDebugRoom!.MaterialAt(bareAdjacent);
        harness.Update(InputEvents.ControllerButton(ControllerButton.Button7, InputEdge.Pressed));
        for (int i = 0; i < 30; i++) harness.Update(InputEvents.ControllerButton(ControllerButton.Button7, InputEdge.Held));
        harness.Update(InputEvents.ControllerButton(ControllerButton.Button7, InputEdge.Released));
        harness.Update(InputEvents.ControllerButton(ControllerButton.Button6, InputEdge.Pressed));
        for (int i = 0; i < 15; i++) harness.Update(InputEvents.ControllerButton(ControllerButton.Button6, InputEdge.Held));
        harness.Update(InputEvents.ControllerButton(ControllerButton.Button6, InputEdge.Released));
        Check.Equal(targetBeforeBare, harness.Product.ProbePlayer.ActiveDebugRoom!.MaterialAt(bareTarget),
            "bare-handed RT never digs terrain (#12728)");
        Check.Equal(adjacentBeforeBare, harness.Product.ProbePlayer.ActiveDebugRoom!.MaterialAt(bareAdjacent),
            "bare-handed LT never places terrain (#12728)");

        // 6. Hotbar LB/RB (Button4/5) + D-pad Up (Button12) use chosen slot + Climb D-pad Left (Button14) + Start Pause (Button9).
        int slotBefore = harness.Product.ProbeInventory.Selected;
        harness.Update(InputEvents.ControllerButton(ControllerButton.Button5, InputEdge.Pressed),
            InputEvents.ControllerButton(ControllerButton.Button5, InputEdge.Released));
        Check.Equal((slotBefore + 1) % InventorySlots.HotbarSlots, harness.Product.ProbeInventory.Selected, "Controller RB steps hotbar forward");
        harness.Update(InputEvents.ControllerButton(ControllerButton.Button4, InputEdge.Pressed),
            InputEvents.ControllerButton(ControllerButton.Button4, InputEdge.Released));
        Check.Equal(slotBefore, harness.Product.ProbeInventory.Selected, "Controller LB steps hotbar back");

        // Select a bandage slot via RB and press D-pad Up (Button12) while hurt to prove hotbar use on controller!
        int bandageSlot = -1;
        harness.Call(p =>
        {
            // Restore full HP first so any earlier melee damage from the Combat Lab gaunt cannot drop HP to 0 (downed).
            p.ProbePlayer.Vitals.Heal(p.ProbePlayer.Vitals.MaximumHealth);
            p.ProbePlayer.Vitals.TakeHit(20, "controller-run");
            if (p.ProbeInventory.Count(ItemCatalog.Bandage) == 0)
                p.ProbeInventory.Grant("bandage", 1);
            bandageSlot = p.ProbeInventory.Held().First(s => s.Item == ItemCatalog.Bandage).Slot;
            if (bandageSlot >= InventorySlots.HotbarSlots)
            {
                p.ProbeInventory.Move(bandageSlot, 2, 1);
                bandageSlot = 2;
            }
        });
        for (int s = 0; s < InventorySlots.HotbarSlots && harness.Product.ProbeInventory.Selected != bandageSlot; s++)
        {
            harness.Update(InputEvents.ControllerButton(ControllerButton.Button5, InputEdge.Pressed),
                InputEvents.ControllerButton(ControllerButton.Button5, InputEdge.Released));
        }
        Check.Equal(bandageSlot, harness.Product.ProbeInventory.Selected, "Controller RB reaches bandage hotbar slot");
        int healthBeforeUse = harness.Product.ProbePlayer.Vitals.State.Health;
        harness.Update(InputEvents.ControllerButton(ControllerButton.Button12, InputEdge.Pressed),
            InputEvents.ControllerButton(ControllerButton.Button12, InputEdge.Released));
        Check.That(harness.Product.ProbePlayer.Vitals.State.Health > healthBeforeUse,
            "Controller D-pad Up (Button12) uses chosen hotbar slot (#12728)");

        harness.Call(p =>
        {
            p.ProbePlayer.EnterDebugRoom(Stage.ClimbHall);
            p.ProbePlayer.LookTo(0d, 0d);
        });
        harness.Update(InputEvents.ControllerAxis(ControllerAxis.Axis1, -1f));
        for (int i = 0; i < 40; i++)
            harness.Update(InputEvents.ControllerAxis(ControllerAxis.Axis1, -1f));
        harness.Update(InputEvents.ControllerAxis(ControllerAxis.Axis1, 0f));
        harness.Update(InputEvents.ControllerButton(ControllerButton.Button14, InputEdge.Pressed),
            InputEvents.ControllerButton(ControllerButton.Button14, InputEdge.Released));
        Check.That(harness.Product.ProbePlayer.ClimbState.Held, "Controller D-pad Left (Button14) grabs climbable wall (#12728)");
        harness.Update(InputEvents.ControllerButton(ControllerButton.Button14, InputEdge.Pressed),
            InputEvents.ControllerButton(ControllerButton.Button14, InputEdge.Released));

        // Start (Button9) pauses and unpauses cleanly.
        harness.Update(InputEvents.ControllerButton(ControllerButton.Button9, InputEdge.Pressed));
        harness.Update(InputEvents.ControllerButton(ControllerButton.Button9, InputEdge.Released));
        Check.That(harness.Product.ProbePaused, "Controller Start (Button9) pauses gameplay");
        harness.Update(InputEvents.ControllerButton(ControllerButton.Button9, InputEdge.Pressed));
        harness.Update(InputEvents.ControllerButton(ControllerButton.Button9, InputEdge.Released));
        Check.That(!harness.Product.ProbePaused, "Controller Start (Button9) resumes gameplay");
    }
}
