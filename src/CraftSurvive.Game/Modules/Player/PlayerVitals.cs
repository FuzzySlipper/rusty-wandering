using CraftSurvive.Game.Modules.Actors;
using CraftSurvive.Game.Modules.Rpg;
using Rusty.Engine.Mechanics;
using RustyWorlds.Actors;

namespace CraftSurvive.Game.Modules.Player;

/// <summary>
/// The player's health and defeats (#12608). The health is that of the player's actor, who is hurt, goes down and is healed
/// in the one way there is for everyone; what that means for the player is kept here: when they may come round, how long they
/// are spared then, and how often they have gone down. The player controller moves them home when they do.
/// Steps are Engine simulation steps.
/// </summary>
internal sealed class PlayerVitals
{
    private readonly Track health;
    private Harm? harm;
    private ActorId who;
    private int defeats;
    private long respawnStep = -1;
    private long graceUntilStep = long.MinValue;

    internal PlayerVitals(int maximumHealth)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maximumHealth);
        MaximumHealth = maximumHealth;
        Numbers = GameActors.Numbers(maximumHealth, null);
        health = GameActors.HealthOf(Numbers);
    }

    /// <summary>The numbers the player's actor is made with.</summary>
    internal StatsComponent Numbers { get; }

    /// <summary>The step of this update. It is told whatever the update does, because the player can be hurt with the map open too.</summary>
    internal long Step { get; set; }

    internal int MaximumHealth { get; }

    internal PlayerDefeatState State => new((int)health.Current, MaximumHealth, defeats, respawnStep);

    internal bool IsDown => health.Current <= health.Minimum;

    internal bool IsInvulnerable(long step) => PlayerDefeatRules.IsInvulnerable(graceUntilStep, step);

    /// <summary>Whether anything can hurt the player now: nothing does while they are down, nor while they are spared.</summary>
    internal bool MayBeHurt => !IsDown && !IsInvulnerable(Step);

    /// <summary>How many times this session health has been lost, from any harm: what the HUD flashes on.</summary>
    internal long HitsTaken { get; private set; }

    /// <summary>The player's actor has come to be: from here on it is hurt and healed as anyone is.</summary>
    internal void Join(Harm through, ActorId player) => (harm, who) = (through, player);

    /// <summary>Hurts the player, whatever does it. A player who is spared or already down loses nothing.</summary>
    /// <param name="cause">What did it, in a word or two.</param>
    /// <param name="by">Who did it, if anyone.</param>
    internal PlayerDefeatState TakeHit(int damage, string cause, ActorId? by = null)
    {
        Harm.Hurt(who, new Blow(damage, cause, by));
        return State;
    }

    /// <summary>Gives back health, up to the maximum. A defeated player regains nothing until they come round.</summary>
    internal void Heal(int amount)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(amount);
        if (!IsDown) Harm.Heal(who, amount, "care");
    }

    /// <summary>
    /// Brings a defeated player round once the rules allow it, and spares them for a while. Returns true when the caller must
    /// move the player home.
    /// </summary>
    internal bool TryRespawn(long step)
    {
        if (!PlayerDefeatRules.CanRespawn(State, step)) return false;
        respawnStep = -1;
        graceUntilStep = PlayerDefeatRules.GraceUntil(step);
        Harm.Heal(who, PlayerDefeatRules.RespawnHealth(MaximumHealth), "coming round");
        return true;
    }

    /// <summary>Test aid (#10876): no blow lands on the player until a step, so a crowd's cost can be watched without the player falling.</summary>
    internal void Ward(long untilStep) => graceUntilStep = Math.Max(graceUntilStep, untilStep);

    internal PlayerDefeatOutcome Outcome(long step) => PlayerDefeatRules.Outcome(State, step);

    /// <summary>
    /// Continues from a saved session: the health and defeats it ended with, and no grace or
    /// pending respawn, which are timed in the old session's steps.
    /// </summary>
    internal void Restore(int points, int defeatsBefore)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(points);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(points, MaximumHealth);
        ArgumentOutOfRangeException.ThrowIfNegative(defeatsBefore);
        (defeats, respawnStep, graceUntilStep) = (defeatsBefore, -1, long.MinValue);
        health.SetCurrent(points);
        // One who lay there is up again.
        harm?.Check(who, "a session begins");
    }

    /// <summary>A fresh session: full health, no defeats, no grace.</summary>
    internal void Reset() => Restore(MaximumHealth, 0);

    /// <summary>The player has lost health.</summary>
    internal void WasHurt() => HitsTaken++;

    /// <summary>The player has no health left.</summary>
    internal void WentDown()
    {
        defeats++;
        respawnStep = PlayerDefeatRules.RespawnAt(Step);
    }

    private Harm Harm => harm ?? throw new InvalidOperationException("the player's actor has not come to be");
}
