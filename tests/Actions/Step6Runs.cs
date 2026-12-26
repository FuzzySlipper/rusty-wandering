using System.Text.Json;
using CraftSurvive.Game.Modules.Actions;
using CraftSurvive.Game.Modules.Building;
using CraftSurvive.Game.Modules.Inventory;
using CraftSurvive.Game.Modules.Player;
using CraftSurvive.Game.Modules.Survival;
using CraftSurvive.Game.Modules.World;
using Rusty.Engine;

namespace CraftSurvive.Game.Tests;

/// <summary>
/// Step 6 (#12730) verification of <see cref="RustyWorlds.Handling.PackUses"/>:
/// <list type="bullet">
/// <item><c>Meat</c>/<c>Ration</c> (<c>1.5 s</c>), <c>Bandage</c> (<c>2.0 s</c>), and <c>Torch</c> (<c>0.5 s</c>) instant effects + <c>Keeps</c> hold-up blocking subsequent uses and hand-busy actions until recovery expires.</item>
/// <item>Full-satiety refusal (execution + hotbar dimming + idle recovery) and <c>"eat ration"</c>/<c>"eat meat"</c> one-at-a-time (<see cref="RustyWorlds.Handling.Verb.OneAtATime"/>).</item>
/// <item>Post-use notifications firing via <see cref="RustyWorlds.Handling.IUseRules.Told"/> including when spending the final item of a stack (<c>1 → 0</c>).</item>
/// <item>Paused pack use (<c>#11784</c>) owing play time upon resume and persisting owed hold-up time across real saves (<c>msg 55868</c>).</item>
/// <item>Complete audit of every Wandering fault from <c>docs/actions.md</c>.</item>
/// </list>
/// </summary>
internal static class Step6Runs
{
    private static Dictionary<int, (bool Usable, string Refusal, string Kind, string Id, int Count)> ReadProjectedHotbar(string json)
    {
        Dictionary<int, (bool, string, string, string, int)> result = [];
        using JsonDocument doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("hotbarEntries", out JsonElement entries)) return result;
        foreach (JsonElement entry in entries.EnumerateArray())
        {
            int slot = entry.GetProperty("slot").GetInt32();
            result[slot] = (
                entry.GetProperty("usable").GetBoolean(),
                entry.GetProperty("refusal").GetString() ?? "",
                entry.GetProperty("kind").GetString() ?? "",
                entry.GetProperty("id").GetString() ?? "",
                entry.GetProperty("count").GetInt32());
        }
        return result;
    }

    internal static void PackUseTimingsAndBusy(Stage stage)
    {
        using ActionSession session = new(stage);
        session.WaitForSpawnGround();

        stage.Call(_ =>
        {
            session.Inventory.Grant("ration", 2);  // slot 0
            session.Inventory.Grant("meat", 2);    // slot 1
            session.Inventory.Grant("bandage", 2); // slot 2
            session.Inventory.Grant("torch", 2);   // slot 3
            session.Survival.Set(20d, SurvivalRules.MaximumBreathSeconds);
            session.Player.Vitals.TakeHit(20, "step6");
            session.Player.LookTo(0d, -0.75d);
        });
        session.StepPlay();

        // 1. Ration: instant +40 satiety AND 1.5 s Keeps hold-up.
        Check.That(!session.Actions.PackUses.IsBusy, "player starts not busy");
        double satBeforeRation = session.Survival.State.Satiety;
        session.StepPlay(InputEvents.Key(KeyboardControl.Digit1, InputEdge.Pressed), InputEvents.Key(KeyboardControl.Digit1, InputEdge.Released));
        Check.That(Math.Abs(session.Survival.State.Satiety - (satBeforeRation + 40d)) < 0.05d,
            "ration restores +40 satiety immediately (#12730)");
        Check.Equal(1, session.Inventory.Count(ItemCatalog.Ration), "ration consumes 1 immediately");
        Check.That(session.Actions.PackUses.IsBusy, "ration sets PackUses.IsBusy immediately");
        Check.That(MathF.Abs(session.Actions.PackUses.OwedSeconds - WanderingPackUses.EatKeepSeconds) < 0.05f,
            $"ration owes {WanderingPackUses.EatKeepSeconds:F1} s (got {session.Actions.PackUses.OwedSeconds:F3} s)");

        // While held up by ration (1.5 s): another pack use, melee strike, and hotbar preview are all blocked/dimmed!
        session.StepPlay(InputEvents.Key(KeyboardControl.Digit2, InputEdge.Pressed), InputEvents.Key(KeyboardControl.Digit2, InputEdge.Released));
        Check.Equal(2, session.Inventory.Count(ItemCatalog.Meat), "cannot eat meat while held up by ration (#12730)");

        session.StepPlay(InputEvents.PointerButton(PointerButton.Primary, InputEdge.Pressed), InputEvents.PointerButton(PointerButton.Primary, InputEdge.Released));
        Check.That(!session.Combat.Swing.Busy, "cannot start a melee strike while hands are held up by pack use (#12730)");

        Dictionary<int, (bool Usable, string Refusal, string Kind, string Id, int Count)> busyHotbar = ReadProjectedHotbar(session.LatestProjectionJson());
        Check.That(!busyHotbar[1].Usable && !busyHotbar[2].Usable && !busyHotbar[3].Usable,
            "visible hotbar consumables dim while PackUses.IsBusy (#12730)");

        // Still busy at ~1.2 s (72 frames total), then automatically recovers by 1.55 s (95 frames) via PLAIN IDLE updates!
        for (int i = 0; i < 70; i++) session.StepPlay();
        Check.That(session.Actions.PackUses.IsBusy && session.Actions.PackUses.OwedSeconds > 0.2f,
            $"still held up ~1.2 s into 1.5 s ration recovery (left={session.Actions.PackUses.OwedSeconds:F3} s)");
        for (int i = 0; i < 25; i++) session.StepPlay();
        Check.That(!session.Actions.PackUses.IsBusy && session.Actions.PackUses.OwedSeconds <= 0f,
            "ration 1.5 s hold-up drains to 0 cleanly on idle play updates (#12730)");
        Dictionary<int, (bool Usable, string Refusal, string Kind, string Id, int Count)> recoveredHotbar = ReadProjectedHotbar(session.LatestProjectionJson());
        Check.That(recoveredHotbar[1].Usable && recoveredHotbar[2].Usable && recoveredHotbar[3].Usable,
            "visible hotbar consumables recover usable=true automatically on idle update once hold-up expires (#12730)");

        // 2. Meat: instant +12 satiety AND 1.5 s Keeps hold-up.
        double satBeforeMeat = session.Survival.State.Satiety;
        session.StepPlay(InputEvents.Key(KeyboardControl.Digit2, InputEdge.Pressed), InputEvents.Key(KeyboardControl.Digit2, InputEdge.Released));
        Check.That(Math.Abs(session.Survival.State.Satiety - (satBeforeMeat + 12d)) < 0.05d,
            "meat restores +12 satiety immediately (#12730)");
        Check.That(MathF.Abs(session.Actions.PackUses.OwedSeconds - WanderingPackUses.EatKeepSeconds) < 0.05f,
            $"meat owes {WanderingPackUses.EatKeepSeconds:F1} s (got {session.Actions.PackUses.OwedSeconds:F3} s)");
        for (int i = 0; i < 95; i++) session.StepPlay();
        Check.That(!session.Actions.PackUses.IsBusy, "meat 1.5 s hold-up clears cleanly");

        // 3. Bandage: instant heal AND 2.0 s Keeps hold-up.
        int hpBeforeBandage = session.Player.Vitals.State.Health;
        session.StepPlay(InputEvents.Key(KeyboardControl.Digit3, InputEdge.Pressed), InputEvents.Key(KeyboardControl.Digit3, InputEdge.Released));
        Check.That(session.Player.Vitals.State.Health > hpBeforeBandage, "bandage heals immediately (#12730)");
        Check.That(MathF.Abs(session.Actions.PackUses.OwedSeconds - WanderingPackUses.BandageKeepSeconds) < 0.05f,
            $"bandage owes {WanderingPackUses.BandageKeepSeconds:F1} s (got {session.Actions.PackUses.OwedSeconds:F3} s)");

        // At 1.5 s (90 frames), bandage MUST still be busy (unlike 1.5 s food!).
        for (int i = 0; i < 90; i++) session.StepPlay();
        Check.That(session.Actions.PackUses.IsBusy && session.Actions.PackUses.OwedSeconds > 0.4f,
            $"bandage still busy at 1.5 s (2.0 s hold-up, left={session.Actions.PackUses.OwedSeconds:F3} s)");
        for (int i = 0; i < 35; i++) session.StepPlay();
        Check.That(!session.Actions.PackUses.IsBusy, "bandage 2.0 s hold-up clears cleanly after 2.0 s");

        // 4. Torch: instant light placement AND 0.5 s Keeps hold-up.
        long lightsBefore = session.Build.EntitiesPlaced;
        session.StepPlay(InputEvents.Key(KeyboardControl.Digit4, InputEdge.Pressed), InputEvents.Key(KeyboardControl.Digit4, InputEdge.Released));
        Check.Equal(lightsBefore + 1, session.Build.EntitiesPlaced, "torch places light immediately (#12730)");
        Check.Equal(1, session.Inventory.Count(ItemCatalog.Torch), "torch consumes 1 immediately");
        Check.That(MathF.Abs(session.Actions.PackUses.OwedSeconds - WanderingPackUses.TorchKeepSeconds) < 0.05f,
            $"torch owes {WanderingPackUses.TorchKeepSeconds:F1} s (got {session.Actions.PackUses.OwedSeconds:F3} s)");

        // Still busy at 0.25 s (15 frames), clear by 0.55 s (35 frames total), then melee strike works again!
        for (int i = 0; i < 15; i++) session.StepPlay();
        Check.That(session.Actions.PackUses.IsBusy, "torch still busy at 0.25 s");
        for (int i = 0; i < 20; i++) session.StepPlay();
        Check.That(!session.Actions.PackUses.IsBusy, "torch 0.5 s hold-up clears cleanly");

        session.StepPlay(InputEvents.PointerButton(PointerButton.Primary, InputEdge.Pressed), InputEvents.PointerButton(PointerButton.Primary, InputEdge.Released));
        Check.That(session.Combat.Swing.Busy, "melee strike succeeds again once PackUses hold-up expires (#12730)");
    }

    internal static void FullSatietyOneAtATimeAndLastItemNotice(Stage stage)
    {
        using ActionSession session = new(stage);
        session.WaitForSpawnGround();

        List<PackUseNotice> notices = [];
        session.Actions.PackUses.OnUsed += notices.Add;

        stage.Call(_ =>
        {
            session.Inventory.Grant("ration", 5); // slot 0
            session.Inventory.Grant("meat", 5);   // slot 1
            session.Inventory.Grant("bandage", 1);// slot 2 (single item for 1 -> 0 test)
            session.Inventory.Grant("torch", 1);  // slot 3 (single item for 1 -> 0 test)
            session.Survival.Set(SurvivalRules.MaximumSatiety, SurvivalRules.MaximumBreathSeconds);
            session.Player.LookTo(0d, -0.75d);
        });
        session.StepPlay();

        // 1. Full satiety refuses Ration and Meat in BOTH preview (Hotbar.Look) AND execution (hotbar + words)!
        Dictionary<int, (bool Usable, string Refusal, string Kind, string Id, int Count)> fullHotbar = ReadProjectedHotbar(session.LatestProjectionJson());
        Check.That(!fullHotbar[0].Usable && fullHotbar[0].Refusal.Contains(WanderingPackUses.AlreadyFullRefusal, StringComparison.OrdinalIgnoreCase),
            $"ration dims in hotbar at full satiety (got usable={fullHotbar[0].Usable}, refusal='{fullHotbar[0].Refusal}', #12730)");
        Check.That(!fullHotbar[1].Usable && fullHotbar[1].Refusal.Contains(WanderingPackUses.AlreadyFullRefusal, StringComparison.OrdinalIgnoreCase),
            $"meat dims in hotbar at full satiety (got usable={fullHotbar[1].Usable}, refusal='{fullHotbar[1].Refusal}', #12730)");

        string eatFullRation = stage.Call(_ => session.Actions.ExecuteWords("eat ration"));
        string eatFullMeat = stage.Call(_ => session.Actions.ExecuteWords("eat meat"));
        Check.That(eatFullRation.Contains("refused", StringComparison.OrdinalIgnoreCase) && eatFullRation.Contains(WanderingPackUses.AlreadyFullRefusal, StringComparison.OrdinalIgnoreCase),
            $"'eat ration' refuses at full satiety (got '{eatFullRation}', #12730)");
        Check.That(eatFullMeat.Contains("refused", StringComparison.OrdinalIgnoreCase) && eatFullMeat.Contains(WanderingPackUses.AlreadyFullRefusal, StringComparison.OrdinalIgnoreCase),
            $"'eat meat' refuses at full satiety (got '{eatFullMeat}', #12730)");
        Check.Equal(5, session.Inventory.Count(ItemCatalog.Ration), "refused ration is kept at full satiety");
        Check.Equal(5, session.Inventory.Count(ItemCatalog.Meat), "refused meat is kept at full satiety");
        Check.That(!session.Actions.PackUses.IsBusy, "refused full-satiety eating incurs zero hold-up");

        // Drop satiety -> idle update automatically recovers both food slots to usable=true!
        stage.Call(_ => session.Survival.Set(30d, SurvivalRules.MaximumBreathSeconds));
        session.StepPlay();
        Dictionary<int, (bool Usable, string Refusal, string Kind, string Id, int Count)> hungryHotbar = ReadProjectedHotbar(session.LatestProjectionJson());
        Check.That(hungryHotbar[0].Usable && hungryHotbar[1].Usable,
            "ration and meat hotbar slots flip to usable=true automatically on idle update once hungry (#12730)");

        // 2. "eat ration" and "eat meat" consume EXACTLY 1 at a time (Verb.OneAtATime), never the whole 5-stack!
        string ateRation = stage.Call(_ => session.Actions.ExecuteWords("eat ration"));
        Check.That(!ateRation.StartsWith("refused", StringComparison.OrdinalIgnoreCase), $"'eat ration' succeeds when hungry (got '{ateRation}')");
        Check.Equal(4, session.Inventory.Count(ItemCatalog.Ration), "'eat ration' consumes exactly 1 from a 5-stack (Verb.OneAtATime, #12730)");
        for (int i = 0; i < 95; i++) session.StepPlay();

        string ateMeat = stage.Call(_ => session.Actions.ExecuteWords("eat meat"));
        Check.That(!ateMeat.StartsWith("refused", StringComparison.OrdinalIgnoreCase), $"'eat meat' succeeds when hungry (got '{ateMeat}')");
        Check.Equal(4, session.Inventory.Count(ItemCatalog.Meat), "'eat meat' consumes exactly 1 from a 5-stack (Verb.OneAtATime, #12730)");
        for (int i = 0; i < 95; i++) session.StepPlay();

        // 3. Post-use notifications fire via IUseRules.Told INCLUDING on the last item of a stack (1 -> 0)!
        int noticesBeforeLastBandage = notices.Count;
        stage.Call(_ => session.Player.Vitals.TakeHit(15, "step6-last"));
        string appliedLast = stage.Call(_ => session.Actions.ExecuteWords("bandage"));
        Check.That(!appliedLast.StartsWith("refused", StringComparison.OrdinalIgnoreCase), $"'bandage' succeeds on last bandage (got '{appliedLast}')");
        Check.Equal(0, session.Inventory.Count(ItemCatalog.Bandage), "last bandage stack emptied (1 -> 0)");
        Check.Equal(noticesBeforeLastBandage + 1, notices.Count, "post-use notification fires when last bandage is spent (#12730)");
        PackUseNotice lastBandageNotice = notices[^1];
        Check.Equal("bandage", lastBandageNotice.ItemId, "last-item bandage notice preserves item id after stack empties");
        Check.Equal(0, lastBandageNotice.RemainingCount, "last-item bandage notice reports remaining count 0");
        for (int i = 0; i < 125; i++) session.StepPlay();

        int noticesBeforeLastTorch = notices.Count;
        string placedLastTorch = stage.Call(_ => session.Actions.ExecuteWords("place torch"));
        Check.That(!placedLastTorch.StartsWith("refused", StringComparison.OrdinalIgnoreCase), $"'place torch' succeeds on last torch (got '{placedLastTorch}')");
        Check.Equal(0, session.Inventory.Count(ItemCatalog.Torch), "last torch stack emptied (1 -> 0)");
        Check.Equal(noticesBeforeLastTorch + 1, notices.Count, "post-use notification fires when last torch is spent (#12730)");
        PackUseNotice lastTorchNotice = notices[^1];
        Check.Equal("torch", lastTorchNotice.ItemId, "last-item torch notice preserves item id after stack empties");
        Check.Equal(0, lastTorchNotice.RemainingCount, "last-item torch notice reports remaining count 0");
        for (int i = 0; i < 35; i++) session.StepPlay();

        // Also test last food item (drop 3 of remaining 4 meat so 1 remains, then eat the last meat 1 -> 0).
        stage.Call(_ =>
        {
            int meatSlot = session.Inventory.Held().First(s => s.Item == ItemCatalog.Meat).Slot;
            session.Inventory.Drop(meatSlot, 3);
            session.Survival.Set(40d, SurvivalRules.MaximumBreathSeconds);
        });
        Check.Equal(1, session.Inventory.Count(ItemCatalog.Meat), "1 meat left for last-item eat check");
        int noticesBeforeLastMeat = notices.Count;
        string ateLastMeat = stage.Call(_ => session.Actions.ExecuteWords("eat meat"));
        Check.That(!ateLastMeat.StartsWith("refused", StringComparison.OrdinalIgnoreCase), $"'eat meat' succeeds on last meat (got '{ateLastMeat}')");
        Check.Equal(0, session.Inventory.Count(ItemCatalog.Meat), "last meat stack emptied (1 -> 0)");
        Check.Equal(noticesBeforeLastMeat + 1, notices.Count, "post-use notification fires when last meat is spent (#12730)");
        Check.Equal("meat", notices[^1].ItemId, "last-item meat notice preserves item id after stack empties");
        Check.Equal(0, notices[^1].RemainingCount, "last-item meat notice reports remaining count 0");
    }

    internal static void PausedOwedTimeAndSavePersistence()
    {
        string saveFolder = Directory.CreateTempSubdirectory("step6-packuse-save-").FullName;
        try
        {
            // Session 1 (#12787 / #12730):
            // - Eating or bandaging from a paused pack screen works at once and lets its hold-up time pass directly
            //   via PlayTime (alsoByHand: false), returning to paused automatically once done.
            // - Attempting a second pack use before the first finishes is refused (NotReady) — no pause-chaining!
            // - Pressing Pause while a deed is passing time calls PlayTime.Stop(), stops time passing, stays paused,
            //   and keeps the remaining owed time; unpausing enforces it and saving persists it across reload (#12730 msg 55868).
            using (ProductHarness session1 = new(saveFolder))
            {
                // Verify fresh/legacy save without player/pack-use-hold starts with 0 owed time.
                Check.That(!session1.Product.ProbeActions.PackUses.IsBusy && session1.Product.ProbeActions.PackUses.OwedSeconds == 0f,
                    "fresh/legacy save starts with 0 owed hold-up time (#12730)");

                session1.Call(p =>
                {
                    p.ProbeInventory.Grant("bandage", 3);
                    p.ProbeInventory.Grant("ration", 2);
                    p.ProbePlayer.Vitals.TakeHit(12, "step6-pause");
                    p.ProbeSurvival.Set(35d, SurvivalRules.MaximumBreathSeconds);
                });
                session1.Update();

                // Pause via Start (Button9) -> world stands still under "the pause" (PlayTime.Paused=true, Goes=false).
                session1.Update(InputEvents.ControllerButton(ControllerButton.Button9, InputEdge.Pressed), InputEvents.ControllerButton(ControllerButton.Button9, InputEdge.Released));
                Check.That(session1.Product.ProbePaused
                    && session1.Product.ProbeActions.PlayTime.HeldBy == "the pause"
                    && session1.Product.ProbeActions.PlayTime.HeldFast is null
                    && !session1.Product.ProbeActions.PlayTime.Goes,
                    "pausing holds the world via PlayTime ('the pause', HeldFast=null, Goes=false, #12787)");

                // 1. Complete a full Ration (1.5 s) while paused -> passes time directly and re-pauses automatically!
                double satBefore = session1.Product.ProbeSurvival.State.Satiety;
                long noticesBefore = session1.Product.ProbeActions.PackUses.PostUseCount;
                session1.Update(InputEvents.UiAction("""{"action":"use","item":"ration"}"""));
                Check.That(session1.Product.ProbeSurvival.State.Satiety > satBefore + 35d,
                    "paused ration restores satiety at once (#11784, #12787)");
                Check.Equal(noticesBefore + 1, session1.Product.ProbeActions.PackUses.PostUseCount,
                    "paused ration fires post-use notification");
                Check.That(session1.Product.ProbeActions.PlayTime.Goes && session1.Product.ProbeActions.PackUses.PassingInPause,
                    "paused ration lets play time pass directly via PlayTime.Begins (#12787)");
                Check.That(MathF.Abs(session1.Product.ProbeActions.PackUses.OwedSeconds - WanderingPackUses.EatKeepSeconds) < 0.05f,
                    $"paused ration starts 1.5 s hold-up (got {session1.Product.ProbeActions.PackUses.OwedSeconds:F3} s)");

                // While ration is passing time in pause, a second pack use (Bandage) is REFUSED (NotReady)!
                int bandagesWhileBusy = session1.Product.ProbeInventory.Count(ItemCatalog.Bandage);
                session1.Update(InputEvents.UiAction("""{"action":"use","item":"bandage"}"""));
                Check.Equal(bandagesWhileBusy, session1.Product.ProbeInventory.Count(ItemCatalog.Bandage),
                    "cannot chain a bandage while paused ration hold-up is still passing (#12787)");

                // Advance 95 updates (~1.58 s) while still paused -> ration completes and world returns to standing still!
                for (int i = 0; i < 95; i++) session1.Update();
                Check.That(session1.Product.ProbePaused && !session1.Product.ProbeActions.PlayTime.Goes && !session1.Product.ProbeActions.PackUses.IsBusy,
                    "after 1.5 s ration finishes in pause, PlayTime.Goes returns to false (paused again, #12787)");

                // 2. Now start a Bandage (2.0 s) while paused -> menuPassing projection flips 0 -> 1!
                //    Let 0.75 s pass, then test the UI claim path (menu-resume + simultaneous Escape/Start, R12826-1):
                //    1st press halts passing time via PlayTime.Stop(), stays paused (menuPaused=1, menuPassing=0);
                //    a late stopOnly claim on the next frame CANNOT undo the stop;
                //    2nd plain menu-resume unpauses into live play with ~1.25 s remaining!
                int ReadMenuFlag(ProductHarness h, string key)
                {
                    using JsonDocument doc = JsonDocument.Parse(h.LatestProjectionJson());
                    return doc.RootElement.TryGetProperty(key, out JsonElement el) ? el.GetInt32() : -1;
                }

                Check.Equal(0, ReadMenuFlag(session1, "menuPassing"), "menuPassing=0 while idle in pause (R12826-1)");
                int hpBefore = session1.Product.ProbePlayer.Vitals.State.Health;
                session1.Update(InputEvents.UiAction("""{"action":"use","item":"bandage"}"""));
                Check.That(session1.Product.ProbePlayer.Vitals.State.Health > hpBefore, "paused bandage heals at once (#11784, #12787)");
                Check.That(session1.Product.ProbeActions.PlayTime.Goes, "paused bandage lets play time pass directly (#12787)");
                Check.Equal(1, ReadMenuFlag(session1, "menuPassing"), "menuPassing=1 published while paused bandage passes time (R12826-1)");

                for (int i = 0; i < 45; i++) session1.Update(); // ~0.75 s passes -> ~1.25 s left
                float owedBeforeStop = session1.Product.ProbeActions.PackUses.OwedSeconds;
                Check.That(owedBeforeStop is > 1.15f and < 1.35f, $"~1.25 s remains after 0.75 s in pause (got {owedBeforeStop:F3} s)");

                // 1st press via UI menu-resume claim arriving TOGETHER with raw Escape + Start in the same update ->
                // StopOrResumeFromPause runs ONCE, stops passing time, stays paused, and publishes menuPassing=0 (R12826-1)!
                session1.Update(
                    InputEvents.WorldAction("""{"action":"menu-resume"}"""),
                    InputEvents.Key(KeyboardControl.Escape, InputEdge.Pressed),
                    InputEvents.ControllerButton(ControllerButton.Button9, InputEdge.Pressed));
                Check.That(session1.Product.ProbePaused && !session1.Product.ProbeActions.PlayTime.Goes,
                    "UI menu-resume + raw Escape/Start while passing stops time passing and stays paused (R12826-1)");
                Check.Equal(1, ReadMenuFlag(session1, "menuPaused"), "projection keeps menuPaused=1 after stopping passing deed (R12826-1)");
                Check.Equal(0, ReadMenuFlag(session1, "menuPassing"), "projection flips menuPassing=0 after PlayTime.Stop() (R12826-1)");

                // Late stopOnly claim arriving on the next frame (cross-frame race if raw Start arrived first) MUST stay paused!
                session1.Update(InputEvents.WorldAction("""{"action":"menu-resume","stopOnly":true}"""));
                Check.That(session1.Product.ProbePaused && !session1.Product.ProbeActions.PlayTime.Goes,
                    "late stopOnly menu-resume claim never undoes PlayTime.Stop() (R12826-1)");

                // Idle paused frames after Stop() must NOT drain remaining owed time!
                for (int i = 0; i < 30; i++) session1.Update();
                Check.That(MathF.Abs(session1.Product.ProbeActions.PackUses.OwedSeconds - owedBeforeStop) < 0.02f,
                    "stopped owed time does not drain while paused (#12787)");

                // 2nd plain UI menu-resume claim -> unpauses into live play with ~1.25 s still busy (R12826-1)!
                session1.Update(InputEvents.WorldAction("""{"action":"menu-resume"}"""));
                Check.That(!session1.Product.ProbePaused && session1.Product.ProbeActions.PackUses.IsBusy,
                    "second UI menu-resume unpauses into live play with remaining hold-up still busy (#12787, R12826-1)");

                // Anti-pause-chaining in combat: immediate strike AND immediate bandage are both refused!
                int bandagesAfterResume = session1.Product.ProbeInventory.Count(ItemCatalog.Bandage);
                session1.Update(InputEvents.PointerButton(PointerButton.Primary, InputEdge.Pressed), InputEvents.PointerButton(PointerButton.Primary, InputEdge.Released));
                Check.That(!session1.Product.ProbeCombat.Swing.Busy, "cannot strike while remaining hold-up is busy (#12730)");
                session1.Update(InputEvents.UiAction("""{"action":"use","item":"bandage"}"""));
                Check.Equal(bandagesAfterResume, session1.Product.ProbeInventory.Count(ItemCatalog.Bandage),
                    "cannot chain another bandage in live play while remaining hold-up is busy (#12730)");

                float owedBeforeSave = session1.Product.ProbeActions.PackUses.OwedSeconds;
                Check.That(owedBeforeSave is > 1.05f and < 1.30f,
                    $"~1.2 s owed remains before save (got {owedBeforeSave:F3} s)");
            }

            // Session 2: brand-new CraftSurviveProduct loaded from the exact same persistence folder!
            using (ProductHarness session2 = new(saveFolder))
            {
                float restoredOwed = session2.Product.ProbeActions.PackUses.OwedSeconds;
                Check.That(session2.Product.ProbeActions.PackUses.IsBusy && restoredOwed is > 1.05f and < 1.30f,
                    $"reloaded save restores remaining owed hold-up time (~1.2 s, got {restoredOwed:F3} s, #12730 msg 55868)");

                // Attempting to strike or eat/bandage immediately after reload is STILL blocked!
                session2.Update(InputEvents.PointerButton(PointerButton.Primary, InputEdge.Pressed), InputEvents.PointerButton(PointerButton.Primary, InputEdge.Released));
                Check.That(!session2.Product.ProbeCombat.Swing.Busy,
                    "reloaded owed hold-up still blocks combat strikes until remaining time elapses (#12730)");

                int bandagesOnReload = session2.Product.ProbeInventory.Count(ItemCatalog.Bandage);
                session2.Call(p => p.ProbePlayer.Vitals.TakeHit(10, "step6-reload"));
                session2.Update(InputEvents.UiAction("""{"action":"use","item":"bandage"}"""));
                Check.Equal(bandagesOnReload, session2.Product.ProbeInventory.Count(ItemCatalog.Bandage),
                    "reloaded owed hold-up still blocks pack use until remaining time elapses (#12730)");

                // Step remaining ~1.3 s (85 frames) -> owed time finishes draining and clears cleanly!
                for (int i = 0; i < 85; i++) session2.Update();
                Check.That(!session2.Product.ProbeActions.PackUses.IsBusy && session2.Product.ProbeActions.PackUses.OwedSeconds <= 0f,
                    "reloaded owed hold-up finishes draining in live play (#12730)");

                session2.Update(InputEvents.PointerButton(PointerButton.Primary, InputEdge.Pressed), InputEvents.PointerButton(PointerButton.Primary, InputEdge.Released));
                Check.That(session2.Product.ProbeCombat.Swing.Busy,
                    "combat strike works again once reloaded owed hold-up finishes (#12730)");
            }

            // Session 3: reloading AFTER owed time drained to 0 starts clean with 0 owed time!
            using (ProductHarness session3 = new(saveFolder))
            {
                Check.That(!session3.Product.ProbeActions.PackUses.IsBusy && session3.Product.ProbeActions.PackUses.OwedSeconds == 0f,
                    "cleared owed hold-up persists as 0 on subsequent reload (#12730)");
            }
        }
        finally
        {
            if (Directory.Exists(saveFolder))
                Directory.Delete(saveFolder, recursive: true);
        }
    }

    internal static void ActionsMdFaultAudit()
    {
        // Programmatic audit verifying every Wandering fault documented in docs/actions.md / builder-notes.md is fixed (#12724/#12730).
        // 1. KeyX belongs solely to Command Radial (no crouch/dive clash).
        Check.That(WanderingControls.Radial.Key.Equals((ActionControl)KeyboardControl.KeyX)
            && !WanderingControls.Crouch.Key.Equals((ActionControl)KeyboardControl.KeyX)
            && !WanderingControls.Crouch.SecondKey.Equals((ActionControl)KeyboardControl.KeyX),
            "docs/actions.md fault #1: KeyX clash eliminated (Radial only)");

        // 2. #11308 key moves & prototype removal: E=Use, F=Climb, V=ReadyWeapon, R=HotbarUse, RT=Primary, LT=Aim.
        Check.That(WanderingControls.Use.Key.Equals((ActionControl)KeyboardControl.KeyE)
            && WanderingControls.Use.Button == ControllerButton.Button2,
            "docs/actions.md / #11308: Use on KeyE / Button2");
        Check.That(WanderingControls.Climb.Key.Equals((ActionControl)KeyboardControl.KeyF)
            && WanderingControls.Climb.Button == ControllerButton.Button14,
            "docs/actions.md / #11308: Climb on KeyF / Button14");
        Check.That(WanderingControls.ReadyWeapon.Key.Equals((ActionControl)KeyboardControl.KeyV),
            "docs/actions.md / #11308: ReadyWeapon on KeyV");
        Check.That(WanderingControls.HotbarUse.Key.Equals((ActionControl)KeyboardControl.KeyR)
            && WanderingControls.HotbarUse.Button == ControllerButton.Button12,
            "docs/actions.md / #11308: HotbarUse on KeyR / Button12");
        Check.That(WanderingControls.Primary.Button == ControllerButton.Button7
            && WanderingControls.Aim.Button == ControllerButton.Button6,
            "docs/actions.md fault #6: controller RT=Primary (strike/tool), LT=Aim");

        // 3. No prototype dig/place/brush/build-mode/line actions remain in WanderingControls.All.
        HashSet<string> controlNames = WanderingControls.All.Select(a => a.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (string retired in new[] { "dig-key", "place-key", "brush-radius", "build-mode", "guideline-toggle" })
        {
            Check.That(!controlNames.Contains(retired), $"retired prototype control '{retired}' absent from WanderingControls.All");
        }

        // 4. Persisted saves include both PlayerHotbar (#12729) and PlayerPackUseHold (#12730).
        Check.That(SaveManifest.All.Contains(SaveManifest.PlayerHotbar),
            "docs/actions.md fault #9: PlayerHotbar persisted in SaveManifest.All (#12729)");
        Check.That(SaveManifest.All.Contains(SaveManifest.PlayerPackUseHold),
            "docs/actions.md / msg 55868: PlayerPackUseHold persisted in SaveManifest.All (#12730)");

        // 5. PackUses durations match Patch's settled timings and Verb.OneAtATime is enabled on all pack verbs.
        Check.Equal(1.5f, WanderingPackUses.EatKeepSeconds, "PackUses eat hold-up is 1.5 s");
        Check.Equal(2.0f, WanderingPackUses.BandageKeepSeconds, "PackUses bandage hold-up is 2.0 s");
        Check.Equal(0.5f, WanderingPackUses.TorchKeepSeconds, "PackUses torch hold-up is 0.5 s");
        Check.That(WanderingPackUses.EatVerb.OneAtATime
            && WanderingPackUses.BandageVerb.OneAtATime
            && WanderingPackUses.PlaceTorchVerb.OneAtATime,
            "all PackUses verbs enforce Verb.OneAtATime (#12730)");

        // 6. docs/actions.md building fault (#12730 R12730-1): two building presses in the SAME update must NOT
        //    cancel or lose a tap — compare two same-step KeyQ/KeyZ/Button13 press+release pairs against two
        //    separate updates from the exact same starting piece/material with BlacksmithHammer active.
        using ProductHarness buildHarness = new();
        buildHarness.Call(p =>
        {
            p.ProbePlayer.ReturnFromSeparateSpace();
            int hammerSlot = p.ProbeInventory.Held().First(c => c.Item == ItemCatalog.BlacksmithHammer).Slot;
            p.ProbeInventory.Equip(hammerSlot);
        });
        buildHarness.Update();
        Check.Equal(WanderingControls.Building, buildHarness.Product.ProbePlayer.InputState.LiveSet,
            "BlacksmithHammer activates Building context set for same-step tap check (R12730-1)");

        PieceKind startKind = buildHarness.Product.ProbePlayer.Pieces!.Kind;
        // Reference: two separate KeyQ taps across two updates from startKind.
        buildHarness.Update(InputEvents.Key(KeyboardControl.KeyQ, InputEdge.Pressed), InputEvents.Key(KeyboardControl.KeyQ, InputEdge.Released));
        buildHarness.Update(InputEvents.Key(KeyboardControl.KeyQ, InputEdge.Pressed), InputEvents.Key(KeyboardControl.KeyQ, InputEdge.Released));
        PieceKind expectedKindAfterTwoTaps = buildHarness.Product.ProbePlayer.Pieces!.Kind;
        Check.That(expectedKindAfterTwoTaps != startKind, "two separate KeyQ taps advance past startKind");

        // Cycle back to startKind, then deliver TWO KeyQ press+release pairs inside ONE single update!
        for (int i = 0; i < PieceCatalog.Kinds.Count && buildHarness.Product.ProbePlayer.Pieces!.Kind != startKind; i++)
            buildHarness.Update(InputEvents.Key(KeyboardControl.KeyQ, InputEdge.Pressed), InputEvents.Key(KeyboardControl.KeyQ, InputEdge.Released));
        Check.Equal(startKind, buildHarness.Product.ProbePlayer.Pieces!.Kind, "reset to startKind before same-step double KeyQ");

        buildHarness.Update(
            InputEvents.Key(KeyboardControl.KeyQ, InputEdge.Pressed), InputEvents.Key(KeyboardControl.KeyQ, InputEdge.Released),
            InputEvents.Key(KeyboardControl.KeyQ, InputEdge.Pressed), InputEvents.Key(KeyboardControl.KeyQ, InputEdge.Released));
        Check.Equal(expectedKindAfterTwoTaps, buildHarness.Product.ProbePlayer.Pieces!.Kind,
            "two KeyQ press/release pairs in one update advance identically to two separate taps (no cancellation, R12730-1)");

        // Same check on controller D-pad Down (Button13) cycle piece.
        for (int i = 0; i < PieceCatalog.Kinds.Count && buildHarness.Product.ProbePlayer.Pieces!.Kind != startKind; i++)
            buildHarness.Update(InputEvents.Key(KeyboardControl.KeyQ, InputEdge.Pressed), InputEvents.Key(KeyboardControl.KeyQ, InputEdge.Released));
        buildHarness.Update(
            InputEvents.ControllerButton(ControllerButton.Button13, InputEdge.Pressed), InputEvents.ControllerButton(ControllerButton.Button13, InputEdge.Released),
            InputEvents.ControllerButton(ControllerButton.Button13, InputEdge.Pressed), InputEvents.ControllerButton(ControllerButton.Button13, InputEdge.Released));
        Check.Equal(expectedKindAfterTwoTaps, buildHarness.Product.ProbePlayer.Pieces!.Kind,
            "two Button13 press/release pairs in one update advance identically to two separate taps (R12730-1)");

        // Same check on KeyZ material cycle (choose Wall which has 3 materials so 2 taps never wrap back to startMat).
        for (int i = 0; i < PieceCatalog.Kinds.Count && buildHarness.Product.ProbePlayer.Pieces!.Kind != PieceKind.Wall; i++)
            buildHarness.Update(InputEvents.Key(KeyboardControl.KeyQ, InputEdge.Pressed), InputEvents.Key(KeyboardControl.KeyQ, InputEdge.Released));
        PieceMaterial startMat = buildHarness.Product.ProbePlayer.Pieces!.Material;
        buildHarness.Update(InputEvents.Key(KeyboardControl.KeyZ, InputEdge.Pressed), InputEvents.Key(KeyboardControl.KeyZ, InputEdge.Released));
        buildHarness.Update(InputEvents.Key(KeyboardControl.KeyZ, InputEdge.Pressed), InputEvents.Key(KeyboardControl.KeyZ, InputEdge.Released));
        PieceMaterial expectedMatAfterTwoTaps = buildHarness.Product.ProbePlayer.Pieces!.Material;
        Check.That(expectedMatAfterTwoTaps != startMat, "two separate KeyZ taps advance Wall material past startMat");

        for (int i = 0; i < PieceCatalog.Materials(PieceKind.Wall).Count && buildHarness.Product.ProbePlayer.Pieces!.Material != startMat; i++)
            buildHarness.Update(InputEvents.Key(KeyboardControl.KeyZ, InputEdge.Pressed), InputEvents.Key(KeyboardControl.KeyZ, InputEdge.Released));
        Check.Equal(startMat, buildHarness.Product.ProbePlayer.Pieces!.Material, "reset Wall material to startMat before same-step double KeyZ");

        buildHarness.Update(
            InputEvents.Key(KeyboardControl.KeyZ, InputEdge.Pressed), InputEvents.Key(KeyboardControl.KeyZ, InputEdge.Released),
            InputEvents.Key(KeyboardControl.KeyZ, InputEdge.Pressed), InputEvents.Key(KeyboardControl.KeyZ, InputEdge.Released));
        Check.Equal(expectedMatAfterTwoTaps, buildHarness.Product.ProbePlayer.Pieces!.Material,
            "two KeyZ press/release pairs in one update advance identically to two separate taps (no cancellation, R12730-1)");
    }
}
