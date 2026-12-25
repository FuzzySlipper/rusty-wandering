using System.Globalization;
using System.Numerics;
using CraftSurvive.Game.Modules.Combat;
using CraftSurvive.Game.Modules.Feedback;
using CraftSurvive.Game.Modules.Rpg;
using CraftSurvive.Game.Modules.Wildlife;

namespace CraftSurvive.Game.Modules.Creatures;

internal sealed partial class CreatureModule : IStrikable
{
    private sealed class PassiveSpacePolicy(Vector2? wanderMin, Vector2? wanderMax, bool passive)
    {
        internal bool Passive { get; set; } = passive;
        internal Vector2? WanderMin { get; set; } = wanderMin;
        internal Vector2? WanderMax { get; set; } = wanderMax;
    }

    private sealed class WanderState
    {
        internal Vector2? Goal { get; set; }
        internal double PauseSeconds { get; set; }
    }

    private readonly Dictionary<CreatureSpace, PassiveSpacePolicy> spacePolicies = [];
    private readonly Dictionary<int, WanderState> wanderStates = [];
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
        foreach (Creature creature in roster.All.Where(c => c.Space == space))
        {
            creature.Waypoint = null;
            creature.Path = null;
            if (passive)
            {
                creature.Behavior = creature.Behavior with { State = CreatureState.Idle, SearchUntilTick = -1 };
                creature.LastSeen = null;
                if (hunters.TryGetValue(creature.Id, out Hunter? h))
                {
                    h.Blow = null;
                    h.BiteSeconds = 0;
                    h.ThreatSeconds = 0;
                }
            }
            else
            {
                wanderStates.Remove(creature.Id);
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
        roster.All.Count(c => c.Space == space);

    /// <summary>Removes all living creatures currently in <paramref name="space"/> (for combat arena respawn/clear buttons).</summary>
    internal int ClearSpace(CreatureSpace space)
    {
        ArgumentNullException.ThrowIfNull(space);
        int[] ids = [.. roster.All.Where(c => c.Space == space).Select(c => c.Id)];
        foreach (int id in ids)
        {
            DrinkerGone(id, killed: false);
            ForgetCrawler(id);
            ForgetHunter(id);
            director.Remove(id);
            wanderStates.Remove(id);
        }

        int removed = roster.Release(ids);
        presentation.Sync(roster);
        return removed;
    }

    /// <summary>What the player's last blow came to, for the readout.</summary>
    internal string LastStrike { get; set; } = "none";

    /// <summary>
    /// The creatures awake in the player's space that a blow could find (#12607), and what else of theirs can be struck there:
    /// the whole seals across doorways (#10961), and the wall of a shut bower the player is in (#10963).
    /// </summary>
    public void InReach(in StrikeReach reach, List<StrikeTarget> into)
    {
        if (!started || PlayerSpace is not CreatureSpace here) return;
        foreach (Creature creature in roster.All)
        {
            if (!creature.Awake || creature.Space != here) continue;
            if (BowerRound(creature, reach.Feet) is StrikeTarget wall)
            {
                into.Add(wall);
                continue;
            }

            (Vector3 chest, float lowest) = ChestOf(creature);
            into.Add(new StrikeTarget(creature, chest, lowest, blow => TakeBlow(creature, chest, blow))
            {
                Radius = hunters.TryGetValue(creature.Id, out Hunter? hunter) ? MathF.Max(LeastRadiusMetres, (float)hunter.Kind.Body.WidthMetres * RadiusShare) : BareRadiusMetres,
                Holds = player.Hazards.SeizedBy == creature.Id,
            });
        }

        foreach (DoorSeal seal in seals)
        {
            if (!seal.Whole || seal.Space != here) continue;
            (Vector3 low, Vector3 high) = TenderRules.SealBox(seal.Door);
            StrikeBox box = new(seal.Door.Floor, 0, high - low);
            into.Add(new StrikeTarget(seal, box.Met(reach.Eye, reach.Aim), seal.Door.Floor.Y, _ => CutSeal(seal)) { CanMiss = false, Bars = box });
        }
    }

    /// <summary>
    /// Where a blow lands on a creature, and the height of its lowest part: where its body is, on the floor, over it
    /// (R10877-2), or standing out from the wall or ceiling it holds (#10975).
    /// </summary>
    private (Vector3 Chest, float Lowest) ChestOf(Creature creature)
    {
        hunters.TryGetValue(creature.Id, out Hunter? hunter);
        float height = hunter is null ? BareHeightMetres : MathF.Max(LeastHeightMetres, (float)hunter.Kind.Body.HeightMetres);
        if (hunter?.Member.SurfaceFeet is Vector3 held)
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

    /// <summary>The body of a creature that no wildlife draws.</summary>
    private const float BareHeightMetres = 1.6f, BareRadiusMetres = 0.45f;

    /// <summary>A struck creature flinches at least this long.</summary>
    private const double LeastHurtSeconds = 0.28;

    /// <summary>A weapon that pushes less than this pushes nobody; one that does takes this long about it.</summary>
    private const float LeastPushMetres = 0.05f;

    private const double PushSeconds = 0.12;

    /// <summary>The player's blow falls on a creature.</summary>
    private StrikeTaken TakeBlow(Creature target, Vector3 chest, PlayerBlow blow)
    {
        hunters.TryGetValue(target.Id, out Hunter? hunter);
        string name = $"{hunter?.Kind.Id ?? target.Kind.Name}#{target.Id}";
        (CombatantState struck, AttackOutcome outcome) = EncounterResolutionRules.Strike(blow.Roll, blow.Attack, target.Combat, step);
        if (!outcome.Hit) return new StrikeTaken(false, false, $"missed #{target.Id}");

        target.Combat = struck;
        bool passive = IsSpacePassive(target.Space);
        // A blow wakes one at rest, and it knows where the player is (#10876); in an arena set to ignore the player it doesn't.
        if (!passive && target.Behavior.State is CreatureState.Resting or CreatureState.Searching or CreatureState.Idle && !struck.IsDown)
        {
            target.Behavior = target.Behavior with { State = CreatureState.Alert };
            target.LastSeen = player.WorldFeetPosition;
        }

        if (hunter is not null)
        {
            hunter.HurtSeconds = Math.Max(ClipSeconds(hunter, WildlifeClipRole.Hurt), LeastHurtSeconds);
            if (!passive && !struck.IsDown)
            {
                if (hunter.Kind.Hunt!.Tends) TenderStruck(target, hunter);
                if (hunter.Kind.Hunt.Fixture is not null) FixtureStruck(target, hunter);
                if (hunter.Kind.Hunt.Drinks is not null) DrinkerStruck(target, hunter);
                if (hunter.Kind.Hunt.Crawls is not null) CrawlerStruck(target, hunter);
            }
        }

        // It is pushed the way the weapon went, as far as the walls let it, unless it is rooted, hangs or climbs.
        Vector2 push = new(blow.Aim.X, blow.Aim.Z);
        if (!struck.IsDown && blow.Weapon.KnockbackMetres > LeastPushMetres && push != Vector2.Zero && !Rooted(target, out _) && !OffFloor(target))
            target.Position = MoveBody(target, target.Position + (Vector2.Normalize(push) * blow.Weapon.KnockbackMetres), blow.Weapon.KnockbackMetres, PushSeconds);

        cues.RaiseAt(struck.IsDown ? Cue.Defeat : Cue.Strike, SpaceOf(target).ToLocal(chest));
        if (!struck.IsDown)
        {
            return new StrikeTaken(true, false, string.Create(CultureInfo.InvariantCulture,
                $"hit {name} for {outcome.Damage}{(outcome.Critical ? "!" : "")} ({struck.Health}/{struck.MaximumHealth})"));
        }

        // A carrier killed (#10966) gives back the light it drank.
        DrinkerGone(target.Id, killed: true);
        ForgetCrawler(target.Id);
        wanderStates.Remove(target.Id);
        string pay = "";
        if (hunters.Remove(target.Id, out Hunter? fallen))
        {
            Unhunted(fallen.Record);
            pay = Wildlife!.HunterFell(fallen, StandingAt(target), SpaceOf(target), blow.Weapon.Id);
        }

        roster.Remove(target.Id);
        director.Remove(target.Id);
        presentation.Sync(roster);
        // A fixture killed (#10963) lets go of the player, leaves no wall, and is forgotten.
        if (fallen is not null) ForgetFixture(fallen);
        else DropGoneFixtures();
        defeated++;
        lastDefeated = target;
        return new StrikeTaken(true, true, string.Create(CultureInfo.InvariantCulture, $"defeated {name} for {outcome.Damage}{(pay.Length > 0 ? $"; {pay}" : "")}"));
    }

    /// <summary>Whether a creature hangs, falls, or holds a wall or ceiling, where no push along the floor moves it.</summary>
    private bool OffFloor(Creature creature) => BodyOffFloor(creature) > 0 || (crawlers.TryGetValue(creature.Id, out Crawler? crawler) && crawler.Hold != CrawlHold.Floor);

    /// <summary>Drives calm wandering targets inside passive combat arenas without alerting or attacking the player.</summary>
    private void TendPassiveWanderers(double elapsedSeconds)
    {
        if (spacePolicies.Count == 0 || elapsedSeconds <= 0d) return;

        foreach (Creature creature in roster.All)
        {
            if (!creature.Awake
                || creature.Space is not CreatureSpace creatureSpace
                || !spacePolicies.TryGetValue(creatureSpace, out PassiveSpacePolicy? policy)
                || !policy.Passive)
                continue;
            if (policy.WanderMin is not Vector2 min || policy.WanderMax is not Vector2 max)
                continue;
            if (Rooted(creature, out _) || Crawls(creature))
                continue;

            if (!wanderStates.TryGetValue(creature.Id, out WanderState? wander))
            {
                wander = new WanderState { PauseSeconds = 0.4 + (wanderRandom.NextDouble() * 1.4) };
                wanderStates[creature.Id] = wander;
            }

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
