using System.Numerics;
using CraftSurvive.Game.Modules.Creatures;

namespace CraftSurvive.Game.Tests;

/// <summary>Run E: a pack hunts the player. One calls the others, they swing wide, take their places round the player, lose them and find them again.</summary>
internal static class PackRuns
{
    private const float ThereMetres = 4f;

    /// <summary>The kinds that hunt in packs, with what their run always came to.</summary>
    internal static readonly (string Kind, int Count, string Always)[] All =
    [
        // #12826 (Engine 0.1.0-dev.03ed50e07f3a / #12770 #12798): 3814C66FCE23D781 -> E4099AF3AA8DA713
        // (0.03 m doorway-approach step shift at step 1559 as pack pursues through the doorway).
        ("drift-runner", 4, "E4099AF3AA8DA713"),
        ("draft-hound", 3, "30BDE00398EFE561"),
        ("seep-rat", 5, "C2D95957DE4B6BF2"),
        ("stilt-pack", 4, "19E4976881A4D673"),
    ];

    internal static void Run(Grounds grounds, string kind, int count, string always)
    {
        using Arena arena = new(grounds, $"E-{kind}");
        arena.Jump(48, 90);
        arena.Place(kind, 48, 25, count);
        arena.Stand(1);
        arena.Note("the player comes until one stirs");
        arena.Walk(48, 57);
        string resting = arena.Nearest()?.Does ?? "";
        arena.Walk(48, 27, until: () => arena.Seen.Any(one => one.Does != resting));
        arena.Note("the player stands");
        double least = double.MaxValue;
        long began = arena.Step;
        Dictionary<int, long> there = [];
        arena.Stand(15, until: () =>
        {
            Vector2[] at = [.. arena.Seen.Select(one => new Vector2(one.At.X, one.At.Z))];
            for (int a = 0; a < at.Length; a++)
            for (int b = a + 1; b < at.Length; b++) least = Math.Min(least, Vector2.Distance(at[a], at[b]));
            foreach (CreatureModule.SeenCreature one in arena.Seen.Where(one => Vector2.Distance(new Vector2(one.At.X, one.At.Z), arena.PlayerAt) <= ThereMetres))
                there.TryAdd(one.Number, arena.Step - began);
            return false;
        });
        arena.Note($"least room between two {Recording.Metres(least)}; there after {string.Join(", ", there.Values.Order())} steps");
        arena.Note("the player runs for the doorway, and round the corner of the wall");
        arena.Walk(48, 57, run: true, seconds: 12);
        arena.Walk(48, 63, run: true, seconds: 6);
        arena.Walk(80, 64, run: true, seconds: 8);
        arena.Stand(8);
        arena.Note("the player is gone to the other end");
        arena.Jump(12, 6);
        arena.Stand(15);
        arena.Note("the player comes back and kills one");
        if (arena.Nearest() is { } near) arena.Jump(near.At.X, near.At.Z + (near.At.Z > 60 ? 6 : -6));
        int before = arena.Seen.Count;
        arena.Fight(20, until: () => arena.Seen.Count < before);
        arena.Stand(6);
        arena.End(always);
    }
}
