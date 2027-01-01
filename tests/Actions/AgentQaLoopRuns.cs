using System.Globalization;
using System.Numerics;
using CraftSurvive.Game.Modules.Actions;
using CraftSurvive.Game.Modules.Content;
using CraftSurvive.Game.Modules.Inventory;
using CraftSurvive.Game.Modules.Noticing;
using CraftSurvive.Game.Modules.Terrain;
using CraftSurvive.Game.Modules.Things;
using CraftSurvive.Game.Modules.Travel;
using CraftSurvive.Game.Modules.World;
using RustyWorlds.Actors;
using RustyWorlds.Between;
using RustyWorlds.Containers;
using RustyWorlds.Handling;
using RustyWorlds.Noticing;
using RustyWorlds.Playing;
using RustyWorlds.Roads;
using RustyWorlds.Walking;
using ProductAction = CraftSurvive.Game.Modules.Actions.PlayerAction;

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
        const string ClearingLandmarkId = "landmark:east-clearing";
        const string ClearingName = "clearing";
        const string LiveHeadingSecret = "heading north";

        QaRepro? captured = null;

        using (ProductHarness harness = new(enterClimbHall: false))
        {
            (Vector3 baseFeet, Vector3 staleClearingWorld, Vector3 hiddenLiveWorld, string liveXToken, string liveZToken) =
                SetupStaleReportScenario(harness, HiddenCaravanId, PrivateGuardHolder);

            using WanderingQaRunner runner = new(
                harness,
                seed: "qa-stale-report-1",
                extraThings: things =>
                {
                    Vector3 clearingLocal = harness.Product.ProbeFrame.ToLocal(staleClearingWorld);
                    things.Add(new Thing(ClearingLandmarkId, ThingKind.Place, clearingLocal, new BodySize(0.5f, 1.8f))
                    {
                        Name = ClearingName,
                        OnMap = true,
                    });
                },
                extraActors: _ =>
                [
                    new QaActorTruth(HiddenCaravanId, "overworld", hiddenLiveWorld),
                ],
                extraTruth: _ => new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["hidden-caravan-id"] = HiddenCaravanId,
                    ["hidden-caravan-x"] = liveXToken,
                    ["hidden-caravan-z"] = liveZToken,
                    ["hidden-caravan-heading"] = LiveHeadingSecret,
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

            // Bearing points east toward the stale clearing (not north toward the hidden caravan!).
            Vector3 toStale = staleClearingWorld - baseFeet;
            Vector3 toHidden = hiddenLiveWorld - baseFeet;
            Check.That(toStale.X > 4f && MathF.Abs(toStale.Z) < 2f, "stale clearing lies east of player");
            Check.That(toHidden.Z < -15f, "live hidden caravan lies far north of player");
            Check.Equal("east", roadDispatch.At!.Wind,
                $"dispatch bearing wind points east toward stale spot, not live hidden north spot (wind='{roadDispatch.At.Wind}', way='{roadDispatch.At.Way}', far={roadDispatch.At.Far})");

            Reported? learnedReport = start.Reports.FirstOrDefault(r =>
                string.Equals(r.Matter, "salt-cart", StringComparison.Ordinal)
                && string.Equals(r.Source, "wayfarer", StringComparison.Ordinal));
            Check.That(learnedReport is not null, "Channel 1 Observation.Reports includes player Noticing.Learned report");
            Check.Equal("told", learnedReport!.How, "Noticing.Learned report preserves How=told");
            Check.That(learnedReport.AgeSeconds > 5.0, $"Noticing.Learned report carries non-zero age ({learnedReport.AgeSeconds}s)");

            // Channel 2 truth confirms the caravan is really far north.
            QaTruth startTruth = runner.Truth();
            Check.Equal(LiveHeadingSecret, startTruth.Extra["hidden-caravan-heading"], "Channel 2 knows live hidden caravan heading");
            Check.That(startTruth.Actors.Any(a => a.Id == HiddenCaravanId), "Channel 2 knows live hidden caravan actor");

            // Strictly verify ZERO leakage of live hidden caravan or private guard knowledge into Channel 1 JSON.
            string startJson = start.ToJson();
            AssertZeroLeakage(startJson, HiddenCaravanId, liveXToken, liveZToken, LiveHeadingSecret, PrivateGuardHolder, "private-secret-deed");

            // 2. Blind agent genuinely follows the stale eastbound report to the reported clearing.
            QaStepResult walkToClearing = runner.Run($"go {ClearingName}", "req-go-clearing");
            Check.Equal(RequestOutcome.Completed, walkToClearing.Action.Request.Outcome, "blind agent walked to reported clearing");
            Check.Equal(0, walkToClearing.Violations.Count, "walking to reported clearing has zero oracle violations");

            // Clearing is empty — hidden caravan is NOT in Sees, Knows, or Actions.
            Observation atClearing = runner.Observe();
            Check.That(!atClearing.Sees.Any(s => s.Name.Contains("caravan", StringComparison.OrdinalIgnoreCase)),
                "hidden caravan is absent from Sees at the empty clearing");
            Check.That(!atClearing.Actions.Any(a => a.Command.Contains("caravan", StringComparison.OrdinalIgnoreCase)),
                "no offered action references hidden caravan");
            AssertZeroLeakage(atClearing.ToJson(), HiddenCaravanId, liveXToken, liveZToken, LiveHeadingSecret, PrivateGuardHolder, "private-secret-deed");

            // 3. Refusals for probing the hidden target never leak its existence, position, or heading.
            QaStepResult lookHidden = runner.Run($"look {HiddenCaravanId}", "req-look-hidden");
            Check.Equal(RequestOutcome.Refused, lookHidden.Action.Request.Outcome, "look on hidden target refused");
            Check.Equal(RefusalKind.NothingByThatName, lookHidden.Action.Request.Refused?.Kind, "look refusal is player-blind NothingByThatName");
            AssertZeroLeakage(lookHidden.Action.Request.ToJson(), liveXToken, liveZToken, LiveHeadingSecret, PrivateGuardHolder, "private-secret-deed");

            QaStepResult goHidden = runner.Run($"go {HiddenCaravanId}", "req-go-hidden");
            Check.Equal(RequestOutcome.Refused, goHidden.Action.Request.Outcome, "go on hidden target refused");
            Check.Equal(RefusalKind.NothingByThatName, goHidden.Action.Request.Refused?.Kind, "go refusal is player-blind NothingByThatName");
            AssertZeroLeakage(goHidden.Action.Request.ToJson(), liveXToken, liveZToken, LiveHeadingSecret, PrivateGuardHolder, "private-secret-deed");

            Check.Equal(0, runner.Violations.Count, "stale report blind run passed all standard QA oracles");
            captured = runner.CaptureRepro();
        }

        // 4. Deterministic QaRepro JSON round-trip and Replay on a fresh world.
        Check.That(captured is not null, "captured stale-report QaRepro");
        QaRepro roundTripped = QaRepro.FromJson(captured!.ToJson());
        Check.That(roundTripped.ToScript().Contains($"go {ClearingName}", StringComparison.Ordinal),
            "stale-report QaRepro script includes following the clearing");

        using ProductHarness replayHarness = new(enterClimbHall: false);
        (_, Vector3 replayClearingWorld, Vector3 replayHiddenWorld, string replayX, string replayZ) =
            SetupStaleReportScenario(replayHarness, HiddenCaravanId, PrivateGuardHolder);
        using WanderingQaRunner replayRunner = new(
            replayHarness,
            seed: "qa-stale-report-1",
            extraThings: things =>
            {
                Vector3 clearingLocal = replayHarness.Product.ProbeFrame.ToLocal(replayClearingWorld);
                things.Add(new Thing(ClearingLandmarkId, ThingKind.Place, clearingLocal, new BodySize(0.5f, 1.8f))
                {
                    Name = ClearingName,
                    OnMap = true,
                });
            },
            extraActors: _ => [new QaActorTruth(HiddenCaravanId, "overworld", replayHiddenWorld)],
            extraTruth: _ => new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["hidden-caravan-id"] = HiddenCaravanId,
                ["hidden-caravan-x"] = replayX,
                ["hidden-caravan-z"] = replayZ,
                ["hidden-caravan-heading"] = LiveHeadingSecret,
            });
        QaReplayResult replay = replayRunner.Replay(roundTripped);
        Check.That(replay.Matched,
            replay.FirstDiff is { } diff
                ? $"stale-report QaRepro.Replay diverged at step {diff.Step} ({diff.Command}) field '{diff.Difference}': expected={diff.Expected}, actual={diff.Actual}"
                : $"stale-report QaRepro.Replay violations: {string.Join(" | ", replay.Violations.Select(v => v.Message))}");
        Check.Equal(0, replay.Violations.Count, "stale-report QaRepro.Replay had zero violations");
    }

    private static ParityOutcome RunWorldUsePath()
    {
        using ProductHarness harness = new(enterClimbHall: false);
        CourtyardLayout layout = SetupCourtyardScenario(harness);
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

        // 3. Walk up to door, check reach, tap UseKey to open, wait for swing, cross doorway, and take 1 torch from interior crate.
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

        harness.Call(p =>
        {
            Vector3 eye = p.ProbePlayer.LocalEyePosition;
            Vector3 insideLocal = p.ProbeFrame.ToLocal(layout.InsideCrateWorld) + (Vector3.UnitY * 0.45f);
            insideVisibleWhenOpen = !p.ProbeBarriers.Current.Stops(Reaching.Look, eye, insideLocal);

            PlacePlayerFacing(p, layout.InsideCrateWorld + new Vector3(0f, 0f, 1.15f), layout.InsideCrateWorld + (Vector3.UnitY * 0.45f));
            Check.That(p.ProbeThings.TryGetContainerHolds(InsideCrateId, out HoldsThings? insideHolds) && insideHolds is not null,
                "WorldUse found interior crate holds");
            Refusal? beginTorch = p.ProbeThings.Uses.Begin(p.ProbeThings.PlayerActor, InsideCrateId, WorldThingsModule.TakeVerb.Name, new Portion(insideHolds!.Lots[0], 1UL));
            Check.Equal(null, beginTorch, "WorldUse took 1 torch from interior crate");
        });
        for (int i = 0; i < 10; i++) harness.Update();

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

        harness.Call(p =>
        {
            Check.That(!p.ProbePackScreen.HasPendingWorldUse
                && p.ProbePackScreen.LastWorldUseOutcome is { Status: UseStatus.Finished },
                $"PackScreen unwitnessed owned take settled Finished (outcome={p.ProbePackScreen.LastWorldUseOutcome})");
            p.ProbePackScreen.Close();

            // 3. Open doorway via WorldThingsModule UseThing, wait for swing, cross into room, open interior crate via PackScreen and take 1 torch.
            Vector3 doorCenter = layout.DoorWorldFloor + (Vector3.UnitY * 1.0f);
            PlacePlayerFacing(p, layout.DoorWorldFloor + new Vector3(0f, 0f, 1.15f), doorCenter);
            reachedDoor = p.ProbeThings.Pointing.At?.Id == DoorId
                && p.ProbeThings.Pointing.Offered.Any(u => u.Verb.Name == WorldThingsModule.OpenVerb.Name && u.WhyNot is null && !u.Minded);
            p.ProbeThings.UseThing(DoorId, WorldThingsModule.OpenVerb.Name);
        });
        for (int i = 0; i < 45; i++) harness.Update();

        harness.Call(p =>
        {
            Vector3 eye = p.ProbePlayer.LocalEyePosition;
            Vector3 insideLocal = p.ProbeFrame.ToLocal(layout.InsideCrateWorld) + (Vector3.UnitY * 0.45f);
            insideVisibleWhenOpen = !p.ProbeBarriers.Current.Stops(Reaching.Look, eye, insideLocal);

            PlacePlayerFacing(p, layout.InsideCrateWorld + new Vector3(0f, 0f, 1.15f), layout.InsideCrateWorld + (Vector3.UnitY * 0.45f));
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

    private static (Vector3 BaseFeet, Vector3 StaleClearingWorld, Vector3 HiddenLiveWorld, string LiveXToken, string LiveZToken)
        SetupStaleReportScenario(ProductHarness harness, string hiddenCaravanId, string privateGuardHolder)
    {
        Vector3 baseFeet = default;
        Vector3 staleClearingWorld = default;
        Vector3 hiddenLiveWorld = default;

        harness.Call(p =>
        {
            if (!p.ProbeCombat.IsRightStowed) p.ProbeCombat.ToggleWeaponReady();
        });
        for (int i = 0; i < 10; i++) harness.Update();

        harness.Call(p =>
        {
            Vector3 startFeet = p.ProbePlayer.WorldFeetPosition;
            double px = Math.Floor(startFeet.X) + 0.5d;
            double pz = Math.Floor(startFeet.Z) + 0.5d;
            double py = p.ProbeTerrain.GroundAt(px, pz);
            p.ProbePlayer.Teleport(px, py + 0.05d, pz);
            p.ProbePlayer.LookTo(0d, 0d);
            baseFeet = new Vector3((float)px, (float)py, (float)pz);

            // Stale reported clearing lies 6 m east; live hidden caravan is actually 24 m north & 11 m west!
            double clearX = px + 6.0d;
            double clearZ = pz;
            double clearY = p.ProbeTerrain.GroundAt(clearX, clearZ);
            staleClearingWorld = new Vector3((float)clearX, (float)clearY, (float)clearZ);

            double liveX = px - 11.75d;
            double liveZ = pz - 24.5d;
            double liveY = p.ProbeTerrain.GroundAt(liveX, liveZ);
            hiddenLiveWorld = new Vector3((float)liveX, (float)liveY, (float)liveZ);

            ExpeditionRoads roads = p.ProbeRoads!;
            WanderingNoticingModule noticing = p.ProbeNoticing!;
            double now = roads.Clock.Now;

            // 1. Deliver a stale dated dispatch via real ExpeditionRoads (SightingRecord in shared Knowledge).
            Spot staleSpot = new("overworld", staleClearingWorld, MathF.PI * 0.5f);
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
        return (baseFeet, staleClearingWorld, hiddenLiveWorld, liveXToken, liveZToken);
    }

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
