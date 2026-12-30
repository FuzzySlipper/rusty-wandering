using System.Numerics;
using CraftSurvive.Game.Modules.Inventory;
using CraftSurvive.Game.Modules.Noticing;
using CraftSurvive.Game.Modules.Quests;
using CraftSurvive.Game.Modules.Towns;
using Rusty.Engine.Debugging;
using Rusty.Engine.Entities;
using RustyWorlds.Actors;
using RustyWorlds.Containers;
using RustyWorlds.Developing;
using RustyWorlds.Handling;
using RustyWorlds.Noticing;
using RustyWorlds.Playing;
using RustyWorlds.Questing;

namespace CraftSurvive.Game.Tests;

/// <summary>
/// Live <see cref="CraftSurviveProduct"/> proofs for #13265 Round 2 findings:
/// <list type="bullet">
/// <item><c>R13265-1</c>: ordinary inventory/drop/trade mutations through production <see cref="CraftSurviveProduct"/>
/// callbacks keep dispatch waits asleep (<see cref="Wait.Of"/> + scoped followed-history diffs), while actual
/// dispatch loss wakes <c>dispatch-lost</c>.</item>
/// <item><c>R13265-2</c>: production <c>quests.BindKnowledge(noticing.Knowledge, ...)</c> persists delivery and
/// asker knowledge through <see cref="WanderingNoticingModule"/> across both pre-report and post-report reloads
/// on a shared persistence root.</item>
/// </list>
/// </summary>
internal static class QuestAndNoticingRuns
{
    internal static void ProductBindKnowledgeAndScopedItemMoved()
    {
        string tempDir = Directory.CreateTempSubdirectory("actions-quests-knowledge-").FullName;
        try
        {
            string questName = "";
            string dispatchName = "";
            string originTownKey = "";
            string originTownName = "";
            string originService = "";
            double deadlineSeconds = 0d;

            // 1. Live CraftSurviveProduct session 1: verify BindKnowledge, scoped NotifyItemMoved on ordinary drop/inventory/trade,
            //    deliver on time, advance past almanac press deadline, and save through FlushExpeditionSaves().
            using (ProductHarness harness = new(tempDir))
            {
                for (int i = 0; i < 4; i++) harness.Update();

                harness.Call(p =>
                {
                    WanderingNoticingModule noticing = p.ProbeNoticing
                        ?? throw new InvalidOperationException("CraftSurviveProduct must initialize WanderingNoticingModule.");
                    QuestsModule quests = p.ProbeQuests;
                    Check.That(ReferenceEquals(quests.Knowledge, noticing.Knowledge),
                        "CraftSurviveProduct binds QuestsModule.Knowledge directly to WanderingNoticingModule.Knowledge (#13265 R13265-2)");

                    QuestsDebugModule qDebug = new(() => quests.Quests, () => quests.Clock, QuestsModule.FormatWorldTime, new Meddling());
                    Check.That(qDebug.Make("silent", SilentSignalPost.WordReachesYou).Succeeded
                        && qDebug.Make("silent", SilentSignalPost.Accepted).Succeeded,
                        "live product advanced frontier ask to Accepted");

                    Quest askQuest = quests.Quests.All.Single();
                    questName = askQuest.Name;
                    FrontierAskState ask = quests.AskOf(questName)!;
                    dispatchName = ask.DispatchName;
                    originTownKey = ask.OriginTownKey;
                    originTownName = ask.OriginTownName;
                    originService = ask.OriginService;
                    deadlineSeconds = ask.DeadlineSeconds;

                    // R13265-1: ordinary unfollowed item addition, slot move, drop to world (production OnDropSlotToWorld),
                    // and trade callback MUST emit zero ItemMoved tells and keep dispatch waits asleep!
                    quests.Clock.Look();
                    long tellsBefore = quests.ItemMovedTellCount;
                    long evalsBefore = quests.DispatchWaitEvaluationCount;

                    int freeSlot = -1;
                    Check.That(p.ProbeHoldings.Change(edit =>
                    {
                        p.ProbeHoldings.Add(edit, ItemCatalog.Ration, 2);
                        return null;
                    }, new Cause("packed", p.ProbeHoldings.Provenance.PlayerActor)) is null, "added unfollowed rations");
                    p.ProbeInventory.RefreshAfterExternalTransfer(); // fires inventory.OnInventoryMutated -> quests.NotifyItemMoved()
                    Check.Equal(tellsBefore, quests.ItemMovedTellCount,
                        "production InventoryModule refresh after unfollowed add emits zero ItemMoved tells (#13265 R13265-1)");
                    Check.Equal(evalsBefore, quests.DispatchWaitEvaluationCount,
                        "production InventoryModule refresh leaves dispatch waits asleep (#13265 R13265-1)");

                    freeSlot = p.ProbeHoldings.Held().First(s => s.Item.Id == ItemCatalog.Ration.Id && p.ProbeHoldings.FollowedNameOfSlot(s.Slot) is null).Slot;
                    string dropMsg = p.ProbeInventory.Drop(freeSlot, 1); // fires production OnDropSlotToWorld -> worldThings.DropFromPackSlot -> quests.NotifyItemMoved()
                    Check.That(!dropMsg.StartsWith("drop refused", StringComparison.OrdinalIgnoreCase),
                        $"dropped unrelated ration to ground ({dropMsg})");
                    Check.Equal(tellsBefore, quests.ItemMovedTellCount,
                        "production Drop of unrelated item emits zero ItemMoved tells (#13265 R13265-1)");
                    Check.Equal(evalsBefore, quests.DispatchWaitEvaluationCount,
                        "production Drop of unrelated item leaves dispatch waits asleep (#13265 R13265-1)");

                    // Production trade mutation callback (OnTradeMutated -> quests.NotifyItemMoved()) after unrelated pack change:
                    p.ProbeTrade.OnTradeMutated?.Invoke();
                    Check.Equal(tellsBefore, quests.ItemMovedTellCount,
                        "production OnTradeMutated after unrelated change emits zero ItemMoved tells (#13265 R13265-1)");
                    Check.Equal(evalsBefore, quests.DispatchWaitEvaluationCount,
                        "production OnTradeMutated leaves dispatch waits asleep (#13265 R13265-1)");

                    // Deliver dispatch on time via production BuildTownTopics -> TopicDeliver:
                    TownExtraTopic deliver = quests.BuildTownTopics(ask.DestinationTownKey, ask.DestinationTownName, "inn")
                        .Single(t => t.Key == QuestsModule.TopicDeliver);
                    TownExtraTopicOutcome deliverOut = deliver.Run();
                    Check.That(deliverOut.Done && askQuest.Has(SilentSignalPost.DispatchDelivered) && !askQuest.IsKnown,
                        "live product delivered dispatch on time with IsKnown=false before reporting (#13265 R13265-2)");
                    Check.That(noticing.Unsaved,
                        "live product delivery marked WanderingNoticingModule unsaved via BindKnowledge (#13265 R13265-2)");

                    // Advance quest clock past deadline after on-time delivery and save via production FlushExpeditionSaves():
                    quests.SyncClockJump(deadlineSeconds + 600d);
                    Check.That(askQuest.IsOpen && askQuest.End is null,
                        "live product keeps delivered ask open past almanac press deadline");
                    Check.That(p.ProbeFlushExpeditionSaves(),
                        "live product FlushExpeditionSaves succeeded before reporting (#13265 R13265-2)");
                });
            }

            // 2. Live CraftSurviveProduct session 2 (reload BEFORE reporting): pending TopicReport stays available,
            //    reporting settles quest + records Knowledge on asker -> FlushExpeditionSaves()!
            using (ProductHarness reloadBeforeReport = new(tempDir))
            {
                for (int i = 0; i < 4; i++) reloadBeforeReport.Update();

                reloadBeforeReport.Call(p =>
                {
                    WanderingNoticingModule noticing = p.ProbeNoticing!;
                    QuestsModule quests = p.ProbeQuests;
                    Quest restored = quests.Quests.Of(questName)!;
                    Check.That(restored.IsOpen && restored.Has(SilentSignalPost.DispatchDelivered) && !restored.IsKnown,
                        "live product reload before report preserves delivered open ask with IsKnown=false (#13265 R13265-2)");
                    Check.That(noticing.Knowledge.GoesBy(SilentSignalPost.PlayerHolderId, questName, quests.Clock.Now).Goes?.Account.What == SilentSignalPost.WordDeliveredWhat,
                        "live product reload before report preserves firsthand player delivery Knowledge (#13265 R13265-2)");

                    TownExtraTopic? reportTopic = quests.BuildTownTopics(originTownKey, originTownName, originService)
                        .SingleOrDefault(t => t.Key == QuestsModule.TopicReport);
                    Check.That(reportTopic is not null && string.IsNullOrEmpty(reportTopic.Reason),
                        "live product reload before report keeps pending TopicReport available (#13265 R13265-2)");

                    TownExtraTopicOutcome reported = reportTopic!.Run();
                    Check.That(reported.Done && restored.End == SilentSignalPost.EndSettled && restored.IsKnown,
                        "live product TopicReport flips IsKnown=true and settles ask (#13265 R13265-2)");
                    Check.That(noticing.Unsaved,
                        "live product TopicReport marked WanderingNoticingModule unsaved via BindKnowledge (#13265 R13265-2)");
                    Check.That(p.ProbeFlushExpeditionSaves(),
                        "live product FlushExpeditionSaves succeeded after reporting (#13265 R13265-2)");
                });
            }

            // 3. Live CraftSurviveProduct session 3 (reload AFTER reporting): restored settled quest MUST retain IsKnown=true and quests.why!
            using (ProductHarness reloadAfterReport = new(tempDir))
            {
                for (int i = 0; i < 4; i++) reloadAfterReport.Update();

                reloadAfterReport.Call(p =>
                {
                    QuestsModule quests = p.ProbeQuests;
                    Quest restoredSettled = quests.Quests.Of(questName)!;
                    Check.Equal(SilentSignalPost.EndSettled, restoredSettled.End,
                        "live product reload after report restores settled end (#13265 R13265-2)");
                    Check.That(restoredSettled.IsKnown,
                        "live product reload after report retains Quest.IsKnown=true via product BindKnowledge (#13265 R13265-2)");

                    QuestsDebugModule qDebug = new(() => quests.Quests, () => quests.Clock, QuestsModule.FormatWorldTime, new Meddling());
                    DebugCommandResult why = qDebug.Why("silent");
                    Check.That(why.Succeeded
                        && why.Message.Contains("settled", StringComparison.Ordinal)
                        && why.Message.Contains("They know that it is done", StringComparison.Ordinal),
                        $"live product reloaded quests.why retains 'They know that it is done' ({why.Message})");

                    // 4. Live product actual dispatch loss through production NotifyItemMoved() still wakes DispatchLost!
                    p.ProbeHoldings.Provenance.ClearHistories();
                    quests.Restart();
                    Check.That(qDebug.Make("silent", SilentSignalPost.WordReachesYou).Succeeded
                        && qDebug.Make("silent", SilentSignalPost.Accepted).Succeeded,
                        "live product started fresh accepted ask for dispatch-loss wake check");
                    Quest lossQuest = quests.Quests.All.Single();
                    string lossDispatch = quests.AskOf(lossQuest.Name)!.DispatchName;
                    int lossSlot = p.ProbeHoldings.Held().Single(s => p.ProbeHoldings.FollowedNameOfSlot(s.Slot) == lossDispatch).Slot;

                    // Destroy the actual dispatch by ending a temporary container holding it (and also verify parameterless NotifyItemMoved wakes loss):
                    Container lossBox = new(new EntityId(0xE_9955UL));
                    p.ProbeHoldings.Provenance.RegisterContainer(
                        "chest:actions:loss",
                        lossBox,
                        "broken crate",
                        new Spot(HoldingsProvenance.OverworldPlace, Vector3.Zero),
                        FollowedBindingLocation.WorldContainer);
                    using (ContainerEdit move = p.ProbeHoldings.Containers.Edit(new Cause(Became.PutIn, p.ProbeHoldings.Provenance.PlayerActor)))
                    {
                        Check.Equal(1UL, move.MoveStack(p.ProbeHoldings.Pack, lossBox, InventorySlots.Stack(lossSlot), 1UL, WhenFull.RefuseAll).Moved,
                            "stashed dispatch into crate");
                        Check.That(move.Publish(), "published move into crate");
                    }
                    long tellsBeforeLoss = quests.ItemMovedTellCount;
                    p.ProbeHoldings.Provenance.EndContainer("chest:actions:loss", lossBox, new Cause(Became.BrokenToPieces, p.ProbeHoldings.Provenance.PlayerActor));
                    Check.That(quests.ItemMovedTellCount > tellsBeforeLoss && lossQuest.End == SilentSignalPost.EndDispatchLost,
                        "actual dispatch destruction wakes DispatchLost cleanly in live product (#13265 R13265-1)");
                });
            }
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }
}
