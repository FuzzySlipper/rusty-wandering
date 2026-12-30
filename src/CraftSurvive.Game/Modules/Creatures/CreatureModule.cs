using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Numerics;
using System.Text;
using CraftSurvive.Game.Modules.Actors;
using CraftSurvive.Game.Modules.Combat;
using CraftSurvive.Game.Modules.Feedback;
using CraftSurvive.Game.Modules.Noticing;
using CraftSurvive.Game.Modules.Player;
using CraftSurvive.Game.Modules.Rpg;
using CraftSurvive.Game.Modules.Terrain;
using CraftSurvive.Game.Modules.Wildlife;
using CraftSurvive.Game.Modules.World;
using Rusty.Engine;
using Rusty.Engine.Entities;
using RustyWorlds.Actors;
using RustyWorlds.Walking;
using VoxelAddress = CraftSurvive.Game.Modules.Terrain.VoxelAddress;

namespace CraftSurvive.Game.Modules.Creatures;

/// <summary>
/// The animals that hunt, in the running product. Each update wakes the creatures whose ground is resident and
/// lets the rest lie dormant, reads the player and the Engine's perception, routes pursuers along
/// the Engine's navigation, decides every awake creature's step through
/// <see cref="CreatureSimulation"/>, strikes the player, and sends home those the player has left far behind.
///
/// Each is an actor (#12608): who it is, whether it is here, how hurt it is and what killed it are the actors' to know
/// (<see cref="GameActors"/>). A creature is the part of it that these rules move. World positions reach the Engine only
/// through each creature's <see cref="CreatureSpace"/>.
/// </summary>
internal sealed partial class CreatureModule : IProductModule
{
    /// <summary>Each travel ambush is its own wilderness region, numbered from here.</summary>
    private const long AmbushRegionBase = 1000;
    /// <summary>An ambush gives up on creatures it cannot place in about ten seconds of looking.</summary>
    private const long AmbushPatienceSteps = 600;
    /// <summary>How long the pending ambush has looked for places. Time on the map, where creatures stand still, is none of it (#12752).</summary>
    private long ambushLooked;
    private long ambushes;
    private readonly RoutingTimes routing = new();
    /// <summary>The columns a pending ambush has found no way from to its goal.</summary>
    private readonly HashSet<Vector2> ambushRefused = [];
    /// <summary>Where one of them can stand by the player, and the ground and the player's cell that is so for (#12752). It takes long to find, and holds until either changes.</summary>
    private Vector3? ambushGoal;
    private (long Grid, (long X, long Y, long Z) Cell)? ambushGoalFor;
    /// <summary>The columns a pending ambush has filled so far, across updates.</summary>
    private readonly List<(long X, long Z)> ambushColumns = [];
    private int ambushWaiting, ambushPlaced;
    /// <summary>Those an ambush has placed that are still after the player.</summary>
    private readonly List<Creature> ambushers = [];

    /// <summary>Eye height above the ground, where a creature perceives from.</summary>
    private const float EyeHeightMetres = 1.5f;

    /// <summary>Height above the ground where a blow on a creature is seen landing.</summary>
    private const float StruckHeightMetres = 0.8f;

    /// <summary>Creatures stand in the middle of a cell, never on the corner four columns share.</summary>
    private const float CellCentre = 0.5f;

    /// <summary>A creature looks in every direction: a facing cosine of -1 excludes nothing.</summary>
    private const double AllAroundFacingCosine = -1.0;

    private const double FullEvidence = 1.0;

    /// <summary>How close a pursuer comes to a path cell's centre before heading for the next.</summary>
    private const float WaypointArrivalMetres = 0.5f;

    /// <summary>A path is asked for again once the player is this far from where it led (a few cells).</summary>
    private const float ReplanMetres = 3f;

    /// <summary>A pursuer that has meant to walk and not closed on its waypoint for this many steps is stuck and asks again.</summary>
    private const int StuckSteps = 30;

    /// <summary>Closing by less than this per step is not progress.</summary>
    private const float ProgressMetres = 0.01f;

    /// <summary>After a failed route a pursuer waits this many steps, doubling with each failure up to the cap.</summary>
    private const long FirstBackoffSteps = 30;
    private const long MaximumBackoffSteps = 480;

    /// <summary>An ambush tests at most this many candidate columns per update, each with this search budget.</summary>
    private const int AmbushChecksPerUpdate = 3;
    private const uint AmbushVisitedCells = 512;

    private readonly IEngineContext engine;
    private readonly TerrainWorld terrain;
    private readonly PlayerController player;
    private readonly GameActors actors;

    /// <summary>The creatures here, alive, in the order they came.</summary>
    private readonly List<Creature> about = [];

    /// <summary>How many may be about at once, and when one that was left behind goes home.</summary>
    private static readonly EncounterPolicy Policy = EncounterPolicy.Default;

    /// <summary>The walking session as a space (#10876): the overworld and the caves under it.</summary>
    private readonly WalkingCreatureSpace walking;

    /// <summary>
    /// Each space's navigation per body capsule (#10925), made when a creature of that size first routes there: each on a
    /// grid of its own in the space's session, so a large hunter's grid does not coarsen a player-sized one's.
    /// </summary>
    private readonly Dictionary<(CreatureSpace Space, float Radius, float Height), CreatureNavigation> navigations = [];

    /// <summary>The grid id the next body's navigation takes in each space.</summary>
    private readonly Dictionary<CreatureSpace, ulong> nextGrid = [];

    /// <summary>Each hunter kind's capsule, as its body steps and its grid routes.</summary>
    private readonly Dictionary<string, CharacterControllerConfig> capsules = [];
    private int nextId = 1;
    private long step;
    private int defeated;
    private int spawnRefusals;
    private int released;
    private bool started;
    private string perceptionStatus = "unasked";
    private string lastEvent = "not started";
    private string lastFailure = "none";

    /// <summary>Hostile creatures see this much further by night: the dark belongs to them.</summary>
    internal const double NightSightFactor = 1.5;

    private readonly Func<bool> isNight;
    private readonly Cues cues;

    internal CreatureModule(IEngineContext engine, GameActors actors, TerrainWorld terrain, PlayerController player, WalkingCreatureSpace walking, Func<bool> isNight, Cues cues)
    {
        this.walking = walking ?? throw new ArgumentNullException(nameof(walking));
        this.cues = cues ?? throw new ArgumentNullException(nameof(cues));
        this.isNight = isNight ?? throw new ArgumentNullException(nameof(isNight));
        this.engine = engine ?? throw new ArgumentNullException(nameof(engine));
        this.actors = actors ?? throw new ArgumentNullException(nameof(actors));
        this.terrain = terrain ?? throw new ArgumentNullException(nameof(terrain));
        this.player = player ?? throw new ArgumentNullException(nameof(player));
        capsule = CreatureBody.Capsule(engine.Spatial.DefaultCharacterControllerConfig());
        // A body's step carries session-local positions; when the space's origin moves, each is set down afresh from where it stands.
        walking.Rebased += () =>
        {
            foreach (Creature creature in about.Where(creature => creature.Space == walking)) creature.Body = null;
        };
        actors.Died += (_, actor) =>
        {
            if (actor.TryGet(out Creature? creature))
            {
                Fighting?.ReleaseCreature(creature.Id, creature.Who, clearPending: true);
                Noticing?.ForgetHolder(WanderingNoticingIds.CreatureId(creature.Id));
                feelings.Forget(ActorNameForInspector(creature.Who), actors.Started ? actors.Roster.Now : 0d);
                herdDefenseCooldowns.Remove(creature.Id);
                Fell(creature);
            }
        };
        actors.Left += (_, actor) =>
        {
            if (actor.TryGet(out Creature? creature) && about.Remove(creature))
            {
                Fighting?.ReleaseCreature(creature.Id, creature.Who, clearPending: true);
                Noticing?.ForgetHolder(WanderingNoticingIds.CreatureId(creature.Id));
                feelings.Forget(ActorNameForInspector(creature.Who), actors.Started ? actors.Roster.Now : 0d);
                herdDefenseCooldowns.Remove(creature.Id);
                LoseFoe(creature);
            }
        };
    }

    /// <summary>The creature capsule navigation routes and its body steps as (#9737), and each kind's at its pace.</summary>
    private readonly CharacterControllerConfig capsule;
    private readonly Dictionary<CreatureKind, CharacterControllerConfig> bodies = [];
    private int bodiesStepped, bodiesRefused;

    /// <summary>
    /// Moves a creature's body toward its waypoint by at most some metres (#9737): the Engine's character step
    /// carries its capsule against the walking session's collision, so it stops at what it meets, and its feet
    /// come from the step. A body the Engine refuses, lodged in collision, stays put; not closing on its
    /// waypoint, it is soon found stuck and routed again. A body asked for no metres is still stepped, so it
    /// falls when what it stood on goes; a creature that has not walked has no body, and <see cref="Follow"/> keeps it.
    /// </summary>
    private Vector2 MoveBody(Creature creature, Vector2 waypoint, double travel, double seconds) =>
        MoveBody(creature, waypoint, travel, seconds, forcedPush: false);

    private Vector2 MoveBody(Creature creature, Vector2 waypoint, double travel, double seconds, bool forcedPush)
    {
        // A hostile animal stands to show its threat or bite, though its body still falls; external knockback still pushes it.
        Hunter hunter = creature.Hunter;
        if (!forcedPush && hunter.Holding) travel = 0;
        if (travel <= 0 && creature.Body is null) return creature.Position;
        if (!bodies.TryGetValue(creature.Kind, out CharacterControllerConfig config))
            bodies[creature.Kind] = config = CreatureBody.Configure(BodyOf(hunter.Kind), (float)creature.Kind.PursueSpeedMetresPerSecond);
        CreatureBodyState body = creature.Body ?? Placed(creature, config);
        CreatureSpace space = SpaceOf(creature);
        Vector3 toward = space.ToLocal(waypoint.X, 0, waypoint.Y);
        bodiesStepped++;
        if (CreatureBody.Step(engine.Spatial, space.Session, body, config, new Vector2(toward.X, toward.Z), travel, seconds, creature.NextBodySequence, Barriers(space.Session).ToArray())
            is not CreatureBodyState moved)
        {
            bodiesRefused++;
            creature.Body = body;
            return creature.Position;
        }

        Vector3 feet = space.ToWorld(CreatureBody.FeetUnder(moved.Centre, config));
        // A fog foe in the mist never swims out of it (#10985): a step that would leave it is not taken.
        if (!MayStep(hunter, creature.Position, StandingAt(creature), feet))
        {
            creature.Body = body;
            return creature.Position;
        }

        creature.Body = moved;
        creature.Feet = feet.Y;
        return new Vector2(feet.X, feet.Z);
    }

    /// <summary>A body standing where the creature stands now.</summary>
    private CreatureBodyState Placed(Creature creature, CharacterControllerConfig config)
    {
        Vector3 centre = CreatureBody.CentreOver(SpaceOf(creature).ToLocal(creature.Position.X, StandingAt(creature), creature.Position.Y), config);
        return new CreatureBodyState(centre, CreatureBody.AtRest(centre));
    }

    private CreatureSpace? PlayerSpace => actors.PlayerSpace;

    /// <summary>The space a creature lives in. Every creature the module places is given one.</summary>
    private CreatureSpace SpaceOf(Creature creature) => creature.Space as CreatureSpace ?? walking;

    /// <summary>A space's navigation for player-sized bodies: what readouts and diagnosis of a point use.</summary>
    private CreatureNavigation NavigationIn(CreatureSpace space) => NavigationIn(space, capsule);

    /// <summary>A space's navigation for a body's capsule, made the first time a body of that size routes there.</summary>
    private CreatureNavigation NavigationIn(CreatureSpace space, CharacterControllerConfig body)
    {
        (CreatureSpace, float, float) key = (space, body.Shape.Radius, body.Shape.StandingHeight);
        if (navigations.TryGetValue(key, out CreatureNavigation? found)) return found;
        ulong grid = nextGrid.TryGetValue(space, out ulong next) ? next : FirstGridId;
        nextGrid[space] = grid + 1;
        // Whole seals (#10961) close their doorways' cells on every grid in their space.
        return navigations[key] = new CreatureNavigation(engine, space, body, grid) { Closures = cell => SealedCells(space, cell) };
    }

    /// <summary>
    /// Publishes a grid about the player if it is stale (#10925): one never published goes at once, but of those published
    /// before, one republishes an update, so several body sizes' grids do not all derive in one frame. A grid waiting its
    /// turn still answers from where it was published.
    /// </summary>
    private void Publish(CreatureNavigation navigation, Vector3 playerFeet)
    {
        if (!navigation.Stale(playerFeet)) return;
        if (navigation.Published)
        {
            if (republishedAt == step) return;
            republishedAt = step;
        }

        navigation.EnsurePublished(playerFeet);
    }

    /// <summary>The update a grid last republished in.</summary>
    private long republishedAt = -1;

    /// <summary>The first grid a space's creatures route on; each further body size takes the next.</summary>
    private const ulong FirstGridId = 1UL;

    /// <summary>The navigation a creature routes on: its own space's, for its own body (#10925).</summary>
    private CreatureNavigation NavigationOf(Creature creature) => NavigationIn(SpaceOf(creature), CapsuleOf(creature));

    private CharacterControllerConfig CapsuleOf(Creature creature) => BodyOf(creature.Hunter.Kind);

    /// <summary>The navigations of a space, every body size routed there so far.</summary>
    private IEnumerable<CreatureNavigation> NavigationsIn(CreatureSpace space) =>
        navigations.Where(entry => entry.Key.Space == space).Select(entry => entry.Value).OrderBy(navigation => navigation.GridId);

    /// <summary>Creatures of a space that has been let go go with it; so does the space's navigation.</summary>
    private void ReleaseGone()
    {
        SendHome([.. about.Where(creature => SpaceOf(creature).Gone)]);
        foreach ((CreatureSpace, float, float) key in navigations.Keys.Where(key => key.Space.Gone).ToArray()) navigations.Remove(key);
        foreach (CreatureSpace space in nextGrid.Keys.Where(space => space.Gone).ToArray()) nextGrid.Remove(space);
        ReleaseGonePolicies();
    }

    /// <summary>The navigation of the space the player is in (the walking session's when that space holds no creatures), for readouts.</summary>
    private CreatureNavigation NavigationHere => NavigationIn(PlayerSpace ?? walking);

    /// <summary>The awake creatures within a distance of a world point: each one's id and where its feet stand (world metres).</summary>
    internal IEnumerable<(int Id, Vector3 Feet)> AwakeWithin(Vector3 world, double metres) => about
        .Where(creature => creature.Awake && CreatureSimulation.PlanarDistance(creature.Position, world) <= metres)
        .Select(creature => (creature.Id, new Vector3(creature.Position.X, StandingAt(creature), creature.Position.Y)));

    /// <summary>
    /// Live walking-space creature bodies within <paramref name="metres"/> of <paramref name="world"/> (#13108 R13108-3),
    /// reported with their real capsule radius and standing height for doorway crowd checks.
    /// </summary>
    internal IEnumerable<(int Id, Vector3 WorldFeet, float Radius, float Height)> WalkingBodiesWithin(Vector3 world, double metres)
    {
        foreach (Creature creature in about)
        {
            if (!creature.Awake || creature.HealthLeft <= 0 || SpaceOf(creature) != walking) continue;
            if (CreatureSimulation.PlanarDistance(creature.Position, world) > metres) continue;
            CharacterControllerConfig body = CapsuleOf(creature);
            yield return (creature.Id, new Vector3(creature.Position.X, StandingAt(creature), creature.Position.Y), body.Shape.Radius, body.Shape.StandingHeight);
        }
    }

    /// <summary>How many points along its body an awake creature stirs a mist at (#10993): its head, middle and tail.</summary>
    internal const int BodyPoints = 3;

    /// <summary>The head and tail points lie this share of the body's length either side of its middle.</summary>
    private const float BodyPointReach = 0.35f;

    /// <summary>
    /// Where along their bodies awake creatures within some metres are (#10993): for each, its head, middle and tail at the
    /// height of its body's middle (a fog foe's over its lift), keyed by its id and the point. A long body passing through
    /// a sump's mist stirs it along its whole length, not at one place.
    /// </summary>
    internal IEnumerable<(int Key, Vector3 At)> BodyPointsWithin(Vector3 world, double metres)
    {
        foreach (Creature creature in about)
        {
            if (!creature.Awake || CreatureSimulation.PlanarDistance(creature.Position, world) > metres) continue;
            float floor = StandingAt(creature);
            Hunter hunter = creature.Hunter;
            WildlifeMember member = hunter.Member;
            float middle = floor + member.Lift + ((float)hunter.Kind.Body.HeightMetres / 2f);
            // A creature's yaw 0 faces -z.
            Vector2 forward = new(MathF.Sin(member.Yaw), -MathF.Cos(member.Yaw));
            float reach = (float)hunter.Kind.Body.LengthMetres * member.Size * BodyPointReach;
            for (int k = 0; k < BodyPoints; k++)
            {
                Vector2 at = member.Position + (forward * reach * (1 - k));
                yield return ((creature.Id * BodyPoints) + k, new Vector3(at.X, middle, at.Y));
            }
        }
    }

    /// <summary>How far the nearest awake hostile creature stands from a point, in metres, or infinity when none is awake.</summary>
    internal double NearestAwakeHostileMetres(Vector3 world) => about
        .Where(creature => creature.Awake && creature.Kind.Tuning.Disposition == CreatureDisposition.Hostile)
        .Select(creature => CreatureSimulation.PlanarDistance(creature.Position, world))
        .DefaultIfEmpty(double.PositiveInfinity)
        .Min();

    /// <summary>How much further than its kind's sight a creature sees now: further for hostiles at night.</summary>
    /// <summary>
    /// Batched smoke sight filter (#12436, R12436-2): removes sighted observers unless at least one sightline
    /// that passed solid-geometry occlusion (<see cref="SightLineMask"/>) also passes smoke transmittance
    /// (<see cref="PowderSmokeRules.SightHiddenBelow"/>) through outdoor or indoor smoke.
    /// </summary>
    internal Action<SpatialSession, bool, IReadOnlyList<(int Id, Vector3 EyeLocal, SightLineMask ClearLines)>, Vector3, Vector3, HashSet<int>>? FilterSeeingBySmoke { get; set; }

    /// <summary>
    /// Single-line smoke sight test (#12436): returns true when outdoor or indoor smoke hides <c>toLocal</c> from <c>fromLocal</c>.
    /// </summary>
    internal Func<SpatialSession, bool, Vector3, Vector3, bool>? SmokeBlocksSight { get; set; }

    private readonly Dictionary<int, SightLineMask> visibleSightLines = [];
    private readonly List<(int Id, Vector3 EyeLocal, SightLineMask ClearLines)> smokeSightObservers = [];

    private double SightScale(Creature creature) =>
        isNight() && creature.Kind.Tuning.Disposition == CreatureDisposition.Hostile ? NightSightFactor : 1d;

    /// <summary>Whether a creature is near enough to the player for its own sight to reach, as the behaviour rules judge it.</summary>
    private bool InOwnSight(Creature creature, Vector3 playerWorld) =>
        CreatureSimulation.PlanarDistance(creature.Position, playerWorld) <= creature.Kind.Tuning.SightRange * SightScale(creature);

    /// <summary>
    /// The same, for this update: a pack animal called in by another comes from as far as the call carries, and a hunter drawn
    /// to a marked player (#10971) from wherever it was drawn.
    /// </summary>
    private double SightScale(Creature creature, HashSet<int> alerted) =>
        alerted.Contains(creature.Id) && creature.Drawn
            ? Math.Max(SightScale(creature), DrawnSightMetres / creature.Kind.Tuning.SightRange)
            : alerted.Contains(creature.Id) && packAlarms.ContainsKey(creature.Hunter.Record.Key)
            ? Math.Max(SightScale(creature), creature.Hunter.Kind.Hunt!.Pack!.AlarmMetres / creature.Kind.Tuning.SightRange)
            : SightScale(creature);

    public void Start()
    {
        if (started)
        {
            return;
        }

        started = true;
        lastEvent = "started";
    }

    public void Update(ProductStep time)
    {
        if (!started)
        {
            return;
        }

        step = time.Step;
        // Each creature lives in its space (#10876, Do 2): awake while that space is live and its floor loaded, asleep with it
        // otherwise, whichever space the player is in; a space let go takes its creatures with it.
        ReleaseGone();
        CreatureSpace? here = PlayerSpace;
        Vector3 playerWorld = player.WorldPosition;
        bool slept = false;
        bool woke = false;
        bool wokeRestored = false;
        foreach (Creature creature in about)
        {
            bool awake = CreatureSpaceRules.Awake(creature.Space, Feet(creature));
            if (awake == creature.Awake) continue;
            creature.Awake = awake;
            if (awake)
            {
                actors.Roster.Wake(creature.Who);
                woke = true;
                if (Fighting?.HasPendingRestoreFor(creature.Who) == true)
                    wokeRestored = true;
                continue;
            }

            actors.Roster.Sleep(creature.Who);
            Fighting?.ReleaseCreature(creature.Id, creature.Who);
            creature.BreakOff();
            slept = true;
        }

        // One that falls asleep lets go now of what it had hold of, before anyone else moves.
        // One that wakes joins Roster.Awake now so Minds and Doing -> Strikes bind before this update acts (#13182 R13182-1, #13246).
        if (slept || woke || wokeRestored) actors.Roster.Step(actors.Roster.Now);
        if (wokeRestored && Fighting is not null)
            Fighting.BindPendingActors();

        // Fog foes hear what the player does (#10985), and a resting one wakes to it.
        // The player's noises are taken every update, so none waits to be heard by a foe that comes later.
        Listen(player.WorldFeetPosition, here, time.ElapsedSeconds);
        long routingStarted = System.Diagnostics.Stopwatch.GetTimestamp();
        long queriesBefore = here is null ? 0 : NavigationsIn(here).Sum(navigation => navigation.Queries);
        FollowAmbushers(playerWorld);
        if (here == walking) CloseAmbush(time.AdmittedSteps);
        // While the test aid hides the player (#10878) or the space is in passive combat-arena mode, nothing sees them.
        visibleSightLines.Clear();
        bool hiddenFromCreatures = here is null || step < unseenUntil || IsSpacePassive(here);
        HashSet<int> seeing;
        if (hiddenFromCreatures)
        {
            seeing = [];
        }
        else if (Noticing is not null)
        {
            // Shared Rusty Worlds Noticing drives sighted hunter acquisition and suspicion (#13112 R13112-1):
            // weather (rain/snow/fog), smoke, light, crouch, speed, seals, downwind wake range, and
            // WorldBarriers walls/shut doors all decide Awareness; direct clear-line checks preserve
            // instant loss-of-sight search, fog-foe bite lines, and rooted puzzle fixtures.
            seeing = SenseFromNoticing(here!);
        }
        else
        {
            seeing = Sense(playerWorld, here!);
            // A whole seal (#10961) hides those on its far side.
            if (seals.Count > 0) seeing.RemoveWhere(id => TryGet(id, out Creature? seen) && SealedOff(seen, player.WorldFeetPosition));
        }
        // Fog foes sense by what they hear, not by sight (#10985), and only while the player is in the mist with them.
        fogClear.Clear();
        if (!hiddenFromCreatures && about.Exists(creature => creature.Hunter.Floats)) SenseFog(seeing, player.WorldFeetPosition);
        // Black-powder smoke (outdoors) and indoor smoke (rooms/caves) hide the player from sighted hunters (#12436, R12436-2).
        // When shared Noticing is bound, WanderingNoticingModule.Sees already incorporates smokeVisibility.
        if (Noticing is null && here is not null && seeing.Count > 0 && FilterSeeingBySmoke is not null)
        {
            smokeSightObservers.Clear();
            foreach (int id in seeing)
            {
                if (TryGet(id, out Creature? seen) && !seen.Hunter.Floats
                    && visibleSightLines.TryGetValue(id, out SightLineMask clearLines)
                    && clearLines != SightLineMask.None)
                {
                    Vector3 eye = CrawlerEye(seen) ?? here.ToLocal(seen.Position.X, StandingAt(seen) + EyeHeightMetres, seen.Position.Y);
                    smokeSightObservers.Add((id, eye, clearLines));
                }
            }

            if (smokeSightObservers.Count > 0)
            {
                FilterSeeingBySmoke(
                    here.Session,
                    here == walking,
                    smokeSightObservers,
                    here.ToLocal(playerWorld),
                    here.ToLocal(player.WorldEyePosition),
                    seeing);
            }
        }
        // A pack hunts as one: what one sees they all come for, though a bite still needs its own sight. One still lying at
        // rest calls nothing (#10878): it must wake first, at its own wake range, which a draft shortens from downwind.
        HashSet<string>? existingPackAlarms = Noticing is not null ? [.. packAlarms.Keys] : null;
        HashSet<int> alerted = IsSpacePassive(here) ? [] : HunterRules.Alerted(seeing, [.. about.Select(creature => (creature.Id, creature.Hunter))], packAlarms, time.ElapsedSeconds,
            id => TryGet(id, out Creature? creature) && InOwnSight(creature, playerWorld) && creature.Behavior.State != CreatureState.Resting);
        if (Noticing is not null && here is not null && existingPackAlarms is not null)
        {
            foreach (string alarmKey in packAlarms.Keys)
            {
                if (existingPackAlarms.Contains(alarmKey)) continue;
                Creature? caller = about.Find(c => c.Awake && c.Space == here && c.Hunter.Record.Key == alarmKey && seeing.Contains(c.Id));
                if (caller is not null && caller.Hunter.Kind.Hunt?.Pack is { } pack)
                {
                    Vector3 worldFeet = Feet(caller);
                    Noticing.ReportPackCall(caller.Id, here.ToLocal(worldFeet), worldFeet, (float)pack.AlarmMetres);
                }
            }
        }
        // A player marked by a sifter's spores (#10971) draws the ruin hunters about them, seen or not.
        if (!IsSpacePassive(here)) DrawToMark(alerted, player.WorldFeetPosition, here);
        (lastSeeing, lastAlerted) = (seeing, alerted);
        SeekFoes(alerted, here);
        Vector3 playerFeet = player.WorldFeetPosition;
        foreach (Creature creature in about.Where(creature => creature.Awake))
        {
            // Where it last saw the player is where it searches (#10876); a pack's call wakes one lying at rest.
            if (creature.Foe is null && seeing.Contains(creature.Id)) creature.LastSeen = playerFeet;
            // One that sees the player itself is still woken by its pack (#10878): its own sight wakes it only within its
            // draft-shortened range, and a pack-mate that has woken calls them all.
            if (creature.Behavior.State == CreatureState.Resting && packAlarms.ContainsKey(creature.Hunter.Record.Key) && !HeldToRest(creature))
            {
                creature.Behavior = creature.Behavior with { State = CreatureState.Alert };
                creature.LastSeen ??= playerFeet;
            }
        }

        // With no steps admitted nothing has moved, and a pursuer standing still is not stuck.
        // Overworld grazing herd defenders intercept encroaching living predators with near-miss defense strikes (#13266).
        TendOverworldNearMisses(here, time.ElapsedSeconds);
        // A test aid sending a creature somewhere (#10926) has it search its way there.
        SteerOverrides();
        // A tender's errand (#10961) has it search its way somewhere of its own.
        SteerErrands(playerFeet);
        TendPassiveWanderers(time.ElapsedSeconds);
        SyncExtraDoorClosures();
        bool playerCanBeHit = player.Vitals.MayBeHurt;
        // Record MeleeCircle turn eligibility BEFORE choosing so neither StepBack nor Holding skips a Wait turn (#13246 R13246-1).
        if (time.AdmittedSteps > 0) RecordMeleeTurns(player.WorldFeetPosition, here, alerted);
        // Shared RustyWorlds ChoosingMind<CreatureMoment> decides every awake creature's tactical act for this update (#13246).
        DecideMinds(here, playerWorld, playerFeet, playerCanBeHit, seeing, alerted, time.ElapsedSeconds);
        // Resolve the final tactical waypoint using the current ChosenAct before moving (#13246 R13246-1).
        if (time.AdmittedSteps > 0) Route(player.WorldFeetPosition, here);
        // Wall runners (#10975) route over their space's surface grid, derived on the Engine's workers.
        TendSurfaceGrids(player.WorldFeetPosition, here);
        routing.Record(System.Diagnostics.Stopwatch.GetElapsedTime(routingStarted).TotalMilliseconds, (here is null ? 0 : NavigationsIn(here).Sum(navigation => navigation.Queries)) - queriesBefore,
            about.Count(creature => creature.Awake && creature.Behavior.State is CreatureState.Pursuing or CreatureState.Attacking));
        long bodiesStarted = System.Diagnostics.Stopwatch.GetTimestamp();
        (bodiesStepped, bodiesRefused) = (0, 0);
        foreach (Creature creature in about)
        {
            // A sleeping creature's body is set down afresh when it wakes, from wherever it was left.
            if (!creature.Awake) creature.Body = null;
        }

        acting.Clear();
        acting.AddRange(about);
        foreach (Creature creature in acting)
        {
            // One that another killed this update (#12610) does nothing more. A creature a test aid froze (#10926) does nothing: no
            // rules, no move, its clip held.
            if (!creature.Awake || creature.HealthLeft <= 0 || Frozen(creature)) continue;
            // A fixture (#10963) is rooted: its own rules, no move.
            Hunter hunter = creature.Hunter;
            if (Rooted(creature))
            {
                TendFixture(creature, hunter, seeing, playerCanBeHit, time.ElapsedSeconds);
                playerCanBeHit = playerCanBeHit && !player.Vitals.IsDown;
                continue;
            }

            Quarry quarry = QuarryOf(creature, playerWorld, playerCanBeHit, seeing, alerted);
            bool staggered = Fighting?.IsCreatureStaggered(creature.Id, creature.Who) == true;
            bool displaying = staggered || (hunter.ThreatSeconds > 0 && hunter.Kind.Hunt!.Display is not null) || (hunter.Member.Lift > 0 && !hunter.Floats);
            bool crawls = Crawls(creature);
            bool isMeleeWaiting = meleeWaiting.Contains(creature.Id);
            bool canStrikeQuarry = quarry.CanBeHit && !displaying && !isMeleeWaiting && (!crawls || CrawlerBites(creature));
            if (canStrikeQuarry && Fighting is not null && creature.Foe is null)
            {
                int otherBiting = 0;
                for (int b = 0; b < about.Count; b++)
                {
                    Creature other = about[b];
                    if (other.Id != creature.Id && other.Awake && other.Foe is null && other.Hunter.BiteSeconds > 0)
                        otherBiting++;
                }
                if (otherBiting > 0 && !Fighting.HasCreatureTurn(creature.Id, MathF.Max(MinPressureLeadSeconds, (float)ClipSeconds(hunter, WildlifeClipRole.Bite)), otherBiting, actorId: creature.Who))
                    canStrikeQuarry = false;
            }
            if (StepMindDrivenCreature(creature, quarry, canStrikeQuarry, isMeleeWaiting, time, CreatureSimulation.WaypointOrWait(creature.Position, creature.Waypoint), crawls ? CrawlBody : MoveBody) is CreatureStrike strike)
            {
                // A tender (#10961) strikes no blow of its own.
                if (!hunter.Kind.Hunt!.Tends) HunterRules.Bite(hunter, strike.Attack, ClipSeconds(hunter, WildlifeClipRole.Bite));
                if (crawls) CrawlerBit(creature);
                creature.Mind?.ResetBackOff();
                if (creature.Foe is null) playerCanBeHit = !player.Vitals.IsDown;
            }

            Follow(creature);
            Show(creature, hunter, quarry with { CanBeHit = creature.Foe is null ? playerCanBeHit : quarry.CanBeHit }, time.ElapsedSeconds);
            // An implement-carrier drinks the lantern in its display (#10966), when that display is for the player.
            if (hunter.Kind.Hunt!.Drinks is not null)
                TendDrink(creature, hunter, creature.Space == here, creature.Foe is null && seeing.Contains(creature.Id), CreatureSimulation.PlanarDistance(creature.Position, playerWorld));
            if (creature.Override?.Clip is WildlifeClipRole held) hunter.Member.Clip = held;
            playerCanBeHit = playerCanBeHit && !player.Vitals.IsDown;
            if (Vector2.DistanceSquared(creature.Position, creature.Stood) > ComingAndGoing.StandEveryMetres * ComingAndGoing.StandEveryMetres) Stand(creature);
        }

        routing.RecordBodies(System.Diagnostics.Stopwatch.GetElapsedTime(bodiesStarted).TotalMilliseconds, bodiesStepped, bodiesRefused);
        Tend(time.ElapsedSeconds, playerFeet, here);
        // The test aids that watch and label creatures (#10926, #11665): nothing while none is asked for.
        if (watchUntil > step) WatchUpdate();
        lastLabelSpace = here;
        CheckCaveHomes(here);

        LeaveBehind(here, playerWorld);
    }

    /// <summary>A hostile animal's threat, bite and flinch move on, and what it shows follows what it is doing.</summary>
    /// <param name="quarry">Whom it is after, and whether it has a clear line to them now: a bite begun in sight does not reach round a corner.</param>
    private void Show(Creature creature, Hunter hunter, Quarry quarry, double seconds)
    {
        double distance = CreatureSimulation.PlanarDistance(creature.Position, quarry.At);
        CreatureState state = creature.Behavior.State;
        bool threatenedBefore = hunter.Threatened;
        bool wasBiting = hunter.BiteSeconds > 0;
        AttackProfile? closing = HunterRules.Advance(hunter, state, distance, ClipSeconds(hunter, WildlifeClipRole.Threat), seconds);
        // A brood bearer's threat (#10961) splits its pods once its creatures have moved.
        if (!threatenedBefore && hunter.Threatened && hunter.Kind.Hunt!.Brood is not null) broodsDue.Add(creature);
        if (closing is AttackProfile blow)
        {
            // A wall runner's bite (R10975-2) lands only if it still clings to a floor or wall beside its quarry.
            // One creature looks for another only now and then, so a wall may have come between them since (#12708).
            bool clear = quarry.Clear && (creature.Foe is null || HasClearLine(creature, creature.Foe));
            if (quarry.CanBeHit && HunterRules.Lands(hunter.Kind.Hunt!, distance, clear) && CrawlerBiteLands(creature, hunter))
            {
                ResolveStrike(creature, new CreatureStrike(creature.Id, blow));
                TellMind(creature, new News(NewsKind.Landed, creature.Foe?.Who ?? actors.Player));
            }
            else if (creature.Foe is Creature missed)
            {
                cues.RaiseAt(Cue.FightMiss, SpaceOf(missed).ToLocal(ChestOf(missed).Chest));
                TellMind(creature, new News(NewsKind.Missed, missed.Who));
            }
            else
            {
                cues.Raise(Cue.Swing);
                TellMind(creature, new News(NewsKind.Missed, actors.Player));
            }
        }

        WildlifeMember member = hunter.Member;
        if (seconds > 0)
        {
            member.Velocity = (creature.Position - hunter.LastPosition) / (float)seconds;
            hunter.LastPosition = creature.Position;
        }

        // A wall runner (#10975) is drawn on the surface it holds, and runs by its speed along it.
        ShowCrawler(creature, hunter);

        WildlifeRig rig = Wildlife!.RigOf(hunter.Kind);
        Vector2 toQuarry = new Vector2(quarry.At.X, quarry.At.Z) - creature.Position;
        // At rest it faces into its home's draft, if one blows there (#10878); searching it faces where it goes or stays as
        // it was; hunting, it faces whom it hunts.
        Vector2 heading = member.Velocity.Length() > HunterTurnsAboveMetres ? member.Velocity
            : state is CreatureState.Idle or CreatureState.Resting or CreatureState.Searching ? HunterRules.RestHeading(hunter, state) : toQuarry;
        member.Yaw = HunterRules.Turned(member.Yaw, heading, hunter.Kind.Speeds.TurnDegrees, seconds);
        member.Position = HunterRules.Drawn(creature.Position, member.Yaw, rig.Rig.HindMetres, rig.Rig.ForeMetres, member.Size);
        double runsAbove = (rig.Clip(WildlifeClipRole.Walk).Speed + rig.Clip(WildlifeClipRole.Run).Speed) / 2 * member.Size;
        if (hunter.Kind.Hunt?.Rest is { Hangs: true })
        {
            if ((state == CreatureState.Resting && hunter.CeilingFrom is null) || (hunter.CeilingFrom is Vector2 measured && Vector2.Distance(measured, creature.Position) > CeilingRemeasureMetres))
            {
                hunter.CeilingLift = CeilingOver(creature);
                hunter.CeilingFrom = creature.Position;
            }

            HunterRules.Hang(hunter, state, CreatureSimulation.PlanarDistance(creature.Position, player.WorldPosition) > hunter.Kind.Hunt.SightMetres, seconds);
        }

        if (hunter.Floats) ShowFog(creature, hunter, quarry.At, wasBiting, seconds);
        member.Clip = HunterRules.Want(hunter, state, member.Velocity.Length(), runsAbove);
        CrawlerClip(creature, hunter);
    }

    /// <summary>How far over its floor a creature's body is now: a hanging or falling hunter's lowest point (R10877-2), else nothing.</summary>
    private static float BodyOffFloor(Creature creature) => HunterRules.BodyOffFloor(creature.Hunter);

    /// <summary>A hanging hunter's ceiling and lift for the readout (#10877); nothing for any other.</summary>
    /// <summary>
    /// A hunter resting into a draft (#10878): the way the draft comes from and the way it faces, in degrees (0 faces -z,
    /// 90 faces +x), and the share of its wake range it wakes at for where the player stands.
    /// </summary>
    private static string DraftReadout(Hunter hunter, Creature creature, Vector3 playerWorld) => hunter.Record.Upwind is Vector2 upwind
        ? string.Create(CultureInfo.InvariantCulture,
            $" upwind={HunterRules.HeadingDegrees(upwind):F0} faces={Math.IEEERemainder(hunter.Member.Yaw * 180 / Math.PI, 360):F0} wake={WakeShare(hunter, creature, playerWorld):F2}")
        : "";

    private static string HangReadout(Hunter hunter) => hunter.Kind.Hunt?.Rest is { Hangs: true }
        ? string.Create(CultureInfo.InvariantCulture, $" ceiling={(hunter.CeilingLift is float ceiling ? ceiling.ToString("F1", CultureInfo.InvariantCulture) : "none")} lift={hunter.Member.Lift:F1}")
        : "";

    /// <summary>A hanging animal's ceiling is found again once it stands this far from where it was last found (#10877).</summary>
    private const float CeilingRemeasureMetres = 0.5f;

    /// <summary>How far up a hanging animal looks for a ceiling to hang from.</summary>
    private const float CeilingReachMetres = 14f;

    /// <summary>A ceiling is looked for from this far over the feet, clear of the floor's own surface.</summary>
    private const float CeilingFromMetres = 0.3f;

    /// <summary>How far over a creature's feet the first ceiling above it is (#10877), or null for none within reach: cast straight up through its space.</summary>
    private float? CeilingOver(Creature creature)
    {
        CreatureSpace space = SpaceOf(creature);
        float feet = StandingAt(creature);
        SpatialHit hit = engine.Spatial.CastRay(new SpatialRaycastRequest(
            space.Session, space.ToLocal(creature.Position.X, feet + CeilingFromMetres, creature.Position.Y), Vector3.UnitY, CeilingReachMetres,
            new SpatialQueryFilter(TerrainConstants.CollisionGroupAll, TerrainConstants.CollisionMaskAll),
            ReadOnlyMemory<SpatialEntityCollider>.Empty, ReadOnlyMemory<ulong>.Empty, ReadOnlyMemory<SpatialEntityCollider>.Empty));
        return hit.Present ? (float)(CeilingFromMetres + hit.Distance) : null;
    }

    private double ClipSeconds(Hunter hunter, WildlifeClipRole role) => Wildlife!.RigOf(hunter.Kind).Clip(role).Seconds;

    /// <summary>
    /// Navigation is published only around the player, and a hostile animal sees further than that. Out
    /// past it, in the empty country it keeps to, it comes straight on, its body stopping at what it meets,
    /// until it is near enough to be routed.
    /// </summary>
    private static Vector2? BeyondNavigation(Creature creature, Vector2 playerGround) =>
        Vector2.Distance(creature.Position, playerGround) > CreatureNavigation.ReachMetres ? playerGround : null;

    /// <summary>
    /// A pack animal swings wide of the straight line while it has room, heading over open ground rather
    /// than along a path. Stopped by what it meets, it gives that up and is routed in like any other.
    /// </summary>
    private static bool Flanks(Creature creature, Hunter hunter, Vector2 playerGround)
    {
        if (hunter.FlankBlocked || hunter.Kind.Hunt!.Pack is not { } pack
            || HunterRules.Flank(creature.Position, playerGround, hunter.Side, pack) is not Vector2 aim) return false;
        bool stuck = CreatureSimulation.NotClosing(creature.Waypoint is null ? null : creature.RoutedFrom, creature.Position, aim,
            Vector2.Distance(creature.Position, playerGround), creature.Kind.HaltDistanceMetres, ProgressMetres);
        creature.StuckSteps = stuck ? creature.StuckSteps + 1 : 0;
        if (creature.StuckSteps >= StuckSteps)
        {
            hunter.FlankBlocked = true;
            creature.StuckSteps = 0;
            creature.Mind?.Chooser.Happens();
            return false;
        }

        creature.Path = null;
        creature.RoutedFrom = creature.Position;
        creature.Waypoint = aim;
        return true;
    }

    /// <summary>
    /// Near its quarry, a hunter other than the first of those from its home goes to its own place round it
    /// (#10878, <see cref="HunterRules.Ring"/>), straight there over the little ground left. Stopped by what it meets, it
    /// gives that up and closes in like any other.
    /// </summary>
    private bool Rings(Creature creature, Hunter hunter, Vector2 playerGround)
    {
        if (hunter.RingBlocked || hunter.Side == 0) return false;
        WildlifePack? pack = hunter.Kind.Hunt!.Pack;
        Creature? first = about.Find(other => other.Awake && other.Space == creature.Space && other.Hunter.Side == 0 && other.Foe == creature.Foe && other.Hunter.Record.Key == hunter.Record.Key);
        Vector2 middle = creature.Foe?.Hunter.Member.Position ?? playerGround;
        if (first is null || HunterRules.Ring(creature.Position, middle, first.Position, hunter.Side, pack, creature.Kind.HaltDistanceMetres) is not Vector2 place) return false;
        // Round a foe it stands clear of the foe's own length.
        if (creature.Foe is Creature foe) place += Vector2.Normalize(place - middle) * ExtentOf(foe, place - middle);
        bool stuck = CreatureSimulation.NotClosing(creature.Waypoint is null ? null : creature.RoutedFrom, creature.Position, place,
            Vector2.Distance(creature.Position, place) + creature.Kind.HaltDistanceMetres, creature.Kind.HaltDistanceMetres, ProgressMetres);
        creature.StuckSteps = stuck ? creature.StuckSteps + 1 : 0;
        if (creature.StuckSteps >= StuckSteps)
        {
            hunter.RingBlocked = true;
            creature.StuckSteps = 0;
            creature.Mind?.Chooser.Happens();
            return false;
        }

        creature.Path = null;
        creature.RoutedFrom = creature.Position;
        creature.Waypoint = place;
        return true;
    }

    /// <summary>The share of its wake range a resting hunter wakes at for where the player stands against its home's draft (#10878).</summary>
    private static double WakeShare(Hunter hunter, Creature creature, Vector3 playerWorld) =>
        HunterRules.WakeShare(creature.Position, new Vector2(playerWorld.X, playerWorld.Z), hunter.Record.Upwind, hunter.Kind.Hunt!.Rest?.DownwindShare);

    /// <summary>A hostile animal going this slowly turns to face the player, not the way it is drifting.</summary>
    private const float HunterTurnsAboveMetres = 0.3f;

    /// <summary>Hostile animals near their homes need this much around them to stand on: the plan's candidates about the home.</summary>
    private const int HunterHomeMetres = 24;

    /// <summary>Each hostile animal placed from a region, or by an ambush, is its own wilderness region, numbered from here.</summary>
    private const long HunterRegionBase = 1_000_000;

    /// <summary>Wildlife, which places and draws hostile animals (#10615). The product root joins the two.</summary>
    internal WildlifeModule? Wildlife { get; set; }

    /// <summary>Shared Rusty Worlds Noticing owner (#13112): unified sight, hearing, suspicion, traces, and witness knowledge.</summary>
    internal WanderingNoticingModule? Noticing { get; set; }

    /// <summary>Gathers awake creatures in the player's active space for shared <see cref="WanderingNoticingModule"/> (#13112).</summary>
    internal void GatherNoticingEntries(List<NoticingCreatureEntry> into)
    {
        CreatureSpace? here = PlayerSpace;
        if (!started || here is null) return;
        string place = actors.PlaceOf(here);
        foreach (Creature creature in about)
        {
            if (!creature.Awake || creature.HealthLeft <= 0 || creature.Space != here) continue;
            Hunter hunter = creature.Hunter;
            WildlifeMember member = hunter.Member;
            float floor = StandingAt(creature);
            Vector3 worldFeet = new(creature.Position.X, floor, creature.Position.Y);
            Vector3 localFeet = here.ToLocal(worldFeet);
            Vector3 localEye = CrawlerEye(creature) ?? here.ToLocal(creature.Position.X, floor + EyeHeightMetres, creature.Position.Y);
            Vector3 forward = new(MathF.Sin(member.Yaw), 0f, -MathF.Cos(member.Yaw));
            CharacterControllerConfig cap = CapsuleOf(creature);
            bool isPuzzle = hunter.Floats
                || hunter.Kind.Hunt?.Rest?.DownwindShare is not null
                || hunter.Kind.Hunt?.Fixture is not null
                || hunter.Kind.Hunt?.Tends == true
                || hunter.Kind.Hunt?.Marks is not null
                || hunter.Kind.Hunt?.Drinks is not null;
            into.Add(new NoticingCreatureEntry(
                CreatureId: creature.Id,
                ActorId: creature.Who,
                KindId: hunter.Kind.Id,
                Place: place,
                LocalFeet: localFeet,
                LocalEye: localEye,
                WorldFeet: worldFeet,
                Forward: forward,
                Body: new BodySize(cap.Shape.Radius, cap.Shape.StandingHeight),
                Looks: !hunter.Floats && creature.Behavior.State != CreatureState.Dead,
                Keen: creature.Behavior.State is CreatureState.Alert or CreatureState.Pursuing or CreatureState.Attacking or CreatureState.Searching,
                IsResting: creature.Behavior.State == CreatureState.Resting,
                IsFogFoe: hunter.Floats,
                IsPuzzle: isPuzzle,
                TakesSides: creature.TakesSides,
                SightRange: (float)creature.Kind.Tuning.SightRange,
                WakeRange: (float)creature.Kind.Tuning.WakeRange,
                Upwind: hunter.Record.Upwind,
                DownwindShare: (float)(hunter.Kind.Hunt?.Rest?.DownwindShare ?? 1d),
                IsRooted: Rooted(creature)));
        }
    }

    /// <summary>True while the <c>craft.creatures.unseen</c> test aid hides the player (#10878).</summary>
    internal bool IsPlayerUnseen => step < unseenUntil;

    /// <summary>Returns true when a whole mender door seal stands between <paramref name="creatureId"/> and <paramref name="targetWorld"/>.</summary>
    internal bool IsDoorSealedBetween(int creatureId, Vector3 targetWorld) =>
        seals.Count > 0 && TryGet(creatureId, out Creature? creature) && SealedOff(creature, targetWorld);

    /// <summary>Moves an idle or resting creature into searching toward where shared Noticing grew uneasy (#13112 R13112-1).</summary>
    internal void SuspectFromNoticing(int creatureId, Vector3 suspectedWorldPos, string why)
    {
        if (!started || !TryGet(creatureId, out Creature? creature)) return;
        if (!creature.Awake || creature.HealthLeft <= 0 || Rooted(creature) || Frozen(creature) || HeldToRest(creature)) return;
        if (creature.Hunter.Floats || creature.Foe is not null || IsSpacePassive(SpaceOf(creature))) return;
        if (creature.Behavior.State is CreatureState.Alert or CreatureState.Pursuing or CreatureState.Attacking) return;

        long searchTicks = Math.Max(creature.Kind.Tuning.SearchTicks, (long)(6d * HunterRules.StepsPerSecond));
        creature.LastSeen = suspectedWorldPos;
        creature.Behavior = creature.Behavior with
        {
            State = CreatureState.Searching,
            SearchUntilTick = step + searchTicks,
        };
        lastEvent = string.Create(CultureInfo.InvariantCulture, $"{creature.Kind.Name} {creature.Id} grew uneasy ({why}) and searches");
    }

    private HashSet<int> SenseFromNoticing(CreatureSpace here)
    {
        HashSet<int> senses = [];
        WanderingNoticingModule noticing = Noticing!;
        foreach (Creature creature in about)
        {
            if (!creature.Awake || creature.HealthLeft <= 0 || creature.Space != here) continue;

            // Fog foes hunt by hearing (SenseFog), but still need a direct clear line for bites (R10985-1).
            if (creature.Hunter.Floats)
            {
                if (HasClearLineToPlayer(creature)) senses.Add(creature.Id);
                continue;
            }

            // Rooted puzzle fixtures (niche-unfolder, vault-filter, folding-bower) act strictly by nearness + clear line (#10963, #12708).
            if (Rooted(creature))
            {
                if (InOwnSight(creature, player.WorldPosition) && HasClearLineToPlayer(creature))
                    senses.Add(creature.Id);
                continue;
            }

            if (noticing.TryReadCreaturePlayerAwareness(creature.Id, out RustyWorlds.Noticing.Awareness awareness, out bool seeingNow, out Vector3 lastWhereWorld))
            {
                if (seeingNow && HasClearLineToPlayer(creature))
                {
                    senses.Add(creature.Id);
                }
                else if (awareness == RustyWorlds.Noticing.Awareness.Uneasy
                    && creature.Foe is null
                    && !Frozen(creature)
                    && !HeldToRest(creature)
                    && creature.Behavior.State is CreatureState.Idle or CreatureState.Resting)
                {
                    SuspectFromNoticing(creature.Id, lastWhereWorld, "sight");
                }
            }
        }

        perceptionStatus = string.Create(CultureInfo.InvariantCulture, $"noticing-visible={senses.Count}");
        return senses;
    }

    /// <summary>Alerts an awake creature that heard a loud sound (gunshot, blast, sprinting) via shared Noticing (#13112).</summary>
    internal void AlertFromNoticing(int creatureId, Vector3 heardWorldPos, string what)
    {
        if (!started || !TryGet(creatureId, out Creature? creature)) return;
        if (!creature.Awake || creature.HealthLeft <= 0 || Rooted(creature) || Frozen(creature) || HeldToRest(creature)) return;
        if (IsSpacePassive(SpaceOf(creature))) return;
        if (creature.Mind is { HasCourage: true } startledMind
            && (what.Contains("gunshot", StringComparison.OrdinalIgnoreCase)
                || what.Contains("blast", StringComparison.OrdinalIgnoreCase)
                || what.Contains("explosion", StringComparison.OrdinalIgnoreCase)))
        {
            double now = actors.Started ? actors.Roster.Now : 0d;
            feelings.RecordFear(ActorNameForInspector(creature.Who), CreatureFeelings.AnyThreat, $"startled by {what}", GunshotStartleFear, GunshotStartleFearSeconds, now);
            startledMind.ForceHeartLook();
        }
        if (creature.Behavior.State is CreatureState.Pursuing or CreatureState.Attacking or CreatureState.Fleeing) return;

        long searchTicks = Math.Max(creature.Kind.Tuning.SearchTicks, (long)(10d * HunterRules.StepsPerSecond));
        creature.LastSeen = heardWorldPos;
        creature.Behavior = creature.Behavior with
        {
            State = CreatureState.Searching,
            SearchUntilTick = step + searchTicks,
        };
        lastEvent = string.Create(CultureInfo.InvariantCulture, $"{creature.Kind.Name} {creature.Id} heard {what} and searches");
    }

    /// <summary>Shared Rusty Worlds fighting road (<see cref="Combat.WanderingFighting"/>: Guard, HitSteps, Pressure, MeleeCircle, StrikeLog, #13109).</summary>
    private Combat.WanderingFighting? fighting;
    internal Combat.WanderingFighting? Fighting
    {
        get => fighting;
        set
        {
            fighting = value;
            if (fighting is not null)
                fighting.CircleReachable = CanReachMeleeSlot;
        }
    }

    private const float MinPressureLeadSeconds = 0.25f;
    private const float MeleeSlotEyeHeightMetres = 0.9f;
    private const double MeleeSlotFloorHeadroomMetres = 0.6d;
    private const double MeleeSlotFloorDepthMetres = 1.5d;
    private const double MeleeInReachSlackMetres = 0.35d;
    private const float MeleeCircleStepSeconds = 1f / 60f;
    private const int CreatureHeavyStrikePowerThreshold = 10;
    private const float CreatureStrikePushMetres = 0.45f;
    private const float CreatureBitePushMetres = 0.35f;

    private readonly HashSet<int> meleeWaiting = [];
    private readonly Dictionary<int, RustyWorlds.Walking.MeleeTurn> stepMeleeTurns = [];
    private readonly HashSet<int> routableBeforeDecide = [];

    private bool CanReachMeleeSlot(RustyWorlds.Walking.MeleeBody target, Vector3 point, float attackerRadius)
    {
        if (PlayerSpace is not CreatureSpace space) return true;
        (_, Vector3 targetFeet, _) = target;
        if (space.FloorBelow(point.X, point.Z, targetFeet.Y + MeleeSlotFloorHeadroomMetres, MeleeSlotFloorDepthMetres) is null) return false;
        Vector3 from = space.ToLocal(targetFeet.X, targetFeet.Y + MeleeSlotEyeHeightMetres, targetFeet.Z);
        Vector3 to = space.ToLocal(point.X, point.Y + MeleeSlotEyeHeightMetres, point.Z);
        return IsOpen(space, from, to);
    }

    /// <summary>The packs that have been called to the player, and how long the call has left.</summary>
    private readonly Dictionary<string, double> packAlarms = [];
    private readonly Dictionary<string, CreatureKind> hunterKinds = [];
    private long hunterRegions;

    private CreatureKind KindOf(WildlifeKind kind)
    {
        if (hunterKinds.TryGetValue(kind.Id, out CreatureKind? found)) return found;
        return hunterKinds[kind.Id] = HunterRules.KindOf(kind);
    }

    /// <summary>A hostile animal's capsule, its kind's size class: wide enough to hold its legs, so it is routed and stopped as what it is.</summary>
    private CharacterControllerConfig BodyOf(WildlifeKind kind)
    {
        if (capsules.TryGetValue(kind.Id, out CharacterControllerConfig known)) return known;
        WildlifeCapsule body = Wildlife!.CapsuleOf(kind);
        return capsules[kind.Id] = CreatureBody.Capsule(engine.Spatial.DefaultCharacterControllerConfig(), body.Radius, body.Height);
    }

    /// <summary>The hostile animals to draw this update: only those on resident ground.</summary>
    internal IReadOnlyList<WildlifeHunter> HunterFacts() =>
        [.. about.Where(creature => creature.Awake)
            .Select(creature => new WildlifeHunter(creature.Hunter.Kind, creature.Hunter.Member, StandingAt(creature), SpaceOf(creature)))];

    /// <summary>
    /// A hostile animal's home has come near (#10615). Each that is left of it comes once the ground there is
    /// resident, while there is room for one more; those that found no place come when there is one.
    /// </summary>
    internal void AdmitHunter(HerdRecord record, WildlifeKind kind, Vector2 point, int alive)
    {
        int on = about.Count(creature => creature.Hunter.Record.Key == record.Key);
        if (!started || on >= alive || about.Count >= Policy.MaximumActive) return;
        if (record.Floor is float floor)
        {
            // A cave animal (#10876) takes up its home on its own floor in the walking session, under whatever ground lies over it.
            if (walking.IsResident(new Vector3(point.X, floor - 1f, point.Y))) PlaceCaveHunter(record, kind, new Vector3(point.X, floor, point.Y), alive - on, walking, first: on);
            return;
        }

        if (!walking.IsResident(Feet(point) - Vector3.UnitY)) return;
        PlaceHunter(record, kind, point, HunterHomeMetres, alive - on, first: on);
    }

    /// <summary>A cave home names a point in the air over its floor; the floor is looked for from this far above it.</summary>
    private const float CaveFloorLookAboveMetres = 0.5f;

    /// <summary>
    /// A cave pack's places stand within this height of their home's floor, so none is set on a ledge or in a pit: one step,
    /// as a body climbs (#10925). At two metres a glass-courser was set on a passage 2.2 m under its home that no step joined.
    /// </summary>
    private const float CaveFloorReachMetres = (float)CreatureNavigation.ClimbMetres;

    /// <summary>A cave pack stands in rings about its home, this many places to a ring.</summary>
    private const int CaveRingPlaces = 6;

    /// <summary>A cave home's group is set down this many rings out at most.</summary>
    private const int CaveRings = 3;

    /// <summary>
    /// Sets a cave home's animals down (#10876): the first on the floor under its home, the rest about it at its kind's
    /// spacing, in rings, on resident floor near the home's height. Each is its own encounter in the home's region. A home
    /// whose floor is not found yet waits for the next wake pass.
    /// </summary>
    /// <param name="first">How many of its animals are on the ground already: the rest take places none of them stands in.</param>
    private void PlaceCaveHunter(HerdRecord record, WildlifeKind kind, Vector3 home, int count, CreatureSpace space, int first = 0)
    {
        // A home moved to its animals' navigation (#10925) is stood on at the height its support reads, which can lie a little
        // over the floor the voxels give.
        if ((record.ResitedMetres > 0 ? home.Y : space.FloorBelow(home.X, home.Z, home.Y, CaveFloorLookAboveMetres)) is not float homeFloor) return;
        float spacing = (float)Math.Max(kind.SpacingMetres, 1d);
        long region = HunterRegionBase + ++hunterRegions;
        int order = first, placed = 0;
        Vector2[] standing = first == 0 ? [] : [.. about.Where(c => c.Hunter.Record.Key == record.Key).Select(c => c.Position)];
        for (int ring = 0; ring <= CaveRings && placed < count; ring++)
        {
            int places = ring == 0 ? 1 : CaveRingPlaces * ring;
            for (int at = 0; at < places && placed < count; at++)
            {
                double angle = 2 * Math.PI * at / places;
                Vector2 point = new(home.X + (float)(ring * spacing * Math.Sin(angle)), home.Z - (float)(ring * spacing * Math.Cos(angle)));
                float? found = ring == 0 ? homeFloor
                    : space.IsResident(new Vector3(point.X, homeFloor - 1f, point.Y)) ? space.FloorBelow(point.X, point.Y, homeFloor + CaveFloorReachMetres, CaveFloorLookAboveMetres) : null;
                if (found is not float floor || Math.Abs(floor - homeFloor) > CaveFloorReachMetres) continue;
                if (standing.Any(taken => Vector2.Distance(taken, point) < spacing / 2)) continue;
                EncounterSite site = new(RegionKind.Dungeon, region, (long)Math.Floor(floor), long.MinValue, HasGround: true, ShoreIsReachable: true);
                if (Refusal(site) is string reason)
                {
                    spawnRefusals++;
                    lastEvent = $"refused cave home {record.Key}: {reason}";
                    return;
                }

                Come(record, kind, space, site, point, floor, order++);
                placed++;
            }
        }

        if (placed == 0 && first > 0) return;
        lastEvent = string.Create(CultureInfo.InvariantCulture, $"cave home {record.Key} took up {placed} of {count}{(first > 0 ? $" more ({first} already up)" : "")} at {home.X:F0},{home.Y:F0},{home.Z:F0} in {space.Name}");
    }

    /// <summary>Sets a home's animals down on the open ground, about a point.</summary>
    /// <param name="first">How many of its animals are on the ground already: the rest keep their distance from those.</param>
    private void PlaceHunter(HerdRecord record, WildlifeKind kind, Vector2 around, int withinMetres, int count, int first = 0)
    {
        int order = first;
        // A pack stands together, at its kind's own spacing.
        double separation = kind.Hunt!.Pack is null ? CreatureSpawnPlan.MinimumSeparationMetres : kind.SpacingMetres;
        List<(long X, long Z)> standing = [.. about.Where(creature => creature.Hunter.Record.Key == record.Key)
            .Select(creature => ((long)Math.Floor(creature.Position.X), (long)Math.Floor(creature.Position.Y)))];
        Place(count, HunterRegionBase + ++hunterRegions, around, 0, withinMetres, separation, standing, usable: null,
            (at, site) => Come(record, kind, walking, site, at, null, order++));
    }

    /// <summary>Why no creature may come to a place now, in words; null when one may.</summary>
    private string? Refusal(EncounterSite site)
    {
        EncounterDecision decision = EncounterRules.CanActivate(Policy, new EncounterCandidate(nextId, site, CreatureTraits.Walker, TimeWindow: 0),
            currentTimeWindow: 0, about.Count, about.Count(creature => creature.Encounter.RegionId == site.RegionId));
        return decision.Act ? null : decision.Reason;
    }

    /// <summary>
    /// One of a home's living comes as the actor it is, as hurt as it was: the first by number that isn't about already. It wakes
    /// with the creatures' next update, if its floor is loaded then.
    /// </summary>
    /// <param name="feet">The height it stands at, or null for the ground under it.</param>
    /// <param name="order">Its place among those of its home that are about, which says how it goes round the player.</param>
    private Creature Come(HerdRecord record, WildlifeKind kind, CreatureSpace space, EncounterSite site, Vector2 at, float? feet, int order)
    {
        ActorOrigin origin = Wildlife!.NextOf(record, [.. about.Where(creature => creature.Hunter.Record.Key == record.Key).Select(creature => creature.Hunter.Member.Number)]);
        string place = actors.PlaceOf(space);
        Vector3 standing = new(at.X, feet ?? space.GroundAt(at.X, at.Y), at.Y);
        Actor actor = actors.Call(place, [new Placing(origin, new Spot(place, standing))])[0];
        WildlifeMember member = actor.Get<WildlifeMember>();
        member.Position = at;
        int id = nextId++;
        Creature creature = new(id, KindOf(kind), at, space, GameActors.HealthOf(actor))
        {
            Who = actors.Ledger.Know(origin),
            Hunter = new Hunter(kind, record, member, order),
            Encounter = new ActiveEncounter(id, site.Region, site.RegionId, ActivatedAtTick: step, AwaySinceTick: -1),
            Feet = feet,
            Stood = at,
            Reserve = actor.TryGet(out Reserve? reserve) ? reserve : null,
            TakesSides = actor.TryGet(out Side? _),
            LooksAt = step + (id % LookEverySteps),
        };
        Bind(creature);
        AttachMind(creature, actor, origin);
        actor.Add(creature);
        actor.Add(new Strikable(reach => Found(creature, reach)));
        actor.Add(CombatTargetFor(creature));
        about.Add(creature);
        actors.Roster.Sleep(creature.Who);
        return creature;
    }

    private bool TryGet(int id, [NotNullWhen(true)] out Creature? creature)
    {
        creature = about.Find(one => one.Id == id);
        return creature is not null;
    }

    /// <summary>The actor stands where its creature has got to.</summary>
    private void Stand(Creature creature)
    {
        creature.Stood = creature.Position;
        actors.Roster.Walk(creature.Who, Feet(creature), creature.Hunter.Member.Yaw);
    }

    /// <summary>
    /// Sends home whoever the player has been far from for a while. One in another space than the player's stays while its space
    /// sleeps: nobody has left it behind.
    /// </summary>
    private void LeaveBehind(CreatureSpace? here, Vector3 playerWorld)
    {
        List<Creature> leaving = [];
        foreach (Creature creature in about)
        {
            double metres = creature.Space == here ? CreatureSimulation.PlanarDistance(creature.Position, playerWorld) : 0d;
            creature.Encounter = EncounterRules.MarkPresent(EncounterRules.MarkAway(creature.Encounter, step, metres, Policy), metres, Policy);
            if (EncounterRules.ShouldDespawn(Policy, step, creature.Encounter, metres, regionResident: true).Act) leaving.Add(creature);
        }

        SendHome(leaving);
    }

    /// <summary>These go home, each as hurt as it is. Answers how many.</summary>
    private int SendHome(IReadOnlyCollection<Creature> those)
    {
        actors.SendHome([.. those.Select(creature => creature.Who)]);
        released += those.Count;
        return those.Count;
    }

    /// <summary>
    /// A creature has died, whatever killed it: it is about no more, and lies where it fell. Its ties have let go already.
    /// </summary>
    private void Fell(Creature creature)
    {
        if (!about.Remove(creature)) return;
        NotifyPackLoss(creature, Loss.Fell);
        LoseFoe(creature);
        // It falls away from who killed it: another creature that is about, or else the player.
        Vector3 from = about.Find(other => other.Who == creature.HurtBy) is Creature killer ? Feet(killer) : player.WorldFeetPosition;
        Wildlife!.LayDown(creature.Who, creature.Hunter, StandingAt(creature), SpaceOf(creature), new Vector2(from.X, from.Z));
        defeated++;
        lastDefeated = creature;
    }

    /// <summary>A hostile animal placed by hand, a distance east and south of the player, in no region's population.</summary>
    internal string PlaceHunterNear(string kindId, double east, double south)
    {
        if (Wildlife is null) return "no wildlife";
        WildlifeKind? kind = Wildlife.HunterKinds.FirstOrDefault(candidate => candidate.Id == kindId);
        if (kind is null) return $"no hunter '{kindId}'; hunters: {string.Join(",", Wildlife.HunterKinds.Select(k => k.Id))}";
        Vector3 at = player.WorldPosition;
        Vector2 point = new(at.X + (float)east, at.Z + (float)south);
        int count = kind.GroupMaximum;
        Vector3 feet = player.WorldFeetPosition;
        if (PlayerSpace is not CreatureSpace space) return "no creatures live in the space the player is in";
        if (space != walking || walking.UnderRock(feet))
        {
            // In a separate space, or under the ground (#10876), it is set down on the player's own floor, as a cave home is.
            HerdRecord underground = new($"{kind.Id}@near#{++hunterRegions}", kind.Id, point, count) { Floor = feet.Y + 1f, Passing = true };
            PlaceCaveHunter(underground, kind, new Vector3(point.X, feet.Y + 1f, point.Y), count, space);
            return Readout();
        }

        PlaceHunter(new HerdRecord($"{kind.Id}@near#{++hunterRegions}", kind.Id, point, count) { Passing = true }, kind, point, HunterHomeMetres, count);
        return Readout();
    }

    public void Restart()
    {
        ambushWaiting = 0;
        ambushers.Clear();
        SendHome([.. about]);
        ClearTenders();
        defeated = 0;
        released = 0;
        spawnRefusals = 0;
        LastStrike = "none";
        homeRouting.Clear();
        packLosses.Clear();
        herdDefenseCooldowns.Clear();
        feelings.Clear(actors.Started ? actors.Roster.Now : 0d);
        unroutableHomes = 0;
        resitedHomes = 0;
        started = false;
        Start();
    }

    public void Dispose()
    {
        about.Clear();
        started = false;
    }

    /// <summary>A creature's swing at the player, routed through shared <see cref="Combat.WanderingFighting"/> Guard + HitSteps + Pressure + StrikeLog (#13109).</summary>
    private void ResolveStrike(Creature striker, CreatureStrike strike)
    {
        if (striker.Foe is Creature foe)
        {
            ResolveBite(striker, foe, strike);
            return;
        }

        if (Fighting is Combat.WanderingFighting fighting)
        {
            Combat.IncomingStrikeResolution res = fighting.ResolveCreatureStrike(new Combat.IncomingStrikeRequest(
                CreatureId: striker.Id,
                StrikerName: $"{striker.Kind.Name}#{striker.Id}",
                Attack: strike.Attack,
                PlayerDefence: player.Sheet.Defence,
                Roll: RollOf(strike),
                StrikerWorld: Feet(striker),
                PlayerFeetWorld: player.WorldFeetPosition,
                PlayerForward: player.AimForward,
                PlayerMaximumHealth: player.Vitals.MaximumHealth,
                PlayerCanBeHit: player.Vitals.MayBeHurt,
                StrikerUnarmed: false,
                Heavy: strike.Attack.Power >= CreatureHeavyStrikePowerThreshold,
                PushMetres: CreatureStrikePushMetres,
                GuardCost: Combat.WanderingFighting.DefaultCreatureGuardCost,
                EquippedGuardBonus: player.EquippedGuardBonus,
                ApplyPlayerHarm: damage => player.Vitals.TakeHit(damage, striker.Kind.Name, striker.Who).Health,
                StrikerActorId: striker.Who));

            if (res.Parried)
            {
                HunterRules.CancelBite(striker.Hunter);
                striker.Hunter.HurtSeconds = Math.Max(striker.Hunter.HurtSeconds, Combat.WanderingFighting.UnarmedParryOpenSeconds);
                TellMind(striker, new News(NewsKind.BrokeOff, actors.Player, Why: "parried"));
                cues.Raise(Cue.Strike);
                lastEvent = string.Create(CultureInfo.InvariantCulture, $"parried {striker.Kind.Name} {strike.CreatureId} unarmed");
                return;
            }

            if (!res.Landed)
            {
                cues.Raise(res.Guarded ? Cue.Strike : Cue.Swing);
                lastEvent = res.Guarded
                    ? string.Create(CultureInfo.InvariantCulture, $"guarded blow from {striker.Kind.Name} {strike.CreatureId} ({res.Reason})")
                    : string.Create(CultureInfo.InvariantCulture, $"creature {strike.CreatureId} missed the player");
                return;
            }

            lastEvent = string.Create(CultureInfo.InvariantCulture,
                $"creature {strike.CreatureId} hit the player for {res.Damage}{(res.Critical ? " (critical)" : string.Empty)}; health {res.HealthAfter}/{player.Vitals.MaximumHealth}");
            return;
        }

        AttackOutcome outcome = CombatRules.Resolve(RollOf(strike), strike.Attack, player.Sheet.Defence);
        if (!outcome.Hit)
        {
            // A blow that lands is heard as the player's hurt; one that misses is the swing going by.
            cues.Raise(Cue.Swing);
            lastEvent = string.Create(CultureInfo.InvariantCulture,
                $"creature {strike.CreatureId} missed the player: roll {outcome.Roll} total {outcome.Total} vs evasion {outcome.Defence}");
            return;
        }

        PlayerDefeatState after = player.Vitals.TakeHit(outcome.Damage, striker.Kind.Name, striker.Who);
        lastEvent = string.Create(CultureInfo.InvariantCulture,
            $"creature {strike.CreatureId} hit the player for {outcome.Damage}{(outcome.Critical ? " (critical)" : string.Empty)}; health {after.Health}/{after.MaximumHealth}");
    }

    private int RollOf(CreatureStrike strike) => KeyedDraws.AttackRoll(Seed, string.Create(CultureInfo.InvariantCulture, $"creature:{strike.CreatureId}:strike:{step}"));

    private ulong Seed => terrain.Recipe.Contract.Seed;

    /// <summary>Test aid (#10876): every creature at rest wakes to the player, as if it had seen them, so a cave's whole population hunts.</summary>
    internal string RouseAll()
    {
        int roused = 0;
        foreach (Creature creature in about.Where(creature => creature.Behavior.State is CreatureState.Resting or CreatureState.Idle or CreatureState.Searching))
        {
            // A creature another test aid holds (#10926) keeps what it is held to.
            if (HeldToRest(creature)) continue;
            creature.Behavior = creature.Behavior with { State = CreatureState.Alert };
            creature.LastSeen = player.WorldFeetPosition;
            roused++;
        }

        return string.Create(CultureInfo.InvariantCulture, $"roused {roused}");
    }

    /// <summary>Test aid: leaves every creature one health.</summary>
    /// <summary>
    /// Why creatures cannot route (#10924), on the navigation published around the player now: for <c>all</c> every awake
    /// creature whose last route was not reached (or one by id), how its feet and the player's read; for <c>homes</c>, how
    /// each held cave home's floor reads, flagging those no creature could start a route from.
    /// </summary>
    internal string WhyReadout(string which)
    {
        CreatureSpace here = walking;
        CreatureNavigation navigation = NavigationIn(here);
        navigation.EnsurePublished(player.WorldFeetPosition);
        StringBuilder lines = new();
        lines.Append("player: ").Append(navigation.Diagnose(player.WorldFeetPosition));
        if (which == "homes")
        {
            foreach (HerdRecord home in Wildlife?.CaveHomes ?? [])
            {
                float floor = HomeFloor(home) ?? (home.Floor ?? 0f);
                Vector3 site = new(home.Home.X, floor, home.Home.Y);
                // Read on its own kind's grid (#10925).
                CreatureNavigation its = HomeNavigation(home);
                its.EnsurePublished(player.WorldFeetPosition);
                string reading = its.Diagnose(site);
                // A home the published box does not reach is unread, not unroutable (R10924-1).
                string flag = reading.StartsWith(RoutableReading, StringComparison.Ordinal) ? "ok" : its.Covers(site) is null ? "UNROUTABLE" : "unread";
                lines.Append(string.Create(CultureInfo.InvariantCulture,
                    $" | {flag} {home.Key} at {home.Home.X:F1},{floor:F1},{home.Home.Y:F1}: {reading}"));
                // Where it could move to (#10925): each floor cell about it, and whether a search from there leads anywhere.
                if (flag == "UNROUTABLE") lines.Append("; open floor ").Append(its.OpenReadout(site, CreatureNavigation.DiagnoseLevelMetres, ResiteRingCells, ResiteTries));
            }

            return lines.ToString();
        }

        IEnumerable<Creature> asked = which == "all"
            ? about.Where(creature => creature.Awake && SpaceOf(creature) == here && creature.RouteOutcome is not ("Reached" or "none"))
            : int.TryParse(which, NumberStyles.Integer, CultureInfo.InvariantCulture, out int id) ? about.Where(creature => creature.Id == id) : [];
        foreach (Creature creature in asked)
        {
            Vector3 feet = Feet(creature);
            CreatureNavigation its = NavigationOf(creature);
            its.EnsurePublished(player.WorldFeetPosition);
            string reading = its.Diagnose(feet);
            // A start that is walkable but finds no way: how near the search got says whether the floors are joined.
            string reach = reading.StartsWith("its column supports it", StringComparison.Ordinal) ? $"; {its.Reach(feet, player.WorldFeetPosition)}" : "";
            // The player's footing on its own grid (#10925): a body this size may not fit where the player stands.
            string goal = its.GridId == NavigationIn(here).GridId ? "" : $"; the player's footing on its grid: {its.Diagnose(player.WorldFeetPosition)}";
            lines.Append(string.Create(CultureInfo.InvariantCulture,
                $" | id={creature.Id} kind={creature.Kind.Name} grid={its.GridId} route={creature.RouteOutcome} feet={feet.X:F1},{feet.Y:F1},{feet.Z:F1}: {reading}{reach}{goal}"));
        }

        return lines.ToString();
    }

    /// <summary>The navigation a cave home's kind routes on in the walking session (#10925).</summary>
    private CreatureNavigation HomeNavigation(HerdRecord home) =>
        Wildlife?.HunterKinds.FirstOrDefault(kind => kind.Id == home.KindId) is WildlifeKind kind ? NavigationIn(walking, BodyOf(kind)) : NavigationIn(walking);

    /// <summary>A home's floor is looked for this far under its site.</summary>
    private const double HomeFloorSearchMetres = 1.5;

    private float StandingAtHome(HerdRecord home) => GroundAt(home.Home);

    /// <summary>The step until which the test aid hides the player from every creature (#10878).</summary>
    private long unseenUntil;

    /// <summary>
    /// Test aid (#10878): no creature sees the player for some seconds, so hunters lose them where they stand and search
    /// there, by the player's own light, for captures; 0 ends it.
    /// </summary>
    internal string Unseen(double seconds)
    {
        unseenUntil = seconds <= 0 ? 0 : step + (long)Math.Ceiling(seconds * HunterRules.StepsPerSecond);
        return string.Create(CultureInfo.InvariantCulture, $"the player is unseen until step {unseenUntil} (now {step})");
    }

    internal string WeakenAll()
    {
        foreach (Creature creature in about) actors.SetHealth(creature.Who, 1);
        return string.Create(CultureInfo.InvariantCulture, $"weakened {about.Count}");
    }

    internal string Readout()
    {
        if (!started)
        {
            return "creatures: not started";
        }

        Vector3 playerWorld = player.WorldPosition;
        PlayerDefeatState vitals = player.Vitals.State;
        string rows = string.Join(" | ", about.Select(creature => string.Create(CultureInfo.InvariantCulture,
            $"id={creature.Id} kind={creature.Kind.Name} at={creature.Position.X:F2},{creature.Position.Y:F2} feet={StandingAt(creature):F2} awake={creature.Awake} route={creature.RouteOutcome} state={creature.Behavior.State} heart={(creature.Mind?.HasCourage == true ? creature.Mind.Heart.ToString() : "Steadfast")} hp={creature.HealthLeft}/{creature.MostHealth} d={CreatureSimulation.PlanarDistance(creature.Position, playerWorld):F2} shows={creature.Hunter.Member.Clip} display={creature.Hunter.ThreatSeconds:F2}{HangReadout(creature.Hunter)}{DraftReadout(creature.Hunter, creature, playerWorld)}{FoeReadout(creature)}")));
        return string.Create(CultureInfo.InvariantCulture,
            $"step={step}; active={about.Count}; roster={about.Count}; awake={about.Count(creature => creature.Awake)}; shown={about.Count(creature => creature.Awake)}; released={released}; spawnRefusals={spawnRefusals}; unroutableHomes={unroutableHomes}; resitedHomes={resitedHomes}; settled={settled}; walkedToSupport={walkedToSupport}; goalsBeside={goalsMoved}; space={PlayerSpace?.Name ?? "none"} navigation=[{string.Join(" / ", NavigationsIn(PlayerSpace ?? walking).Select(navigation => navigation.Readout()))}]; ")
            + string.Create(CultureInfo.InvariantCulture,
            $"defeated={defeated} items={player.Progress.ItemsCollected} experience={player.Progress.Experience} level={player.Progress.Level} ")
            + string.Create(CultureInfo.InvariantCulture,
            $"player={vitals.Health}/{vitals.MaximumHealth} defeats={vitals.Defeats} outcome={player.Vitals.Outcome(step)} ")
            + $"attack={LastStrike} perception={perceptionStatus} failure={lastFailure}; last={lastEvent};{FogReadout()} {rows}";
    }

    /// <summary>Publishes navigation around the player now and reports the publication.</summary>
    /// <summary>What routing has cost per update since the last reset: time (ambush, sensing and routing), navigation queries, pursuers.</summary>
    internal string RoutingReadout(bool reset)
    {
        // The cost per grid (#10925): each body size's queries and publications.
        CreatureNavigation[] grids = [.. NavigationsIn(PlayerSpace ?? walking)];
        string readout = routing.Readout() + " | " + (grids.Length == 0 ? "no grids yet" : string.Join(" | ", grids.Select(navigation => navigation.QueryReadout())))
            + $" | backingOff={about.Count(creature => creature.Awake && step < creature.BackoffUntil)}";
        if (reset) foreach (CreatureNavigation navigation in grids) navigation.ResetQueries();
        if (reset) routing.Reset();
        return readout;
    }

    /// <summary>The route from a column to the player as navigation cells (x,y,z), for diagnosis.</summary>
    internal string RouteReadout(double x, double z, double? y = null)
    {
        Vector3 feet = player.WorldFeetPosition;
        CreatureNavigation navigation = NavigationHere;
        navigation.EnsurePublished(feet);
        Vector3 from = y is double height ? new Vector3((float)x, (float)height, (float)z) : Feet(new Vector2((float)x, (float)z));
        NavigationStepResult result = navigation.Step(from, feet, 4096);
        return $"outcome={result.Outcome} visited={result.Visited} cells=" + string.Join(" ", result.Path.ToArray().Select(cell => $"{cell.X},{cell.Y},{cell.Z}"));
    }

    internal string PublishNavigation()
    {
        try
        {
            return NavigationHere.Publish(player.WorldFeetPosition);
        }
        catch (EngineCallException exception)
        {
            return $"navigation refused: {exception.Message}";
        }
    }

    /// <summary>
    /// Records <see cref="MeleeCircle"/> turn eligibility before <see cref="DecideMinds"/> runs, so neither
    /// <see cref="CreatureAct.StepBack"/> nor <see cref="Hunter.Holding"/> suppresses a <see cref="MeleeTurnKind.Wait"/>
    /// turn when choosing or leaving <c>StepBack</c> (#13246 R13246-1).
    /// </summary>
    private void RecordMeleeTurns(Vector3 playerFeet, CreatureSpace? here, HashSet<int> alerted)
    {
        meleeWaiting.Clear();
        stepMeleeTurns.Clear();
        routableBeforeDecide.Clear();
        if (here is null) return;

        bool passiveHere = IsSpacePassive(here);
        Vector2 hunted = new(playerFeet.X, playerFeet.Z);
        foreach (Creature creature in about)
        {
            bool wasPursuer = creature.Awake
                && creature.Space == here
                && !Crawls(creature)
                && (creature.Behavior.State is CreatureState.Pursuing or CreatureState.Attacking or CreatureState.Fleeing
                    || (creature.Behavior.State == CreatureState.Searching && creature.LastSeen is not null));
            if (wasPursuer)
                routableBeforeDecide.Add(creature.Id);

            if (Fighting is null) continue;

            bool forcedAttack = ForcedState(creature) is CreatureState.Pursuing or CreatureState.Attacking;
            bool eligible = creature.Awake
                && creature.HealthLeft > 0
                && !Frozen(creature)
                && !Rooted(creature)
                && !Crawls(creature)
                && creature.Space == here
                && creature.Foe is null
                && !passiveHere
                && creature.Mind?.Heart != Heart.Broken
                && creature.Behavior.State != CreatureState.Fleeing
                && ErrandState(creature) is null
                && (forcedAttack
                    || (ForcedState(creature) is null
                        && alerted.Contains(creature.Id)
                        && (creature.Behavior.State is CreatureState.Pursuing or CreatureState.Attacking or CreatureState.Alert
                            || (creature.Behavior.State == CreatureState.Idle
                                && (creature.Hunter.Threatened
                                    || (creature.Hunter.Kind.Hunt!.Display is null
                                        && Vector2.Distance(creature.Position, hunted) <= creature.Kind.ReachMetres))))));

            if (!eligible)
            {
                Fighting.ReleaseMeleeSlot(creature.Id);
                continue;
            }

            Vector3 creatureFeet = Feet(creature);
            float dist = Vector2.Distance(creature.Position, hunted);
            RustyWorlds.Walking.MeleeTurn meleeTurn = Fighting.ClaimMeleeTurn(
                creature.Id,
                creatureFeet,
                CapsuleOf(creature).Shape.Radius,
                playerFeet,
                PlayerConstants.CapsuleRadius,
                (float)creature.Kind.HaltDistanceMetres,
                inReach: dist <= creature.Kind.HaltDistanceMetres + MeleeInReachSlackMetres,
                step: (ulong)Math.Max(0L, step),
                seconds: MeleeCircleStepSeconds);
            stepMeleeTurns[creature.Id] = meleeTurn;
            if (meleeTurn.Kind == RustyWorlds.Walking.MeleeTurnKind.Wait)
                meleeWaiting.Add(creature.Id);
        }
    }

    /// <summary>
    /// Gives each awake pursuer its next waypoint along the Engine's navigation (#9531), honoring the current
    /// <see cref="Creature.ChosenAct"/> and recorded <see cref="MeleeTurn"/> before moving (#13246 R13246-1).
    /// Navigation is published only while someone pursues. A pursuer keeps the whole path one query returns and
    /// walks it cell by cell, asking again only when the path is used up, the player has moved
    /// <see cref="ReplanMetres"/> from where it led, navigation was published again, or the pursuer
    /// is stuck. A failed query backs off, doubling to <see cref="MaximumBackoffSteps"/>, so a pursuer
    /// with no route waits instead of asking every update. Only a routed waypoint moves a pursuer.
    /// </summary>
    private void Route(Vector3 playerFeet, CreatureSpace? here)
    {
        // A searcher (#10876) is routed as a pursuer is, to where it last saw the player; routes are the player's space's.
        // A wall runner (#10975) runs its own surface paths.
        Creature[] pursuers = [.. about.Where(creature => creature.Awake && here is not null && creature.Space == here && !Crawls(creature)
            && (creature.Behavior.State is CreatureState.Pursuing or CreatureState.Attacking or CreatureState.Fleeing
                || (creature.Behavior.State == CreatureState.Searching && creature.LastSeen is not null))
            && (routableBeforeDecide.Contains(creature.Id)
                || meleeWaiting.Contains(creature.Id)
                || creature.ChosenAct is CreatureAct.StepBack or CreatureAct.Flank or CreatureAct.HoldRing or CreatureAct.Flee))];
        foreach (Creature idle in about.Where(creature => !pursuers.Contains(creature)))
        {
            idle.Waypoint = null;
            meleeWaiting.Remove(idle.Id);
            stepMeleeTurns.Remove(idle.Id);
            Fighting?.ReleaseMeleeSlot(idle.Id);
        }

        if (pursuers.Length == 0)
        {
            return;
        }

        // Each body size routes on its own grid (#10925), published once an update about the player while one of its size pursues.
        HashSet<CreatureNavigation> published = [];
        try
        {
            Vector2 hunted = new(playerFeet.X, playerFeet.Z);
            int playerPursuerCount = 0;
            for (int p = 0; p < pursuers.Length; p++)
            {
                if (pursuers[p].Behavior.State is not (CreatureState.Searching or CreatureState.Fleeing)
                    && pursuers[p].Foe is null
                    && (pursuers[p].ChosenAct != CreatureAct.Display || ForcedState(pursuers[p]) is not null))
                {
                    playerPursuerCount++;
                }
            }
            foreach (Creature creature in pursuers)
            {
                if (creature.ChosenAct == CreatureAct.Flee || creature.Behavior.State == CreatureState.Fleeing)
                {
                    meleeWaiting.Remove(creature.Id);
                    stepMeleeTurns.Remove(creature.Id);
                    Fighting?.ReleaseMeleeSlot(creature.Id);
                    Vector2 threatPos = creature.Mind?.FleeFrom
                        ?? (creature.Foe is Creature fleeFoe ? fleeFoe.Position : hunted);
                    creature.Path = null;
                    creature.RoutedFrom = creature.Position;
                    creature.Waypoint = SteerFleeWaypoint(creature, threatPos);
                    continue;
                }

                CreatureNavigation navigation = NavigationOf(creature);
                if (published.Add(navigation)) Publish(navigation, playerFeet);
                bool searching = creature.Behavior.State == CreatureState.Searching;
                Creature? foe = searching ? null : creature.Foe;
                Vector3 goalFeet = searching ? creature.LastSeen!.Value : foe is null ? playerFeet : Feet(foe);
                Vector3 near = foe is null ? goalFeet : NearSide(creature, foe);
                Vector2 playerGround = searching || foe is not null ? new Vector2(near.X, near.Z) : hunted;
                double halt = searching ? WaypointArrivalMetres : creature.Kind.HaltDistanceMetres;
                // A hostile animal standing to show its threat or bite is not walking, so it is not stuck either.
                Hunter hunter = creature.Hunter;
                RustyWorlds.Walking.MeleeTurn? meleeTurn = null;
                if (searching || foe is not null)
                {
                    meleeWaiting.Remove(creature.Id);
                    stepMeleeTurns.Remove(creature.Id);
                    Fighting?.ReleaseMeleeSlot(creature.Id);
                }
                else if (Fighting is not null)
                {
                    if (stepMeleeTurns.TryGetValue(creature.Id, out RustyWorlds.Walking.MeleeTurn recordedTurn))
                    {
                        meleeTurn = recordedTurn;
                    }
                    else
                    {
                        Vector3 creatureFeet = Feet(creature);
                        float dist = Vector2.Distance(creature.Position, playerGround);
                        RustyWorlds.Walking.MeleeTurn claimed = Fighting.ClaimMeleeTurn(
                            creature.Id,
                            creatureFeet,
                            CapsuleOf(creature).Shape.Radius,
                            playerFeet,
                            PlayerConstants.CapsuleRadius,
                            (float)creature.Kind.HaltDistanceMetres,
                            inReach: dist <= creature.Kind.HaltDistanceMetres + MeleeInReachSlackMetres,
                            step: (ulong)Math.Max(0L, step),
                            seconds: MeleeCircleStepSeconds);
                        stepMeleeTurns[creature.Id] = claimed;
                        if (claimed.Kind == RustyWorlds.Walking.MeleeTurnKind.Wait)
                            meleeWaiting.Add(creature.Id);
                        meleeTurn = claimed;
                    }
                }
                if (hunter.Holding) continue;
                if (!searching && creature.ChosenAct == CreatureAct.Display && ForcedState(creature) is null)
                {
                    creature.Waypoint = null;
                    continue;
                }
                if (!searching && creature.ChosenAct == CreatureAct.StepBack)
                {
                    creature.Path = null;
                    creature.RoutedFrom = creature.Position;
                    creature.Waypoint = StepBackWaypoint(creature, playerGround);
                    continue;
                }
                if (meleeTurn is { Kind: RustyWorlds.Walking.MeleeTurnKind.Wait } waitTurn)
                {
                    Vector2 waitPoint = new(waitTurn.Point.X, waitTurn.Point.Z);
                    creature.Path = null;
                    creature.RoutedFrom = creature.Position;
                    creature.Waypoint = waitPoint;
                    continue;
                }
                if (!searching && creature.ChosenAct == CreatureAct.Flank)
                {
                    if (Flanks(creature, hunter, playerGround)) continue;
                    if (Rings(creature, hunter, playerGround)) continue;
                    if (creature.Mind?.Sight.Seen.Guarding == true)
                    {
                        creature.Path = null;
                        creature.RoutedFrom = creature.Position;
                        creature.Waypoint = GuardRoundWaypoint(creature, playerGround);
                        continue;
                    }
                }
                if (meleeTurn is { Kind: RustyWorlds.Walking.MeleeTurnKind.Slot } slotTurn && playerPursuerCount > 1)
                {
                    Vector2 slotPoint = new(slotTurn.Point.X, slotTurn.Point.Z);
                    if (here is not null && IsOpen(here, here.ToLocal(creature.Position.X, StandingAt(creature) + MeleeSlotEyeHeightMetres, creature.Position.Y), here.ToLocal(slotPoint.X, playerFeet.Y + MeleeSlotEyeHeightMetres, slotPoint.Y)))
                    {
                        creature.Path = null;
                        creature.RoutedFrom = creature.Position;
                        creature.Waypoint = slotPoint;
                        continue;
                    }
                }
                if (step < creature.BackoffUntil)
                {
                    creature.Waypoint = BeyondNavigation(creature, playerGround);
                    continue;
                }

                // A path used up beside the player needs no new one: the pursuer closes in directly.
                bool usedUp = creature.Path is Vector2[] walked && creature.PathIndex >= walked.Length
                    && Vector2.Distance(creature.Position, playerGround) > ReplanMetres;
                bool stale = creature.Path is null || usedUp
                    || Vector2.Distance(creature.PathGoal, playerGround) > ReplanMetres
                    || creature.PathRevision != navigation.Publishes
                    || creature.StuckSteps >= StuckSteps;
                // Outside the box its grid is published over (#10925), a query can only fail: it heads straight for the player as
                // one beyond navigation does, and asks once it is inside.
                if (navigation.Covers(Feet(creature)) is not null)
                {
                    creature.RouteOutcome = OutsideBox;
                    creature.Path = null;
                    if (foe is not null) GiveUp(creature, foe);
                    creature.Waypoint = BeyondNavigation(creature, playerGround);
                    continue;
                }

                // A body that has stopped sliding along what it touches is set down afresh, free of the motion it carried.
                if (creature.StuckSteps >= StuckSteps) creature.Body = null;
                if (stale && !Replan(navigation, creature, goalFeet, playerGround))
                {
                    if (foe is not null) GiveUp(creature, foe);
                    creature.Waypoint = BeyondNavigation(creature, playerGround);
                    continue;
                }

                Vector2[] cells = creature.Path!;
                while (creature.PathIndex < cells.Length && Vector2.Distance(cells[creature.PathIndex], creature.Position) <= WaypointArrivalMetres)
                {
                    creature.PathIndex++;
                }

                // Past the last cell the pursuer closes on the player directly.
                bool following = creature.PathIndex < cells.Length;
                Vector2 next = following ? cells[creature.PathIndex] : playerGround;
                // Following its path or closing on the player, a blocked pursuer is stuck; one at striking range has stopped.
                bool stuck = CreatureSimulation.NotClosing(creature.Waypoint is null ? null : creature.RoutedFrom, creature.Position, next,
                    Vector2.Distance(creature.Position, playerGround), halt, ProgressMetres);
                creature.StuckSteps = stuck ? creature.StuckSteps + 1 : 0;
                creature.RoutedFrom = creature.Position;
                creature.Waypoint = next;
            }
        }
        catch (EngineCallException failure)
        {
            lastFailure = $"navigation: {failure.Message}";
            foreach (Creature creature in pursuers)
            {
                creature.Waypoint = null;
            }
        }
    }

    /// <summary>Ask for a fresh path; a failure backs the pursuer off. Returns whether it has a path.</summary>
    private bool Replan(CreatureNavigation navigation, Creature creature, Vector3 playerFeet, Vector2 playerGround)
    {
        NavigationStepResult result = navigation.Step(Feet(creature), playerFeet);
        // Where its own grid's body cannot stand (#10925) - set down against rock, under a face too steep, dropped between
        // cells - the creature is settled on the nearest cell its grid supports and asked again; where the player stands no
        // such body could, it is routed to the nearest cell beside them that one could.
        if (result.Outcome == NavigationPathOutcome.StartNotWalkable && Settle(navigation, creature, playerFeet))
        {
            settled++;
            result = navigation.Step(Feet(creature), playerFeet);
        }

        // One set down where its grid's nearest support is too far to settle on walks to it, and is routed from there.
        if (result.Outcome == NavigationPathOutcome.StartNotWalkable && navigation.NearestSupport(Feet(creature)) is Vector3 footing)
        {
            creature.RouteOutcome = result.Outcome.ToString();
            creature.WaypointStep = step;
            creature.StuckSteps = 0;
            creature.RoutedFrom = null;
            creature.Path = [new Vector2(footing.X, footing.Z)];
            creature.PathIndex = 0;
            creature.PathGoal = playerGround;
            creature.PathRevision = navigation.Publishes;
            walkedToSupport++;
            return true;
        }

        if (result.Outcome == NavigationPathOutcome.GoalNotWalkable && navigation.NearestSupport(playerFeet) is Vector3 beside)
        {
            goalsMoved++;
            result = navigation.Step(Feet(creature), beside);
        }

        creature.RouteOutcome = result.Outcome.ToString();
        creature.WaypointStep = step;
        creature.StuckSteps = 0;
        creature.RoutedFrom = null;
        if (result.Outcome == NavigationPathOutcome.StartBlocked)
        {
            // A creature already in deep water has no route out by the map: it wades straight for the player
            // until it stands where routes start again.
            creature.Path = [];
            creature.PathIndex = 0;
            creature.PathGoal = playerGround;
            creature.PathRevision = navigation.Publishes;
            return true;
        }

        if (result.Outcome != NavigationPathOutcome.Reached)
        {
            creature.Path = null;
            creature.Waypoint = null;
            creature.BackoffSteps = creature.BackoffSteps == 0 ? FirstBackoffSteps : Math.Min(MaximumBackoffSteps, creature.BackoffSteps * 2);
            creature.BackoffUntil = step + creature.BackoffSteps;
            return false;
        }

        creature.Path = navigation.CellCentres(result.Path.Span);
        creature.PathIndex = 0;
        creature.PathGoal = playerGround;
        creature.PathRevision = navigation.Publishes;
        creature.BackoffSteps = 0;
        return true;
    }

    /// <summary>
    /// Sets a creature down on the nearest cell its grid supports on its level (#10925), one with a route to the player first, if one is within
    /// <see cref="SettleMetres"/>: its body is set
    /// down afresh there. Returns whether it moved.
    /// </summary>
    private bool Settle(CreatureNavigation navigation, Creature creature, Vector3 toward)
    {
        // Once in a while: settled, then refused again a step on, it walks to its footing instead of being set back.
        if (!HunterRules.MaySettle(step, creature.SettledStep)) return false;
        if (navigation.SettleSupport(Feet(creature), toward, CreatureNavigation.ClimbMetres, SettleMetres) is not Vector3 support) return false;
        creature.Position = new Vector2(support.X, support.Z);
        creature.Feet = support.Y;
        creature.Body = null;
        creature.SettledStep = step;
        return true;
    }

    /// <summary>The route outcome of a creature outside its grid's published box: no query is asked for it.</summary>
    internal const string OutsideBox = "OutsideBox";

    /// <summary>The furthest a creature is settled: a cell or two, so it is seen to shift, not to jump.</summary>
    private const double SettleMetres = 2.0;

    /// <summary>How many creatures a refused start has settled onto their grid, and how many routes went to a cell beside the player (#10925).</summary>
    private int settled, goalsMoved, walkedToSupport;

    private Vector3 Feet(Vector2 position) => new(position.X, GroundAt(position), position.Y);

    private Vector3 Feet(Creature creature) => new(creature.Position.X, StandingAt(creature), creature.Position.Y);

    /// <summary>
    /// A travel encounter (#9470): hostile creatures close in around the player, under the same
    /// encounter rules as the starting ones, in a wilderness region of their own. The player has
    /// just arrived, so the ambush waits until the ground around them is streamed and they come down
    /// on it, and takes only ground with a route to the player; it gives up after <see cref="AmbushPatienceSteps"/>.
    /// </summary>
    internal void Ambush(int count)
    {
        ambushes++;
        ambushWaiting = count;
        ambushPlaced = 0;
        ambushLooked = 0;
        ambushGoalFor = null;
        ambushColumns.Clear();
        lastEvent = $"ambush: {count} hostile creature(s) waiting for the ground to stream";
    }

    /// <summary>How many creatures of an ambush are still to come or still after the player (#12752).</summary>
    internal int AmbushLeft => ambushWaiting + ambushers.Count;

    /// <summary>The player has slipped away from an ambush (#12752): who was to come stays away, and who was after them is left behind.</summary>
    internal void SlipFromAmbush()
    {
        ambushWaiting = 0;
        SendHome(ambushers);
        ambushers.Clear();
    }

    /// <summary>Lets go of the ambushers who are dead, have given up or were left behind.</summary>
    private void FollowAmbushers(Vector3 playerWorld)
    {
        for (int i = ambushers.Count - 1; i >= 0; i--)
        {
            Creature one = ambushers[i];
            if (one.Awake && one.HealthLeft > 0 && one.Behavior.State is CreatureState.Alert or CreatureState.Pursuing or CreatureState.Attacking or CreatureState.Searching
                && CreatureSimulation.PlanarDistance(one.Position, playerWorld) <= one.Hunter.Kind.Hunt!.SightMetres) continue;
            ambushers.RemoveAt(i);
        }
    }

    /// <summary>Looks for places for what an ambush still owes, until it has them all or its patience is over.</summary>
    private void CloseAmbush(uint steps)
    {
        if (ambushWaiting <= 0) return;
        Vector3 feet = player.WorldFeetPosition;
        if (!walking.IsResident(Feet(new Vector2(feet.X, feet.Z)) - Vector3.UnitY)) return;
        if (Wildlife is null) return;
        PlaceAmbush(feet, Wildlife.HunterKinds.First());
        ambushLooked += steps;
        if (ambushWaiting > 0 && ambushLooked < AmbushPatienceSteps) return;
        lastEvent = $"ambush: {ambushPlaced} hostile creature(s) close in{(ambushWaiting > 0 ? $", {ambushWaiting} found no way to the player" : "")}";
        ambushWaiting = 0;
    }

    /// <summary>Place what an ambush still owes, on streamed ground with a route to the player.</summary>
    private void PlaceAmbush(Vector3 feet, WildlifeKind hunter)
    {
        // The ambush's columns are tried on its hunter's own grid (#10925).
        CreatureNavigation navigation = NavigationIn(walking, BodyOf(hunter));
        try
        {
            Publish(navigation, feet);
            (long, (long, long, long)) now = (navigation.Publishes, ((long)Math.Floor(feet.X), (long)Math.Floor(feet.Y), (long)Math.Floor(feet.Z)));
            if (ambushGoalFor != now)
            {
                // Other ground or another goal may have a way from the columns refused before.
                ambushGoalFor = now;
                ambushGoal = navigation.NearestSupport(feet);
                ambushRefused.Clear();
            }

            // There is none under one who still falls onto the ground they arrived over (#12752).
            if (ambushGoal is not Vector3 goal) return;
            // A few columns per update, each with a small search; a column refused once is not tried again.
            int checks = 0;
            int placed = Place(ambushWaiting, AmbushRegionBase + ambushes, new Vector2(feet.X, feet.Z),
                CreatureSpawnPlan.AmbushMinimumDistanceMetres, CreatureSpawnPlan.AmbushMaximumDistanceMetres, CreatureSpawnPlan.MinimumSeparationMetres, ambushColumns,
                column =>
                {
                    if (ambushRefused.Contains(column) || !walking.IsResident(Feet(column) - Vector3.UnitY) || checks >= AmbushChecksPerUpdate) return false;
                    checks++;
                    bool routed = navigation.Step(Feet(column), goal, AmbushVisitedCells).Outcome == NavigationPathOutcome.Reached;
                    if (!routed) ambushRefused.Add(column);
                    return routed;
                },
                (at, site) =>
                {
                    // It knows that somebody is here: one with a tree or a hill between goes and looks (#12746).
                    Creature comes = Come(new HerdRecord($"{hunter.Id}@ambush#{++hunterRegions}", hunter.Id, at, 1) { Passing = true }, hunter, walking, site, at, null, 0);
                    Vector2 toPlayer = new Vector2(feet.X, feet.Z) - at;
                    if (toPlayer.LengthSquared() > 1e-6f)
                        comes.Hunter.Member.Yaw = MathF.Atan2(toPlayer.X, -toPlayer.Y);
                    comes.Behavior = comes.Behavior with { State = CreatureState.Alert };
                    comes.LastSeen = feet;
                    ambushers.Add(comes);
                });
            ambushWaiting -= placed;
            ambushPlaced += placed;
        }
        catch (EngineCallException failure)
        {
            lastFailure = $"ambush navigation: {failure.Message}";
        }
    }

    /// <summary>What a navigation projection for another body costs over the creatures' box (#10567), on a grid of its own that no creature routes on.</summary>
    internal string MeasureNavigation(CharacterControllerConfig character)
    {
        try
        {
            return NavigationHere.MeasureBody(player.WorldFeetPosition, character);
        }
        catch (EngineCallException exception)
        {
            return $"navigation refused: {exception.Message}";
        }
    }

    /// <summary>
    /// Ground where no creature is placed (#9895): a town and its surroundings are a sanctuary. The
    /// product decides where towns stand; null places creatures anywhere the encounter rules allow.
    /// </summary>
    internal Func<double, double, bool>? Sanctuary { get; set; }

    /// <summary>Finds columns of the open ground for some creatures, and has one come to each. Answers how many did.</summary>
    /// <param name="placed">Columns filled already, kept across updates by a pending ambush (#9531): none is filled again,
    /// and new creatures keep their separation from all of them.</param>
    private int Place(int count, long regionId, Vector2 around, int minimumMetres, int maximumMetres, double separationMetres,
        List<(long X, long Z)> placed, Func<Vector2, bool>? usable, Action<Vector2, EncounterSite> comes)
    {
        TerrainEncounterFacts facts = new(terrain.Recipe);
        List<(long X, long Z)> chosen = CreatureSpawnPlan.Choose(
            CreatureSpawnPlan.Candidates((long)Math.Floor(around.X), (long)Math.Floor(around.Y), minimumMetres, maximumMetres),
            placed, count, column =>
            {
                if (usable?.Invoke(new Vector2(column.X + CellCentre, column.Z + CellCentre)) == false
                    || Sanctuary?.Invoke(column.X + CellCentre, column.Z + CellCentre) == true
                    || !facts.TryDescribe(RegionKind.Wilderness, regionId, column.X, column.Z, out EncounterSite site))
                {
                    return false;
                }

                if (Refusal(site) is string reason)
                {
                    spawnRefusals++;
                    lastEvent = $"refused ({column.X}, {column.Z}): {reason}";
                    return false;
                }

                comes(new Vector2(column.X + CellCentre, column.Z + CellCentre), site);
                return true;
            }, separationMetres);
        return chosen.Count;
    }

    /// <summary>
    /// Asks the Engine which creatures can see the player - line of sight and occlusion only; the
    /// sight range itself is the behaviour's planar rule - in one query for everyone about. One sees
    /// them if nothing solid stands before their middle or before their eyes (#12708).
    /// A creature the Engine does not answer for senses nothing this update, and a refused query
    /// is reported rather than guessed around.
    /// </summary>
    /// <param name="here">The player's space: only its creatures look, on its session (#10876).</param>
    private HashSet<int> Sense(Vector3 playerWorld, CreatureSpace here)
    {
        HashSet<int> senses = [];
        // A fog foe hunts by what it hears (#10985), but still looks: its sight is only the clear line a bite needs (R10985-1).
        bool Looks(Creature creature) => creature.Space == here && Senses(creature);
        if (!about.Exists(Looks))
        {
            return senses;
        }

        PerceptionObserver[] observers = about.Where(Looks).Select(creature => new PerceptionObserver(
            ProductIds.CreatureObserverBase + (ulong)creature.Id,
            CrawlerEye(creature) ?? here.ToLocal(creature.Position.X, StandingAt(creature) + EyeHeightMetres, creature.Position.Y),
            Vector3.UnitZ,
            CreatureSimulation.EngineSightRadius(creature.Kind.Tuning.SightRange * SightScale(creature), here.MaximumHeightDifference),
            AllAroundFacingCosine,
            FullEvidence)).ToArray();
        PerceptionTarget[] targets =
        [
            new PerceptionTarget(ProductIds.PlayerEntity, here.ToLocal(playerWorld)),
            new PerceptionTarget(ProductIds.PlayerEyes, here.ToLocal(player.WorldEyePosition)),
        ];
        ReadOnlyMemory<SpatialEntityCollider> shutDoors = ExtraSightColliders?.Invoke(here.Session) ?? ReadOnlyMemory<SpatialEntityCollider>.Empty;
        try
        {
            uint cursor = 0;
            uint casts = 0;
            uint occluded = 0;
            uint beyond = 0;
            while (true)
            {
                PerceptionReadoutResult page = engine.Perception.QueryVisibility(new PerceptionQueryRequest(
                    here.Session, observers, targets, shutDoors,
                    cursor, (uint)(observers.Length * targets.Length)));
                foreach (PerceptionPair pair in page.Pairs.Span)
                {
                    // The Engine names every pair within the distance, those with something between them too.
                    // Preserve which target sightline(s) cleared geometry so downstream smoke filtering never
                    // counts a ray that solid cover already blocked (R12436-2).
                    if (pair.Kind == PerceptionPairKind.Visible)
                    {
                        int observerId = (int)(pair.Observer - ProductIds.CreatureObserverBase);
                        SightLineMask line = pair.Target == ProductIds.PlayerEyes
                            ? SightLineMask.Eyes
                            : pair.Target == ProductIds.PlayerEntity
                                ? SightLineMask.Middle
                                : SightLineMask.None;
                        if (line != SightLineMask.None)
                        {
                            senses.Add(observerId);
                            visibleSightLines[observerId] = visibleSightLines.GetValueOrDefault(observerId) | line;
                        }
                    }
                }

                casts += page.VisibilityCasts;
                occluded += page.OcclusionRejects;
                beyond += page.DistanceRejects;
                if (!page.HasNextPairCursor)
                {
                    break;
                }

                cursor = page.NextPairCursor;
            }

            perceptionStatus = string.Create(CultureInfo.InvariantCulture,
                $"visible={senses.Count} casts={casts} occlusionRejects={occluded} beyondQueryRadius={beyond}");
        }
        catch (EngineCallException exception)
        {
            perceptionStatus = "refused";
            lastFailure = $"perception: {exception.Message}";
        }

        return senses;
    }

    /// <summary>
    /// Whether a creature looks for the player this update: any awake one, but one lying at rest only once the player is
    /// near enough to wake it (#10876), so a cave's resting population costs no sight.
    /// </summary>
    private bool Senses(Creature creature) => creature.Awake
        && (creature.Behavior.State != CreatureState.Resting
            || Vector3.Distance(Feet(creature), player.WorldFeetPosition) <= creature.Kind.Tuning.WakeRange * SightScale(creature) + EyeHeightMetres);

    /// <summary>The overworld ground of a column, from above: where a creature placed on the open ground is first set down.</summary>
    private float GroundAt(Vector2 position) =>
        walking.GroundAt(position.X, position.Y);

    /// <summary>The height a creature stands at: carried with it once known, else its column's ground in its space.</summary>
    private float StandingAt(Creature creature) => creature.Feet ?? SpaceOf(creature).GroundAt(creature.Position.X, creature.Position.Y);

    /// <summary>
    /// A creature not moved as a body keeps its feet on the surface below its reach from where they were
    /// (#9734), never the top of its column: under a roof it stays on the floor it walked onto. One with a
    /// body stands where each update's step leaves it (#9737).
    /// </summary>
    private void Follow(Creature creature)
    {
        if (creature.Body is not null) return;
        creature.Feet = CreatureSpaceRules.Followed(creature.Space, Feet(creature), CreatureNavigation.ClimbMetres) ?? creature.Feet;
    }
}
