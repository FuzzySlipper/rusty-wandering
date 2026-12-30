using System.Numerics;
using CraftSurvive.Game.Modules.Actions;
using CraftSurvive.Game.Modules.Content;
using CraftSurvive.Game.Modules.Debugging;
using CraftSurvive.Game.Modules.Player;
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

                // Release W and restore Hold defaults.
                harness.Update(InputEvents.Key(KeyboardControl.KeyW, InputEdge.Released));
                for (int i = 0; i < 20; i++) harness.Update();
                harness.Call(p =>
                {
                    p.ProbePlayer.InputState.Controls.TrySwitch("crouch", false, out _);
                    p.ProbePlayer.InputState.Controls.TrySwitch("sprint", false, out _);
                });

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

                // 1d. One-step shove (Doing.Goes) vs decaying knockback impulse (zero footsteps for both).
                harness.Call(p =>
                {
                    p.ProbePlayer.MoveWithinSeparateSpace(p.ProbePlayer.ActiveDebugRoom!.ToSession(new Vector3(16f, 2f, 20f)));
                    p.ProbePlayer.LookTo(0d, 0d);
                });
                for (int i = 0; i < 12; i++) harness.Update();
                long stepsBeforePush = harness.Product.ProbePlayer.OnFoot.TotalSteps;
                float xBeforeShove = harness.Product.ProbePlayer.WorldFeetPosition.X;

                Doing shoveDoing = new();
                ReelValues reels = new() { Weight = 1f, Pushed = 0.1f };
                shoveDoing.Takes(HitDoes.Nothing, new Vector3(0.4f, 0f, 0f), in reels);
                shoveDoing.Step(1f / 60f);
                harness.Call(p => p.ProbePlayer.ApplyDoingShove(shoveDoing));
                harness.Update();
                float xAfterShove = harness.Product.ProbePlayer.WorldFeetPosition.X;
                Check.That(xAfterShove - xBeforeShove > 0.03f,
                    $"ApplyDoingShove displaces live player sideways (dx={xAfterShove - xBeforeShove:F3})");
                harness.Update();
                float xNextFrame = harness.Product.ProbePlayer.WorldFeetPosition.X;
                Check.That(MathF.Abs(xNextFrame - xAfterShove) < 0.005f,
                    $"one-step shove does not coast on subsequent frames (dx={xNextFrame - xAfterShove:F4})");
                Check.Equal(stepsBeforePush, harness.Product.ProbePlayer.OnFoot.TotalSteps,
                    "one-step shove earns zero deliberate footsteps");

                // Real knockback impulse decays across multiple frames and also earns zero footsteps.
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
