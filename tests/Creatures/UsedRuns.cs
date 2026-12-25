using System.Numerics;
using CraftSurvive.Game.Modules.Creatures;
using CraftSurvive.Game.Modules.Wildlife;

namespace CraftSurvive.Game.Tests;

/// <summary>
/// What the strange ones use up (#12609): a vessel the player made split and a bearer whose pods are gone are met again as they
/// were left, wounds and all, also after the game was closed, and grow it back by the world's clock.
/// </summary>
internal static class UsedRuns
{
    private const string Vessel = "brood-vessel", Bearer = "brood-bearer", Split = "pods split";

    private static readonly Vector2 Home = new(24, 24), Beside = new(24, -24), Far = new(-110, -110);

    /// <summary>A creature is sent home when the player has been far from it for ten seconds.</summary>
    private const int LeftBehindSteps = 660;

    /// <summary>The part of a day a night takes. A bearer's pods take a whole day to grow back, a vessel's vessels three.</summary>
    private const double Night = 0.4;

    internal static void Run(Grounds grounds)
    {
        HerdRecord vessel = new($"{Vessel}@test#0", Vessel, Home, 1), bearer = new($"{Bearer}@test#0", Bearer, Beside, 1);
        int wounded;
        using (Arena arena = new(grounds, "used up"))
        {
            arena.Outside(Far, loaded: [Home, Beside]);
            arena.Admit(vessel, alive: 1);
            arena.Admit(bearer, alive: 1);
            Check.Equal((0, false), (Spent(arena), Pods(arena, bearer)), "nothing of theirs is used up yet");

            // The player stands near the vessel until one of its vessels has split.
            arena.PutBeside(Home, 6);
            for (int i = 0; i < 60 * 10 && Spent(arena) == 0; i++) arena.Advance();
            Check.Equal(1, Spent(arena), $"it splits a vessel: {arena.Creatures.FixturesReadout()}");
            arena.PutBeside(Beside, 3);
            for (int i = 0; i < 60 * 10 && !Pods(arena, bearer); i++) arena.Advance();
            Check.That(Pods(arena, bearer), $"a bearer that is crowded splits its pods: {arena.Creatures.TendersReadout()}");

            int whole = arena.OfHome(bearer).Single().Health;
            arena.Hurt(arena.OfHome(bearer).Single(), 4);
            wounded = arena.OfHome(bearer).Single().Health;
            Check.That(wounded > 0 && wounded < whole, $"the bearer is wounded: {wounded} of {whole}");

            LeaveAndReturn(arena, vessel, bearer);
            Check.Equal((1, true), (Spent(arena), Pods(arena, bearer)), "left behind and met again, both are as they were");
        }

        // The game is closed there and opened again in the evening.
        using (Arena arena = new(grounds, "used up again", day: 1.6))
        {
            arena.Outside(Far, loaded: [Home, Beside]);
            arena.Admit(vessel, alive: 1);
            arena.Admit(bearer, alive: 1);
            Check.Equal((1, true), (Spent(arena), Pods(arena, bearer)), "and so they are when the game is opened again");
            Check.Equal(wounded, arena.OfHome(bearer).Single().Health, "with the bearer's wound");
            arena.Skip(Night);
            Check.Equal((1, true), (Spent(arena), Pods(arena, bearer)), "a night is not enough for either");
            arena.Skip(1 - Night);
            Check.Equal((1, false), (Spent(arena), Pods(arena, bearer)), "a day after they split the bearer's pods are back");
            arena.Skip(2);
            Check.Equal((0, false), (Spent(arena), Pods(arena, bearer)), "and after three the vessel's vessels");
        }
    }

    private static void LeaveAndReturn(Arena arena, params HerdRecord[] homes)
    {
        arena.Put(Far);
        arena.Advance(LeftBehindSteps);
        Check.Equal(0, homes.Sum(home => arena.OfHome(home).Count), "both are left behind");
        foreach (HerdRecord home in homes) arena.Admit(home, alive: 1);
    }

    private static bool Pods(Arena arena, HerdRecord bearer) => arena.OfHome(bearer).Single().Look.Contains(Split, StringComparison.Ordinal);

    private static int Spent(Arena arena) => arena.Creatures.SeenSpent();
}
