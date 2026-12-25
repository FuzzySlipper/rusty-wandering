using System.Numerics;
using CraftSurvive.Game.Modules.Creatures;
using CraftSurvive.Game.Modules.Wildlife;

namespace CraftSurvive.Game.Tests;

/// <summary>
/// A home of hunters above ground, met, left behind and met again (#12608): what was done to one is still so, a pack that found
/// room for only some of its own gets the rest, and one that dies lies where it fell.
/// </summary>
internal static class HomeRuns
{
    private const string Pack = "drift-runner";

    /// <summary>Homes near the start, inside the ground loaded round it, and a place too far off for any of them to follow.</summary>
    private static readonly Vector2 Home = new(24, 24), Beside = new(24, -24), Far = new(-110, -110);

    /// <summary>A creature is sent home when the player has been far from it for ten seconds.</summary>
    private const int LeftBehindSteps = 660;

    internal static void Run(Grounds grounds)
    {
        using Arena arena = new(grounds, "homes") { Tough = true };
        arena.Outside(Far, loaded: [Home, Beside, -Home, -Beside]);

        // One of a pack is hurt and gets away.
        HerdRecord den = new($"{Pack}@test#0", Pack, Home, 5);
        arena.Admit(den, alive: 5);
        Check.Equal(5, arena.OfHome(den).Count, $"the whole pack is about: {arena.Creatures.Readout()}");
        CreatureModule.SeenCreature hurt = arena.OfHome(den)[2];
        arena.Hurt(hurt, 4);
        int left = arena.OfHome(den)[2].Health;
        Check.That(left < hurt.Health && left > 0, "one of it is wounded");
        arena.Advance(LeftBehindSteps);
        Check.Equal(0, arena.Seen.Count, "the pack is left behind");
        arena.Admit(den, alive: 5);
        int[] again = [.. arena.OfHome(den).Select(one => one.Health)];
        Check.That(again.Length == 5 && again[2] == left && again.Count(health => health == hurt.Health) == 4, $"the one that got away is still wounded, and it alone: {string.Join(' ', again)}");

        // A pack finds room for only some, and gets the rest when there is room.
        HerdRecord[] others = [.. new[] { 8, 8 }.Select((count, i) => new HerdRecord($"{Pack}@test#{i + 1}", Pack, i == 0 ? Beside : -Beside, count))];
        foreach (HerdRecord other in others) arena.Admit(other, alive: other.Founding);
        HerdRecord late = new($"{Pack}@test#3", Pack, -Home, 5);
        arena.Admit(late, alive: 5);
        Check.Equal(3, arena.OfHome(late).Count, "with twenty-one about there is room for three of five");
        string[] first = [.. arena.OfHome(late).Select(one => one.Name)];
        arena.Admit(late, alive: 5);
        Check.Equal(3, arena.OfHome(late).Count, "and for no more while they stay");
        foreach (CreatureModule.SeenCreature one in arena.OfHome(others[0])) arena.Hurt(one, one.Health);
        Check.Equal(0, arena.OfHome(others[0]).Count, "the others die");
        Check.Equal(others[0].Founding, arena.Fallen, "and lie where they fell");
        arena.Admit(late, alive: 5);
        string[] all = [.. arena.OfHome(late).Select(one => one.Name)];
        Check.That(all.Length == 5 && all.Distinct().Count() == 5 && first.All(all.Contains), $"then the other two come, and nobody twice: {string.Join(' ', all)}");

        // The dead are gone from the home, and the living of it are who comes.
        arena.Hurt(arena.OfHome(late)[0], 1000);
        arena.Admit(late, alive: 4);
        Check.That(arena.OfHome(late).Select(one => one.Name).ToHashSet().SetEquals(all.Skip(1)), "one that died does not come again");

        // Its place is made anew: whoever is about of it and whoever lies there is gone, and the next to come are whole.
        arena.Hurt(arena.OfHome(late)[0], 4);
        arena.Hurt(arena.OfHome(late)[1], 1000);
        Check.Equal((3, 1), (arena.OfHome(late).Count, arena.Fallen), "three are about and one lies there");
        arena.Forget(late);
        Check.Equal((0, 0), (arena.OfHome(late).Count, arena.Fallen), "a forgotten home has nobody about, alive or dead");
        arena.Admit(late, alive: 5);
        Check.That(arena.OfHome(late).Count == 5 && arena.OfHome(late).All(one => one.Health == hurt.Health), "and all of it comes, whole");
    }
}
