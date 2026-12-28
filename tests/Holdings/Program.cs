using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using CraftSurvive.Game.Modules.Inventory;
using CraftSurvive.Game.Modules.Survival;
using CraftSurvive.Game.Modules.World;
using CraftSurvive.Game.Tests;

// What the expedition owns (#12503): the pack, the gear worn and the goods on the sled are one store and one save, so goods
// that move are never doubled or lost, whenever the game stops, and moving them does and says what it always did. The game's
// own classes run here over the Engine's own store, with real saves in a temporary folder.

string root = Directory.CreateTempSubdirectory("craft-holdings-").FullName;
try
{
    Check.Section("goods stay as many as they were, whenever the game stops during a transfer", () =>
    {
        const int Rations = 10;
        // What is in the pack and on the sled when the game stops after so many of a transfer's writes. The two were saved
        // apart once, and a stop between them left 20 rations of 10 after a stow, and none after a take.
        (string Op, int Writes, int Pack, int Sled)[] left = [("stow", 0, 10, 0), ("stow", 1, 0, 10), ("take", 0, 0, 10), ("take", 1, 10, 0)];
        foreach ((string op, int writes, int pack, int sled) in left)
        {
            string folder = Path.Combine(root, $"{op}-{writes}");
            using (TestGame before = new(folder))
            {
                before.Play(() => before.Pack.Grant(ItemCatalog.Ration.Id, Rations));
                if (op == "take") before.Transfer("stow", ItemCatalog.Ration);
                before.Play(() => { before.Pack.SaveNow(); return true; });
            }

            using (TestGame stopped = new(folder))
            {
                stopped.WritesLeft = writes;
                bool finished = true;
                try { stopped.Transfer(op, ItemCatalog.Ration); }
                catch (GameStopped) { finished = false; }
                Check.Equal(writes == 1, finished, $"{op}: a transfer is saved by one write");
            }

            using TestGame after = new(folder);
            Check.Equal((pack, sled), (after.Pack.Count(ItemCatalog.Ration), after.OnSled(ItemCatalog.Ration)),
                $"{op}, stopped after {writes} write(s): in the pack and on the sled");
        }
    });

    Check.Section("what is carried, worn and on the sled comes back as it was", () =>
    {
        string folder = Path.Combine(root, "return");
        IReadOnlyList<SlotContents> held;
        using (TestGame game = new(folder))
        {
            for (int load = 0; load < 2; load++)
            {
                game.Play(() => game.Pack.Grant(ItemCatalog.Meat.Id, 80));
                game.Transfer("stow", ItemCatalog.Meat);
            }

            game.Play(() => game.Pack.Grant(ItemCatalog.Spear.Id, 3));
            game.Transfer("stow", ItemCatalog.Spear, 2);
            game.Play(() => game.Pack.Equip(0));
            game.Play(() => game.Pack.Grant(ItemCatalog.Torch.Id, 7));
            game.Play(() => game.Pack.Move(1, 30, 3));
            held = game.Pack.Held();
            game.Quit();
        }

        using TestGame again = new(folder);
        // 3 placed/swapped stacks (blade + 2 torch stacks) plus the 2 starting pack tools (pickaxe, blacksmith hammer) = 5 slots.
        Check.That(held.Count == 5 && again.Pack.Held().SequenceEqual(held), "every slot of the pack");
        Check.That(again.Pack.Equipped().SequenceEqual([new EquippedItem(EquipmentSlot.MainHand, ItemCatalog.Spear)]), "the gear worn");
        Check.Equal((160, 2, 162), (again.OnSled(ItemCatalog.Meat), again.OnSled(ItemCatalog.Spear), again.SledLoad), "the goods on the sled");
        // The starting tools (pickaxe 3 + hammer 2 = 5), the blade the spear replaced (2), and the torches (7) weigh 14, leaving 106 of 120.
        Check.Equal("Took 106 of 160 meat from the sled; the pack is full.", again.Transfer("take", ItemCatalog.Meat), "goods that came back are taken as before");
    });

    Check.Section("a sled holds 400 things, in however many stacks", () =>
    {
        string folder = Path.Combine(root, "full");
        using (TestGame game = new(folder))
        {
            string said = "";
            for (int load = 0; load < 12; load++)
            {
                game.Play(() => game.Pack.Grant(ItemCatalog.Spyglass.Id, InventorySlots.Count - Holdings.StartingPackTools.Length));
                said = game.Transfer("stow", ItemCatalog.Spyglass);
            }

            Check.Equal("Stowed 26 of 34 brass spyglass on the sled; the sled is full.", said, "the last load fits in part");
            Check.Equal("The sled is full.", game.Transfer("stow", ItemCatalog.Spyglass), "a full sled takes no more");
        }

        using TestGame again = new(folder);
        Check.Equal((400, 8), (again.OnSled(ItemCatalog.Spyglass), again.Pack.Count(ItemCatalog.Spyglass)), "a full sled comes back full");
    });

    Check.Section("an expedition without a save it can read starts armed with Blade and carrying Pickaxe + Blacksmith Hammer in pack (#12727)", () =>
    {
        string folder = Path.Combine(root, "older");
        byte[] older = TestGame.OlderSave();
        TestGame.Put(folder, SaveManifest.PlayerInventory.Key, older);
        foreach ((string found, string where) in new[] { ("absent", Path.Combine(root, "fresh")), ("discarded", folder) })
        {
            using TestGame game = new(where);
            Check.That(game.Restored.StartsWith(found, StringComparison.OrdinalIgnoreCase), $"the save is {found}, not {game.Restored}");
            Check.That(game.Pack.Held().Count == Holdings.StartingPackTools.Length
                && game.Pack.Count(ItemCatalog.Pickaxe) == 1
                && game.Pack.Count(ItemCatalog.BlacksmithHammer) == 1
                && game.Pack.Held().All(s => s.Slot >= InventorySlots.HotbarSlots)
                && game.SledLoad == 0,
                $"{found}: starting pack holds Pickaxe and BlacksmithHammer in pack slots (not hotbar), and sled is empty");
            Check.That(game.Pack.Equipped().SequenceEqual([new EquippedItem(EquipmentSlot.MainHand, ItemCatalog.Blade)]), $"{found}: the Frontier Blade is in hand");
        }

        Check.That(TestGame.Get(folder, SaveManifest.PlayerInventory.BackupKey).AsSpan().SequenceEqual(older), "a save set aside is kept as the backup");
    });

    Check.Section("a fresh session restores starting pack tools and leaves the sled's goods", () =>
    {
        string folder = Path.Combine(root, "restart");
        using (TestGame game = new(folder))
        {
            game.Play(() => game.Pack.Grant(ItemCatalog.Oil.Id, 9));
            game.Transfer("stow", ItemCatalog.Oil, 5);
            game.Play(() => { game.Pack.Restart(); return true; });
            Check.Equal((Holdings.StartingPackTools.Length, 5), (game.Pack.Held().Count, game.OnSled(ItemCatalog.Oil)), "after the restart");
        }

        using TestGame again = new(folder);
        Check.Equal((Holdings.StartingPackTools.Length, 5), (again.Pack.Held().Count, again.OnSled(ItemCatalog.Oil)), "after the restart and a stop");
    });

    // Helper for the historical container-algebra sections below: empties the pack after Start/Restart without
    // changing Pack's Last readout so the pre-existing 600-op and 3000-op regression traces stay byte-for-byte comparable.
    static void ClearStartingPack(TestGame game) => game.ClearPackQuietly();

    Check.Section("a ration eaten from the sled on the road stays eaten", () =>
    {
        string folder = Path.Combine(root, "road");
        using (TestGame game = new(folder))
        {
            game.Play(() => game.Pack.Grant(ItemCatalog.Ration.Id, 2));
            game.Transfer("stow", ItemCatalog.Ration);
            game.WritesLeft = 0;
            Check.That(game.EatFromSled(), "a meal comes off the sled, and nothing is saved for it on the way");
            game.WritesLeft = 1;
            game.Quit();
        }

        using TestGame again = new(folder);
        Check.Equal(1, again.OnSled(ItemCatalog.Ration), "quitting before the journey's end saves what was eaten");
        Check.That(again.EatFromSled() && !again.EatFromSled() && again.SledLoad == 0, "an empty sled feeds nobody");
    });

    Check.Section("what is used up leaves the pack before the hotbar", () =>
    {
        using TestGame game = new(Path.Combine(root, "use"), saves: false);
        SlotContents[] scattered = [new(0, ItemCatalog.Meat, 2), new(12, ItemCatalog.Meat, 2)];
        void Scatter()
        {
            game.Play(() => { game.Pack.Restart(); return true; });
            ClearStartingPack(game);
            game.Play(() => game.Pack.Grant(ItemCatalog.Meat.Id, 4));
            game.Play(() => game.Pack.Move(0, 12, 2));
            Check.That(game.Pack.Held().SequenceEqual(scattered), "two on the hotbar and two in the pack");
        }

        Scatter();
        Check.That(game.Play(() => game.Pack.Spend(ItemCatalog.Meat)) && game.Pack.Held()[1].Count == 1, "one is spent from the pack");
        Check.That(game.Play(() => game.Pack.Spend(ItemCatalog.Meat, 0)) && game.Pack.Held()[0].Count == 1, "or from the slot asked for");
        Check.That(!game.Play(() => game.Pack.Spend(ItemCatalog.Hide)), "what isn't carried can't be spent");
        Scatter();
        game.Play(() => game.Pack.Spend(ItemCatalog.Meat));
        Check.Equal("crafted 1 ration from 2 meat", game.Play(() => game.Pack.Craft("ration")), "a recipe takes from both");
        Check.That(game.Pack.Held().SequenceEqual([new(0, ItemCatalog.Meat, 1), new(1, ItemCatalog.Ration, 1)]), "the pack's first, then the hotbar's");

        game.Play(() => { game.Pack.Restart(); return true; });
        ClearStartingPack(game);
        game.Play(() => game.Pack.Grant(ItemCatalog.Meat.Id, 3));
        game.Play(() => game.Pack.Grant(ItemCatalog.Spyglass.Id, InventorySlots.Count - 1));
        IReadOnlyList<SlotContents> full = game.Pack.Held();
        Check.Equal("craft ration refused: no slot for the ration", game.Play(() => game.Pack.Craft("ration")), "a recipe needs a place for what it makes");
        Check.That(game.Pack.Held().SequenceEqual(full), "and uses nothing up without one");
    });

    Check.Section("new items join their kind, then take the first empty slot", () =>
    {
        using TestGame game = new(Path.Combine(root, "new"), saves: false);
        void Give(CatalogItem item, int count) => game.Play(() => game.Pack.Grant(item.Id, count));
        void Move(int from, int to, int count = 0) => game.Play(() => game.Pack.Move(from, to, count));
        void Empty() { game.Play(() => { game.Pack.Restart(); return true; }); ClearStartingPack(game); }

        Empty();
        Give(ItemCatalog.Meat, 99);
        Move(0, 4, 2);
        Give(ItemCatalog.Meat, 5);
        Give(ItemCatalog.Hide, 1);
        Check.That(game.Pack.Held().SequenceEqual([new(0, ItemCatalog.Meat, 99), new(1, ItemCatalog.Hide, 1), new(4, ItemCatalog.Meat, 5)]), "a pickup tops up its kind in slot order");
        Empty();
        Give(ItemCatalog.Coat, 1);
        Give(ItemCatalog.Coat, 1);
        Check.That(game.Pack.Held().SequenceEqual([new(0, ItemCatalog.Coat, 1), new(1, ItemCatalog.Coat, 1)]), "a second coat takes a slot of its own");
        Empty();
        Give(ItemCatalog.Spyglass, InventorySlots.Count);
        IReadOnlyList<SlotContents> full = game.Pack.Held();
        Give(ItemCatalog.Claw, 1);
        Check.That(game.Pack.Held().SequenceEqual(full) && game.Last.EndsWith("left behind: no free slot", StringComparison.Ordinal), "what doesn't fit is left whole");

        // Slots tied to an action are kept free while another is left (#11804).
        int Bare(IReadOnlySet<int> tied) { int slot = -1; game.Play(() => game.Pack.Unequip(EquipmentSlot.MainHand, -1, out slot, tied)); return slot; }
        Empty();
        Check.Equal(3, Bare(new HashSet<int> { 0, 1, 2 }), "gear taken off passes over slots tied to an action");
        Empty();
        Give(ItemCatalog.Spyglass, InventorySlots.Count - 1);
        Move(1, InventorySlots.Count - 1);
        Check.Equal(1, Bare(new HashSet<int> { 0, 1, 2 }), "but takes one when no other is left");
    });

    Check.Section("moving goods does and says what it always did", () =>
    {
        const int Steps = 600;
        // The run as it went when the pack and the sled each kept their own count, before Rusty Worlds' containers. Set
        // HOLDINGS_TRACE to a file's path to read a run step by step.
        const string Always = "D20EEBD14475F0A6";
        StringBuilder trace = new();
        using TestGame game = new(Path.Combine(root, "trace"), saves: false);
        ClearStartingPack(game);
        // A fixed run of requests, drawn the same way every time.
        uint state = 12503;
        int Draw(int below) { state = state * 1664525 + 1013904223; return (int)((state >> 8) % (uint)below); }
        for (int step = 0; step < Steps; step++)
        {
            CatalogItem item = ItemCatalog.All[Draw(ItemCatalog.All.Count)];
            int? count = Draw(3) == 0 ? null : 1 + Draw(130);
            string did = Draw(10) switch
            {
                0 or 1 or 2 => $"grant {game.Play(() => game.Pack.Grant(item.Id, 1 + Draw(60)))[..9]}",
                3 or 4 or 5 => game.Transfer("stow", Carried(game, item), count),
                6 or 7 => game.Transfer("take", Loaded(game, item), count),
                8 => game.Play(() => game.Pack.Move(Draw(InventorySlots.Count), Draw(InventorySlots.Count), Draw(20))),
                _ => $"spent {Carried(game, item).Id}: {game.Play(() => game.Pack.Spend(Carried(game, item)))}",
            };
            trace.Append(step).Append(": ").Append(did).Append(" | ").Append(game.Last).Append(" | ")
                .AppendJoin(' ', game.Pack.Held().Select(held => $"{held.Slot}={held.Count}{held.Item.Id}")).Append(" | ").Append(game.SledLoad).Append(' ')
                .AppendJoin(' ', ItemCatalog.All.Where(kind => game.OnSled(kind) > 0).Select(kind => $"{game.OnSled(kind)}{kind.Id}")).Append('\n');
        }

        if (Environment.GetEnvironmentVariable("HOLDINGS_TRACE") is string path) File.WriteAllText(path, trace.ToString());
        Check.Equal(Always, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(trace.ToString())))[..Always.Length], $"{Steps} grants, stows, takes, moves and uses");

        // Mostly ask for something that is there, so that most requests move goods.
        CatalogItem Carried(TestGame from, CatalogItem otherwise) => from.Pack.Held() is { Count: > 0 } held ? held[Draw(held.Count)].Item : otherwise;
        CatalogItem Loaded(TestGame from, CatalogItem otherwise) =>
            ItemCatalog.All.Where(kind => from.OnSled(kind) > 0).ToArray() is { Length: > 0 } kinds ? kinds[Draw(kinds.Length)] : otherwise;
    });

    Check.Section("crafting, gear and gifts do and say what they always did", () =>
    {
        const int Steps = 3000;
        // The run as it went when the game planned for itself where new items go in the pack. HOLDINGS_TRACE_NEW is its file.
        const string Always = "5ABBF3C39BE923B3";
        StringBuilder trace = new();
        using TestGame game = new(Path.Combine(root, "trace-new"), saves: false);
        ClearStartingPack(game);
        uint state = 12547;
        int Draw(int below) { state = state * 1664525 + 1013904223; return (int)((state >> 8) % (uint)below); }
        CatalogItem[] supplies = [.. ItemCatalog.All.Where(item => item.Gear is null)], gear = [.. ItemCatalog.All.Where(item => item.Gear is not null)];
        for (int step = 0; step < Steps; step++)
        {
            CatalogItem supply = supplies[Draw(supplies.Length)];
            CatalogItem piece = gear[Draw(gear.Length)];
            EquipmentSlot where = EquipmentSlots.All[Draw(EquipmentSlots.All.Count)];
            int placed = -1;
            string did = Draw(16) switch
            {
                0 or 1 => $"grant {game.Play(() => game.Pack.Grant(supply.Id, 1 + Draw(30)))[..9]}",
                2 => $"received {game.Play(() => game.Pack.Receive(supply, 1 + Draw(60)))} {supply.Id}",
                3 or 4 => $"received {game.Play(() => game.Pack.Receive(piece, 1 + Draw(12)))} {piece.Id}",
                5 or 6 or 7 => game.Play(() => game.Pack.Craft(Recipes.All[Draw(Recipes.All.Count)].Id)),
                8 or 9 => game.Play(() => game.Pack.Equip(Filled(gearOnly: true))),
                10 or 11 or 12 => game.Play(() => game.Pack.Unequip(where, Draw(4) == 0 ? Draw(InventorySlots.Count) : -1,
                    out placed, Draw(2) == 0 ? null : Enumerable.Range(Draw(6), 1 + Draw(8)).ToHashSet())),
                13 or 14 => game.Play(() => game.Pack.Drop(Filled(gearOnly: Draw(3) > 0), Draw(60))),
                _ => $"spent {supply.Id}: {game.Play(() => game.Pack.Spend(supply))}",
            };
            trace.Append(step).Append(": ").Append(did).Append(" -> ").Append(placed).Append(" | ").Append(game.Last).Append(" | ")
                .AppendJoin(' ', game.Pack.Held().Select(held => $"{held.Slot}={held.Count}{held.Item.Id}")).Append(" | ")
                .Append(Regex.Match(game.Pack.Readout(), @"equipped=\[[^\]]*\] carry=\S+ crafted=\S+ refused=\S+ leftBehind=\S+")).Append('\n');
            if (step % 100 == 99) { game.Play(() => { game.Pack.Restart(); return true; }); ClearStartingPack(game); }
        }

        if (Environment.GetEnvironmentVariable("HOLDINGS_TRACE_NEW") is string path) File.WriteAllText(path, trace.ToString());
        Check.Equal(Always, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(trace.ToString())))[..Always.Length], $"{Steps} grants, gifts, crafts, changes of gear, discards and uses");

        int Filled(bool gearOnly) => game.Pack.Held().Where(held => !gearOnly || held.Item.Gear is not null).ToArray() is { Length: > 0 } slots
            ? slots[Draw(slots.Length)].Slot : Draw(InventorySlots.Count);
    });

    Check.Section("discard and move refuse cleanly when a slot's item changed (#12779)", () =>
    {
        using TestGame game = new(Path.Combine(root, "slot-identity"), saves: false);
        ClearStartingPack(game);
        game.Play(() => game.Pack.Grant(ItemCatalog.Ration.Id, 5));   // slot 0
        game.Play(() => game.Pack.Grant(ItemCatalog.Bandage.Id, 2));  // slot 1
        game.Play(() => game.Pack.Move(0, 1, 0, ItemCatalog.Ration.Id)); // swap: slot 0 = bandage, slot 1 = ration

        // Stale discard naming ration at slot 0 must refuse and leave bandage untouched.
        long refusedBefore = game.Pack.Refused;
        string dropOutcome = game.Play(() => game.Pack.Drop(0, 5, ItemCatalog.Ration.Id));
        Check.Equal(InventoryModule.DiscardSlotChangedRefusal, dropOutcome, "stale drop returns clear refusal");
        Check.Equal(refusedBefore + 1, game.Pack.Refused, "stale drop increments Refused");
        Check.Equal(2, game.Pack.Count(ItemCatalog.Bandage), "bandage in slot 0 stays untouched");

        // Stale move naming ration at slot 0 -> slot 5 must refuse and leave both slots untouched.
        refusedBefore = game.Pack.Refused;
        string moveOutcome = game.Play(() => game.Pack.Move(0, 5, 0, ItemCatalog.Ration.Id));
        Check.Equal(InventoryModule.MoveSlotChangedRefusal, moveOutcome, "stale move returns clear refusal");
        Check.Equal(refusedBefore + 1, game.Pack.Refused, "stale move increments Refused");
        Check.That(game.Pack.Held().Any(s => s.Slot == 0 && s.Item == ItemCatalog.Bandage && s.Count == 2),
            "bandage remains in slot 0 after refused move");
        Check.That(!game.Pack.Held().Any(s => s.Slot == 5), "slot 5 remains empty after refused move");

        // Shrunk same-item stack discards only what remains in that slot.
        game.Play(() => game.Pack.Drop(1, 3, ItemCatalog.Ration.Id)); // 5 -> 2
        string shrunkOutcome = game.Play(() => game.Pack.Drop(1, 5, ItemCatalog.Ration.Id));
        Check.Equal("discarded 2 ration", shrunkOutcome, "shrunk stack discards remaining 2 rations cleanly");
        Check.Equal(0, game.Pack.Count(ItemCatalog.Ration), "slot 1 emptied after shrunk discard");
    });

    Check.Section("hunger and eaten rations agree after stopping at any single write (#12510)", () =>
    {
        const double HungrySatiety = 40d;
        double fedSatiety = SurvivalRules.Eat(SurvivalState.Fresh with { Satiety = HungrySatiety }, ItemCatalog.Ration.Value).Satiety;

        // 1. Eating a ration from the pack on foot, then saving: 0 writes = hungry + ration present, 1 write = fed + ration spent.
        foreach (int writes in new[] { 0, 1 })
        {
            string folder = Path.Combine(root, $"eat-pack-foot-{writes}");
            using (TestGame setup = new(folder))
            {
                setup.Play(() => setup.Pack.Grant(ItemCatalog.Ration.Id, 2));
                setup.Play(() => setup.Survival.Set(HungrySatiety, SurvivalRules.MaximumBreathSeconds));
                setup.SaveJourneyProvisions();
            }

            using (TestGame stopped = new(folder))
            {
                stopped.Play(() => stopped.Pack.Use(ItemCatalog.Ration.Id));
                stopped.WritesLeft = writes;
                bool finished = true;
                try { stopped.Play(() => stopped.Pack.SaveNow()); }
                catch (GameStopped) { finished = false; }
                Check.Equal(writes == 1, finished, $"on-foot pack eat saves in one write (writesLeft={writes})");
            }

            using TestGame after = new(folder);
            Check.Equal(writes == 0 ? 2 : 1, after.Pack.Count(ItemCatalog.Ration), $"on-foot eat, stopped after {writes} write(s): pack rations");
            Check.Equal(writes == 0 ? HungrySatiety : fedSatiety, after.Satiety, $"on-foot eat, stopped after {writes} write(s): satiety agrees with rations");
        }

        // 2. Eating a ration from pack or sled during travel/stop (SaveJourney): 0 writes = pre-meal, 1 write = post-meal.
        foreach (bool fromSled in new[] { false, true })
        {
            string source = fromSled ? "sled" : "pack";
            foreach (int writes in new[] { 0, 1 })
            {
                string folder = Path.Combine(root, $"eat-journey-{source}-{writes}");
                using (TestGame setup = new(folder))
                {
                    setup.Play(() => setup.Pack.Grant(ItemCatalog.Ration.Id, 2));
                    if (fromSled) setup.Transfer("stow", ItemCatalog.Ration);
                    setup.Play(() => setup.Survival.Set(HungrySatiety, SurvivalRules.MaximumBreathSeconds));
                    setup.SaveJourneyProvisions();
                }

                double expectedFed;
                using (TestGame stopped = new(folder))
                {
                    stopped.Play(() => { stopped.Survival.Journey(1d, stopped.Meal); return true; });
                    expectedFed = stopped.Satiety;
                    Check.That(expectedFed > HungrySatiety + 10d, $"journey meal from {source} fed the player ({HungrySatiety} -> {expectedFed})");
                    stopped.WritesLeft = writes;
                    bool finished = true;
                    try { stopped.SaveJourneyProvisions(); }
                    catch (GameStopped) { finished = false; }
                    Check.Equal(writes == 1, finished, $"journey {source} save finishes in one write (writesLeft={writes})");
                }

                using TestGame after = new(folder);
                int remaining = fromSled ? after.OnSled(ItemCatalog.Ration) : after.Pack.Count(ItemCatalog.Ration);
                Check.Equal(writes == 0 ? 2 : 1, remaining, $"journey {source}, stopped after {writes} write(s): ration count");
                Check.Equal(writes == 0 ? HungrySatiety : expectedFed, after.Satiety, $"journey {source}, stopped after {writes} write(s): satiety agrees with ration count");
            }
        }

        // 3. Resting/camping with a meal (writes clock first, then one atomic holdings+survival write): stopping after 0, 1, or 2 writes always agrees.
        foreach (int writes in new[] { 0, 1, 2 })
        {
            string folder = Path.Combine(root, $"eat-rest-{writes}");
            using (TestGame setup = new(folder))
            {
                setup.Play(() => setup.Pack.Grant(ItemCatalog.Ration.Id, 2));
                setup.Transfer("stow", ItemCatalog.Ration);
                setup.Play(() => setup.Survival.Set(HungrySatiety, SurvivalRules.MaximumBreathSeconds));
                setup.SaveJourneyProvisions();
            }

            double expectedFed = HungrySatiety;
            using (TestGame stopped = new(folder))
            {
                stopped.WritesLeft = writes;
                bool finished = true;
                try
                {
                    stopped.Play(() => stopped.Survival.RestFor(60d, stopped.Meal));
                    expectedFed = stopped.Satiety;
                    stopped.SaveJourneyProvisions();
                }
                catch (GameStopped) { finished = false; }
                Check.Equal(writes == 2, finished, $"camp rest (clock + atomic provisions) finishes in two writes total (writesLeft={writes})");
            }

            using TestGame after = new(folder);
            bool savedMeal = writes == 2;
            Check.Equal(savedMeal ? 1 : 2, after.OnSled(ItemCatalog.Ration), $"camp rest, stopped after {writes} write(s): sled rations");
            if (savedMeal)
                Check.Equal(expectedFed, after.Satiety, $"camp rest, stopped after {writes} write(s): post-rest satiety saved with eaten ration");
            else
                Check.Equal(HungrySatiety, after.Satiety, $"camp rest, stopped after {writes} write(s): pre-rest satiety kept with uneaten ration");
        }

        // 4. Shutdown in reverse module order (InventoryModule.Dispose before SurvivalModule.Dispose): 1 atomic write total, never loses ration or meal.
        foreach (int writes in new[] { 0, 1 })
        {
            string folder = Path.Combine(root, $"eat-dispose-{writes}");
            using (TestGame setup = new(folder))
            {
                setup.Play(() => setup.Pack.Grant(ItemCatalog.Ration.Id, 2));
                setup.Play(() => setup.Survival.Set(HungrySatiety, SurvivalRules.MaximumBreathSeconds));
                setup.SaveJourneyProvisions();
            }

            int writesBeforeDispose = 0;
            int writesAfterDispose = 0;
            using (TestGame stopped = new(folder))
            {
                stopped.Play(() => stopped.Pack.Use(ItemCatalog.Ration.Id));
                writesBeforeDispose = stopped.WritesCompleted;
                stopped.WritesLeft = writes;
                bool finished = true;
                try { stopped.DisposeReverseOrder(); }
                catch (GameStopped) { finished = false; }
                writesAfterDispose = stopped.WritesCompleted;
                Check.Equal(writes == 1, finished, $"reverse Dispose finishes in one atomic write (writesLeft={writes})");
                if (writes == 1)
                    Check.Equal(1, writesAfterDispose - writesBeforeDispose, "InventoryModule.Dispose + SurvivalModule.Dispose perform exactly one combined write");
            }

            using TestGame after = new(folder);
            Check.Equal(writes == 0 ? 2 : 1, after.Pack.Count(ItemCatalog.Ration), $"reverse Dispose, stopped after {writes} write(s): pack rations");
            Check.Equal(writes == 0 ? HungrySatiety : fedSatiety, after.Satiety, $"reverse Dispose, stopped after {writes} write(s): satiety agrees with rations");
        }
        // 5. Managed title-to-quit path (#12510 R12510-1): eating on safe ground within LeastApartSeconds,
        // returning to title, and quitting persists pack and satiety together even though managed modules skip Dispose writes.
        {
            string folder = Path.Combine(root, "eat-title-to-quit");
            using (TestGame setup = new(folder))
            {
                setup.Play(() => setup.Pack.Grant(ItemCatalog.Ration.Id, 2));
                setup.Play(() => setup.Survival.Set(HungrySatiety, SurvivalRules.MaximumBreathSeconds));
                setup.SaveJourneyProvisions();
            }

            using (TestGame session = new(folder))
            {
                session.Pack.AutosaveManaged = true;
                session.Survival.AutosaveManaged = true;
                ExpeditionAutosave scheduler = new(
                    isDiagnosticSuppressed: () => false,
                    writeAll: () => session.Holdings.SaveIfUnsaved());
                session.Pack.OnProvisionsChanged = () => scheduler.Ask(ExpeditionAutosave.Provisions);

                // Establish a fresh save baseline, then eat within LeastApartSeconds (3s < 15s) on safe ground.
                scheduler.NoteSaved();
                scheduler.Passed(3d);
                session.Play(() => session.Pack.Use(ItemCatalog.Ration.Id));
                Check.That(session.Holdings.GoodsUnsaved && session.Holdings.Unsaved,
                    "eating marks holdings goods and survival unsaved immediately");
                scheduler.Ask(ExpeditionAutosave.Provisions);
                Check.That(scheduler.IsDue && !scheduler.Poll(), "Poll waits while inside LeastApartSeconds spacing");

                // Return to title flushes immediately (evenSoSoon: true), then managed module Dispose skips duplicate writes.
                int writesBeforeTitle = session.WritesCompleted;
                bool flushedOnTitle = session.Play(() => scheduler.SaveNow(ExpeditionAutosave.Title, evenSoSoon: true));
                Check.That(flushedOnTitle && session.WritesCompleted == writesBeforeTitle + 1,
                    "ReturnToTitle flushes pending pack+satiety in one atomic write (R12510-1)");
                Check.That(!scheduler.IsDue && !session.Holdings.Unsaved, "title flush clears pending state");

                // Subsequent teardown on title skips redundant writes while managed modules also skip Dispose writes.
                bool onTitle = true;
                if (!onTitle || scheduler.IsDue || session.Holdings.Unsaved)
                    session.Play(() => scheduler.SaveNow(ExpeditionAutosave.Quitting, evenSoSoon: true));
                session.DisposeReverseOrder();
                Check.Equal(writesBeforeTitle + 1, session.WritesCompleted, "managed Dispose on title emits zero extra writes once flushed");
            }

            using TestGame reloaded = new(folder);
            Check.Equal(1, reloaded.Pack.Count(ItemCatalog.Ration), "title-to-quit reload keeps eaten ration deducted (R12510-1)");
            Check.Equal(fedSatiety, reloaded.Satiety, "title-to-quit reload keeps fed satiety matching ration count (R12510-1)");
        }

        // 5b. Fallback on title teardown (#12510 R12510-1): even if a ration was eaten while paused (never reaching Update)
        // and still pending on title, Dispose flushes it cleanly when holdings.Unsaved or autosave.IsDue is true.
        {
            string folder = Path.Combine(root, "eat-pending-on-title-quit");
            using (TestGame setup = new(folder))
            {
                setup.Play(() => setup.Pack.Grant(ItemCatalog.Ration.Id, 2));
                setup.Play(() => setup.Survival.Set(HungrySatiety, SurvivalRules.MaximumBreathSeconds));
                setup.SaveJourneyProvisions();
            }

            using (TestGame session = new(folder))
            {
                session.Pack.AutosaveManaged = true;
                session.Survival.AutosaveManaged = true;
                ExpeditionAutosave scheduler = new(
                    isDiagnosticSuppressed: () => false,
                    writeAll: () => session.Holdings.SaveIfUnsaved());

                scheduler.NoteSaved();
                scheduler.Passed(2d);
                session.Play(() => session.Pack.Use(ItemCatalog.Ration.Id));
                Check.That(session.Holdings.Unsaved, "change remains pending before teardown even without Update");

                bool onTitle = true;
                if (!onTitle || scheduler.IsDue || session.Holdings.Unsaved)
                    Check.That(session.Play(() => scheduler.SaveNow(ExpeditionAutosave.Quitting, evenSoSoon: true)),
                        "teardown flushes pending session even while on title (R12510-1)");
                session.DisposeReverseOrder();
            }

            using TestGame reloaded = new(folder);
            Check.Equal(1, reloaded.Pack.Count(ItemCatalog.Ration), "pending title-teardown reload keeps eaten ration deducted");
            Check.Equal(fedSatiety, reloaded.Satiety, "pending title-teardown reload keeps fed satiety");
        }
    });

    Check.Section("ExpeditionAutosave waits for good moments, respects diagnostic suppression and meddling, and reports failure once (docs/saving.md)", () =>
    {
        bool suppressed = false;
        bool falling = false;
        bool fighting = false;
        bool defeated = false;
        bool writeSucceeds = true;
        int writes = 0;
        List<string> notices = [];

        ExpeditionAutosave scheduler = new(
            isDiagnosticSuppressed: () => suppressed,
            writeAll: () =>
            {
                writes++;
                return writeSucceeds;
            },
            onFailureNotice: notices.Add,
            leastApartSeconds: 10d,
            periodicIntervalSeconds: 30d);
        scheduler.NotWhile(ExpeditionAutosave.BadFall, () => falling);
        scheduler.NotWhile(ExpeditionAutosave.BadFight, () => fighting);
        scheduler.NotWhile(ExpeditionAutosave.BadDefeated, () => defeated);

        // Waits for minimum spacing and bad moments, then combines multiple due reasons into one save.
        scheduler.Ask(ExpeditionAutosave.Provisions);
        scheduler.Ask(ExpeditionAutosave.Arriving);
        Check.That(scheduler.IsDue && !scheduler.Poll(), "waits until leastApartSeconds of play time have passed");
        scheduler.Passed(12d);
        falling = true;
        Check.Equal(ExpeditionAutosave.BadFall, scheduler.NotNow, "reports falling as bad moment");
        Check.That(!scheduler.Poll() && writes == 0, "does not save while falling");
        falling = false;
        fighting = true;
        Check.That(!scheduler.Poll() && writes == 0, "does not save during a fight");
        fighting = false;
        Check.That(scheduler.Poll() && writes == 1, "saves once when clear");
        Check.That(scheduler.LastReasons.SequenceEqual([ExpeditionAutosave.Provisions, ExpeditionAutosave.Arriving]),
            "combines multiple due reasons into one save in order");
        Check.That(!scheduler.IsDue, "clears due flag after successful write");

        // Periodic play-time autosave fires once interval passes.
        scheduler.Passed(30d);
        Check.That(scheduler.Poll() && writes == 2 && scheduler.LastReasons.SequenceEqual([ExpeditionAutosave.Playing]),
            "periodic play-time autosave triggers cleanly");

        // Immediate save on title/quit ignores leastApartSeconds unless defeated or bad moment.
        defeated = true;
        Check.That(!scheduler.SaveNow(ExpeditionAutosave.Quitting, evenSoSoon: true) && writes == 2,
            "never saves on quitting while defeated");
        defeated = false;
        Check.That(scheduler.SaveNow(ExpeditionAutosave.Title, evenSoSoon: true) && writes == 3,
            "saves immediately on returning to title at a good moment");
        Check.That(scheduler.SaveNow(ExpeditionAutosave.Quitting, evenSoSoon: true) && writes == 4,
            "saves immediately on quitting at a good moment");

        // Failure notifies once across consecutive failures and retries after spacing.
        writeSucceeds = false;
        scheduler.Passed(15d);
        scheduler.Ask(ExpeditionAutosave.Provisions);
        Check.That(!scheduler.Poll() && writes == 5 && notices.Count == 1 && scheduler.LastFailed && scheduler.IsDue,
            "first write failure notifies once and keeps reasons due");
        scheduler.Passed(15d);
        Check.That(!scheduler.Poll() && writes == 6 && notices.Count == 1,
            "repeated write failure does not spam notice");
        writeSucceeds = true;
        scheduler.Passed(15d);
        Check.That(scheduler.Poll() && writes == 7 && !scheduler.LastFailed && !scheduler.IsDue,
            "subsequent write succeeds cleanly once storage works again");

        // Diagnostic suppression (#11666) and developer Meddling both block automatic saves (consistent policy, R12510-2).
        suppressed = true;
        scheduler.Passed(40d);
        scheduler.Ask(ExpeditionAutosave.Provisions);
        Check.That(!scheduler.Poll() && !scheduler.SaveNow(ExpeditionAutosave.Quitting, evenSoSoon: true) && writes == 7,
            "diagnostic suppression (#11666) blocks automatic saves");
        suppressed = false;

        string firstMeddle = scheduler.MarkMeddled("debug.time");
        Check.That(firstMeddle.Length > 0 && scheduler.MarkMeddled("jump").Length == 0,
            "Meddling announces once on first meddle");
        scheduler.Passed(40d);
        scheduler.Ask(ExpeditionAutosave.Provisions);
        Check.That(!scheduler.Poll() && !scheduler.SaveNow(ExpeditionAutosave.Quitting, evenSoSoon: true) && writes == 7,
            "Meddling blocks automatic saves until restart/load");
    });
}
finally
{
    Directory.Delete(root, recursive: true);
}

return Check.Finish("Holdings");
