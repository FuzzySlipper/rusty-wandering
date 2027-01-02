using System.Globalization;
using System.Numerics;
using CraftSurvive.Game.Modules.Actors;
using CraftSurvive.Game.Modules.Feedback;
using CraftSurvive.Game.Modules.People;
using CraftSurvive.Game.Modules.Rpg;
using CraftSurvive.Game.Modules.World;
using Rusty.Engine.Entities;
using RustyWorlds.Actors;

namespace CraftSurvive.Game.Modules.Combat;

/// <summary>
/// The player's blow at one of the people of a town (#12612). It finds them only when the player aims right at them and strikes
/// nobody else before them, with a blade as with a gun, so nobody in a street is hit by a blow meant for another. It can bring
/// them down and never kills them.
/// </summary>
/// <param name="struck">The town hears of it: at whom, and whether the blow landed.</param>
/// <param name="onImpact">Optional presentation reaction hook: struck resident, world-space blow direction, and whether the blow brought them down (#13441).</param>
internal sealed class TownBlows(
    GameActors actors,
    WorldFrame frame,
    Cues cues,
    Action<Townsperson, bool> struck,
    Action<Townsperson, Vector3, bool>? onImpact = null)
{
    /// <summary>They wear no armour and don't expect a blow.</summary>
    private static readonly DefenceProfile Defence = new(CharacterRules.EvasionBase, new ArmourProfile(0));

    /// <summary>The part of someone by which a blow finds them.</summary>
    internal Strikable On(Townsperson one) => new(reach => Found(one, reach));

    /// <summary>Attaches both <see cref="Strikable"/> and <see cref="RosterCombatTarget"/> so live <see cref="Strikes"/> melee and ballistics share one road (#13109).</summary>
    internal void Attach(Townsperson one, Actor actor)
    {
        actor.Add(On(one));
        actor.Add(TargetOn(one));
    }

    /// <summary>Roster combat target metadata for live <see cref="Strikes"/> melee resolution (#13109).</summary>
    internal RosterCombatTarget TargetOn(Townsperson one) => new()
    {
        Name = one.Person.FullName,
        Defence = Defence,
        Reels = WanderingFighting.PlayerReels,
        IsBystander = true,
        AfterHarm = (_, aim, damage, _, _, _, _) =>
        {
            bool wentDown = actors.Ledger.FateOf(one.Who) == Fate.Down;
            cues.RaiseAt(wentDown ? Cue.Defeat : Cue.Strike, frame.ToLocal(Middle(one)));
            Hear(one, true);
            NotifyImpact(one, DirectionFromAim(aim, one), wentDown);
            return string.Create(CultureInfo.InvariantCulture,
                $"{(wentDown ? "brought down" : "hit")} {one.Person.FullName} for {damage} ({one.Health!.Current:F0}/{one.Health.MaximumValue:F0})");
        },
        OnMissed = () =>
        {
            Hear(one, false);
            return $"missed {one.Person.FullName}";
        },
    };

    /// <summary>Test aid: takes so much of someone's health as if the player had struck them.</summary>
    internal string Hurt(Townsperson one, int points) => Land(one, points, "test", Middle(one), BackwardOf(one));

    private StrikeTarget? Found(Townsperson one, StrikeReach reach)
    {
        if (one.State is not (TownPersonState.Anchored or TownPersonState.Walking)) return null;
        // As wide as the block that stands for a keeper at a counter, or that would stop the blow.
        const float Width = 2 * TownPeopleNavigation.HumanCapsuleRadius;
        StrikeBox body = new(one.WorldPos, TownFolk.Facing(one), new Vector3(Width, (float)one.Person.Look.HeightMetres, Width));
        return body.Crossed(reach.Eye, reach.Aim, float.PositiveInfinity) is Vector3 met
            ? new StrikeTarget(one, met, one.WorldPos.Y, blow => Take(one, blow, met)) { Bystander = true }
            : null;
    }

    private StrikeTaken Take(Townsperson one, PlayerBlow blow, Vector3 met)
    {
        Vector3 blowDir = DirectionFrom(blow.FromWorld == Vector3.Zero ? met - blow.Aim : blow.FromWorld, met, one);
        if (blow.Fighting is WanderingFighting fighting)
        {
            PlayerHitResolution res = fighting.ResolvePlayerBlow(new PlayerHitRequest(
                TargetName: one.Person.FullName,
                TargetCreatureId: null,
                Weapon: blow.Weapon,
                Attack: blow.Attack,
                Defence: Defence,
                Roll: blow.Roll,
                FromWorld: blow.FromWorld == Vector3.Zero ? met - blow.Aim : blow.FromWorld,
                HitWorld: met,
                Aim: blow.Aim,
                IsShot: blow.IsShot,
                CanMiss: true,
                IsBystander: true,
                PushMetres: 0f,
                Heavy: false,
                TargetReels: WanderingFighting.PlayerReels,
                ApplyHarm: damage => (false, Land(one, damage, blow.Weapon.Id, met, blowDir))));
            if (res.Landed) return new StrikeTaken(true, false, res.Summary);
            Hear(one, false);
            return new StrikeTaken(false, false, $"missed {one.Person.FullName}");
        }

        AttackOutcome outcome = CombatRules.Resolve(blow.Roll, blow.Attack, Defence);
        if (outcome.Hit) return new StrikeTaken(true, false, Land(one, outcome.Damage, blow.Weapon.Id, met, blowDir));
        Hear(one, false);
        return new StrikeTaken(false, false, $"missed {one.Person.FullName}");
    }

    private string Land(Townsperson one, int damage, string weapon, Vector3 met, Vector3 blowDirection)
    {
        bool wentDown = actors.Harm.Hurt(one.Who, new Blow(damage, weapon, actors.Player)).WentDown;
        cues.RaiseAt(wentDown ? Cue.Defeat : Cue.Strike, frame.ToLocal(met));
        Hear(one, true);
        NotifyImpact(one, blowDirection, wentDown);
        return string.Create(CultureInfo.InvariantCulture,
            $"{(wentDown ? "brought down" : "hit")} {one.Person.FullName} for {damage} ({one.Health!.Current:F0}/{one.Health.MaximumValue:F0})");
    }

    private void NotifyImpact(Townsperson one, Vector3 direction, bool wentDown) =>
        onImpact?.Invoke(one, direction, wentDown);

    private static Vector3 DirectionFrom(Vector3 fromWorld, Vector3 hitWorld, Townsperson one)
    {
        Vector3 delta = (hitWorld - fromWorld) with { Y = 0f };
        if (delta.LengthSquared() > 1e-6f)
            return Vector3.Normalize(delta);
        return BackwardOf(one);
    }

    private static Vector3 DirectionFromAim(Vector3 aim, Townsperson one)
    {
        Vector3 horiz = aim with { Y = 0f };
        if (horiz.LengthSquared() > 1e-6f)
            return Vector3.Normalize(horiz);
        return BackwardOf(one);
    }

    private static Vector3 BackwardOf(Townsperson one) =>
        new(-MathF.Sin(one.YawRadians), 0f, -MathF.Cos(one.YawRadians));

    /// <summary>Whoever is near takes fright, also at a blow that misses, and the save has yet to say so.</summary>
    private void Hear(Townsperson one, bool landed)
    {
        struck(one, landed);
        actors.Changed();
    }

    private static Vector3 Middle(Townsperson one) => one.WorldPos + new Vector3(0, (float)one.Person.Look.HeightMetres / 2, 0);
}
