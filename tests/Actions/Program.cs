using System.Diagnostics;
using CraftSurvive.Game.Tests;

// Deterministic baseline recordings of Wandering's controls, combat input, paused Player Menu,
// Command Radial handoff, hotbar selection/bindings, and pack item use (#12725, Step 0 of #12724).
// Explicitly excludes the prototype dig/place/brush/line/build-mode controls that Step 2 removes.
// With names given, only matching runs play; RECORD_RUNS=<folder> writes every transcript out.
Lazy<Stage> stage = new(() => new Stage());
(string Name, Action Play)[] runs =
[
    ("input-movement-edges", () => InputRuns.MovementAndEdges(stage.Value)),
    ("input-clear-and-handoff", () => InputRuns.ClearAndHandoff(stage.Value)),
    ("input-climb-grace", () => InputRuns.ClimbGrace(stage.Value)),
    ("player-onfoot-and-body-recovery", () => OnFootAndRecoveryRuns.PlayerOnFootAndRecovery()),
    ("player-water-and-airway", () => WaterAndAirwayRuns.PlayerWaterAndAirway()),
    ("first-person-rig-view-stick-motion-recovery", () => FirstPersonRigRuns.ViewStickMotionAndOriginOf()),
    ("combat-strike-and-stance", () => CombatRuns.StrikeAndStance(stage.Value)),
    ("combat-firearm-ads", () => CombatRuns.FirearmAds(stage.Value)),
    ("holding-swaps-support-reload-save-and-hidden-view", () => HoldingRuns.SwapsSupportReloadSaveAndHiddenView(stage.Value)),
    ("firearm-armory-reloads-and-handling", () => FirearmRuns.ArmoryReloadsAndHandling(stage.Value)),
    ("firearm-ballistics-and-penetration", () => FirearmRuns.BallisticsPenetrationAndEffects()),
    ("firearm-holds-and-bystanders", () => FirearmRuns.HoldsAndBystanderProtection()),
    ("live-strikes-melee-and-stagger", () => FirearmRuns.LiveStrikesMeleeAndStagger()),
    ("shared-blasts-cover-chains-and-protection", () => BlastRuns.SharedBlastsCoverChainsAndProtection()),
    ("shared-blasts-player-input-and-chains", () => BlastRuns.PlayerInputChargesAndChains()),
    ("active-fight-save-and-restore", () => BlastRuns.ActiveFightSaveAndRestore()),
    ("active-fight-fresh-load-and-threats", () => BlastRuns.FreshWorldLoadAndThreatIdentity()),
    ("menu-paused-claims", () => MenuAndRadialRuns.PausedMenuClaims(stage.Value)),
    ("menu-radial-and-payloads", () => MenuAndRadialRuns.RadialAndPayloads(stage.Value)),
    ("hotbar-selection-and-bindings", () => HotbarAndPackRuns.SelectionAndBindings(stage.Value)),
    ("pack-spend-and-use", () => HotbarAndPackRuns.SpendOrderAndPackUse(stage.Value)),
    ("step2-context-sets-and-key-fixes", () => Step2Runs.ContextSetsAndKeyFixes(stage.Value)),
    ("step2-pickaxe-dig-and-words", () => Step2Runs.PickaxeDigAndWords(stage.Value)),
    ("step2-use-key-and-interactions", () => Step2Runs.UseKeyAndInteractions(stage.Value)),
    ("step3-options-and-live-apply", () => Step3Runs.OptionsAndLiveApply()),
    ("step3-rebinding-and-prompts", () => Step3Runs.RebindingAndDynamicPrompts()),
    ("step4-stick-curve-and-paused-turning", () => Step4Runs.StickCurveAndPausedTurning()),
    ("step4-aim-assist-foes-and-world", () => Step4Runs.AimAssistFoesAndWorldTargets()),
    ("step4-action-completeness", () => Step4Runs.ActionCompletenessAudit()),
    ("step4-controller-combat-run", () => Step4Runs.ControllerCombatEncounterRun()),
    ("step5-shared-hotbar-save-and-modes", () => Step5Runs.SharedHotbarSaveAndModes()),
    ("step5-pickups-and-live-usability", () => Step5Runs.PickupsAndLiveUsability()),
    ("step5-build-tool-and-words-parity", () => Step5Runs.BuildToolAndWordsParity()),
    ("step6-pack-use-timings-and-busy", () => Step6Runs.PackUseTimingsAndBusy(stage.Value)),
    ("step6-full-satiety-and-one-at-a-time", () => Step6Runs.FullSatietyOneAtATimeAndLastItemNotice(stage.Value)),
    ("step6-paused-owed-time-and-save-persistence", () => Step6Runs.PausedOwedTimeAndSavePersistence()),
    ("step6-actions-md-fault-audit", () => Step6Runs.ActionsMdFaultAudit()),
    ("pack-discard-and-move-safety", () => PackSafetyRuns.DiscardAndMoveItemIdentity(stage.Value)),
    ("quest-noticing-reload-and-scoped-moves", () => QuestAndNoticingRuns.ProductBindKnowledgeAndScopedItemMoved()),
    ("carrying-gaze-hands-radial-and-reload", () => CarryingRuns.ProductCarryingGazeHandsRadialAndReload()),
    ("carrying-ready-weapon-and-typed-lift-refusals", () => CarryingRuns.ReadyWeaponAndTypedLiftRefusals()),
    ("carrying-separate-space-save-reload", () => CarryingRuns.SeparateSpaceSaveAndReloadBeforeReturning()),
    ("carrying-separate-space-relift-flush", () => CarryingRuns.SeparateSpacePutDownAndReliftFlushBeforeReturning()),
    ("carrying-dungeon-place-and-throw-hit", () => CarryingRuns.DungeonCarryPlaceAndThrowHit()),
    ("carrying-dungeon-teleport-and-rollback", () => CarryingRuns.DungeonTeleportWithHeldGoodsAndFailureRollback()),
    ("taking-witnesses-prevented-carryoff-and-reload", () => TakingRuns.ProductTakingWitnessesPreventedCarryOffAndReload()),
    ("taking-generated-town-goods-revisit-and-tellon", () => TakingRuns.GeneratedTownOwnedGoodsRevisitAndWitnessReporting()),
    ("taking-shop-shelf-pending-take-reload", () => TakingRuns.ShopShelfPendingTakeSurvivesFullProductReload()),
    ("agent-qa-owned-item-doorway-parity", () => AgentQaLoopRuns.OwnedItemAndDoorwayParityWithRepro()),
    ("agent-qa-stale-report-no-leak", () => AgentQaLoopRuns.StaleReportBlindAgentWithoutGroundTruthLeakage()),
    ("agent-qa-space-transition", () => AgentQaLoopRuns.SpaceTransitionRefreshesOcclusionAndUseBindings()),
    ("agent-qa-focus-holds-stalled", () => AgentQaLoopRuns.ScreenFocusHoldsAndStalledTimedCommands()),
];

foreach ((string name, Action play) in runs.Where(run => args.Length == 0 || args.Any(asked => run.Name.StartsWith(asked, StringComparison.Ordinal))))
{
    Stopwatch clock = Stopwatch.StartNew();
    Check.Section(name, play);
    if (args.Length > 0) Console.WriteLine($"{name}: {clock.ElapsedMilliseconds} ms");
}

if (stage.IsValueCreated) stage.Value.Dispose();
return Check.Finish("Actions");
