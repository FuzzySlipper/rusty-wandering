using System.Globalization;
using System.Numerics;
using CraftSurvive.Game.Modules.Actors;
using CraftSurvive.Game.Modules.Player;
using CraftSurvive.Game.Modules.Rpg;
using Rusty.Engine.Entities;
using RustyWorlds.Actors;

namespace CraftSurvive.Game.Modules.Combat;

/// <summary>What one swing or shot came to so far: how many it struck, killed or cut through, and missed, and that in words.</summary>
internal readonly record struct StrikeResult(int Hits, int Kills, int Missed, string Summary)
{
    internal static StrikeResult Nobody { get; } = new(0, 0, 0, "");
}

/// <summary>
/// The player's one blow (#12607): it asks everyone who is here how it finds them, and what else can be struck there, has
/// <see cref="StrikeRules"/> choose, and draws a roll for each it falls on. What the blow does to them is theirs to say.
/// </summary>
internal sealed class PlayerStrike(PlayerController player, ulong seed, GameActors actors, IStrikable things)
{
    private readonly List<StrikeTarget> targets = [];
    private long rolls;

    /// <summary>Strikes whoever the weapon finds now, but for those this swing has struck already.</summary>
    /// <param name="struck">Those struck by this swing, to which it adds.</param>
    /// <param name="wallBetween">Whether a wall stands between two points.</param>
    /// <param name="aimed">False to strike whoever is nearest, whichever way the player looks.</param>
    internal StrikeResult Swing(WeaponDefinition weapon, HashSet<object> struck, Func<Vector3, Vector3, bool> wallBetween, bool aimed = true)
    {
        ArgumentNullException.ThrowIfNull(weapon);
        ArgumentNullException.ThrowIfNull(struck);
        if (player.Vitals.IsDown) return StrikeResult.Nobody with { Summary = "the player is down" };
        Vector3 aim = player.AimForward;
        StrikeReach reach = new(player.WorldEyePosition, aim.LengthSquared() > 1e-6f ? Vector3.Normalize(aim) : -Vector3.UnitZ, player.WorldFeetPosition);
        targets.Clear();
        foreach (ActorId who in actors.Roster.Awake)
        {
            if (actors.Roster.TryGet(who, out Actor? actor) && actor.TryGet(out Strikable? one) && one.Find(reach) is StrikeTarget target) targets.Add(target);
        }

        things.InReach(reach, targets);
        AttackProfile attack = weapon.AttackFor(player.Sheet.Attributes, player.Sheet.Unarmed);
        int hits = 0, kills = 0, missed = 0;
        List<string> words = [];
        foreach (StrikeTarget target in StrikeRules.Choose(targets, reach, weapon, wallBetween, aimed))
        {
            if (struck.Count >= weapon.MaxTargetsPerSwing) break;
            if (target.Bystander && struck.Count > 0) continue;
            if (!struck.Add(target.What)) continue;
            // Each blow has its own scope, so two in one step do not share an outcome.
            int roll = target.CanMiss ? KeyedDraws.AttackRoll(seed, string.Create(CultureInfo.InvariantCulture, $"player:swing:{++rolls}")) : CombatRules.MaximumRoll;
            StrikeTaken taken = target.Take(new PlayerBlow(roll, attack, weapon, reach.Aim));
            words.Add(taken.Words);
            if (taken.Landed) hits++;
            else missed++;
            if (taken.Ended) kills++;
        }

        targets.Clear();
        return new StrikeResult(hits, kills, missed, string.Join("; ", words));
    }
}
