using CraftSurvive.Game.Modules.Survival;

namespace CraftSurvive.Game.Tests;

/// <summary>
/// Run G: the player is hurt in every way there is but the map's two, each by what does it in the game: before any defeat, lying
/// down, spared a while after it, no longer spared, and after the game was loaded. They fall, lie, and come back at home with
/// half their health. A storm and an accident on the map are the map's own, which only the running game has: run J plays those.
/// </summary>
internal static class DefeatRun
{
    private const string Always = "F773B9A32C22168E";

    /// <summary>What the live command takes, and how much hunger's time a march and a rest have.</summary>
    private const int Struck = 3;

    private const double MarchSeconds = 40, RestSeconds = 40;

    /// <summary>A storm that takes about a point of health in a second.</summary>
    private static readonly WeatherExposure Storm = new(0, 0, Harm: 50, Sheltered: false);

    internal static void Run(Grounds grounds)
    {
        using Arena arena = new(grounds, "G-defeat") { Tough = false };
        bool Down() => arena.Player.Vitals.IsDown;
        arena.Endure();
        arena.Jump(48, 90);
        arena.Stand(1);
        AtOnce(arena, "never defeated");
        InTime(arena, "never defeated");
        arena.Place("vault-filter", 48, 50);
        arena.Jump(48, 55);
        arena.Walk(48, 50.6f, seconds: 6);
        arena.Stand(8, until: () => arena.Player.Hazards.Numb);
        arena.Stand(2);
        arena.Note("a gaunt hunts the player until they fall");
        arena.Place("gaunt", 48, 25);
        arena.Walk(48, 32, until: () => arena.Nearest("gaunt")?.Does != "Idle");
        arena.Stand(60, until: Down);
        AtOnce(arena, "down");
        arena.Note("the player tries to walk where they fell");
        arena.Push(6, until: () => !Down());
        arena.Note("up again, and home");
        AtOnce(arena, "spared");
        arena.Stand(2);
        AtOnce(arena, "no longer spared");
        InTime(arena, "no longer spared");
        arena.Player.Vitals.Restore(arena.Player.Vitals.MaximumHealth / 2, arena.Player.Vitals.State.Defeats);
        arena.Note("the game is loaded");
        arena.Advance();
        AtOnce(arena, "loaded");
        arena.Weather = Storm;
        arena.Stand(30, until: Down);
        arena.Note("the storm takes the last of it");
        arena.End(Always);
    }

    /// <summary>What hurts the player at one moment: the live command, a march on an empty stomach, a rest on one.</summary>
    private static void AtOnce(Arena arena, string when)
    {
        arena.Hurts($"{when}, struck by the live command", () => arena.StruckByCommand(Struck));
        arena.Hurts($"{when}, a march while hungry", () => arena.Starving().Journey(MarchSeconds));
        arena.Hurts($"{when}, a rest while hungry", () => arena.Note(arena.Starving().RestFor(RestSeconds)));
    }

    /// <summary>What hurts the player as time goes by: hunger, and a storm they stand in.</summary>
    private static void InTime(Arena arena, string when)
    {
        arena.Hurts($"{when}, hungry", () => arena.Starving(), seconds: 11);
        arena.Hurts($"{when}, a storm", () => (arena.Weather, _) = (Storm, arena.Starving()), seconds: 3);
        arena.Weather = WeatherExposure.None;
        arena.Hurts($"{when}, dry and fed again", () => arena.Fed(), seconds: 1);
    }
}
