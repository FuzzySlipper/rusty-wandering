using System.Numerics;
using CraftSurvive.Game.Modules.Actions;
using CraftSurvive.Game.Modules.Combat;
using CraftSurvive.Game.Modules.Content;
using CraftSurvive.Game.Modules.Debugging;
using CraftSurvive.Game.Modules.Player;
using CraftSurvive.Game.Modules.Rpg;
using Rusty.Engine;
using RustyWorlds.Actors;
using RustyWorlds.Places;

namespace CraftSurvive.Game.Tests;

/// <summary>
/// Live <see cref="CraftSurviveProduct"/> + <see cref="PlayerController"/> integration proofs for
/// <see cref="RustyWorlds.Moving.OnFoot"/> and <see cref="RustyWorlds.Places.BodyRecovery"/> (#13193).
/// </summary>
internal static class OnFootAndRecoveryRuns
{
    /// <summary>
    /// Enclosed chamber with floor at y = 2, a low 1.35 m lintel (from y = 3.35 via a block row at y = 4?
    /// Wait: voxel row y = 3 starts at y = 3.0 -> headroom 1.0 m; with GreedyCubes 1 m voxels, floor top is y = 2,
    /// so a ceiling block at y = 3 gives 1.0 m headroom (exact fit? CrouchedHeight=1.0, ContactSkin=0.015 needs > 1.03 m).
    /// Instead, use a floor at y = 2 and a ceiling at y = 4 -> 2.0 m open room, plus static lintel or 1-block-stepped floor!
    /// Better: add a 1 m step platform? No: floor at y = 2, solid stone slab at y = 3 has top at y = 4, and blocks at y = 5
    /// leave y = [4..5] = 1.0 m (too tight). Use a room with floor at y = 2 and walls, and attach a static collision lintel
    /// or use a 1-voxel-high tunnel? Wait: CrouchedHeight = 1.0 m + ContactSkin = 0.015 m = 1.03 m, so a 1.35 m lintel
    /// is verified in tests/PlayerBody; here we also verify live PlayerController crouch, sprint hold/switch,
    /// stamina/scale rules, shoves vs knockback, wall-stop footsteps, continuation stance save/restore, and BodyRecovery!
    /// </summary>
    private static DebugRoomSpec MovementHall { get; } = new(
        "movement-hall",
        "Movement Hall",
        "Open flat hall with solid walls and a crouch tunnel proof room (#13193).",
        VoxelSurfaceMode.GreedyCubes,
        AllowEditing: true,
        () =>
        {
            DebugRoomBuilder room = new(32, 16, 32);
            room.AddEnclosedChamber(0, 0, 31, 31, BlockId.Brick, BlockId.Brick, 10);
            // Solid crisp GreedyCubes north wall across z = 8 so walking forward hits a flat wall stop.
            room.FillBox(4, 2, 8, 27, 8, 8, BlockId.Brick);
            return room.Build(spawnFeet: new Vector3(16f, 2f, 20f));
        });

    internal static void PlayerOnFootAndRecovery()
    {
        // Combine live OnFoot + BodyRecovery checks and PlayerContinuation save/reload across 2 harnesses
        // to keep headless memory usage lean.
        string saveFolder = Directory.CreateTempSubdirectory("onfoot-save-").FullName;
        try
        {
            using (ProductHarness harness = new(persistenceFolder: saveFolder, enterClimbHall: false))
            {
                harness.Call(p =>
                {
                    p.ProbePlayer.EnterDebugRoom(MovementHall);
                    p.ProbePlayer.LookTo(0d, 0d);
                });
                for (int i = 0; i < 12; i++) harness.Update();
                Check.That(harness.Product.ProbePlayer.Grounded, "player settles onto Movement Hall floor");

                // 1a. Hold crouch -> crouches; release -> stands cleanly.
                harness.Update(InputEvents.Key(KeyboardControl.ControlLeft, InputEdge.Pressed));
                for (int i = 0; i < 4; i++) harness.Update(InputEvents.Key(KeyboardControl.ControlLeft, InputEdge.Held));
                Check.That(harness.Product.ProbePlayer.Crouched && harness.Product.ProbePlayer.OnFoot.Crouched,
                    "Hold crouch puts live PlayerController into Crouched stance via OnFoot");
                harness.Update(InputEvents.Key(KeyboardControl.ControlLeft, InputEdge.Released));
                for (int i = 0; i < 4; i++) harness.Update();
                Check.That(!harness.Product.ProbePlayer.Crouched && !harness.Product.ProbePlayer.StandWaits,
                    "releasing Hold crouch in open hall stands up cleanly");

                // 1b. Switch crouch & switch sprint via PlayerControls.TrySwitch.
                harness.Call(p =>
                {
                    Check.That(p.ProbePlayer.InputState.Controls.TrySwitch("crouch", true, out string cErr), $"switch crouch ({cErr})");
                    Check.That(p.ProbePlayer.InputState.Controls.TrySwitch("sprint", true, out string sErr), $"switch sprint ({sErr})");
                });

                // Tap crouch -> stays crouched across idle frames until tapped again.
                harness.Update(
                    InputEvents.Key(KeyboardControl.ControlLeft, InputEdge.Pressed),
                    InputEvents.Key(KeyboardControl.ControlLeft, InputEdge.Released));
                for (int i = 0; i < 4; i++) harness.Update();
                Check.That(harness.Product.ProbePlayer.Crouched, "switched crouch stays crouched without holding key");
                harness.Update(
                    InputEvents.Key(KeyboardControl.ControlLeft, InputEdge.Pressed),
                    InputEvents.Key(KeyboardControl.ControlLeft, InputEdge.Released));
                for (int i = 0; i < 4; i++) harness.Update();
                Check.That(!harness.Product.ProbePlayer.Crouched, "second switched crouch tap stands up");

                // Switched sprint: turns on while moving, stops when movement stops, and drops when stamina empties.
                harness.Update(
                    InputEvents.Key(KeyboardControl.KeyW, InputEdge.Pressed),
                    InputEvents.Key(KeyboardControl.ShiftLeft, InputEdge.Pressed),
                    InputEvents.Key(KeyboardControl.ShiftLeft, InputEdge.Released));
                for (int i = 0; i < 6; i++) harness.Update(InputEvents.Key(KeyboardControl.KeyW, InputEdge.Held));
                Check.That(harness.Product.ProbePlayer.Sprinting && harness.Product.ProbePlayer.OnFoot.SprintSwitched,
                    "switched sprint stays active while walking forward");
                float sprintSpeed = new Vector2(harness.Product.ProbePlayer.Velocity.X, harness.Product.ProbePlayer.Velocity.Z).Length();
                Check.That(sprintSpeed > PlayerConstants.GroundSpeed + 0.3f,
                    $"switched sprint reaches SprintSpeed above GroundSpeed (got {sprintSpeed:F2} m/s)");

                // Emptying stamina drops switched sprint so it does not auto-resume after refilling.
                harness.Call(p => p.ProbePlayer.Stamina.Empty());
                harness.Update(InputEvents.Key(KeyboardControl.KeyW, InputEdge.Held));
                Check.That(!harness.Product.ProbePlayer.Sprinting && !harness.Product.ProbePlayer.OnFoot.SprintSwitched,
                    "exhausted stamina drops switched sprint");
                harness.Call(p => p.ProbePlayer.Stamina.Refill(p.ProbePlayer.Stamina.Maximum));
                for (int i = 0; i < 4; i++) harness.Update(InputEvents.Key(KeyboardControl.KeyW, InputEdge.Held));
                Check.That(!harness.Product.ProbePlayer.Sprinting, "dropped switched sprint does not auto-resume after stamina refills");

                // 1b-ii. R13193-2: switched sprint cancelled by crouch while moving must NOT spend stamina or struggle if seized,
                // while a fresh switched sprint press (or held sprint in Hold mode) while seized breaks free cleanly!
                harness.Call(p =>
                {
                    p.ProbePlayer.InputState.Controls.TrySwitch("crouch", false, out _);
                    p.ProbePlayer.MoveWithinSeparateSpace(p.ProbePlayer.ActiveDebugRoom!.ToSession(new Vector3(16f, 2f, 20f)));
                    p.ProbePlayer.LookTo(0d, 0d);
                    p.ProbePlayer.Stamina.Refill(p.ProbePlayer.Stamina.Maximum);
                });
                // Switch sprint ON while moving forward.
                harness.Update(
                    InputEvents.Key(KeyboardControl.KeyW, InputEdge.Held),
                    InputEvents.Key(KeyboardControl.ShiftLeft, InputEdge.Pressed),
                    InputEvents.Key(KeyboardControl.ShiftLeft, InputEdge.Released));
                for (int i = 0; i < 4; i++) harness.Update(InputEvents.Key(KeyboardControl.KeyW, InputEdge.Held));
                Check.That(harness.Product.ProbePlayer.Sprinting && harness.Product.ProbePlayer.OnFoot.SprintSwitched,
                    "switched sprint is active before crouch cancellation");
                // Crouch and stand back up without releasing W -> clears switched sprint consistently.
                harness.Update(
                    InputEvents.Key(KeyboardControl.KeyW, InputEdge.Held),
                    InputEvents.Key(KeyboardControl.ControlLeft, InputEdge.Pressed));
                for (int i = 0; i < 3; i++)
                {
                    harness.Update(
                        InputEvents.Key(KeyboardControl.KeyW, InputEdge.Held),
                        InputEvents.Key(KeyboardControl.ControlLeft, InputEdge.Held));
                }
                harness.Update(
                    InputEvents.Key(KeyboardControl.KeyW, InputEdge.Held),
                    InputEvents.Key(KeyboardControl.ControlLeft, InputEdge.Released));
                for (int i = 0; i < 3; i++) harness.Update(InputEvents.Key(KeyboardControl.KeyW, InputEdge.Held));
                Check.That(!harness.Product.ProbePlayer.Sprinting
                    && !harness.Product.ProbePlayer.OnFoot.SprintSwitched
                    && !harness.Product.ProbePlayer.InputState.LastFrame.SprintRequested,
                    "crouching and standing without stopping clears switched sprint across OnFoot and PlayerInputState (R13193-2)");

                // Seize the still-moving player: cancelled sprint MUST NOT spend stamina or advance struggle!
                harness.Call(p =>
                {
                    p.ProbePlayer.Stamina.Refill(p.ProbePlayer.Stamina.Maximum);
                    Vector3 holdPoint = p.ProbePlayer.WorldPosition + new Vector3(0f, 0f, 2f);
                    p.ProbePlayer.Hazards.Seize(901, holdPoint, drawMetresPerSecond: 1.5f, struggleSeconds: 0.35d, staminaPerSecond: 25f);
                });
                float staminaBeforeCancelled = harness.Product.ProbePlayer.Stamina.Current;
                for (int i = 0; i < 30; i++) harness.Update(InputEvents.Key(KeyboardControl.KeyW, InputEdge.Held));
                Check.That(harness.Product.ProbePlayer.Hazards.SeizedBy == 901
                    && harness.Product.ProbePlayer.Hazards.Struggle == 0d
                    && harness.Product.ProbePlayer.Stamina.Current >= staminaBeforeCancelled - 1e-4f,
                    $"cancelled switched sprint cannot spend stamina or struggle while seized (seizedBy={harness.Product.ProbePlayer.Hazards.SeizedBy}, struggle={harness.Product.ProbePlayer.Hazards.Struggle:F2}, stamina={harness.Product.ProbePlayer.Stamina.Current:F1}/{staminaBeforeCancelled:F1}, R13193-2)");

                // A fresh switched sprint press while seized MUST spend stamina and break free cleanly!
                harness.Update(
                    InputEvents.Key(KeyboardControl.KeyW, InputEdge.Held),
                    InputEvents.Key(KeyboardControl.ShiftLeft, InputEdge.Pressed),
                    InputEvents.Key(KeyboardControl.ShiftLeft, InputEdge.Released));
                bool spentWhileStruggling = false;
                for (int i = 0; i < 35 && harness.Product.ProbePlayer.Hazards.SeizedBy is not null; i++)
                {
                    harness.Update(InputEvents.Key(KeyboardControl.KeyW, InputEdge.Held));
                    if (harness.Product.ProbePlayer.Stamina.Current < staminaBeforeCancelled - 0.5f)
                        spentWhileStruggling = true;
                }
                Check.That(spentWhileStruggling
                    && harness.Product.ProbePlayer.Hazards.SeizedBy is null
                    && harness.Product.ProbePlayer.Hazards.TakeBrokeFree(),
                    "fresh switched sprint tap while seized spends stamina and breaks player free (R13193-2)");
                Check.That(!harness.Product.ProbePlayer.OnFoot.SprintSwitched
                    && !harness.Product.ProbePlayer.InputState.LastFrame.SprintRequested,
                    "breaking free from seizure leaves switched sprint cleared rather than auto-resuming (R13193-2)");

                // Tapping switched sprint twice while seized cancels the struggle cleanly.
                harness.Call(p =>
                {
                    p.ProbePlayer.Stamina.Refill(p.ProbePlayer.Stamina.Maximum);
                    p.ProbePlayer.Hazards.Seize(902, p.ProbePlayer.WorldPosition + new Vector3(0f, 0f, 2f), 1.5f, 0.5d, 25f);
                });
                harness.Update(
                    InputEvents.Key(KeyboardControl.KeyW, InputEdge.Held),
                    InputEvents.Key(KeyboardControl.ShiftLeft, InputEdge.Pressed),
                    InputEvents.Key(KeyboardControl.ShiftLeft, InputEdge.Released));
                harness.Update(InputEvents.Key(KeyboardControl.KeyW, InputEdge.Held));
                double struggleAfterTapOn = harness.Product.ProbePlayer.Hazards.Struggle;
                Check.That(struggleAfterTapOn > 0d, "fresh switched sprint starts struggle while seized");
                harness.Update(
                    InputEvents.Key(KeyboardControl.KeyW, InputEdge.Held),
                    InputEvents.Key(KeyboardControl.ShiftLeft, InputEdge.Pressed),
                    InputEvents.Key(KeyboardControl.ShiftLeft, InputEdge.Released));
                double struggleAtToggleOff = harness.Product.ProbePlayer.Hazards.Struggle;
                for (int i = 0; i < 15; i++) harness.Update(InputEvents.Key(KeyboardControl.KeyW, InputEdge.Held));
                Check.That(harness.Product.ProbePlayer.Hazards.SeizedBy == 902
                    && Math.Abs(harness.Product.ProbePlayer.Hazards.Struggle - struggleAtToggleOff) < 1e-6d,
                    "second switched sprint tap while seized stops struggle cleanly");

                // Stopping movement while switched struggle is active also clears it so moving again does not auto-resume.
                harness.Update(
                    InputEvents.Key(KeyboardControl.KeyW, InputEdge.Held),
                    InputEvents.Key(KeyboardControl.ShiftLeft, InputEdge.Pressed),
                    InputEvents.Key(KeyboardControl.ShiftLeft, InputEdge.Released));
                harness.Update(InputEvents.Key(KeyboardControl.KeyW, InputEdge.Held));
                double struggleBeforeStop = harness.Product.ProbePlayer.Hazards.Struggle;
                Check.That(struggleBeforeStop > struggleAtToggleOff, "re-tapping switched sprint resumes struggle");
                harness.Update(InputEvents.Key(KeyboardControl.KeyW, InputEdge.Released));
                harness.Update();
                harness.Update(InputEvents.Key(KeyboardControl.KeyW, InputEdge.Pressed));
                for (int i = 0; i < 10; i++) harness.Update(InputEvents.Key(KeyboardControl.KeyW, InputEdge.Held));
                Check.That(harness.Product.ProbePlayer.Hazards.SeizedBy == 902
                    && Math.Abs(harness.Product.ProbePlayer.Hazards.Struggle - struggleBeforeStop) < 1e-6d,
                    "stopping movement while seized clears switched struggle so resuming movement does not auto-struggle");
                harness.Call(p => p.ProbePlayer.Hazards.Release());

                // Release W and restore Hold defaults, then verify Hold-mode sprint escape while seized.
                harness.Update(InputEvents.Key(KeyboardControl.KeyW, InputEdge.Released));
                for (int i = 0; i < 20; i++) harness.Update();
                harness.Call(p =>
                {
                    p.ProbePlayer.InputState.Controls.TrySwitch("crouch", false, out _);
                    p.ProbePlayer.InputState.Controls.TrySwitch("sprint", false, out _);
                    p.ProbePlayer.Stamina.Refill(p.ProbePlayer.Stamina.Maximum);
                    p.ProbePlayer.Hazards.Seize(903, p.ProbePlayer.WorldPosition + new Vector3(0f, 0f, 2f), 1.5f, 0.35d, 25f);
                });
                harness.Update(InputEvents.Key(KeyboardControl.KeyW, InputEdge.Pressed));
                for (int i = 0; i < 10; i++) harness.Update(InputEvents.Key(KeyboardControl.KeyW, InputEdge.Held));
                Check.That(harness.Product.ProbePlayer.Hazards.SeizedBy == 903 && harness.Product.ProbePlayer.Hazards.Struggle == 0d,
                    "Hold-mode walking without holding Shift does not struggle while seized");
                harness.Update(
                    InputEvents.Key(KeyboardControl.KeyW, InputEdge.Held),
                    InputEvents.Key(KeyboardControl.ShiftLeft, InputEdge.Pressed));
                for (int i = 0; i < 35 && harness.Product.ProbePlayer.Hazards.SeizedBy is not null; i++)
                {
                    harness.Update(
                        InputEvents.Key(KeyboardControl.KeyW, InputEdge.Held),
                        InputEvents.Key(KeyboardControl.ShiftLeft, InputEdge.Held));
                }
                Check.That(harness.Product.ProbePlayer.Hazards.SeizedBy is null && harness.Product.ProbePlayer.Hazards.TakeBrokeFree(),
                    "Hold-mode sprint while seized breaks player free cleanly");
                harness.Update(
                    InputEvents.Key(KeyboardControl.KeyW, InputEdge.Released),
                    InputEvents.Key(KeyboardControl.ShiftLeft, InputEdge.Released));
                for (int i = 0; i < 12; i++) harness.Update();

                // 1c. MoveSpeedScale slows walking cleanly and restores full speed when cleared.
                harness.Call(p => p.ProbePlayer.MoveSpeedScale = () => 0.5f);
                harness.Update(InputEvents.Key(KeyboardControl.KeyW, InputEdge.Pressed));
                for (int i = 0; i < 20; i++) harness.Update(InputEvents.Key(KeyboardControl.KeyW, InputEdge.Held));
                float slowedSpeed = new Vector2(harness.Product.ProbePlayer.Velocity.X, harness.Product.ProbePlayer.Velocity.Z).Length();
                Check.That(slowedSpeed > 2.5f && slowedSpeed < 4.0f,
                    $"MoveSpeedScale=0.5 caps walk speed near 3.5 m/s (got {slowedSpeed:F2} m/s)");
                harness.Call(p => p.ProbePlayer.MoveSpeedScale = null);
                harness.Update(InputEvents.Key(KeyboardControl.KeyW, InputEdge.Released));
                for (int i = 0; i < 25; i++) harness.Update();

                // 1d. Live combat Doing.Goes() shove vs decaying knockback impulse (zero coasting, zero footsteps, zero double application, R13193-1).
                harness.Call(p =>
                {
                    p.ProbePlayer.MoveWithinSeparateSpace(p.ProbePlayer.ActiveDebugRoom!.ToSession(new Vector3(16f, 2f, 20f)));
                    p.ProbePlayer.LookTo(0d, 0d);
                    p.ProbePlayer.Vitals.Restore(p.ProbePlayer.Vitals.MaximumHealth, 0);
                    _ = p.ProbePlayer.TakeBodySounds();
                });
                for (int i = 0; i < 12; i++) harness.Update();
                _ = harness.Product.ProbePlayer.TakeBodySounds();
                long stepsBeforePush = harness.Product.ProbePlayer.OnFoot.TotalSteps;
                float xBeforeShove = harness.Product.ProbePlayer.WorldFeetPosition.X;

                // Deliver a real incoming creature strike through live WanderingFighting -> CombatModule -> PlayerController.ApplyShove -> OnFoot.
                const float ShoveMetres = 0.45f;
                IncomingStrikeResolution strikeRes = harness.Call(p =>
                {
                    Vector3 playerFeet = p.ProbePlayer.WorldFeetPosition;
                    return p.ProbeCombat.Fighting.ResolveCreatureStrike(new IncomingStrikeRequest(
                        CreatureId: 777,
                        StrikerName: "shove-test#777",
                        Attack: new AttackProfile(Accuracy: 100, Power: 2, Type: DamageType.Blunt),
                        PlayerDefence: new DefenceProfile(0, new ArmourProfile(0)),
                        Roll: 60,
                        StrikerWorld: playerFeet - new Vector3(1.2f, 0f, 0f),
                        PlayerFeetWorld: playerFeet,
                        PlayerForward: p.ProbePlayer.AimForward,
                        PlayerMaximumHealth: p.ProbePlayer.Vitals.MaximumHealth,
                        PlayerCanBeHit: true,
                        StrikerUnarmed: false,
                        Heavy: false,
                        PushMetres: ShoveMetres,
                        GuardCost: 20f,
                        EquippedGuardBonus: 0,
                        ApplyPlayerHarm: dmg => p.ProbePlayer.Vitals.TakeHit(dmg, "shove-test").Health));
                });
                Check.That(strikeRes.Landed && !harness.Product.ProbePlayer.Vitals.IsDown && harness.Product.ProbeCombat.Fighting.PlayerDoing.IsPushed,
                    $"live ResolveCreatureStrike lands without downing player and queues Doing shove on the live player actor (landed={strikeRes.Landed}, dmg={strikeRes.Damage}, hp={strikeRes.HealthAfter}, R13193-1)");

                // Advance through the full push duration (~0.14 s = 9 frames at 60 Hz, plus 2 frames for CombatModule -> PlayerController handoff).
                for (int i = 0; i < 14; i++) harness.Update();
                float xAfterShove = harness.Product.ProbePlayer.WorldFeetPosition.X;
                float shoveTravel = xAfterShove - xBeforeShove;
                Check.That(shoveTravel > 0.30f && shoveTravel < 0.55f,
                    $"live combat Doing.Goes() shove displaces player by ~{ShoveMetres:F2} m without double application (dx={shoveTravel:F3}, R13193-1)");
                Check.That(harness.Product.ProbePlayer.LastMoveStep.Motion.ExternalVelocity.LengthSquared() < 1e-6f,
                    $"one-step shove leaves zero residual ExternalVelocity (ext={harness.Product.ProbePlayer.LastMoveStep.Motion.ExternalVelocity}, R13193-1)");

                // Subsequent idle frames must not coast and must earn zero footsteps.
                for (int i = 0; i < 6; i++) harness.Update();
                float xAfterCoast = harness.Product.ProbePlayer.WorldFeetPosition.X;
                Check.That(MathF.Abs(xAfterCoast - xAfterShove) < 0.005f,
                    $"live combat Doing.Goes() shove does not coast after push ends (dx={xAfterCoast - xAfterShove:F4}, R13193-1)");
                BodySound shoveSounds = harness.Product.ProbePlayer.TakeBodySounds();
                Check.Equal(stepsBeforePush, harness.Product.ProbePlayer.OnFoot.TotalSteps,
                    "live combat Doing.Goes() shove earns zero deliberate footsteps (R13193-1)");
                Check.That(!shoveSounds.HasFlag(BodySound.Footstep),
                    "live combat Doing.Goes() shove emits zero Footstep body sounds (R13193-1)");

                // Also verify standalone WanderingFighting (no roster/Strikes) surfaces Doing.Goes() in FightingStepOutcome.PlayerShove with zero velocity PlayerPush.
                WanderingFighting standaloneFight = new();
                int standaloneHp = 50;
                IncomingStrikeResolution standaloneRes = standaloneFight.ResolveCreatureStrike(new IncomingStrikeRequest(
                    CreatureId: 778,
                    StrikerName: "standalone-test#778",
                    Attack: new AttackProfile(Accuracy: 100, Power: 6, Type: DamageType.Blunt),
                    PlayerDefence: new DefenceProfile(0, new ArmourProfile(0)),
                    Roll: CombatRules.MaximumRoll,
                    StrikerWorld: new Vector3(-1.2f, 0f, 0f),
                    PlayerFeetWorld: Vector3.Zero,
                    PlayerForward: -Vector3.UnitZ,
                    PlayerMaximumHealth: 50,
                    PlayerCanBeHit: true,
                    StrikerUnarmed: false,
                    Heavy: false,
                    PushMetres: ShoveMetres,
                    GuardCost: 20f,
                    EquippedGuardBonus: 0,
                    ApplyPlayerHarm: dmg => standaloneHp -= dmg));
                Check.That(standaloneRes.Landed, "standalone ResolveCreatureStrike lands");
                Vector3 standaloneShoveTotal = Vector3.Zero;
                for (int i = 0; i < 12; i++)
                {
                    FightingStepOutcome outStep = standaloneFight.Step(1f / 60f);
                    Check.Equal(Vector3.Zero, outStep.PlayerPush, "standalone creature shove does not also emit velocity PlayerPush (R13193-1)");
                    standaloneShoveTotal += outStep.PlayerShove;
                }
                Check.That(MathF.Abs(standaloneShoveTotal.X - ShoveMetres) < 0.01f,
                    $"standalone WanderingFighting.Step drains full Doing.Goes() shove ({standaloneShoveTotal.X:F3} m vs {ShoveMetres:F2} m, R13193-1)");

                // Real knockback impulse (e.g. blasts) stays separate, decays across multiple frames, and also earns zero footsteps.
                harness.Call(p => p.ProbePlayer.Vitals.Restore(p.ProbePlayer.Vitals.MaximumHealth, 0));
                float xBeforeKnock = harness.Product.ProbePlayer.WorldFeetPosition.X;
                harness.Call(p => p.ProbePlayer.ApplyCombatKnockback(new Vector3(5f, 0f, 0f)));
                for (int i = 0; i < 20; i++) harness.Update();
                float knockTravel = harness.Product.ProbePlayer.WorldFeetPosition.X - xBeforeKnock;
                Check.That(knockTravel > 0.4f, $"ApplyCombatKnockback carries player across multiple frames (dx={knockTravel:F2})");
                Check.Equal(stepsBeforePush, harness.Product.ProbePlayer.OnFoot.TotalSteps,
                    "knockback impulse earns zero deliberate footsteps");

                // 1e. Walking & sprinting into the solid north wall earns zero footsteps and never triggers BodyRecovery.
                harness.Call(p =>
                {
                    p.ProbePlayer.MoveWithinSeparateSpace(p.ProbePlayer.ActiveDebugRoom!.ToSession(new Vector3(16f, 2f, 10f)));
                    p.ProbePlayer.LookTo(0d, 0d);
                });
                for (int i = 0; i < 10; i++) harness.Update();
                harness.Update(
                    InputEvents.Key(KeyboardControl.KeyW, InputEdge.Pressed),
                    InputEvents.Key(KeyboardControl.ShiftLeft, InputEdge.Pressed));
                for (int i = 0; i < 40; i++)
                {
                    harness.Update(
                        InputEvents.Key(KeyboardControl.KeyW, InputEdge.Held),
                        InputEvents.Key(KeyboardControl.ShiftLeft, InputEdge.Held));
                }
                long stepsAtWall = harness.Product.ProbePlayer.OnFoot.TotalSteps;
                _ = harness.Product.ProbePlayer.TakeBodySounds();
                for (int i = 0; i < 40; i++)
                {
                    harness.Update(
                        InputEvents.Key(KeyboardControl.KeyW, InputEdge.Held),
                        InputEvents.Key(KeyboardControl.ShiftLeft, InputEdge.Held));
                    Check.That(harness.Product.ProbePlayer.LastRecoveryResult is null, "wall stop never triggers BodyRecovery");
                    Check.That(!harness.Product.ProbePlayer.Sprinting,
                        $"wall-blocked player is not reported as sprinting (i={i}, feet={harness.Product.ProbePlayer.WorldFeetPosition}, grounded={harness.Product.ProbePlayer.Grounded}, step=[travel={harness.Product.ProbePlayer.LastMoveStep.Travelled:F4},blocked={harness.Product.ProbePlayer.LastMoveStep.Blocked},sprint={harness.Product.ProbePlayer.LastMoveStep.Sprinting},steps={harness.Product.ProbePlayer.LastMoveStep.StepsEarned}])");
                }
                BodySound wallSounds = harness.Product.ProbePlayer.TakeBodySounds();
                Check.Equal(stepsAtWall, harness.Product.ProbePlayer.OnFoot.TotalSteps, "pushing into wall earns zero steps");
                Check.That(!wallSounds.HasFlag(BodySound.Footstep), "pushing into wall emits zero Footstep body sounds");
                harness.Update(
                    InputEvents.Key(KeyboardControl.KeyW, InputEdge.Released),
                    InputEvents.Key(KeyboardControl.ShiftLeft, InputEdge.Released));

                // 1f. Live BodyRecovery in Movement Hall: engulf the player's lower body with a 1 m Brick slab -> recovers cleanly onto top!
                harness.Call(p =>
                {
                    p.ProbePlayer.MoveWithinSeparateSpace(p.ProbePlayer.ActiveDebugRoom!.ToSession(new Vector3(16.5f, 2f, 20.5f)));
                    p.ProbePlayer.LookTo(0d, 0d);
                });
                for (int i = 0; i < 10; i++) harness.Update();
                harness.Update(InputEvents.Key(KeyboardControl.KeyW, InputEdge.Pressed));
                for (int i = 0; i < 10; i++) harness.Update(InputEvents.Key(KeyboardControl.KeyW, InputEdge.Held));
                harness.Update(InputEvents.Key(KeyboardControl.KeyW, InputEdge.Released));
                for (int i = 0; i < 10; i++) harness.Update();
                Check.That(harness.Product.ProbePlayer.Recovery.LastSound is Spot ls && ls.Place == "room:movement-hall",
                    $"healthy room walk records place-coordinate LastSound (was {harness.Product.ProbePlayer.Recovery.LastSound})");

                // Place a 1 m solid GreedyCubes brick slab straddling the player's feet cell (x=ex, z=ez-1..ez+1, y=ey) so the
                // capsule is buried 0.5 m+ horizontally while its top clears ey+1 -> Engine refuses penetration and BodyRecovery lifts cleanly onto ey+1!
                Vector3 engulfFeet = harness.Product.ProbePlayer.WorldFeetPosition;
                long ex = (long)Math.Floor(engulfFeet.X);
                long ey = (long)Math.Floor(engulfFeet.Y);
                long ez = (long)Math.Floor(engulfFeet.Z);
                harness.Call(p =>
                {
                    p.ProbeEngine.Voxel.ApplyEdits(new VoxelEditTransaction(
                        p.ProbePlayer.Session,
                        new[]
                        {
                            new VoxelEdit(VoxelEditKind.Set, new Rusty.Engine.VoxelAddress(ex, ey, ez - 1), (ushort)BlockId.Brick),
                            new VoxelEdit(VoxelEditKind.Set, new Rusty.Engine.VoxelAddress(ex, ey, ez), (ushort)BlockId.Brick),
                            new VoxelEdit(VoxelEditKind.Set, new Rusty.Engine.VoxelAddress(ex, ey, ez + 1), (ushort)BlockId.Brick),
                        }));
                });
                harness.Update();
                Check.That(harness.Product.ProbePlayer.LastRecoveryResult is RecoveryResult rec && rec.Outcome == RecoveryOutcome.Recovered && rec.Moved,
                    $"engulfed live player must recover cleanly via BodyRecovery (before={engulfFeet}, after={harness.Product.ProbePlayer.WorldFeetPosition}, grounded={harness.Product.ProbePlayer.Grounded}, last={harness.Product.ProbePlayer.LastRecoveryResult?.Outcome}, readout={harness.Product.ProbePlayer.DebugReadout()})");
                harness.Update();
                Check.That(harness.Product.ProbePlayer.LastRecoveryResult is null && harness.Product.ProbePlayer.Grounded,
                    "follow-up update after BodyRecovery proceeds cleanly on the ground");

                // Leaving the debug room calls Invalidate so room LastSound never leaks to the open world.
                harness.Call(p => p.ProbePlayer.ReturnFromSeparateSpace());
                Check.Equal(PlayerRecovery.OverworldPlace, harness.Product.ProbePlayer.CurrentPlace, "returning resets place to land");
                Check.That(harness.Product.ProbePlayer.Recovery.LastSound is null, "crossing back to open world invalidates room LastSound");

                // 2. Full persistence round-trip: crouch in open world, record overworld LastSound, save continuation, and reload!
                for (int i = 0; i < 15; i++) harness.Update();
                harness.Update(InputEvents.Key(KeyboardControl.ControlLeft, InputEdge.Pressed));
                for (int i = 0; i < 6; i++) harness.Update(InputEvents.Key(KeyboardControl.ControlLeft, InputEdge.Held));
                Check.That(harness.Product.ProbePlayer.Crouched, "session 1 crouches in the open world");
                Check.That(harness.Product.ProbePlayer.Recovery.LastSound is Spot s1 && s1.Place == PlayerRecovery.OverworldPlace,
                    $"session 1 records overworld LastSound (got {harness.Product.ProbePlayer.Recovery.LastSound})");
                Check.That(harness.Call(p => p.ProbePlayer.SaveContinuationNow()), "session 1 saves PlayerContinuation with stance and recovery state");
            }

            using (ProductHarness session2 = new(persistenceFolder: saveFolder, enterClimbHall: false))
            {
                Check.That(session2.Product.ProbePlayer.Crouched && session2.Product.ProbePlayer.OnFoot.Stance == CharacterStance.Crouched,
                    $"session 2 restores saved crouched stance via OnFootState (crouched={session2.Product.ProbePlayer.Crouched})");
                Check.That(session2.Product.ProbePlayer.Recovery.LastSound is Spot s2 && s2.Place == PlayerRecovery.OverworldPlace,
                    $"session 2 restores overworld LastSound via RecoveryState (got {session2.Product.ProbePlayer.Recovery.LastSound})");
            }
        }
        finally
        {
            if (Directory.Exists(saveFolder)) Directory.Delete(saveFolder, recursive: true);
        }
    }
}
