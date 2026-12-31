using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using CraftSurvive.Game.Modules.Building;
using CraftSurvive.Game.Modules.Combat;
using CraftSurvive.Game.Modules.Inventory;
using CraftSurvive.Game.Modules.Manipulation;
using CraftSurvive.Game.Modules.Player;
using CraftSurvive.Game.Modules.Quests;
using CraftSurvive.Game.Modules.Survival;
using CraftSurvive.Game.Modules.Things;
using CraftSurvive.Game.Modules.Towns;
using CraftSurvive.Game.Modules.Trading;
using CraftSurvive.Game.Modules.World;
using CraftSurvive.Game.Modules.WorldGen;
using CraftSurvive.Game.Tests;
using Rusty.Engine;
using Rusty.Engine.Debugging;
using RustyWorlds.Actors;
using RustyWorlds.Containers;
using RustyWorlds.Developing;
using RustyWorlds.Handling;
using RustyWorlds.Holding;
using RustyWorlds.Moving;
using RustyWorlds.Walking;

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

    Check.Section("RustyWorlds.Containers.Histories tracks named items unstacked across moves, sort, equip, sled, chests, deals, sleep, transform, retire, break, and saves (#13247)", () =>
    {
        string folder = Path.Combine(root, "histories-provenance");
        const string DispatchName = "Reckoning House sealed dispatch";
        const string HatName = "Surveyor's oilskin hat";
        const string TransformedName = "Stamped almanac case";
        const string RetiredChestItem = "Harbour brass lamp";
        const string BrokenChestItem = "Fragile quay tally";

        Settlement portSettlement = new("Port Lee", SettlementKind.Port, 0, 0, 0, SettlementReason.Mouth, 1)
        {
            Capital = true,
            Walked = true,
            Ground = TownGround.Stood(SettlementKind.Port, "town:Port Lee", 0, 0, 1, 0, 10d),
        };
        TownSite portSite = new(
            portSettlement,
            new TownPlan("test-port", 2, 2, [], BlockSide.South, 0, new Dictionary<(int, int, string), string>())
            {
                Kind = SettlementKind.Port,
                Wealth = Wealth.Rich,
                Fortune = Fortune.Thriving,
            },
            new TownFrame(0, 10, 0, 1, 0),
            "port",
            new Dictionary<string, string>
            {
                [TradeCatalog.GoodsService] = "The Net Loft",
            },
            []);

        double tradeHours = 8d;
        using (TestGame game = new(folder))
        {
            game.Play(() =>
            {
                WorldFrame frame = new();
                using SpatialSession spatial = game.RealEngine.Spatial.CreateSession(new SpatialSessionConfig(1.0, 16, VoxelSurfaceMode.GreedyCubes));
                WorldBarriers barriers = new(game.RealEngine.Spatial, () => spatial, () => spatial);
                using WorldThingsModule worldThings = new(game.RealEngine, game.Store, game.SaveId, game.Holdings, barriers, frame, (_, _) => 10d, () => false);
                using WanderingTradeModule trade = new(game.RealEngine, game.Store, game.SaveId, game.Holdings, () => tradeHours);
                worldThings.Start();
                trade.Start();

                Histories histories = game.Holdings.Histories;
                ActorId keeper = game.Holdings.Provenance.RegisterActor("town:Port Lee", "keeper:inn", "Margot Thibodeau");
                ActorId playerActor = game.Holdings.Provenance.PlayerActor;
                game.Holdings.Provenance.StepClock(360d);

                // 1. Named followed dispatch stays unstacked beside an ordinary MapCase across moves and SortPack.
                game.Pack.Grant(ItemCatalog.MapCase.Id, 1);
                Check.That(game.Holdings.AddFollowedItem(ItemCatalog.MapCase, DispatchName, new Cause("entrusted", keeper)),
                    "AddFollowedItem places followed dispatch in pack");
                IReadOnlyList<SlotContents> cases = [.. game.Holdings.Held().Where(s => s.Item == ItemCatalog.MapCase)];
                Check.Equal(2, cases.Count, "followed dispatch stays unstacked from ordinary MapCase");
                int dispatchSlot = cases.Single(s => game.Holdings.FollowedNameOfSlot(s.Slot) == DispatchName).Slot;
                int plainSlot = cases.Single(s => game.Holdings.FollowedNameOfSlot(s.Slot) is null).Slot;

                Check.Equal(null, histories.WhatIsWrongAfter(DispatchName, () =>
                {
                    int emptySlot = Enumerable.Range(0, InventorySlots.Count).First(i => !game.Holdings.Held().Any(s => s.Slot == i));
                    game.Pack.Move(dispatchSlot, emptySlot, 0);
                    dispatchSlot = emptySlot;
                }), "WhatIsWrongAfter clean after pack slot move");

                // Moving ordinary MapCase onto followed dispatch refuses merging (stays two unstacked slots).
                game.Pack.Move(plainSlot, dispatchSlot, 0);
                Check.Equal(2, game.Holdings.Held().Count(s => s.Item == ItemCatalog.MapCase),
                    "moving plain MapCase onto followed dispatch never merges them");

                Check.Equal(null, histories.WhatIsWrongAfter(DispatchName, () => game.Pack.SortPack()),
                    "WhatIsWrongAfter clean after SortPack (followed item stays unstacked)");
                dispatchSlot = game.Holdings.Held().Single(s => game.Holdings.FollowedNameOfSlot(s.Slot) == DispatchName).Slot;

                // 2. Sled stow & unstow preserve identity and history.
                Check.Equal(null, histories.WhatIsWrongAfter(DispatchName, () =>
                {
                    game.Pack.TransferSlotToSled(dispatchSlot, ItemCatalog.MapCase, 1, out int moved);
                    Check.Equal(1, moved, "stowed followed dispatch to sled");
                }), "WhatIsWrongAfter clean after stowing onto sled");
                Check.That(game.Holdings.CarriesFollowed(DispatchName, includeSled: true) && !game.Holdings.CarriesFollowed(DispatchName, includeSled: false),
                    "dispatch rests on sled, not pack");

                Check.Equal(null, histories.WhatIsWrongAfter(DispatchName, () =>
                {
                    int backSlot = Enumerable.Range(0, InventorySlots.Count).First(i => !game.Holdings.Held().Any(s => s.Slot == i));
                    game.Pack.TransferFromSledToSlot(ItemCatalog.MapCase, 1, backSlot, out int unstowed, preferredFollowedName: DispatchName);
                    Check.Equal(1, unstowed, "unstowed followed dispatch from sled");
                    dispatchSlot = backSlot;
                }), "WhatIsWrongAfter clean after unstowing from sled");
                Check.Equal(DispatchName, game.Holdings.FollowedNameOfSlot(dispatchSlot), "dispatch kept its name back in pack");

                // 3. Ground bag drop & pickup preserve identity and history.
                string bagId = string.Empty;
                Check.Equal(null, histories.WhatIsWrongAfter(DispatchName, () =>
                {
                    bagId = worldThings.DropFromPackSlot(new Vector3(4f, 10f, 4f), 0f, -Vector3.UnitZ, dispatchSlot, ItemCatalog.MapCase, 1);
                    Check.That(!string.IsNullOrEmpty(bagId), "DropFromPackSlot created a ground bag");
                }), "WhatIsWrongAfter clean after dropping followed dispatch into ground bag");

                Check.Equal(null, histories.WhatIsWrongAfter(DispatchName, () =>
                {
                    (int taken, _) = worldThings.TransferFromContainer(bagId, ItemCatalog.MapCase, 1, preferredFollowedName: DispatchName);
                    Check.Equal(1, taken, "picked followed dispatch back up from ground bag");
                }), "WhatIsWrongAfter clean after picking dispatch back from ground bag");
                dispatchSlot = game.Holdings.Held().Single(s => game.Holdings.FollowedNameOfSlot(s.Slot) == DispatchName).Slot;

                // 4. Sleep/rest keeps followed item history intact.
                Check.Equal(null, histories.WhatIsWrongAfter(DispatchName, () =>
                {
                    game.Holdings.Provenance.StepClock(360d + 800d);
                    game.Survival.RestFor(60d, s => s);
                }), "WhatIsWrongAfter clean across sleep/rest");

                // 5. Placed chest stash, container retirement (Retire), and container break (BrokenToPieces).
                BlockEntityIndex blockEntities = new();
                BuildPieceSet pieces = new();
                blockEntities.Place(BlockEntityKind.Container, new CraftSurvive.Game.Modules.Terrain.VoxelAddress(6, 10, 6), 0);
                worldThings.SyncBuiltStructures(pieces, blockEntities);
                string chestId = WorldThingsModule.PlacedContainerId(new CraftSurvive.Game.Modules.Terrain.VoxelAddress(6, 10, 6));

                Check.Equal(null, histories.WhatIsWrongAfter(DispatchName, () =>
                {
                    (int put, _) = worldThings.TransferToContainer(chestId, dispatchSlot, ItemCatalog.MapCase, 1);
                    Check.Equal(1, put, "stashed followed dispatch into placed chest");
                }), "WhatIsWrongAfter clean after stashing in placed chest");
                Check.Equal(null, histories.WhatIsWrongAfter(DispatchName, () =>
                {
                    (int back, _) = worldThings.TransferFromContainer(chestId, ItemCatalog.MapCase, 1, preferredFollowedName: DispatchName);
                    Check.Equal(1, back, "took followed dispatch back out of placed chest");
                }), "WhatIsWrongAfter clean after taking from placed chest");
                dispatchSlot = game.Holdings.Held().Single(s => game.Holdings.FollowedNameOfSlot(s.Slot) == DispatchName).Slot;

                // Retiring a container with ItemContainers.Retire does NOT end its items' histories.
                Check.That(game.Holdings.AddFollowedItem(ItemCatalog.Torch, RetiredChestItem, new Cause("issued", keeper)),
                    "followed harbour lamp added");
                int lampSlot = game.Holdings.Held().Single(s => game.Holdings.FollowedNameOfSlot(s.Slot) == RetiredChestItem).Slot;
                Container tempShelf = new(new Rusty.Engine.Entities.EntityId(0xE_5555UL));
                game.Holdings.Provenance.RegisterContainer("temp-retire-box", tempShelf, "packing crate", new Spot(HoldingsProvenance.OverworldPlace, Vector3.Zero), FollowedBindingLocation.WorldContainer);
                using (ContainerEdit moveLamp = game.Holdings.Containers.Edit(new Cause(Became.PutIn, playerActor)))
                {
                    Check.Equal(1UL, moveLamp.MoveStack(game.Holdings.Pack, tempShelf, InventorySlots.Stack(lampSlot), 1UL, WhenFull.RefuseAll).Moved,
                        "moved lamp into temporary crate");
                    Check.That(moveLamp.Publish(), "published move into temporary crate");
                }
                game.Holdings.Provenance.RetireContainer("temp-retire-box", tempShelf);
                Check.That(histories.Of(RetiredChestItem) is { IsOver: false },
                    "RetireContainer puts a container away without ending followed item histories");

                // Breaking a chest ends items inside with Became.BrokenToPieces (NOT Became.Lost!).
                Check.That(game.Holdings.AddFollowedItem(ItemCatalog.MapCase, BrokenChestItem, new Cause("issued", keeper)),
                    "followed fragile tally added");
                int brokenSlot = game.Holdings.Held().Single(s => game.Holdings.FollowedNameOfSlot(s.Slot) == BrokenChestItem).Slot;
                Check.Equal(1, worldThings.TransferToContainer(chestId, brokenSlot, ItemCatalog.MapCase, 1).Moved, "fragile tally placed in chest");
                Check.Equal(null, histories.WhatIsWrongAfter(BrokenChestItem, () =>
                {
                    Check.That(worldThings.BreakContainer(chestId, new Cause(Became.BrokenToPieces, playerActor)),
                        "BreakContainer removes chest with BrokenToPieces cause");
                }, ends: Became.BrokenToPieces), "WhatIsWrongAfter confirms breaking chest ends item as BrokenToPieces");

                // 6. Equipping followed wearable -> WornContainer keeps provenance.
                Check.That(game.Holdings.AddFollowedItem(ItemCatalog.Hat, HatName, new Cause("issued", keeper)),
                    "followed hat added");
                int hatSlot = game.Holdings.Held().Single(s => game.Holdings.FollowedNameOfSlot(s.Slot) == HatName).Slot;
                Check.Equal(null, histories.WhatIsWrongAfter(HatName, () =>
                {
                    game.Pack.Equip(hatSlot, EquipmentSlot.Head);
                }), "WhatIsWrongAfter clean after equipping followed hat");
                Check.Equal(HatName, game.Holdings.FollowedNameOfWorn(EquipmentSlot.Head), "worn Head slot carries followed hat name");

                // 7. ContainerEdit.Becomes transforms followed item into a unique item with unbroken history.
                Check.That(game.Holdings.AddFollowedItem(ItemCatalog.MapCase, TransformedName, new Cause("issued", keeper)),
                    "followed transformable case added");
                Check.Equal(null, histories.WhatIsWrongAfter(TransformedName, () =>
                {
                    Check.That(game.Holdings.TransformFollowedItem(TransformedName, ItemCatalog.MapCase, new Cause(Became.MadeInto, playerActor)),
                        "TransformFollowedItem converts followed stack into unique item via ContainerEdit.Becomes");
                }), "WhatIsWrongAfter clean after ContainerEdit.Becomes transformation");
                Check.That(game.Holdings.UniqueHeld().Any(u => histories.NameOf(u.Entity) == TransformedName),
                    "transformed item sits as a named Unique item in pack");

                // 8. Selling followed dispatch to a town shop counter -> stays alive on shop shelf across save/reload!
                trade.SetPurseCoins(crowns: 2UL, silvers: 0UL, coppers: 0UL);
                Check.Equal(null, histories.WhatIsWrongAfter(DispatchName, () =>
                {
                    TradeOutcome sold = trade.Sell(portSite, TradeCatalog.GoodsService, ItemCatalog.MapCase, 1, sourcePackSlot: dispatchSlot);
                    Check.That(sold.Succeeded, $"sold followed dispatch to shop counter ({sold.Message})");
                }), "WhatIsWrongAfter clean after selling followed dispatch to shop counter");

                Check.That(game.Holdings.SaveIfUnsaved() && trade.SaveIfUnsaved(),
                    "saved holdings, item histories, and shop state");
                return true;
            });
        }

        // Reload in a brand-new TestGame WITHOUT opening the shop first: sleeping shop shelf must NOT flag Lost!
        using (TestGame reloaded = new(folder))
        {
            reloaded.Play(() =>
            {
                using WanderingTradeModule reloadedTrade = new(reloaded.RealEngine, reloaded.Store, reloaded.SaveId, reloaded.Holdings, () => tradeHours);
                reloadedTrade.Start();

                Histories histories = reloaded.Holdings.Histories;
                histories.Look();

                Check.That(histories.Of(DispatchName) is { IsOver: false } d && d.Last.What != Became.Lost,
                    $"dispatch resting on unopened sleeping shop shelf is NOT Lost after reload (last={histories.Of(DispatchName)?.Last.What})");
                Check.Equal(HatName, reloaded.Holdings.FollowedNameOfWorn(EquipmentSlot.Head),
                    "worn followed hat survived save/reload");
                Check.That(reloaded.Holdings.UniqueHeld().Any(u => histories.NameOf(u.Entity) == TransformedName),
                    "ContainerEdit.Becomes unique item survived save/reload");

                // Unequip followed hat after reload -> returns to pack with identity intact!
                Check.Equal(null, histories.WhatIsWrongAfter(HatName, () =>
                {
                    reloaded.Pack.Unequip(EquipmentSlot.Head, -1, out int slot);
                    Check.That(slot >= 0 && reloaded.Holdings.FollowedNameOfSlot(slot) == HatName,
                        "unequipped hat carries followed name back into pack slot after reload");
                }), "WhatIsWrongAfter clean after post-reload unequip");

                // Now open shop counter and buy the followed dispatch back!
                Check.Equal(null, histories.WhatIsWrongAfter(DispatchName, () =>
                {
                    TradeOutcome bought = reloadedTrade.Buy(portSite, TradeCatalog.GoodsService, ItemCatalog.MapCase, 1, preferredFollowedName: DispatchName);
                    Check.That(bought.Succeeded, $"bought followed dispatch back from shop after reload ({bought.Message})");
                }), "WhatIsWrongAfter clean after buying followed dispatch back from shop");
                Check.That(reloaded.Holdings.CarriesFollowed(DispatchName, includeSled: false),
                    "player carries followed dispatch again after buying back");

                // Deliver (consume) dispatch with explicit Cause("delivered", playerActor) and check HistoryDebugModule!
                Check.Equal(null, histories.WhatIsWrongAfter(DispatchName, () =>
                {
                    Check.That(reloaded.Holdings.ConsumeFollowedItem(DispatchName, new Cause("delivered", reloaded.Holdings.Provenance.PlayerActor)),
                        "ConsumeFollowedItem ends followed dispatch with explicit delivered cause");
                }, ends: "delivered"), "WhatIsWrongAfter confirms explicit delivered end");

                HistoryDebugModule historyDebug = new(() => histories, QuestsModule.FormatWorldTime);
                DebugCommandResult listed = historyDebug.List();
                DebugCommandResult trace = historyDebug.Of(DispatchName);
                DebugCommandResult last = historyDebug.Last(DispatchName);
                Check.That(listed.Succeeded && listed.Message.Contains(DispatchName, StringComparison.Ordinal),
                    $"history.list includes dispatch ({listed.Message})");
                Check.That(trace.Succeeded
                    && trace.Message.Contains("entrusted", StringComparison.Ordinal)
                    && trace.Message.Contains("sold", StringComparison.Ordinal)
                    && trace.Message.Contains("bought", StringComparison.Ordinal)
                    && trace.Message.Contains("END delivered", StringComparison.Ordinal),
                    $"history.of reports full unbroken provenance across deal and reload ({trace.Message})");
                Check.That(last.Succeeded && last.Message.Contains("END delivered", StringComparison.Ordinal),
                    $"history.last reports delivered end ({last.Message})");
                return true;
            });
        }
    });

    Check.Section("TransformFollowedItem preserves pack, sled, and worn slots without duplication or invalid bindings across save/reload (#13247 R13247-1)", () =>
    {
        const string PackTransformed = "Stamped pack map case";
        const string SledTransformed = "Stamped sled map case";
        const string WornTransformed = "Stamped off-hand map case";
        const string SoloSledTransformed = "Solo sled sealed case";

        // 1. Pack, Sled (with an ordinary sibling MapCase), and Worn (OffHand) transformations all survive multiple save/reloads cleanly.
        string folder = Path.Combine(root, "transform-all-locations");
        using (TestGame game = new(folder))
        {
            game.Play(() =>
            {
                Histories histories = game.Holdings.Histories;
                ActorId playerActor = game.Holdings.Provenance.PlayerActor;

                // Pack: 1 ordinary MapCase + 1 followed MapCase transformed into unique.
                game.Pack.Grant(ItemCatalog.MapCase.Id, 1);
                Check.That(game.Holdings.AddFollowedItem(ItemCatalog.MapCase, PackTransformed, new Cause("issued", playerActor)),
                    "added pack followed MapCase");
                Check.Equal(null, histories.WhatIsWrongAfter(PackTransformed, () =>
                {
                    Check.That(game.Holdings.TransformFollowedItem(PackTransformed, ItemCatalog.MapCase, new Cause(Became.MadeInto, playerActor)),
                        "transformed pack followed MapCase");
                }), "WhatIsWrongAfter clean on pack transformation");

                // Sled: 1 ordinary MapCase + 1 followed MapCase stowed on sled, then transformed into unique on sled.
                game.Pack.Grant(ItemCatalog.MapCase.Id, 1);
                int ordinaryForSled = game.Holdings.Held().First(s => s.Item == ItemCatalog.MapCase && game.Holdings.FollowedNameOfSlot(s.Slot) is null).Slot;
                game.Pack.TransferSlotToSled(ordinaryForSled, ItemCatalog.MapCase, 1, out int movedOrd);
                Check.Equal(1, movedOrd, "stowed ordinary MapCase onto sled");
                Check.That(game.Holdings.AddFollowedItem(ItemCatalog.MapCase, SledTransformed, new Cause("issued", playerActor)),
                    "added sled followed MapCase");
                int sledFollowSlot = game.Holdings.Held().Single(s => game.Holdings.FollowedNameOfSlot(s.Slot) == SledTransformed).Slot;
                game.Pack.TransferSlotToSled(sledFollowSlot, ItemCatalog.MapCase, 1, out int movedFol);
                Check.Equal(1, movedFol, "stowed followed MapCase onto sled");
                Check.Equal(null, histories.WhatIsWrongAfter(SledTransformed, () =>
                {
                    Check.That(game.Holdings.TransformFollowedItem(SledTransformed, ItemCatalog.MapCase, new Cause(Became.MadeInto, playerActor)),
                        "transformed followed MapCase on sled");
                }), "WhatIsWrongAfter clean on sled transformation");
                Check.Equal(2, game.OnSled(ItemCatalog.MapCase), "sled holds 1 ordinary + 1 transformed unique before save");

                // Worn: equip followed MapCase into OffHand, then transform while equipped.
                Check.That(game.Holdings.AddFollowedItem(ItemCatalog.MapCase, WornTransformed, new Cause("issued", playerActor)),
                    "added wearable followed MapCase");
                int wornFollowSlot = game.Holdings.Held().Single(s => game.Holdings.FollowedNameOfSlot(s.Slot) == WornTransformed).Slot;
                game.Pack.Equip(wornFollowSlot, EquipmentSlot.OffHand);
                Check.Equal(WornTransformed, game.Holdings.FollowedNameOfWorn(EquipmentSlot.OffHand), "OffHand holds followed MapCase before transform");
                Check.Equal(null, histories.WhatIsWrongAfter(WornTransformed, () =>
                {
                    Check.That(game.Holdings.TransformFollowedItem(WornTransformed, ItemCatalog.MapCase, new Cause(Became.MadeInto, playerActor)),
                        "transformed worn followed MapCase while equipped in OffHand");
                }), "WhatIsWrongAfter clean on worn transformation");
                Check.Equal(WornTransformed, game.Holdings.FollowedNameOfWorn(EquipmentSlot.OffHand), "OffHand still reports transformed worn name");
                Check.Equal((int)EquipmentSlot.OffHand, game.Holdings.WornSlotOf(game.Holdings.UniqueWorn().Single().Entity),
                    "WornSlotOf resolves transformed OffHand unique entity to EquipmentSlot.OffHand");

                // Save MUST succeed without ItemHistoriesCodec rejecting worn slot -1!
                Check.That(game.Holdings.Save(), "Holdings.Save persists pack, sled, and worn unique bindings cleanly");
                return true;
            });
        }

        // Reload #1 and Save again to prove repeated round-trips never duplicate sled cargo or break worn bindings.
        for (int roundTrip = 1; roundTrip <= 2; roundTrip++)
        {
            using TestGame reloaded = new(folder);
            reloaded.Play(() =>
            {
                Histories histories = reloaded.Holdings.Histories;
                histories.Look();

                // Pack check: 1 ordinary stack + 1 unique transformed MapCase.
                Check.Equal(1, reloaded.Holdings.Held().Count(s => s.Item == ItemCatalog.MapCase),
                    $"round {roundTrip}: pack keeps exactly 1 ordinary MapCase stack");
                Check.Equal(1, reloaded.Holdings.UniqueHeld().Count(u => histories.NameOf(u.Entity) == PackTransformed),
                    $"round {roundTrip}: pack keeps exactly 1 unique '{PackTransformed}'");
                Check.That(histories.Of(PackTransformed) is { IsOver: false } p && p.Last.What != Became.Lost,
                    $"round {roundTrip}: pack transformed history unbroken");

                // Sled check: total OnSled == 2 (1 ordinary stack + 1 unique transformed), NEVER duplicated!
                Check.Equal(2, reloaded.OnSled(ItemCatalog.MapCase),
                    $"round {roundTrip}: sled total MapCase count stays 2 (no duplication)");
                Check.Equal(2, reloaded.SledLoad,
                    $"round {roundTrip}: SledLoad stays 2 (no duplication)");
                int sledStackCount = reloaded.Holdings.Store.View(reloaded.Holdings.Sled.Owner).Stacks
                    .Where(s => s.Definition == ItemCatalog.MapCase.DefinitionId)
                    .Sum(s => (int)s.Quantity);
                Check.Equal(1, sledStackCount,
                    $"round {roundTrip}: sled has exactly 1 ordinary MapCase stack (not 2)");
                Check.Equal(1, reloaded.Holdings.UniqueSled().Count(u => histories.NameOf(u.Entity) == SledTransformed),
                    $"round {roundTrip}: sled has exactly 1 unique '{SledTransformed}'");
                Check.That(histories.Of(SledTransformed) is { IsOver: false } s && s.Last.What != Became.Lost,
                    $"round {roundTrip}: sled transformed history unbroken");

                // Worn check: OffHand holds ONLY the unique item (no duplicate worn stack!), valid slot preserved.
                Check.That(reloaded.Holdings.Worn.TryGetValue(EquipmentSlot.OffHand, out CatalogItem? offHand) && offHand == ItemCatalog.MapCase,
                    $"round {roundTrip}: OffHand remains equipped with MapCase");
                Check.Equal(WornTransformed, reloaded.Holdings.FollowedNameOfWorn(EquipmentSlot.OffHand),
                    $"round {roundTrip}: FollowedNameOfWorn(OffHand) restores '{WornTransformed}'");
                Check.That(!reloaded.Holdings.Store.View(reloaded.Holdings.WornContainer.Owner).Stacks.Any(st => st.Id == Holdings.WornStack(EquipmentSlot.OffHand)),
                    $"round {roundTrip}: WornContainer has no duplicate fungible stack for OffHand");
                Check.Equal(1, reloaded.Holdings.UniqueWorn().Count(u => histories.NameOf(u.Entity) == WornTransformed),
                    $"round {roundTrip}: WornContainer has exactly 1 unique '{WornTransformed}'");
                Check.Equal((int)EquipmentSlot.OffHand, reloaded.Holdings.WornSlotOf(reloaded.Holdings.UniqueWorn().Single().Entity),
                    $"round {roundTrip}: restored worn unique keeps EquipmentSlot.OffHand binding");
                Check.That(histories.Of(WornTransformed) is { IsOver: false } w && w.Last.What != Became.Lost,
                    $"round {roundTrip}: worn transformed history unbroken");

                if (roundTrip == 1)
                {
                    Check.That(reloaded.Holdings.Save() && reloaded.Holdings.SaveHistoriesNow(),
                        "round 1 re-save succeeds with valid worn slot and reconciled totals");
                }
                else
                {
                    // Unequipping transformed worn item after reload moves the unique cleanly back to Pack!
                    Check.Equal(null, histories.WhatIsWrongAfter(WornTransformed, () =>
                    {
                        reloaded.Pack.Unequip(EquipmentSlot.OffHand, -1, out _);
                    }), "unequipping restored transformed worn MapCase keeps provenance clean");
                    Check.That(!reloaded.Holdings.Worn.ContainsKey(EquipmentSlot.OffHand), "OffHand cleared after unequip");
                    Check.Equal(0, reloaded.Holdings.UniqueWorn().Count, "WornContainer unique cleared after unequip");
                    Check.That(reloaded.Holdings.UniqueHeld().Any(u => histories.NameOf(u.Entity) == WornTransformed),
                        "unequipped transformed MapCase now sits as unique in pack");
                }

                return true;
            });
        }

        // 2. Solo transformed item on sled (no ordinary copy at all): must reload as count=1 with zero fungible stacks!
        string soloFolder = Path.Combine(root, "transform-solo-sled");
        using (TestGame solo = new(soloFolder))
        {
            solo.Play(() =>
            {
                ActorId playerActor = solo.Holdings.Provenance.PlayerActor;
                Check.That(solo.Holdings.AddFollowedItem(ItemCatalog.MapCase, SoloSledTransformed, new Cause("issued", playerActor)),
                    "added solo sled followed MapCase");
                int slot = solo.Holdings.Held().Single(s => solo.Holdings.FollowedNameOfSlot(s.Slot) == SoloSledTransformed).Slot;
                solo.Pack.TransferSlotToSled(slot, ItemCatalog.MapCase, 1, out int moved);
                Check.Equal(1, moved, "stowed solo followed MapCase onto sled");
                Check.That(solo.Holdings.TransformFollowedItem(SoloSledTransformed, ItemCatalog.MapCase, new Cause(Became.MadeInto, playerActor)),
                    "transformed solo sled MapCase");
                Check.That(solo.Holdings.Save(), "saved solo sled transformed item");
                return true;
            });
        }

        using (TestGame soloReloaded = new(soloFolder))
        {
            soloReloaded.Play(() =>
            {
                soloReloaded.Holdings.Histories.Look();
                Check.Equal(1, soloReloaded.OnSled(ItemCatalog.MapCase), "solo transformed sled item reloads with count=1 (not 2)");
                Check.Equal(0, soloReloaded.Holdings.Store.View(soloReloaded.Holdings.Sled.Owner).Stacks.Count,
                    "solo transformed sled item creates zero phantom ordinary stacks");
                Check.Equal(1, soloReloaded.Holdings.UniqueSled().Count, "solo transformed sled item restores as 1 unique item");
                Check.Equal(SoloSledTransformed, soloReloaded.Holdings.Histories.NameOf(soloReloaded.Holdings.UniqueSled()[0].Entity),
                    "solo transformed sled item preserves its exact provenance name");
                return true;
            });
        }
    });

    Check.Section("BodyMotion + HeldHands ActionCalm: supporting rifle grip follows right hand while off-hand lantern moves independently (#13264)", () =>
    {
        const float Step = 1f / 60f;
        WanderingFighting fighting = new();
        BodyMotion motion = new(amounts: MotionAmounts.Gentle);
        MoveStep walkStep = new()
        {
            Grounded = true,
            Travelled = PlayerConstants.GroundSpeed * Step,
            Speed = PlayerConstants.GroundSpeed,
            Body = new BodySize(PlayerConstants.CapsuleRadius, PlayerConstants.StandingHeight),
        };

        // 1. Two-handed rifle (Support == OnItem) keeps LeftHand == RightHand via ActionCalm.From!
        fighting.EquipRightImmediate(WeaponCatalog.MilitaryRifleId);
        fighting.EquipOffHandImmediate(null);
        ActionCalm rifleCalm = ActionCalm.From(fighting.Hands, fighting.PlayerDoing, aiming: 0f, usingThing: false, crouched: false);
        Check.That(rifleCalm.SupportOnItem, "ActionCalm.From detects rifle Support == OnItem");
        for (int i = 0; i < 20; i++)
            motion.Step(in walkStep, PlayerConstants.GroundSpeed, PlayerConstants.SprintSpeed, Step, in rifleCalm);
        Check.That(motion.RightHand != HandOffset.None && motion.LeftHand == motion.RightHand,
            "supporting rifle left hand follows right hand motion identically");

        // 2. Single-hand blade + off-hand lantern moves LeftHand independently (and Left cues leave RightHand untouched).
        motion.Cut();
        motion.Amounts = MotionAmounts.Gentle with { IdleBreath = 0f };
        fighting.EquipRightImmediate(WeaponCatalog.BladeId);
        fighting.EquipOffHandImmediate("lantern");
        ActionCalm lanternCalm = ActionCalm.From(fighting.Hands, fighting.PlayerDoing, aiming: 0f, usingThing: false, crouched: false);
        Check.That(!lanternCalm.SupportOnItem, "blade + off-hand lantern has independent left hand");
        motion.Trigger(new BlowCue(BlowOutcome.Fired, Hands.Left, -Vector3.UnitZ, Weight: 1f));
        MoveStep standStill = new() { Grounded = true, Travelled = 0f, Speed = 0f, Body = walkStep.Body };
        motion.Step(in standStill, PlayerConstants.GroundSpeed, PlayerConstants.SprintSpeed, Step, in lanternCalm);
        Check.That(motion.LeftHand != HandOffset.None && motion.RightHand == HandOffset.None,
            "independent off-hand cue moves LeftHand without touching RightHand");

        // 3. MotionAmounts.None produces exact HandOffset.None on both hands.
        motion.Amounts = MotionAmounts.None;
        Check.Equal(HandOffset.None, motion.RightHand, "MotionAmounts.None zeroes RightHand");
        Check.Equal(HandOffset.None, motion.LeftHand, "MotionAmounts.None zeroes LeftHand");
    });

    Check.Section("HoldingsProvenance delegates IOwnerRules.Say(Verb, ...) and IsOf to WanderingTradeModule (#13273)", () =>
    {
        string folder = Path.Combine(root, "provenance-owner-rules");
        using TestGame game = new(folder);
        game.Play(() =>
        {
            using WanderingTradeModule trade = new(game.RealEngine, game.Store, game.SaveId, game.Holdings, () => 12d);
            trade.Start();

            IOwnerRules provenanceRules = game.Holdings.Provenance;
            const string shopGroup = "town:Port Lee/provisioner";
            ActorId keeper = game.Holdings.Provenance.RegisterActor("town:Port Lee", "keeper:provisioner", "Caleb Mercer");
            trade.RegisterGroupMember(keeper, shopGroup);
            trade.RegisterGroupLabel(shopGroup, "Mercer's Goods");

            Check.That(provenanceRules.IsOf(keeper, shopGroup), "HoldingsProvenance delegates IsOf to bound WanderingTradeModule");
            Check.That(!provenanceRules.IsOf(game.Holdings.Provenance.PlayerActor, shopGroup), "player is not a member of shopGroup");

            Verb takeVerb = new("take", "Takes it.");
            Verb inspectVerb = new("inspect", "Looks inside.");
            string mindedTakeWords = provenanceRules.Say(takeVerb, "Take Ration", "Mercer's Goods", minded: true);
            Check.That(mindedTakeWords.StartsWith("Steal", StringComparison.Ordinal) && mindedTakeWords.Contains("Mercer's Goods", StringComparison.Ordinal),
                $"HoldingsProvenance delegates Say(Verb, ...) through Ownership.StealWords (got '{mindedTakeWords}')");
            string unmindedInspectWords = provenanceRules.Say(inspectVerb, "Look inside", "Mercer's Goods", minded: false);
            Check.That(!unmindedInspectWords.StartsWith("Steal", StringComparison.Ordinal),
                $"unminded inspect never turns into Steal (got '{unmindedInspectWords}')");
            return true;
        });
    });
}
finally
{
    Directory.Delete(root, recursive: true);
}

return Check.Finish("Holdings");
