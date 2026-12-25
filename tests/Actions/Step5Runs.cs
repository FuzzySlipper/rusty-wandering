using System.Numerics;
using System.Text.Json;
using CraftSurvive.Game.Modules.Actions;
using CraftSurvive.Game.Modules.Building;
using CraftSurvive.Game.Modules.Combat;
using CraftSurvive.Game.Modules.Inventory;
using CraftSurvive.Game.Modules.Options;
using CraftSurvive.Game.Modules.Survival;
using CraftSurvive.Game.Modules.Terrain;
using Rusty.Engine;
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
        Check.That(harness.Product.ProbeCombat.HasBuildToolInHand, "ByKind Digit2 puts BlacksmithHammer into hand (#12729)");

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

        // 7. ActAtOnce mode via PlayerOptions: Digit3 eats meat immediately again!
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

        Dictionary<int, (bool Usable, string Refusal, string Kind, string Id)> entries = ReadProjectedHotbar(harness.LatestProjectionJson());
        Check.That(!entries[2].Usable && entries[2].Refusal.Contains("Carrying no torch", StringComparison.OrdinalIgnoreCase),
            $"slot 2 light dims without torches (refusal='{entries[2].Refusal}', #12729)");
        Check.That(!entries[3].Usable && entries[3].Refusal.Contains("already at full health", StringComparison.OrdinalIgnoreCase),
            $"slot 3 bandage dims at full health via Hotbar.Look (refusal='{entries[3].Refusal}', #12729)");
        Check.That(!entries[4].Usable && entries[4].Refusal.Contains("crafting", StringComparison.OrdinalIgnoreCase),
            $"slot 4 cloth dims as non-usable material via Hotbar.Look (refusal='{entries[4].Refusal}', #12729)");
        Check.That(!entries[6].Usable && entries[6].Refusal.Contains("ration", StringComparison.OrdinalIgnoreCase),
            $"slot 6 named-item ration dims when out of stock via Hotbar.Look (refusal='{entries[6].Refusal}', #12729)");

        // Hurt player + grant ration -> slots 3 & 6 immediately become usable!
        harness.Call(p =>
        {
            p.ProbePlayer.Vitals.TakeHit(20, "usability-check");
            p.ProbeInventory.Grant("ration", 1);
        });
        harness.Update(InputEvents.UiAction("""{"action":"select","slot":3}"""));
        entries = ReadProjectedHotbar(harness.LatestProjectionJson());
        Check.That(entries[3].Usable, "slot 3 bandage becomes usable once player is hurt (#12729)");
        Check.That(entries[6].Usable, "slot 6 named-item ration becomes usable once ration is carried (#12729)");

        // 3. Hotbar.Look runs ONLY while HotbarVisible is true (zero cost while hotbar UI is hidden, #12729)!
        long looksWhileVisible = harness.Product.ProbeActions.HotbarLookEvaluations;
        Check.That(looksWhileVisible > 0, "Hotbar.Look ran while hotbar HUD was visible");
        harness.Call(p => p.ProbeActions.HotbarVisible = false);
        harness.Update(InputEvents.UiAction("""{"action":"select","slot":4}"""));
        // Note: CraftSurviveProduct sets HotbarVisible = !OnTitle && !mapOpen && !town.Open inside Update;
        // verify through the real World Map open state (which hides the gameplay hotbar HUD)!
        harness.Update(InputEvents.UiAction("""{"action":"select","slot":4}"""));
        harness.Call(p =>
        {
            p.ProbeActions.HotbarVisible = false;
            long beforeHidden = p.ProbeActions.HotbarLookEvaluations;
            p.ProbeActions.BindHotbar(6, "action", "undo");
            Check.Equal(beforeHidden, p.ProbeActions.HotbarLookEvaluations,
                "Hotbar.Look performs zero evaluations while HotbarVisible is false (#12729)");
            p.ProbeActions.HotbarVisible = true;
        });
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

        // 2. Equip BlacksmithHammer -> activates Building context set & live ghost immediately!
        int hammerSlot = harness.Call(p => p.ProbeInventory.Held().First(c => c.Item == ItemCatalog.BlacksmithHammer).Slot);
        harness.Call(p => p.ProbeInventory.Equip(hammerSlot));
        harness.Update();
        Check.That(harness.Product.ProbeCombat.HasBuildToolInHand, "equipping BlacksmithHammer puts build tool in hand (#12729)");
        Check.Equal(WanderingControls.Building, harness.Product.ProbePlayer.InputState.LiveSet,
            "holding BlacksmithHammer activates Building context set (#12729)");
        Check.Equal(BuildMode.Pieces, harness.Product.ProbePlayer.Pieces!.Mode,
            "holding BlacksmithHammer turns on piece-building mode & ghost (#12729)");

        // Core play actions (Jump, Crouch, Use, Radial, Hotbar) stay active inside Building context set!
        long radialBefore = harness.Product.ProbeRadialOpenSequence;
        harness.Update(InputEvents.Key(KeyboardControl.KeyX, InputEdge.Pressed), InputEvents.Key(KeyboardControl.KeyX, InputEdge.Released));
        Check.Equal(radialBefore + 1, harness.Product.ProbeRadialOpenSequence, "Command Radial stays active in Building context set (#12729)");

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
    }

    private static Dictionary<int, (bool Usable, string Refusal, string Kind, string Id)> ReadProjectedHotbar(string json)
    {
        Dictionary<int, (bool, string, string, string)> map = [];
        using JsonDocument doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("hotbarEntries", out JsonElement entries)) return map;
        foreach (JsonElement e in entries.EnumerateArray())
        {
            int slot = e.GetProperty("slot").GetInt32();
            bool usable = e.GetProperty("usable").GetBoolean();
            string refusal = e.GetProperty("refusal").GetString() ?? string.Empty;
            string kind = e.GetProperty("kind").GetString() ?? string.Empty;
            string id = e.GetProperty("id").GetString() ?? string.Empty;
            map[slot] = (usable, refusal, kind, id);
        }
        return map;
    }
}
