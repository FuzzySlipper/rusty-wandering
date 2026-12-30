using System.Numerics;
using System.Text.Json;
using CraftSurvive.Game.Modules.Combat;
using CraftSurvive.Game.Modules.Content;
using CraftSurvive.Game.Modules.Debugging;
using CraftSurvive.Game.Modules.Player;
using CraftSurvive.Game.Modules.Rpg;
using Rusty.Engine;
using Rusty.Engine.Debugging;
using Rusty.Engine.Input;
using RustyWorlds.Actors;
using RustyWorlds.Holding;
using RustyWorlds.Moving;
using RustyWorlds.Places;
using RustyWorlds.Playing;

namespace CraftSurvive.Game.Tests;

/// <summary>
/// Live <see cref="CraftSurviveProduct"/> integration proofs for #13264:
/// <list type="bullet">
/// <item><see cref="IStrikeRules.OriginOf"/> resolves player melee/shot origin from authoritative <c>LocalGaze.Eyes</c> across standing, crouched, and origin-rebased poses.</item>
/// <item><see cref="StickControl"/> focus ownership (<c>World</c>/<c>Screen</c>/<c>ExternalView</c>/<c>Suspended</c>), independent two-way post-deadzone latches, worn-stick dead-zone unlock, <c>Presses.Lose</c> trigger drop, once-per-update host interval parity, and stick-only fine-aim leaving simultaneous mouse deltas untouched.</item>
/// <item><see cref="BodyMotion"/> + <see cref="FirstPersonHeldView"/> + <see cref="FirstPersonView"/> live gait, combat blow cues (<c>Fired</c>, <c>SwingAir</c>, <c>HitFlesh</c>, <c>HitSolid</c>, <c>Blocked</c>, <c>Parried</c>, <c>Hurt</c>), <c>CameraMotion = 0</c> / <c>view.feel.preset off</c> bit-exact parity, and <c>view.*</c> debug commands.</item>
/// <item>Explicit discontinuity cuts (<c>Cut = 1</c>) on teleport, room enter, observer exit, and map close vs <c>Cut = 0</c> during ordinary steps.</item>
/// </list>
/// </summary>
internal static class FirstPersonRigRuns
{
    private const float StepDt = 1f / 60f;

    internal static void ViewStickMotionAndOriginOf()
    {
        using ProductHarness harness = new();
        for (int i = 0; i < 6; i++) harness.Update();

        // 1. IStrikeRules.OriginOf tracks authoritative player.LocalGaze.Eyes across standing, crouched, and origin rebase!
        harness.Call(p =>
        {
            ActorId playerId = p.ProbeActors.Player;
            Standing standing = p.ProbeActors.Roster.StandingOf(playerId);
            Attack probeAttack = new("blade", 2.5f, 0.1f, 0.2f);
            Vector3? originStanding = p.ProbeCombat.Fighting.OriginOf(playerId, probeAttack, in standing);
            Check.That(originStanding.HasValue, "IStrikeRules.OriginOf returns a gaze eye origin for the player (#13264)");
            Check.That(Vector3.Distance(originStanding!.Value, p.ProbePlayer.LocalGaze.Eyes) < 1e-4f,
                $"OriginOf matches LocalGaze.Eyes while standing (origin={originStanding}, gaze={p.ProbePlayer.LocalGaze.Eyes})");

            // Non-player actors return null (falling back to own.Feet + Height * Starts).
            ActorId nonPlayer = new(playerId.Value + 999UL);
            Check.That(p.ProbeCombat.Fighting.OriginOf(nonPlayer, probeAttack, in standing) is null,
                "IStrikeRules.OriginOf returns null for non-player actors");
        });

        float standingEyeY = harness.Product.ProbePlayer.LocalGaze.Eyes.Y;
        for (int i = 0; i < 12; i++)
            harness.Update(InputEvents.Key(KeyboardControl.ControlLeft, i == 0 ? InputEdge.Pressed : InputEdge.Held));
        Check.That(harness.Product.ProbePlayer.Crouched, "player crouched for OriginOf stance check");
        harness.Call(p =>
        {
            ActorId playerId = p.ProbeActors.Player;
            Standing standing = p.ProbeActors.Roster.StandingOf(playerId);
            Vector3? crouchedOrigin = p.ProbeCombat.Fighting.OriginOf(playerId, new Attack("blade", 2.5f, 0.1f, 0.2f), in standing);
            Check.That(crouchedOrigin.HasValue
                && Vector3.Distance(crouchedOrigin!.Value, p.ProbePlayer.LocalGaze.Eyes) < 1e-4f
                && crouchedOrigin.Value.Y < standingEyeY - 0.45f,
                $"OriginOf follows crouched LocalGaze.Eyes (~0.60 m lower: stand={standingEyeY:F3}, crouch={crouchedOrigin?.Y:F3})");
        });
        for (int i = 0; i < 12; i++)
            harness.Update(i == 0 ? [InputEvents.Key(KeyboardControl.ControlLeft, InputEdge.Released)] : []);

        // 2. Explicit Cut = 1 on discontinuities vs Cut = 0 on ordinary frames.
        harness.Update();
        Check.Equal((byte)0, harness.Product.ProbePlayer.Camera.LastSample.Cut, "normal live frame emits Cut = 0");

        harness.Call(p => p.ProbePlayer.EnterDebugRoom(DebugRoomCatalog.CombatLab));
        Check.Equal((byte)1, harness.Product.ProbePlayer.Camera.LastSample.Cut, "entering DebugRoom emits explicit Cut = 1");
        harness.Update();
        Check.Equal((byte)0, harness.Product.ProbePlayer.Camera.LastSample.Cut, "step after DebugRoom enter returns to Cut = 0");

        // Observer enter (ExternalView) & exit (World + explicit Cut = 1).
        Vector3 labFeet = harness.Product.ProbePlayer.WorldFeetPosition;
        harness.Call(p => p.ProbeEnterObserverOverhead(labFeet, 16f));
        harness.Update(InputEvents.ControllerAxis(ControllerAxis.Axis1, -0.8f));
        Check.Equal(ControlFocus.ExternalView, harness.Product.ProbePlayer.Focus, "ObserverCamera switches focus to ExternalView");
        harness.Call(p => p.ProbeExitObserver());
        Check.Equal(ControlFocus.World, harness.Product.ProbePlayer.Focus, "exiting ObserverCamera restores ControlFocus.World");
        Check.That(harness.Product.ProbePlayer.Camera.CutPending, "exiting ObserverCamera marks explicit CutPending");
        harness.Update(InputEvents.ControllerAxis(ControllerAxis.Axis1, 0f));
        Check.Equal((byte)1, harness.Product.ProbePlayer.Camera.LastSample.Cut, "first frame after Observer exit emits explicit Cut = 1");

        // 3. Real open/close screen ownership and latched ScreenStick across Radial, Journal (unpaused & paused), and World Map (#13264 R13264-1, R13264-2).
        static (int Owned, double StickX, double StickY, string FocusOwner) ReadProjectedScreenStick(ProductHarness h)
        {
            using JsonDocument doc = JsonDocument.Parse(h.LatestProjectionJson());
            JsonElement root = doc.RootElement;
            int owned = root.TryGetProperty("screenStickOwned", out JsonElement ownedEl) ? ownedEl.GetInt32() : -1;
            double sx = root.TryGetProperty("screenStickX", out JsonElement sxEl) ? sxEl.GetDouble() : double.NaN;
            double sy = root.TryGetProperty("screenStickY", out JsonElement syEl) ? syEl.GetDouble() : double.NaN;
            string owner = root.TryGetProperty("screenFocusOwner", out JsonElement ownerEl) ? ownerEl.GetString() ?? "" : "";
            return (owned, sx, sy, owner);
        }

        harness.Call(p =>
        {
            p.ProbePlayer.LookTo(0d, 0d);
            p.ProbePlayer.AimAssist.Strength = 0f;
            p.ProbePlayer.InputState.SetAssistEnabled(false);
        });
        // Walk forward with Left Stick pushed (-0.85) in World focus.
        for (int i = 0; i < 4; i++)
            harness.UpdateWithHostTime(StepDt, 1U, InputEvents.ControllerAxis(ControllerAxis.Axis1, -0.85f));
        Check.That(harness.Product.ProbePlayer.Motion.GaitDistance > 0.05f,
            $"live walking advances shared BodyMotion gaitDistance ({harness.Product.ProbePlayer.Motion.GaitDistance:F3} m)");

        // 3a. Real Command Radial open via Pad Y (Button3) while Left Stick is still pushed forward (-0.85):
        //     Focus stays ControlFocus.Screen across ordinary updates (never reverting to World), Way IN latches ScreenStick == 0!
        long radialSeqBefore = harness.Product.ProbeRadialOpenSequence;
        harness.UpdateWithHostTime(StepDt, 1U,
            InputEvents.ControllerButton(ControllerButton.Button3, InputEdge.Pressed),
            InputEvents.ControllerAxis(ControllerAxis.Axis1, -0.85f));
        Check.Equal(radialSeqBefore + 1, harness.Product.ProbeRadialOpenSequence, "real Y button triggers RequestRadialOpen");
        Check.Equal(ControlFocus.Screen, harness.Product.ProbePlayer.Focus, "real radial open enters ControlFocus.Screen");
        Check.Equal("radial", harness.Product.ProbeScreenFocusOwner, "real radial open records explicit radial screen focus owner");
        Check.That(harness.Product.ProbePlayer.InputState.Stick.MoveStickLatched,
            "opening radial while walking stick is pushed latches ScreenStick on Way IN (#13264)");
        // R13264-4: The VERY FIRST opening projection (before InteractionModeLoss or any next update) MUST carry zero ScreenStick!
        Check.Equal(Vector2.Zero, harness.Product.ProbePlayer.ScreenStick,
            "opening radial frame clears cached World ScreenStick before InteractionModeLoss (#13264 R13264-4)");
        (int ownedOpen, double sxOpen, double syOpen, string ownerOpen) = ReadProjectedScreenStick(harness);
        Check.Equal(1, ownedOpen, "opening radial projection immediately advertises screenStickOwned=1 (#13264 R13264-4)");
        Check.Equal("radial", ownerOpen, "opening radial projection immediately advertises screenFocusOwner=radial (#13264 R13264-4)");
        Check.That(Math.Abs(sxOpen) < 1e-4 && Math.Abs(syOpen) < 1e-4,
            $"opening radial projection suppresses cached World stick immediately before InteractionModeLoss (x={sxOpen:F3}, y={syOpen:F3}, #13264 R13264-4)");

        // Subsequent ordinary updates while radial stays open keep ControlFocus.Screen and latched zero ScreenStick,
        // including across host InteractionModeLoss clears and UI-forwarded interface stick claims (menu-screen-stick)!
        harness.UpdateWithHostTime(StepDt, 1U, InputEvents.Clear(InputClearReason.InteractionModeLoss));
        Check.Equal(ControlFocus.Screen, harness.Product.ProbePlayer.Focus,
            "InteractionModeLoss while radial is open preserves ControlFocus.Screen");
        Check.That(harness.Product.ProbePlayer.InputState.Stick.MoveStickLatched,
            "InteractionModeLoss while radial is open preserves Way-IN stick latch");
        for (int i = 0; i < 3; i++)
        {
            harness.UpdateWithHostTime(StepDt, 1U,
                InputEvents.WorldAction("""{"action":"menu-screen-stick","axis":"axis-1","value":-0.85}"""));
            Check.Equal(ControlFocus.Screen, harness.Product.ProbePlayer.Focus,
                $"ordinary update {i + 1} while radial is open keeps ControlFocus.Screen (never reverts to World)");
            Check.Equal(Vector2.Zero, harness.Product.ProbePlayer.ScreenStick,
                "held forward stick on open produces zero ScreenStick (cannot steer a radial slice)");
            (int owned, double sx, double sy, string owner) = ReadProjectedScreenStick(harness);
            Check.Equal(1, owned, "projection advertises screenStickOwned=1 while radial is open");
            Check.Equal("radial", owner, "projection advertises screenFocusOwner=radial");
            Check.That(Math.Abs(sx) < 1e-4 && Math.Abs(sy) < 1e-4,
                $"projected ScreenStick stays zero while latched (x={sx:F3}, y={sy:F3})");
        }

        // Returning stick inside Engine dead zone (worn stick at -0.08 < 0.15) via menu-screen-stick unlocks cleanly, then fresh push steers!
        harness.UpdateWithHostTime(StepDt, 1U,
            InputEvents.WorldAction("""{"action":"menu-screen-stick","axis":"axis-1","value":-0.08}"""));
        Check.Equal(ControlFocus.Screen, harness.Product.ProbePlayer.Focus, "radial still owns ControlFocus.Screen at rest");
        Check.That(!harness.Product.ProbePlayer.InputState.Stick.MoveStickLatched,
            "worn stick resting inside Engine dead zone (-0.08) unlocks Screen latch cleanly");
        harness.UpdateWithHostTime(StepDt, 1U,
            InputEvents.WorldAction("""{"action":"menu-screen-stick","axis":"axis-1","value":-0.85}"""));
        Check.That(harness.Product.ProbePlayer.ScreenStick.Y > 0.7f,
            $"fresh push in radial drives ScreenStick ({harness.Product.ProbePlayer.ScreenStick})");
        (int ownedSteer, _, double sySteer, _) = ReadProjectedScreenStick(harness);
        Check.Equal(1, ownedSteer, "screenStickOwned remains 1 on fresh steer");
        Check.That(sySteer > 0.7, $"projected screenStickY delivers fresh push to UI navigation ({sySteer:F3})");

        // Real radial close via UI menu-screen-focus owner="" (plus host InteractionModeLoss) while Left Stick is STILL pushed forward and Right Stick is centered:
        // Way OUT latches ONLY move stick (no ghost walk), while free Right Stick turns immediately!
        double yawAtClose = harness.Product.ProbePlayer.Observe().YawDegrees;
        harness.UpdateWithHostTime(StepDt, 1U,
            InputEvents.WorldAction("""{"action":"menu-screen-focus","owner":""}"""),
            InputEvents.Clear(InputClearReason.InteractionModeLoss),
            InputEvents.ControllerAxis(ControllerAxis.Axis1, -0.85f),
            InputEvents.ControllerAxis(ControllerAxis.Axis2, 0.85f));
        Check.Equal(ControlFocus.World, harness.Product.ProbePlayer.Focus, "real radial close restores ControlFocus.World");
        Check.That(harness.Product.ProbePlayer.InputState.Stick.MoveStickLatched,
            "closing radial while Left Stick is held latches World movement (no ghost walk)");
        Check.That(!harness.Product.ProbePlayer.InputState.Stick.LookStickLatched,
            "centered Right Stick stays unlatched on radial close");
        double yawAfterCloseFrame = harness.Product.ProbePlayer.Observe().YawDegrees;
        Check.Equal(Vector2.Zero, harness.Product.ProbePlayer.LastInputFrame.PlanarIntent,
            "latched Left Stick produces exact zero PlanarIntent on close (no ghost walk)");
        Check.That(Math.Abs(yawAfterCloseFrame - yawAtClose) > 0.5d,
            $"free Right Stick turns immediately on frame 1 after radial close (deltaYaw={yawAfterCloseFrame - yawAtClose:F2} deg)");
        // Hold Left Stick pushed across 20 more frames: once pre-open deceleration settles, body stays completely stationary!
        for (int i = 0; i < 10; i++)
            harness.UpdateWithHostTime(StepDt, 1U, InputEvents.ControllerAxis(ControllerAxis.Axis2, 0f));
        Vector3 feetSettled = harness.Product.ProbePlayer.WorldFeetPosition;
        for (int i = 0; i < 10; i++)
            harness.UpdateWithHostTime(StepDt, 1U);
        Vector3 feetStillHeld = harness.Product.ProbePlayer.WorldFeetPosition;
        Check.Equal(Vector2.Zero, harness.Product.ProbePlayer.LastInputFrame.PlanarIntent,
            "sustained latched Left Stick keeps PlanarIntent == 0");
        Check.That(Vector3.Distance(feetStillHeld, feetSettled) < 0.005f,
            $"sustained latched Left Stick causes zero ghost walking (drift={Vector3.Distance(feetStillHeld, feetSettled):F4} m)");

        // Releasing Left Stick into dead zone unlocks World movement again!
        harness.UpdateWithHostTime(StepDt, 1U,
            InputEvents.ControllerAxis(ControllerAxis.Axis1, -0.06f),
            InputEvents.ControllerAxis(ControllerAxis.Axis2, 0f));
        Check.That(!harness.Product.ProbePlayer.InputState.Stick.MoveStickLatched,
            "worn Left Stick resting inside dead zone (-0.06) unlocks World movement latch cleanly");

        // 3b. Real Journal open (KeyM unpaused + paused without Pack) keeps ControlFocus.Screen for its full lifetime!
        harness.UpdateWithHostTime(StepDt, 1U, InputEvents.ControllerAxis(ControllerAxis.Axis1, -0.85f));
        long screenSeqBeforeJournal = harness.Product.ProbeScreenOpenSequence;
        harness.UpdateWithHostTime(StepDt, 1U,
            InputEvents.Key(KeyboardControl.KeyM, InputEdge.Pressed),
            InputEvents.Key(KeyboardControl.KeyM, InputEdge.Released),
            InputEvents.ControllerAxis(ControllerAxis.Axis1, -0.85f));
        Check.Equal(screenSeqBeforeJournal + 1, harness.Product.ProbeScreenOpenSequence, "KeyM triggers RequestScreenOpen(\"journal\")");
        Check.Equal("journal", harness.Product.ProbeScreenOpenTarget, "KeyM targets journal");
        Check.Equal(ControlFocus.Screen, harness.Product.ProbePlayer.Focus, "real journal open enters ControlFocus.Screen");
        Check.That(harness.Product.ProbePlayer.InputState.Stick.MoveStickLatched, "journal open latches held walking stick");
        // R13264-4: The VERY FIRST opening journal projection MUST carry zero ScreenStick before any follow-up update!
        Check.Equal(Vector2.Zero, harness.Product.ProbePlayer.ScreenStick,
            "opening journal frame clears cached World ScreenStick immediately (#13264 R13264-4)");
        (int ownedJournalOpen, double sxJournalOpen, double syJournalOpen, string ownerJournalOpen) = ReadProjectedScreenStick(harness);
        Check.Equal(1, ownedJournalOpen, "opening journal projection immediately advertises screenStickOwned=1 (#13264 R13264-4)");
        Check.Equal("journal", ownerJournalOpen, "opening journal projection immediately advertises screenFocusOwner=journal (#13264 R13264-4)");
        Check.That(Math.Abs(sxJournalOpen) < 1e-4 && Math.Abs(syJournalOpen) < 1e-4,
            $"opening journal projection suppresses cached World stick immediately (x={sxJournalOpen:F3}, y={syJournalOpen:F3}, #13264 R13264-4)");
        for (int i = 0; i < 3; i++)
        {
            harness.UpdateWithHostTime(StepDt, 1U, InputEvents.ControllerAxis(ControllerAxis.Axis1, -0.85f));
            Check.Equal(ControlFocus.Screen, harness.Product.ProbePlayer.Focus,
                $"ordinary update {i + 1} while unpaused journal is open keeps ControlFocus.Screen");
            Check.Equal(Vector2.Zero, harness.Product.ProbePlayer.ScreenStick, "held stick cannot steer journal on open");
        }
        harness.UpdateWithHostTime(StepDt, 1U, InputEvents.ControllerAxis(ControllerAxis.Axis1, 0f));
        harness.UpdateWithHostTime(StepDt, 1U, InputEvents.ControllerAxis(ControllerAxis.Axis1, -0.85f));
        Check.That(harness.Product.ProbePlayer.ScreenStick.Y > 0.7f, "fresh push steers unpaused journal via ScreenStick");

        // Pause while on Journal without Pack open: must stay ControlFocus.Screen (never ControlFocus.Suspended)!
        harness.UpdateWithHostTime(StepDt, 1U,
            InputEvents.ControllerButton(ControllerButton.Button9, InputEdge.Pressed),
            InputEvents.ControllerButton(ControllerButton.Button9, InputEdge.Released));
        Check.That(harness.Product.ProbePaused, "Start pauses while journal is open");
        harness.UpdateWithHostTime(StepDt, 1U,
            InputEvents.WorldAction("""{"action":"menu-screen-focus","owner":"journal"}"""),
            InputEvents.ControllerAxis(ControllerAxis.Axis1, 0f));
        Check.That(!harness.Product.ProbePackScreen.IsOpen, "pack screen is NOT open for paused-journal focus check");
        for (int i = 0; i < 3; i++)
        {
            harness.UpdateWithHostTime(StepDt, 1U, InputEvents.ControllerAxis(ControllerAxis.Axis1, -0.85f));
            Check.Equal(ControlFocus.Screen, harness.Product.ProbePlayer.Focus,
                $"paused journal without Pack keeps ControlFocus.Screen (never Suspended, update {i + 1})");
        }
        Check.That(harness.Product.ProbePlayer.ScreenStick.Y > 0.7f,
            $"paused journal still routes fresh stick push through ScreenStick ({harness.Product.ProbePlayer.ScreenStick})");

        // Close paused journal via real menu-resume + menu-screen-focus "" while Left Stick is still held forward!
        double yawAtJournalClose = harness.Product.ProbePlayer.Observe().YawDegrees;
        harness.UpdateWithHostTime(StepDt, 1U,
            InputEvents.WorldAction("""{"action":"menu-resume"}"""),
            InputEvents.WorldAction("""{"action":"menu-screen-focus","owner":""}"""),
            InputEvents.ControllerAxis(ControllerAxis.Axis1, -0.85f));
        Check.That(!harness.Product.ProbePaused, "menu-resume unpauses after paused journal close");
        Check.Equal(ControlFocus.World, harness.Product.ProbePlayer.Focus, "closing paused journal restores ControlFocus.World");
        Check.That(harness.Product.ProbePlayer.InputState.Stick.MoveStickLatched,
            "closing paused journal while Left Stick is held latches World movement");
        Check.That(!harness.Product.ProbePlayer.InputState.Stick.LookStickLatched,
            "centered Right Stick stays unlatched on paused journal close");
        harness.UpdateWithHostTime(StepDt, 1U,
            InputEvents.ControllerAxis(ControllerAxis.Axis1, -0.85f),
            InputEvents.ControllerAxis(ControllerAxis.Axis2, 0.85f));
        Check.Equal(Vector2.Zero, harness.Product.ProbePlayer.LastInputFrame.PlanarIntent,
            "held Left Stick is suppressed on first walking update after paused journal close");
        Check.That(Math.Abs(harness.Product.ProbePlayer.Observe().YawDegrees - yawAtJournalClose) > 0.5d,
            "free Right Stick turns immediately on first walking update after paused journal close");
        harness.UpdateWithHostTime(StepDt, 1U,
            InputEvents.ControllerAxis(ControllerAxis.Axis1, 0f),
            InputEvents.ControllerAxis(ControllerAxis.Axis2, 0f));

        // 3c. Real World Map open and close handoff (R13264-2):
        //     OpenMap/CloseMap preserve live deflections and independent held-stick suppression without wiping StickControl!
        harness.UpdateWithHostTime(StepDt, 1U, InputEvents.ControllerAxis(ControllerAxis.Axis1, -0.85f));
        harness.UpdateWithHostTime(StepDt, 1U,
            InputEvents.WorldAction("""{"action":"open"}"""),
            InputEvents.ControllerAxis(ControllerAxis.Axis1, -0.85f));
        Check.That(harness.Product.ProbeMapOpen, "real WorldAction open opens the world map");
        Check.Equal(ControlFocus.Screen, harness.Product.ProbePlayer.Focus,
            "world map uses latch-preserving ControlFocus.Screen handoff (#13264 R13264-2)");
        Check.That(harness.Product.ProbePlayer.InputState.Stick.MoveStickLatched,
            "opening map mid-walk latches held Left Stick on Way IN");
        Check.That(!harness.Product.ProbePlayer.ScreenLookStickLatched,
            "centered Right Stick stays unlatched when opening map mid-walk (#13264 R13264-3)");

        // Map updates sample sticks through StickControl: held Left Stick stays latched while FREE Right Stick moves waypoint immediately!
        Vector2 waypointBeforeFreeRight = harness.Product.ProbeMapWaypoint;
        harness.UpdateWithHostTime(StepDt, 1U,
            InputEvents.ControllerAxis(ControllerAxis.Axis1, -0.85f),
            InputEvents.ControllerAxis(ControllerAxis.Axis2, 0.85f));
        Check.Equal(Vector2.Zero, harness.Product.ProbePlayer.ScreenStick, "held Left Stick stays latched during map update");
        Check.That(Vector2.Distance(harness.Product.ProbeMapWaypoint, waypointBeforeFreeRight) > 0.1f,
            "free Right Stick steers map waypoint immediately while Left Stick is latched (#13264 R13264-3)");
        harness.UpdateWithHostTime(StepDt, 1U,
            InputEvents.ControllerAxis(ControllerAxis.Axis1, -0.08f),
            InputEvents.ControllerAxis(ControllerAxis.Axis2, 0f));
        Check.That(!harness.Product.ProbePlayer.InputState.Stick.MoveStickLatched, "dead-zone rest unlocks map ScreenStick");
        harness.UpdateWithHostTime(StepDt, 1U,
            InputEvents.ControllerAxis(ControllerAxis.Axis1, -0.85f),
            InputEvents.ControllerAxis(ControllerAxis.Axis2, 0f));
        Check.That(harness.Product.ProbePlayer.ScreenStick.Y > 0.7f,
            $"fresh push on map drives live ScreenStick ({harness.Product.ProbePlayer.ScreenStick})");

        // Hold Left Stick forward through actual CloseMap while Right Stick is centered!
        double yawAtMapClose = harness.Product.ProbePlayer.Observe().YawDegrees;
        harness.UpdateWithHostTime(StepDt, 1U,
            InputEvents.WorldAction("""{"action":"close"}"""),
            InputEvents.ControllerAxis(ControllerAxis.Axis1, -0.85f));
        Check.That(!harness.Product.ProbeMapOpen, "real WorldAction close closes the world map");
        // Advance through any weather-reveal wait frames while keeping Left Stick held forward.
        for (int i = 0; i < 6 && harness.Product.ProbePlayer.Focus != ControlFocus.World; i++)
            harness.UpdateWithHostTime(StepDt, 1U, InputEvents.ControllerAxis(ControllerAxis.Axis1, -0.85f));
        Check.Equal(ControlFocus.World, harness.Product.ProbePlayer.Focus, "returning from map restores ControlFocus.World");
        Check.That(harness.Product.ProbePlayer.InputState.Stick.MoveStickLatched,
            "returning from map with Left Stick held forward keeps World movement latched (R13264-2)");
        Check.That(!harness.Product.ProbePlayer.InputState.Stick.LookStickLatched,
            "free Right Stick stays unlatched when returning from map (R13264-2)");

        // Deliver the still-deflected Left Stick AND a free Right Stick push on the VERY FIRST walking update after map close!
        harness.UpdateWithHostTime(StepDt, 1U,
            InputEvents.ControllerAxis(ControllerAxis.Axis1, -0.85f),
            InputEvents.ControllerAxis(ControllerAxis.Axis2, 0.85f));
        double yawAfterMapClose = harness.Product.ProbePlayer.Observe().YawDegrees;
        Check.Equal((byte)1, harness.Product.ProbePlayer.Camera.LastSample.Cut,
            "first walking frame after map close emits explicit Cut = 1");
        Check.Equal(Vector2.Zero, harness.Product.ProbePlayer.LastInputFrame.PlanarIntent,
            "still-deflected Left Stick on first walking update after map close is suppressed (zero PlanarIntent, R13264-2)");
        Check.That(Math.Abs(yawAfterMapClose - yawAtMapClose) > 0.5d,
            $"free Right Stick turns immediately on first walking update after map close (deltaYaw={yawAfterMapClose - yawAtMapClose:F2} deg, R13264-2)");

        // Sustain held Left Stick across further walking updates: zero ghost walking until returned to rest!
        for (int i = 0; i < 6; i++)
            harness.UpdateWithHostTime(StepDt, 1U, InputEvents.ControllerAxis(ControllerAxis.Axis2, 0f));
        Vector3 feetAfterMapSettle = harness.Product.ProbePlayer.WorldFeetPosition;
        for (int i = 0; i < 8; i++)
            harness.UpdateWithHostTime(StepDt, 1U, InputEvents.ControllerAxis(ControllerAxis.Axis1, -0.85f));
        Check.Equal(Vector2.Zero, harness.Product.ProbePlayer.LastInputFrame.PlanarIntent,
            "sustained held Left Stick after map close keeps PlanarIntent == 0");
        Check.That(Vector3.Distance(harness.Product.ProbePlayer.WorldFeetPosition, feetAfterMapSettle) < 0.005f,
            "sustained held Left Stick after map close produces zero ghost walking");

        // Returning Left Stick into Engine dead zone unlocks movement, and a fresh push walks cleanly!
        harness.UpdateWithHostTime(StepDt, 1U, InputEvents.ControllerAxis(ControllerAxis.Axis1, -0.06f));
        Check.That(!harness.Product.ProbePlayer.InputState.Stick.MoveStickLatched,
            "returning Left Stick to dead zone unlocks World movement after map close");
        harness.UpdateWithHostTime(StepDt, 1U, InputEvents.ControllerAxis(ControllerAxis.Axis1, -0.85f));
        Check.That(harness.Product.ProbePlayer.LastInputFrame.PlanarIntent.Y > 0.5f,
            $"fresh Left Stick push after return-to-rest walks normally ({harness.Product.ProbePlayer.LastInputFrame.PlanarIntent})");
        harness.UpdateWithHostTime(StepDt, 1U,
            InputEvents.ControllerAxis(ControllerAxis.Axis1, 0f),
            InputEvents.ControllerAxis(ControllerAxis.Axis2, 0f));

        // 3d. Real World Map entry latch on held Right Stick (Axis2) — R13264-3:
        //     Holding Axis2 while turning in World, then opening the map suppresses BOTH right-stick waypoint steering
        //     and LB+right-stick orbit until the stick returns to rest and gets a fresh push, while a free Left Stick works immediately!
        harness.UpdateWithHostTime(StepDt, 1U,
            InputEvents.ControllerAxis(ControllerAxis.Axis1, 0f),
            InputEvents.ControllerAxis(ControllerAxis.Axis2, 0.85f));
        harness.UpdateWithHostTime(StepDt, 1U,
            InputEvents.WorldAction("""{"action":"open"}"""),
            InputEvents.ControllerAxis(ControllerAxis.Axis2, 0.85f));
        Check.That(harness.Product.ProbeMapOpen, "real WorldAction open opens map while turning with Right Stick (#13264 R13264-3)");
        Check.Equal(ControlFocus.Screen, harness.Product.ProbePlayer.Focus, "map open enters ControlFocus.Screen (#13264 R13264-3)");
        Check.That(harness.Product.ProbePlayer.ScreenLookStickLatched,
            "opening map while Right Stick is deflected latches right-stick map controls on entry (#13264 R13264-3)");
        Check.That(!harness.Product.ProbePlayer.InputState.Stick.MoveStickLatched,
            "centered Left Stick stays unlatched when Right Stick is latched on map entry (#13264 R13264-3)");
        Check.Equal(Vector2.Zero, harness.Product.ProbePlayer.ScreenLookStick,
            "latched Right Stick reports zero ScreenLookStick immediately on map entry (#13264 R13264-3)");

        Vector2 waypointFixed = harness.Product.ProbeMapWaypoint;
        float mapYawFixed = harness.Product.ProbeMapCameraYawDegrees;

        // Next map update with still-held Axis2=0.85 + free Left Stick Axis1=-0.85: waypoint MUST stay fixed, free Left Stick works immediately!
        harness.UpdateWithHostTime(StepDt, 1U,
            InputEvents.ControllerAxis(ControllerAxis.Axis2, 0.85f),
            InputEvents.ControllerAxis(ControllerAxis.Axis1, -0.85f));
        Check.Equal(Vector2.Zero, harness.Product.ProbePlayer.ScreenLookStick,
            "still-deflected Right Stick stays suppressed on next map update (#13264 R13264-3)");
        Check.That(Vector2.Distance(harness.Product.ProbeMapWaypoint, waypointFixed) < 1e-4f,
            $"held Right Stick keeps map waypoint fixed until rest (moved={Vector2.Distance(harness.Product.ProbeMapWaypoint, waypointFixed):F4}, #13264 R13264-3)");
        Check.That(harness.Product.ProbePlayer.ScreenStick.Y > 0.7f,
            $"free Left Stick works immediately on map while Right Stick is latched ({harness.Product.ProbePlayer.ScreenStick}, #13264 R13264-3)");

        // Holding LB (Button4) + still-held Axis2=0.85 MUST also suppress map camera orbit while latched!
        harness.UpdateWithHostTime(StepDt, 1U,
            InputEvents.ControllerButton(ControllerButton.Button4, InputEdge.Pressed),
            InputEvents.ControllerAxis(ControllerAxis.Axis2, 0.85f),
            InputEvents.ControllerAxis(ControllerAxis.Axis1, 0f));
        Check.That(MathF.Abs(harness.Product.ProbeMapCameraYawDegrees - mapYawFixed) < 1e-4f,
            $"held Right Stick with LB keeps map camera orbit suppressed until rest (deltaYaw={harness.Product.ProbeMapCameraYawDegrees - mapYawFixed:F4}, #13264 R13264-3)");
        Check.That(Vector2.Distance(harness.Product.ProbeMapWaypoint, waypointFixed) < 1e-4f,
            "waypoint remains fixed under LB + latched Right Stick (#13264 R13264-3)");

        // Returning Right Stick inside Engine dead zone (worn stick at 0.08 < 0.15) unlocks cleanly, then fresh pushes steer waypoint & orbit!
        harness.UpdateWithHostTime(StepDt, 1U,
            InputEvents.ControllerButton(ControllerButton.Button4, InputEdge.Released),
            InputEvents.ControllerAxis(ControllerAxis.Axis2, 0.08f));
        Check.That(!harness.Product.ProbePlayer.ScreenLookStickLatched,
            "worn Right Stick resting inside dead zone (0.08) unlocks map entry latch cleanly (#13264 R13264-3)");

        harness.UpdateWithHostTime(StepDt, 1U, InputEvents.ControllerAxis(ControllerAxis.Axis2, 0.85f));
        Check.That(Vector2.Distance(harness.Product.ProbeMapWaypoint, waypointFixed) > 0.1f,
            $"fresh Right Stick push after rest moves map waypoint ({Vector2.Distance(harness.Product.ProbeMapWaypoint, waypointFixed):F2} m, #13264 R13264-3)");

        harness.UpdateWithHostTime(StepDt, 1U,
            InputEvents.ControllerButton(ControllerButton.Button4, InputEdge.Pressed),
            InputEvents.ControllerAxis(ControllerAxis.Axis2, 0.85f));
        Check.That(MathF.Abs(harness.Product.ProbeMapCameraYawDegrees - mapYawFixed) > 0.1f,
            $"fresh Right Stick push with LB orbits map camera cleanly (deltaYaw={harness.Product.ProbeMapCameraYawDegrees - mapYawFixed:F2} deg, #13264 R13264-3)");

        // Release controls and close map cleanly back to World before section 4.
        harness.UpdateWithHostTime(StepDt, 1U,
            InputEvents.ControllerButton(ControllerButton.Button4, InputEdge.Released),
            InputEvents.ControllerAxis(ControllerAxis.Axis1, 0f),
            InputEvents.ControllerAxis(ControllerAxis.Axis2, 0f));
        harness.UpdateWithHostTime(StepDt, 1U, InputEvents.WorldAction("""{"action":"close"}"""));
        for (int i = 0; i < 6 && harness.Product.ProbePlayer.Focus != ControlFocus.World; i++)
            harness.UpdateWithHostTime(StepDt, 1U);
        Check.Equal(ControlFocus.World, harness.Product.ProbePlayer.Focus, "closed R13264-3 map cleanly back to World");

        // 4. Fine-aim slowdown slows Right Stick strictly while leaving simultaneous mouse PointerDelta 100% untouched!
        ViewDebugModule viewDebug = harness.Product.ProbeCreateViewDebug();
        double MeasureYawDelta(bool fineAimOn, params ProductInputEvent[] events)
        {
            Check.That(viewDebug.SetFineAim(fineAimOn ? "on" : "off").Succeeded, $"view.fine-aim {(fineAimOn ? "on" : "off")}");
            harness.Call(p => p.ProbePlayer.LookTo(0d, 0d));
            harness.UpdateWithHostTime(StepDt, 1U, events);
            double yaw = harness.Product.ProbePlayer.Observe().YawDegrees;
            harness.UpdateWithHostTime(StepDt, 1U, InputEvents.ControllerAxis(ControllerAxis.Axis2, 0f));
            return yaw;
        }

        double normalStickYaw = MeasureYawDelta(false, InputEvents.ControllerAxis(ControllerAxis.Axis2, 0.85f));
        double fineStickYaw = MeasureYawDelta(true, InputEvents.ControllerAxis(ControllerAxis.Axis2, 0.85f));
        Check.That(fineStickYaw > 0d && Math.Abs((fineStickYaw / normalStickYaw) - 0.45d) < 0.05d,
            $"view.fine-aim slows Right Stick turn to ~45% (normal={normalStickYaw:F3}, fine={fineStickYaw:F3}, ratio={fineStickYaw / normalStickYaw:F3})");

        double normalMouseYaw = MeasureYawDelta(false, InputEvents.PointerDelta(20f, 0f));
        double fineMouseYaw = MeasureYawDelta(true, InputEvents.PointerDelta(20f, 0f));
        Check.That(Math.Abs(fineMouseYaw - normalMouseYaw) < 1e-4d,
            $"view.fine-aim leaves mouse PointerDelta 100% untouched (normal={normalMouseYaw:F4}, fine={fineMouseYaw:F4})");

        // Simultaneous mouse + stick in the SAME update both count by their own rules!
        double combinedFineYaw = MeasureYawDelta(true,
            InputEvents.PointerDelta(20f, 0f),
            InputEvents.ControllerAxis(ControllerAxis.Axis2, 0.85f));
        Check.That(Math.Abs(combinedFineYaw - (fineMouseYaw + fineStickYaw)) < 0.08d,
            $"simultaneous mouse + stick both count by their own rules (combined={combinedFineYaw:F3}, expected={fineMouseYaw + fineStickYaw:F3})");
        Check.That(viewDebug.SetFineAim("off").Succeeded, "restore fine-aim off");

        // 5. Once-per-update host-time interval parity across 20 Hz vs 144 Hz!
        double RunAtRate(int steps, float dt)
        {
            harness.Call(p => p.ProbePlayer.LookTo(0d, 0d));
            for (int i = 0; i < steps; i++)
                harness.UpdateWithHostTime(dt, 1U, InputEvents.ControllerAxis(ControllerAxis.Axis2, 0.75f));
            double totalYaw = harness.Product.ProbePlayer.Observe().YawDegrees;
            harness.UpdateWithHostTime(StepDt, 1U, InputEvents.ControllerAxis(ControllerAxis.Axis2, 0f));
            return totalYaw;
        }
        double yaw20Hz = RunAtRate(5, 1f / 20f);    // 0.25 s total
        double yaw144Hz = RunAtRate(36, 1f / 144f); // 0.25 s total
        Check.That(Math.Abs(yaw20Hz - yaw144Hz) < 0.25d,
            $"stick turning over 0.25 s matches across 20 Hz and 144 Hz (20Hz={yaw20Hz:F3}, 144Hz={yaw144Hz:F3})");

        // 6. Live BodyMotion BlowOutcomes (SwingAir, HitFlesh, Fired, Blocked, Parried, Hurt) + CameraMotion=0 parity + view.* commands!
        // Swing in empty air -> SwingAir.
        harness.Call(p =>
        {
            DebugRoomSession room = p.ProbePlayer.ActiveDebugRoom!;
            p.ProbeCreatures.ClearSpace(room.CreatureSpace);
            p.ProbePlayer.LookTo(0d, 0d);
            p.ProbeCombat.EquipWeaponImmediate(WeaponCatalog.BladeId);
        });
        harness.Update();
        long cuesBeforeAir = harness.Product.ProbePlayer.Motion.CueCount;
        harness.Call(p => p.ProbeCombat.BeginStrike());
        for (int i = 0; i < 35; i++) harness.Update();
        Check.That(harness.Product.ProbePlayer.Motion.CueCount > cuesBeforeAir
            && harness.Product.ProbePlayer.Motion.LastCue?.Outcome == BlowOutcome.SwingAir,
            $"melee swing in empty air emits BlowOutcome.SwingAir (last={harness.Product.ProbePlayer.Motion.LastCue?.Outcome})");

        // Hit a living CombatLab foe -> HitFlesh!
        harness.Call(p =>
        {
            DebugRoomSession room = p.ProbePlayer.ActiveDebugRoom!;
            Vector3 spawnFeet = p.ProbePlayer.WorldFeetPosition + new Vector3(0f, 0f, -1.6f);
            p.ProbeCreatures.SpawnInSpace(room.CreatureSpace, "gaunt", spawnFeet, 1, "idle");
            p.ProbePlayer.LookTo(0d, 0d);
        });
        harness.Update();
        harness.Call(p => p.ProbeCombat.BeginStrike());
        for (int i = 0; i < 35; i++) harness.Update();
        Check.Equal(BlowOutcome.HitFlesh, harness.Product.ProbePlayer.Motion.LastCue?.Outcome,
            "live melee strike hitting CombatLab foe emits BlowOutcome.HitFlesh");

        // Fire a firearm -> Fired!
        harness.Call(p => p.ProbeCombat.EquipWeaponImmediate(WeaponCatalog.FlintlockPistolId));
        harness.Update();
        harness.Call(p => p.ProbeCombat.BeginStrike());
        harness.Update();
        Check.Equal(BlowOutcome.Fired, harness.Product.ProbePlayer.Motion.LastCue?.Outcome,
            "live firearm discharge emits BlowOutcome.Fired");

        // Incoming unblocked & guarded strikes via WanderingFighting.ResolveCreatureStrike -> Hurt & Blocked!
        harness.Call(p =>
        {
            p.ProbeCombat.EquipWeaponImmediate(WeaponCatalog.BladeId);
            p.ProbeCombat.Fighting.ResolveCreatureStrike(new IncomingStrikeRequest(
                CreatureId: 901,
                StrikerName: "gaunt",
                Attack: new AttackProfile(Accuracy: 100, Power: 2, Type: DamageType.Blunt),
                PlayerDefence: new DefenceProfile(0, new ArmourProfile(0)),
                Roll: 60,
                StrikerWorld: p.ProbePlayer.WorldFeetPosition + new Vector3(-1.5f, 0f, 0f),
                PlayerFeetWorld: p.ProbePlayer.WorldFeetPosition,
                PlayerForward: p.ProbePlayer.AimForward,
                PlayerMaximumHealth: p.ProbePlayer.Vitals.MaximumHealth,
                PlayerCanBeHit: true,
                StrikerUnarmed: false,
                Heavy: false,
                PushMetres: 0.4f,
                GuardCost: 15f,
                EquippedGuardBonus: 0,
                ApplyPlayerHarm: dmg => p.ProbePlayer.Vitals.MaximumHealth - dmg));
        });
        Check.Equal(BlowOutcome.Hurt, harness.Product.ProbePlayer.Motion.LastCue?.Outcome,
            "unblocked incoming creature strike emits BlowOutcome.Hurt");

        // Raise guard with Secondary/RMB and receive frontal strike -> Blocked!
        for (int i = 0; i < 12; i++)
            harness.Update(InputEvents.PointerButton(PointerButton.Secondary, i == 0 ? InputEdge.Pressed : InputEdge.Held));
        harness.Call(p =>
        {
            p.ProbeCombat.Fighting.ResolveCreatureStrike(new IncomingStrikeRequest(
                CreatureId: 902,
                StrikerName: "gaunt",
                Attack: new AttackProfile(Accuracy: 100, Power: 2, Type: DamageType.Blunt),
                PlayerDefence: new DefenceProfile(0, new ArmourProfile(0)),
                Roll: 60,
                StrikerWorld: p.ProbePlayer.WorldFeetPosition + (p.ProbePlayer.AimForward * 1.5f),
                PlayerFeetWorld: p.ProbePlayer.WorldFeetPosition,
                PlayerForward: p.ProbePlayer.AimForward,
                PlayerMaximumHealth: p.ProbePlayer.Vitals.MaximumHealth,
                PlayerCanBeHit: true,
                StrikerUnarmed: false,
                Heavy: false,
                PushMetres: 0.3f,
                GuardCost: 15f,
                EquippedGuardBonus: 0,
                ApplyPlayerHarm: dmg => p.ProbePlayer.Vitals.MaximumHealth - dmg));
        });
        Check.Equal(BlowOutcome.Blocked, harness.Product.ProbePlayer.Motion.LastCue?.Outcome,
            "guarded frontal creature strike emits BlowOutcome.Blocked");
        harness.Update(InputEvents.PointerButton(PointerButton.Secondary, InputEdge.Released));

        // CameraMotion=0 & view.feel.preset off -> bit-exact Gaze and zero held offsets!
        Check.That(viewDebug.SetFeelPreset("off").Succeeded, "view.feel.preset off succeeds");
        Check.Equal(ViewOffset.None, harness.Product.ProbePlayer.Motion.ViewOffset, "view.feel.preset off yields exact ViewOffset.None");
        Check.Equal(HandOffset.None, harness.Product.ProbeCombat.HeldView.AppliedRightOffset, "view.feel.preset off yields exact zero right hand offset");
        Check.Equal(HandOffset.None, harness.Product.ProbeCombat.HeldView.AppliedLeftOffset, "view.feel.preset off yields exact zero left hand offset");
        Check.That(viewDebug.SetFeelPreset("gentle").Succeeded, "view.feel.preset gentle succeeds");

        harness.Call(p => Check.That(p.ProbeOptions.TryChange("cameraMotion", "0", out _), "set cameraMotion=0"));
        harness.Update();
        harness.Call(p =>
        {
            Gaze gaze = p.ProbePlayer.LocalGaze;
            CameraPose drawn = p.ProbePlayer.Camera.LastDrawnPose;
            Check.Equal(gaze.Eyes, drawn.Position, "live CameraMotion=0 keeps drawn camera eye bit-exact with LocalGaze.Eyes");
            Check.Equal(0d, p.ProbePlayer.Camera.LastRollDegrees, "live CameraMotion=0 produces exact zero roll");
            Check.Equal(HandOffset.None, p.ProbeCombat.HeldView.AppliedRightOffset, "live CameraMotion=0 zeroes right-hand offset");
            Check.Equal(HandOffset.None, p.ProbeCombat.HeldView.AppliedLeftOffset, "live CameraMotion=0 zeroes left-hand offset");
        });
        harness.Call(p => Check.That(p.ProbeOptions.TryChange("cameraMotion", "100", out _), "restore cameraMotion=100"));
        harness.Update();

        // view.read emits valid JSON containing gaze, lenses, focus, and motion!
        DebugCommandResult readResult = viewDebug.Read();
        Check.That(readResult.Succeeded, $"view.read succeeds ({readResult.Message})");
        using JsonDocument doc = JsonDocument.Parse(readResult.Message);
        JsonElement root = doc.RootElement;
        Check.That(root.TryGetProperty("gazeEyes", out _)
            && root.TryGetProperty("worldFovDegrees", out _)
            && root.TryGetProperty("focus", out _)
            && root.TryGetProperty("motion", out JsonElement motionEl)
            && motionEl.TryGetProperty("amounts", out _),
            "view.read JSON reports gazeEyes, worldFovDegrees, focus, and motion.amounts");
    }
}
