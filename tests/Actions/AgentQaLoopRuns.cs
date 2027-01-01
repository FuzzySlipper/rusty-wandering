using System.Globalization;
using System.Numerics;
using CraftSurvive.Game.Modules.Actions;
using CraftSurvive.Game.Modules.Content;
using CraftSurvive.Game.Modules.Debugging;
using CraftSurvive.Game.Modules.Inventory;
using CraftSurvive.Game.Modules.Noticing;
using CraftSurvive.Game.Modules.Terrain;
using CraftSurvive.Game.Modules.Things;
using CraftSurvive.Game.Modules.Travel;
using CraftSurvive.Game.Modules.World;
using Rusty.Engine;
using RustyWorlds.Actors;
using RustyWorlds.Between;
using RustyWorlds.Containers;
using RustyWorlds.Handling;
using RustyWorlds.Noticing;
using RustyWorlds.Playing;
using RustyWorlds.Roads;
using RustyWorlds.Walking;
using ProductAction = CraftSurvive.Game.Modules.Actions.PlayerAction;
using VoxelAddress = CraftSurvive.Game.Modules.Terrain.VoxelAddress;

namespace CraftSurvive.Game.Tests;

/// <summary>
/// Deterministic headless two-channel QA loop proofs for #13418 (RustyWorlds v0.1.137-dev #13394):
/// <list type="number">
/// <item>Taking owned items (witnessed &amp; unwitnessed) and crossing a real doorway/container through all three paths
/// (world <c>Use</c>, <c>PackScreen</c>, and blind <c>AgentSession</c>) agree on reach, permission, witnesses, and final
/// stock while passing <see cref="QaOracles.Standard"/> and deterministic <see cref="QaRepro"/> replay.</item>
/// <item>A blind agent following a stale report/sighting (<see cref="SightingRecord"/> + <see cref="Learned"/>) genuinely
/// follows the report to an empty clearing with zero ground-truth leakage from <see cref="Observation"/>, offered verbs,
/// or refusals, and replays deterministically via <see cref="QaRepro"/>.</item>
/// </list>
/// </summary>
internal static class AgentQaLoopRuns
{
    private const string TownKey = "town:Port Lee";
    private const string ShopGroup = "town:Port Lee/provisioner";
    private const string KeeperHolder = "person:qa-keeper";
    private const string StallId = "stall:qa-1";
    private const string UnwatchedCrateId = "crate:qa-owned";
    private const string InsideCrateId = "crate:qa-inside";
    private const string DoorId = "door:qa-1";
    private const int InitialStallRations = 3;
    private const int InitialOwnedBandages = 2;
    private const int InitialInsideTorches = 2;
    private const float DoorWaitSeconds = 0.7f;

    private static readonly DebugRoomSpec TransitionRoom = new(
        "typed-transition-room",
        "Typed Transition Room",
        "Enclosed chamber split by a solid stone wall for verifying WanderingTypedGame space rebinding (#13418 R13418-1).",
        VoxelSurfaceMode.GreedyCubes,
        AllowEditing: false,
        () =>
        {
            DebugRoomBuilder room = new(20, 12, 20);
            room.AddEnclosedChamber(0, 0, 19, 19, BlockId.Stone, BlockId.Stone, 10);
            room.FillBox(1, 2, 10, 18, 8, 10, BlockId.Stone);
            return room.Build(spawnFeet: new Vector3(10f, 2f, 15.0f));
        });

    private readonly record struct ParityOutcome(
        bool ReachedStall,
        bool ReachedUnwatchedCrate,
        bool ReachedDoor,
        bool StallMinded,
        bool OwnedCrateMinded,
        bool PreventedWitnessedTake,
        bool WitnessRecordedAttempt,
        bool WitnessCalloutEmitted,
        int FinalPackRations,
        int FinalPackBandages,
        int FinalPackTorches,
        int FinalStallRations,
        int FinalOwnedCrateBandages,
        int FinalInsideCrateTorches,
        bool StolenBandageHasOwnerMark,
        bool DoorOpen,
        bool InsideCrateHiddenWhileShut,
        bool InsideCrateVisibleWhenOpen);

    private readonly record struct CourtyardLayout(
        Vector3 BaseFeet,
        Vector3 StallWorld,
        Vector3 UnwatchedCrateWorld,
        Vector3 DoorWorldFloor,
        Vector3 InsideCrateWorld,
        Vector3 KeeperWorld);

    internal static void OwnedItemAndDoorwayParityWithRepro()
    {
        ParityOutcome worldUseOutcome = RunWorldUsePath();
        ParityOutcome packScreenOutcome = RunPackScreenPath();
        (ParityOutcome blindOutcome, QaRepro capturedRepro) = RunBlindAgentPath();

        // 1. Verify exact three-path agreement on reach, permission, witnesses, door state, and final stock.
        AssertParity("WorldUse vs BlindAgent", worldUseOutcome, blindOutcome);
        AssertParity("PackScreen vs BlindAgent", packScreenOutcome, blindOutcome);

        // 2. Verify QaRepro JSON serialization, script export, and deterministic fresh-world Replay.
        string json = capturedRepro.ToJson();
        Check.That(json.Length > 0, "QaRepro.ToJson emitted non-empty JSON");
        QaRepro roundTripped = QaRepro.FromJson(json);
        Check.Equal(capturedRepro.Steps.Count, roundTripped.Steps.Count, "QaRepro.FromJson preserved step count");
        string script = roundTripped.ToScript();
        Check.That(script.Contains("inspect ", StringComparison.Ordinal), "QaRepro.ToScript includes inspect command");
        Check.That(script.Contains("take ration 1", StringComparison.Ordinal), "QaRepro.ToScript includes witnessed take");
        Check.That(script.Contains("take bandage 1", StringComparison.Ordinal), "QaRepro.ToScript includes unwitnessed owned take");
        Check.That(script.Contains("open ", StringComparison.Ordinal), "QaRepro.ToScript includes door open command");
        Check.That(script.Contains("take torch 1", StringComparison.Ordinal), "QaRepro.ToScript includes interior take");

        using ProductHarness replayHarness = new(enterClimbHall: false);
        _ = SetupCourtyardScenario(replayHarness);
        using WanderingQaRunner replayRunner = new(replayHarness, seed: "qa-courtyard-1");
        QaReplayResult replay = replayRunner.Replay(roundTripped);
        Check.That(replay.Matched,
            replay.FirstDiff is { } diff
                ? $"QaRepro.Replay diverged at step {diff.Step} ({diff.Command}) field '{diff.Difference}': expected={diff.Expected}, actual={diff.Actual}"
                : $"QaRepro.Replay had {replay.Violations.Count} violation(s): {string.Join(" | ", replay.Violations.Select(v => v.Message))}");
        Check.Equal(null, replay.FirstDiff, "QaRepro.Replay had zero observation/worldPrint diffs");
        Check.Equal(0, replay.Violations.Count, "QaRepro.Replay had zero Channel 2 oracle violations");
    }

    internal static void StaleReportBlindAgentWithoutGroundTruthLeakage()
    {
        const string HiddenCaravanId = "secret-caravan-alpha";
        const string PrivateGuardHolder = "person:private-guard";
        const string LiveHeadingSecret = "heading north";

        QaRepro? captured = null;
        string? selectedCommand = null;

        using (ProductHarness harness = new(enterClimbHall: false))
        {
            StaleReportLayout setup = SetupStaleReportScenario(harness, HiddenCaravanId, PrivateGuardHolder);

            using WanderingQaRunner runner = new(
                harness,
                seed: "qa-stale-report-1",
                extraThings: things => AddCandidateSites(harness, setup, things),
                extraActors: _ =>
                [
                    new QaActorTruth(HiddenCaravanId, "overworld", setup.HiddenLiveWorld),
                ],
                extraTruth: p => new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["hidden-caravan-id"] = HiddenCaravanId,
                    ["hidden-caravan-x"] = setup.LiveXToken,
                    ["hidden-caravan-z"] = setup.LiveZToken,
                    ["hidden-caravan-heading"] = LiveHeadingSecret,
                    ["player-world-feet"] = FormatVector3(p.ProbePlayer.WorldFeetPosition),
                });

            // 1. Zero-time observation carries BOTH SightingRecord dispatch and Noticing.Learned secondhand report.
            double playedBefore = runner.Game.Played;
            Observation start = runner.Observe();
            Observation peeked = runner.Peek();
            Check.Equal(playedBefore, runner.Game.Played, "Observe() and Peek() spend zero game time");
            Check.Equal(start.Reports.Count, peeked.Reports.Count, "Peek() matches Observe() reports");

            Reported? roadDispatch = start.Reports.FirstOrDefault(r =>
                string.Equals(r.Matter, "caravan", StringComparison.Ordinal)
                && string.Equals(r.Kind, "report", StringComparison.Ordinal));
            Check.That(roadDispatch is not null, "Channel 1 Observation.Reports includes ExpeditionRoads SightingRecord dispatch");
            Check.Equal("dispatch", roadDispatch!.Source, "dispatch report preserves Source");
            Check.Equal("scout", roadDispatch.BeganBy, "dispatch report preserves BeganBy originator");
            Check.Equal("read", roadDispatch.How, "dispatch report preserves How=read");
            Check.That(roadDispatch.AgeSeconds > 10.0, $"dispatch report carries non-zero age ({roadDispatch.AgeSeconds}s)");
            Check.That(roadDispatch.At is not null, "dispatch report includes bearing toward frozen stale spot");

            // Bearing points east toward the stale spot at the frozen distance (not north toward the hidden caravan!).
            Vector3 toStale = setup.StaleSpotWorld - setup.BaseFeet;
            Vector3 toHidden = setup.HiddenLiveWorld - setup.BaseFeet;
            double expectedStaleDistance = HorizontalDistance(setup.BaseFeet, setup.StaleSpotWorld);
            Check.That(toStale.X > 4f && MathF.Abs(toStale.Z) < 2f, "stale spot lies east of player");
            Check.That(toHidden.Z < -15f, "live hidden caravan lies far north of player");
            Check.Equal("east", roadDispatch.At!.Wind,
                $"dispatch bearing wind points east toward stale spot, not live hidden north spot (wind='{roadDispatch.At.Wind}', way='{roadDispatch.At.Way}', far={roadDispatch.At.Far})");
            Check.That(Math.Abs(roadDispatch.At.Far - expectedStaleDistance) <= 0.5d,
                $"dispatch bearing distance ({roadDispatch.At.Far:F2}m) matches frozen stale spot distance ({expectedStaleDistance:F2}m)");

            Reported? learnedReport = start.Reports.FirstOrDefault(r =>
                string.Equals(r.Matter, "salt-cart", StringComparison.Ordinal)
                && string.Equals(r.Source, "wayfarer", StringComparison.Ordinal));
            Check.That(learnedReport is not null, "Channel 1 Observation.Reports includes player Noticing.Learned report");
            Check.Equal("told", learnedReport!.How, "Noticing.Learned report preserves How=told");
            Check.That(learnedReport.AgeSeconds > 5.0, $"Noticing.Learned report carries non-zero age ({learnedReport.AgeSeconds}s)");

            // Channel 2 truth confirms the caravan is really far north and player starts at spawn (~6m from frozen spot).
            QaTruth startTruth = runner.Truth();
            Check.Equal(LiveHeadingSecret, startTruth.Extra["hidden-caravan-heading"], "Channel 2 knows live hidden caravan heading");
            Check.That(startTruth.Actors.Any(a => a.Id == HiddenCaravanId), "Channel 2 knows live hidden caravan actor");
            Check.That(HorizontalDistance(setup.BaseFeet, setup.StaleSpotWorld) >= 5.0d, "player starts away from the frozen report spot");

            // Strictly verify ZERO leakage of live hidden caravan or private guard knowledge into Channel 1 JSON.
            string startJson = start.ToJson();
            AssertZeroLeakage(startJson, HiddenCaravanId, setup.LiveXToken, setup.LiveZToken, LiveHeadingSecret, PrivateGuardHolder, "private-secret-deed");

            // 2. Blind policy selects destination strictly from Channel 1 Observation's report bearing & available 'go' targets
            //    (never hardcoding a landmark name, and disambiguating between multiple winds AND near-vs-far east targets!).
            AvailableAction chosenGo = SelectDestinationFromBlindReport(start, roadDispatch);
            selectedCommand = chosenGo.Command;

            QaStepResult walkToReport = runner.Run(chosenGo.Command, "req-follow-report");
            Check.Equal(RequestOutcome.Completed, walkToReport.Action.Request.Outcome, $"blind agent executed '{chosenGo.Command}'");
            Check.That(
                runner.Game.Outcome is string outcome
                && outcome.Contains("Arrived", StringComparison.Ordinal)
                && !outcome.Contains("blocked", StringComparison.OrdinalIgnoreCase)
                && !outcome.Contains("Stopped", StringComparison.OrdinalIgnoreCase),
                $"walk outcome confirms arrival rather than block/stop (outcome='{runner.Game.Outcome}')");
            Check.Equal(0, walkToReport.Violations.Count, "walking to reported spot has zero oracle violations");

            // Verify actual arrival near the frozen report spot via Channel 2 runner truth + distance assertions.
            QaTruth afterTruth = runner.Truth();
            QaActorTruth? playerTruth = afterTruth.Actors.FirstOrDefault(a => string.Equals(a.Id, WanderingNoticingIds.PlayerId, StringComparison.Ordinal));
            Check.That(playerTruth is not null, "Channel 2 QaTruth.Actors includes player position");
            Vector3 staleLocal = harness.Call(p => p.ProbeFrame.ToLocal(setup.StaleSpotWorld));
            double truthDistToFrozen = HorizontalDistance(playerTruth!.Feet, staleLocal);
            Vector3 actualWorldFeet = harness.Call(p => p.ProbePlayer.WorldFeetPosition);
            double worldDistToFrozen = HorizontalDistance(actualWorldFeet, setup.StaleSpotWorld);
            double worldDistFromSpawn = HorizontalDistance(actualWorldFeet, setup.BaseFeet);
            double worldDistToHidden = HorizontalDistance(actualWorldFeet, setup.HiddenLiveWorld);

            Check.That(worldDistFromSpawn >= 4.5d,
                $"player actually walked away from spawn (moved {worldDistFromSpawn:F2}m)");
            Check.That(truthDistToFrozen <= 1.25d && worldDistToFrozen <= 1.25d,
                $"player arrived near frozen report spot (runnerTruthDist={truthDistToFrozen:F2}m, worldDist={worldDistToFrozen:F2}m, chosen='{chosenGo.Command}')");
            Check.That(worldDistToHidden > 20.0d,
                $"player remained far from hidden live caravan ({worldDistToHidden:F2}m)");

            // Frozen report spot is empty — hidden caravan is NOT in Sees, Knows, or Actions.
            Observation atSpot = runner.Observe();
            Check.That(!atSpot.Sees.Any(s => s.Name.Contains("caravan", StringComparison.OrdinalIgnoreCase)),
                "hidden caravan is absent from Sees at the empty reported spot");
            Check.That(!atSpot.Actions.Any(a => a.Command.Contains("caravan", StringComparison.OrdinalIgnoreCase)),
                "no offered action references hidden caravan");
            AssertZeroLeakage(atSpot.ToJson(), HiddenCaravanId, setup.LiveXToken, setup.LiveZToken, LiveHeadingSecret, PrivateGuardHolder, "private-secret-deed");

            // 3. Refusals for probing the hidden target never leak its existence, position, or heading.
            QaStepResult lookHidden = runner.Run($"look {HiddenCaravanId}", "req-look-hidden");
            Check.Equal(RequestOutcome.Refused, lookHidden.Action.Request.Outcome, "look on hidden target refused");
            Check.Equal(RefusalKind.NothingByThatName, lookHidden.Action.Request.Refused?.Kind, "look refusal is player-blind NothingByThatName");
            AssertZeroLeakage(lookHidden.Action.Request.ToJson(), setup.LiveXToken, setup.LiveZToken, LiveHeadingSecret, PrivateGuardHolder, "private-secret-deed");

            QaStepResult goHidden = runner.Run($"go {HiddenCaravanId}", "req-go-hidden");
            Check.Equal(RequestOutcome.Refused, goHidden.Action.Request.Outcome, "go on hidden target refused");
            Check.Equal(RefusalKind.NothingByThatName, goHidden.Action.Request.Refused?.Kind, "go refusal is player-blind NothingByThatName");
            AssertZeroLeakage(goHidden.Action.Request.ToJson(), setup.LiveXToken, setup.LiveZToken, LiveHeadingSecret, PrivateGuardHolder, "private-secret-deed");

            Check.Equal(0, runner.Violations.Count, "stale report blind run passed all standard QA oracles");
            captured = runner.CaptureRepro();
        }

        // 4. Deterministic QaRepro JSON round-trip and Replay on a fresh world.
        Check.That(captured is not null && selectedCommand is not null, "captured stale-report QaRepro");
        QaRepro roundTripped = QaRepro.FromJson(captured!.ToJson());
        Check.That(roundTripped.ToScript().Contains(selectedCommand!, StringComparison.Ordinal),
            $"stale-report QaRepro script includes blind-selected '{selectedCommand}'");

        using ProductHarness replayHarness = new(enterClimbHall: false);
        StaleReportLayout replaySetup = SetupStaleReportScenario(replayHarness, HiddenCaravanId, PrivateGuardHolder);
        using WanderingQaRunner replayRunner = new(
            replayHarness,
            seed: "qa-stale-report-1",
            extraThings: things => AddCandidateSites(replayHarness, replaySetup, things),
            extraActors: _ => [new QaActorTruth(HiddenCaravanId, "overworld", replaySetup.HiddenLiveWorld)],
            extraTruth: p => new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["hidden-caravan-id"] = HiddenCaravanId,
                ["hidden-caravan-x"] = replaySetup.LiveXToken,
                ["hidden-caravan-z"] = replaySetup.LiveZToken,
                ["hidden-caravan-heading"] = LiveHeadingSecret,
                ["player-world-feet"] = FormatVector3(p.ProbePlayer.WorldFeetPosition),
            });
        QaReplayResult replay = replayRunner.Replay(roundTripped);
        Check.That(replay.Matched,
            replay.FirstDiff is { } diff
                ? $"stale-report QaRepro.Replay diverged at step {diff.Step} ({diff.Command}) field '{diff.Difference}': expected={diff.Expected}, actual={diff.Actual}"
                : $"stale-report QaRepro.Replay violations: {string.Join(" | ", replay.Violations.Select(v => v.Message))}");
        Check.Equal(0, replay.Violations.Count, "stale-report QaRepro.Replay had zero violations");
    }

    internal static void SpaceTransitionRefreshesOcclusionAndUseBindings()
    {
        const string OverworldCrateId = "crate:transition-overworld";
        const string RoomVisibleCrateId = "crate:transition-visible";
        const string RoomOccludedCrateId = "crate:transition-occluded";

        using ProductHarness harness = new(enterClimbHall: false);
        Vector3 overworldBase = default;
        Vector3 overworldCrateWorld = default;

        harness.Call(p =>
        {
            if (!p.ProbeCombat.IsRightStowed) p.ProbeCombat.ToggleWeaponReady();
            Vector3 feet = p.ProbePlayer.WorldFeetPosition;
            int bx = (int)Math.Floor(feet.X);
            int bz = (int)Math.Floor(feet.Z);
            int fy = (int)Math.Floor(p.ProbeTerrain.GroundAt(bx + 0.5d, bz + 0.5d));
            FlattenStoneArea(p, bx - 4, bx + 4, bz - 5, bz + 3, fy);
            overworldBase = new Vector3(bx + 0.5f, fy, bz + 0.5f);
            overworldCrateWorld = new Vector3(bx + 0.5f, fy, bz - 1.0f);
        });
        for (int i = 0; i < 6; i++) harness.Update();

        harness.Call(p =>
        {
            p.ProbePlayer.Teleport(overworldBase.X, overworldBase.Y + 0.95d, overworldBase.Z);
            p.ProbePlayer.LookTo(0d, 0d);
            p.ProbeThings.SpawnLooseObject(
                OverworldCrateId,
                WorldContainerKind.SupplyCrate,
                overworldCrateWorld.X, overworldCrateWorld.Y, overworldCrateWorld.Z,
                initialItems: [new SavedWorldItem(ItemCatalog.Bandage.Code, 2)],
                saveNow: false);
        });
        for (int i = 0; i < 4; i++) harness.Update();

        // Attach WanderingQaRunner in the OVERWORLD first.
        using WanderingQaRunner runner = new(harness, seed: "qa-space-transition-1");
        Observation overworldObs = runner.Observe();
        Check.Equal("overworld", overworldObs.Scene, "attached session starts in overworld");
        Check.That(overworldObs.Sees.Any(s => s.Name == "crate-1"), "attached session sees overworld crate-1 before transition");

        // Transition the SAME attached session into the separate debug room containing a visible and an occluded container.
        Vector3 visibleRoomPos = default;
        Vector3 occludedRoomPos = default;
        harness.Call(p =>
        {
            p.ProbePlayer.EnterDebugRoom(TransitionRoom);
            DebugRoomSession room = p.ProbePlayer.ActiveDebugRoom!;
            visibleRoomPos = room.ToSession(new Vector3(10f, 2f, 12.2f));
            occludedRoomPos = room.ToSession(new Vector3(10f, 2f, 8.0f));
            p.ProbePlayer.LookTo(0d, 0d);
            p.ProbeThings.SpawnLooseObject(
                RoomVisibleCrateId,
                WorldContainerKind.SupplyCrate,
                visibleRoomPos.X, visibleRoomPos.Y, visibleRoomPos.Z,
                initialItems: [new SavedWorldItem(ItemCatalog.Torch.Code, 2)],
                ephemeral: true,
                saveNow: false);
            p.ProbeThings.SpawnLooseObject(
                RoomOccludedCrateId,
                WorldContainerKind.SupplyCrate,
                occludedRoomPos.X, occludedRoomPos.Y, occludedRoomPos.Z,
                initialItems: [new SavedWorldItem(ItemCatalog.Ration.Code, 2)],
                ephemeral: true,
                saveNow: false);
        });
        runner.RecordStockCause("torch", 2, "spawned ephemeral debug-room visible crate");
        runner.RecordStockCause("ration", 2, "spawned ephemeral debug-room occluded crate");
        for (int i = 0; i < 4; i++) harness.Update();

        // Verify separate-space barriers occlude the behind-wall container while leaving the near one visible.
        harness.Call(p =>
        {
            Vector3 eye = p.ProbePlayer.LocalEyePosition;
            Check.That(!p.ProbeBarriers.Current.Stops(Reaching.Look, eye, visibleRoomPos + (Vector3.UnitY * 0.45f)),
                "separate-space barrier allows look to visible container");
            Check.That(p.ProbeBarriers.Current.Stops(Reaching.Look, eye, occludedRoomPos + (Vector3.UnitY * 0.45f)),
                "separate-space dividing wall blocks look to occluded container");
        });

        // Observe through the SAME attached session (NOT recreated!): must see ONLY the visible room crate, never the occluded one!
        Observation roomObs = runner.Observe();
        Check.Equal(TransitionRoom.Id, roomObs.Scene, "attached session scene updated to debug room");
        List<Shown> roomCrates = roomObs.Sees.Where(s => s.Name.StartsWith("crate-", StringComparison.Ordinal)).ToList();
        Check.Equal(1, roomCrates.Count,
            $"only the visible room container is seen after space transition; occluded container stays hidden (sees=[{string.Join(", ", roomObs.Sees.Select(s => $"{s.Name}@{s.At.Far:F1}m"))}])");
        Check.That(roomCrates[0].At.Far < 3.5d,
            $"visible room container is the near south-side crate ({roomCrates[0].At.Far:F2}m)");

        // Walk to, inspect, and take from the visible room container through the rebound WalkGround/Uses/UseKey/Search/UseActions!
        int torchesBefore = harness.Call(p => p.ProbeInventory.Count(ItemCatalog.Torch));
        QaStepResult goRoomCrate = runner.Run($"go {roomCrates[0].Name}", "req-room-go");
        Check.Equal(RequestOutcome.Completed, goRoomCrate.Action.Request.Outcome, "walking to separate-space visible container succeeds inside the room");
        Check.Equal(TransitionRoom.Id, runner.Observe().Scene, "walking inside separate space kept player in the debug room");
        QaStepResult inspectRoom = runner.Run($"inspect {roomCrates[0].Name}", "req-room-inspect");
        Check.Equal(RequestOutcome.Completed, inspectRoom.Action.Request.Outcome, "inspecting separate-space visible container succeeds through rebound Uses");
        Check.Equal(FocusState.OnScreen("pack"), runner.Observe().Focus, "inspecting separate-space container opens pack screen");

        QaStepResult takeRoomTorch = runner.Run("take torch 1", "req-room-take-torch");
        Check.Equal(RequestOutcome.Completed, takeRoomTorch.Action.Request.Outcome, "taking 1 torch from separate-space container succeeds");
        Check.Equal(torchesBefore + 1, harness.Call(p => p.ProbeInventory.Count(ItemCatalog.Torch)), "player pack received 1 torch from room crate");
        Check.Equal(1, harness.Call(p => ContainerCount(p, RoomVisibleCrateId, ItemCatalog.Torch)), "visible room crate decreased to 1 torch");
        Check.Equal(2, harness.Call(p => ContainerCount(p, RoomOccludedCrateId, ItemCatalog.Ration)), "occluded room crate remained untouched");
        Check.Equal(RequestOutcome.Completed, runner.Run("close", "req-room-close").Action.Request.Outcome, "closed room crate screen");

        // Return to the overworld on the SAME attached session and verify overworld bindings & container inspection resume cleanly.
        harness.Call(p =>
        {
            p.ProbePlayer.ReturnFromSeparateSpace();
            if (!p.ProbeCombat.IsRightStowed) p.ProbeCombat.ToggleWeaponReady();
            p.ProbePlayer.Teleport(overworldBase.X, overworldBase.Y + 0.95d, overworldBase.Z);
            p.ProbePlayer.LookTo(0d, 0d);
        });
        runner.RecordStockCause("torch", -1, "left ephemeral debug-room visible crate behind");
        runner.RecordStockCause("ration", -2, "left ephemeral debug-room occluded crate behind");
        for (int i = 0; i < 4; i++) harness.Update();

        Observation returnedObs = runner.Observe();
        Check.Equal("overworld", returnedObs.Scene, "attached session scene returned to overworld");
        Check.That(returnedObs.Sees.Any(s => s.Name == "crate-1"), "overworld crate-1 is visible again after return");

        int bandagesBefore = harness.Call(p => p.ProbeInventory.Count(ItemCatalog.Bandage));
        Check.Equal(RequestOutcome.Completed, runner.Run("inspect crate-1", "req-overworld-inspect").Action.Request.Outcome, "rebound overworld inspect succeeds");
        Check.Equal(RequestOutcome.Completed, runner.Run("take bandage 1", "req-overworld-take").Action.Request.Outcome, "rebound overworld take succeeds");
        Check.Equal(bandagesBefore + 1, harness.Call(p => p.ProbeInventory.Count(ItemCatalog.Bandage)), "player pack received 1 bandage from overworld crate");
        Check.Equal(RequestOutcome.Completed, runner.Run("close", "req-overworld-close").Action.Request.Outcome, "closed overworld crate screen");
        Check.Equal(0, runner.Violations.Count,
            $"space transition run passed all QaOracles.Standard (violations={string.Join(" | ", runner.Violations.Select(v => v.Message))})");
    }

    internal static void ScreenFocusHoldsAndStalledTimedCommands()
    {
        const string FocusCrateId = "crate:focus-holds";

        using ProductHarness harness = new(enterClimbHall: false);
        Vector3 baseFeet = default;

        harness.Call(p =>
        {
            if (!p.ProbeCombat.IsRightStowed) p.ProbeCombat.ToggleWeaponReady();
            Vector3 feet = p.ProbePlayer.WorldFeetPosition;
            int bx = (int)Math.Floor(feet.X);
            int bz = (int)Math.Floor(feet.Z);
            int fy = (int)Math.Floor(p.ProbeTerrain.GroundAt(bx + 0.5d, bz + 0.5d));
            FlattenStoneArea(p, bx - 3, bx + 3, bz - 4, bz + 3, fy);
            baseFeet = new Vector3(bx + 0.5f, fy, bz + 0.5f);
        });
        for (int i = 0; i < 6; i++) harness.Update();

        harness.Call(p =>
        {
            p.ProbePlayer.Teleport(baseFeet.X, baseFeet.Y + 0.95d, baseFeet.Z);
            // Angle slightly east of crate-1 (still in view) so any illicit turn-toward-target on `deal crate-1` measurably changes yaw.
            p.ProbePlayer.LookTo(0.35d, 0d);
            p.ProbeThings.SpawnLooseObject(
                FocusCrateId,
                WorldContainerKind.SupplyCrate,
                baseFeet.X, baseFeet.Y, baseFeet.Z - 1.35f,
                initialItems: [new SavedWorldItem(ItemCatalog.Ration.Code, 2)],
                saveNow: false);
        });
        for (int i = 0; i < 4; i++) harness.Update();

        using WanderingQaRunner runner = new(harness, seed: "qa-focus-holds-1");

        // 1. World map focus: AcceptsWorldActions == false -> turn east, wait, deal crate-1, and world-targeted verbs
        //    MUST be unavailable/refused and leave player facing AND use-menu state completely unchanged (#13418 R13418-2, R13418-5)!
        harness.Call(p => p.ProbeSetMapOpen(true));
        Observation mapObs = runner.Observe();
        Check.Equal((InputFocusMode.Screen, "map", false), (mapObs.Focus.Mode, mapObs.Focus.Screen, mapObs.Focus.AcceptsWorldActions),
            "map focus reports Screen('map') with AcceptsWorldActions=false");
        Check.That(mapObs.Sees.Any(s => s.Name == "crate-1"), "crate-1 is in view at a non-zero yaw offset before map tests");
        AvailableAction? turnEastOnMap = mapObs.Actions.FirstOrDefault(a => a.Command == "turn east");
        Check.That(turnEastOnMap is null || !turnEastOnMap.Available,
            $"turn east must NOT be available under map focus (found={turnEastOnMap})");
        AvailableAction? inspectOnMap = mapObs.Actions.FirstOrDefault(a => a.Command == "inspect crate-1");
        Check.That(inspectOnMap is null || !inspectOnMap.Available,
            $"inspect crate-1 must NOT be available under map focus (found={inspectOnMap})");
        AvailableAction? dealOnMap = mapObs.Actions.FirstOrDefault(a => a.Command == "deal crate-1");
        Check.That(dealOnMap is null || !dealOnMap.Available,
            $"deal crate-1 must NOT be offered as available under map focus (found={dealOnMap})");
        Check.That(harness.Call(_ => runner.Game.Actions.WouldRefuse(new Asked("deal", "crate-1")) is not null),
            "Actions.WouldRefuse refuses 'deal crate-1' under map focus");
        Check.That(harness.Call(_ => runner.Game.Actions.WouldRefuse(new Asked("use", "crate-1")) is not null),
            "Actions.WouldRefuse refuses 'use crate-1' under map focus");
        Check.That(harness.Call(_ => runner.Game.Actions.WouldRefuse(new Asked("pack")) is not null),
            "Actions.WouldRefuse refuses 'pack' under map focus");

        float yawBeforeMap = harness.Call(p => p.ProbePlayer.YawRadians);
        Check.That(MathF.Abs(yawBeforeMap) > 0.2f, $"player starts angled off crate-1 (yaw={yawBeforeMap:F4})");
        Check.That(harness.Call(p => !p.ProbeThings.IsUseMenuOpen && p.ProbeThings.UseKey.Showing is null),
            "use-menu is closed before map-focus commands");

        QaStepResult mapDeal = runner.Run("deal crate-1", "req-map-deal");
        Check.Equal(RequestOutcome.Refused, mapDeal.Action.Request.Outcome, "deal crate-1 refused while map is open");
        float yawAfterMapDeal = harness.Call(p => p.ProbePlayer.YawRadians);
        Check.That(MathF.Abs(yawAfterMapDeal - yawBeforeMap) < 1e-4f,
            $"deal crate-1 did NOT change player yaw while map is open (before={yawBeforeMap:F4}, after={yawAfterMapDeal:F4})");
        Check.That(harness.Call(p => !p.ProbeThings.IsUseMenuOpen && p.ProbeThings.UseKey.Showing is null && p.ProbeThings.UseKey.Shown.Count == 0),
            "deal crate-1 left use-menu state completely unchanged while map is open");
        Check.Equal(null, runner.Game.Offered, "refused deal crate-1 under map focus left Game.Offered null");

        QaStepResult mapUse = runner.Run("use crate-1", "req-map-use");
        Check.Equal(RequestOutcome.Refused, mapUse.Action.Request.Outcome, "use crate-1 refused while map is open");
        QaStepResult mapInspect = runner.Run("inspect crate-1", "req-map-inspect");
        Check.Equal(RequestOutcome.Refused, mapInspect.Action.Request.Outcome, "inspect crate-1 refused while map is open");
        QaStepResult mapPack = runner.Run("pack", "req-map-pack");
        Check.Equal(RequestOutcome.Refused, mapPack.Action.Request.Outcome, "pack refused while map is open");
        Check.That(!runner.Game.Search.IsOpen, "refused pack/inspect left Search closed while map is open");
        Check.That(harness.Call(p => !p.ProbeThings.IsUseMenuOpen && p.ProbeThings.UseKey.Showing is null),
            "world-targeted verbs left use-menu closed while map is open");

        QaStepResult mapTurn = runner.Run("turn east", "req-map-turn");
        Check.Equal(RequestOutcome.Refused, mapTurn.Action.Request.Outcome, "turn east refused while map is open");
        float yawAfterMap = harness.Call(p => p.ProbePlayer.YawRadians);
        Check.That(MathF.Abs(yawAfterMap - yawBeforeMap) < 1e-4f,
            $"player yaw did not change while map is open (before={yawBeforeMap:F4}, after={yawAfterMap:F4})");
        QaStepResult mapWait = runner.Run("wait 1", "req-map-wait");
        Check.Equal(RequestOutcome.Refused, mapWait.Action.Request.Outcome, "wait 1 refused cleanly while map is open");
        Check.That(!harness.Call(_ => runner.StepOnceInCall()), "StepOnceInCall signals stalled (false) while map is open");
        harness.Call(p => p.ProbeSetMapOpen(false));

        // 2. Built title screen: timed commands like wait 1 MUST return cleanly without hanging, and deal/world verbs stay refused!
        harness.Call(p => p.ProbeReturnToTitle());
        Check.That(harness.Call(p => p.ProbeWorldBuilt && p.ProbeOnTitle), "product is on built title screen");
        Observation titleObs = runner.Observe();
        Check.Equal((InputFocusMode.Screen, "title", false), (titleObs.Focus.Mode, titleObs.Focus.Screen, titleObs.Focus.AcceptsWorldActions),
            "built title screen reports Screen('title') with AcceptsWorldActions=false");
        double playedBeforeTitle = runner.Game.Played;
        QaStepResult titleWait = runner.Run("wait 1", "req-title-wait");
        Check.Equal(RequestOutcome.Refused, titleWait.Action.Request.Outcome, "wait 1 refused cleanly on built title screen");
        Check.Equal(playedBeforeTitle, runner.Game.Played, "wait 1 on built title screen spent zero game time");
        QaStepResult titleTurn = runner.Run("turn east", "req-title-turn");
        Check.Equal(RequestOutcome.Refused, titleTurn.Action.Request.Outcome, "turn east refused on built title screen");
        QaStepResult titleDeal = runner.Run("deal crate-1", "req-title-deal");
        Check.Equal(RequestOutcome.Refused, titleDeal.Action.Request.Outcome, "deal crate-1 refused on built title screen");
        Check.That(harness.Call(p => !p.ProbeThings.IsUseMenuOpen && p.ProbeThings.UseKey.Showing is null),
            "deal crate-1 left use-menu closed on built title screen");
        Check.That(!harness.Call(_ => runner.StepOnceInCall()), "StepOnceInCall signals stalled (false) on built title screen");
        harness.Call(p => p.ProbeEnterPlay());

        // 3. Paused screen: timed commands like wait 1, world commands, and deal return cleanly without hanging or mutating state!
        harness.Call(p => p.ProbeSetPaused(true));
        Observation pauseObs = runner.Observe();
        Check.Equal((InputFocusMode.Modal, "paused", false), (pauseObs.Focus.Mode, pauseObs.Focus.Screen, pauseObs.Focus.AcceptsWorldActions),
            "paused screen reports Modal('paused') with AcceptsWorldActions=false");
        double playedBeforePause = runner.Game.Played;
        QaStepResult pauseWait = runner.Run("wait 1", "req-pause-wait");
        Check.Equal(RequestOutcome.Refused, pauseWait.Action.Request.Outcome, "wait 1 refused cleanly while paused");
        Check.Equal(playedBeforePause, runner.Game.Played, "wait 1 while paused spent zero game time");
        QaStepResult pauseTurn = runner.Run("turn east", "req-pause-turn");
        Check.Equal(RequestOutcome.Refused, pauseTurn.Action.Request.Outcome, "turn east refused while paused");
        QaStepResult pauseDeal = runner.Run("deal crate-1", "req-pause-deal");
        Check.Equal(RequestOutcome.Refused, pauseDeal.Action.Request.Outcome, "deal crate-1 refused while paused");
        Check.That(harness.Call(p => !p.ProbeThings.IsUseMenuOpen && p.ProbeThings.UseKey.Showing is null),
            "deal crate-1 left use-menu closed while paused");
        Check.That(!harness.Call(_ => runner.StepOnceInCall()), "StepOnceInCall signals stalled (false) while paused");
        harness.Call(p => p.ProbeSetPaused(false));

        // 4. Stalled in-flight timed command: begin wait 1 in live play, then enter paused / title mid-flight -> StepOnceInCall stops cleanly!
        harness.Call(_ => runner.Agent.Begin("wait 1", "req-inflight-pause"));
        Check.That(runner.Agent.UnderWay, "wait 1 began under live play");
        harness.Call(p => p.ProbeSetPaused(true));
        harness.Call(_ => runner.Agent.Go(10, runner.StepOnceInCall));
        Check.That(!runner.Agent.UnderWay, "in-flight wait 1 ended cleanly when paused stalled Product.Update");
        _ = harness.Call(_ => runner.Agent.Finish());
        harness.Call(p => p.ProbeSetPaused(false));

        harness.Call(_ => runner.Agent.Begin("wait 1", "req-inflight-title"));
        Check.That(runner.Agent.UnderWay, "second wait 1 began under live play");
        harness.Call(p => p.ProbeReturnToTitle());
        harness.Call(_ => runner.Agent.Go(10, runner.StepOnceInCall));
        Check.That(!runner.Agent.UnderWay, "in-flight wait 1 ended cleanly when built title screen stalled Product.Update");
        _ = harness.Call(_ => runner.Agent.Finish());
        harness.Call(p => p.ProbeEnterPlay());

        // 5. Pack screen focus: preserves valid pack/container actions while blocking world actions like turn east & world-targeted uses!
        Check.Equal(RequestOutcome.Completed, runner.Run("inspect crate-1", "req-focus-inspect").Action.Request.Outcome, "opened crate-1");
        Observation packObs = runner.Observe();
        Check.Equal((InputFocusMode.Screen, "pack", false), (packObs.Focus.Mode, packObs.Focus.Screen, packObs.Focus.AcceptsWorldActions),
            "open crate reports Screen('pack') with AcceptsWorldActions=false");
        AvailableAction? turnEastOnPack = packObs.Actions.FirstOrDefault(a => a.Command == "turn east");
        Check.That(turnEastOnPack is null || !turnEastOnPack.Available, "turn east is unavailable while pack screen is open");
        AvailableAction? inspectOnPack = packObs.Actions.FirstOrDefault(a => a.Command == "inspect crate-1");
        Check.That(inspectOnPack is null || !inspectOnPack.Available, "world-targeted inspect crate-1 is unavailable while pack screen is open");
        float yawBeforePack = harness.Call(p => p.ProbePlayer.YawRadians);
        Check.Equal(RequestOutcome.Refused, runner.Run("turn east", "req-pack-turn").Action.Request.Outcome, "turn east refused while pack screen is open");
        Check.Equal(RequestOutcome.Refused, runner.Run("deal crate-1", "req-pack-deal").Action.Request.Outcome, "deal crate-1 refused while pack screen is open");
        Check.That(MathF.Abs(harness.Call(p => p.ProbePlayer.YawRadians) - yawBeforePack) < 1e-4f, "player yaw unchanged under pack screen");
        Check.That(harness.Call(p => !p.ProbeThings.IsUseMenuOpen), "deal crate-1 did not open use-menu under pack screen");

        AvailableAction? takeRationOnPack = packObs.Actions.FirstOrDefault(a => a.Command.Equals("take ration", StringComparison.OrdinalIgnoreCase));
        Check.That(takeRationOnPack is { Available: true }, "valid pack/container action 'take ration' remains available under pack screen");
        int rationsBefore = harness.Call(p => p.ProbeInventory.Count(ItemCatalog.Ration));
        Check.Equal(RequestOutcome.Completed, runner.Run("take ration 1", "req-pack-take").Action.Request.Outcome, "take ration 1 succeeds under pack screen");
        Check.Equal(rationsBefore + 1, harness.Call(p => p.ProbeInventory.Count(ItemCatalog.Ration)), "player pack received ration");
        Check.Equal(RequestOutcome.Completed, runner.Run("close", "req-pack-close").Action.Request.Outcome, "close screen succeeded");

        // 6. Back in World focus: deal crate-1 works normally and opens use-menu, close returns to World, and turn east rotates the player!
        Check.Equal(InputFocusMode.World, runner.Observe().Focus.Mode, "returned to World focus");
        Check.Equal(RequestOutcome.Completed, runner.Run("deal crate-1", "req-world-deal").Action.Request.Outcome, "deal crate-1 succeeds in World focus");
        Check.That(harness.Call(p => p.ProbeThings.IsUseMenuOpen && p.ProbeThings.UseKey.Showing == FocusCrateId),
            "deal crate-1 opened use-menu in World focus");
        Check.Equal((InputFocusMode.Screen, "use-menu", false),
            (runner.Observe().Focus.Mode, runner.Observe().Focus.Screen, runner.Observe().Focus.AcceptsWorldActions),
            "deal crate-1 switches Focus to Screen('use-menu')");
        Check.Equal(RequestOutcome.Refused, runner.Run("turn east", "req-usemenu-turn").Action.Request.Outcome, "turn east refused while use-menu is open");
        Check.Equal(RequestOutcome.Completed, runner.Run("close", "req-usemenu-close").Action.Request.Outcome, "close closes use-menu cleanly");
        Check.That(harness.Call(p => !p.ProbeThings.IsUseMenuOpen), "use-menu closed after close");
        Check.Equal(InputFocusMode.World, runner.Observe().Focus.Mode, "returned to World focus after closing use-menu");

        Check.Equal(RequestOutcome.Completed, runner.Run("turn east", "req-world-turn").Action.Request.Outcome, "turn east succeeds in World focus");
        Check.That(MathF.Abs(harness.Call(p => p.ProbePlayer.YawRadians) - (MathF.PI * 0.5f)) < 0.05f, "player rotated east in World focus");
        Check.Equal(0, runner.Violations.Count,
            $"focus/holds run passed all QaOracles.Standard (violations={string.Join(" | ", runner.Violations.Select(v => v.Message))})");

        // 7. Courtyard regression proof (#13418 R13418-2, R13418-5): after `go door-1`, `pack` -> `open door-1`
        //    must be unavailable/refused and keep door-1 shut while own-pack, open-container, and `close` still work.
        VerifyCourtyardPackFocusBlocksWorldUses();
    }

    private static void VerifyCourtyardPackFocusBlocksWorldUses()
    {
        using ProductHarness harness = new(enterClimbHall: false);
        _ = SetupCourtyardScenario(harness);
        Check.That(harness.Call(p => p.ProbeInventory.Held().Count > 0), "player starts with items in own pack");

        using WanderingQaRunner runner = new(harness, seed: "qa-courtyard-pack-focus-1");

        // Walk to door-1 and confirm open door-1 IS offered in World focus while door is shut.
        Check.Equal(RequestOutcome.Completed, runner.Run("go door-1", "req-pf-go-door").Action.Request.Outcome, "walked to door-1");
        Observation atDoorWorld = runner.Observe();
        Check.Equal(InputFocusMode.World, atDoorWorld.Focus.Mode, "at door-1 in World focus");
        Check.That(atDoorWorld.Actions.Any(a => a.Command == "open door-1" && a.Available),
            "open door-1 is available in World focus before opening pack");
        Check.That(harness.Call(p => !p.ProbeThings.IsDoorOpen(DoorId)), "door-1 starts shut");

        // Open own pack -> Focus becomes Screen('pack') with AcceptsWorldActions=false.
        Check.Equal(RequestOutcome.Completed, runner.Run("pack", "req-pf-open-pack").Action.Request.Outcome, "pack command succeeded");
        Observation atDoorPack = runner.Observe();
        Check.Equal((InputFocusMode.Screen, "pack", false),
            (atDoorPack.Focus.Mode, atDoorPack.Focus.Screen, atDoorPack.Focus.AcceptsWorldActions),
            "pack command switches Focus to Screen('pack') with AcceptsWorldActions=false");

        // World-targeted uses MUST NOT be available under pack focus!
        AvailableAction? openDoorOnPack = atDoorPack.Actions.FirstOrDefault(a => a.Command == "open door-1");
        Check.That(openDoorOnPack is null || !openDoorOnPack.Available,
            $"open door-1 must NOT be offered as available under pack focus (found={openDoorOnPack})");
        Check.That(harness.Call(_ => runner.Game.Actions.WouldRefuse(new Asked("open", "door-1")) is not null),
            "Actions.WouldRefuse refuses 'open door-1' under pack focus");
        Check.That(harness.Call(_ => runner.Game.Actions.WouldRefuse(new Asked("deal", "door-1")) is not null),
            "Actions.WouldRefuse refuses 'deal door-1' under pack focus");
        Check.That(harness.Call(_ => runner.Game.Actions.WouldRefuse(new Asked("use", "door-1")) is not null),
            "Actions.WouldRefuse refuses 'use door-1' under pack focus");

        // Issuing `open door-1` (and `deal door-1`) under pack focus MUST be refused and leave door-1 shut!
        QaStepResult openUnderPack = runner.Run("open door-1", "req-pf-open-door-refused");
        Check.Equal(RequestOutcome.Refused, openUnderPack.Action.Request.Outcome, "open door-1 refused under pack focus");
        Check.That(harness.Call(p => !p.ProbeThings.IsDoorOpen(DoorId)), "door-1 stayed shut after refused open under pack focus");
        QaStepResult dealUnderPack = runner.Run("deal door-1", "req-pf-deal-door-refused");
        Check.Equal(RequestOutcome.Refused, dealUnderPack.Action.Request.Outcome, "deal door-1 refused under pack focus");
        Check.That(harness.Call(p => !p.ProbeThings.IsUseMenuOpen), "use-menu stayed closed after refused deal under pack focus");

        // Own-pack screen operations (`pack` and `close`) MUST remain offered and functional under pack focus!
        AvailableAction? closeOffer = atDoorPack.Actions.FirstOrDefault(a => a.Command == "close");
        Check.That(closeOffer is { Available: true }, "close remains available under pack focus");
        Check.That(harness.Call(_ => runner.Game.Actions.WouldRefuse(new Asked("pack")) is null),
            "Actions.WouldRefuse permits 'pack' under pack focus");
        Check.Equal(RequestOutcome.Completed, runner.Run("pack", "req-pf-pack-again").Action.Request.Outcome, "pack remains usable under pack focus");
        Check.That(runner.Game.Search.IsOpen && runner.Game.Search.Own.Count > 0, "own pack remains open with carried items visible");
        Check.Equal(RequestOutcome.Completed, runner.Run("close", "req-pf-close-pack").Action.Request.Outcome, "close exits pack focus cleanly");
        Check.Equal(InputFocusMode.World, runner.Observe().Focus.Mode, "Focus returned to World after close");

        // Walk to crate-1, inspect it (open-container pack focus): world-targeted uses stay refused while open-container `take`, own-pack `put`, & `close` work!
        Check.Equal(RequestOutcome.Completed, runner.Run("go crate-1", "req-pf-go-crate").Action.Request.Outcome, "walked to crate-1");
        Check.Equal(RequestOutcome.Completed, runner.Run("inspect crate-1", "req-pf-inspect-crate").Action.Request.Outcome, "inspected crate-1");
        Observation containerPack = runner.Observe();
        Check.Equal((InputFocusMode.Screen, "pack", false),
            (containerPack.Focus.Mode, containerPack.Focus.Screen, containerPack.Focus.AcceptsWorldActions),
            "inspect crate-1 enters Screen('pack')");
        AvailableAction? inspectAgain = containerPack.Actions.FirstOrDefault(a => a.Command == "inspect crate-1");
        Check.That(inspectAgain is null || !inspectAgain.Available, "world-targeted inspect crate-1 is unavailable while container pack screen is open");
        Check.Equal(RequestOutcome.Refused, runner.Run("inspect crate-1", "req-pf-re-inspect-refused").Action.Request.Outcome,
            "world-targeted inspect crate-1 is refused while container pack screen is open");
        AvailableAction? takeBandageOffer = containerPack.Actions.FirstOrDefault(a =>
            a.Command.Equals("take bandage", StringComparison.OrdinalIgnoreCase));
        Check.That(takeBandageOffer is { Available: true }, "open-container portion action 'take bandage' remains available under pack focus");
        int bandagesBefore = harness.Call(p => p.ProbeInventory.Count(ItemCatalog.Bandage));
        Check.Equal(RequestOutcome.Completed, runner.Run("take bandage 1", "req-pf-take-bandage").Action.Request.Outcome,
            "open-container portion action 'take bandage 1' succeeds under pack focus");
        Check.Equal(bandagesBefore + 1, harness.Call(p => p.ProbeInventory.Count(ItemCatalog.Bandage)), "player pack received bandage");

        Observation afterTakePack = runner.Observe();
        AvailableAction? putOwnOffer = afterTakePack.Actions.FirstOrDefault(a =>
            a.Available && string.Equals(a.Verb, "put", StringComparison.OrdinalIgnoreCase) && a.Choice is not null);
        Check.That(putOwnOffer is not null,
            $"own-pack portion action 'put <item>' remains available under pack focus (actions=[{string.Join(", ", afterTakePack.Actions.Where(a => a.Available).Select(a => a.Command))}])");
        Check.Equal(RequestOutcome.Completed, runner.Run($"put {putOwnOffer!.Choice} 1", "req-pf-put-own").Action.Request.Outcome,
            $"own-pack portion action 'put {putOwnOffer.Choice} 1' succeeds under pack focus");
        Check.Equal(RequestOutcome.Completed, runner.Run("close", "req-pf-close-crate").Action.Request.Outcome, "close exits container pack screen");

        // Back in World focus, walking back to door-1 and opening it succeeds!
        Check.Equal(RequestOutcome.Completed, runner.Run("go door-1", "req-pf-return-door").Action.Request.Outcome, "returned to door-1");
        Check.Equal(RequestOutcome.Completed, runner.Run("open door-1", "req-pf-open-door-world").Action.Request.Outcome, "open door-1 succeeds in World focus");
        Check.Equal(RequestOutcome.Completed, runner.Run(string.Create(CultureInfo.InvariantCulture, $"wait {DoorWaitSeconds:0.0}"), "req-pf-wait-door").Action.Request.Outcome,
            "waited for door swing");
        Check.That(harness.Call(p => p.ProbeThings.IsDoorOpen(DoorId)), "door-1 opened once back in World focus");
        Check.Equal(0, runner.Violations.Count,
            $"courtyard pack-focus run passed all QaOracles.Standard (violations={string.Join(" | ", runner.Violations.Select(v => v.Message))})");
    }

    private static ParityOutcome RunWorldUsePath()
    {
        using ProductHarness harness = new(enterClimbHall: false);
        CourtyardLayout layout = SetupCourtyardScenario(harness);
        using WanderingQaRunner qa = new(harness, seed: "qa-courtyard-worlduse");
        List<string> callouts = [];

        bool reachedStall = false;
        bool reachedOwnedCrate = false;
        bool reachedDoor = false;
        bool stallMinded = false;
        bool ownedCrateMinded = false;
        bool preventedWitnessedTake = false;
        bool insideHiddenWhileShut = false;
        bool insideVisibleWhenOpen = false;
        int packRationsBefore = 0;

        Check.Equal(0, qa.CheckInvariants("worlduse-initial").Count, "WorldUse initial state passed QaOracles.Standard");

        harness.Call(p =>
        {
            p.ProbeThings.OnWitnessCallout += (_, _, _, line) => callouts.Add(line);
            packRationsBefore = p.ProbeInventory.Count(ItemCatalog.Ration);

            // Verify interior crate is hidden behind solid stone wall + shut door before opening.
            Vector3 eye = p.ProbePlayer.LocalEyePosition;
            Vector3 insideLocal = p.ProbeFrame.ToLocal(layout.InsideCrateWorld) + (Vector3.UnitY * 0.45f);
            insideHiddenWhileShut = p.ProbeBarriers.Current.Stops(Reaching.Look, eye, insideLocal);

            // 1. Move beside watched stall and check reach + minded + prevented take via real Pointing/Uses.
            PlacePlayerFacing(p, layout.StallWorld + new Vector3(0f, 0f, 1.15f), layout.StallWorld + (Vector3.UnitY * 0.45f));
            reachedStall = p.ProbeThings.Pointing.At?.Id == StallId
                && p.ProbeThings.Pointing.Offered.Any(u => u.Verb.Name == WorldThingsModule.InspectVerb.Name && u.WhyNot is null);
            Check.That(p.ProbeThings.TryGetContainerHolds(StallId, out HoldsThings? stallHolds) && stallHolds is not null,
                "WorldUse found stall holds");
            List<Use> stallUses = [];
            p.ProbeThings.Things.TryGet(StallId, out Usable stallUsable);
            p.ProbeThings.Uses.Of(p.ProbeThings.PlayerActor, in stallUsable, stallUses, new Portion(stallHolds!.Lots[0], 1UL));
            Use takeStall = stallUses.First(u => u.Verb.Name == WorldThingsModule.TakeVerb.Name);
            stallMinded = takeStall.Minded;
            Refusal? begin = p.ProbeThings.Uses.Begin(p.ProbeThings.PlayerActor, StallId, WorldThingsModule.TakeVerb.Name, new Portion(stallHolds.Lots[0], 1UL));
            Check.Equal(null, begin, "WorldUse timed minded take began on watched stall");
        });
        for (int i = 0; i < 45; i++) harness.Update();
        Check.Equal(0, qa.CheckInvariants("worlduse-after-witnessed-take").Count, "WorldUse after witnessed stall take passed QaOracles.Standard");

        harness.Call(p =>
        {
            preventedWitnessedTake = p.ProbeInventory.Count(ItemCatalog.Ration) == packRationsBefore;

            // 2. Move beside unwitnessed owned crate (behind witness's back) and take 1 bandage via real Uses.
            PlacePlayerFacing(p, layout.UnwatchedCrateWorld + new Vector3(0f, 0f, 1.15f), layout.UnwatchedCrateWorld + (Vector3.UnitY * 0.45f));
            reachedOwnedCrate = p.ProbeThings.Pointing.At?.Id == UnwatchedCrateId
                && p.ProbeThings.Pointing.Offered.Any(u => u.Verb.Name == WorldThingsModule.InspectVerb.Name && u.WhyNot is null);
            Check.That(p.ProbeThings.TryGetContainerHolds(UnwatchedCrateId, out HoldsThings? crateHolds) && crateHolds is not null,
                "WorldUse found unwatched owned crate holds");
            List<Use> crateUses = [];
            p.ProbeThings.Things.TryGet(UnwatchedCrateId, out Usable crateUsable);
            p.ProbeThings.Uses.Of(p.ProbeThings.PlayerActor, in crateUsable, crateUses, new Portion(crateHolds!.Lots[0], 1UL));
            Use takeCrate = crateUses.First(u => u.Verb.Name == WorldThingsModule.TakeVerb.Name);
            ownedCrateMinded = takeCrate.Minded;
            Refusal? beginCrate = p.ProbeThings.Uses.Begin(p.ProbeThings.PlayerActor, UnwatchedCrateId, WorldThingsModule.TakeVerb.Name, new Portion(crateHolds.Lots[0], 1UL));
            Check.Equal(null, beginCrate, "WorldUse timed minded take began on unwatched owned crate");
        });
        for (int i = 0; i < 45; i++) harness.Update();
        Check.Equal(0, qa.CheckInvariants("worlduse-after-owned-crate-take").Count, "WorldUse after unwitnessed owned crate take passed QaOracles.Standard");

        // 3. Walk up to door, check reach, tap UseKey to open, wait for swing, walk through doorway with normal movement, and take 1 torch.
        harness.Call(p =>
        {
            Vector3 doorCenter = layout.DoorWorldFloor + (Vector3.UnitY * 1.0f);
            PlacePlayerFacing(p, layout.DoorWorldFloor + new Vector3(0f, 0f, 1.15f), doorCenter);
            reachedDoor = p.ProbeThings.Pointing.At?.Id == DoorId
                && p.ProbeThings.Pointing.Offered.Any(u => u.Verb.Name == WorldThingsModule.OpenVerb.Name && u.WhyNot is null && !u.Minded);
            Vector3 eye = p.ProbePlayer.LocalEyePosition;
            Vector3 fwd = Vector3.Normalize(p.ProbeFrame.ToLocal(doorCenter) - eye);
            p.ProbeThings.StepUseKey(true, 0.02f, eye, fwd);
            p.ProbeThings.StepUseKey(false, 0.02f, eye, fwd);
        });
        for (int i = 0; i < 45; i++) harness.Update();
        Check.Equal(0, qa.CheckInvariants("worlduse-after-door-open").Count, "WorldUse after door open passed QaOracles.Standard");

        harness.Call(p =>
        {
            Vector3 eye = p.ProbePlayer.LocalEyePosition;
            Vector3 insideLocal = p.ProbeFrame.ToLocal(layout.InsideCrateWorld) + (Vector3.UnitY * 0.45f);
            insideVisibleWhenOpen = !p.ProbeBarriers.Current.Stops(Reaching.Look, eye, insideLocal);
        });

        // Drive the player physically through the open doorway with normal movement (no teleport!).
        WalkThroughDoorwayToCrate(harness, layout, "WorldUse");
        Check.Equal(0, qa.CheckInvariants("worlduse-after-doorway-crossing").Count, "WorldUse after doorway crossing passed QaOracles.Standard");

        harness.Call(p =>
        {
            LookAtWorldTarget(p, layout.InsideCrateWorld + (Vector3.UnitY * 0.45f));
            Check.That(p.ProbeThings.TryGetContainerHolds(InsideCrateId, out HoldsThings? insideHolds) && insideHolds is not null,
                "WorldUse found interior crate holds");
            Refusal? beginTorch = p.ProbeThings.Uses.Begin(p.ProbeThings.PlayerActor, InsideCrateId, WorldThingsModule.TakeVerb.Name, new Portion(insideHolds!.Lots[0], 1UL));
            Check.Equal(null, beginTorch, "WorldUse took 1 torch from interior crate");
        });
        for (int i = 0; i < 10; i++) harness.Update();
        Check.Equal(0, qa.CheckInvariants("worlduse-after-torch-take").Count, "WorldUse after interior torch take passed QaOracles.Standard");
        Check.Equal(0, qa.Violations.Count,
            $"WorldUse full run passed all QaOracles.Standard (violations={string.Join(" | ", qa.Violations.Select(v => v.Message))})");

        return ReadOutcome(
            harness,
            reachedStall,
            reachedOwnedCrate,
            reachedDoor,
            stallMinded,
            ownedCrateMinded,
            preventedWitnessedTake,
            callouts.Count > 0,
            insideHiddenWhileShut,
            insideVisibleWhenOpen);
    }

    private static ParityOutcome RunPackScreenPath()
    {
        using ProductHarness harness = new(enterClimbHall: false);
        CourtyardLayout layout = SetupCourtyardScenario(harness);
        using WanderingQaRunner qa = new(harness, seed: "qa-courtyard-packscreen");
        List<string> callouts = [];

        bool reachedStall = false;
        bool reachedOwnedCrate = false;
        bool reachedDoor = false;
        bool stallMinded = false;
        bool ownedCrateMinded = false;
        bool preventedWitnessedTake = false;
        bool insideHiddenWhileShut = false;
        bool insideVisibleWhenOpen = false;
        int packRationsBefore = 0;

        Check.Equal(0, qa.CheckInvariants("packscreen-initial").Count, "PackScreen initial state passed QaOracles.Standard");

        harness.Call(p =>
        {
            p.ProbeThings.OnWitnessCallout += (_, _, _, line) => callouts.Add(line);
            packRationsBefore = p.ProbeInventory.Count(ItemCatalog.Ration);

            Vector3 eye = p.ProbePlayer.LocalEyePosition;
            Vector3 insideLocal = p.ProbeFrame.ToLocal(layout.InsideCrateWorld) + (Vector3.UnitY * 0.45f);
            insideHiddenWhileShut = p.ProbeBarriers.Current.Stops(Reaching.Look, eye, insideLocal);

            // 1. Open watched stall in WanderingPackScreen -> inspect minded cue -> dial to 1 -> attempt single Take (prevented!).
            PlacePlayerFacing(p, layout.StallWorld + new Vector3(0f, 0f, 1.15f), layout.StallWorld + (Vector3.UnitY * 0.45f));
            Refusal? openStall = p.ProbePackScreen.OpenWorldContainer(StallId);
            reachedStall = openStall is null && p.ProbePackScreen.IsOpen;
            if (p.ProbePackScreen.Search.OnOwn)
                p.ProbePackScreen.HandlePackNav(new ProductAction(PlayerActionKind.PackNav, Name: "turn"));
            if (p.ProbePackScreen.Search.Many > 1UL)
                p.ProbePackScreen.Search.More(-(int)(p.ProbePackScreen.Search.Many - 1UL));
            stallMinded = p.ProbePackScreen.IsOpenContainerMinded;
            string? submitStall = p.ProbePackScreen.HandlePackNav(new ProductAction(PlayerActionKind.PackNav, Name: "use"));
            Check.Equal(null, submitStall, "PackScreen watched stall take submitted Pending via UseBridge (#13417)");
            Check.That(p.ProbePackScreen.HasPendingWorldUse, "PackScreen watched stall take is Pending before world ticks (#13417)");
        });
        for (int i = 0; i < 45; i++) harness.Update();
        Check.Equal(0, qa.CheckInvariants("packscreen-after-witnessed-take").Count, "PackScreen after witnessed stall take passed QaOracles.Standard");

        harness.Call(p =>
        {
            preventedWitnessedTake = !p.ProbePackScreen.HasPendingWorldUse
                && p.ProbePackScreen.LastWorldUseOutcome is { Status: UseStatus.Refused }
                && p.ProbePackScreen.LastSaid.Contains("stops your hand", StringComparison.Ordinal)
                && p.ProbeInventory.Count(ItemCatalog.Ration) == packRationsBefore;
            p.ProbePackScreen.Close();

            // 2. Open unwitnessed owned crate in WanderingPackScreen -> verify Minded == true -> dial to 1 -> take 1 bandage (succeeds with mark!).
            PlacePlayerFacing(p, layout.UnwatchedCrateWorld + new Vector3(0f, 0f, 1.15f), layout.UnwatchedCrateWorld + (Vector3.UnitY * 0.45f));
            Refusal? openOwned = p.ProbePackScreen.OpenWorldContainer(UnwatchedCrateId);
            reachedOwnedCrate = openOwned is null && p.ProbePackScreen.IsOpen;
            if (p.ProbePackScreen.Search.OnOwn)
                p.ProbePackScreen.HandlePackNav(new ProductAction(PlayerActionKind.PackNav, Name: "turn"));
            if (p.ProbePackScreen.Search.Many > 1UL)
                p.ProbePackScreen.Search.More(-(int)(p.ProbePackScreen.Search.Many - 1UL));
            ownedCrateMinded = p.ProbePackScreen.IsOpenContainerMinded;
            string? takeOwnedSubmit = p.ProbePackScreen.HandlePackNav(new ProductAction(PlayerActionKind.PackNav, Name: "use"));
            Check.Equal(null, takeOwnedSubmit, "PackScreen unwitnessed owned take submitted Pending via UseBridge (#13417)");
            Check.That(p.ProbePackScreen.HasPendingWorldUse, "PackScreen unwitnessed owned take is Pending before world ticks (#13417)");
        });
        for (int i = 0; i < 45; i++) harness.Update();
        Check.Equal(0, qa.CheckInvariants("packscreen-after-owned-crate-take").Count, "PackScreen after unwitnessed owned crate take passed QaOracles.Standard");

        harness.Call(p =>
        {
            Check.That(!p.ProbePackScreen.HasPendingWorldUse
                && p.ProbePackScreen.LastWorldUseOutcome is { Status: UseStatus.Finished },
                $"PackScreen unwitnessed owned take settled Finished (outcome={p.ProbePackScreen.LastWorldUseOutcome})");
            p.ProbePackScreen.Close();

            // 3. Open doorway via WorldThingsModule UseThing, wait for swing, walk through doorway with normal movement, open interior crate via PackScreen and take 1 torch.
            Vector3 doorCenter = layout.DoorWorldFloor + (Vector3.UnitY * 1.0f);
            PlacePlayerFacing(p, layout.DoorWorldFloor + new Vector3(0f, 0f, 1.15f), doorCenter);
            reachedDoor = p.ProbeThings.Pointing.At?.Id == DoorId
                && p.ProbeThings.Pointing.Offered.Any(u => u.Verb.Name == WorldThingsModule.OpenVerb.Name && u.WhyNot is null && !u.Minded);
            p.ProbeThings.UseThing(DoorId, WorldThingsModule.OpenVerb.Name);
        });
        for (int i = 0; i < 45; i++) harness.Update();
        Check.Equal(0, qa.CheckInvariants("packscreen-after-door-open").Count, "PackScreen after door open passed QaOracles.Standard");

        harness.Call(p =>
        {
            Vector3 eye = p.ProbePlayer.LocalEyePosition;
            Vector3 insideLocal = p.ProbeFrame.ToLocal(layout.InsideCrateWorld) + (Vector3.UnitY * 0.45f);
            insideVisibleWhenOpen = !p.ProbeBarriers.Current.Stops(Reaching.Look, eye, insideLocal);
        });

        // Drive the player physically through the open doorway with normal movement (no teleport!).
        WalkThroughDoorwayToCrate(harness, layout, "PackScreen");
        Check.Equal(0, qa.CheckInvariants("packscreen-after-doorway-crossing").Count, "PackScreen after doorway crossing passed QaOracles.Standard");

        harness.Call(p =>
        {
            LookAtWorldTarget(p, layout.InsideCrateWorld + (Vector3.UnitY * 0.45f));
            Check.Equal(null, p.ProbePackScreen.OpenWorldContainer(InsideCrateId), "PackScreen opened interior crate");
            if (p.ProbePackScreen.Search.OnOwn)
                p.ProbePackScreen.HandlePackNav(new ProductAction(PlayerActionKind.PackNav, Name: "turn"));
            if (p.ProbePackScreen.Search.Many > 1UL)
                p.ProbePackScreen.Search.More(-(int)(p.ProbePackScreen.Search.Many - 1UL));
            string? torchRefusal = p.ProbePackScreen.HandlePackNav(new ProductAction(PlayerActionKind.PackNav, Name: "use"));
            Check.Equal(null, torchRefusal, "PackScreen took 1 torch from interior crate");
            p.ProbePackScreen.Close();
        });
        for (int i = 0; i < 5; i++) harness.Update();
        Check.Equal(0, qa.CheckInvariants("packscreen-after-torch-take").Count, "PackScreen after interior torch take passed QaOracles.Standard");
        Check.Equal(0, qa.Violations.Count,
            $"PackScreen full run passed all QaOracles.Standard (violations={string.Join(" | ", qa.Violations.Select(v => v.Message))})");

        return ReadOutcome(
            harness,
            reachedStall,
            reachedOwnedCrate,
            reachedDoor,
            stallMinded,
            ownedCrateMinded,
            preventedWitnessedTake,
            callouts.Count > 0,
            insideHiddenWhileShut,
            insideVisibleWhenOpen);
    }

    private static (ParityOutcome Outcome, QaRepro Repro) RunBlindAgentPath()
    {
        using ProductHarness harness = new(enterClimbHall: false);
        _ = SetupCourtyardScenario(harness);
        List<string> callouts = [];
        int packRationsBefore = 0;
        harness.Call(p =>
        {
            p.ProbeThings.OnWitnessCallout += (_, _, _, line) => callouts.Add(line);
            packRationsBefore = p.ProbeInventory.Count(ItemCatalog.Ration);
        });

        using WanderingQaRunner runner = new(harness, seed: "qa-courtyard-1");

        // 0. Zero-time observation, JSON round-trip, FocusState, and zero hidden leakage before opening door.
        double t0 = runner.Game.Played;
        Observation start = runner.Observe();
        Observation peek0 = runner.Peek();
        Check.Equal(t0, runner.Game.Played, "Blind Observe/Peek spend zero game time");
        Check.Equal(InputFocusMode.World, start.Focus.Mode, "initial FocusState is World");
        Check.That(start.Focus.AcceptsWorldActions, "World focus accepts world actions");

        string startJson = start.ToJson();
        Observation startRoundTrip = Observation.FromJson(startJson);
        Check.Equal(start.Scene, startRoundTrip.Scene, "Observation JSON round-trips Scene");
        Check.Equal(start.Focus, startRoundTrip.Focus, "Observation JSON round-trips Focus");
        Check.Equal(start.Sees.Count, startRoundTrip.Sees.Count, "Observation JSON round-trips Sees");
        Check.Equal(start.Actions.Count, startRoundTrip.Actions.Count, "Observation JSON round-trips Actions");

        // Raw internal IDs and hidden interior crate MUST NEVER appear in Channel 1 JSON while door is shut.
        AssertZeroLeakage(startJson, StallId, UnwatchedCrateId, InsideCrateId, DoorId, KeeperHolder);
        int cratesSeenInitially = start.Sees.Count(s => s.Name.StartsWith("crate-", StringComparison.Ordinal));
        bool insideHiddenWhileShut = cratesSeenInitially == 1;
        Check.That(insideHiddenWhileShut, $"only the outside crate is visible while door is shut (seen crates={cratesSeenInitially})");
        Check.That(start.Sees.Any(s => s.Name == "stall-1"), "blind agent sees stall-1");
        Check.That(start.Sees.Any(s => s.Name == "door-1"), "blind agent sees door-1");

        // Verify Modal("paused") focus transitions at zero game time without disturbing gameplay.
        harness.Call(p => p.ProbeSetPaused(true));
        Observation pausedObs = runner.Peek();
        Check.Equal((InputFocusMode.Modal, "paused", false), (pausedObs.Focus.Mode, pausedObs.Focus.Screen, pausedObs.Focus.AcceptsWorldActions),
            "ITypedGame.Focus reports Modal('paused') when game is paused");
        Check.Equal(t0, runner.Game.Played, "observing paused FocusState spends zero game time");
        harness.Call(p => p.ProbeSetPaused(false));
        Check.Equal(InputFocusMode.World, runner.Peek().Focus.Mode, "FocusState returns to World on resume");

        // Unknown request status check spends zero time.
        RequestStatus unknownReq = runner.Agent.Status("req-does-not-exist");
        Check.Equal(RequestOutcome.Unknown, unknownReq.Outcome, "Status() returns Unknown for unseen requestId");
        Check.Equal(t0, runner.Game.Played, "Status() spends zero game time");

        // 1. Walk to stall-1, inspect it -> FocusState becomes Screen("pack"), take ration is Minded & Available.
        QaStepResult goStall = runner.Run("go stall-1", "req-go-stall");
        Check.Equal(RequestOutcome.Completed, goStall.Action.Request.Outcome, "blind agent walked to stall-1");
        Check.Equal(0, goStall.Violations.Count, "go stall-1 passed all oracles");

        Observation atStallBeforeOpen = runner.Observe();
        bool reachedStall = atStallBeforeOpen.Actions.Any(a => a.Command == "inspect stall-1" && a.Available);
        Check.That(reachedStall, "inspect stall-1 is available within reach");

        QaStepResult inspectStall = runner.Run("inspect stall-1", "req-inspect-stall");
        Check.Equal(RequestOutcome.Completed, inspectStall.Action.Request.Outcome, "inspect stall-1 succeeded");
        Check.Equal(0, inspectStall.Violations.Count, "inspect stall-1 passed all oracles");

        Observation stallOpenObs = runner.Observe();
        Check.Equal((InputFocusMode.Screen, "pack", false), (stallOpenObs.Focus.Mode, stallOpenObs.Focus.Screen, stallOpenObs.Focus.AcceptsWorldActions),
            "inspecting stall switches ITypedGame.Focus to Screen('pack')");
        AvailableAction? takeRationOffer = stallOpenObs.Actions.FirstOrDefault(a =>
            a.Command.Equals("take ration", StringComparison.OrdinalIgnoreCase));
        Check.That(takeRationOffer is not null && takeRationOffer.Available && takeRationOffer.Minded,
            $"blind Observation offers 'take ration' as Available & Minded (found={takeRationOffer}, actions=[{string.Join(", ", stallOpenObs.Actions.Select(a => a.Command))}])");
        bool stallMinded = takeRationOffer?.Minded == true;

        // Attempt witnessed take ration 1 -> DiscoveryPolicy.Prevented stops it, witness callout enters Observation.Changes!
        QaStepResult witnessedTake = runner.Run("take ration 1", "req-take-ration-witnessed");
        Check.Equal(RequestOutcome.Completed, witnessedTake.Action.Request.Outcome, "witnessed take ran timed check and completed");
        Check.Equal(0, witnessedTake.Violations.Count, "witnessed prevented take passed all oracles");
        Check.That(runner.Agent.UnreadEventCount > 0, "Act preserves unread events without dropping them");

        // Peek twice (non-destructive) then Observe(acknowledge: true) -> zero time, zero dropped events!
        double afterWitnessedTime = runner.Game.Played;
        Observation peekedChanges = runner.Peek();
        Check.That(peekedChanges.Changes.Any(c => c.Said.Contains("Hands off", StringComparison.Ordinal)),
            "Peek() shows witness callout in Changes without consuming unread cursor");
        Check.That(peekedChanges.Changes.Any(c => c.Said.Contains("stops your hand", StringComparison.Ordinal)),
            "Peek() shows prevention notice in Changes");
        Observation ackedChanges = runner.Observe(acknowledge: true);
        Check.Equal(peekedChanges.Changes.Count, ackedChanges.Changes.Count, "Observe(acknowledge: true) delivers every unread event once");
        Check.Equal(0, runner.Agent.UnreadEventCount, "unread cursor cleared after acknowledge");
        Check.Equal(afterWitnessedTime, runner.Game.Played, "Peek + Observe spent zero game time");
        Check.That(runner.Agent.ObserveSince(0).Changes.Count >= ackedChanges.Changes.Count, "ObserveSince(0) retains non-destructive history");

        QaTruth truthAfterWitnessed = runner.Truth();
        bool preventedWitnessedTake = harness.Call(p => p.ProbeInventory.Count(ItemCatalog.Ration)) == packRationsBefore;
        Check.That(preventedWitnessedTake, "witnessed blind take transferred 0 rations under DiscoveryPolicy.Prevented");
        Check.That(truthAfterWitnessed.Stock.Any(s => s.Holder == StallId && s.Item == "ration" && s.Count == (ulong)InitialStallRations),
            "Channel 2 QaTruth.ReadStock confirms stall still holds 3 rations");
        Check.That(truthAfterWitnessed.Witnesses.Any(w => w.Witness == KeeperHolder && w.Knows.Contains("tried to steal", StringComparison.Ordinal)),
            "Channel 2 QaTruth.ReadWitnesses confirms keeper recorded 'tried to steal'");

        // Close pack screen -> FocusState returns to World.
        QaStepResult closeStall = runner.Run("close", "req-close-stall");
        Check.Equal(RequestOutcome.Completed, closeStall.Action.Request.Outcome, "close stall screen succeeded");
        Check.Equal(InputFocusMode.World, runner.Observe().Focus.Mode, "FocusState returned to World after close");

        // 2. Walk to unwitnessed owned crate-1, inspect, verify Minded == true, take 1 bandage + idempotent Status/retry check!
        QaStepResult goCrate = runner.Run("go crate-1", "req-go-crate");
        Check.Equal(RequestOutcome.Completed, goCrate.Action.Request.Outcome, "blind agent walked to crate-1");
        bool reachedOwnedCrate = runner.Observe().Actions.Any(a => a.Command == "inspect crate-1" && a.Available);
        Check.That(reachedOwnedCrate, "inspect crate-1 is available within reach");

        QaStepResult inspectCrate = runner.Run("inspect crate-1", "req-inspect-crate");
        Check.Equal(RequestOutcome.Completed, inspectCrate.Action.Request.Outcome, "inspect crate-1 succeeded");
        Observation crateOpenObs = runner.Observe();
        AvailableAction? takeBandageOffer = crateOpenObs.Actions.FirstOrDefault(a =>
            a.Command.Equals("take bandage", StringComparison.OrdinalIgnoreCase));
        Check.That(takeBandageOffer is not null && takeBandageOffer.Available && takeBandageOffer.Minded,
            $"blind Observation offers 'take bandage' as Available & Minded (found={takeBandageOffer}, actions=[{string.Join(", ", crateOpenObs.Actions.Select(a => a.Command))}])");
        bool ownedCrateMinded = takeBandageOffer?.Minded == true;

        QaStepResult takeBandage = runner.Run("take bandage 1", "req-take-bandage");
        Check.Equal(RequestOutcome.Completed, takeBandage.Action.Request.Outcome, "unwitnessed owned take bandage 1 succeeded");
        Check.Equal(0, takeBandage.Violations.Count, "unwitnessed owned take passed all oracles");

        // Idempotent Status(requestId) & duplicate retry check (must NOT double-take!).
        RequestStatus takeStatus = runner.Agent.Status("req-take-bandage");
        Check.Equal(RequestOutcome.Completed, takeStatus.Outcome, "Status('req-take-bandage') reports Completed");
        ActionResult duplicateRetry = runner.Act("take bandage 1", "req-take-bandage");
        Check.That(duplicateRetry.Duplicate, "duplicate Act with same requestId returns Duplicate=true without re-executing");
        Check.Equal(1, harness.Call(p => p.ProbeThings.TryGetContainerInfo(UnwatchedCrateId, out WorldThingsModule.WorldContainerInfo ci) ? ci.Items.Sum(i => i.Count) : -1),
            "duplicate retry did NOT double-take bandage from crate");

        bool threwOnReuse = false;
        try { runner.Act("wait 0.1", "req-take-bandage"); }
        catch (InvalidOperationException) { threwOnReuse = true; }
        Check.That(threwOnReuse, "reusing requestId for a different command throws InvalidOperationException");

        Check.Equal(0, runner.Run("close", "req-close-crate").Violations.Count, "closed crate screen cleanly");

        // 3. Walk to door-1, open it, wait for swing, cross doorway to newly visible interior crate-2, take 1 torch!
        Check.Equal(0, runner.Run("go door-1", "req-go-door").Violations.Count, "walked to door-1");
        bool reachedDoor = runner.Observe().Actions.Any(a => a.Command == "open door-1" && a.Available && !a.Minded);
        Check.That(reachedDoor, "open door-1 is available and unminded within reach");

        Check.Equal(0, runner.Run("open door-1", "req-open-door").Violations.Count, "opened door-1");
        Check.Equal(0, runner.Run(string.Create(CultureInfo.InvariantCulture, $"wait {DoorWaitSeconds:0.0}"), "req-wait-door").Violations.Count, "waited for door swing");
        // Step through the open doorway threshold so line of sight looks straight into the interior room.
        Check.Equal(0, runner.Run("go door-1", "req-cross-door").Violations.Count, "stepped into open doorway threshold");

        Observation afterDoorOpen = runner.Observe();
        bool insideVisibleWhenOpen = afterDoorOpen.Sees.Any(s => s.Name == "crate-2");
        Check.That(insideVisibleWhenOpen,
            $"interior crate-2 became visible in Sees only after door-1 opened (sees=[{string.Join(", ", afterDoorOpen.Sees.Select(s => s.Name))}])");

        // Check that step outcomes for crossing the doorway and taking the torch all completed cleanly.
        Check.Equal(RequestOutcome.Completed, runner.Run("go crate-2", "req-go-inside-crate").Action.Request.Outcome, "crossed open doorway to crate-2");
        Check.Equal(RequestOutcome.Completed, runner.Run("inspect crate-2", "req-inspect-inside-crate").Action.Request.Outcome, "inspected interior crate-2");
        Check.Equal(RequestOutcome.Completed, runner.Run("take torch 1", "req-take-torch").Action.Request.Outcome, "took 1 torch from interior crate-2");
        Check.Equal(RequestOutcome.Completed, runner.Run("close", "req-close-inside-crate").Action.Request.Outcome, "closed interior crate screen");

        Check.Equal(0, runner.Violations.Count,
            $"blind agent full run passed all QaOracles.Standard (violations={string.Join(" | ", runner.Violations.Select(v => v.Message))})");

        ParityOutcome outcome = ReadOutcome(
            harness,
            reachedStall,
            reachedOwnedCrate,
            reachedDoor,
            stallMinded,
            ownedCrateMinded,
            preventedWitnessedTake,
            callouts.Count > 0,
            insideHiddenWhileShut,
            insideVisibleWhenOpen);

        return (outcome, runner.CaptureRepro());
    }

    private static CourtyardLayout SetupCourtyardScenario(ProductHarness harness)
    {
        CourtyardLayout layout = default;

        harness.Call(p =>
        {
            if (!p.ProbeCombat.IsRightStowed) p.ProbeCombat.ToggleWeaponReady();
        });
        for (int i = 0; i < 10; i++) harness.Update();

        int baseX = 0;
        int baseZ = 0;
        int floorY = 0;

        harness.Call(p =>
        {
            Vector3 baseFeet = p.ProbePlayer.WorldFeetPosition;
            baseX = (int)Math.Floor(baseFeet.X);
            baseZ = (int)Math.Floor(baseFeet.Z);

            // Level a flat stone courtyard and clear air above it so slopes/foliage never distort walking or physics.
            floorY = (int)Math.Floor(p.ProbeTerrain.GroundAt(baseX + 0.5d, baseZ + 0.5d));
            List<VoxelAddress> floorCells = [];
            List<VoxelAddress> airCells = [];
            for (int x = baseX - 5; x <= baseX + 11; x++)
            for (int z = baseZ - 11; z <= baseZ + 4; z++)
            {
                floorCells.Add(new VoxelAddress(x, floorY - 1, z));
                for (int y = floorY; y <= floorY + 5; y++)
                    airCells.Add(new VoxelAddress(x, y, z));
            }
            p.ProbeTerrain.TryEditCells(floorCells, TerrainEditKind.Set, (ushort)BlockId.Stone);
            p.ProbeTerrain.TryEditCells(airCells, TerrainEditKind.Clear, (ushort)BlockId.Air);

            // Build a solid stone wall across Z = baseZ - 5 (occupying [baseZ-5, baseZ-4]) with a clean 2-wide x 3-tall doorway at X in [baseX..baseX+1],
            // plus solid side walls and roof enclosing the interior room (X in [baseX-4..baseX+4], Z in [baseZ-10..baseZ-5])
            // so the interior crate behind the shut door is 100% occluded from every angle until door-1 opens!
            List<VoxelAddress> wallCells = [];
            for (int y = floorY; y <= floorY + 4; y++)
            {
                for (int x = baseX - 4; x <= baseX + 4; x++)
                {
                    bool inDoorGap = (x == baseX || x == baseX + 1) && y <= floorY + 2;
                    if (!inDoorGap)
                        wallCells.Add(new VoxelAddress(x, y, baseZ - 5));
                }
                for (int z = baseZ - 10; z <= baseZ - 6; z++)
                {
                    wallCells.Add(new VoxelAddress(baseX - 4, y, z));
                    wallCells.Add(new VoxelAddress(baseX + 4, y, z));
                }
                for (int x = baseX - 4; x <= baseX + 4; x++)
                    wallCells.Add(new VoxelAddress(x, y, baseZ - 10));
            }
            for (int x = baseX - 4; x <= baseX + 4; x++)
            for (int z = baseZ - 10; z <= baseZ - 5; z++)
                wallCells.Add(new VoxelAddress(x, floorY + 5, z));

            p.ProbeTerrain.TryEditCells(wallCells, TerrainEditKind.Set, (ushort)BlockId.Stone);
        });

        // Pump updates so terrain floor and wall spatial colliders are fully resident BEFORE spawning loose crates & actors!
        for (int i = 0; i < 6; i++) harness.Update();

        harness.Call(p =>
        {
            // Anchor player on deterministic cell center facing north (-Z) toward doorway & stall.
            double px = baseX + 1.0d;
            double pz = baseZ + 0.5d;
            double py = floorY;
            p.ProbePlayer.Teleport(px, py + 0.95d, pz);
            p.ProbePlayer.LookTo(0d, 0d);

            // Place real swinging door sealing the 2-wide x 3-tall doorway gap at (baseX + 1.0, floorY, baseZ - 4.5).
            double doorX = baseX + 1.0d;
            double doorZ = baseZ - 4.5d;
            double doorFloorY = floorY;
            p.ProbeThings.SpawnDoor(DoorId, doorX, doorFloorY, doorZ, yawRadians: 0f, width: 2.2f, height: 3.1f);

            // Place owned market stall outside to the west, watched directly by Caleb Mercer facing west (-X)!
            double stallX = baseX - 2.5d;
            double stallZ = baseZ - 1.5d;
            double stallY = floorY;
            p.ProbeTrade.RegisterGroupLabel(ShopGroup, "Port Provisioner");
            p.ProbeThings.SpawnOwnedStall(
                StallId,
                stallX, stallY, stallZ,
                ShopGroup,
                [new SavedWorldItem(ItemCatalog.Ration.Code, InitialStallRations)],
                saveNow: false);

            // Witness stands just east of the stall facing west (-X, yaw = -PI/2) directly watching the stall,
            // while the unwitnessed owned crate lies 9+ m behind his back to the east!
            double keeperX = baseX - 1.1d;
            double keeperZ = baseZ - 1.5d;
            double keeperY = floorY;
            ActorId keeperId = p.ProbeThings.RegisterWitness(
                ActorOrigin.Seeded(TownKey, "keeper:qa"),
                KeeperHolder,
                "Caleb Mercer",
                ShopGroup,
                new Vector3((float)keeperX, (float)keeperY, (float)keeperZ),
                facingYawRadians: -MathF.PI * 0.5f); // faces -X toward stall
            p.ProbeTrade.RegisterGroupMember(keeperId, ShopGroup);

            // Unwitnessed owned crate to the south-east (8+ m behind witness's back, outside sight & hearing,
            // and south of the stone wall so approaching door-1 faces the doorway cleanly).
            double ownedX = baseX + 5.5d;
            double ownedZ = baseZ + 2.5d;
            double ownedY = floorY;
            p.ProbeThings.SpawnLooseObject(
                UnwatchedCrateId,
                WorldContainerKind.SupplyCrate,
                ownedX, ownedY, ownedZ,
                initialItems: [new SavedWorldItem(ItemCatalog.Bandage.Code, InitialOwnedBandages)],
                ownerGroup: ShopGroup,
                saveNow: false);

            // Interior crate completely sealed inside the stone room behind the shut doorway.
            double insideX = baseX + 1.0d;
            double insideZ = baseZ - 7.5d;
            double insideY = floorY;
            p.ProbeThings.SpawnLooseObject(
                InsideCrateId,
                WorldContainerKind.SupplyCrate,
                insideX, insideY, insideZ,
                initialItems: [new SavedWorldItem(ItemCatalog.Torch.Code, InitialInsideTorches)],
                saveNow: false);

            layout = new CourtyardLayout(
                BaseFeet: new Vector3((float)px, (float)py, (float)pz),
                StallWorld: new Vector3((float)stallX, (float)stallY, (float)stallZ),
                UnwatchedCrateWorld: new Vector3((float)ownedX, (float)ownedY, (float)ownedZ),
                DoorWorldFloor: new Vector3((float)doorX, (float)doorFloorY, (float)doorZ),
                InsideCrateWorld: new Vector3((float)insideX, (float)insideY, (float)insideZ),
                KeeperWorld: new Vector3((float)keeperX, (float)keeperY, (float)keeperZ));
        });

        // Pump a few updates so terrain colliders and spatial queries settle deterministically.
        for (int i = 0; i < 6; i++) harness.Update();
        return layout;
    }

    private readonly record struct CandidateSite(string Id, string Name, Vector3 WorldFeet);

    private readonly record struct StaleReportLayout(
        Vector3 BaseFeet,
        Vector3 StaleSpotWorld,
        Vector3 HiddenLiveWorld,
        IReadOnlyList<CandidateSite> Sites,
        string LiveXToken,
        string LiveZToken);

    private static StaleReportLayout SetupStaleReportScenario(ProductHarness harness, string hiddenCaravanId, string privateGuardHolder)
    {
        Vector3 baseFeet = default;
        Vector3 staleSpotWorld = default;
        Vector3 hiddenLiveWorld = default;
        List<CandidateSite> sites = [];

        harness.Call(p =>
        {
            if (!p.ProbeCombat.IsRightStowed) p.ProbeCombat.ToggleWeaponReady();
        });
        for (int i = 0; i < 10; i++) harness.Update();

        int baseX = 0;
        int baseZ = 0;
        int floorY = 0;
        harness.Call(p =>
        {
            Vector3 startFeet = p.ProbePlayer.WorldFeetPosition;
            baseX = (int)Math.Floor(startFeet.X);
            baseZ = (int)Math.Floor(startFeet.Z);
            floorY = (int)Math.Floor(p.ProbeTerrain.GroundAt(baseX + 0.5d, baseZ + 0.5d));
            FlattenStoneArea(p, baseX - 9, baseX + 17, baseZ - 9, baseZ + 5, floorY);
        });
        for (int i = 0; i < 6; i++) harness.Update();

        harness.Call(p =>
        {
            double px = baseX + 0.5d;
            double pz = baseZ + 0.5d;
            double py = floorY;
            p.ProbePlayer.Teleport(px, py + 0.95d, pz);
            p.ProbePlayer.LookTo(0d, 0d);
            baseFeet = new Vector3((float)px, (float)py, (float)pz);

            // Stale reported spot lies 6 m east; live hidden caravan is actually 24 m north & 11 m west!
            staleSpotWorld = new Vector3((float)(px + 6.0d), (float)py, (float)pz);

            // Neutral candidate sites across multiple winds and distances (including a farther 14 m east decoy
            // and placing the matching 6 m east site last) so only blind report bearing+distance selects it.
            sites.Add(new CandidateSite("site:cairn-a", "cairn-a", new Vector3((float)px, (float)py, (float)(pz - 6.0d))));
            sites.Add(new CandidateSite("site:cairn-b", "cairn-b", new Vector3((float)(px - 6.0d), (float)py, (float)pz)));
            sites.Add(new CandidateSite("site:cairn-c", "cairn-c", new Vector3((float)(px + 14.0d), (float)py, (float)pz)));
            sites.Add(new CandidateSite("site:cairn-d", "cairn-d", staleSpotWorld));

            double liveX = px - 11.75d;
            double liveZ = pz - 24.5d;
            double liveY = p.ProbeTerrain.GroundAt(liveX, liveZ);
            hiddenLiveWorld = new Vector3((float)liveX, (float)liveY, (float)liveZ);

            ExpeditionRoads roads = p.ProbeRoads!;
            WanderingNoticingModule noticing = p.ProbeNoticing!;
            double now = roads.Clock.Now;

            // 1. Deliver a stale dated dispatch via real ExpeditionRoads (SightingRecord in shared Knowledge).
            Spot staleSpot = new("overworld", staleSpotWorld, MathF.PI * 0.5f);
            roads.DeliverDatedDispatch(
                recipient: RoadSightingRules.PlayerHolder,
                matter: "caravan",
                observedSpot: staleSpot,
                observedAt: Math.Max(0d, now - 25d),
                deliveredAt: Math.Max(0d, now - 5d),
                source: RoadSightingRules.ScoutSource,
                via: RoadSightingRules.DispatchHolder,
                how: How.Read,
                sourceSure: Sure.Fairly);

            // 2. Deliver a direct secondhand Noticing.Learned report into WanderingNoticingModule.Knowledge for player.
            Account saltCartOrigin = noticing.Knowledge.Learns(
                "wayfarer",
                new Account("salt-cart", "seen heading east past the ford")
                {
                    At = Math.Max(0d, noticing.ClockNow - 18d),
                    Where = staleSpot,
                    Within = 12f,
                    Sure = Sure.Fairly,
                },
                How.Saw,
                Math.Max(0d, noticing.ClockNow - 18d)).Account;
            noticing.Knowledge.Hears(WanderingNoticingIds.PlayerId, "wayfarer", saltCartOrigin, How.Told, Math.Max(0d, noticing.ClockNow - 3d));

            // 3. Record private NPC-only knowledge on another holder (MUST NEVER leak into player's Channel 1 Reports!).
            noticing.Knowledge.Learns(
                privateGuardHolder,
                new Account(hiddenCaravanId, "private-secret-deed at hidden north road")
                {
                    At = noticing.ClockNow,
                    Where = new Spot("overworld", hiddenLiveWorld, 0f),
                    Sure = Sure.Certain,
                },
                How.Saw,
                noticing.ClockNow);
        });

        for (int i = 0; i < 4; i++) harness.Update();

        string liveXToken = Math.Round(hiddenLiveWorld.X, 2).ToString("0.00", CultureInfo.InvariantCulture);
        string liveZToken = Math.Round(hiddenLiveWorld.Z, 2).ToString("0.00", CultureInfo.InvariantCulture);
        return new StaleReportLayout(baseFeet, staleSpotWorld, hiddenLiveWorld, sites, liveXToken, liveZToken);
    }

    private static void AddCandidateSites(ProductHarness harness, StaleReportLayout setup, List<Thing> things)
    {
        for (int i = 0; i < setup.Sites.Count; i++)
        {
            CandidateSite site = setup.Sites[i];
            Vector3 local = harness.Product.ProbeFrame.ToLocal(site.WorldFeet);
            things.Add(new Thing(site.Id, ThingKind.Place, local, new BodySize(0.5f, 1.8f))
            {
                Name = site.Name,
                OnMap = true,
            });
        }
    }

    private static AvailableAction SelectDestinationFromBlindReport(Observation observation, Reported report)
    {
        Check.That(report.At is not null, "blind report provides a player-relative bearing");
        Bearing targetBearing = report.At!;

        Dictionary<string, Shown> knownByName = observation.Sees
            .Concat(observation.Knows)
            .GroupBy(s => s.Name, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);

        List<(AvailableAction Action, Shown Target, double DistanceDiff)> matches = [];
        foreach (AvailableAction action in observation.Actions)
        {
            if (!action.Available
                || !string.Equals(action.Verb, "go", StringComparison.Ordinal)
                || action.Target is null
                || !knownByName.TryGetValue(action.Target, out Shown? shown))
            {
                continue;
            }
            if (!string.Equals(shown.At.Wind, targetBearing.Wind, StringComparison.Ordinal))
                continue;
            matches.Add((action, shown, Math.Abs(shown.At.Far - targetBearing.Far)));
        }

        Check.That(matches.Count >= 2,
            $"blind policy disambiguates among multiple targets in the reported '{targetBearing.Wind}' wind (found={matches.Count})");
        (AvailableAction chosen, Shown chosenShown, double distanceDiff) = matches.OrderBy(m => m.DistanceDiff).First();
        Check.That(distanceDiff <= 1.5d,
            $"blind policy target '{chosen.Target}' distance ({chosenShown.At.Far:F2}m) matches report distance ({targetBearing.Far:F2}m)");
        return chosen;
    }

    private static void WalkThroughDoorwayToCrate(ProductHarness harness, CourtyardLayout layout, string pathLabel)
    {
        Vector3 startFeet = harness.Call(p => p.ProbePlayer.WorldFeetPosition);
        Check.That(startFeet.Z > layout.DoorWorldFloor.Z + 0.5f,
            $"{pathLabel}: player starts outside open doorway before walking through (startZ={startFeet.Z:F2}, doorZ={layout.DoorWorldFloor.Z:F2})");

        harness.Call(p => LookAtWorldTarget(p, layout.InsideCrateWorld + (Vector3.UnitY * 0.45f)));

        const int MaxWalkSteps = 180;
        const float TargetReachMetres = 1.45f;
        bool pressed = false;
        bool crossedThreshold = false;
        bool reachedCrate = false;

        for (int step = 0; step < MaxWalkSteps; step++)
        {
            harness.Call(p =>
            {
                Vector3 feet = p.ProbePlayer.WorldFeetPosition;
                Vector3 delta = layout.InsideCrateWorld - feet;
                delta.Y = 0f;
                if (delta.LengthSquared() > 1e-4f)
                {
                    float yaw = MathF.Atan2(delta.X, -delta.Z);
                    p.ProbePlayer.LookTo(yaw, 0d);
                }
            });

            InputEdge edge = pressed ? InputEdge.Held : InputEdge.Pressed;
            pressed = true;
            harness.Update(InputEvents.Key(KeyboardControl.KeyW, edge));

            Vector3 nowFeet = harness.Call(p => p.ProbePlayer.WorldFeetPosition);
            if (nowFeet.Z < layout.DoorWorldFloor.Z - 0.8f)
                crossedThreshold = true;
            if (crossedThreshold && HorizontalDistance(nowFeet, layout.InsideCrateWorld) <= TargetReachMetres)
            {
                reachedCrate = true;
                break;
            }
        }

        if (pressed)
            harness.Update(InputEvents.Key(KeyboardControl.KeyW, InputEdge.Released));
        for (int i = 0; i < 4; i++) harness.Update();

        Vector3 finalFeet = harness.Call(p => p.ProbePlayer.WorldFeetPosition);
        double distToCrate = HorizontalDistance(finalFeet, layout.InsideCrateWorld);
        Check.That(crossedThreshold && finalFeet.Z < layout.DoorWorldFloor.Z - 0.8f,
            $"{pathLabel}: player physically walked through open doorway (finalZ={finalFeet.Z:F2}, doorZ={layout.DoorWorldFloor.Z:F2})");
        Check.That(reachedCrate && distToCrate <= 1.75d,
            $"{pathLabel}: player walked within reach of interior crate without teleporting (dist={distToCrate:F2}m)");
    }

    private static void LookAtWorldTarget(CraftSurviveProduct p, Vector3 lookAtWorld)
    {
        Vector3 eyeLocal = p.ProbePlayer.LocalEyePosition;
        Vector3 targetLocal = p.ProbeFrame.ToLocal(lookAtWorld);
        Vector3 delta = targetLocal - eyeLocal;
        float yaw = MathF.Atan2(delta.X, -delta.Z);
        p.ProbePlayer.LookTo(yaw, 0d);
        Vector3 refreshedEye = p.ProbePlayer.LocalEyePosition;
        Vector3 dir = Vector3.Normalize(targetLocal - refreshedEye);
        p.ProbeThings.RefreshGaze(refreshedEye, dir);
    }

    private static void FlattenStoneArea(CraftSurviveProduct p, int minX, int maxX, int minZ, int maxZ, int floorY)
    {
        List<VoxelAddress> floorCells = [];
        List<VoxelAddress> airCells = [];
        for (int x = minX; x <= maxX; x++)
        for (int z = minZ; z <= maxZ; z++)
        {
            floorCells.Add(new VoxelAddress(x, floorY - 1, z));
            for (int y = floorY; y <= floorY + 5; y++)
                airCells.Add(new VoxelAddress(x, y, z));
        }
        p.ProbeTerrain.TryEditCells(floorCells, TerrainEditKind.Set, (ushort)BlockId.Stone);
        p.ProbeTerrain.TryEditCells(airCells, TerrainEditKind.Clear, (ushort)BlockId.Air);
    }

    private static double HorizontalDistance(Vector3 a, Vector3 b) =>
        Vector2.Distance(new Vector2(a.X, a.Z), new Vector2(b.X, b.Z));

    private static string FormatVector3(Vector3 v) =>
        string.Create(CultureInfo.InvariantCulture, $"{v.X:0.00},{v.Y:0.00},{v.Z:0.00}");

    private static void PlacePlayerFacing(CraftSurviveProduct p, Vector3 standWorld, Vector3 lookAtWorld)
    {
        double groundY = standWorld.Y;
        Check.That(p.ProbePlayer.Teleport(standWorld.X, groundY + 0.95d, standWorld.Z) is not null,
            $"teleported player to ({standWorld.X:F2}, {groundY + 0.95d:F2}, {standWorld.Z:F2})");
        Vector3 delta = lookAtWorld - new Vector3(standWorld.X, (float)(groundY + 1.62d), standWorld.Z);
        float yaw = MathF.Atan2(delta.X, -delta.Z);
        p.ProbePlayer.LookTo(yaw, 0d);
        Vector3 eyeLocal = p.ProbePlayer.LocalEyePosition;
        Vector3 targetLocal = p.ProbeFrame.ToLocal(lookAtWorld);
        Vector3 dir = Vector3.Normalize(targetLocal - eyeLocal);
        p.ProbeThings.RefreshGaze(eyeLocal, dir);
    }

    private static ParityOutcome ReadOutcome(
        ProductHarness harness,
        bool reachedStall,
        bool reachedUnwatchedCrate,
        bool reachedDoor,
        bool stallMinded,
        bool ownedCrateMinded,
        bool preventedWitnessedTake,
        bool witnessCalloutEmitted,
        bool insideCrateHiddenWhileShut,
        bool insideCrateVisibleWhenOpen)
    {
        return harness.Call(p =>
        {
            WanderingNoticingModule noticing = p.ProbeNoticing!;
            string matter = noticing.Uniforms.MatterOf(WanderingNoticingIds.PlayerId);
            List<Learned> deeds = [];
            noticing.Knowledge.OfMatter(KeeperHolder, matter, noticing.ClockNow, deeds);
            bool witnessRecorded = deeds.Any(l => Uniforms.IsDeed(l.Account) && l.Account.What.Contains("tried to steal", StringComparison.Ordinal));

            int stallRations = ContainerCount(p, StallId, ItemCatalog.Ration);
            int ownedBandages = ContainerCount(p, UnwatchedCrateId, ItemCatalog.Bandage);
            int insideTorches = ContainerCount(p, InsideCrateId, ItemCatalog.Torch);

            bool bandageMarked = p.ProbeInventory.Held().Any(slot =>
                slot.Item == ItemCatalog.Bandage
                && string.Equals(
                    p.ProbeHoldings.Marks.Of(new StackPlace(p.ProbeHoldings.Pack.Owner, InventorySlots.Stack(slot.Slot))).Of.Group,
                    ShopGroup,
                    StringComparison.Ordinal));

            return new ParityOutcome(
                ReachedStall: reachedStall,
                ReachedUnwatchedCrate: reachedUnwatchedCrate,
                ReachedDoor: reachedDoor,
                StallMinded: stallMinded,
                OwnedCrateMinded: ownedCrateMinded,
                PreventedWitnessedTake: preventedWitnessedTake,
                WitnessRecordedAttempt: witnessRecorded,
                WitnessCalloutEmitted: witnessCalloutEmitted,
                FinalPackRations: p.ProbeInventory.Count(ItemCatalog.Ration),
                FinalPackBandages: p.ProbeInventory.Count(ItemCatalog.Bandage),
                FinalPackTorches: p.ProbeInventory.Count(ItemCatalog.Torch),
                FinalStallRations: stallRations,
                FinalOwnedCrateBandages: ownedBandages,
                FinalInsideCrateTorches: insideTorches,
                StolenBandageHasOwnerMark: bandageMarked,
                DoorOpen: p.ProbeThings.IsDoorOpen(DoorId),
                InsideCrateHiddenWhileShut: insideCrateHiddenWhileShut,
                InsideCrateVisibleWhenOpen: insideCrateVisibleWhenOpen);
        });
    }

    private static int ContainerCount(CraftSurviveProduct p, string containerId, CatalogItem item) =>
        p.ProbeThings.TryGetContainerInfo(containerId, out WorldThingsModule.WorldContainerInfo info)
            ? info.Items.Where(entry => entry.Item == item).Sum(entry => entry.Count)
            : 0;

    private static void AssertParity(string label, ParityOutcome expected, ParityOutcome actual)
    {
        Check.That(expected.ReachedStall && actual.ReachedStall, $"{label}: both reached stall");
        Check.That(expected.ReachedUnwatchedCrate && actual.ReachedUnwatchedCrate, $"{label}: both reached unwitnessed owned crate");
        Check.That(expected.ReachedDoor && actual.ReachedDoor, $"{label}: both reached door");
        Check.Equal(expected.StallMinded, actual.StallMinded, $"{label}: stall Minded cue agrees");
        Check.Equal(expected.OwnedCrateMinded, actual.OwnedCrateMinded, $"{label}: owned crate Minded cue agrees");
        Check.That(expected.PreventedWitnessedTake && actual.PreventedWitnessedTake, $"{label}: witnessed take prevented on both paths");
        Check.That(expected.WitnessRecordedAttempt && actual.WitnessRecordedAttempt, $"{label}: witness recorded 'tried to steal' on both paths");
        Check.That(expected.WitnessCalloutEmitted && actual.WitnessCalloutEmitted, $"{label}: witness callout emitted on both paths");
        Check.Equal(expected.FinalPackRations, actual.FinalPackRations, $"{label}: final pack rations agree");
        Check.Equal(expected.FinalPackBandages, actual.FinalPackBandages, $"{label}: final pack bandages agree");
        Check.Equal(expected.FinalPackTorches, actual.FinalPackTorches, $"{label}: final pack torches agree");
        Check.Equal(expected.FinalStallRations, actual.FinalStallRations, $"{label}: final stall rations agree");
        Check.Equal(expected.FinalOwnedCrateBandages, actual.FinalOwnedCrateBandages, $"{label}: final unwatched owned crate bandages agree");
        Check.Equal(expected.FinalInsideCrateTorches, actual.FinalInsideCrateTorches, $"{label}: final interior crate torches agree");
        Check.That(expected.StolenBandageHasOwnerMark && actual.StolenBandageHasOwnerMark, $"{label}: stolen bandage carries shop ownership mark on both paths");
        Check.That(expected.DoorOpen && actual.DoorOpen, $"{label}: door is open on both paths");
        Check.That(expected.InsideCrateHiddenWhileShut && actual.InsideCrateHiddenWhileShut, $"{label}: interior crate hidden while door shut");
        Check.That(expected.InsideCrateVisibleWhenOpen && actual.InsideCrateVisibleWhenOpen, $"{label}: interior crate visible once door opened");
    }

    private static void AssertZeroLeakage(string blindJson, params string[] forbiddenSecrets)
    {
        for (int i = 0; i < forbiddenSecrets.Length; i++)
        {
            string secret = forbiddenSecrets[i];
            Check.That(!blindJson.Contains(secret, StringComparison.OrdinalIgnoreCase),
                $"Channel 1 blind JSON leaked forbidden ground-truth token '{secret}'");
        }
    }
}
