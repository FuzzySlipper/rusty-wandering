namespace CraftSurvive.Game.Modules.Rpg;

/// <summary>What the player's death means in play: the other half of "win or die".</summary>
internal enum PlayerDefeatOutcome
{
    Alive,
    Defeated,
    RespawnReady,
}

/// <summary>The player's own health and defeat accounting, owned by the product.</summary>
internal readonly record struct PlayerDefeatState(int Health, int MaximumHealth, int Defeats, long RespawnTick)
{
    internal static PlayerDefeatState Full(int maximumHealth) =>
        new(maximumHealth, maximumHealth, 0, RespawnTick: -1);
}

/// <summary>
/// The rules for coming back after going down, so an encounter can be lost as well
/// as won.
/// </summary>
internal static class PlayerDefeatRules
{
    internal const int RespawnHealthPercent = 50;

    /// <summary>
    /// Grace after a respawn, in steps: a creature that followed the player home cannot
    /// strike them again before they can act.
    /// </summary>
    internal const long RespawnGraceTicks = 100;
    internal const long RespawnDelayTicks = 200;

    /// <summary>When a player who went down may come round.</summary>
    internal static long RespawnAt(long tick) => tick + RespawnDelayTicks;

    internal static bool CanRespawn(PlayerDefeatState state, long tick) =>
        state.Health <= 0 && state.RespawnTick >= 0 && tick >= state.RespawnTick;

    /// <summary>The health a player comes round with.</summary>
    internal static int RespawnHealth(int maximumHealth) => Math.Max(1, maximumHealth * RespawnHealthPercent / 100);

    internal static long GraceUntil(long tick) => tick + RespawnGraceTicks;

    internal static bool IsInvulnerable(long graceUntilTick, long tick) => tick < graceUntilTick;

    internal static PlayerDefeatOutcome Outcome(PlayerDefeatState state, long tick) =>
        state.Health > 0 ? PlayerDefeatOutcome.Alive
        : CanRespawn(state, tick) ? PlayerDefeatOutcome.RespawnReady
        : PlayerDefeatOutcome.Defeated;
}
