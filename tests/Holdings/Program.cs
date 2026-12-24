using System.Security.Cryptography;
using System.Text;
using CraftSurvive.Game.Modules.Inventory;
using CraftSurvive.Game.Tests;

// What the traveller owns, in the pack and on the sled (#12503): what is left of the goods when the game stops while they
// move between the two, and that moving them does and says what it always did. The game's own classes run here over the
// Engine's own store, with real saves in a temporary folder.

string root = Directory.CreateTempSubdirectory("craft-holdings-").FullName;
try
{
    Check.Section("today a stop between a transfer's two writes doubles or loses the goods", () =>
    {
        const int Rations = 10;
        // What is left of the ten in the pack and on the sled when the game stops after so many of a transfer's writes.
        // The pack and the sled are saved apart, so stopping between the two doubles what was stowed and loses what was taken.
        (string Op, int Writes, int Pack, int Sled)[] left =
        [
            ("stow", 0, 10, 0), ("stow", 1, 10, 10), ("stow", 2, 0, 10),
            ("take", 0, 0, 10), ("take", 1, 0, 0), ("take", 2, 10, 0),
        ];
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
                stopped.StopAfter(writes);
                try { stopped.Transfer(op, ItemCatalog.Ration); }
                catch (GameStopped) { }
            }

            using TestGame after = new(folder);
            Check.Equal((pack, sled), (after.Pack.Count(ItemCatalog.Ration), after.OnSled(ItemCatalog.Ration)),
                $"{op}, stopped after {writes} write(s): in the pack and on the sled");
        }
    });

    Check.Section("moving goods does and says what it always did", () =>
    {
        const int Steps = 600;
        // The run as it went when the pack and the sled each kept their own count, before Rusty Worlds' containers. Set
        // HOLDINGS_TRACE to a file's path to read a run step by step.
        const string Always = "D20EEBD14475F0A6";
        StringBuilder trace = new();
        using TestGame game = new(Path.Combine(root, "trace"), saves: false);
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
}
finally
{
    Directory.Delete(root, recursive: true);
}

return Check.Finish("Holdings");
