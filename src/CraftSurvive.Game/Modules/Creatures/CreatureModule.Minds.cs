using System.Globalization;
using System.Numerics;
using System.Text;
using CraftSurvive.Game.Modules.Actors;
using CraftSurvive.Game.Modules.Combat;
using CraftSurvive.Game.Modules.Debugging;
using CraftSurvive.Game.Modules.Player;
using CraftSurvive.Game.Modules.Rpg;
using CraftSurvive.Game.Modules.Wildlife;
using CraftSurvive.Game.Modules.World;
using Rusty.Engine;
using Rusty.Engine.Entities;
using RustyWorlds.Actors;
using RustyWorlds.Developing;
using RustyWorlds.Walking;

namespace CraftSurvive.Game.Modules.Creatures;

/// <summary>
/// RustyWorlds <see cref="Chooser{T}"/>, <see cref="ChoosingMind{T}"/>, <see cref="Minds"/>, and Developer Tools
/// <see cref="Inspector"/> / <see cref="IExplains"/> integration for hunting creatures (#13246).
/// </summary>
internal sealed partial class CreatureModule : IExplains
{
    private const float StepBackDistanceMetres = 2.0f;
    private const float GuardRoundDistanceMetres = 2.2f;
    private const float FlankRingHaltToleranceMetres = 0.05f;
    private const double GuardRoundRangeMultiplier = 2.5d;
    private const int MaxDeveloperCreatureRows = 24;
    private const int MaxMindsSummaryRows = 8;

    private readonly Dictionary<string, CreatureMindProfile> mindProfiles = [];
    private readonly Dictionary<int, Quarry> stepQuarries = [];
    private Minds? minds;
    private int? followedCreatureId;
    private Vector3 lastPlayerWorldFeet;
    private Vector2 estimatedPlayerVelocity;
    private bool hasLastPlayerFeet;

    /// <summary>Shared RustyWorlds <see cref="Minds"/> runner driving all creature <see cref="ChoosingMind{T}"/>s (#13246).</summary>
    internal Minds? Minds => started && actors.Started ? EnsureMinds() : null;

    /// <summary>Notifies awake creatures within <paramref name="radiusMetres"/> of a burning fuse or impending blast via <see cref="NewsKind.AboutToGoOff"/> (#13246).</summary>
    internal void NotifyBlastThreat(Vector3 worldPos, float radiusMetres)
    {
        if (!started || radiusMetres <= 0f) return;
        float radiusSq = radiusMetres * radiusMetres;
        foreach (Creature creature in about)
        {
            if (!creature.Awake || creature.HealthLeft <= 0 || creature.Mind is null) continue;
            Vector3 feet = Feet(creature);
            if (Vector3.DistanceSquared(feet, worldPos) > radiusSq) continue;
            TellMind(creature, new News(NewsKind.AboutToGoOff) { Where = worldPos });
        }
    }

    private void TellMind(Creature creature, in News news)
    {
        if (creature.Mind is not CreatureMind mind) return;
        mind.NotifyNews(in news);
        if (!creature.Hunter.Record.Passing && mind.ConsumePersistenceChange())
            actors.Changed();
    }

    private Minds EnsureMinds() => minds ??= new Minds(actors.Ledger, actors.Roster, new MindRulesAdapter(this));

    private CreatureMindProfile MindProfileFor(WildlifeKind kind)
    {
        if (mindProfiles.TryGetValue(kind.Id, out CreatureMindProfile? cached)) return cached;
        bool isConstruct = Wildlife?.IsRuinConstruct(kind) == true;
        return mindProfiles[kind.Id] = CreatureMindProfile.For(kind, isConstruct);
    }

    private void AttachMind(Creature creature, Actor actor, ActorOrigin origin)
    {
        CreatureMindProfile profile = MindProfileFor(creature.Hunter.Kind);
        uint seed = CreatureMind.DiceSeedFor(Seed, origin);
        CreatureMind mind = new(seed, profile, creature.TakesSides);
        if (actor.TryGet(out MindSave? saved))
            mind.RestoreMindSave(saved);
        creature.Mind = mind;
        creature.ChosenAct = mind.ChosenAct;
        creature.LastQuarryLookStep = step;
        actor.Add<IMind>(mind.ChoosingMind);
        actor.Add<IMindPersistence>(mind);
    }

    /// <summary>
    /// Updates <see cref="CreatureSight"/>, claims <see cref="MeleeCircle"/> turns, prepares every awake creature's
    /// <see cref="CreatureMoment"/>, and steps <see cref="Minds"/> so each creature's <see cref="ChoosingMind{T}"/>
    /// decides its tactical act for this update (#13246).
    /// </summary>
    private void DecideMinds(
        CreatureSpace? here,
        Vector3 playerWorld,
        Vector3 playerFeet,
        bool playerCanBeHit,
        HashSet<int> seeing,
        HashSet<int> alerted,
        double elapsedSeconds)
    {
        UpdateEstimatedPlayerVelocity(playerFeet, elapsedSeconds);
        stepQuarries.Clear();

        float dt = (float)Math.Max(0d, elapsedSeconds);
        bool passiveHere = IsSpacePassive(here);

        foreach (Creature creature in about)
        {
            if (!creature.Awake || creature.HealthLeft <= 0 || Frozen(creature)) continue;
            Hunter hunter = creature.Hunter;
            Quarry quarry = QuarryOf(creature, playerWorld, playerCanBeHit, seeing, alerted);
            stepQuarries[creature.Id] = quarry;

            bool rooted = Rooted(creature);
            bool crawls = Crawls(creature);
            bool passive = IsSpacePassive(creature.Space);

            bool staggered = Fighting?.IsCreatureStaggered(creature.Id, creature.Who) == true;
            if (!rooted && Fighting is not null && creature.Foe is null && creature.Space == here)
                Fighting.NoticeThreat(creature.Id, playerFeet, player.AimForward, Feet(creature), quarry.Clear, creature.Who);

            bool hasPressureTurn = true;
            if (!rooted && quarry.CanBeHit && Fighting is not null && creature.Foe is null)
            {
                int otherBiting = 0;
                for (int b = 0; b < about.Count; b++)
                {
                    Creature other = about[b];
                    if (other.Id != creature.Id && other.Awake && other.Foe is null && other.Hunter.BiteSeconds > 0)
                        otherBiting++;
                }

                if (otherBiting > 0 && !Fighting.HasCreatureTurn(
                    creature.Id,
                    MathF.Max(MinPressureLeadSeconds, (float)ClipSeconds(hunter, WildlifeClipRole.Bite)),
                    otherBiting,
                    actorId: creature.Who))
                {
                    hasPressureTurn = false;
                }
            }

            if (creature.Mind is not CreatureMind mind) continue;

            double distance = CreatureSimulation.PlanarDistance(creature.Position, quarry.At);
            double sightRange = creature.Kind.Tuning.SightRange * quarry.SightScale;
            double wakeRange = creature.Kind.Tuning.WakeRange * WakeShare(hunter, creature, quarry.At);
            bool inSightRange = quarry.Sensed && distance <= sightRange;
            bool resting = creature.Behavior.State == CreatureState.Resting;
            bool inWakeRange = !resting || (inSightRange && distance <= Math.Min(wakeRange, sightRange));
            bool wasCalm = creature.Behavior.State is CreatureState.Idle or CreatureState.Resting;
            bool searchingActive = !passive && !rooted && (
                (creature.Behavior.State is CreatureState.Alert or CreatureState.Pursuing or CreatureState.Attacking
                    && !inSightRange && creature.Kind.Tuning.SearchTicks > 0)
                || (creature.Behavior.State == CreatureState.Searching && step < creature.Behavior.SearchUntilTick));

            // Reaction-delayed body observation: only updates while the creature has a clear line to its quarry.
            if (!rooted && inSightRange && inWakeRange)
            {
                QuarryBody body = ObserveQuarryBody(creature, quarry);
                mind.ObserveQuarry(in body, quarry.Clear, dt);
            }
            else if (wasCalm && !inSightRange && !searchingActive)
            {
                mind.ClearSight();
                mind.ResetBackOff();
            }

            bool hasDedicatedDisplay = hunter.Kind.Hunt!.Display is not null;
            bool displayActive = hunter.ThreatSeconds > 0 && (hasDedicatedDisplay || distance > creature.Kind.ReachMetres);
            bool passiveStroll = passive && creature.Stroll?.Goal is not null;
            bool offFloor = hunter.Member.Lift > 0 && !hunter.Floats;
            bool crawlerCanBite = !crawls || CrawlerBites(creature);
            bool crawlerCanDrop = crawls && CrawlerCanDrop(creature, quarry.At);
            Vector2 quarryGround = new(quarry.At.X, quarry.At.Z);
            Vector2? packFlankTarget = !rooted && !crawls && !hunter.FlankBlocked && hunter.Kind.Hunt.Pack is { } pack
                ? HunterRules.Flank(creature.Position, quarryGround, hunter.Side, pack)
                : null;
            bool hasPackFlank = packFlankTarget is not null;
            Vector2? ringTarget = !rooted && !crawls && !hunter.RingBlocked && hunter.Side != 0
                ? RingTarget(creature, quarryGround)
                : null;
            bool hasRingPlace = ringTarget is not null;
            bool guardRoundAvailable = !rooted && !crawls && !hunter.Kind.Hunt.Tends && !hunter.Floats
                && (mind.Profile.Agile || mind.Profile.IsConstruct)
                && distance <= creature.Kind.ReachMetres * GuardRoundRangeMultiplier;

            string? displayReason = creature.Ring is not null ? "ringing its crest to call ruin hunters"
                : creature.Puff is not null ? "puffing spore cloud"
                : creature.Raising ? "raising crescent to drink player's lantern"
                : null;
            string? errandReason = creature.Errand is Errand err ? DescribeErrand(err.Why)
                : passiveStroll ? "wandering in passive arena"
                : rooted && creature.Fixture is { Phase: not FixturePhase.Resting } fx ? $"fixture {fx.Phase.ToString().ToLowerInvariant()}"
                : null;

            CreatureMoment moment = new(
                Resting: resting,
                Rests: creature.Kind.Tuning.Rests,
                WasCalm: wasCalm,
                Passive: passive || passiveHere && creature.Space == here,
                QuarrySensed: inSightRange,
                InWakeRange: inWakeRange,
                ClearLine: quarry.Clear,
                CanBeHit: quarry.CanBeHit,
                InReach: distance <= creature.Kind.ReachMetres,
                CooledDown: creature.Behavior.CooledDown(step, creature.Kind.Tuning),
                HasPressureTurn: hasPressureTurn,
                MeleeWaiting: meleeWaiting.Contains(creature.Id),
                Staggered: staggered,
                Biting: hunter.BiteSeconds > 0,
                OffFloor: offFloor,
                HasDedicatedDisplay: hasDedicatedDisplay,
                DisplayActive: displayActive,
                Threatened: hunter.Threatened,
                SearchingActive: searchingActive,
                HasErrand: creature.Errand is not null || passiveStroll,
                IsTender: hunter.Kind.Hunt.Tends,
                IsRooted: rooted,
                FixtureActive: rooted && creature.Fixture is { Phase: not FixturePhase.Resting },
                IsFogFoe: hunter.Floats,
                CrawlerCanBite: crawlerCanBite,
                CrawlerCanDrop: crawlerCanDrop,
                HasPackFlank: hasPackFlank,
                HasRingPlace: hasRingPlace,
                Agile: mind.Profile.Agile,
                IsConstruct: mind.Profile.IsConstruct,
                GuardRoundAvailable: guardRoundAvailable,
                Distance: (float)distance,
                Reach: (float)creature.Kind.ReachMetres,
                BackOffCount: mind.BackOffCount,
                Seen: mind.Sight.Seen,
                ErrandReason: errandReason,
                DisplayReason: displayReason);

            Vector2? plannedWaypoint = stepMeleeTurns.TryGetValue(creature.Id, out RustyWorlds.Walking.MeleeTurn plannedTurn)
                && plannedTurn.Kind == RustyWorlds.Walking.MeleeTurnKind.Wait
                ? new Vector2(plannedTurn.Point.X, plannedTurn.Point.Z)
                : packFlankTarget
                    ?? ringTarget
                    ?? (guardRoundAvailable && mind.Sight.Seen.Guarding ? GuardRoundWaypoint(creature, quarryGround) : creature.Waypoint);
            Vector3? waypointFeet = plannedWaypoint is Vector2 wp
                ? new Vector3(wp.X, StandingAt(creature), wp.Y)
                : null;
            CreatureWishContext wishCtx = new(
                QuarryActor: creature.Foe?.Who ?? actors.Player,
                QuarryFeet: quarry.At,
                WaypointFeet: waypointFeet,
                LastSeenFeet: creature.LastSeen,
                ErrandWhy: creature.Errand?.Why);

            mind.Prepare(in moment, in wishCtx);
        }

        if (actors.Started)
        {
            EnsureMinds().Step(dt);
            foreach (Creature creature in about)
            {
                if (creature.Awake && !creature.Hunter.Record.Passing && creature.Mind is CreatureMind mind && mind.ConsumePersistenceChange())
                    actors.Changed();
            }
        }
    }

    private void UpdateEstimatedPlayerVelocity(Vector3 playerFeet, double elapsedSeconds)
    {
        if (hasLastPlayerFeet && elapsedSeconds > 1e-4d)
        {
            Vector2 delta = new(playerFeet.X - lastPlayerWorldFeet.X, playerFeet.Z - lastPlayerWorldFeet.Z);
            estimatedPlayerVelocity = delta / (float)elapsedSeconds;
        }
        else if (!hasLastPlayerFeet)
        {
            estimatedPlayerVelocity = Vector2.Zero;
        }

        lastPlayerWorldFeet = playerFeet;
        hasLastPlayerFeet = true;
    }

    private QuarryBody ObserveQuarryBody(Creature creature, in Quarry quarry)
    {
        if (creature.Foe is Creature foe)
        {
            WildlifeMember foeMember = foe.Hunter.Member;
            QuarryArm foeArm = foe.Hunter.BiteSeconds > 0 ? QuarryArm.WindingUp
                : foe.Hunter.HurtSeconds > 0 ? QuarryArm.Open
                : QuarryArm.Still;
            QuarryFeet foeFeet = CreatureSight.ClassifyFeet(creature.Position, foe.Position, foeMember.Velocity);
            bool foeAway = CreatureSight.IsTurnedAway(creature.Position, foe.Position, WildlifeRules.Facing(foeMember.Yaw));
            return new QuarryBody(Guarding: false, foeArm, foeFeet, foeAway);
        }

        bool guarding = Fighting is not null && Fighting.PlayerGuard.IsUp;
        Doing? playerDoing = Fighting?.PlayerDoing;
        QuarryArm arm = playerDoing is null ? QuarryArm.Still
            : playerDoing.IsOpen || playerDoing.Is is DoingIs.Recovery or DoingIs.Flinch or DoingIs.Stagger ? QuarryArm.Open
            : playerDoing.Is is DoingIs.Warning or DoingIs.Committed or DoingIs.Strike ? QuarryArm.WindingUp
            : QuarryArm.Still;
        Vector2 playerVel = new(player.Velocity.X, player.Velocity.Z);
        if (playerVel.LengthSquared() < 1e-4f) playerVel = estimatedPlayerVelocity;
        Vector2 quarryPos = new(quarry.At.X, quarry.At.Z);
        QuarryFeet feet = CreatureSight.ClassifyFeet(creature.Position, quarryPos, playerVel);
        Vector2 playerFwd = new(player.AimForward.X, player.AimForward.Z);
        bool away = CreatureSight.IsTurnedAway(creature.Position, quarryPos, playerFwd);
        return new QuarryBody(guarding, arm, feet, away);
    }

    private bool CrawlerCanDrop(Creature creature, Vector3 quarryAt)
    {
        if (creature.Crawler is not Crawler crawler || creature.Hunter.Kind.Hunt!.Crawls is not WildlifeCrawling crawling)
            return false;
        double planar = CreatureSimulation.PlanarDistance(creature.Position, quarryAt);
        return crawler.Phase == CrawlPhase.Clinging
            && crawler.Hold == CrawlHold.Ceiling
            && crawler.RetreatLeft <= 0
            && planar <= crawling.DropMetres;
    }

    private Vector2? RingTarget(Creature creature, Vector2 quarryGround)
    {
        Hunter hunter = creature.Hunter;
        Creature? first = about.Find(other => other.Awake && other.Space == creature.Space && other.Hunter.Side == 0 && other.Foe == creature.Foe && other.Hunter.Record.Key == hunter.Record.Key);
        if (first is null) return null;
        Vector2 middle = creature.Foe?.Hunter.Member.Position ?? quarryGround;
        if (HunterRules.Ring(creature.Position, middle, first.Position, hunter.Side, hunter.Kind.Hunt!.Pack, creature.Kind.HaltDistanceMetres) is not Vector2 place)
            return null;
        if (creature.Foe is Creature foe)
            place += Vector2.Normalize(place - middle) * ExtentOf(foe, place - middle);
        return place;
    }

    /// <summary>Computes a step-back waypoint away from the quarry when <see cref="CreatureAct.StepBack"/> is chosen (#13246).</summary>
    private static Vector2 StepBackWaypoint(Creature creature, Vector2 quarryGround)
    {
        Vector2 away = creature.Position - quarryGround;
        Vector2 dir = away.LengthSquared() > 1e-6f ? Vector2.Normalize(away) : Vector2.UnitX;
        return creature.Position + (dir * StepBackDistanceMetres);
    }

    /// <summary>Computes a lateral strafe waypoint to circle around a guarding quarry when <see cref="CreatureAct.Flank"/> is chosen (#13246).</summary>
    private static Vector2 GuardRoundWaypoint(Creature creature, Vector2 quarryGround)
    {
        Vector2 toQuarry = quarryGround - creature.Position;
        if (toQuarry.LengthSquared() < 1e-6f) return creature.Position;
        Vector2 forward = Vector2.Normalize(toQuarry);
        float sign = creature.Hunter.Side < 0 || (creature.Hunter.Side == 0 && (creature.Id & 1) == 1) ? -1f : 1f;
        Vector2 lateral = new(-forward.Y * sign, forward.X * sign);
        return creature.Position + (lateral * GuardRoundDistanceMetres);
    }

    private static string DescribeErrand(string why) => why switch
    {
        "door" => "going to doorway to seal it",
        "sealing" => "growing membrane seal across doorway",
        "retreat" => "retreating after tender act",
        "flee" => "fleeing after puffing spores",
        "guard" => "returning to guard its parent",
        CircleErrand => "circling off in the mist",
        LoopErrand => "looping round quarry in the mist",
        GnawErrand => "gnawing the player's guideline",
        HoldErrand => "waiting in mist ambush",
        _ => $"on errand ({why})",
    };

    private void SenseForMind(ActorId who, Actor actor, List<Seen> others)
    {
        if (!actor.TryGet(out Creature? creature) || !creature.Awake || creature.HealthLeft <= 0) return;
        if (!stepQuarries.TryGetValue(creature.Id, out Quarry quarry) || !quarry.Sensed) return;
        ActorId target = creature.Foe?.Who ?? actors.Player;
        others.Add(new Seen(target, quarry.At, quarry.Clear, Attitude.Hostile, Fate.Alive));
    }

    private void CarryMindWish(ActorId who, Actor actor, in Wish wish, float seconds)
    {
        if (!actor.TryGet(out Creature? creature) || !creature.Awake || creature.HealthLeft <= 0 || Frozen(creature)) return;
        if (creature.Mind is not CreatureMind mind) return;

        CreatureAct previousAct = creature.ChosenAct;
        CreatureAct chosen = mind.ChosenAct;

        if (chosen == CreatureAct.StepBack && previousAct != CreatureAct.StepBack)
            mind.NoteBackedOff();

        creature.ChosenAct = chosen;
        creature.LastWish = wish;

        // Rooted fixtures still own their Alert/Idle state via TendFixture.
        if (Rooted(creature)) return;

        CreatureState? forced = ForcedState(creature) ?? ErrandState(creature);
        if (forced is CreatureState held)
        {
            creature.Behavior = creature.Behavior with { State = held };
            return;
        }

        double distance = stepQuarries.TryGetValue(creature.Id, out Quarry q)
            ? CreatureSimulation.PlanarDistance(creature.Position, q.At)
            : double.PositiveInfinity;
        BehaviorTuning tuning = creature.Kind.Tuning;

        creature.Behavior = chosen switch
        {
            CreatureAct.Rest => creature.Behavior with { State = CreatureState.Resting, SearchUntilTick = -1 },
            CreatureAct.Idle => creature.Behavior with { State = CreatureState.Idle, SearchUntilTick = -1 },
            CreatureAct.Search => creature.Behavior.State == CreatureState.Searching
                ? creature.Behavior
                : creature.Behavior with { State = CreatureState.Searching, SearchUntilTick = step + tuning.SearchTicks },
            CreatureAct.Tend => creature.Behavior with { State = CreatureState.Searching },
            _ when creature.Behavior.State == CreatureState.Resting =>
                creature.Behavior with { State = CreatureState.Alert, SearchUntilTick = -1 },
            CreatureAct.Display => creature.Behavior.State == CreatureState.Idle
                ? creature.Behavior with { State = CreatureState.Alert, SearchUntilTick = -1 }
                : distance <= tuning.AttackRange
                    ? creature.Behavior with { State = CreatureState.Attacking, SearchUntilTick = -1 }
                    : creature.Behavior with { State = CreatureState.Pursuing, SearchUntilTick = -1 },
            CreatureAct.Strike => creature.Behavior with { State = CreatureState.Attacking, SearchUntilTick = -1 },
            CreatureAct.Pursue or CreatureAct.HoldRing when distance <= tuning.AttackRange =>
                creature.Behavior with { State = CreatureState.Attacking, SearchUntilTick = -1 },
            CreatureAct.Flank when distance <= tuning.AttackRange && !mind.Sight.Seen.Guarding =>
                creature.Behavior with { State = CreatureState.Attacking, SearchUntilTick = -1 },
            _ => creature.Behavior with { State = CreatureState.Pursuing, SearchUntilTick = -1 },
        };
    }

    /// <summary>
    /// Executes physical movement and strike launch for one creature whose tactical state and final waypoint were
    /// resolved from <see cref="ChoosingMind{T}"/> before moving (#13246, R13246-1).
    /// </summary>
    private static CreatureStrike? StepMindDrivenCreature(
        Creature creature,
        in Quarry quarry,
        bool canStrikeQuarry,
        bool isMeleeWaiting,
        ProductStep time,
        Vector2 waypoint,
        Func<Creature, Vector2, double, double, Vector2> move)
    {
        CreatureKind kind = creature.Kind;
        double distance = CreatureSimulation.PlanarDistance(creature.Position, quarry.At);
        double travel = 0d;

        if (creature.Behavior.State is CreatureState.Pursuing or CreatureState.Attacking)
        {
            if (creature.ChosenAct == CreatureAct.Display && ForcedState(creature) is null)
            {
                travel = 0d;
            }
            else
            {
                Vector2 quarryGround = new(quarry.At.X, quarry.At.Z);
                bool manoeuvringInClose = creature.ChosenAct == CreatureAct.StepBack
                    || (creature.ChosenAct == CreatureAct.Flank
                        && distance <= kind.HaltDistanceMetres
                        && (creature.Mind?.Sight.Seen.Guarding == true
                            || Vector2.Distance(waypoint, quarryGround) >= kind.HaltDistanceMetres - FlankRingHaltToleranceMetres))
                    || (isMeleeWaiting
                        && Vector2.Distance(waypoint, quarryGround) > Math.Max(distance, kind.HaltDistanceMetres));
                if (manoeuvringInClose)
                {
                    Vector2 offset = waypoint - creature.Position;
                    double leg = offset.Length();
                    travel = Math.Min(kind.PursueSpeedMetresPerSecond * time.ElapsedSeconds, leg);
                }
                else if (distance > kind.HaltDistanceMetres)
                {
                    Vector2 offset = waypoint - creature.Position;
                    double leg = offset.Length();
                    travel = Math.Min(Math.Min(kind.PursueSpeedMetresPerSecond * time.ElapsedSeconds, distance - kind.HaltDistanceMetres), leg);
                }
            }
        }
        else if (creature.Behavior.State == CreatureState.Searching)
        {
            Vector2 offset = waypoint - creature.Position;
            double leg = offset.Length();
            travel = Math.Min(kind.PursueSpeedMetresPerSecond * CreatureSimulation.SearchPaceShare * time.ElapsedSeconds, leg);
        }

        if (time.ElapsedSeconds > 0d)
            creature.Position = move(creature, waypoint, travel, time.ElapsedSeconds);

        distance = CreatureSimulation.PlanarDistance(creature.Position, quarry.At);
        bool wantsStrike = creature.ChosenAct == CreatureAct.Strike || ForcedState(creature) == CreatureState.Attacking;
        if (!wantsStrike
            || !canStrikeQuarry
            || !quarry.Sensed
            || !creature.Behavior.CanAttack(time.Step, kind.Tuning)
            || distance > kind.ReachMetres)
        {
            return null;
        }

        creature.Behavior = creature.Behavior.AfterAttack(time.Step);
        return new CreatureStrike(creature.Id, kind.Attack);
    }

    /// <summary>Adapter bridging <see cref="CreatureModule"/> into RustyWorlds' <see cref="Minds"/> loop (#13246).</summary>
    private sealed class MindRulesAdapter(CreatureModule owner) : IMindRules
    {
        public void Sense(ActorId who, Actor actor, List<Seen> others) => owner.SenseForMind(who, actor, others);
        public void Carry(ActorId who, Actor actor, in Wish wish, float seconds) => owner.CarryMindWish(who, actor, in wish, seconds);
    }

    // ---------------------------------------------------------------- Developer Tools Inspector / Explain (#13246)

    /// <summary>Contributes live creature choice, quarry, sight, reaction-delay, and dice diagnostics to <see cref="Inspector"/>.</summary>
    public void Explain(Inspected of)
    {
        ArgumentNullException.ThrowIfNull(of);
        if (of.Actor?.TryGet(out Creature? creature) != true || creature is null) return;
        creature.Mind?.ExplainDetails(of, creature, lastSeeing.Contains(creature.Id), lastAlerted.Contains(creature.Id));
    }

    /// <summary>Creates a shared <see cref="Inspector"/> covering creatures, wildlife, and any extra explainers.</summary>
    internal Inspector CreateInspector(
        Func<ActorId, string>? nameOf = null,
        Func<double, string>? formatTime = null,
        IReadOnlyList<IExplains>? extraExplainers = null)
    {
        List<IExplains> explainers = [this];
        if (Wildlife is IExplains wildlifeExplains) explainers.Add(wildlifeExplains);
        if (Minds is Minds liveMinds) explainers.Add(liveMinds);
        if (extraExplainers is not null) explainers.AddRange(extraExplainers);
        return new Inspector(
            actors.Roster,
            actors.Ledger,
            nameOf ?? ActorNameForInspector,
            formatTime ?? (static s => string.Create(CultureInfo.InvariantCulture, $"{s:0.0}s")),
            () => actors.Player,
            explainers);
    }

    /// <summary>Human-readable actor name used by <see cref="Inspector"/> and <see cref="Minds.Follow"/>.</summary>
    internal string ActorNameForInspector(ActorId who)
    {
        if (who == actors.Player) return "player";
        if (about.Find(c => c.Who == who) is Creature creature)
            return $"{creature.Kind.Name}#{creature.Id}";
        if (actors.Roster.TryGet(who, out Actor? actor) && actor.TryGet(out WildlifeMember? member))
            return $"herd:{member.Name}";
        return actors.Ledger.OriginOf(who).Name;
    }

    /// <summary>Follows (or stops following) a creature's <see cref="Minds"/> decisions for Developer Tools <c>Explain</c> (#13246).</summary>
    internal bool FollowForExplain(int? creatureId)
    {
        followedCreatureId = creatureId;
        if (Minds is not Minds liveMinds) return false;
        if (creatureId is not int id || !TryGet(id, out Creature? creature))
        {
            liveMinds.Follow(null);
            return false;
        }

        liveMinds.Follow(creature.Who, ActorNameForInspector);
        return true;
    }

    /// <summary>Resolves an awake creature for <see cref="ObserverCamera"/> follow mode (<c>creature:&lt;id&gt;</c>, <c>#&lt;id&gt;</c>, <c>nearest-creature</c>, or kind substring).</summary>
    internal ObserverFollowTarget? FindFollowTarget(string query)
    {
        if (!started || string.IsNullOrWhiteSpace(query)) return null;
        string trimmed = query.Trim();
        Creature? match = null;

        if (trimmed.Equals("nearest-creature", StringComparison.OrdinalIgnoreCase))
        {
            Vector3 at = player.WorldPosition;
            match = about.Where(c => c.Awake).MinBy(c => CreatureSimulation.PlanarDistance(c.Position, at));
        }
        else if (trimmed.StartsWith("creature:", StringComparison.OrdinalIgnoreCase)
            && int.TryParse(trimmed[9..], NumberStyles.Integer, CultureInfo.InvariantCulture, out int prefixedId))
        {
            match = about.Find(c => c.Awake && c.Id == prefixedId);
        }
        else if (trimmed.StartsWith('#')
            && int.TryParse(trimmed[1..], NumberStyles.Integer, CultureInfo.InvariantCulture, out int hashId))
        {
            match = about.Find(c => c.Awake && c.Id == hashId);
        }
        else if (int.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out int numericId))
        {
            match = about.Find(c => c.Awake && c.Id == numericId);
        }
        else
        {
            match = about.FirstOrDefault(c => c.Awake
                && ($"{c.Kind.Name}#{c.Id}".Equals(trimmed, StringComparison.OrdinalIgnoreCase)
                    || c.Kind.Name.Contains(trimmed, StringComparison.OrdinalIgnoreCase)));
        }

        if (match is null) return null;
        FollowForExplain(match.Id);
        Vector3 focus = Feet(match) + (Vector3.UnitY * MathF.Max(0.8f, (float)match.Hunter.Kind.Body.HeightMetres * 0.6f));
        return new ObserverFollowTarget($"creature:{match.Id}", $"{match.Kind.Name}#{match.Id}", focus);
    }

    /// <summary>Live <see cref="Inspector"/> explanation for <c>craft.creature.explain &lt;which&gt;</c> (#13246).</summary>
    internal string ExplainReadout(string which)
    {
        if (!started || !actors.Started) return "creatures: not started";
        string token = string.IsNullOrWhiteSpace(which) || which == "-" ? "selected" : which.Trim();
        ActorId? target = null;

        if (token.Equals("selected", StringComparison.OrdinalIgnoreCase))
        {
            var chosen = Selected();
            if (chosen.Creature is Creature sel) target = sel.Who;
            else if (chosen.Herd && SelectedHerd is HerdPick herdPick && Wildlife?.ActorIdOf(herdPick) is ActorId herdWho) target = herdWho;
            else return chosen.Why;
        }
        else if (token.Equals("followed", StringComparison.OrdinalIgnoreCase) && followedCreatureId is int fid && TryGet(fid, out Creature? followed))
        {
            target = followed.Who;
        }
        else if (token.StartsWith("creature:", StringComparison.OrdinalIgnoreCase)
            && int.TryParse(token[9..], NumberStyles.Integer, CultureInfo.InvariantCulture, out int cid)
            && TryGet(cid, out Creature? byPrefix))
        {
            target = byPrefix.Who;
        }
        else if (int.TryParse(token, NumberStyles.Integer, CultureInfo.InvariantCulture, out int id) && TryGet(id, out Creature? byId))
        {
            target = byId.Who;
        }
        else if (token.Equals(Inspector.Nearest, StringComparison.OrdinalIgnoreCase) || token.Equals("nearest", StringComparison.OrdinalIgnoreCase))
        {
            Vector3 at = player.WorldPosition;
            Creature? near = about.Where(c => c.Awake).MinBy(c => CreatureSimulation.PlanarDistance(c.Position, at));
            if (near is not null) target = near.Who;
            else if (Wildlife?.NearestActorId(at) is ActorId nearWildlife) target = nearWildlife;
        }
        else
        {
            Inspector quick = CreateInspector();
            target = quick.Find(token);
        }

        if (target is not ActorId who)
            return $"no creature matching '{which}' (selected, followed, nearest, <id>, creature:<id>, or actor name)";

        return CreateInspector().Of(who).ToString();
    }

    /// <summary>Live explanation of the currently followed creature for the Developer Tools Observe panel (#13246).</summary>
    internal string FollowedExplainReadout()
    {
        if (!started || !actors.Started || followedCreatureId is not int id || !TryGet(id, out Creature? creature))
            return string.Empty;
        return CreateInspector().Of(creature.Who).ToString();
    }

    /// <summary>Snapshot of awake creatures for <see cref="WanderingDeveloperPages"/> Observe rows (#13246).</summary>
    internal IReadOnlyList<DeveloperCreatureRow> DeveloperCreatureRows(string? followedObserverId)
    {
        if (!started) return [];
        List<DeveloperCreatureRow> rows = [];
        Vector3 playerWorld = player.WorldPosition;
        foreach (Creature creature in about.Where(c => c.Awake)
            .OrderBy(c => CreatureSimulation.PlanarDistance(c.Position, playerWorld))
            .Take(MaxDeveloperCreatureRows))
        {
            string obsId = $"creature:{creature.Id}";
            bool isFollowed = followedObserverId is not null
                && string.Equals(followedObserverId, obsId, StringComparison.OrdinalIgnoreCase);
            string summary = creature.Mind?.ShortSummary() ?? creature.Behavior.State.ToString();
            rows.Add(new DeveloperCreatureRow(
                creature.Id,
                $"{creature.Kind.Name}#{creature.Id} · {creature.Behavior.State} ({creature.HealthLeft}/{creature.MostHealth} hp)",
                summary,
                isFollowed));
        }

        return rows;
    }

    /// <summary>Multi-line summary of live creature minds for the Developer Tools Minds page (#13246).</summary>
    internal string DeveloperMindsSummary()
    {
        if (!started) return "Creatures: not started";
        int awakeCount = about.Count(c => c.Awake);
        StringBuilder sb = new();
        sb.AppendLine(string.Create(CultureInfo.InvariantCulture,
            $"Awake creatures: {awakeCount} · Followed: {(followedCreatureId is int fid ? $"creature:{fid}" : "none")}"));
        foreach (Creature creature in about.Where(c => c.Awake).Take(MaxMindsSummaryRows))
        {
            string why = creature.Mind?.Chooser.Why() ?? "not yet evaluated";
            sb.AppendLine(string.Create(CultureInfo.InvariantCulture,
                $"#{creature.Id} {creature.Kind.Name} [{creature.Mind?.Chooser.Chosen?.Name ?? "none"}] — {why}"));
        }

        return sb.ToString().TrimEnd();
    }
}
