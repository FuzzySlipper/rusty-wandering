using System.Globalization;
using System.Numerics;
using CraftSurvive.Game.Modules.Actors;
using CraftSurvive.Game.Modules.Player;
using CraftSurvive.Game.Modules.Rpg;
using Rusty.Engine.Entities;
using Rusty.Engine.Interaction;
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

    /// <summary>Shared Rusty Worlds fighting road (<see cref="WanderingFighting"/>) wired by <see cref="CombatModule"/> (#13109).</summary>
    internal WanderingFighting? Fighting { get; set; }

    /// <summary>
    /// Collects awake non-bystander foes in the player's space as fresh Engine <see cref="InteractionCandidate"/>s
    /// for controller <see cref="PlayerAimAssist"/> (#12728).
    /// </summary>
    internal void CollectFoeAimCandidates(
        Vector3 eye,
        Vector3 forward,
        Func<Vector3, Vector3, bool> wallBetween,
        List<InteractionCandidate> into)
    {
        const float FoePriority = 2f;
        const float TouchingMetres = 0.4f;
        Vector3 dir = forward.LengthSquared() > 1e-6f ? Vector3.Normalize(forward) : -Vector3.UnitZ;
        StrikeReach reach = new(eye, dir, player.WorldFeetPosition);
        foreach (ActorId who in actors.Roster.Awake)
        {
            if (!actors.Roster.TryGet(who, out Actor? actor)
                || !actor.TryGet(out Strikable? one)
                || one.Find(reach) is not StrikeTarget target
                || target.Bystander)
            {
                continue;
            }

            float dist = Vector3.Distance(eye, target.Point);
            if (dist > PlayerAimAssist.FoeReleaseDistanceMetres) continue;
            bool occluded = dist > TouchingMetres && wallBetween(eye, target.Point);
            into.Add(new InteractionCandidate(
                new InteractionTarget(unchecked((ulong)who.GetHashCode()), 1UL),
                who.ToString(),
                target.Point,
                PlayerAimAssist.FoeMaxDistanceMetres,
                occluded ? InteractionVisibility.Occluded : InteractionVisibility.Visible,
                InteractionAvailability.Available,
                Priority: FoePriority,
                Route: InteractionRoute.Unknown));
        }
    }

    /// <summary>Strikes whoever the weapon finds now, but for those this swing has struck already.</summary>
    /// <param name="struck">Those struck by this swing, to which it adds.</param>
    /// <param name="wallBetween">Whether a wall stands between two points.</param>
    /// <param name="aimed">False to strike whoever is nearest, whichever way the player looks.</param>
    internal StrikeResult Swing(WeaponDefinition weapon, HashSet<object> struck, Func<Vector3, Vector3, bool> wallBetween, bool aimed = true)
    {
        ArgumentNullException.ThrowIfNull(weapon);
        ArgumentNullException.ThrowIfNull(struck);
        if (player.Vitals.IsDown) return StrikeResult.Nobody with { Summary = "the player is down" };
        Vector3 aim = aimed ? player.ResolveShotAim(player.AimForward) : player.AimForward;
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
            StrikeTaken taken = target.Take(new PlayerBlow(roll, attack, weapon, reach.Aim, FromWorld: reach.Eye, IsShot: WeaponCatalog.IsFirearm(weapon.Id), Fighting: Fighting));
            words.Add(taken.Words);
            if (taken.Landed) hits++;
            else missed++;
            if (taken.Ended) kills++;
        }

        targets.Clear();
        return new StrikeResult(hits, kills, missed, string.Join("; ", words));
    }

    /// <summary>Gathers all awake <see cref="Strikable"/> actors and <see cref="IStrikable"/> world targets for swept ballistic hit detection (#12145).</summary>
    internal void GatherTargets(in StrikeReach reach, List<StrikeTarget> into)
    {
        ArgumentNullException.ThrowIfNull(into);
        foreach (ActorId who in actors.Roster.Awake)
        {
            if (actors.Roster.TryGet(who, out Actor? actor)
                && actor.TryGet(out Strikable? one)
                && one.Find(reach) is StrikeTarget target)
            {
                into.Add(target);
            }
        }

        things.InReach(reach, into);
    }

    /// <summary>Applies one physical musket ball or pellet impact to <paramref name="target"/> using Wandering's shared attack roll &amp; damage rules (#12145).</summary>
    internal StrikeResult ApplyBallisticHit(StrikeTarget target, WeaponDefinition weapon, Vector3 direction, float damageScale)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(weapon);

        AttackProfile baseAttack = weapon.AttackFor(player.Sheet.Attributes, player.Sheet.Unarmed);
        int scaledPower = Math.Max(1, (int)MathF.Round(baseAttack.Power * Math.Clamp(damageScale, 0.15f, 2.0f)));
        AttackProfile scaledAttack = baseAttack with { Power = scaledPower };

        int roll = target.CanMiss
            ? KeyedDraws.AttackRoll(seed, string.Create(CultureInfo.InvariantCulture, $"player:shot:{++rolls}"))
            : CombatRules.MaximumRoll;
        StrikeTaken taken = target.Take(new PlayerBlow(roll, scaledAttack, weapon, direction, FromWorld: player.WorldEyePosition, IsShot: true, Fighting: Fighting));
        return new StrikeResult(
            Hits: taken.Landed ? 1 : 0,
            Kills: taken.Ended ? 1 : 0,
            Missed: taken.Landed ? 0 : 1,
            Summary: taken.Words);
    }
}
