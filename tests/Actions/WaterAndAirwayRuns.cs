using System.Numerics;
using System.Text.Json;
using CraftSurvive.Game.Modules.Actions;
using CraftSurvive.Game.Modules.Content;
using CraftSurvive.Game.Modules.Debugging;
using CraftSurvive.Game.Modules.Player;
using CraftSurvive.Game.Modules.Survival;
using CraftSurvive.Game.Modules.World;
using Rusty.Engine;
using RustyWorlds.Actors;
using RustyWorlds.Moving;

namespace CraftSurvive.Game.Tests;

/// <summary>
/// Live <see cref="CraftSurviveProduct"/> + <see cref="PlayerController"/> + <see cref="GameActors"/> +
/// <see cref="SurvivalModule"/> integration proofs for shared <see cref="InWater"/> and <see cref="Airway"/> (#13244):
/// <list type="bullet">
/// <item>Bank -> shallow wading -> deep floating/swimming -> diving (Ctrl) -> rising (Space) -> bank exit carry handoff.</item>
/// <item>River current grace/ramp/recovery, swimming context set (<see cref="WanderingControls.Swimming"/>), and boat deck protection.</item>
/// <item>Submerged airway tracking, oxygen gauge independent of exertion stamina/guard breath, <see cref="AirRead.Showing"/> UI projection.</item>
/// <item>Unseen time-advance refusal (<c>Rest</c>/<c>RestFor</c>) under water, pending-collider stability, drowning policy &amp; protected-actor safety via <see cref="Harm"/>.</item>
/// <item>Full <see cref="SaveManifest.PlayerContinuation"/> (<see cref="WaterSaveState"/>) + <see cref="SaveManifest.PlayerAirway"/> (<see cref="AirwayState"/> + <see cref="DrowningOf"/>) save/reload equivalence.</item>
/// </list>
/// </summary>
internal static class WaterAndAirwayRuns
{
    private static DebugRoomSpec BasinHall { get; } = new(
        "water-basin-hall",
        "Water Basin Hall",
        "Dry shore, shallow wading step, deep swim basin, and flat bank for InWater & Airway proofs (#13244).",
        VoxelSurfaceMode.GreedyCubes,
        AllowEditing: false,
        () =>
        {
            // Room coordinates (room origin sits in debug space):
            //   Dry shore z = 20..27 (floor top y = 6, solid bricks y = 0..5)
            //   Shallow wading shelf z = 16..19 (floor top y = 5, solid bricks y = 0..4; water at y = 5 -> depth = 1.0 m <= 1.2 m WadeDepth!)
            //   Deep basin z = 4..15 (floor top y = 2, solid bricks y = 0..1; water at y = 2..5 -> surface y = 6, depth = 4.0 m > 1.2 m!)
            DebugRoomBuilder room = new(32, 16, 32);
            room.AddEnclosedChamber(0, 0, 31, 31, BlockId.Brick, BlockId.Brick, 12);
            // Dry south bank (floor top y = 6)
            room.FillBox(1, 2, 20, 30, 5, 30, BlockId.Brick);
            // Shallow wading terrace (floor top y = 5, 1 m water at y = 5)
            room.FillBox(1, 2, 16, 30, 4, 19, BlockId.Brick);
            room.FillBox(1, 5, 16, 30, 5, 19, BlockId.Water);
            // Deep swimming pool (floor top y = 2, 4 m water at y = 2..5 -> top surface at y = 6)
            room.FillBox(1, 2, 4, 30, 5, 15, BlockId.Water);
            return room.Build(spawnFeet: new Vector3(16f, 6f, 24f));
        });

    internal static void PlayerWaterAndAirway()
    {
        string basinFolder = Directory.CreateTempSubdirectory("water-basin-").FullName;
        string saveFolder = Directory.CreateTempSubdirectory("water-airway-save-").FullName;
        try
        {
            // --- Part 1: Live basin traversal, wading, floating, diving, rising, current ramp/recovery, airway & drowning ---
            using (ProductHarness harness = new(persistenceFolder: basinFolder, enterClimbHall: false))
            {
                harness.Call(p =>
                {
                    p.ProbeConditions.SetHour(23d); // Nighttime from start so only underwater blocks Rest later
                    p.ProbePlayer.EnterDebugRoom(BasinHall);
                    p.ProbePlayer.LookTo(0d, 0d); // Face north (-Z) toward shallow terrace and deep basin
                });
                for (int i = 0; i < 12; i++) harness.Update();

                Check.Equal(WaterState.Dry, harness.Product.ProbePlayer.WaterState, "starts Dry on basin bank");
                Check.That(!harness.Product.ProbePlayer.InWater && !harness.Product.ProbePlayer.Swimming && !harness.Product.ProbePlayer.Wading,
                    "dry bank is not wading or swimming");
                AirRead initialAir = harness.Product.ProbeSurvival.ReadAir()!.Value;
                Check.That(Math.Abs(initialAir.Current - SurvivalRules.MaximumBreathSeconds) < 1e-6 && !initialAir.Showing,
                    $"dry full air has Showing=false (air={initialAir.Current:F2}, showing={initialAir.Showing})");

                // 1a. Walk north off dry bank onto shallow 1.0 m wading shelf -> Wading (not Swimming, airways clear).
                harness.Update(InputEvents.Key(KeyboardControl.KeyW, InputEdge.Pressed));
                bool sawWading = false;
                for (int i = 0; i < 90; i++)
                {
                    harness.Update(InputEvents.Key(KeyboardControl.KeyW, InputEdge.Held));
                    if (harness.Product.ProbePlayer.Wading && !harness.Product.ProbePlayer.Swimming)
                    {
                        sawWading = true;
                        break;
                    }
                }
                harness.Update(InputEvents.Key(KeyboardControl.KeyW, InputEdge.Released));
                Check.That(sawWading, $"walking onto 1.0 m terrace enters Wading without swimming (state={harness.Product.ProbePlayer.WaterState}, feet={harness.Product.ProbePlayer.WorldFeetPosition})");
                Check.That(!harness.Product.ProbePlayer.AirwaysSubmerged && harness.Product.ProbePlayer.InWater,
                    "standing wader keeps airways clear while FeetWet=true");

                // Crouching on the 1.0 m shallow terrace submerges airways while remaining NOT Swimming!
                for (int i = 0; i < 6; i++) harness.Update();
                harness.Update(InputEvents.Key(KeyboardControl.ControlLeft, InputEdge.Pressed));
                for (int i = 0; i < 8; i++) harness.Update(InputEvents.Key(KeyboardControl.ControlLeft, InputEdge.Held));
                Check.That(!harness.Product.ProbePlayer.Swimming
                    && harness.Product.ProbePlayer.AirwaysSubmerged
                    && harness.Product.ProbePlayer.WaterState == WaterState.Submerged,
                    $"crouching in 1.0 m wading terrace submerges airways without entering Swimming (state={harness.Product.ProbePlayer.WaterState}, swim={harness.Product.ProbePlayer.Swimming})");
                // Stand back up -> clears airways cleanly.
                harness.Update(InputEvents.Key(KeyboardControl.ControlLeft, InputEdge.Released));
                for (int i = 0; i < 8; i++) harness.Update();
                Check.That(!harness.Product.ProbePlayer.AirwaysSubmerged && harness.Product.ProbePlayer.Wading,
                    "standing back up on shallow terrace clears airways back to Wading");

                // 1b. Walk north into 4.0 m deep pool -> Swimming (floating, OnFoot stepped aside, WanderingControls.Swimming active when unarmed).
                harness.Update(InputEvents.Key(KeyboardControl.KeyW, InputEdge.Pressed));
                bool sawSwimming = false;
                for (int i = 0; i < 120; i++)
                {
                    harness.Update(InputEvents.Key(KeyboardControl.KeyW, InputEdge.Held));
                    if (harness.Product.ProbePlayer.Swimming)
                    {
                        sawSwimming = true;
                        break;
                    }
                }
                harness.Update(InputEvents.Key(KeyboardControl.KeyW, InputEdge.Released));
                for (int i = 0; i < 20; i++) harness.Update();
                Check.That(sawSwimming && harness.Product.ProbePlayer.Swimming && !harness.Product.ProbePlayer.AirwaysSubmerged,
                    $"deep pool enters Swimming floating above surface (state={harness.Product.ProbePlayer.WaterState}, swim={harness.Product.ProbePlayer.Swimming})");
                Check.That(harness.Product.ProbePlayer.LastMoveStep.SteppedAside && harness.Product.ProbePlayer.LastMoveStep.StepsEarned == 0,
                    "OnFoot steps aside and earns zero footsteps while swimming");
                Check.Equal(WanderingControls.Swimming, harness.Product.ProbePlayer.InputState.LiveSet,
                    "swimming activates WanderingControls.Swimming context set");

                // 1c. Dive (hold Ctrl) -> sinks, submerges airways, oxygen ("air") drains while exertion Stamina & GuardBreath stay untouched!
                float staminaBeforeDive = harness.Product.ProbePlayer.Stamina.Current;
                float guardBreathBeforeDive = harness.Product.ProbeCombat.Fighting.GuardBreath;
                harness.Update(InputEvents.Key(KeyboardControl.ControlLeft, InputEdge.Pressed));
                for (int i = 0; i < 120; i++) harness.Update(InputEvents.Key(KeyboardControl.ControlLeft, InputEdge.Held));
                Check.That(harness.Product.ProbePlayer.AirwaysSubmerged && harness.Product.ProbePlayer.WaterState == WaterState.Submerged,
                    $"holding Ctrl dives under water with submerged airways (state={harness.Product.ProbePlayer.WaterState}, feet={harness.Product.ProbePlayer.WorldFeetPosition})");
                AirRead divedAir = harness.Product.ProbeSurvival.ReadAir()!.Value;
                Check.That(divedAir.Current < SurvivalRules.MaximumBreathSeconds - 0.5 && divedAir.Showing && divedAir.Submerged,
                    $"oxygen gauge drains while submerged and Showing=true (air={divedAir.Current:F2})");
                Check.Equal(staminaBeforeDive, harness.Product.ProbePlayer.Stamina.Current, "oxygen drain never touches exertion PlayerStamina");
                Check.Equal(guardBreathBeforeDive, harness.Product.ProbeCombat.Fighting.GuardBreath, "oxygen drain never touches combat GuardBreath");

                // UI projection reports airShowing=1 while submerged/draining.
                using (JsonDocument subUi = JsonDocument.Parse(harness.LatestProjectionJson()))
                {
                    Check.Equal(1d, subUi.RootElement.GetProperty("airShowing").GetDouble(), "HUD projection sets airShowing=1 while underwater");
                }

                // Unseen time advance (Rest / RestFor / WouldRefuseRest) is refused under water with AirRules.DefaultUnseenRefusal!
                Check.Equal(AirRules.DefaultUnseenRefusal, harness.Product.ProbeSurvival.WouldRefuseRest(),
                    "WouldRefuseRest returns AirRules.DefaultUnseenRefusal while submerged");
                long refusedBefore = harness.Product.ProbeSurvival.RestsRefused;
                string restOutcome = harness.Call(p => p.ProbeSurvival.Rest());
                Check.Equal(AirRules.DefaultUnseenRefusal, restOutcome, "Rest refuses while submerged");
                Check.Equal(refusedBefore + 1, harness.Product.ProbeSurvival.RestsRefused, "Rest refusal increments RestsRefused");
                string restForOutcome = harness.Call(p => p.ProbeSurvival.RestFor(60d));
                Check.Equal(AirRules.DefaultUnseenRefusal, restForOutcome, "RestFor refuses while submerged");

                // Pending colliders never clear submerged state or refill air!
                double airBeforePending = harness.Product.ProbeSurvival.ReadAir()!.Value.Current;
                harness.Call(p => p.ProbePlayer.CollidersPendingOverride = true);
                for (int i = 0; i < 10; i++) harness.Update(InputEvents.Key(KeyboardControl.ControlLeft, InputEdge.Held));
                Check.That(harness.Product.ProbePlayer.AirwaysSubmerged && harness.Product.ProbeSurvival.Airway!.IsSubmerged(harness.Product.ProbeActors.Player),
                    "pending colliders preserve submerged airway state");
                Check.That(harness.Product.ProbeSurvival.ReadAir()!.Value.Current <= airBeforePending + 1e-6,
                    "pending colliders never refill oxygen");
                harness.Call(p => p.ProbePlayer.CollidersPendingOverride = null);

                // 1d. Gentle difficulty -> AirConsequence.None (no drowning harm at 0 air); Normal difficulty -> gradual drowning through Harm;
                //     protected player goes Down (never Dead)!
                harness.Call(p =>
                {
                    p.ProbeConditions.SetDifficulty("gentle");
                    p.ProbeSurvival.Set(SurvivalRules.MaximumSatiety, 0.25d);
                });
                int hpBeforeGentle = harness.Product.ProbePlayer.Vitals.State.Health;
                for (int i = 0; i < 120; i++) harness.Update(InputEvents.Key(KeyboardControl.ControlLeft, InputEdge.Held));
                Check.Equal(hpBeforeGentle, harness.Product.ProbePlayer.Vitals.State.Health,
                    "Gentle difficulty deals zero drowning harm when air runs out (AirConsequence.None)");

                // Switch to Normal -> gradual drowning resumes through Harm without changing InWater!
                harness.Call(p => p.ProbeConditions.SetDifficulty("normal"));
                for (int i = 0; i < 180; i++) harness.Update(InputEvents.Key(KeyboardControl.ControlLeft, InputEdge.Held));
                Check.That(harness.Product.ProbePlayer.Vitals.State.Health < hpBeforeGentle,
                    $"Normal difficulty deals gradual drowning harm via Harm (hp {hpBeforeGentle} -> {harness.Product.ProbePlayer.Vitals.State.Health})");
                Check.Equal(Fate.Alive, harness.Product.ProbeActors.Ledger.FateOf(harness.Product.ProbeActors.Player),
                    "gradual drowning ticks do not instantly down full-health player");

                // Switch policy dynamically to Immediate("drowning") without changing InWater -> protected player goes Down, NEVER Dead!
                harness.Call(p =>
                {
                    p.ProbeSurvival.ConsequenceOverride = static (_, _) => AirConsequence.Immediate("drowning");
                    p.ProbeSurvival.SyncAirwayPolicy();
                });
                Check.Equal(Fate.Down, harness.Product.ProbeActors.Ledger.FateOf(harness.Product.ProbeActors.Player),
                    "Immediate drowning through Harm downs protected player without killing them (Fate.Down, not Fate.Dead)");
                Check.That(harness.Product.ProbePlayer.Vitals.IsDown, "player vitals reflect downed state");

                // Release Ctrl, restore policy & player health -> SurvivalModule detects respawn and refills air cleanly;
                // then drop air to 4 s while still submerged and test rising (Space) to surface & 4/s recovery.
                harness.Update(InputEvents.Key(KeyboardControl.ControlLeft, InputEdge.Released));
                harness.Call(p =>
                {
                    p.ProbeSurvival.ConsequenceOverride = null;
                    p.ProbePlayer.Vitals.Restore(p.ProbePlayer.Vitals.MaximumHealth, 0);
                    p.ProbeSurvival.SyncAirwayPolicy();
                });
                harness.Update();
                Check.That(harness.Product.ProbeSurvival.ReadAir()!.Value.Current > SurvivalRules.MaximumBreathSeconds - 1d,
                    "recovering from downed state refills oxygen supply");
                harness.Call(p => p.ProbeSurvival.Set(SurvivalRules.MaximumSatiety, 4.0d));
                harness.Update(InputEvents.Key(KeyboardControl.Space, InputEdge.Pressed));
                for (int i = 0; i < 150; i++)
                {
                    harness.Update(InputEvents.Key(KeyboardControl.Space, InputEdge.Held));
                    if (!harness.Product.ProbePlayer.AirwaysSubmerged) break;
                }
                harness.Update(InputEvents.Key(KeyboardControl.Space, InputEdge.Released));
                Check.That(!harness.Product.ProbePlayer.AirwaysSubmerged, "holding Space surfaces player out of submerged state");
                double airAtSurface = harness.Product.ProbeSurvival.ReadAir()!.Value.Current;
                for (int i = 0; i < 60; i++) harness.Update();
                Check.That(harness.Product.ProbeSurvival.ReadAir()!.Value.Current > airAtSurface + 2d,
                    $"air recovers above water at 4/s ({airAtSurface:F2} -> {harness.Product.ProbeSurvival.ReadAir()!.Value.Current:F2})");
                Check.That(harness.Product.ProbeSurvival.WouldRefuseRest() is null,
                    "once surfaced at night, unseen Rest is allowed again");

                // 1e. Live river current grace/ramp/recovery via WaterFactOverride in Basin Hall.
                harness.Call(p =>
                {
                    Vector3 poolOrigin = p.ProbePlayer.ActiveDebugRoom!.ToSession(new Vector3(16f, 3.5f, 10f));
                    p.ProbePlayer.MoveWithinSeparateSpace(poolOrigin);
                    p.ProbePlayer.WaterFactOverride = _ => WaterFact.Flowing(
                        surface: p.ProbePlayer.ActiveDebugRoom!.ToSession(new Vector3(0f, 6f, 0f)).Y,
                        bed: p.ProbePlayer.ActiveDebugRoom!.ToSession(new Vector3(0f, 2f, 0f)).Y,
                        current: new Vector3(2.4f, 0f, 0f),
                        extent: PlayerConstants.WaterExtent);
                });
                for (int i = 0; i < 30; i++) harness.Update(); // 0.5 s inside 1.0 s grace
                Check.That(MathF.Abs(harness.Product.ProbePlayer.LastSwimStep.CurrentShare - PlayerSwimming.CurrentGraceShare) < 0.02f,
                    $"live current grace applies 20% share (got {harness.Product.ProbePlayer.LastSwimStep.CurrentShare:F2})");
                for (int i = 0; i < 210; i++) harness.Update(); // 4.0 s total -> ramped to 100%
                Check.That(harness.Product.ProbePlayer.LastSwimStep.CurrentShare > 0.99f,
                    $"live current ramps smoothly to 100% (got {harness.Product.ProbePlayer.LastSwimStep.CurrentShare:F2})");
                float exposureAfterRamp = harness.Product.ProbePlayer.WaterMotion.CurrentExposure;

                // Clear current (dry land) -> exposure recovers at 2x.
                harness.Call(p => p.ProbePlayer.WaterFactOverride = static _ => WaterFact.Dry);
                for (int i = 0; i < 60; i++) harness.Update(); // 1.0 s dry -> drains 2.0 s of exposure
                Check.That(harness.Product.ProbePlayer.WaterMotion.CurrentExposure < exposureAfterRamp - 1.5f,
                    $"current exposure drains at 2x outside moving water ({exposureAfterRamp:F2} -> {harness.Product.ProbePlayer.WaterMotion.CurrentExposure:F2})");

                // Leave debug room for Part 2 (overworld save/reload persistence).
                harness.Call(p =>
                {
                    p.ProbePlayer.WaterFactOverride = null;
                    p.ProbePlayer.ReturnFromSeparateSpace();
                });
            }

            // --- Part 2: Full overworld save/reload equivalence for WaterSaveState + AirwayState (including ActiveDrowning) ---
            double savedClockNow;
            double savedAirRemaining;
            float savedExposure;
            int savedHealth;
            using (ProductHarness session1 = new(persistenceFolder: saveFolder, enterClimbHall: false))
            {
                for (int i = 0; i < 12; i++) session1.Update();
                // Place a deterministic deep flowing water column high above the clear overworld spawn so the player stays
                // in unobstructed space (guaranteed Fits() on reload) while submerged mid-current and actively drowning,
                // then save both PlayerContinuation (WaterSaveState) and PlayerAirway (AirwayState + ActiveDrowning + ConditionState).
                session1.Call(p =>
                {
                    float baseY = p.ProbePlayer.LocalPosition.Y - (PlayerBody.Height(CharacterStance.Standing) * 0.5f);
                    p.ProbePlayer.WaterFactOverride = _ => WaterFact.Flowing(
                        surface: baseY + 5.5f,
                        bed: baseY - 2.0f,
                        current: new Vector3(0.6f, 0f, 0f),
                        extent: PlayerConstants.WaterExtent);
                });
                // Float upward clear of ground terrain for 1 s, then hold Ctrl for 0.5 s so feet stay safely above terrain
                // while remaining submerged and accumulating > 1 s of current exposure.
                for (int i = 0; i < 60; i++) session1.Update();
                session1.Update(InputEvents.Key(KeyboardControl.ControlLeft, InputEdge.Pressed));
                for (int i = 0; i < 30; i++) session1.Update(InputEvents.Key(KeyboardControl.ControlLeft, InputEdge.Held));
                session1.Call(p => p.ProbeSurvival.Set(SurvivalRules.MaximumSatiety, 0.2d));
                // Step 0.5 s -> crosses 0 air at +0.2 s (pulse 1 fires at +0.2 s, next due at +1.7 s), so at +0.5 s we are mid-drowning!
                for (int i = 0; i < 30; i++) session1.Update(InputEvents.Key(KeyboardControl.ControlLeft, InputEdge.Held));

                Check.That(session1.Product.ProbePlayer.WaterState == WaterState.Submerged
                    && session1.Product.ProbePlayer.WaterMotion.CurrentExposure > 1.0f,
                    $"session 1 is submerged mid-current before save (state={session1.Product.ProbePlayer.WaterState}, exposure={session1.Product.ProbePlayer.WaterMotion.CurrentExposure:F2})");
                AirwayState capturedAirway = session1.Product.ProbeSurvival.Airway!.Capture();
                Check.That(capturedAirway.Submerged.Contains(session1.Product.ProbeActors.Player)
                    && capturedAirway.ActiveDrowning is { Count: 1 }
                    && capturedAirway.ActiveDrowning[0].Who == session1.Product.ProbeActors.Player
                    && capturedAirway.ActiveDrowning[0].Effect == PlayerAirway.DrowningSame,
                    "session 1 captures ActiveDrowning DrowningOf entry for player");

                savedClockNow = session1.Product.ProbeActors.BodyClock.Now;
                savedAirRemaining = session1.Product.ProbeSurvival.ReadAir()!.Value.Current;
                savedExposure = session1.Product.ProbePlayer.WaterMotion.CurrentExposure;
                savedHealth = session1.Product.ProbePlayer.Vitals.State.Health;
                Check.That(savedHealth < session1.Product.ProbePlayer.Vitals.MaximumHealth,
                    $"session 1 received first drowning pulse before save (hp={savedHealth}/{session1.Product.ProbePlayer.Vitals.MaximumHealth})");

                Check.That(session1.Call(p =>
                    p.ProbePlayer.SaveContinuationNow()
                    && p.ProbeConditions.SaveNow()
                    && p.ProbeSurvival.SaveNow()),
                    "session 1 saves PlayerContinuation (WaterSaveState), WorldConditions, and PlayerAirway (AirwayState + ActiveDrowning)");
            }

            // Reload in a brand-new ProductHarness on the same persistence folder!
            using (ProductHarness session2 = new(persistenceFolder: saveFolder, enterClimbHall: false))
            {
                Check.That(!session2.Product.ProbePlayer.RelocatedHomeOnContinue,
                    $"session 2 continued at saved underwater spot without relocating home (feet={session2.Product.ProbePlayer.WorldFeetPosition})");
                Check.Equal(WaterState.Submerged, session2.Product.ProbePlayer.WaterState,
                    "session 2 restores WaterSaveState.State == Submerged");
                Check.That(session2.Product.ProbePlayer.AirwaysSubmerged && session2.Product.ProbePlayer.Swimming,
                    "session 2 restores AirwaysSubmerged and Swimming flags");
                Check.That(MathF.Abs(session2.Product.ProbePlayer.WaterMotion.CurrentExposure - savedExposure) < 1e-4f,
                    $"session 2 restores exact CurrentExposure ({savedExposure:F3} -> {session2.Product.ProbePlayer.WaterMotion.CurrentExposure:F3})");
                Check.That(session2.Product.ProbeSurvival.Airway!.IsSubmerged(session2.Product.ProbeActors.Player),
                    "session 2 restores Airway submerged state");
                AirwayState reloadedAirway = session2.Product.ProbeSurvival.Airway.Capture();
                Check.That(reloadedAirway.ActiveDrowning is { Count: 1 }
                    && reloadedAirway.ActiveDrowning[0].Who == session2.Product.ProbeActors.Player
                    && reloadedAirway.ActiveDrowning[0].Effect == PlayerAirway.DrowningSame,
                    "session 2 restores AirwayState.ActiveDrowning DrowningOf entry");
                Check.That(Math.Abs(session2.Product.ProbeSurvival.ReadAir()!.Value.Current - savedAirRemaining) < 1e-6,
                    $"session 2 restores exact air remaining ({savedAirRemaining:F3} -> {session2.Product.ProbeSurvival.ReadAir()!.Value.Current:F3})");
                Check.Equal(savedHealth, session2.Product.ProbePlayer.Vitals.State.Health,
                    "session 2 restores exact player health");
                Check.That(Math.Abs(session2.Product.ProbeActors.BodyClock.Now - savedClockNow) < 1e-3,
                    $"session 2 restores body clock anchor ({savedClockNow:F3} -> {session2.Product.ProbeActors.BodyClock.Now:F3})");

                // Advancing 0.2 s immediately after reload must NOT fire a duplicate drowning pulse (next cadence tick is ~1.2 s away)!
                session2.Call(p => p.ProbeActors.AdvanceBodyClock(0.2d));
                Check.Equal(savedHealth, session2.Product.ProbePlayer.Vitals.State.Health,
                    "reloading mid-drowning does not fire a duplicate pulse on immediate step");

                // Advancing another 1.4 s crosses the next 1.5 s cadence beat cleanly and deals exactly 1 more HP!
                session2.Call(p => p.ProbeActors.AdvanceBodyClock(1.4d));
                Check.Equal(savedHealth - 1, session2.Product.ProbePlayer.Vitals.State.Health,
                    "reloaded gradual drowning fires next pulse on exact cadence");

                // Surfacing immediately ends the restored gradual drowning effect (using ActiveDrowning) and recovers air!
                session2.Call(p => p.ProbeSurvival.Airway!.SetSubmerged(
                    p.ProbeActors.Player, false, p.ProbeActors.Bodies, p.ProbeActors.Roster, p.ProbeActors.Harm));
                session2.Call(p => p.ProbeActors.AdvanceBodyClock(2.0d));
                Check.Equal(savedHealth - 1, session2.Product.ProbePlayer.Vitals.State.Health,
                    "surfacing after reload immediately ends restored gradual drowning effect");
                Check.That(session2.Product.ProbeSurvival.ReadAir()!.Value.Current > 7.5d,
                    "air recovers cleanly after surfacing from reloaded drowning state");
            }
        }
        finally
        {
            if (Directory.Exists(basinFolder)) Directory.Delete(basinFolder, recursive: true);
            if (Directory.Exists(saveFolder)) Directory.Delete(saveFolder, recursive: true);
        }
    }
}
