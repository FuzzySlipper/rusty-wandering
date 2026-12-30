using System.Globalization;
using System.Numerics;
using CraftSurvive.Game.Modules.Combat;
using CraftSurvive.Game.Modules.Feedback;
using CraftSurvive.Game.Modules.Rpg;
using CraftSurvive.Game.Modules.Wildlife;
using CraftSurvive.Game.Modules.World;
using RustyWorlds.Actors;

namespace CraftSurvive.Game.Modules.Creatures;

internal sealed partial class CreatureModule : IStrikable, IRosterBreakables
{
    private sealed class PassiveSpacePolicy(Vector2? wanderMin, Vector2? wanderMax, bool passive)
    {
        internal bool Passive { get; set; } = passive;
        internal Vector2? WanderMin { get; set; } = wanderMin;
        internal Vector2? WanderMax { get; set; } = wanderMax;
    }

    /// <summary>Where a creature strolls to in a room where nobody hunts, and how long it stands before it goes on.</summary>
    internal sealed class Stroll
    {
        internal Vector2? Goal { get; set; }
        internal double PauseSeconds { get; set; }
    }

    private readonly Dictionary<CreatureSpace, PassiveSpacePolicy> spacePolicies = [];
    private readonly Random wanderRandom = new(10174);

    /// <summary>Configures whether creatures in <paramref name="space"/> ignore the player (passive wandering) or use full hostile AI.</summary>
    internal void SetSpacePassive(CreatureSpace space, bool passive, Vector2? wanderMin = null, Vector2? wanderMax = null)
    {
        ArgumentNullException.ThrowIfNull(space);
        if (spacePolicies.TryGetValue(space, out PassiveSpacePolicy? existing))
        {
            existing.Passive = passive;
            if (wanderMin is not null) existing.WanderMin = wanderMin;
            if (wanderMax is not null) existing.WanderMax = wanderMax;
        }
        else
        {
            spacePolicies[space] = new PassiveSpacePolicy(wanderMin, wanderMax, passive);
        }

        // Immediately clear aggro/waypoints when switching mode so the transition feels crisp.
        foreach (Creature creature in about.Where(c => c.Space == space))
        {
            creature.Waypoint = null;
            creature.Path = null;
            creature.Mind?.ResetQuarry();
            creature.Mind?.ClearSight();
            creature.Mind?.ResetBackOff();
            if (creature.Mind is not null)
            {
                creature.Mind.FleeFrom = null;
                creature.Mind.ResetFleeProgress();
            }
            if (passive)
            {
                creature.Behavior = creature.Behavior with { State = CreatureState.Idle, SearchUntilTick = -1 };
                creature.LastSeen = null;
                HunterRules.CancelBite(creature.Hunter);
                creature.Hunter.ThreatSeconds = 0;
            }
            else
            {
                creature.Stroll = null;
                creature.Behavior = creature.Behavior with { State = CreatureState.Idle, SearchUntilTick = -1 };
                creature.LastSeen = null;
            }
        }
    }

    /// <summary>Whether creatures in <paramref name="space"/> currently ignore the player.</summary>
    internal bool IsSpacePassive(ICreatureGround? space) =>
        space is CreatureSpace cs && spacePolicies.TryGetValue(cs, out PassiveSpacePolicy? policy) && policy.Passive;

    /// <summary>Number of living creatures currently in <paramref name="space"/>.</summary>
    internal int CountInSpace(CreatureSpace space) =>
        about.Count(c => c.Space == space);

    /// <summary>Sends all living creatures currently in <paramref name="space"/> home (for combat arena respawn/clear buttons).</summary>
    internal int ClearSpace(CreatureSpace space)
    {
        ArgumentNullException.ThrowIfNull(space);
        return SendHome([.. about.Where(c => c.Space == space)]);
    }

    /// <summary>What the player's last blow came to, for the readout.</summary>
    internal string LastStrike { get; set; } = "none";

    /// <summary>
    /// How the player's blow finds a creature (#12607): awake, in the player's space. A shut bower that the player is in is
    /// struck at its wall (#10963).
    /// </summary>
    private StrikeTarget? Found(Creature creature, StrikeReach reach)
    {
        if (!started || !creature.Awake || creature.Space != PlayerSpace) return null;
        if (BowerRound(creature, reach.Feet) is StrikeTarget wall) return wall;
        (Vector3 chest, float lowest) = ChestOf(creature);
        return new StrikeTarget(creature, chest, lowest, blow => TakeBlow(creature, chest, blow))
        {
            Radius = MathF.Max(LeastRadiusMetres, (float)creature.Hunter.Kind.Body.WidthMetres * RadiusShare),
            Holds = player.Hazards.SeizedBy == creature.Id,
        };
    }

    /// <summary>The whole seals across the doorways of the player's space (#10961), which a blow can cut.</summary>
    public void InReach(in StrikeReach reach, List<StrikeTarget> into)
    {
        if (!started || PlayerSpace is not CreatureSpace here) return;
        foreach (DoorSeal seal in seals)
        {
            if (!seal.Whole || seal.Space != here) continue;
            (Vector3 low, Vector3 high) = TenderRules.SealBox(seal.Door);
            StrikeBox box = new(seal.Door.Floor, 0, high - low);
            into.Add(new StrikeTarget(seal, box.Met(reach.Eye, reach.Aim), seal.Door.Floor.Y, _ => CutSeal(seal)) { CanMiss = false, Bars = box });
        }
    }

    public void CollectBreakables(Vector3 playerFeet, List<RosterBreakable> into)
    {
        if (!started || PlayerSpace is not CreatureSpace here) return;
        foreach (DoorSeal seal in seals)
        {
            if (!seal.Whole || seal.Space != here) continue;
            (Vector3 low, Vector3 high) = TenderRules.SealBox(seal.Door);
            into.Add(new RosterBreakable(ProductIds.DoorSealBase + (ulong)seal.Id, low, high, () => CutSeal(seal)));
        }

        foreach (Creature creature in about)
        {
            if (!creature.Awake || creature.Space != here) continue;
            if (BowerRound(creature, playerFeet) is StrikeTarget wall)
            {
                Vector3 low = playerFeet + new Vector3(-0.9f, 0f, -0.9f);
                Vector3 high = playerFeet + new Vector3(0.9f, 2.0f, 0.9f);
                into.Add(new RosterBreakable(
                    ProductIds.FixtureObstacleBase + (ulong)creature.Id,
                    low,
                    high,
                    () => wall.Take(default)));
            }
        }
    }

    public bool IsShutBowerHolding(ActorId who, Vector3 playerFeet)
    {
        if (!started || PlayerSpace is not CreatureSpace here) return false;
        foreach (Creature creature in about)
        {
            if (creature.Who == who && creature.Awake && creature.Space == here && BowerRound(creature, playerFeet) is not null)
                return true;
        }
        return false;
    }

    /// <summary>Roster combat target metadata for live <see cref="Strikes"/> melee swings (#13109 R13109-1).</summary>
    private RosterCombatTarget CombatTargetFor(Creature target)
    {
        Hunter hunter = target.Hunter;
        string name = $"{hunter.Kind.Id}#{target.Id}";
        ReelValues reels = WanderingFighting.DefaultCreatureReels with
        {
            Weight = MathF.Max(0.6f, (float)hunter.Kind.Body.LengthMetres * 0.7f),
        };
        return new RosterCombatTarget
        {
            Name = name,
            Defence = target.Kind.Defence,
            Reels = reels,
            CreatureId = target.Id,
            BeforeHarm = striker => target.HurtBy = striker,
            AfterHarm = (weapon, aim, damage, critical, died, reaction, pushVec) =>
                ApplyPostHarmCreatureReaction(target, name, reels, weapon, aim, damage, critical, died, reaction, pushVec),
            OnMissed = () => $"missed #{target.Id}",
        };
    }

    private string ApplyPostHarmCreatureReaction(
        Creature target,
        string name,
        ReelValues targetReels,
        WeaponDefinition weapon,
        Vector3 aim,
        int damage,
        bool critical,
        bool died,
        HitDoes reaction,
        Vector3 push3d)
    {
        (Vector3 chest, _) = ChestOf(target);
        cues.RaiseAt(died ? Cue.Defeat : Cue.Strike, SpaceOf(target).ToLocal(chest));
        if (died)
        {
            HunterRules.CancelBite(target.Hunter);
            return string.Create(CultureInfo.InvariantCulture,
                $"defeated {name} for {damage}{(actors.LastPay.Length > 0 ? $"; {actors.LastPay}" : "")}");
        }

        Struck(target, player.WorldFeetPosition);
        if (reaction == HitDoes.Stagger)
        {
            // Heavy blow / critical stagger cancels any active windup bite and its pending blow (#13109 R13109-2).
            HunterRules.CancelBite(target.Hunter);
            target.Hunter.HurtSeconds = Math.Max(target.Hunter.HurtSeconds, targetReels.Staggers);
            TellMind(target, new News(NewsKind.BrokeOff, actors.Player, Why: "staggered"));
        }

        Vector2 pushVec = new(push3d.X, push3d.Z);
        float pushDist = pushVec.Length();
        if (pushDist <= LeastPushMetres && weapon.KnockbackMetres > LeastPushMetres)
        {
            Vector2 aimFlat = new(aim.X, aim.Z);
            if (aimFlat != Vector2.Zero)
            {
                pushVec = Vector2.Normalize(aimFlat) * weapon.KnockbackMetres;
                pushDist = weapon.KnockbackMetres;
            }
        }
        if (pushDist > LeastPushMetres && !Rooted(target) && !OffFloor(target))
            target.Position = MoveBody(target, target.Position + pushVec, pushDist, PushSeconds, forcedPush: true);

        return string.Create(CultureInfo.InvariantCulture,
            $"hit {name} for {damage}{(critical ? "!" : "")} ({target.HealthLeft}/{target.MostHealth})");
    }

    /// <summary>
    /// Where a blow lands on a creature, and the height of its lowest part: where its body is, on the floor, over it
    /// (R10877-2), or standing out from the wall or ceiling it holds (#10975).
    /// </summary>
    private (Vector3 Chest, float Lowest) ChestOf(Creature creature)
    {
        Hunter hunter = creature.Hunter;
        float height = MathF.Max(LeastHeightMetres, (float)hunter.Kind.Body.HeightMetres);
        if (hunter.Member.SurfaceFeet is Vector3 held)
        {
            Vector3 up = Vector3.Transform(Vector3.UnitY, hunter.Member.SurfaceTurn);
            return (held + (up * (height * ChestShare)), MathF.Min(held.Y, held.Y + (up.Y * height)));
        }

        float lowest = StandingAt(creature) + BodyOffFloor(creature);
        return (new Vector3(creature.Position.X, lowest + (height * ChestShare), creature.Position.Y), lowest);
    }

    /// <summary>Where a blow lands on a creature, as a share of its height, and how far its body reaches out from there, as a share of its width.</summary>
    private const float ChestShare = 0.52f, RadiusShare = 0.55f;

    /// <summary>However small its body is, a creature is struck as one at least this tall and wide.</summary>
    private const float LeastHeightMetres = 1f, LeastRadiusMetres = 0.35f;

    /// <summary>A struck creature flinches at least this long.</summary>
    private const double LeastHurtSeconds = 0.28;

    /// <summary>A weapon that pushes less than this pushes nobody; one that does takes this long about it.</summary>
    private const float LeastPushMetres = 0.05f;

    private const double PushSeconds = 0.12;

    /// <summary>The player's blow falls on a creature through shared <see cref="WanderingFighting"/> HitSteps when attached (#13109).</summary>
    private StrikeTaken TakeBlow(Creature target, Vector3 chest, PlayerBlow blow)
    {
        Hunter hunter = target.Hunter;
        string name = $"{hunter.Kind.Id}#{target.Id}";

        if (blow.Fighting is WanderingFighting fighting)
        {
            ReelValues targetReels = WanderingFighting.DefaultCreatureReels with
            {
                Weight = MathF.Max(0.6f, (float)hunter.Kind.Body.LengthMetres * 0.7f),
            };
            PlayerHitResolution res = fighting.ResolvePlayerBlow(new PlayerHitRequest(
                TargetName: name,
                TargetCreatureId: target.Id,
                Weapon: blow.Weapon,
                Attack: blow.Attack,
                Defence: target.Kind.Defence,
                Roll: blow.Roll,
                FromWorld: blow.FromWorld == Vector3.Zero ? player.WorldEyePosition : blow.FromWorld,
                HitWorld: chest,
                Aim: blow.Aim,
                IsShot: blow.IsShot,
                CanMiss: true,
                IsBystander: false,
                PushMetres: blow.Weapon.KnockbackMetres,
                Heavy: blow.Weapon.KnockbackMetres >= WanderingFighting.HeavyPushThresholdMetres,
                TargetReels: targetReels,
                ApplyHarm: damage =>
                {
                    target.HurtBy = actors.Player;
                    HarmDone done = actors.Harm.Hurt(target.Who, new Blow(damage, blow.Weapon.Id, actors.Player));
                    cues.RaiseAt(done.Died ? Cue.Defeat : Cue.Strike, SpaceOf(target).ToLocal(chest));
                    string summary = done.Died
                        ? string.Create(CultureInfo.InvariantCulture, $"defeated {name} for {damage}{(actors.LastPay.Length > 0 ? $"; {actors.LastPay}" : "")}")
                        : string.Create(CultureInfo.InvariantCulture, $"hit {name} for {damage} ({target.HealthLeft}/{target.MostHealth})");
                    return (done.Died, summary);
                },
                TargetActorId: target.Who));

            if (!res.Landed) return new StrikeTaken(false, false, $"missed #{target.Id}");
            if (res.Died) return new StrikeTaken(true, true, res.Summary);

            Struck(target, player.WorldFeetPosition);
            if (res.TargetReaction == HitDoes.Stagger)
            {
                // Heavy blow / critical stagger cancels any active windup bite AND its pending blow (#13109 R13109-2).
                HunterRules.CancelBite(hunter);
                hunter.HurtSeconds = Math.Max(hunter.HurtSeconds, targetReels.Staggers);
                TellMind(target, new News(NewsKind.BrokeOff, actors.Player, Why: "staggered"));
            }

            Vector2 pushVec = new(res.PushVector.X, res.PushVector.Z);
            float pushDist = pushVec.Length();
            if (pushDist <= LeastPushMetres && blow.Weapon.KnockbackMetres > LeastPushMetres)
            {
                Vector2 aimFlat = new(blow.Aim.X, blow.Aim.Z);
                if (aimFlat != Vector2.Zero)
                {
                    pushVec = Vector2.Normalize(aimFlat) * blow.Weapon.KnockbackMetres;
                    pushDist = blow.Weapon.KnockbackMetres;
                }
            }
            if (pushDist > LeastPushMetres && !Rooted(target) && !OffFloor(target))
                target.Position = MoveBody(target, target.Position + pushVec, pushDist, PushSeconds);

            string hitWords = res.Critical
                ? res.Summary.Replace($"for {res.Damage}", $"for {res.Damage}!", StringComparison.Ordinal)
                : res.Summary;
            return new StrikeTaken(true, false, hitWords);
        }

        AttackOutcome outcome = CombatRules.Resolve(blow.Roll, blow.Attack, target.Kind.Defence);
        if (!outcome.Hit) return new StrikeTaken(false, false, $"missed #{target.Id}");

        target.HurtBy = actors.Player;
        HarmDone fallbackDone = actors.Harm.Hurt(target.Who, new Blow(outcome.Damage, blow.Weapon.Id, actors.Player));
        cues.RaiseAt(fallbackDone.Died ? Cue.Defeat : Cue.Strike, SpaceOf(target).ToLocal(chest));
        if (fallbackDone.Died)
            return new StrikeTaken(true, true, string.Create(CultureInfo.InvariantCulture, $"defeated {name} for {outcome.Damage}{(actors.LastPay.Length > 0 ? $"; {actors.LastPay}" : "")}"));

        Struck(target, player.WorldFeetPosition);
        // It is pushed the way the weapon went, as far as the walls let it, unless it is rooted, hangs or climbs.
        Vector2 push = new(blow.Aim.X, blow.Aim.Z);
        if (blow.Weapon.KnockbackMetres > LeastPushMetres && push != Vector2.Zero && !Rooted(target) && !OffFloor(target))
            target.Position = MoveBody(target, target.Position + (Vector2.Normalize(push) * blow.Weapon.KnockbackMetres), blow.Weapon.KnockbackMetres, PushSeconds, forcedPush: true);

        return new StrikeTaken(true, false, string.Create(CultureInfo.InvariantCulture,
            $"hit {name} for {outcome.Damage}{(outcome.Critical ? "!" : "")} ({target.HealthLeft}/{target.MostHealth})"));
    }

    /// <summary>A blow has hurt a creature, and it lives: it knows where that came from, flinches, and breaks off what its kind was about.</summary>
    private void Struck(Creature target, Vector3 from, bool flinches = true)
    {
        Hunter hunter = target.Hunter;
        bool passive = IsSpacePassive(target.Space);
        // It looks at once whether to turn on who did it (#12610).
        target.LooksAt = step;
        TellMind(target, new News(NewsKind.Hurt, target.HurtBy));
        // A blow wakes one at rest, and it knows where the player is (#10876); in an arena set to ignore the player it doesn't.
        if (!passive && target.Behavior.State is CreatureState.Resting or CreatureState.Searching or CreatureState.Idle)
        {
            target.Behavior = target.Behavior with { State = CreatureState.Alert };
            target.LastSeen = from;
        }

        if (flinches) hunter.HurtSeconds = Math.Max(ClipSeconds(hunter, WildlifeClipRole.Hurt), LeastHurtSeconds);
        if (passive) return;
        if (hunter.Kind.Hunt!.Tends) TenderStruck(target, hunter);
        if (hunter.Kind.Hunt.Fixture is not null) FixtureStruck(target, hunter);
        if (hunter.Kind.Hunt.Drinks is not null) DrinkerStruck(target, hunter);
        if (hunter.Kind.Hunt.Crawls is not null) CrawlerStruck(target, hunter);
    }

    /// <summary>Whether a creature hangs, falls, or holds a wall or ceiling, where no push along the floor moves it.</summary>
    private bool OffFloor(Creature creature) => BodyOffFloor(creature) > 0 || creature.Crawler is { Hold: not CrawlHold.Floor };

    /// <summary>Drives calm wandering targets inside passive combat arenas without alerting or attacking the player.</summary>
    private void TendPassiveWanderers(double elapsedSeconds)
    {
        if (spacePolicies.Count == 0 || elapsedSeconds <= 0d) return;

        foreach (Creature creature in about)
        {
            if (!creature.Awake
                || creature.Space is not CreatureSpace creatureSpace
                || !spacePolicies.TryGetValue(creatureSpace, out PassiveSpacePolicy? policy)
                || !policy.Passive)
                continue;
            if (policy.WanderMin is not Vector2 min || policy.WanderMax is not Vector2 max)
                continue;
            if (Rooted(creature) || Crawls(creature))
                continue;

            Stroll wander = creature.Stroll ??= new Stroll { PauseSeconds = 0.4 + (wanderRandom.NextDouble() * 1.4) };
            if (wander.PauseSeconds > 0d)
            {
                wander.PauseSeconds -= elapsedSeconds;
                creature.Behavior = creature.Behavior with { State = CreatureState.Idle, SearchUntilTick = -1 };
                creature.LastSeen = null;
                continue;
            }

            if (wander.Goal is not Vector2 goal || Vector2.Distance(creature.Position, goal) <= 1.25f)
            {
                if (wander.Goal is not null)
                {
                    // Arrived at wander waypoint — pause briefly before picking the next spot.
                    wander.Goal = null;
                    wander.PauseSeconds = 0.9 + (wanderRandom.NextDouble() * 1.6);
                    creature.Behavior = creature.Behavior with { State = CreatureState.Idle, SearchUntilTick = -1 };
                    creature.LastSeen = null;
                    continue;
                }

                float gx = float.Lerp(min.X, max.X, (float)wanderRandom.NextDouble());
                float gz = float.Lerp(min.Y, max.Y, (float)wanderRandom.NextDouble());
                wander.Goal = new Vector2(gx, gz);
                goal = wander.Goal.Value;
            }

            // Use Searching + LastSeen so CreatureModule.Route steers it through Engine collision navigation calmly.
            creature.LastSeen = new Vector3(goal.X, StandingAt(creature), goal.Y);
            creature.Behavior = creature.Behavior with { State = CreatureState.Searching, SearchUntilTick = step + 120 };
        }
    }

    private void ReleaseGonePolicies()
    {
        foreach (CreatureSpace space in spacePolicies.Keys.Where(s => s.Gone).ToArray())
            spacePolicies.Remove(space);
    }
}
