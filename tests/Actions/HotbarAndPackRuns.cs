using System.Globalization;
using System.Text.Json;
using CraftSurvive.Game.Modules.Inventory;
using CraftSurvive.Game.Modules.Survival;
using Rusty.Engine;

namespace CraftSurvive.Game.Tests;

/// <summary>
/// Baseline recordings of Wandering's current hotbar selection, non-item bindings, spend-rank order,
/// and pack item use (#12725).
///
/// Known deliberate changes in Steps 5-6 (documented here, NOT failing assertions):
/// - Step 5 migrates hotbarBindings onto RustyWorlds.Hotbars.Hotbar (persisted in saves, DoesAtOnce /
///   GoesInHand defaults, and prevents pickups from hiding behind bound non-item hotbar entries).
/// - Step 6 moves Meat, Ration, Bandage and Torch onto RustyWorlds.Handling.PackUses: eating at full
///   satiety will be refused instead of wasting food, and each use will hold the player up for its
///   recovery duration (1.5 s eat, 2.0 s bandage, 0.5 s torch).
/// </summary>
internal static class HotbarAndPackRuns
{
    internal static void SelectionAndBindings(Stage stage)
    {
        Recording rec = new("hotbar-selection-and-bindings", seed: 12725);
        using ActionSession session = new(stage);
        long step = 0;

        string DescribeBindings()
        {
            using JsonDocument doc = JsonDocument.Parse(session.LatestProjectionJson());
            if (!doc.RootElement.TryGetProperty("hotbarEntries", out JsonElement entries)) return "none";
            List<string> parts = [];
            foreach (JsonElement entry in entries.EnumerateArray())
            {
                string kind = entry.GetProperty("kind").GetString() ?? "";
                if (kind == "empty") continue;
                int slot = entry.GetProperty("slot").GetInt32();
                string id = entry.GetProperty("id").GetString() ?? "";
                bool usable = entry.GetProperty("usable").GetBoolean();
                string refusal = entry.GetProperty("refusal").GetString() ?? "";
                parts.Add($"{slot}:{kind}/{id}:{(usable ? "ok" : $"no({refusal})")}");
            }
            return parts.Count == 0 ? "none" : string.Join(";", parts);
        }

        void Log(string label) => rec.Line(step++, label, null,
            $"sel={session.Inventory.Selected} | {session.Actions.Readout()} | entries=[{DescribeBindings()}]");

        // 1. Direct selection for ALL nine hotbar keys (Digit1..Digit9), each from a different currently
        // selected slot, plus bumper wrap-around (LB/RB) and wheel sub-step accumulation (#8605).
        session.StepPlay(InputEvents.ControllerButton(ControllerButton.Button4, InputEdge.Pressed)); // LB wraps 0 -> 8
        Log("lb-wrap-to-8");
        Check.Equal(8, session.Inventory.Selected, "LB wraps from slot 0 to slot 8");

        KeyboardControl[] digitKeys =
        [
            KeyboardControl.Digit1,
            KeyboardControl.Digit2,
            KeyboardControl.Digit3,
            KeyboardControl.Digit4,
            KeyboardControl.Digit5,
            KeyboardControl.Digit6,
            KeyboardControl.Digit7,
            KeyboardControl.Digit8,
            KeyboardControl.Digit9,
        ];
        for (int expectedSlot = 0; expectedSlot < digitKeys.Length; expectedSlot++)
        {
            Check.That(session.Inventory.Selected != expectedSlot,
                $"Digit{expectedSlot + 1} changes selection from a different slot (was {session.Inventory.Selected})");
            session.StepPlay(InputEvents.Key(digitKeys[expectedSlot], InputEdge.Pressed), InputEvents.Key(digitKeys[expectedSlot], InputEdge.Released));
            Log($"select-{expectedSlot + 1}");
            Check.Equal(expectedSlot, session.Inventory.Selected, $"Digit{expectedSlot + 1} selects slot {expectedSlot}");
        }

        session.StepPlay(InputEvents.ControllerButton(ControllerButton.Button5, InputEdge.Pressed), InputEvents.ControllerButton(ControllerButton.Button5, InputEdge.Released)); // RB wraps 8 -> 0
        Log("rb-wrap-to-0");
        Check.Equal(0, session.Inventory.Selected, "RB wraps from slot 8 to slot 0");

        session.StepPlay(InputEvents.Key(KeyboardControl.Digit3, InputEdge.Pressed), InputEvents.Key(KeyboardControl.Digit3, InputEdge.Released));
        Log("select-3-for-wheel");
        Check.Equal(2, session.Inventory.Selected, "Digit3 selects slot 2 before wheel test");

        // Touchpad wheel accumulation (#8605): WheelStep = 50 -> 20 + 20 + 20 = 60 => +1 step (slot 2 -> 3), +10 remainder.
        session.StepPlay(InputEvents.Wheel(20f));
        Check.Equal(2, session.Inventory.Selected, "first 20f scroll does not step yet");
        session.StepPlay(InputEvents.Wheel(20f));
        Check.Equal(2, session.Inventory.Selected, "second 20f scroll (40f) still below 50f threshold");
        session.StepPlay(InputEvents.Wheel(20f));
        Log("wheel-step-1");
        Check.Equal(3, session.Inventory.Selected, "third 20f scroll crosses 50f threshold -> slot 3");

        // Two more 20f scrolls: 10 + 20 + 20 = 50 => +1 step (slot 3 -> 4).
        session.StepPlay(InputEvents.Wheel(20f));
        session.StepPlay(InputEvents.Wheel(20f));
        Log("wheel-step-2");
        Check.Equal(4, session.Inventory.Selected, "carried 10f + 40f crosses 50f threshold -> slot 4");

        // 2. Non-item hotbar bindings & live usability projection (light requires torch).
        session.StepPlay(InputEvents.UiAction("""{"action":"bind","slot":0,"kind":"action","id":"light"}"""));
        session.StepPlay(InputEvents.UiAction("""{"action":"bind","slot":1,"kind":"technique","id":"steady"}"""));
        Log("bound-no-torch");
        Check.That(DescribeBindings().Contains("0:action/light:no(Carrying no torch)", StringComparison.Ordinal),
            "bound light action projects refusal when carrying no torches");

        // Place torch and ration in free pack slots (14, 15; slots 9-10 hold starting Pickaxe & BlacksmithHammer, #12727) so hotbar slots 0 and 1 stay empty for binding tests.
        // Note: on today's code Grant() fills slot 0 first even behind a binding (known fault fixed in Step 5).
        stage.Call(_ =>
        {
            session.Inventory.Grant("torch", 1);
            int torchSlot = session.Inventory.Held().First(s => s.Item == ItemCatalog.Torch).Slot;
            session.Inventory.Move(torchSlot, 14, 0);
            session.Inventory.Grant("ration", 2);
            int rationSlotInit = session.Inventory.Held().First(s => s.Item == ItemCatalog.Ration).Slot;
            session.Inventory.Move(rationSlotInit, 15, 0);
        });
        session.StepPlay(InputEvents.UiAction("""{"action":"select","slot":0}"""));
        Log("bound-with-torch");
        // R12729-1: with a torch in pack and no reachable surface aimed, Hotbar.Look accurately transitions from
        // "Carrying no torch" to the catalog's surface refusal instead of erroneously claiming usable=true.
        Check.That(DescribeBindings().Contains("0:action/light:no(Nothing within reach to place the torch on.)", StringComparison.Ordinal),
            "bound light action switches from missing-torch to surface refusal once carrying a torch with no aimed surface (R12729-1)");

        // 3. Move onto a bound hotbar slot clears its non-item binding (#11784 R11784-8).
        // Step 6 (#12730): player is at full satiety (100), so Hotbar.Look accurately dims ration with "already full".
        session.StepPlay(InputEvents.UiAction("""{"action":"move","from":15,"to":1,"count":0}"""));
        Log("move-clears-slot1-bind");
        Check.That(!DescribeBindings().Contains("1:technique/steady", StringComparison.Ordinal),
            "moving an item onto a bound hotbar slot clears the non-item binding (#11784)");
        Check.That(DescribeBindings().Contains("1:item/ration:no(already full)", StringComparison.Ordinal),
            "moved ration becomes visible in slot 1 and accurately dims at full satiety (#12730)");

        // 4. Unequip auto-placement avoids bound hotbar slot 0; explicit unequip onto slot 0 clears the binding (#11804 R11804-4).
        session.StepPlay(InputEvents.UiAction("""{"action":"unequip","equipSlot":"main-hand"}"""));
        int bladeAutoSlot = session.Inventory.Held().First(s => s.Item == ItemCatalog.Blade).Slot;
        Log($"unequip-auto-slot{bladeAutoSlot}");
        Check.That(bladeAutoSlot != 0, "automatic unequip avoids bound hotbar slot 0 (#11804)");
        Check.That(DescribeBindings().Contains("0:action/light", StringComparison.Ordinal),
            "bound hotbar slot 0 survives automatic unequip");

        // Re-equip blade, then explicitly unequip onto empty bound slot 0 -> clears slot 0 binding!
        session.StepPlay(InputEvents.UiAction($"{{\"action\":\"equip\",\"slot\":{bladeAutoSlot}}}"));
        session.StepPlay(InputEvents.UiAction("""{"action":"unequip","equipSlot":"main-hand","slot":0}"""));
        Log("unequip-explicit-clears-slot0");
        Check.That(!DescribeBindings().Contains("0:action/light", StringComparison.Ordinal),
            "explicit unequip onto a bound hotbar slot clears the binding (#11804)");
        Check.That(DescribeBindings().Contains("0:item/blade:ok", StringComparison.Ordinal),
            "unequipped blade occupies slot 0 cleanly");

        // 5. Restart clears hotbar bindings and resets selection to slot 0.
        session.StepPlay(InputEvents.UiAction("""{"action":"bind","slot":5,"kind":"action","id":"rest"}"""));
        session.StepPlay(InputEvents.UiAction("""{"action":"select","slot":5}"""));
        stage.Call(_ =>
        {
            session.Inventory.Restart();
            session.Actions.Restart();
        });
        Log("after-restart");
        Check.Equal(0, session.Inventory.Selected, "Restart resets selected hotbar slot to 0");
        Check.Equal("none", DescribeBindings(), "Restart clears all hotbar bindings");

        // Step 5 (#12729 R12729-1): E105979257EAD9F8 -> AF76392F92A2E15B (unified preview/execution eligibility:
        // Steady Footing dims at full stamina and Place Light keeps its catalog no-reachable-surface refusal).
        // Step 6 (#12730): AF76392F92A2E15B -> 78F982074D18CA1D (PackUses refuses food at full satiety 100,
        // so moved ration in slot 1 projects 1:item/ration:no(already full) instead of usable=true).
        rec.End("78F982074D18CA1D");
    }

    internal static void SpendOrderAndPackUse(Stage stage)
    {
        Recording rec = new("pack-spend-and-use", seed: 12725);
        using ActionSession session = new(stage);
        session.WaitForSpawnGround();
        long step = 0;

        string Snapshot() => string.Create(CultureInfo.InvariantCulture,
            $"hp={session.Player.Vitals.State.Health}/{session.Player.Vitals.MaximumHealth} "
            + $"sat={UiValueJson.FormatNum(session.Survival.State.Satiety)} "
            + $"lights={session.Build.EntitiesPlaced} sel={session.Inventory.Selected} "
            + $"slots=[{string.Join(",", session.Inventory.Held().Select(s => $"{s.Slot}:{s.Item.Id}*{s.Count}"))}] "
            + $"| {session.Actions.Readout()}");

        // 1. Spend rank (#8605, #12503): place bandages in hotbar slot 0, pack slot 12, and pack slot 25.
        stage.Call(_ =>
        {
            session.Inventory.Grant("bandage", 3); // slot 0
            session.Inventory.Move(0, 12, 1);      // slot 12: 1 bandage
            session.Inventory.Move(0, 25, 1);      // slot 25: 1 bandage (slot 0 keeps 1)
            session.Inventory.Grant("meat", 2);    // slot 1
            session.Inventory.Grant("ration", 2);  // slot 2
            session.Inventory.Grant("torch", 2);   // slot 3
            session.Inventory.Grant("cloth", 2);   // slot 4
        });
        rec.Line(step++, "seeded", null, Snapshot());

        // 2. Bandage refused & kept at full health (#8603).
        session.StepPlay(InputEvents.Key(KeyboardControl.Digit1, InputEdge.Pressed), InputEvents.Key(KeyboardControl.Digit1, InputEdge.Released));
        session.StepPlay(InputEvents.Key(KeyboardControl.KeyR, InputEdge.Pressed), InputEvents.Key(KeyboardControl.KeyR, InputEdge.Released));
        rec.Line(step++, "bandage-full-health-refused", null, Snapshot());
        Check.Equal(3, session.Inventory.Count(ItemCatalog.Bandage), "bandage at full health is refused and kept (#8603)");
        Check.That(session.Actions.Readout().Contains("already at full health", StringComparison.Ordinal),
            "full-health bandage refusal explains why");

        // 3. Injure player -> unnamed InventoryModule.Use spends pack slot 25 first, then pack slot 12, leaving hotbar slot 0 last!
        // Step 6 (#12730): each bandage holds the player up for 2.0 s (120 steps at 60 Hz) via RustyWorlds.Handling.PackUses.
        void WaitPackHoldUp(int frames)
        {
            for (int f = 0; f < frames; f++) session.StepPlay();
        }
        stage.Call(_ => session.Player.Vitals.TakeHit(20, "baseline"));
        string spend1 = stage.Call(_ => session.Inventory.Use("bandage"));
        rec.Line(step++, "bandage-spend-pack25", null, $"{spend1} | {Snapshot()}");
        Check.That(!session.Inventory.Held().Any(s => s.Slot == 25), "highest pack slot 25 is spent first (#8605, #12503)");
        Check.That(session.Inventory.Held().Any(s => s.Slot == 12) && session.Inventory.Held().Any(s => s.Slot == 0),
            "slot 12 and hotbar slot 0 remain after first unnamed spend");
        WaitPackHoldUp(125);

        // Explicit named slot 0 spends hotbar slot 0 directly even though pack slot 12 still holds a bandage.
        string spendNamed = stage.Call(_ => session.Inventory.Use("bandage", fromSlot: 0));
        rec.Line(step++, "bandage-spend-named0", null, $"{spendNamed} | {Snapshot()}");
        Check.That(!session.Inventory.Held().Any(s => s.Slot == 0) && session.Inventory.Held().Any(s => s.Slot == 12),
            "explicit fromSlot spends that exact slot");
        WaitPackHoldUp(125);

        // Final unnamed spend takes remaining pack slot 12 and heals again.
        string spendLast = stage.Call(_ => session.Inventory.Use("bandage"));
        rec.Line(step++, "bandage-spend-pack12", null, $"{spendLast} | {Snapshot()}");
        Check.Equal(0, session.Inventory.Count(ItemCatalog.Bandage), "all 3 bandages accounted for");
        WaitPackHoldUp(125);

        // 4. Food (meat +12, ration +40) restores satiety from hungry state (1.5 s PackUses hold-up each, #12730).
        // Step 5 (#12729): Under Patch's settled ByKind default, pressing a hotbar digit on a consumable acts at once!
        stage.Call(_ => session.Survival.Set(30d, SurvivalRules.MaximumBreathSeconds));
        session.StepPlay(InputEvents.Key(KeyboardControl.Digit2, InputEdge.Pressed), InputEvents.Key(KeyboardControl.Digit2, InputEdge.Released)); // slot 1 = meat (acts at once)
        rec.Line(step++, "eat-meat", null, Snapshot());
        Check.That(Math.Abs(session.Survival.State.Satiety - 42d) < 0.01d && session.Inventory.Count(ItemCatalog.Meat) == 1,
            "eating meat restores +12 satiety and consumes 1 meat");
        WaitPackHoldUp(95);

        session.StepPlay(InputEvents.Key(KeyboardControl.Digit3, InputEdge.Pressed), InputEvents.Key(KeyboardControl.Digit3, InputEdge.Released)); // slot 2 = ration (acts at once)
        rec.Line(step++, "eat-ration", null, Snapshot());
        Check.That(Math.Abs(session.Survival.State.Satiety - 82d) < 0.01d && session.Inventory.Count(ItemCatalog.Ration) == 1,
            "eating ration restores +40 satiety and consumes 1 ration");
        WaitPackHoldUp(95);

        // 5. Torch placement: refused & kept when aiming at sky (no surface), placed & spent when aiming at ground (#8603).
        stage.Call(_ => session.Player.LookTo(0d, 1.35d)); // Looking straight up at the sky
        session.StepPlay(); // Update AimForward
        session.StepPlay(InputEvents.Key(KeyboardControl.Digit4, InputEdge.Pressed), InputEvents.Key(KeyboardControl.Digit4, InputEdge.Released)); // slot 3 = torch (acts at once -> refused)
        rec.Line(step++, "torch-no-surface-refused", null, Snapshot());
        Check.Equal(2, session.Inventory.Count(ItemCatalog.Torch), "torch kept when no surface is aimed (#8603)");
        Check.Equal(0L, session.Build.EntitiesPlaced, "no light entity placed when aiming at sky");

        stage.Call(_ => session.Player.LookTo(0d, -0.75d)); // Looking down ~43° at ground ahead of feet
        session.StepPlay(); // Update AimForward
        session.StepPlay(InputEvents.Key(KeyboardControl.KeyR, InputEdge.Pressed), InputEvents.Key(KeyboardControl.KeyR, InputEdge.Released));
        rec.Line(step++, "torch-placed", null, Snapshot());
        Check.Equal(1, session.Inventory.Count(ItemCatalog.Torch), "torch spent once placed on aimed ground (#8603)");
        Check.Equal(1L, session.Build.EntitiesPlaced, "light entity placed on aimed ground");

        // 6. Crafting material (cloth) refused cleanly via both hotbar KeyR and direct InventoryModule.Use.
        session.StepPlay(InputEvents.Key(KeyboardControl.Digit5, InputEdge.Pressed), InputEvents.Key(KeyboardControl.Digit5, InputEdge.Released)); // slot 4 = cloth
        session.StepPlay(InputEvents.Key(KeyboardControl.KeyR, InputEdge.Pressed), InputEvents.Key(KeyboardControl.KeyR, InputEdge.Released));
        rec.Line(step++, "material-hotbar-refused", null, Snapshot());
        Check.Equal(2, session.Inventory.Count(ItemCatalog.Cloth), "crafting material refused and kept via hotbar use");
        Check.That(session.Actions.Readout().Contains("is for crafting, not using", StringComparison.Ordinal),
            "material refusal explains it is for crafting");

        string matUse = stage.Call(_ => session.Inventory.Use("cloth"));
        rec.Line(step++, "material-direct-refused", null, $"{matUse} | {Snapshot()}");
        Check.Equal(2, session.Inventory.Count(ItemCatalog.Cloth), "crafting material refused and kept via direct Use");

        // 7. Empty hotbar slot refused cleanly.
        session.StepPlay(InputEvents.Key(KeyboardControl.Digit9, InputEdge.Pressed), InputEvents.Key(KeyboardControl.Digit9, InputEdge.Released)); // slot 8 = empty
        session.StepPlay(InputEvents.Key(KeyboardControl.KeyR, InputEdge.Pressed), InputEvents.Key(KeyboardControl.KeyR, InputEdge.Released));
        rec.Line(step++, "empty-slot-refused", null, Snapshot());
        Check.That(session.Actions.Readout().Contains("selected slot is empty", StringComparison.Ordinal),
            "empty hotbar slot refuses cleanly");

        // Step 2 (#12727): 98B1E7B24947E065 -> E2B0A41EDFDDF5B3 (starting pack Pickaxe + BlacksmithHammer).
        // Step 5 (#12729): E2B0A41EDFDDF5B3 -> BAFB41BA231089D5 (Patch's settled shared Hotbar ByKind/DoesAtOnce default + live passive usability projection R12729-2).
        rec.End("BAFB41BA231089D5");
    }
}
