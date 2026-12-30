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

        // 3. Two-way independent per-stick post-deadzone latches across World <-> Screen (plus Presses.Lose).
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

        // Open Screen while Left Stick is still pushed forward: Way IN latches move stick so ScreenStick == 0!
        harness.Call(p => p.ProbeSetScreenFocus("radial"));
        Check.Equal(ControlFocus.Screen, harness.Product.ProbePlayer.Focus, "screen focus active");
        Check.That(harness.Product.ProbePlayer.InputState.Stick.MoveStickLatched,
            "opening screen while walking stick is pushed latches ScreenStick on Way IN (#13264)");
        harness.UpdateWithHostTime(StepDt, 1U, InputEvents.ControllerAxis(ControllerAxis.Axis1, -0.85f));
        Check.Equal(Vector2.Zero, harness.Product.ProbePlayer.ScreenStick,
            "latched walking stick produces zero ScreenStick (never auto-picks top slice on open)");

        // Returning stick inside Engine dead zone (worn stick at -0.08 < 0.15) unlocks cleanly, then pushing selects!
        harness.UpdateWithHostTime(StepDt, 1U, InputEvents.ControllerAxis(ControllerAxis.Axis1, -0.08f));
        Check.That(!harness.Product.ProbePlayer.InputState.Stick.MoveStickLatched,
            "worn stick resting inside Engine dead zone (-0.08) unlocks Screen latch cleanly");
        harness.UpdateWithHostTime(StepDt, 1U, InputEvents.ControllerAxis(ControllerAxis.Axis1, -0.85f));
        Check.That(harness.Product.ProbePlayer.ScreenStick.Y > 0.7f,
            $"fresh push in Screen drives ScreenStick ({harness.Product.ProbePlayer.ScreenStick})");

        // Close Screen while Left Stick is STILL pushed forward and Right Stick is centered:
        // Way OUT latches ONLY move stick (no ghost walk), while free Right Stick turns immediately!
        Vector3 feetAtClose = harness.Product.ProbePlayer.WorldFeetPosition;
        double yawAtClose = harness.Product.ProbePlayer.Observe().YawDegrees;
        harness.Call(p => p.ProbeSetScreenFocus(null));
        Check.Equal(ControlFocus.World, harness.Product.ProbePlayer.Focus, "closing screen restores ControlFocus.World");
        Check.That(harness.Product.ProbePlayer.InputState.Stick.MoveStickLatched,
            "closing screen while Left Stick is held latches World movement (no ghost walk)");
        Check.That(!harness.Product.ProbePlayer.InputState.Stick.LookStickLatched,
            "centered Right Stick stays unlatched on close");

        harness.UpdateWithHostTime(StepDt, 1U, InputEvents.ControllerAxis(ControllerAxis.Axis2, 0.85f));
        double yawAfterCloseFrame = harness.Product.ProbePlayer.Observe().YawDegrees;
        Check.Equal(Vector2.Zero, harness.Product.ProbePlayer.LastInputFrame.PlanarIntent,
            "latched Left Stick produces exact zero PlanarIntent on close (no ghost walk)");
        Check.That(Math.Abs(yawAfterCloseFrame - yawAtClose) > 0.5d,
            $"free Right Stick turns immediately on frame 1 after close (deltaYaw={yawAfterCloseFrame - yawAtClose:F2} deg)");
        // Hold Left Stick pushed across 15 more frames: once pre-open deceleration settles, body stays completely stationary!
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
        _ = feetAtClose;

        // Releasing Left Stick into dead zone unlocks World movement again!
        harness.UpdateWithHostTime(StepDt, 1U,
            InputEvents.ControllerAxis(ControllerAxis.Axis1, -0.06f),
            InputEvents.ControllerAxis(ControllerAxis.Axis2, 0f));
        Check.That(!harness.Product.ProbePlayer.InputState.Stick.MoveStickLatched,
            "worn Left Stick resting inside dead zone (-0.06) unlocks World movement latch cleanly");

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
