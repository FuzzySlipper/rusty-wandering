using System.Globalization;
using System.Numerics;
using CraftSurvive.Game.Modules.Debugging;
using CraftSurvive.Game.Modules.Player;
using Rusty.Engine;

namespace CraftSurvive.Game.Tests;

/// <summary>
/// Baseline recordings of Wandering's current movement, look, held/released edges, keyboard/controller
/// independence, focus-loss / camera-handoff clearing, and climb grace window (#12725).
///
/// Explicitly omits all prototype dig/place/brush/line/build-mode controls removed in Step 2 (#12727).
///
/// Known baseline faults intentionally left unasserted here (fixed in Steps 2-4):
/// - Dual Shift/Ctrl release: releasing ShiftLeft while ShiftRight is held drops sprint today (Step 2).
/// - Sub-step jump loss: pressing &amp; releasing Space within a single update loses the jump today (Step 2).
/// - KeyE/KeyF/KeyR/Button12/Button14 drop Held/Released edges today (Step 2).
/// - Climb is on KeyE today; Step 2 moves Use to KeyE and Climb to KeyF (#11308).
/// - Controller right-stick look scales by simulationDeltaSeconds (freezes at 0 when paused); Step 4
///   adopts real frame delta + smooth response curve.
/// </summary>
internal static class InputRuns
{
    private const float StepDt = 1f / 60f;

    /// <summary>Climb key (#11308, #12727: moved from KeyE to KeyF; KeyE is now Use).</summary>
    private const KeyboardControl ClimbKey = KeyboardControl.KeyF;

    internal static void MovementAndEdges(Stage stage)
    {
        Recording rec = new("input-movement-edges", seed: 12725);
        using PlayerInputState input = stage.Call(engine => new PlayerInputState(engine));
        long step = 0;

        void Feed(string label, float dt, params ProductInputEvent[] events)
        {
            PlayerInputFrame frame = input.Consume(events, dt);
            rec.Line(step++, label, null, FormatFrame(frame));
        }

        // 1. Keyboard WASD + opposing cancellation + sprint/crouch/jump/climb one-shot edges.
        Feed("kb-w-press", StepDt, InputEvents.Key(KeyboardControl.KeyW, InputEdge.Pressed));
        Feed("kb-w-hold-d-press", StepDt,
            InputEvents.Key(KeyboardControl.KeyW, InputEdge.Held),
            InputEvents.Key(KeyboardControl.KeyD, InputEdge.Pressed));
        Feed("kb-w-s-cancel", StepDt,
            InputEvents.Key(KeyboardControl.KeyW, InputEdge.Held),
            InputEvents.Key(KeyboardControl.KeyS, InputEdge.Pressed));
        Feed("kb-s-d-release", StepDt,
            InputEvents.Key(KeyboardControl.KeyS, InputEdge.Released),
            InputEvents.Key(KeyboardControl.KeyD, InputEdge.Released));
        Feed("kb-sprint-crouch-jump", StepDt,
            InputEvents.Key(KeyboardControl.ShiftLeft, InputEdge.Pressed),
            InputEvents.Key(KeyboardControl.ControlLeft, InputEdge.Pressed),
            InputEvents.Key(KeyboardControl.Space, InputEdge.Pressed));
        Feed("kb-climb-oneshot", StepDt, InputEvents.Key(ClimbKey, InputEdge.Pressed));
        Feed("kb-climb-next-frame", StepDt);
        Feed("kb-all-release", StepDt,
            InputEvents.Key(KeyboardControl.KeyW, InputEdge.Released),
            InputEvents.Key(KeyboardControl.ShiftLeft, InputEdge.Released),
            InputEvents.Key(KeyboardControl.ControlLeft, InputEdge.Released),
            InputEvents.Key(KeyboardControl.Space, InputEdge.Released),
            InputEvents.Key(ClimbKey, InputEdge.Released));

        // 2. Mouse pointer look accumulation within one update and clearing on the next.
        Feed("mouse-look-accum", StepDt,
            InputEvents.PointerDelta(12.5f, -4.25f),
            InputEvents.PointerDelta(7.5f, 1.25f));
        Feed("mouse-look-cleared", StepDt);

        // 3. Controller left/right stick radial deadzone (<= 0.15 -> 0) and analog remap.
        Feed("pad-deadzone-axis", StepDt,
            InputEvents.ControllerAxis(ControllerAxis.Axis0, PlayerConstants.ControllerStickDeadzone),
            InputEvents.ControllerAxis(ControllerAxis.Axis1, 0f),
            InputEvents.ControllerAxis(ControllerAxis.Axis2, 0.10f),
            InputEvents.ControllerAxis(ControllerAxis.Axis3, 0.10f));
        Feed("pad-analog-move-look", StepDt,
            InputEvents.ControllerAxis(ControllerAxis.Axis0, 0.30f),
            InputEvents.ControllerAxis(ControllerAxis.Axis1, -0.80f),
            InputEvents.ControllerAxis(ControllerAxis.Axis2, 0.50f),
            InputEvents.ControllerAxis(ControllerAxis.Axis3, -0.25f));
        // Zero simulation delta yields zero stick look today (Step 4 unfreezes with host delta + curve).
        Feed("pad-look-zero-dt", 0f);
        Feed("pad-sticks-center", StepDt,
            InputEvents.ControllerAxis(ControllerAxis.Axis0, 0f),
            InputEvents.ControllerAxis(ControllerAxis.Axis1, 0f),
            InputEvents.ControllerAxis(ControllerAxis.Axis2, 0f),
            InputEvents.ControllerAxis(ControllerAxis.Axis3, 0f));

        // 4. Keyboard + controller independence (cb277f8f): releasing one device never drops the other.
        Feed("indep-pad-stick-and-jump", StepDt,
            InputEvents.ControllerAxis(ControllerAxis.Axis1, -0.75f),
            InputEvents.ControllerButton(ControllerButton.Button0, InputEdge.Pressed),
            InputEvents.ControllerButton(ControllerButton.Button1, InputEdge.Pressed),
            InputEvents.ControllerButton(ControllerButton.Button10, InputEdge.Pressed));
        Feed("indep-kb-press-overlap", StepDt,
            InputEvents.Key(KeyboardControl.KeyW, InputEdge.Pressed),
            InputEvents.Key(KeyboardControl.Space, InputEdge.Pressed),
            InputEvents.Key(KeyboardControl.ControlLeft, InputEdge.Pressed),
            InputEvents.Key(KeyboardControl.ShiftLeft, InputEdge.Pressed));
        Feed("indep-kb-release-keeps-pad", StepDt,
            InputEvents.Key(KeyboardControl.KeyW, InputEdge.Released),
            InputEvents.Key(KeyboardControl.Space, InputEdge.Released),
            InputEvents.Key(KeyboardControl.ControlLeft, InputEdge.Released),
            InputEvents.Key(KeyboardControl.ShiftLeft, InputEdge.Released));
        Check.That(input.LastFrame.PlanarIntent.Y > 0.5f && input.LastFrame.JumpHeld && input.LastFrame.CrouchRequested && input.LastFrame.SprintRequested,
            "releasing keyboard keys must not cancel separately held controller inputs (cb277f8f)");

        // Reverse direction: hold keyboard, press & release controller -> keyboard remains active.
        Feed("indep-kb-repress", StepDt,
            InputEvents.Key(KeyboardControl.Space, InputEdge.Pressed),
            InputEvents.Key(KeyboardControl.ShiftLeft, InputEdge.Pressed));
        Feed("indep-pad-release-keeps-kb", StepDt,
            InputEvents.ControllerAxis(ControllerAxis.Axis1, 0f),
            InputEvents.ControllerButton(ControllerButton.Button0, InputEdge.Released),
            InputEvents.ControllerButton(ControllerButton.Button1, InputEdge.Released),
            InputEvents.ControllerButton(ControllerButton.Button10, InputEdge.Released));
        Check.That(input.LastFrame.JumpHeld && input.LastFrame.SprintRequested && !input.LastFrame.CrouchRequested,
            "releasing controller buttons must not cancel separately held keyboard inputs (cb277f8f)");
        Feed("indep-clear-end", StepDt,
            InputEvents.Key(KeyboardControl.Space, InputEdge.Released),
            InputEvents.Key(KeyboardControl.ShiftLeft, InputEdge.Released));

        // 5. Controller one-shot buttons (climb D-pad left, LB/RB hotbar step, D-pad up use) & wheel accumulation (#8605).
        Feed("pad-climb-bumpers-use", StepDt,
            InputEvents.ControllerButton(ControllerButton.Button14, InputEdge.Pressed),
            InputEvents.ControllerButton(ControllerButton.Button5, InputEdge.Pressed),
            InputEvents.ControllerButton(ControllerButton.Button12, InputEdge.Pressed));
        Feed("pad-lb-step", StepDt, InputEvents.ControllerButton(ControllerButton.Button4, InputEdge.Pressed));
        Feed("hotbar-digit-and-wheel-sub1", StepDt,
            InputEvents.Key(KeyboardControl.Digit5, InputEdge.Pressed),
            InputEvents.Wheel(20f));
        Feed("hotbar-wheel-sub2", StepDt, InputEvents.Wheel(20f));
        Feed("hotbar-wheel-cross", StepDt, InputEvents.Wheel(15f)); // 20+20+15=55 -> +1 step, +5 remainder
        Check.Equal(1, input.LastFrame.HotbarSteps, "small touchpad wheel deltas accumulate across frames (#8605)");
        Feed("hotbar-wheel-neg-cross", StepDt, InputEvents.Wheel(-55f)); // 5-55=-50 -> -1 step, 0 remainder
        Check.Equal(-1, input.LastFrame.HotbarSteps, "negative wheel accumulation steps backward (#8605)");

        // Step 4 (#12728) intentional hash update from 198D3A5F7D60D250 -> 2234A57E46CB6A47:
        // pad-analog-move-look now passes right-stick look through Engine RadialDeadzone with the smooth quadratic curve (exponent 2.0).
        rec.End("2234A57E46CB6A47");
    }

    internal static void ClearAndHandoff(Stage stage)
    {
        Recording rec = new("input-clear-and-handoff", seed: 12725);
        long step = 0;

        // Part A: InputEventKind.Clear drops every held state, queued one-shot, and wheel remainder.
        using PlayerInputState input = stage.Call(engine => new PlayerInputState(engine));
        PlayerInputFrame active = input.Consume(
        [
            InputEvents.Key(KeyboardControl.KeyW, InputEdge.Pressed),
            InputEvents.Key(KeyboardControl.ShiftLeft, InputEdge.Pressed),
            InputEvents.Key(KeyboardControl.Space, InputEdge.Pressed),
            InputEvents.Key(KeyboardControl.KeyJ, InputEdge.Pressed),
            InputEvents.Key(KeyboardControl.KeyR, InputEdge.Pressed),
            InputEvents.Key(ClimbKey, InputEdge.Pressed),
            InputEvents.Key(KeyboardControl.Digit3, InputEdge.Pressed),
            InputEvents.PointerButton(PointerButton.Secondary, InputEdge.Pressed),
            InputEvents.ControllerAxis(ControllerAxis.Axis0, 0.7f),
            InputEvents.Wheel(35f),
        ], StepDt);
        rec.Line(step++, "before-clear", null, FormatFrame(active));
        Check.That(active.IsSprinting && active.JumpHeld && active.PrimaryPressed && active.HotbarUseRequested && active.SecondaryHeld,
            "active frame reflects all held and queued inputs before Clear");

        PlayerInputFrame cleared = input.Consume([InputEvents.Clear(InputClearReason.FocusLoss)], StepDt);
        rec.Line(step++, "after-focus-clear", null, FormatFrame(cleared));
        Check.That(cleared.PlanarIntent == Vector2.Zero && !cleared.IsSprinting && !cleared.JumpHeld
            && !cleared.PrimaryPressed && !cleared.HotbarUseRequested && !cleared.SecondaryHeld
            && cleared.HotbarPick == -1 && cleared.HotbarSteps == 0,
            "InputEventKind.Clear drops all held and queued gameplay input");

        // Wheel remainder (35f) must also have been cleared so +20f does NOT cross WheelStep (50f).
        PlayerInputFrame afterWheel = input.Consume([InputEvents.Wheel(20f)], StepDt);
        rec.Line(step++, "wheel-after-clear", null, FormatFrame(afterWheel));
        Check.Equal(0, afterWheel.HotbarSteps, "focus-loss clear discards partial wheel travel");

        // Part B: Real CraftSurviveProduct.Update observer-camera handoff (#11667 R11667-1, R11667-2).
        // Routes live updates through CraftSurviveProduct's `if (observerCamera.Active)` branch without
        // the test calling ClearInput(), verifying that the product itself clears player input, anchors
        // the player body, and routes movement keys to the observer camera.
        using ProductHarness harness = new();
        for (int i = 0; i < 6; i++) harness.Update();

        Vector3 feetBeforeWalk = harness.Product.ProbePlayer.WorldFeetPosition;
        harness.Update(
            InputEvents.Key(KeyboardControl.KeyW, InputEdge.Pressed),
            InputEvents.Key(KeyboardControl.ShiftLeft, InputEdge.Pressed));
        for (int i = 0; i < 6; i++)
        {
            harness.Update(
                InputEvents.Key(KeyboardControl.KeyW, InputEdge.Held),
                InputEvents.Key(KeyboardControl.ShiftLeft, InputEdge.Held));
        }
        // Final on-foot frame carries movement + sprint + one-shot actions so LastFrame is non-neutral.
        harness.Update(
            InputEvents.Key(KeyboardControl.KeyW, InputEdge.Held),
            InputEvents.Key(KeyboardControl.ShiftLeft, InputEdge.Held),
            InputEvents.Key(KeyboardControl.KeyJ, InputEdge.Pressed),
            InputEvents.Key(KeyboardControl.KeyR, InputEdge.Pressed),
            InputEvents.Key(KeyboardControl.Digit4, InputEdge.Pressed));

        Vector3 feetAtHandoff = harness.Product.ProbePlayer.WorldFeetPosition;
        rec.Line(step++, "live-before-handoff", null,
            $"moved={feetAtHandoff.Z < feetBeforeWalk.Z - 0.1f} sprint={harness.Product.ProbePlayer.Sprinting} "
            + $"attack={harness.Product.ProbePlayer.AttackRequested} hotbar={harness.Product.ProbePlayer.HotbarRequests.Pick}/{harness.Product.ProbePlayer.HotbarRequests.Use}");
        Check.That(feetAtHandoff.Z < feetBeforeWalk.Z - 0.1f && harness.Product.ProbePlayer.Sprinting,
            "player walks and sprints through CraftSurviveProduct.Update before observer handoff");

        // Activate ObserverCamera and feed movement + sprint + attack + hotbar input through CraftSurviveProduct.Update.
        harness.Call(p => p.ProbeEnterObserverOverhead(feetAtHandoff, 20f));
        Vector3 obsStart = harness.Product.ProbeObserverCamera.FocusWorldPos;
        for (int anchored = 0; anchored < 5; anchored++)
        {
            InputEdge edge = anchored == 0 ? InputEdge.Pressed : InputEdge.Held;
            harness.Update(
                InputEvents.Key(KeyboardControl.KeyW, edge),
                InputEvents.Key(KeyboardControl.ShiftLeft, edge),
                InputEvents.Key(KeyboardControl.KeyJ, InputEdge.Pressed),
                InputEvents.Key(KeyboardControl.KeyR, InputEdge.Pressed),
                InputEvents.Key(KeyboardControl.Digit5, InputEdge.Pressed));

            Vector3 feetNow = harness.Product.ProbePlayer.WorldFeetPosition;
            (int pick, int steps, bool use) = harness.Product.ProbePlayer.HotbarRequests;
            bool playerStill = Vector3.Distance(feetNow, feetAtHandoff) < 1e-4f;
            rec.Line(step++, $"observer-routed-{anchored}", null,
                $"still={playerStill} sprint={harness.Product.ProbePlayer.Sprinting} attack={harness.Product.ProbePlayer.AttackRequested} "
                + $"primary={harness.Product.ProbePlayer.PrimaryClickRequested} secondary={harness.Product.ProbePlayer.SecondaryHeld} "
                + $"hotbar={pick}/{steps}/{use} obsMoved={Vector3.Distance(harness.Product.ProbeObserverCamera.FocusWorldPos, obsStart) > 0.05f}");
            Check.That(playerStill, $"observer frame {anchored}: player body remains anchored (#11667)");
            Check.That(!harness.Product.ProbePlayer.Sprinting && !harness.Product.ProbePlayer.AttackRequested
                && !harness.Product.ProbePlayer.PrimaryClickRequested && !harness.Product.ProbePlayer.SecondaryHeld
                && pick == -1 && steps == 0 && !use,
                $"observer frame {anchored}: CraftSurviveProduct.Update clears player input while ObserverCamera is active (#11667)");
        }

        Vector3 obsEnd = harness.Product.ProbeObserverCamera.FocusWorldPos;
        Check.That(Vector3.Distance(obsEnd, obsStart) > 0.1f,
            "CraftSurviveProduct.Update routes movement input to active ObserverCamera (#11667)");

        // Exit ObserverCamera -> gameplay resumes and player walks backward into the open hall again.
        harness.Call(p => p.ProbeExitObserver());
        harness.Update(InputEvents.Key(KeyboardControl.KeyS, InputEdge.Pressed));
        for (int i = 0; i < 6; i++) harness.Update(InputEvents.Key(KeyboardControl.KeyS, InputEdge.Held));
        Vector3 feetAfterExit = harness.Product.ProbePlayer.WorldFeetPosition;
        rec.Line(step++, "resumed-after-observer", null,
            $"obsActive={harness.Product.ProbeObserverCamera.Active} resumedWalk={feetAfterExit.Z > feetAtHandoff.Z + 0.1f}");
        Check.That(!harness.Product.ProbeObserverCamera.Active && feetAfterExit.Z > feetAtHandoff.Z + 0.1f,
            "exiting ObserverCamera returns movement control to the player");

        // Step 2 (#12727): updated from EA6F08B8E1930D39 -> 319B25F5E61C0C3F because KeyJ and Primary
        // unified into WanderingControls.Primary (so line 0 logs atk=1 lmb=1 instead of atk=1 lmb=0).
        rec.End("319B25F5E61C0C3F");
    }

    internal static void ClimbGrace(Stage stage)
    {
        Recording rec = new("input-climb-grace", seed: 12725);
        using ActionSession session = new(stage);
        stage.Call(_ =>
        {
            session.Player.EnterDebugRoom(Stage.ClimbHall);
            session.Player.LookTo(0d, 0d); // Facing -Z straight toward the stone wall at z = 14 (face z = 15.0)
        });

        // Settle onto the floor at spawn (16, 2, 16.5) — 1.5 m from the wall face (outside HoldReach 0.8 m).
        for (int i = 0; i < 10; i++) session.StepPlay();
        Vector3 startFeet = session.Player.WorldFeetPosition;
        rec.Line(session.Step, "settled", (startFeet.X, startFeet.Y, startFeet.Z), $"held={session.Player.ClimbState.Held} grounded={session.Player.Grounded}");

        // Case 1 (#9143): Press climb BEFORE reaching the wall, then walk forward within the 0.5 s grace window.
        session.StepPlay(InputEvents.Key(ClimbKey, InputEdge.Pressed), InputEvents.Key(KeyboardControl.KeyW, InputEdge.Pressed));
        bool caughtWithinGrace = false;
        for (int i = 0; i < 45; i++)
        {
            if (i == 0)
                session.StepPlay(InputEvents.Key(ClimbKey, InputEdge.Released), InputEvents.Key(KeyboardControl.KeyW, InputEdge.Held));
            else
                session.StepPlay(InputEvents.Key(KeyboardControl.KeyW, InputEdge.Held));
            if (session.Player.ClimbState.Held && !caughtWithinGrace)
            {
                caughtWithinGrace = true;
                Vector3 at = session.Player.WorldFeetPosition;
                rec.Line(session.Step, "grace-caught", (at.X, at.Y, at.Z), "held=True");
            }
        }
        Vector3 climbedFeet = session.Player.WorldFeetPosition;
        rec.Line(session.Step, "after-climb", (climbedFeet.X, climbedFeet.Y, climbedFeet.Z),
            $"held={session.Player.ClimbState.Held} rise={Recording.Metres(climbedFeet.Y - startFeet.Y)}");
        Check.That(caughtWithinGrace && session.Player.ClimbState.Held && climbedFeet.Y > startFeet.Y + 0.5f,
            "climb grace window (#9143) catches the wall and climbs upward when walking into it within 0.5 s");

        // Case 2: Pressing climb again while holding lets go.
        session.StepPlay(InputEvents.Key(KeyboardControl.KeyW, InputEdge.Released), InputEvents.Key(ClimbKey, InputEdge.Pressed));
        session.StepPlay(InputEvents.Key(ClimbKey, InputEdge.Released));
        for (int i = 0; i < 29; i++) session.StepPlay();
        Vector3 afterDrop = session.Player.WorldFeetPosition;
        rec.Line(session.Step, "after-letgo", (afterDrop.X, afterDrop.Y, afterDrop.Z),
            $"held={session.Player.ClimbState.Held} grounded={session.Player.Grounded}");
        Check.That(!session.Player.ClimbState.Held && session.Player.Grounded,
            "pressing climb again releases the wall and drops back to the floor");

        // Case 3 (#9143): Press climb far from wall, wait 0.60 s (> 0.5 s grace), then walk into wall -> does NOT catch.
        stage.Call(_ =>
        {
            session.Player.ResetDebugRoom();
            session.Player.LookTo(0d, 0d);
        });
        for (int i = 0; i < 10; i++) session.StepPlay();
        session.StepPlay(InputEvents.Key(ClimbKey, InputEdge.Pressed));
        for (int i = 0; i < 36; i++) session.StepPlay(); // 36 / 60 = 0.60 s > TakeHoldWindowSeconds (0.5 s)
        bool caughtAfterExpiry = false;
        session.StepPlay(InputEvents.Key(KeyboardControl.KeyW, InputEdge.Pressed));
        for (int i = 0; i < 30; i++)
        {
            session.StepPlay(InputEvents.Key(KeyboardControl.KeyW, InputEdge.Held));
            if (session.Player.ClimbState.Held) caughtAfterExpiry = true;
        }
        Vector3 expiredFeet = session.Player.WorldFeetPosition;
        rec.Line(session.Step, "grace-expired", (expiredFeet.X, expiredFeet.Y, expiredFeet.Z),
            $"held={session.Player.ClimbState.Held} caught={caughtAfterExpiry}");
        Check.That(!caughtAfterExpiry && !session.Player.ClimbState.Held,
            "climb request does not attach after the 0.5 s grace window expires (#9143)");

        // #12978 (Engine 0.1.0-dev.71dfdee69b52 / rusty-engine #12796 #12812): 805A5ACE461FEA13 -> 260AC0D6B2441CE8
        // (characters stand cleanly beside the climb wall instead of sinking in by up to 7 cm).
        rec.End("260AC0D6B2441CE8");
    }

    private static string FormatFrame(PlayerInputFrame f) => string.Create(CultureInfo.InvariantCulture,
        $"move=({UiValueJson.FormatNum(f.PlanarIntent.X)},{UiValueJson.FormatNum(f.PlanarIntent.Y)}) "
        + $"look=({UiValueJson.FormatNum(f.LookDelta.X)},{UiValueJson.FormatNum(f.LookDelta.Y)}) "
        + $"jump={B(f.JumpHeld)} crouch={B(f.CrouchRequested)} sprint={B(f.SprintRequested)} sprinting={B(f.IsSprinting)} "
        + $"climb={B(f.ClimbRequested)} atk={B(f.PrimaryPressed)} lmb={B(f.PrimaryPressed)} rmb={B(f.SecondaryHeld)} "
        + $"ready={B(f.ReadyWeaponToggleRequested)} use={B(f.HotbarUseRequested)} pick={f.HotbarPick} steps={f.HotbarSteps}");

    private static char B(bool v) => v ? '1' : '0';
}
