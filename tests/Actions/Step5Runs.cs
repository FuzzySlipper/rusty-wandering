using System.Numerics;
using System.Text.Json;
using CraftSurvive.Game.Modules.Actions;
using CraftSurvive.Game.Modules.Building;
using CraftSurvive.Game.Modules.Combat;
using CraftSurvive.Game.Modules.Content;
using CraftSurvive.Game.Modules.Debugging;
using CraftSurvive.Game.Modules.Inventory;
using CraftSurvive.Game.Modules.Options;
using CraftSurvive.Game.Modules.Survival;
using CraftSurvive.Game.Modules.Terrain;
using CraftSurvive.Game.Modules.World;
using Rusty.Engine;
using RustyWorlds.Hotbars;
using RustyWorlds.Playing;

namespace CraftSurvive.Game.Tests;

/// <summary>
/// Step 5 (#12729) tests covering:
/// <list type="bullet">
/// <item>Shared saved <see cref="RustyWorlds.Hotbars.Hotbar"/> (pack places, named items, formulas, techniques, actions),
/// save/load round-trip persistence via <c>SaveManifest.PlayerHotbar</c> + <see cref="HotbarCodec"/>, and clean start on legacy saves.</item>
/// <item>Patch's settled <c>By kind</c> (<c>GoesInHand</c> + <c>DoesAtOnce</c>), <c>Act at once</c>, and <c>Choose first</c>
/// option modes, plus scroll-selects-first (<c>Wheel</c>, <c>LB</c>/<c>RB</c>).</item>
/// <item>Explicit refusal when attempting to bind sized placement requests (<c>place 3x3 floor</c>, <c>place 4x2 wall</c>) to the hotbar.</item>
/// <item>Pickups, crafts, loot, and sled takes never hiding behind bound non-item hotbar slots, plus live <c>Hotbar.Look</c>
/// usability projection gated strictly on hotbar visibility.</item>
/// <item>Held build tool (<c>BlacksmithHammer</c>) activating and ending the <c>Building</c> context set, controller/keyboard
/// piece building, and exact parity between typed words (<c>place wall</c>, <c>place stone wall</c>, <c>place 3x3 floor</c>,
/// <c>place 4x2 wall</c>) and pressing the build hammer key.</item>
/// </list>
/// </summary>
internal static class Step5Runs
{
    internal static void SharedHotbarSaveAndModes()
    {
        using ProductHarness harness = new();

        // 1. Default HotbarMode option on PlayerOptions is ByKind; all 3 modes apply live to PlayerActionModule.
        Check.Equal(HotbarUseMode.ByKind, harness.Product.ProbeOptions.HotbarUse, "HotbarMode defaults to ByKind (#12729)");
        Check.Equal(HotbarUseMode.ByKind, harness.Product.ProbeActions.HotbarMode, "PlayerActionModule mirrors ByKind default");

        // 2. Bind EVERY kind onto the shared RustyWorlds.Hotbars.Hotbar:
        //    slot 0 = pack place 9 (Pickaxe), slot 1 = pack place 10 (BlacksmithHammer),
        //    slot 2 = named item (meat), slot 3 = formula (composed), slot 4 = technique (steady),
        //    slot 5 = field action (rest), slot 6 = field action (place-torch).
        harness.Update(InputEvents.UiAction("""{"action":"bind","slot":0,"kind":"slot","id":"9"}"""));
        harness.Update(InputEvents.UiAction("""{"action":"bind","slot":1,"kind":"slot","id":"10"}"""));
        harness.Update(InputEvents.UiAction("""{"action":"bind","slot":2,"kind":"item","id":"meat"}"""));
        harness.Update(InputEvents.UiAction("""{"action":"bind","slot":3,"kind":"formula","id":"composed"}"""));
        harness.Update(InputEvents.UiAction("""{"action":"bind","slot":4,"kind":"technique","id":"steady"}"""));
        harness.Update(InputEvents.UiAction("""{"action":"bind","slot":5,"kind":"action","id":"rest"}"""));
        harness.Update(InputEvents.UiAction("""{"action":"bind","slot":6,"kind":"action","id":"place-torch"}"""));
        harness.Update(InputEvents.UiAction("""{"action":"select","slot":4}"""));

        // Verify all 7 bindings exist in SharedHotbar as real Asked requests.
        Check.Equal("use-slot", harness.Product.ProbeActions.SharedHotbar[1]?.Do, "slot 0 stores pack-place Asked");
        Check.Equal(10d, harness.Product.ProbeActions.SharedHotbar[1]?.Much, "slot 0 targets 1-based pack place 10 (Pickaxe)");
        Check.Equal("use-slot", harness.Product.ProbeActions.SharedHotbar[2]?.Do, "slot 1 stores pack-place Asked");
        Check.Equal(11d, harness.Product.ProbeActions.SharedHotbar[2]?.Much, "slot 1 targets 1-based pack place 11 (BlacksmithHammer)");
        Check.Equal("use-item", harness.Product.ProbeActions.SharedHotbar[3]?.Do, "slot 2 stores named-item Asked");
        Check.Equal("meat", harness.Product.ProbeActions.SharedHotbar[3]?.To, "slot 2 targets named item meat");
        Check.Equal("formula", harness.Product.ProbeActions.SharedHotbar[4]?.Do, "slot 3 stores formula Asked");
        Check.Equal("technique", harness.Product.ProbeActions.SharedHotbar[5]?.Do, "slot 4 stores technique Asked");
        Check.Equal("rest", harness.Product.ProbeActions.SharedHotbar[6]?.Do, "slot 5 stores field action rest");
        Check.Equal("place-torch", harness.Product.ProbeActions.SharedHotbar[7]?.Do, "slot 6 stores field action place-torch");

        // 3. Save/load round-trip persistence via SaveManifest.PlayerHotbar + HotbarCodec!
        harness.Call(p =>
        {
            Check.That(p.ProbeActions.SaveHotbarNow(), "SaveHotbarNow persists shared HotbarState under SaveManifest.PlayerHotbar (#12729)");
            p.ProbeActions.RestoreHotbarNow();
        });
        Check.Equal("use-slot", harness.Product.ProbeActions.SharedHotbar[1]?.Do, "pack-place Pickaxe binding survives save/load");
        Check.Equal("use-item", harness.Product.ProbeActions.SharedHotbar[3]?.Do, "named-item meat binding survives save/load");
        Check.Equal("meat", harness.Product.ProbeActions.SharedHotbar[3]?.To, "named-item target survives save/load");
        Check.Equal("formula", harness.Product.ProbeActions.SharedHotbar[4]?.Do, "formula binding survives save/load");
        Check.Equal("technique", harness.Product.ProbeActions.SharedHotbar[5]?.Do, "technique binding survives save/load");
        Check.Equal("rest", harness.Product.ProbeActions.SharedHotbar[6]?.Do, "field action binding survives save/load");
        Check.Equal(4, harness.Product.ProbeInventory.Selected, "chosen hotbar slot survives save/load (#12729)");

        // 3b. R12729-3: Binding 'hotbar-use' (hotbar meta/dispatcher action) is refused at bind time AND a
        //     loaded save containing a self-referential 'hotbar-use' entry refuses cleanly at preview & execution with zero recursion!
        harness.Update(InputEvents.UiAction("""{"action":"bind","slot":7,"kind":"words","id":"hotbar-use"}"""));
        Check.That(harness.Product.ProbeActions.SharedHotbar[8] is null,
            "binding words 'hotbar-use' is rejected at bind time (R12729-3)");
        Check.That(harness.Product.ProbeActions.Readout().Contains(WanderingActions.NonBindableHotbarActionRefusal, StringComparison.Ordinal),
            $"refused 'hotbar-use' bind explains why (got '{harness.Product.ProbeActions.Readout()}', R12729-3)");
        // Defense-in-depth: persist a tampered/pre-existing HotbarState containing `hotbar-use` in slot 7, restore it, select slot 7, press R.
        harness.Call(p =>
        {
            HotbarState beforeTamper = p.ProbeActions.SharedHotbar.Save();
            Asked?[] places = new Asked?[InventorySlots.HotbarSlots];
            for (int i = 0; i < Math.Min(places.Length, beforeTamper.Places.Count); i++) places[i] = beforeTamper.Places[i];
            places[7] = new Asked("hotbar-use");
            ProductSaveSlot<HotbarState> rawSlot = new(p.ProbeEngine, p.ProbeStore, SaveManifest.PlayerHotbar, new HotbarCodec(p.ProbeTerrain.SaveIdentity));
            _ = rawSlot.Restore();
            Check.That(rawSlot.Save(new HotbarState(places, 8)), $"saved synthetic self-referential hotbar state for R12729-3 ({rawSlot.LastFailure})");
            p.ProbeActions.RestoreHotbarNow();
            Check.That(p.ProbeActions.SharedHotbar.Look(8).WhyNot is not null,
                "Hotbar.Look refuses a restored self-referential hotbar-use entry (R12729-3)");
        });
        harness.Update(InputEvents.UiAction("""{"action":"select","slot":7}"""));
        harness.Update(InputEvents.Key(KeyboardControl.KeyR, InputEdge.Pressed), InputEvents.Key(KeyboardControl.KeyR, InputEdge.Released));
        Check.That(harness.Product.ProbeActions.Readout().Contains(WanderingActions.NonBindableHotbarActionRefusal, StringComparison.Ordinal),
            $"executing restored self-referential hotbar-use refuses cleanly with zero recursion (got '{harness.Product.ProbeActions.Readout()}', R12729-3)");
        harness.Update(InputEvents.UiAction("""{"action":"bind","slot":7,"kind":"empty"}"""));

        // 3d. R12729-4: Binding a non-item action onto an item-occupied hotbar slot resolves occupancy BEFORE accepting!
        harness.Call(p =>
        {
            p.ProbeInventory.Grant("cloth", 2);
            int clothSlot = p.ProbeInventory.Held().First(c => c.Item == ItemCatalog.Cloth).Slot;
            if (clothSlot != 8) p.ProbeInventory.Move(clothSlot, 8, 0);
        });
        harness.Update(InputEvents.UiAction("""{"action":"bind","slot":8,"kind":"action","id":"rest"}"""));
        Check.Equal("rest", harness.Product.ProbeActions.SharedHotbar[9]?.Do,
            "binding 'rest' onto item-occupied slot 8 succeeds and stays bound (R12729-4)");
        Check.That(harness.Product.ProbeInventory.Count(ItemCatalog.Cloth) == 2
            && !harness.Product.ProbeInventory.Held().Any(c => c.Slot == 8),
            "preexisting item in slot 8 was moved cleanly to a free pack slot (R12729-4)");
        Dictionary<int, (bool Usable, string Refusal, string Kind, string Id, int Count)> afterOccupiedBind = ReadProjectedHotbar(harness.LatestProjectionJson());
        Check.Equal("action", afterOccupiedBind[8].Kind, "slot 8 projects 'action' immediately after binding over occupied slot (R12729-4)");
        Check.Equal("rest", afterOccupiedBind[8].Id, "slot 8 projects 'rest' immediately after binding over occupied slot (R12729-4)");
        harness.Call(p => p.ProbeActions.RestoreHotbarNow());
        Check.Equal("rest", harness.Product.ProbeActions.SharedHotbar[9]?.Do,
            "'rest' binding over occupied slot survives save/reload (R12729-4)");
        harness.Update(InputEvents.UiAction("""{"action":"bind","slot":8,"kind":"empty"}"""));

        // 4. Sized placement request hotbar bind refusal (settled invariant from rusty-worlds.lead, #12729)!
        string[] sizedRequests = ["place 3x3 floor", "place 4x2 wall", "place-wall 2", "place-floor stone 3", "place stone 4x2 wall ahead"];
        foreach (string sized in sizedRequests)
        {
            long refusedBefore = 0;
            bool bound = true;
            harness.Call(p =>
            {
                refusedBefore = p.ProbeActions.Readout().Contains("refused=") ? 1 : 0;
                bound = p.ProbeActions.BindHotbarWords(7, sized);
            });
            Check.That(!bound, $"BindHotbarWords refuses sized placement request '{sized}' (#12729)");
            Check.That(harness.Product.ProbeActions.SharedHotbar[8] is null,
                $"refused sized request '{sized}' leaves hotbar slot 8 untouched");
            Check.That(harness.Product.ProbeActions.Readout().Contains(WanderingActions.SizedHotbarBindRefusal, StringComparison.Ordinal),
                $"sized request '{sized}' explains refusal explicitly");
        }
        // UI payload bind with kind="words" or kind="action" also refuses sized requests cleanly!
        harness.Update(InputEvents.UiAction("""{"action":"bind","slot":7,"kind":"words","id":"place 3x3 floor"}"""));
        Check.That(harness.Product.ProbeActions.SharedHotbar[8] is null, "UI words bind refuses 'place 3x3 floor' without flattening size");
        Check.That(harness.Product.ProbeActions.Readout().Contains(WanderingActions.SizedHotbarBindRefusal, StringComparison.Ordinal),
            "UI words bind reports explicit sized-request refusal");

        // 5. Patch's settled ByKind mode:
        //    - Pressing Digit1 (Pickaxe pack place) puts Pickaxe straight into hand (GoesInHand).
        //    - Pressing Digit2 (BlacksmithHammer pack place) puts BlacksmithHammer straight into hand (GoesInHand).
        //    - Pressing Digit3 (named meat) eats 1 meat AT ONCE (DoesAtOnce).
        //    - Scrolling with wheel or LB/RB ONLY chooses first (never eats meat or equips gear!).
        harness.Call(p =>
        {
            p.ProbeInventory.Grant("meat", 3);
            p.ProbeSurvival.Set(30d, SurvivalRules.MaximumBreathSeconds);
        });
        harness.Update(InputEvents.Key(KeyboardControl.Digit1, InputEdge.Pressed), InputEvents.Key(KeyboardControl.Digit1, InputEdge.Released));
        Check.That(harness.Product.ProbeCombat.HasPickaxeInHand, "ByKind Digit1 puts Pickaxe into hand (#12729)");

        harness.Update(InputEvents.Key(KeyboardControl.Digit2, InputEdge.Pressed), InputEvents.Key(KeyboardControl.Digit2, InputEdge.Released));
        Check.Equal(WeaponCatalog.BlacksmithHammerId, harness.Product.ProbeCombat.Swing.Equipped.Id,
            "ByKind Digit2 selects BlacksmithHammer into hand (#12729)");
        Check.That(!harness.Product.ProbeCombat.HasBuildToolInHand,
            "ByKind Digit2 keeps building gated until BlacksmithHammer finishes raising (#13194)");
        for (int i = 0; i < 26 && !harness.Product.ProbeCombat.HasBuildToolInHand; i++) harness.Update();
        Check.That(harness.Product.ProbeCombat.HasBuildToolInHand, "ByKind Digit2 readies BlacksmithHammer in hand once raised (#12729, #13194)");

        int meatBefore = harness.Product.ProbeInventory.Count(ItemCatalog.Meat);
        double satBefore = harness.Product.ProbeSurvival.State.Satiety;
        harness.Update(InputEvents.Key(KeyboardControl.Digit3, InputEdge.Pressed), InputEvents.Key(KeyboardControl.Digit3, InputEdge.Released));
        Check.Equal(meatBefore - 1, harness.Product.ProbeInventory.Count(ItemCatalog.Meat), "ByKind Digit3 acts at once on consumable meat (#12729)");
        Check.That(harness.Product.ProbeSurvival.State.Satiety > satBefore + 10d, "ByKind consumable restores satiety at once");

        // Scroll with RB from slot 1 -> slot 2 (meat): must NOT eat meat on scroll!
        harness.Update(InputEvents.UiAction("""{"action":"select","slot":1}"""));
        int meatBeforeScroll = harness.Product.ProbeInventory.Count(ItemCatalog.Meat);
        harness.Update(InputEvents.ControllerButton(ControllerButton.Button5, InputEdge.Pressed), InputEvents.ControllerButton(ControllerButton.Button5, InputEdge.Released));
        Check.Equal(2, harness.Product.ProbeInventory.Selected, "RB steps selection to meat slot 2");
        Check.Equal(meatBeforeScroll, harness.Product.ProbeInventory.Count(ItemCatalog.Meat), "scrolling with RB chooses first without eating (#12729)");

        // Scroll with wheel from slot 1 -> slot 2: must NOT eat meat on scroll!
        harness.Update(InputEvents.UiAction("""{"action":"select","slot":1}"""));
        harness.Update(InputEvents.Wheel(60f));
        Check.Equal(2, harness.Product.ProbeInventory.Selected, "wheel steps selection to meat slot 2");
        Check.Equal(meatBeforeScroll, harness.Product.ProbeInventory.Count(ItemCatalog.Meat), "scrolling with wheel chooses first without eating (#12729)");

        // 6. ChooseFirst mode via PlayerOptions: Digit3 only selects meat (does not eat) until KeyR / D-pad Up is pressed!
        // Step 6 (#12730): advance past the 1.5 s PackUses eat hold-up from ByKind Digit3 above before eating again.
        for (int i = 0; i < 95; i++) harness.Update();
        harness.Call(p =>
        {
            Check.That(p.ProbeOptions.TryChange("hotbarMode", "ChooseFirst", out string msg), $"HotbarMode switches to ChooseFirst ({msg})");
        });
        harness.Update();
        Check.Equal(HotbarUseMode.ChooseFirst, harness.Product.ProbeActions.HotbarMode, "HotbarMode option applies live to PlayerActionModule");
        harness.Update(InputEvents.UiAction("""{"action":"select","slot":0}"""));
        int meatBeforeChoose = harness.Product.ProbeInventory.Count(ItemCatalog.Meat);
        harness.Update(InputEvents.Key(KeyboardControl.Digit3, InputEdge.Pressed), InputEvents.Key(KeyboardControl.Digit3, InputEdge.Released));
        Check.Equal(2, harness.Product.ProbeInventory.Selected, "ChooseFirst Digit3 selects slot 2");
        Check.Equal(meatBeforeChoose, harness.Product.ProbeInventory.Count(ItemCatalog.Meat), "ChooseFirst Digit3 does NOT eat until Use slot is pressed (#12729)");
        harness.Update(InputEvents.ControllerButton(ControllerButton.Button12, InputEdge.Pressed), InputEvents.ControllerButton(ControllerButton.Button12, InputEdge.Released));
        Check.Equal(meatBeforeChoose - 1, harness.Product.ProbeInventory.Count(ItemCatalog.Meat), "D-pad Up uses chosen slot in ChooseFirst mode (#12729)");

        // 7. ActAtOnce mode via PlayerOptions: Digit3 eats meat immediately again (after the 1.5 s eat hold-up elapses, #12730)!
        for (int i = 0; i < 95; i++) harness.Update();
        harness.Call(p => Check.That(p.ProbeOptions.TryChange("hotbarMode", "ActAtOnce", out string msg), $"HotbarMode switches to ActAtOnce ({msg})"));
        harness.Update();
        int meatBeforeAct = harness.Product.ProbeInventory.Count(ItemCatalog.Meat);
        harness.Update(InputEvents.Key(KeyboardControl.Digit3, InputEdge.Pressed), InputEvents.Key(KeyboardControl.Digit3, InputEdge.Released));
        Check.Equal(meatBeforeAct - 1, harness.Product.ProbeInventory.Count(ItemCatalog.Meat), "ActAtOnce Digit3 eats meat immediately (#12729)");
        harness.Call(p => Check.That(p.ProbeOptions.TryChange("hotbarMode", "ByKind", out _), "restore ByKind"));
    }

    internal static void PickupsAndLiveUsability()
    {
        using ProductHarness harness = new();

        // 1. Bind slots 0, 1, 2 to non-item requests: pickups/grants/crafts must NEVER hide behind them (#11784, #11804, #12729)!
        harness.Update(InputEvents.UiAction("""{"action":"bind","slot":0,"kind":"action","id":"rest"}"""));
        harness.Update(InputEvents.UiAction("""{"action":"bind","slot":1,"kind":"technique","id":"steady"}"""));
        harness.Update(InputEvents.UiAction("""{"action":"bind","slot":2,"kind":"action","id":"light"}"""));

        harness.Call(p =>
        {
            p.ProbeInventory.Grant("bandage", 2);
            p.ProbeInventory.Grant("cloth", 4);
            p.ProbeInventory.Receive(ItemCatalog.Meat, 2);
            p.ProbeInventory.Craft("bandage"); // consumes 2 cloth -> crafts 1 bandage
        });
        harness.Update();

        IReadOnlyList<SlotContents> held = harness.Product.ProbeInventory.Held();
        Check.That(!held.Any(c => c.Slot is 0 or 1 or 2),
            $"arriving grants, receives, and crafts skip bound hotbar slots 0..2 (occupied=[{string.Join(",", held.Select(c => $"{c.Slot}:{c.Item.Id}"))}], #12729)");
        Check.Equal("rest", harness.Product.ProbeActions.SharedHotbar[1]?.Do, "slot 0 rest binding stays unhidden after pickups/crafts");
        Check.Equal("technique", harness.Product.ProbeActions.SharedHotbar[2]?.Do, "slot 1 steady binding stays unhidden after pickups/crafts");
        Check.Equal("place-torch", harness.Product.ProbeActions.SharedHotbar[3]?.Do, "slot 2 light binding stays unhidden after pickups/crafts");

        // 2. Live Hotbar.Look usability projection:
        //    - Put bandage in slot 3 (at full health -> usable=false, refusal="already at full health").
        //    - Put cloth in slot 4 (crafting material -> usable=false, refusal contains "crafting").
        //    - Meat arrived in slot 5 (never hiding behind bound slots 0..2).
        //    - Bind empty slot 6 to named item "ration" (carrying 0 -> usable=false, refusal contains "Carrying no ration").
        //    - Slot 2 ("light") with 0 torches -> usable=false ("Carrying no torch").
        harness.Call(p =>
        {
            int bSlot = p.ProbeInventory.Held().First(c => c.Item == ItemCatalog.Bandage).Slot;
            if (bSlot != 3) p.ProbeInventory.Move(bSlot, 3, 0);
            int cSlot = p.ProbeInventory.Held().First(c => c.Item == ItemCatalog.Cloth).Slot;
            if (cSlot != 4) p.ProbeInventory.Move(cSlot, 4, 0);
        });
        harness.Update(InputEvents.UiAction("""{"action":"bind","slot":6,"kind":"item","id":"ration"}"""));

        Dictionary<int, (bool Usable, string Refusal, string Kind, string Id, int Count)> entries = ReadProjectedHotbar(harness.LatestProjectionJson());
        Check.That(!entries[1].Usable && entries[1].Refusal.Contains("stamina is already full", StringComparison.OrdinalIgnoreCase),
            $"slot 1 Steady Footing dims at full stamina via shared preview/execution rule (refusal='{entries[1].Refusal}', R12729-1)");
        Check.That(!entries[2].Usable && entries[2].Refusal.Contains("Carrying no torch", StringComparison.OrdinalIgnoreCase),
            $"slot 2 light dims without torches (refusal='{entries[2].Refusal}', #12729)");
        Check.That(!entries[3].Usable && entries[3].Refusal.Contains("already at full health", StringComparison.OrdinalIgnoreCase),
            $"slot 3 bandage dims at full health via Hotbar.Look (refusal='{entries[3].Refusal}', #12729)");
        Check.That(!entries[4].Usable && entries[4].Refusal.Contains("crafting", StringComparison.OrdinalIgnoreCase),
            $"slot 4 cloth dims as non-usable material via Hotbar.Look (refusal='{entries[4].Refusal}', #12729)");
        Check.That(!entries[6].Usable && entries[6].Refusal.Contains("ration", StringComparison.OrdinalIgnoreCase),
            $"slot 6 named-item ration dims when out of stock via Hotbar.Look (refusal='{entries[6].Refusal}', #12729)");

        // 2b. R12729-1: Enter an editable chamber with an open sky ceiling so aiming up has no reachable surface
        //     and aiming down hits a real editable floor — prove Place Light keeps its catalog surface refusal when
        //     aiming up (NOT overwritten to usable=true) and flips to usable=true automatically on idle update when aiming down!
        DebugRoomSpec torchRoom = new(
            "step5-torch-usability-room",
            "Step 5 Torch Usability Room",
            "Editable floor with open sky for Place Light preview check (R12729-1).",
            VoxelSurfaceMode.GreedyCubes,
            AllowEditing: true,
            () =>
            {
                DebugRoomBuilder room = new(24, 24, 24);
                room.FillBox(2, 1, 2, 21, 1, 21, BlockId.Stone);
                return room.Build(spawnFeet: new Vector3(12f, 2f, 12f));
            });
        harness.Call(p =>
        {
            p.ProbePlayer.EnterDebugRoom(torchRoom);
            p.ProbeInventory.Grant("torch", 1);
            p.ProbePlayer.LookTo(0d, 1.35d); // Aim straight up at open sky (no reachable surface)
        });
        harness.Update(); // Pure idle update (no select/claim!) -> R12729-2 refreshes projection automatically!
        entries = ReadProjectedHotbar(harness.LatestProjectionJson());
        Check.That(!entries[2].Usable
            && entries[2].Refusal.Contains("Nothing within reach to place the torch on", StringComparison.OrdinalIgnoreCase),
            $"Place Light aimed into sky keeps catalog surface refusal on rendered projection (usable={entries[2].Usable}, refusal='{entries[2].Refusal}', R12729-1)");

        // Aim at editable floor -> pure idle update flips Place Light to usable=true automatically!
        harness.Call(p => p.ProbePlayer.LookTo(0d, -0.75d));
        harness.Update();
        entries = ReadProjectedHotbar(harness.LatestProjectionJson());
        Check.That(entries[2].Usable && entries[2].Refusal.Length == 0,
            $"Place Light aimed at reachable floor flips to usable=true on idle update (refusal='{entries[2].Refusal}', R12729-1, R12729-2)");

        // 2c. R12729-2: Passive damage, stamina drain, and passive pickup MUST refresh visible hotbar slots
        //     on an idle update with ZERO select/claim actions!
        int bandageCountBefore = entries[3].Count;
        harness.Call(p =>
        {
            p.ProbePlayer.Vitals.TakeHit(20, "usability-check");
            p.ProbePlayer.Stamina.Spend(25f);
            p.ProbeInventory.Grant("ration", 1);
            p.ProbeInventory.Receive(ItemCatalog.Bandage, 1);
        });
        harness.Update(); // ZERO claims, ZERO select!
        entries = ReadProjectedHotbar(harness.LatestProjectionJson());
        Check.That(entries[1].Usable, "slot 1 Steady Footing flips usable=true on idle update after stamina drain (R12729-1, R12729-2)");
        Check.That(entries[3].Usable, "slot 3 bandage flips usable=true on idle update after damage without any select/claim (R12729-2)");
        Check.Equal(bandageCountBefore + 1, entries[3].Count, "slot 3 bandage count updates on idle update after passive pickup (R12729-2)");
        Check.That(entries[6].Usable, "slot 6 named-item ration flips usable=true on idle update after grant without any select/claim (R12729-2)");

        // 3. R12729-2: Hotbar.Look runs ONLY while HotbarVisible is true — verify through real projection-requesting paths!
        long looksWhileVisible = harness.Product.ProbeActions.HotbarLookEvaluations;
        Check.That(looksWhileVisible > 0, "Hotbar.Look ran while hotbar HUD was visible");

        // Open World Map (hides hotbar HUD in CraftSurviveProduct.Update) and also run a real Claimed/UpdatePausedMenu path while hidden:
        harness.Call(p => p.ProbeSetMapOpen(true));
        harness.Update();
        long looksAfterMapOpen = harness.Product.ProbeActions.HotbarLookEvaluations;
        for (int i = 0; i < 4; i++)
        {
            harness.Update();
        }
        // Also drive a real projection-requesting UpdatePausedMenu while HotbarVisible is false!
        harness.Call(p =>
        {
            p.ProbeActions.HotbarVisible = false;
            ProductUpdate pausedProjectionUpdate = new(new ProductUpdateFacts(
                ProductLifecycleState.Running, 1, 1, 0, (ulong)harness.Step, 60, 0, 0, 1d / 60d),
                [InputEvents.UiAction("""{"action":"select","slot":4}""")]);
            p.ProbeActions.UpdatePausedMenu(pausedProjectionUpdate);
        });
        Check.Equal(looksAfterMapOpen, harness.Product.ProbeActions.HotbarLookEvaluations,
            "Hotbar.Look performs ZERO evaluations while hidden across real projection-requesting updates (R12729-2)");

        // Close World Map -> HotbarVisible flips false -> true -> idle Update immediately resumes Hotbar.Look and publishes!
        harness.Call(p => p.ProbeSetMapOpen(false));
        harness.Update();
        Check.That(harness.Product.ProbeActions.HotbarLookEvaluations > looksAfterMapOpen,
            "Hotbar.Look resumes automatically when hotbar becomes visible again (R12729-2)");

        // 4. R12729-4: Binding onto an occupied hotbar slot when EVERY pack & hotbar slot is full refuses cleanly!
        using ProductHarness fullPackHarness = new();
        fullPackHarness.Call(p =>
        {
            // Fill every single slot 0..35 (starting pack already holds Pickaxe at 9 and BlacksmithHammer at 10).
            p.ProbeInventory.Grant("cloth", 1);
            for (int s = 0; s < InventorySlots.Count; s++)
            {
                if (!p.ProbeInventory.Held().Any(c => c.Slot == s))
                {
                    p.ProbeInventory.Grant("cloth", 1);
                    int src = p.ProbeInventory.Held().Last(c => c.Item == ItemCatalog.Cloth && c.Count > 1).Slot;
                    p.ProbeInventory.Move(src, s, 1);
                }
            }
        });
        Check.Equal(InventorySlots.Count, fullPackHarness.Product.ProbeInventory.Held().Count, "all 36 pack+hotbar slots occupied");
        CatalogItem originalSlot0Item = fullPackHarness.Product.ProbeInventory.Held().First(c => c.Slot == 0).Item;
        fullPackHarness.Update(InputEvents.UiAction("""{"action":"bind","slot":0,"kind":"action","id":"rest"}"""));
        Check.That(fullPackHarness.Product.ProbeActions.Readout().Contains("free a pack slot first", StringComparison.OrdinalIgnoreCase),
            $"binding onto occupied hotbar slot when pack is full refuses cleanly (got '{fullPackHarness.Product.ProbeActions.Readout()}', R12729-4)");
        Check.Equal(originalSlot0Item, fullPackHarness.Product.ProbeInventory.Held().First(c => c.Slot == 0).Item,
            "refused full-pack bind leaves the existing item in slot 0 intact (R12729-4)");
    }

    internal static void BuildToolAndWordsParity()
    {
        using ProductHarness harness = new();
        // Leave the default ClimbHall debug room so overworld piece building is active, and wait for spawn chunks to stream in.
        harness.Call(p => p.ProbePlayer.ReturnFromSeparateSpace());
        Work.Wait groundReady = Work.Until(() =>
        {
            harness.Call(p =>
            {
                p.ProbePlayer.HoldResidency();
                p.ProbePlayer.LookTo(0d, -0.75d);
            });
            harness.Update();
            return harness.Call(p => p.ProbePlayer.Aim().Outcome == TerrainPickOutcome.Picked);
        }, TimeSpan.FromSeconds(15), TimeSpan.FromMilliseconds(5));
        Check.That(groundReady.Done, $"overworld spawn ground became resident for building parity ({groundReady})");

        // 1. Starting pack holds BlacksmithHammer (NOT in hand); Blade is in hand -> Building set is OFF.
        Check.That(!harness.Product.ProbeCombat.HasBuildToolInHand, "new game does not start holding BlacksmithHammer (#12729)");
        Check.Equal(BuildMode.Off, harness.Product.ProbePlayer.Pieces!.Mode, "piece build mode starts Off");
        Check.That(harness.Product.ProbePlayer.InputState.LiveSet != WanderingControls.Building, "Building context set is inactive without hammer");

        // Without BlacksmithHammer in hand, every placement word refuses cleanly with NeedBuildToolRefusal!
        foreach (string cmd in new[] { "place", "place wall", "place floor", "place stone wall", "place 3x3 floor", "place 4x2 wall" })
        {
            string res = harness.Call(p => p.ProbeActions.ExecuteWords(cmd));
            Check.Equal($"refused: {WanderingActions.NeedBuildToolRefusal}", res,
                $"'{cmd}' refuses without build tool in hand (#12729)");
        }

        // 2. Equip BlacksmithHammer -> stays gated while Blade lowers and Hammer raises, then activates Building context set & live ghost (#12729, #13194)!
        int hammerSlot = harness.Call(p => p.ProbeInventory.Held().First(c => c.Item == ItemCatalog.BlacksmithHammer).Slot);
        harness.Call(p => p.ProbeInventory.Equip(hammerSlot));
        harness.Update();
        Check.That(!harness.Product.ProbeCombat.HasBuildToolInHand,
            "equipping BlacksmithHammer does not enable building while Blade is still lowering (#13194)");
        Check.That(harness.Product.ProbePlayer.InputState.LiveSet != WanderingControls.Building,
            "Building context set stays inactive until BlacksmithHammer finishes raising (#13194)");
        Check.Equal(BuildMode.Off, harness.Product.ProbePlayer.Pieces!.Mode,
            "piece-building mode stays Off until BlacksmithHammer finishes raising (#13194)");
        for (int i = 0; i < 26 && !harness.Product.ProbeCombat.HasBuildToolInHand; i++) harness.Update();
        harness.Update(); // let PlayerController observe ready hammer
        Check.That(harness.Product.ProbeCombat.HasBuildToolInHand, "equipping BlacksmithHammer puts ready build tool in hand once raised (#12729, #13194)");
        Check.Equal(WanderingControls.Building, harness.Product.ProbePlayer.InputState.LiveSet,
            "holding ready BlacksmithHammer activates Building context set (#12729, #13194)");
        Check.Equal(BuildMode.Pieces, harness.Product.ProbePlayer.Pieces!.Mode,
            "holding ready BlacksmithHammer turns on piece-building mode & ghost (#12729, #13194)");

        // Core play actions (Jump, Crouch, Use, Radial, Hotbar) stay active inside Building context set!
        long radialBefore = harness.Product.ProbeRadialOpenSequence;
        harness.Update(InputEvents.Key(KeyboardControl.KeyX, InputEdge.Pressed), InputEvents.Key(KeyboardControl.KeyX, InputEdge.Released));
        Check.Equal(radialBefore + 1, harness.Product.ProbeRadialOpenSequence, "Command Radial stays active in Building context set (#12729)");
        harness.Update(InputEvents.WorldAction("""{"action":"menu-screen-focus","owner":""}"""));

        // 3. Cycle piece (KeyQ / D-pad Down Button13) & cycle material (KeyZ / D-pad Right Button15) in Building!
        PieceKind kind0 = harness.Product.ProbePlayer.Pieces!.Kind;
        harness.Update(InputEvents.Key(KeyboardControl.KeyQ, InputEdge.Pressed), InputEvents.Key(KeyboardControl.KeyQ, InputEdge.Released));
        PieceKind kindAfterQ = harness.Product.ProbePlayer.Pieces!.Kind;
        Check.That(kindAfterQ != kind0, "KeyQ cycles build piece in Building context set (#12729)");

        harness.Update(InputEvents.ControllerButton(ControllerButton.Button13, InputEdge.Pressed),
            InputEvents.ControllerButton(ControllerButton.Button13, InputEdge.Released));
        PieceKind kindAfterPad = harness.Product.ProbePlayer.Pieces!.Kind;
        Check.That(kindAfterPad != kindAfterQ, "Controller D-pad Down (Button13) cycles build piece in Building (#12729)");

        // Cycle back to Wall (PieceKind.Wall) and cycle material with KeyZ and D-pad Right (Button15).
        for (int i = 0; i < PieceCatalog.Kinds.Count && harness.Product.ProbePlayer.Pieces!.Kind != PieceKind.Wall; i++)
            harness.Update(InputEvents.Key(KeyboardControl.KeyQ, InputEdge.Pressed), InputEvents.Key(KeyboardControl.KeyQ, InputEdge.Released));
        Check.Equal(PieceKind.Wall, harness.Product.ProbePlayer.Pieces!.Kind, "cycled back to Wall");

        PieceMaterial mat0 = harness.Product.ProbePlayer.Pieces!.Material;
        harness.Update(InputEvents.Key(KeyboardControl.KeyZ, InputEdge.Pressed), InputEvents.Key(KeyboardControl.KeyZ, InputEdge.Released));
        PieceMaterial matAfterZ = harness.Product.ProbePlayer.Pieces!.Material;
        Check.That(matAfterZ != mat0, "KeyZ cycles build material in Building context set (#12729)");

        harness.Update(InputEvents.ControllerButton(ControllerButton.Button15, InputEdge.Pressed),
            InputEvents.ControllerButton(ControllerButton.Button15, InputEdge.Released));
        PieceMaterial matAfterPad = harness.Product.ProbePlayer.Pieces!.Material;
        Check.That(matAfterPad != matAfterZ, "Controller D-pad Right (Button15) cycles build material in Building (#12729)");

        // Return material to Planks (default Wall material) for exact parity test!
        for (int i = 0; i < PieceCatalog.Materials(PieceKind.Wall).Count && harness.Product.ProbePlayer.Pieces!.Material != PieceMaterial.Planks; i++)
            harness.Update(InputEvents.Key(KeyboardControl.KeyZ, InputEdge.Pressed), InputEvents.Key(KeyboardControl.KeyZ, InputEdge.Released));
        Check.Equal(PieceMaterial.Planks, harness.Product.ProbePlayer.Pieces!.Material, "Wall material reset to Planks");

        // 4. EXACT PARITY TEST: Build hammer Primary/RT placement vs typed `place wall` at the exact same ground aim!
        //    Stand in open world looking ~38° down at ground ahead (within reach, not overlapping body).
        harness.Call(p => p.ProbePlayer.LookTo(0d, -0.68d));
        harness.Update();

        int countBefore = harness.Product.ProbePlayer.Pieces!.Set.Count;
        // 4a. Place via controller RT (Button7) build hammer press -> verify piece placed & no melee swing!
        int swingsBeforeBuild = harness.Product.ProbeCombat.Swing.SwingCount;
        harness.Update(InputEvents.ControllerButton(ControllerButton.Button7, InputEdge.Pressed),
            InputEvents.ControllerButton(ControllerButton.Button7, InputEdge.Released));
        Check.Equal(swingsBeforeBuild, harness.Product.ProbeCombat.Swing.SwingCount,
            "RT with BlacksmithHammer places piece rather than swinging melee attack (#12729)");
        Check.Equal(countBefore + 1, harness.Product.ProbePlayer.Pieces!.Set.Count,
            $"RT with BlacksmithHammer places 1 building piece (pieces={harness.Product.ProbePlayer.Pieces!.Readout()} | actions={harness.Product.ProbeActions.Readout()}, #12729)");
        PlacedPiece placedByHammer = harness.Product.ProbePlayer.Pieces!.Set.Pieces[^1];

        // Undo via Controller RS press (Button11)!
        harness.Update(InputEvents.ControllerButton(ControllerButton.Button11, InputEdge.Pressed),
            InputEvents.ControllerButton(ControllerButton.Button11, InputEdge.Released));
        Check.Equal(countBefore, harness.Product.ProbePlayer.Pieces!.Set.Count,
            "Controller RS press (Button11) undoes placed building piece (#12729)");

        // 4b. Place via typed `place wall` at the EXACT same stance & aim -> must produce the IDENTICAL PlacedPiece!
        string wallWordOutcome = harness.Call(p => p.ProbeActions.ExecuteWords("place wall"));
        Check.That(!wallWordOutcome.StartsWith("refused:", StringComparison.Ordinal),
            $"typed 'place wall' succeeds with BlacksmithHammer in hand (got '{wallWordOutcome}', #12729)");
        Check.Equal(countBefore + 1, harness.Product.ProbePlayer.Pieces!.Set.Count, "typed 'place wall' places 1 wall");
        PlacedPiece placedByWords = harness.Product.ProbePlayer.Pieces!.Set.Pieces[^1];
        Check.Equal(placedByHammer, placedByWords,
            "typed 'place wall' and build hammer RT produce the EXACT same PlacedPiece (#12729 parity invariant)");

        // 4c. Aim directly at the placed wall's centre and remove it via controller LT (Button6) build hammer remove!
        harness.Call(p =>
        {
            Vector3 wallCentre = placedByWords.Anchor + (Vector3.UnitY * (PieceCatalog.WallHeight * 0.5f));
            Vector3 toWall = Vector3.Normalize(wallCentre - p.ProbePlayer.WorldEyePosition);
            double yaw = Math.Atan2(toWall.X, -toWall.Z);
            double pitch = Math.Asin(Math.Clamp(toWall.Y, -0.99f, 0.99f));
            p.ProbePlayer.LookTo(yaw, pitch);
        });
        harness.Update();
        harness.Update(InputEvents.ControllerButton(ControllerButton.Button6, InputEdge.Pressed),
            InputEvents.ControllerButton(ControllerButton.Button6, InputEdge.Released));
        Check.Equal(countBefore, harness.Product.ProbePlayer.Pieces!.Set.Count,
            "Controller LT (Button6) with BlacksmithHammer removes aimed building piece (#12729)");

        // Restore ground aim for stone wall + 3x3 floor tests.
        harness.Call(p => p.ProbePlayer.LookTo(0d, -0.68d));
        harness.Update();

        // 4d. Typed `place stone wall` places Masonry wall at exact anchor; Backspace undoes it!
        string stoneOutcome = harness.Call(p => p.ProbeActions.ExecuteWords("place stone wall"));
        Check.That(!stoneOutcome.StartsWith("refused:", StringComparison.Ordinal), $"typed 'place stone wall' succeeds ({stoneOutcome})");
        PlacedPiece stoneWall = harness.Product.ProbePlayer.Pieces!.Set.Pieces[^1];
        Check.Equal(PieceKind.Wall, stoneWall.Kind, "'place stone wall' places Wall");
        Check.Equal(PieceMaterial.Masonry, stoneWall.Material, "'place stone wall' uses Masonry material");
        harness.Update(InputEvents.Key(KeyboardControl.Backspace, InputEdge.Pressed),
            InputEvents.Key(KeyboardControl.Backspace, InputEdge.Released));
        Check.Equal(countBefore, harness.Product.ProbePlayer.Pieces!.Set.Count, "Backspace undoes placed piece in Building (#12729)");

        // 4e. Typed `place 3x3 floor` places 9 Floor pieces from the exact same anchor & Command Radial Undo removes all 9!
        //     Verify reach & material checks apply identically to typed words and hammer!
        string badMatRes = harness.Call(p => p.ProbeActions.ExecuteWords("place shingles wall"));
        Check.That(badMatRes.StartsWith("refused:", StringComparison.Ordinal) && badMatRes.Contains("cannot be made of", StringComparison.OrdinalIgnoreCase),
            $"typed 'place shingles wall' enforces material rules (got '{badMatRes}', #12729)");

        // Aim at sky (out of reach) -> BOTH hammer RT and typed `place 3x3 floor` refuse with the exact same reach message!
        harness.Call(p => p.ProbePlayer.LookTo(0d, 1.35d));
        harness.Update();
        harness.Update(InputEvents.ControllerButton(ControllerButton.Button7, InputEdge.Pressed),
            InputEvents.ControllerButton(ControllerButton.Button7, InputEdge.Released));
        Check.Equal(countBefore, harness.Product.ProbePlayer.Pieces!.Set.Count, "hammer RT out of reach places nothing");
        Check.That(harness.Product.ProbeActions.Readout().Contains("nothing within reach to build on", StringComparison.OrdinalIgnoreCase),
            "hammer RT out of reach reports exact reach refusal");
        string skyFloor = harness.Call(p => p.ProbeActions.ExecuteWords("place 3x3 floor"));
        Check.That(skyFloor.StartsWith("refused:", StringComparison.Ordinal)
            && skyFloor.Contains("nothing within reach to build on", StringComparison.OrdinalIgnoreCase),
            $"typed 'place 3x3 floor' enforces the exact same reach refusal (got '{skyFloor}', #12729)");

        // Aim back at open ground (at pitch -0.68d, matching the verified ground spot above) -> places 9 floor pieces!
        harness.Call(p => p.ProbePlayer.LookTo(0d, -0.68d));
        harness.Update();
        string floor3x3 = harness.Call(p => p.ProbeActions.ExecuteWords("place 3x3 floor"));
        Check.That(!floor3x3.StartsWith("refused:", StringComparison.Ordinal),
            $"typed 'place 3x3 floor' places cleanly with build hammer in hand (got '{floor3x3}', #12729)");
        Check.Equal(countBefore + 9, harness.Product.ProbePlayer.Pieces!.Set.Count,
            "typed 'place 3x3 floor' places all 9 floor pieces (#12729)");
        // Capture all 9 placed floor pieces before undoing, then verify hammer LMB Floor placement matches the exact anchor!
        PlacedPiece[] floor3x3Pieces = [.. harness.Product.ProbePlayer.Pieces!.Set.Pieces];
        // Undo all 9 floor pieces via Command Radial Undo claim!
        harness.Update(InputEvents.UiAction("""{"action":"undo"}"""));
        Check.Equal(countBefore, harness.Product.ProbePlayer.Pieces!.Set.Count,
            "Command Radial undo removes the entire 3x3 floor batch cleanly (#12729)");

        // Now cycle hammer to Floor + Planks and press hammer Primary at the exact same aim -> exact anchor is in floor3x3Pieces!
        for (int i = 0; i < PieceCatalog.Kinds.Count && harness.Product.ProbePlayer.Pieces!.Kind != PieceKind.Floor; i++)
            harness.Update(InputEvents.Key(KeyboardControl.KeyQ, InputEdge.Pressed), InputEvents.Key(KeyboardControl.KeyQ, InputEdge.Released));
        Check.Equal(PieceKind.Floor, harness.Product.ProbePlayer.Pieces!.Kind, "hammer cycled to Floor");
        harness.Update(InputEvents.PointerButton(PointerButton.Primary, InputEdge.Pressed),
            InputEvents.PointerButton(PointerButton.Primary, InputEdge.Released));
        Check.Equal(countBefore + 1, harness.Product.ProbePlayer.Pieces!.Set.Count, "hammer LMB places single Floor piece");
        PlacedPiece hammerFloor = harness.Product.ProbePlayer.Pieces!.Set.Pieces[^1];
        Check.That(floor3x3Pieces.Contains(hammerFloor),
            $"typed 'place 3x3 floor' shares the exact anchor {hammerFloor} with build hammer LMB Floor placement (#12729)");
        harness.Update(InputEvents.UiAction("""{"action":"undo"}"""));

        // 5. Putting BlacksmithHammer away (KeyV) ends Building context set & BuildMode immediately!
        harness.Update(InputEvents.Key(KeyboardControl.KeyV, InputEdge.Pressed), InputEvents.Key(KeyboardControl.KeyV, InputEdge.Released));
        harness.Update();
        Check.That(!harness.Product.ProbeCombat.HasBuildToolInHand, "KeyV puts BlacksmithHammer away (#12729)");
        Check.That(harness.Product.ProbePlayer.InputState.LiveSet != WanderingControls.Building,
            "putting BlacksmithHammer away ends Building context set immediately (#12729)");
        Check.Equal(BuildMode.Off, harness.Product.ProbePlayer.Pieces!.Mode,
            "putting BlacksmithHammer away turns off BuildMode and hides ghost immediately (#12729)");
        Check.Equal($"refused: {WanderingActions.NeedBuildToolRefusal}", harness.Call(p => p.ProbeActions.ExecuteWords("place wall")),
            "stowed BlacksmithHammer refuses 'place wall' cleanly (#12729)");

        // 6. R12729-5 & R12729-6: Bind Rest, Enter Cave, Leave Cave, and shipped Formula "torch" outdoors in daylight;
        //    verify EVERY slot dims with its exact execution refusal on idle projection and flips usable=true when conditions recover!
        harness.Call(p => p.ProbeConditions.SetHour(12d)); // Daylight outdoors
        harness.Update(InputEvents.UiAction("""{"action":"bind","slot":4,"kind":"action","id":"rest"}"""));
        harness.Update(InputEvents.UiAction("""{"action":"bind","slot":5,"kind":"action","id":"enter"}"""));
        harness.Update(InputEvents.UiAction("""{"action":"bind","slot":6,"kind":"action","id":"leave"}"""));
        harness.Update(InputEvents.UiAction("""{"action":"bind","slot":7,"kind":"formula","id":"torch"}"""));
        Check.Equal("formula", harness.Product.ProbeActions.SharedHotbar[8]?.Do, "slot 7 binds formula Asked (R12729-5)");
        Check.Equal("torch", harness.Product.ProbeActions.SharedHotbar[8]?.To, "slot 7 targets shipped 'torch' formula (R12729-5)");

        // Aim into the sky in daylight outdoors -> ALL FOUR slots MUST dim with exact execution refusals!
        harness.Call(p =>
        {
            Check.That(p.ProbeActions.SaveHotbarNow(), "save hotbar with shipped torch formula (R12729-5)");
            p.ProbeActions.RestoreHotbarNow();
            p.ProbePlayer.LookTo(0d, 1.35d); // Aim into sky
        });
        harness.Update(); // Pure idle update
        Check.Equal("torch", harness.Product.ProbeActions.SharedHotbar[8]?.To, "shipped 'torch' formula survives save/reload (R12729-5)");
        Dictionary<int, (bool Usable, string Refusal, string Kind, string Id, int Count)> outdoorProjection = ReadProjectedHotbar(harness.LatestProjectionJson());
        Check.That(!outdoorProjection[4].Usable
            && outdoorProjection[4].Refusal.Contains("it is not night", StringComparison.OrdinalIgnoreCase),
            $"Rest dims in daylight with execution reason on idle projection (usable={outdoorProjection[4].Usable}, refusal='{outdoorProjection[4].Refusal}', R12729-6)");
        Check.That(!outdoorProjection[5].Usable
            && outdoorProjection[5].Refusal.Contains("no dungeon entrance within", StringComparison.OrdinalIgnoreCase),
            $"Enter Cave dims away from entrance with execution reason on idle projection (usable={outdoorProjection[5].Usable}, refusal='{outdoorProjection[5].Refusal}', R12729-6)");
        Check.That(!outdoorProjection[6].Usable
            && outdoorProjection[6].Refusal.Contains("not in a dungeon", StringComparison.OrdinalIgnoreCase),
            $"Leave Cave dims outdoors with execution reason on idle projection (usable={outdoorProjection[6].Usable}, refusal='{outdoorProjection[6].Refusal}', R12729-6)");
        Check.That(!outdoorProjection[7].Usable
            && outdoorProjection[7].Refusal.Contains("aim at the ground within", StringComparison.OrdinalIgnoreCase),
            $"Formula 'torch' dims when aimed into sky with CastAtAim reason on idle projection (usable={outdoorProjection[7].Usable}, refusal='{outdoorProjection[7].Refusal}', R12729-6)");

        // Flip to night AND aim down at reachable ground -> pure idle update flips BOTH Rest and Formula 'torch' to usable=true!
        harness.Call(p =>
        {
            p.ProbeConditions.SetHour(23d); // Nighttime
            p.ProbePlayer.LookTo(0d, -0.68d); // Aim at reachable overworld ground
        });
        harness.Update(); // ZERO claims, ZERO selects -> idle projection refreshes automatically!
        outdoorProjection = ReadProjectedHotbar(harness.LatestProjectionJson());
        Check.That(outdoorProjection[4].Usable && outdoorProjection[4].Refusal.Length == 0,
            $"Rest flips to usable=true on idle projection at night (refusal='{outdoorProjection[4].Refusal}', R12729-6)");
        Check.That(outdoorProjection[7].Usable && outdoorProjection[7].Refusal.Length == 0,
            $"Formula 'torch' flips to usable=true on idle projection when aimed at ground (refusal='{outdoorProjection[7].Refusal}', R12729-6)");

        // Activate saved Formula 'torch' from hotbar -> casts cleanly!
        harness.Update(InputEvents.Key(KeyboardControl.Digit8, InputEdge.Pressed), InputEvents.Key(KeyboardControl.Digit8, InputEdge.Released));
        Check.That(harness.Product.ProbeActions.Readout().Contains("last=formula: Torch on ", StringComparison.Ordinal),
            $"activating saved Formula 'torch' aimed at reachable ground casts cleanly (got '{harness.Product.ProbeActions.Readout()}', R12729-5)");
    }

    private static Dictionary<int, (bool Usable, string Refusal, string Kind, string Id, int Count)> ReadProjectedHotbar(string json)
    {
        Dictionary<int, (bool, string, string, string, int)> map = [];
        using JsonDocument doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("hotbarEntries", out JsonElement entries)) return map;
        foreach (JsonElement e in entries.EnumerateArray())
        {
            int slot = e.GetProperty("slot").GetInt32();
            bool usable = e.GetProperty("usable").GetBoolean();
            string refusal = e.GetProperty("refusal").GetString() ?? string.Empty;
            string kind = e.GetProperty("kind").GetString() ?? string.Empty;
            string id = e.GetProperty("id").GetString() ?? string.Empty;
            int count = e.TryGetProperty("count", out JsonElement countEl) ? countEl.GetInt32() : 0;
            map[slot] = (usable, refusal, kind, id, count);
        }
        return map;
    }
}
