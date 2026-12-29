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
        // #13109 (shared Rusty Worlds Fighting: MeleeCircle spacing, Pressure turn pacing, and HitSteps knockback).
        ("drift-runner", 4, "C072ACFFF2D1E1A3"),
        ("draft-hound", 3, "618ABF0B8272E911"),
        ("seep-rat", 5, "0E0FC419DB62EC36"),
        // #13182 (Rusty Worlds v0.1.105-dev #12954): closer stilt-pack attacker takes MeleeCircle slot from farther unarrived holder at step 839.
        ("stilt-pack", 4, "8DAACA50A3442877"),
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
