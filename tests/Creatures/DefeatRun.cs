namespace CraftSurvive.Game.Tests;

/// <summary>
/// Run G: the player loses their health in every way there is. They fall, lie, come back at home with half of it and are
/// spared a moment. Hunger in play names its step; a rest, a storm and an accident on the map name step 0.
/// </summary>
internal static class DefeatRun
{
    private const int Harm = 3;
    private const string Always = "A81C6A0DBE8A864D";

    internal static void Run(Grounds grounds)
    {
        using Arena arena = new(grounds, "G-defeat") { Tough = false };
        bool Down() => arena.Player.Vitals.IsDown;
        arena.Jump(48, 90);
        arena.Stand(1);
        arena.Hurt(Harm, arena.Step, "hunger in play");
        arena.Hurt(Harm, 0, "a storm on the map");
        arena.Place("vault-filter", 48, 50);
        arena.Jump(48, 55);
        arena.Walk(48, 50.6f, seconds: 6);
        arena.Stand(8, until: () => arena.Player.Hazards.Numb);
        arena.Stand(2);
        arena.Note("a gaunt hunts the player until they fall");
        arena.Place("gaunt", 48, 25);
        arena.Walk(48, 32, until: () => arena.Nearest("gaunt")?.Does != "Idle");
        arena.Stand(60, until: Down);
        arena.Note("the player tries to walk where they fell");
        arena.Hurt(Harm, arena.Step, "hunger, down");
        arena.Push(6, until: () => !Down());
        arena.Note("up again, and home");
        arena.Hurt(Harm, arena.Step, "hunger, spared");
        arena.Hurt(Harm, 0, "a storm on the map, spared");
        arena.Stand(2);
        arena.Hurt(Harm, arena.Step, "hunger, no longer spared");
        arena.Hurt(Harm, 0, "a storm on the map, no longer spared");
        arena.Player.Vitals.Restore(Harm, arena.Player.Vitals.State.Defeats);
        arena.Note("the game is loaded, with little health left");
        arena.Advance();
        arena.Hurt(Harm, 0, "a storm on the map takes the last of it");
        arena.Stand(1);
        arena.End(Always);
    }
}
