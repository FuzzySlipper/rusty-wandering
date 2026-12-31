using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using CraftSurvive.Game.Modules.Actors;
using CraftSurvive.Game.Modules.Combat;
using CraftSurvive.Game.Modules.Content;
using CraftSurvive.Game.Modules.Creatures;
using CraftSurvive.Game.Modules.Feedback;
using CraftSurvive.Game.Modules.Noticing;
using CraftSurvive.Game.Modules.Player;
using CraftSurvive.Game.Modules.Rpg;
using CraftSurvive.Game.Modules.Sky;
using CraftSurvive.Game.Modules.Terrain;
using CraftSurvive.Game.Modules.World;
using CraftSurvive.Game.Modules.WorldGen;
using Rusty.Engine;
using Rusty.Engine.Entities;
using Rusty.Engine.Mechanics;
using RustyWorlds.Actors;
using RustyWorlds.Developing;
using RustyWorlds.Walking;
using VoxelAddress = CraftSurvive.Game.Modules.Terrain.VoxelAddress;

namespace CraftSurvive.Game.Modules.Wildlife;

/// <summary>
/// Wildlife in the running product (#10567), apart from the hostile walkers. Each update it reads
/// the player and the world's clock, sleeps herds that left the player's reach, wakes seeded herds
/// whose range puts them near, lets <see cref="WildlifeRules"/> decide every awake animal, applies
/// the decided velocities as body steps against the world's collision, and publishes their bodies.
/// A herd may stand past the near ground's edge, on the recipe's surface, seen across open country.
///
/// It owns the herds' homes and the awake herds; bodies and appearances are derived from them. Who
/// is left of each herd, and how hurt, the actors keep (<see cref="GameActors"/>, #12607): an awake
/// herd's animals are actors here, and one that sleeps lets them go home. Every number it behaves by
/// comes from the kinds' content.
/// </summary>
internal sealed partial class WildlifeModule : IProductModule, IExplains
{
    /// <summary>Herds wake and sleep this often (updates): the homes round the player are not walked every frame.</summary>
    private const int WakeEverySteps = 30;

    /// <summary>A body is aimed this far past where it should get to, so the Engine's step never brakes short of it.</summary>
    private const float AimPastMetres = 1f;

    /// <summary>Moving less than this in an update is standing still: no body step is asked for.</summary>
    private const double StillMetres = 1e-3;

    /// <summary>A shore is found by stepping back from the water toward the herd's home this far at a time.</summary>
    private const double ShoreStepMetres = 2;

    /// <summary>A debug herd starts this far beyond its kind's notice distance east of the player, calm.</summary>
    private const double SpawnBeyondNoticeMetres = 10;

    /// <summary>Overworld near-miss herd defense reach &amp; physical path-clearance constants (#13266 R13266-2).</summary>
    private const float DefenderReachFromPreyMetres = 10.0f;
    private const float PreyCloseStrikeMetres = 3.5f;
    private const float StrongDefenderScoreBonus = 4.0f;
    internal const float MaxNearMissVerticalGapMetres = 2.0f;
    private const float MinNearMissBodyHeightMetres = 0.5f;
    private const float NearMissLowerBodyShare = 0.45f;
    private const float NearMissLowerBodyMinMetres = 0.35f;
    private const float NearMissLowerBodyMaxMetres = 1.1f;
    private const float NearMissUpperBodyShare = 0.75f;
    private const float NearMissUpperBodyMinMetres = 0.5f;
    private const float NearMissUpperBodyMaxMetres = 2.0f;
    private const float NearMissMinRayMetres = 0.05f;
    private const float AlarmVerticalSlopeShare = 0.5f;

    private readonly IEngineContext engine;
    private readonly ProductContent content;
    private readonly TerrainWorld terrain;
    private readonly PlayerController player;
    private readonly WorldFrame frame;
    private readonly Func<WorldTime> clock;
    private readonly Cues cues;
    private WildlifePresentation? presentation;
    private readonly List<WildlifeHerd> awake = [];
    private readonly List<WildlifeFallen> fallen = [];
    /// <summary>The walking session as a space (#10876): the overworld and its caves, where the herds live.</summary>
    private readonly Creatures.WalkingCreatureSpace walking;

    /// <summary>Each space's physics world for its dead (#10876): the walking session's, and any separate space's a hunter fell in.</summary>
    private readonly Dictionary<Creatures.CreatureSpace, WildlifeRagdolls> ragdolls = [];
    private readonly Dictionary<WildlifeMember, MemberBody> bodies = [];
    private readonly Dictionary<(string Kind, WildlifeSizeClass SizeClass), CharacterControllerConfig> configs = [];
    private readonly Dictionary<string, Vector2?> waters = [];
    private readonly Dictionary<string, int> waterRings = [];
    private int hops;
    private readonly Dictionary<int, RiverBank[]> riverBanks = [];
    private readonly GameActors actors;
    private WildlifeCatalog? catalog;
    private WildlifeHomes? homes;
    private WildlifeActors? animals;
    private ulong bodySequence;
    private long step;

    /// <summary>The step the herds near were last looked for; none when the player has just come to the land, or every herd was put to sleep.</summary>
    private long? lastWakeStep;
    private bool started;
    private string lastEvent = "none";

    /// <summary>What the updates have cost since the last readout: wall time, body steps asked and refused, and moves along the ground.</summary>
    private (double Total, int Count, double Worst, long Steps, long Refused, long Glides) cost;

    /// <summary>The worst a wake pass and a herd's water search have cost since the last readout: both run now and then, not every update.</summary>
    private (double Wake, double Water) parts;

    /// <summary>
    /// What stands for one animal here: which actor it is and its health, the body its steps carry and the height its feet
    /// stand at. Of a hostile one lying dead it has only who it is and its feet: the creature rules moved it.
    /// </summary>
    private sealed class MemberBody
    {
        internal required ActorId Who { get; init; }

        internal Track? Health { get; init; }

        internal CreatureBodyState? Body { get; set; }

        internal float Feet { get; set; }

        /// <summary>Where its actor was last stood.</summary>
        internal Vector2 Stood { get; set; }

        /// <summary>Per-animal <see cref="Chooser{T}"/>/<see cref="ChoosingMind{T}"/> for reactive grazing decisions and Developer Tools <c>Explain</c> (#13246).</summary>
        internal WildlifeMind? Mind { get; init; }
    }

    internal WildlifeModule(IEngineContext engine, ProductContent content, GameActors actors, TerrainWorld terrain,
        PlayerController player, WorldFrame frame, Creatures.WalkingCreatureSpace walking, Func<WorldTime> clock, Cues cues)
    {
        this.walking = walking ?? throw new ArgumentNullException(nameof(walking));
        this.engine = engine ?? throw new ArgumentNullException(nameof(engine));
        this.actors = actors ?? throw new ArgumentNullException(nameof(actors));
        this.content = content ?? throw new ArgumentNullException(nameof(content));
        this.terrain = terrain ?? throw new ArgumentNullException(nameof(terrain));
        this.player = player ?? throw new ArgumentNullException(nameof(player));
        this.frame = frame ?? throw new ArgumentNullException(nameof(frame));
        this.clock = clock ?? throw new ArgumentNullException(nameof(clock));
        this.cues = cues ?? throw new ArgumentNullException(nameof(cues));
        // A body's step carries session-local positions; when the world's origin moves, each is set down afresh.
        frame.Rebased += _ =>
        {
            foreach (MemberBody body in bodies.Values) body.Body = null;
        };
        actors.Died += (_, actor) =>
        {
            if (actor.TryGet(out WildlifeMember? animal))
            {
                int slash = animal.Name.LastIndexOf('/');
                string herdKey = slash > 0 ? animal.Name[..slash] : animal.Name;
                Noticing?.ForgetHolder(WanderingNoticingIds.WildlifeId(herdKey, animal.Number));
                Fell(animal);
            }
        };
        // Whoever goes for good takes their body along.
        actors.Left += (who, _) => ForgetFallen(body => bodies[body.Member].Who == who);
    }

    /// <summary>
    /// The caves near the player whose layouts are known (#10876): what each offers its animals. The dungeon module reads
    /// them from the caves it has admitted; null holds no cave animals.
    /// </summary>
    internal Func<IReadOnlyList<CaveSites>>? CavesNear { get; set; }

    /// <summary>The small cave creatures (#10876), made once wildlife starts.</summary>
    private CaveAmbience? ambience;

    /// <summary>Cave homes of small creatures that found no resident floor yet, by cave.</summary>
    private readonly Dictionary<string, IReadOnlyList<CaveAmbientHome>> ambientWaiting = [];

    /// <summary>Ground no herd calls home or heads for (#9895): the towns' sanctuary. The product decides where towns stand.</summary>
    internal Func<double, double, bool>? Sanctuary { get; set; }

    internal IReadOnlyList<AppearanceFact> AppearanceFacts => presentation?.Facts ?? [];

    /// <summary>Called by the product root once it has published a snapshot of <see cref="AppearanceFacts"/>.</summary>
    internal void AfterAppearanceSnapshot(bool drawn) => presentation?.Meshes.AfterSnapshot(drawn);

    /// <summary>Hangs worn pieces from their joints before a snapshot that draws wildlife (#10956).</summary>
    internal void BeforeAppearanceSnapshot(bool drawn) => presentation?.Meshes.BeforeSnapshot(drawn);

    private WildlifeCatalog Catalog => catalog ?? throw new InvalidOperationException("wildlife has not started");

    private WildlifeHomes Homes => homes ?? throw new InvalidOperationException("wildlife has not started");

    private WildlifeActors Animals => animals ?? throw new InvalidOperationException("wildlife has not started");

    private ulong Seed => terrain.Recipe.Contract.Seed;

    public void Start()
    {
        if (started) return;
        catalog ??= WildlifeKinds.Parse(content.ReadText(WildlifeKinds.ContentPath));
        if (presentation is null)
        {
            WildlifeMeshBodies meshes = new(engine, content, frame, catalog.Animation, GroundIn, Seed, RagdollsIn);
            foreach (WildlifeKind kind in catalog.Kinds.Where(kind => kind.Mesh is not null)) meshes.Prepare(kind);
            foreach (CaveAmbientKind kind in catalog.CaveAmbient.Where(kind => kind.Mesh is not null)) meshes.Prepare(kind);
            presentation = new WildlifePresentation(engine, frame, meshes);
        }

        homes ??= new WildlifeHomes(catalog, Seed, BiomeAt, (x, z) => Sanctuary?.Invoke(x, z) == true, terrain.Recipe.Regions is null ? null : RiversIn);
        actors.Wildlife = animals ??= new WildlifeActors(actors, catalog, Seed);
        ambience ??= new CaveAmbience(Seed, AmbientFloor);
        started = true;
    }

    /// <summary>The floor under a small cave creature: the Engine's standing surface a little above where it stands, within a step.</summary>
    private float? AmbientFloor(double x, double z, double from) => terrain.GroundBelow(x, z, from, AmbientReachMetres);

    /// <summary>A small creature finds its floor within this much above and below where it was.</summary>
    private const double AmbientReachMetres = 1d;

    /// <summary>
    /// Takes up the caves near the player (#10876): a cave newly known seeds its homes and its small creatures; one no longer
    /// near lets them go.
    /// </summary>
    private void FollowCaves()
    {
        IReadOnlyList<CaveSites> near = CavesNear?.Invoke() ?? [];
        HashSet<string> keys = [.. near.Select(sites => sites.Key)];
        foreach (string gone in Homes.Caves.Where(key => !keys.Contains(key)).ToArray())
        {
            Homes.RemoveCave(gone);
            caveRuins.Remove(gone);
            ambientWaiting.Remove(gone);
            Ambience.Remove(creature => creature.Home.Cave == gone);
            lastEvent = $"cave {gone} let go";
        }

        foreach (CaveSites sites in near)
        {
            if (!Homes.Caves.Contains(sites.Key))
            {
                (IReadOnlyList<HerdRecord> held, bool fresh) = Homes.AddCave(sites.Key, CaveFauna.Homes(sites, Catalog, Seed));
                if (fresh) foreach (HerdRecord home in held) Animals.Forget(home);
                if (sites.Ruin is RuinSites ruin) caveRuins[sites.Key] = ruin.Readout();
                ambientWaiting[sites.Key] = CaveFauna.Ambient(sites, Catalog, Seed);
                lastEvent = $"cave {sites.Key} seeded";
            }

            if (ambientWaiting.TryGetValue(sites.Key, out IReadOnlyList<CaveAmbientHome>? waiting))
            {
                IReadOnlyList<CaveAmbientHome> left = Ambience.Add(waiting);
                if (left.Count == 0) ambientWaiting.Remove(sites.Key);
                else ambientWaiting[sites.Key] = left;
            }
        }
    }

    private CaveAmbience Ambience => ambience ?? throw new InvalidOperationException("wildlife has not started");

    public void Update(ProductStep time)
    {
        if (!started) return;
        if (!walking.Live)
        {
            // The herds live in the walking session (#10876, Do 2) and sleep with it while the player is in another space;
            // hostile animals living in that space are drawn there, with their dead.
            if (awake.Count > 0 || Ambience.Creatures.Count > 0 || fallen.Any(body => body.Space is null)) SleepAll(overworldOnly: true);
            lastWakeStep = null;
            Vector3 elsewhere = player.WorldPosition;
            Vector2 standing = new(elsewhere.X, elsewhere.Z);
            Decay(standing, time.ElapsedSeconds);
            Presentation.Sync([], fallen, Hunters?.Invoke() ?? [], FeetOf, standing, time.ElapsedSeconds, seals: Seals?.Invoke());
            UpdateRagdolls(time);
            return;
        }

        // Back in the walking session, the dead of a space it left go with it.
        if (fallen.Any(body => body.Space is not null)) ForgetFallen(body => body.Space is not null);

        long began = Stopwatch.GetTimestamp();
        step = time.Step;
        WorldTime now = clock();
        Vector3 at = player.WorldPosition;
        // An update can admit several steps, so the pass is due on passing a multiple, not only on landing on one.
        // Where nobody is found it is no oftener: the search is dear, and most of the land has no herd in reach.
        if (lastWakeStep is not long last || step / WakeEverySteps != last / WakeEverySteps)
        {
            lastWakeStep = step;
            long waking = Stopwatch.GetTimestamp();
            FollowCaves();
            Sleep(at);
            Wake(at, now);
            parts.Wake = Math.Max(parts.Wake, Stopwatch.GetElapsedTime(waking).TotalMilliseconds);
        }

        Vector2 here = new(at.X, at.Z);
        Vector2? sensed = player.Vitals.IsDown ? null : here;
        float dt = (float)Math.Max(0d, time.ElapsedSeconds);
        foreach (WildlifeHerd herd in awake)
        {
            foreach (WildlifeMember member in herd.Members)
                if (bodies[member].Health is Track health) member.HealthLeft = health.Current / health.MaximumValue;
            Func<WildlifeMember, bool>? canSensePlayer = Noticing is WanderingNoticingModule noticing
                ? member => noticing.IsWildlifeAwareOfPlayer(herd.Key, member.Number)
                : null;
            Vector2? herdWater = WaterFor(herd);
            WildlifeRules.Decide(herd, new HerdFacts(sensed, now, Seed, herdWater, Allowed, Excluded, canSensePlayer), Catalog, time.ElapsedSeconds);
            UpdateHerdMinds(herd, herdWater, dt);
            Apply(herd, here, time.ElapsedSeconds);
        }

        Decay(here, time.ElapsedSeconds);
        Ambience.Update(at, time.ElapsedSeconds);
        Presentation.Sync(awake, fallen, Hunters?.Invoke() ?? [], FeetOf, here, time.ElapsedSeconds, Ambience.Creatures, Seals?.Invoke());
        UpdateRagdolls(time);
        double milliseconds = Stopwatch.GetElapsedTime(began).TotalMilliseconds;
        cost = (cost.Total + milliseconds, cost.Count + 1, Math.Max(cost.Worst, milliseconds), cost.Steps, cost.Refused, cost.Glides);
    }

    /// <summary>A fresh session over the same world: the herds sleep, and what has happened to them stays, as the world's other saves do.</summary>
    public void Restart()
    {
        SleepAll();
        lastEvent = "restarted";
    }

    public void Dispose()
    {
        awake.Clear();
        fallen.Clear();
        bodies.Clear();
        presentation?.Dispose();
        foreach (WildlifeRagdolls world in ragdolls.Values) world.Dispose();
        ragdolls.Clear();
        started = false;
    }

    /// <summary>
    /// The biome under a point, from the continent's own map: a region is a kilometre across, so its
    /// biomes need no finer detail, and the walked geography would build region tiles to answer.
    /// </summary>
    private WildlifePresentation Presentation => presentation ?? throw new InvalidOperationException("wildlife has not started");

    private Vector2 Here
    {
        get
        {
            Vector3 at = player.WorldPosition;
            return new Vector2(at.X, at.Z);
        }
    }

    private MapBiome BiomeAt(double x, double z) => WorldMap.Biome(terrain.Recipe.Map.Sample(x, z));

    /// <summary>The walked rivers in a rectangle, as points along them. A reach is shaped once, however many regions it crosses.</summary>
    private IReadOnlyList<RiverBank> RiversIn(double minX, double minZ, double maxX, double maxZ)
    {
        MapDrainage drainage = terrain.Recipe.Regions!.Drainage;
        return WildlifeRivers.RiversIn(drainage.ReachesWithin(minX, minZ, maxX, maxZ), drainage.Shaped, riverBanks, minX, minZ, maxX, maxZ);
    }

    /// <summary>Ground no animal stands on or crosses: the towns' sanctuary.</summary>
    private bool Excluded(Vector2 point) => Sanctuary?.Invoke(point.X, point.Y) == true;

    /// <summary>
    /// Ground a herd may head for: outside the towns' sanctuary, and dry on the continent's map, so a
    /// goal never stands in the sea or a lake. The map answers for ground far from the player without
    /// building its region tiles.
    /// </summary>
    private bool Allowed(Vector2 point)
    {
        if (Excluded(point)) return false;
        MapSample map = terrain.Recipe.Map.Sample(point.X, point.Y);
        return map.Elevation >= Math.Max(GenerationConstants.WaterLevel, map.LakeSurface);
    }

    private float FeetOf(WildlifeMember member) => bodies.TryGetValue(member, out MemberBody? body) ? body.Feet : GroundOf(member.Position.X, member.Position.Y);

    /// <summary>
    /// The ground at a point: the Engine's standing surface on resident ground, else the height the far
    /// field draws, which costs no block search.
    /// </summary>
    private float GroundOf(double x, double z)
    {
        long cellX = (long)Math.Floor(x), cellZ = (long)Math.Floor(z);
        long surface = terrain.Recipe.SurfaceAt(cellX, cellZ);
        return terrain.IsResident(new VoxelAddress(cellX, surface, cellZ)) ? terrain.GroundAt(x, z)
            : (float)(WildlifeClips.DrawnGround(x, z, terrain.Recipe.ContinuousHeightAt) + FarGround.GroundTopFace);
    }

    /// <summary>
    /// The ground under a point near a height (#10876): the overworld's where that is near it, else the first floor below a
    /// little over the height, so an animal in a cave sits and plants its feet on the cave's floor, not the hill above.
    /// </summary>
    private float GroundNear(double x, double z, double near)
    {
        float ground = GroundOf(x, z);
        if (Math.Abs(ground - near) <= OverworldGroundMetres) return ground;
        return terrain.GroundBelow(x, z, near, AmbientReachMetres) ?? (float)near;
    }

    /// <summary>Ground this near a body's height is the overworld's under it; further, the body is somewhere below it.</summary>
    private const double OverworldGroundMetres = 4d;

    /// <summary>The dead that go: nobody finds them again, and their bodies are retired with the next sync.</summary>
    private void ForgetFallen(Func<WildlifeFallen, bool> going)
    {
        foreach (WildlifeFallen body in fallen.Where(going).ToArray())
        {
            Forget(body.Member);
            fallen.Remove(body);
        }
    }

    /// <summary>The ground under a point near a height in a space (#10876): the walking session's as the herds' own, a separate space's floor below.</summary>
    private float GroundIn(Creatures.CreatureSpace? space, double x, double z, double near) =>
        space is null || space == walking ? GroundNear(x, z, near) : space.FloorBelow(x, z, near, AmbientReachMetres) ?? (float)near;

    /// <summary>A space's physics world for its dead, made the first time one falls there.</summary>
    private WildlifeRagdolls RagdollsIn(Creatures.CreatureSpace? space)
    {
        Creatures.CreatureSpace owner = space ?? walking;
        if (ragdolls.TryGetValue(owner, out WildlifeRagdolls? world)) return world;
        return ragdolls[owner] = new WildlifeRagdolls(engine, owner, Catalog.Animation.Ragdoll);
    }

    /// <summary>Steps each space's dead; a separate space's world goes once that space is let go and none lie in it.</summary>
    private void UpdateRagdolls(ProductStep time)
    {
        foreach ((Creatures.CreatureSpace space, WildlifeRagdolls world) in ragdolls.ToArray())
        {
            if (space.Gone && world.Lying == 0)
            {
                world.Dispose();
                ragdolls.Remove(space);
                continue;
            }

            if (space.Live) world.Update(time);
        }
    }

    /// <summary>Herds whose leader has gone beyond the sleep distance sleep.</summary>
    private void Sleep(Vector3 at)
    {
        Vector2 here = new(at.X, at.Z);
        foreach (WildlifeHerd herd in awake.ToArray())
        {
            WildlifeMember leader = herd.Leader;
            if (Vector2.Distance(leader.Position, here) > Catalog.Waking.SleepMetres)
            {
                Release(herd);
                lastEvent = $"{herd.Key} slept";
            }
        }
    }

    /// <summary>
    /// Wakes the herds whose range puts them within the wake distance now, nearest first, up to the
    /// most that may be awake. A herd wakes with the animals that are left of it.
    /// </summary>
    private void Wake(Vector3 at, WorldTime now)
    {
        WildlifeWaking waking = Catalog.Waking;
        double reach = waking.WakeMetres + Catalog.Kinds.Max(kind => kind.Population.RangeMetres);
        Vector2 here = new(at.X, at.Z);
        HashSet<string> keys = [.. awake.Select(herd => herd.Key)];
        var candidates = Homes.HomesWithin(at.X, at.Z, reach)
            .Where(record => !keys.Contains(record.Key))
            .Select(record => (Record: record, Kind: Catalog.Kind(record.KindId)))
            .Select(entry => (entry.Record, entry.Kind,
                Alive: Animals.Alive(entry.Record),
                // A cave animal (#10876) is found at its home, and only within a cave's reach.
                Point: entry.Record.Floor is null ? WildlifeRules.WakePoint(entry.Record, entry.Kind, now, Seed, Catalog.Placement.HomeAttempts, Allowed) : entry.Record.Home))
            .Where(entry => entry.Alive > 0 && Vector2.Distance(entry.Point, here) <= (entry.Record.Floor is null ? waking.WakeMetres : Catalog.CaveWakeMetres))
            .OrderBy(entry => Vector2.Distance(entry.Point, here));
        foreach (var entry in candidates)
        {
            if (entry.Kind.Pressed == PressedResponse.Hunt) HunterNear?.Invoke(entry.Record, entry.Kind, entry.Point, entry.Alive);
            else if (awake.Count < waking.MostAwakeHerds) WakeAt(entry.Record, entry.Kind, entry.Point);
        }
    }

    /// <summary>A hostile animal's home has come near (#10615): the creature rules take it from here, and are told on every wake pass.</summary>
    internal Action<HerdRecord, WildlifeKind, Vector2, int>? HunterNear { get; set; }

    /// <summary>Shared Rusty Worlds Noticing owner (#13112): receives awake grazing herds and startles herds on loud sounds.</summary>
    internal WanderingNoticingModule? Noticing { get; set; }

    /// <summary>Gathers awake grazing herd animals in the walking session for shared <see cref="WanderingNoticingModule"/> (#13112).</summary>
    internal void GatherNoticingEntries(List<NoticingWildlifeEntry> into)
    {
        if (!started || !walking.Live) return;
        foreach (WildlifeHerd herd in awake)
        {
            WildlifeCapsule cap = CapsuleOf(herd.Kind);
            foreach (WildlifeMember member in herd.Members)
            {
                if (!bodies.TryGetValue(member, out MemberBody? body)) continue;
                Vector3 worldFeet = new(member.Position.X, body.Feet, member.Position.Y);
                Vector3 localFeet = frame.ToLocal(worldFeet);
                Vector2 facing = WildlifeRules.Facing(member.Yaw);
                into.Add(new NoticingWildlifeEntry(
                    HerdKey: herd.Key,
                    Number: member.Number,
                    KindId: herd.Kind.Id,
                    ActorId: body.Who,
                    LocalFeet: localFeet,
                    WorldFeet: worldFeet,
                    Forward: new Vector3(facing.X, 0f, facing.Y),
                    Body: new BodySize(cap.Radius, cap.Height),
                    NoticeMetres: (float)herd.Kind.Senses.NoticeMetres,
                    ActMetres: (float)herd.Kind.Senses.ActMetres,
                    IsAlert: member.Stage >= Wariness.Look));
            }
        }
    }

    /// <summary>Startles a grazing herd member that heard a gunshot or black-powder blast via shared Noticing (#13112).</summary>
    internal void StartleFromNoticing(string herdKey, int number, Vector3 soundWorld)
    {
        if (!started) return;
        WildlifeHerd? herd = awake.Find(h => string.Equals(h.Key, herdKey, StringComparison.Ordinal));
        if (herd is null) return;
        WildlifeMember? member = herd.Members.FirstOrDefault(m => m.Number == number);
        if (member is null || member.Hold is { Frozen: true } or { Stage: not null }) return;
        if (member.Stage < Wariness.Respond)
            member.Enter(Wariness.Respond);
        if (bodies.TryGetValue(member, out MemberBody? startledBody) && startledBody.Mind is WildlifeMind startledMind)
        {
            startledMind.NotifyAlarmHeard();
            if (!Animals.Passes(herd.Key) && startledMind.ConsumePersistenceChange())
                actors.Changed();
        }
        Vector2 away = herd.Centre - new Vector2(soundWorld.X, soundWorld.Z);
        if (away.LengthSquared() > 1e-4f)
            herd.FleeHeading = Vector2.Normalize(away);
        lastEvent = $"{herd.Key} startled by loud sound";
    }

    /// <summary>
    /// Whether a cave home could start a route (#10924 review R10924-1): ok, UNROUTABLE (why) or pending (why), as the creature
    /// rules last read it on the navigation published around the player.
    /// </summary>
    internal Func<HerdRecord, string>? HomeRouting { get; set; }

    /// <summary>The hostile animals to draw this update.</summary>
    internal Func<IReadOnlyList<Creatures.WildlifeHunter>>? Hunters { get; set; }

    /// <summary>The menders' seals to draw (#10961), from the creature rules that own them.</summary>
    internal Func<IReadOnlyList<Creatures.WildlifeSeal>>? Seals { get; set; }

    /// <summary>Extra dynamic wall/door colliders (such as shut swinging doors from <c>WorldBarriers</c>, #13108, #13266 R13266-2).</summary>
    internal Func<SpatialSession, ReadOnlyMemory<SpatialEntityCollider>>? ExtraWallColliders { get; set; }

    /// <summary>The kinds that hunt.</summary>
    internal IEnumerable<WildlifeKind> HunterKinds => Catalog.Kinds.Where(kind => kind.Pressed == PressedResponse.Hunt);

    /// <summary>
    /// Whether a herd defender and predator stand within realistic vertical strike reach of each other
    /// (overlapping body heights via <see cref="Creatures.QuarryRules.Level"/> and bounded foot-to-foot step height, #13266 R13266-2).
    /// </summary>
    internal static bool IsNearMissVerticallyReachable(
        float defenderFeetY,
        float defenderHeight,
        float predatorFeetY,
        float predatorHeight)
    {
        float safeDefenderHeight = MathF.Max(MinNearMissBodyHeightMetres, defenderHeight);
        float safePredatorHeight = MathF.Max(MinNearMissBodyHeightMetres, predatorHeight);
        float maxGap = MathF.Min(
            MaxNearMissVerticalGapMetres,
            MathF.Min(safeDefenderHeight, safePredatorHeight) + Creatures.QuarryRules.StretchMetres);
        return MathF.Abs(defenderFeetY - predatorFeetY) <= maxGap
            && Creatures.QuarryRules.Level(defenderFeetY, safeDefenderHeight, predatorFeetY, safePredatorHeight);
    }

    private static float MemberBodyHeight(WildlifeKind kind, WildlifeMember member)
    {
        double scale = member.Size * (member.Young && kind.Young is { } young ? young.Scale : 1d);
        return MathF.Max(MinNearMissBodyHeightMetres, (float)(kind.Body.HeightMetres * scale));
    }

    private static float LowerProbeOffset(float bodyHeight) =>
        Math.Clamp(bodyHeight * NearMissLowerBodyShare, NearMissLowerBodyMinMetres, NearMissLowerBodyMaxMetres);

    private static float UpperProbeOffset(float bodyHeight) =>
        Math.Clamp(bodyHeight * NearMissUpperBodyShare, NearMissUpperBodyMinMetres, NearMissUpperBodyMaxMetres);

    private bool IsNearMissRayClear(
        Vector3 fromWorld,
        Vector3 toWorld,
        ReadOnlyMemory<SpatialEntityCollider> doors)
    {
        Vector3 fromLocal = frame.ToLocal(fromWorld);
        Vector3 toLocal = frame.ToLocal(toWorld);
        Vector3 delta = toLocal - fromLocal;
        float distance = delta.Length();
        if (distance < NearMissMinRayMetres) return true;
        SpatialHit hit = engine.Spatial.CastRay(new SpatialRaycastRequest(
            walking.Session,
            fromLocal,
            delta / distance,
            distance,
            new SpatialQueryFilter(TerrainConstants.CollisionGroupAll, TerrainConstants.CollisionMaskAll),
            doors,
            ReadOnlyMemory<ulong>.Empty,
            ReadOnlyMemory<SpatialEntityCollider>.Empty));
        return !hit.Present;
    }

    private bool HasClearNearMissBodyPath(
        Vector3 memberFeet,
        float memberHeight,
        Vector3 predatorFeet,
        float predatorHeight,
        ReadOnlyMemory<SpatialEntityCollider> doors,
        Func<Vector3, bool>? isSealedOff)
    {
        if (isSealedOff?.Invoke(memberFeet) == true) return false;
        Vector3 lowFrom = memberFeet + (Vector3.UnitY * LowerProbeOffset(memberHeight));
        Vector3 lowTo = predatorFeet + (Vector3.UnitY * LowerProbeOffset(predatorHeight));
        if (!IsNearMissRayClear(lowFrom, lowTo, doors)) return false;
        Vector3 highFrom = memberFeet + (Vector3.UnitY * UpperProbeOffset(memberHeight));
        Vector3 highTo = predatorFeet + (Vector3.UnitY * UpperProbeOffset(predatorHeight));
        return IsNearMissRayClear(highFrom, highTo, doors);
    }

    /// <summary>
    /// Overworld near-miss wildlife defense (<c>wiki/wandering-years/combat-and-delving.md</c>, #13266, R13266-2):
    /// when a living overworld predator closes on an awake grazing herd with an unobstructed line, raises herd
    /// alarm so prey scatters safely and returns a physically reachable adult defender (matching height and clear
    /// unobstructed body path across terrain, solid walls, shut doors, and seals) within strike range to shake
    /// the predator's <see cref="Courage"/> and drive it off without any grazer being killed.
    /// </summary>
    internal bool TryInterceptPredatorNearMiss(
        Vector3 predatorFeet,
        float predatorHeight,
        float alarmMetres,
        float strikeMetres,
        out Vector3 defenderFeet,
        out string defenderKindId,
        out ActorId defenderWho,
        ReadOnlyMemory<SpatialEntityCollider> extraColliders = default,
        Func<Vector3, bool>? isSealedOff = null)
    {
        defenderFeet = default;
        defenderKindId = string.Empty;
        defenderWho = default;
        if (!started || !walking.Live || awake.Count == 0) return false;

        Vector2 predatorPos = new(predatorFeet.X, predatorFeet.Z);
        float safePredatorHeight = MathF.Max(MinNearMissBodyHeightMetres, predatorHeight);
        ReadOnlyMemory<SpatialEntityCollider> doors = ExtraWallColliders?.Invoke(walking.Session)
            ?? ReadOnlyMemory<SpatialEntityCollider>.Empty;
        if (doors.IsEmpty && !extraColliders.IsEmpty)
            doors = extraColliders;

        WildlifeHerd? bestHerd = null;
        WildlifeMember? bestDefender = null;
        MemberBody? bestBody = null;
        float bestScore = float.PositiveInfinity;

        foreach (WildlifeHerd herd in awake)
        {
            if (herd.Members.Count == 0) continue;

            bool herdPerceivesPredator = false;
            float nearestReachablePreyDist = float.PositiveInfinity;
            List<(WildlifeMember Member, MemberBody Body, Vector3 Feet, float Height, float Dist)> candidateAdults = [];

            foreach (WildlifeMember member in herd.Members)
            {
                if (member.Under || !bodies.TryGetValue(member, out MemberBody? memberBody)) continue;
                float d = Vector2.Distance(member.Position, predatorPos);
                if (d > alarmMetres) continue;

                Vector3 memberFeet = new(member.Position.X, memberBody.Feet, member.Position.Y);
                float memberHeight = MemberBodyHeight(herd.Kind, member);
                bool verticallyReachable = IsNearMissVerticallyReachable(memberFeet.Y, memberHeight, predatorFeet.Y, safePredatorHeight);

                // Alarm only when the herd member can actually perceive the predator across unobstructed space at a realistic elevation.
                float maxAlarmVerticalGap = MathF.Max(MaxNearMissVerticalGapMetres, d * AlarmVerticalSlopeShare);
                if (!herdPerceivesPredator
                    && MathF.Abs(memberFeet.Y - predatorFeet.Y) <= maxAlarmVerticalGap
                    && isSealedOff?.Invoke(memberFeet) != true
                    && IsNearMissRayClear(
                        memberFeet + (Vector3.UnitY * UpperProbeOffset(memberHeight)),
                        predatorFeet + (Vector3.UnitY * UpperProbeOffset(safePredatorHeight)),
                        doors))
                {
                    herdPerceivesPredator = true;
                }

                bool checkedClearPath = false;
                bool clearBodyPath = false;
                if (d <= PreyCloseStrikeMetres && verticallyReachable)
                {
                    clearBodyPath = HasClearNearMissBodyPath(memberFeet, memberHeight, predatorFeet, safePredatorHeight, doors, isSealedOff);
                    checkedClearPath = true;
                    if (clearBodyPath)
                    {
                        herdPerceivesPredator = true;
                        if (d < nearestReachablePreyDist) nearestReachablePreyDist = d;
                    }
                }

                if (!member.Young
                    && member.Hold is not { Frozen: true }
                    && d <= DefenderReachFromPreyMetres
                    && verticallyReachable
                    && (!checkedClearPath || clearBodyPath))
                {
                    candidateAdults.Add((member, memberBody, memberFeet, memberHeight, d));
                }
            }

            if (!herdPerceivesPredator) continue;

            // Scare the herd away from the encroaching predator so cute grazers scatter cleanly.
            Vector2 away = herd.Centre - predatorPos;
            if (away.LengthSquared() > 1e-4f) herd.FleeHeading = Vector2.Normalize(away);
            herd.AlarmOrigin = predatorPos;
            if (herd.Alarm < Wariness.Warn) herd.Alarm = Wariness.Warn;
            foreach (WildlifeMember member in herd.Members)
            {
                if (member.Hold is { Frozen: true } or { Stage: not null } || member.Under) continue;
                if (member.Stage < Wariness.Warn) member.Enter(Wariness.Warn);
            }

            // Prefer standing / display-charging defenders (mammoth, ground-sloth, entelodont, etc.) over flighty grazers.
            bool strongDefender = herd.Kind.Pressed is PressedResponse.Stand or PressedResponse.DisplayCharge;
            foreach (var candidate in candidateAdults)
            {
                bool inStrikeRange = candidate.Dist <= strikeMetres
                    || (nearestReachablePreyDist <= PreyCloseStrikeMetres && candidate.Dist <= DefenderReachFromPreyMetres);
                if (!inStrikeRange) continue;

                float score = candidate.Dist - (strongDefender ? StrongDefenderScoreBonus : 0f);
                if (score >= bestScore) continue;
                if (!HasClearNearMissBodyPath(candidate.Feet, candidate.Height, predatorFeet, safePredatorHeight, doors, isSealedOff))
                    continue;

                bestScore = score;
                bestHerd = herd;
                bestDefender = candidate.Member;
                bestBody = candidate.Body;
            }
        }

        if (bestHerd is null || bestDefender is null || bestBody is null)
            return false;

        // Turn the defender toward the predator only after physical reachability is confirmed.
        Vector2 toPredator = predatorPos - bestDefender.Position;
        if (toPredator.LengthSquared() > 1e-4f)
            bestDefender.Yaw = WildlifeRules.Yaw(toPredator);
        if (bestDefender.Hold is not ({ Frozen: true } or { Stage: not null }))
            bestDefender.Enter(Wariness.Respond);

        defenderFeet = new Vector3(bestDefender.Position.X, bestBody.Feet, bestDefender.Position.Y);
        defenderKindId = bestHerd.Kind.Id;
        defenderWho = bestBody.Who;
        lastEvent = $"{bestHerd.Kind.Id} defended {bestHerd.Key} against predator";
        return true;
    }

    /// <summary>Whether <paramref name="kind"/> is an Ancient ruin remnant/construct or ruin fixture (#13246).</summary>
    internal bool IsRuinConstruct(WildlifeKind kind) =>
        started && (kind.Hunt is { Fixture: not null } or { Tends: true } || WildlifeSides.Of(Catalog, kind) == WildlifeSides.Ruin);

    /// <summary>Actor id for a selected grazing herd member, or null if no longer awake (#13246).</summary>
    internal ActorId? ActorIdOf(HerdPick pick) =>
        FindMember(pick) is (_, WildlifeMember member) && bodies.TryGetValue(member, out MemberBody? body) ? body.Who : null;

    /// <summary>Actor id of the nearest awake grazing animal to <paramref name="worldPos"/>, if any (#13246).</summary>
    internal ActorId? NearestActorId(Vector3 worldPos)
    {
        if (!started || awake.Count == 0) return null;
        Vector2 at = new(worldPos.X, worldPos.Z);
        ActorId? best = null;
        float bestDistSq = float.PositiveInfinity;
        foreach (WildlifeHerd herd in awake)
        {
            foreach (WildlifeMember member in herd.Members)
            {
                if (!bodies.TryGetValue(member, out MemberBody? body)) continue;
                float dSq = Vector2.DistanceSquared(member.Position, at);
                if (dSq < bestDistSq)
                {
                    bestDistSq = dSq;
                    best = body.Who;
                }
            }
        }
        return best;
    }

    /// <summary>Contributes grazing wildlife <see cref="WildlifeMind"/> diagnostics to RustyWorlds <see cref="Inspector"/> (#13246).</summary>
    public void Explain(Inspected of)
    {
        ArgumentNullException.ThrowIfNull(of);
        if (of.Actor?.TryGet(out WildlifeMember? member) != true || member is null) return;
        if (!bodies.TryGetValue(member, out MemberBody? body) || body.Mind is null) return;
        WildlifeHerd? herd = awake.Find(h => h.Members.Contains(member));
        if (herd is not null) body.Mind.ExplainDetails(of, herd, member);
    }

    private void UpdateHerdMinds(WildlifeHerd herd, Vector2? herdWater, float seconds)
    {
        WildlifeKind kind = herd.Kind;
        bool passing = Animals.Passes(herd.Key);
        foreach (WildlifeMember member in herd.Members)
        {
            if (!bodies.TryGetValue(member, out MemberBody? body) || body.Mind is not WildlifeMind mind) continue;
            PressedResponse effective = WildlifeRules.Response(member, kind);
            bool hurtBreak = kind.Pressed is PressedResponse.Stand or PressedResponse.DisplayCharge && effective == PressedResponse.Flee;
            WildlifeMoment moment = new(
                Stage: member.Stage,
                Activity: herd.Activity,
                KindPressed: kind.Pressed,
                EffectiveResponse: effective,
                Young: member.Young,
                HurtBreak: hurtBreak,
                HasWater: herdWater is not null,
                ToWater: member.ToWater,
                Struck: member.Struck,
                PlayerDistance: (float)member.PlayerDistance,
                NoticeMetres: (float)kind.Senses.NoticeMetres,
                ActMetres: (float)kind.Senses.ActMetres);
            Vector2 goal2d = member.DartGoal ?? herd.Goal;
            mind.Update(in moment, new Vector3(goal2d.X, body.Feet, goal2d.Y), seconds);
            if (!passing && mind.ConsumePersistenceChange())
                actors.Changed();
        }
    }

    /// <summary>The capsule a kind's size class moves as.</summary>
    internal WildlifeCapsule CapsuleOf(WildlifeKind kind) => Catalog.SizeClasses[kind.Body.SizeClass];

    /// <summary>A kind's clips, for the creature rules to show.</summary>
    internal WildlifeRig RigOf(WildlifeKind kind) => Presentation.Meshes.RigOf(kind);

    /// <summary>
    /// The next of a hostile herd's living to come: the first by number that isn't about already.
    /// </summary>
    /// <param name="about">The numbers of those of its herd that the creature rules have already.</param>
    internal ActorOrigin NextOf(HerdRecord record, IReadOnlyCollection<int> about) =>
        WildlifeActors.OriginOf(record, Animals.Numbers(record).First(number => !about.Contains(number)));

    /// <summary>A hostile animal has died: it lies where it fell, as a grazing one does.</summary>
    /// <param name="from">Where the blow came from that killed it.</param>
    /// <param name="space">The space it fell in (#10876): it lies there, and falls as a ragdoll on that space's collision.</param>
    internal void LayDown(ActorId who, Creatures.Hunter hunter, float feet, Creatures.CreatureSpace space, Vector2 from)
    {
        WildlifeMember member = hunter.Member;
        member.Velocity = Vector2.Zero;
        bodies[member] = new MemberBody { Who = who, Feet = feet };
        fallen.Add(new WildlifeFallen(hunter.Kind, member, BlowOn(member, from)) { Space = space == walking ? null : space });
    }

    /// <summary>Wakes a herd's living animals: each comes as the actor it is, hurt as it was, and takes its place beside the leader.</summary>
    /// <param name="near">A height to find each animal's floor near (#10926: a test's herd on a cave floor); the overworld's ground when null.</param>
    private WildlifeHerd WakeAt(HerdRecord record, WildlifeKind kind, Vector2 point, float? near = null)
    {
        IReadOnlyList<HerdPlace> places = WildlifeRules.Places(record.Key, kind, Catalog.Behaviour, Seed, point, Animals.Numbers(record), Excluded);
        float[] floors = [.. places.Select(place => near is float y
            ? terrain.GroundBelow(place.Position.X, place.Position.Y, y, SpawnFloorReachMetres) ?? y
            : GroundOf(place.Position.X, place.Position.Y))];
        Actor[] those = actors.Call(GameActors.Land, [.. places.Select((place, i) => new Placing(WildlifeActors.OriginOf(record, place.Number),
            new Spot(GameActors.Land, new Vector3(place.Position.X, floors[i], place.Position.Y))))]);
        List<WildlifeMember> members = [];
        for (int i = 0; i < places.Count; i++)
        {
            ActorOrigin origin = WildlifeActors.OriginOf(record, places[i].Number);
            WildlifeMember member = those[i].Get<WildlifeMember>();
            (member.Position, member.Slot) = (places[i].Position, places[i].Slot);
            WildlifeMind mind = new(CreatureMind.DiceSeedFor(Seed, origin));
            if (those[i].TryGet(out MindSave? savedMind)) mind.RestoreMindSave(savedMind);
            those[i].Add<IMind>(mind.ActorMind);
            those[i].Add<IMindPersistence>(mind);
            Stand(member, bodies[member] = new MemberBody { Who = Animals.Know(record, places[i].Number), Health = GameActors.HealthOf(those[i]), Feet = floors[i], Mind = mind });
            members.Add(member);
        }

        WildlifeHerd herd = new(record, kind, members);
        for (int i = 0; i < places.Count; i++)
        {
            WildlifeMember member = members[i];
            those[i].Add(new Strikable(reach => Found(herd, member, reach)));
            those[i].Add(CombatTargetFor(herd, member, those[i]));
        }

        awake.Add(herd);
        lastEvent = string.Create(CultureInfo.InvariantCulture, $"{record.Key} woke with {members.Count} at {point.X:F0},{point.Y:F0}");
        return herd;
    }

    /// <summary>The actor stands where its animal has got to.</summary>
    private void Stand(WildlifeMember member, MemberBody body)
    {
        body.Stood = member.Position;
        actors.Roster.Walk(body.Who, new Vector3(member.Position.X, body.Feet, member.Position.Y), member.Yaw);
    }

    /// <summary>
    /// One of the animals has died, whatever killed it (#12607). One of an awake herd is out of it and lies where it stood;
    /// its death alarms the herd: the nearest takes it as a blow, and the alarm spreads from there.
    /// </summary>
    private void Fell(WildlifeMember member)
    {
        if (awake.Find(one => one.Members.Contains(member)) is not WildlifeHerd herd) return;
        herd.Remove(member);
        lastKilled = member;
        member.Velocity = Vector2.Zero;
        fallen.Add(new WildlifeFallen(herd.Kind, member, BlowOn(member, Here)));
        if (herd.Members.Count == 0) awake.Remove(herd);
        else
        {
            WildlifeMember mate = herd.Members.MinBy(other => Vector2.Distance(other.Position, member.Position))!;
            mate.Struck = true;
            Noticing?.ReportWildlifeStruck(herd.Key, mate.Number);
        }
        lastEvent = $"a {herd.Kind.Id} of {herd.Key} died";
    }

    /// <summary>A herd sleeps: its animals go home, as hurt as they are, and may be called again at once.</summary>
    private void Release(WildlifeHerd herd)
    {
        actors.SendHome([.. herd.Members.Select(member => bodies[member].Who)]);
        foreach (WildlifeMember member in herd.Members) bodies.Remove(member);
        awake.Remove(herd);
    }

    /// <summary>The way a blow from somewhere drives an animal, along the ground.</summary>
    private static Vector2 BlowOn(WildlifeMember member, Vector2 from)
    {
        Vector2 away = member.Position - from;
        return away == Vector2.Zero ? Vector2.Zero : Vector2.Normalize(away);
    }

    /// <summary>The fallen lie where they fell for a while, or until the player has gone. A body must go while the ground under it is still resident.</summary>
    private void Decay(Vector2 here, double seconds)
    {
        foreach (WildlifeFallen body in fallen.ToArray())
        {
            body.Seconds += seconds;
            if (body.Seconds < Catalog.Animation.CorpseSeconds && Vector2.Distance(body.Member.Position, here) <= Catalog.Animation.CorpseMetres) continue;
            fallen.Remove(body);
            Forget(body.Member);
        }
    }

    /// <summary>Nothing is left of a dead animal.</summary>
    private void Forget(WildlifeMember member)
    {
        if (bodies.Remove(member, out MemberBody? body)) actors.Roster.ClearBody(body.Who);
    }

    /// <summary>
    /// Where a herd drinks: the nearest open river or lake to its home inside its range, stepped back to
    /// the shore toward home. The search takes one ring an update, as water far from the player costs
    /// region tiles to read; until it ends, and if the range has none, the herd roams instead.
    /// </summary>
    private Vector2? WaterFor(WildlifeHerd herd)
    {
        if (waters.TryGetValue(herd.Key, out Vector2? found)) return found;
        long began = Stopwatch.GetTimestamp();
        WildlifePlacement placement = Catalog.Placement;
        int ring = waterRings.GetValueOrDefault(herd.Key) + 1;
        waterRings[herd.Key] = ring;
        double radius = herd.Kind.Population.RangeMetres * ring / placement.WaterRings;
        Vector2? shore = null;
        bool ended = ring >= placement.WaterRings;
        for (int heading = 0; heading < placement.WaterHeadings; heading++)
        {
            double angle = 2 * Math.PI * heading / placement.WaterHeadings;
            Vector2 point = herd.Home + new Vector2((float)(radius * Math.Sin(angle)), (float)(radius * -Math.Cos(angle)));
            if (!Drinkable(point) || Excluded(point)) continue;
            shore = Shore(point, herd.Home);
            ended = true;
            break;
        }

        if (ended)
        {
            waters[herd.Key] = shore;
            waterRings.Remove(herd.Key);
        }

        parts.Water = Math.Max(parts.Water, Stopwatch.GetElapsedTime(began).TotalMilliseconds);
        return shore;
    }

    /// <summary>The first dry ground from water toward a herd's home; null if there is none short of it.</summary>
    private Vector2? Shore(Vector2 water, Vector2 home)
    {
        Vector2 back = Vector2.Normalize(home - water);
        double distance = Vector2.Distance(home, water);
        for (double walked = ShoreStepMetres; walked < distance; walked += ShoreStepMetres)
        {
            Vector2 point = water + (back * (float)walked);
            if (!terrain.Water.Sample(point.X, point.Y).Wet) return point;
        }

        return null;
    }

    private bool Drinkable(Vector2 point)
    {
        Water.WaterSample sample = terrain.Water.Sample(point.X, point.Y);
        return sample.Wet && !sample.Ice && sample.Body is WaterBody.River or WaterBody.Lake;
    }

    /// <summary>The body a kind's animal moves as: its size class's capsule, or its young's.</summary>
    private CharacterControllerConfig Config(WildlifeKind kind, bool young)
    {
        WildlifeSizeClass sizeClass = young && kind.Young is { } small ? small.SizeClass : kind.Body.SizeClass;
        (string, WildlifeSizeClass) key = (kind.Id, sizeClass);
        if (configs.TryGetValue(key, out CharacterControllerConfig config)) return config;
        WildlifeCapsule capsule = Catalog.SizeClasses[sizeClass];
        config = CreatureBody.Configure(
            CreatureBody.Capsule(engine.Spatial.DefaultCharacterControllerConfig(), capsule.Radius, capsule.Height),
            (float)kind.Speeds.Flee);
        configs[key] = config;
        return config;
    }

    /// <summary>
    /// Moves each animal by the velocity the rules decided. Near the player the Engine's character step
    /// carries its size class's capsule against the world's collision, so it stops at what it meets and
    /// stands on what the step finds. Further out, or where the Engine finds the body lodged, it follows
    /// the ground instead: a step costs far more than a cast down. A still animal asks for neither.
    /// </summary>
    private void Apply(WildlifeHerd herd, Vector2 here, double seconds)
    {
        foreach (WildlifeMember member in herd.Members)
        {
            CharacterControllerConfig config = Config(herd.Kind, member.Young);
            MemberBody state = bodies[member];
            if (member.Hold is { Frozen: true }) continue;
            float speed = member.Velocity.Length();
            double travel = speed * seconds;
            if (herd.Kind.Mesh?.Clips.ContainsKey(WildlifeClipRole.LedgeHop) == true) Spring(member, state, here, seconds);
            if (travel < StillMetres) continue;
            Vector2 from = member.Position;
            float feet = state.Feet;
            Move(member, state, config, here, speed, travel, seconds);
            // A body's step can slide along what it meets, off the line the rules cleared.
            if (Excluded(member.Position) && !Excluded(from))
            {
                member.Position = from;
                state.Feet = feet;
                state.Body = null;
            }

            if (Vector2.DistanceSquared(member.Position, state.Stood) > ComingAndGoing.StandEveryMetres * ComingAndGoing.StandEveryMetres) Stand(member, state);
        }
    }

    /// <summary>
    /// A kind that hops takes a ledge in its stride: near the player, where it would show, a moving
    /// animal looks along its way for ground rising faster than it can walk: a rock, a bank, a wall.
    /// </summary>
    private void Spring(WildlifeMember member, MemberBody state, Vector2 here, double seconds)
    {
        WildlifeBehaviour behaviour = Catalog.Behaviour;
        member.HopSeconds = Math.Max(0, member.HopSeconds - seconds);
        member.SinceHop += seconds;
        if (member.Velocity == Vector2.Zero || Vector2.Distance(member.Position, here) > Catalog.Animation.FullMetres) return;
        Vector2 ahead = member.Position + (Vector2.Normalize(member.Velocity) * (float)behaviour.LedgeLookMetres);
        if (!WildlifeClips.Hops(member, GroundOf(ahead.X, ahead.Y) - state.Feet, behaviour)) return;
        member.HopSeconds = behaviour.HopSeconds;
        member.SinceHop = 0;
        hops++;
    }

    private void Move(WildlifeMember member, MemberBody state, CharacterControllerConfig config, Vector2 here, float speed, double travel, double seconds)
    {
        if (Vector2.Distance(member.Position, here) > Catalog.Waking.BodyMetres)
        {
            Glide(member, state, seconds);
            return;
        }

        CreatureBodyState body = state.Body ?? new CreatureBodyState(
            CreatureBody.CentreOver(frame.ToLocal(member.Position.X, state.Feet, member.Position.Y), config),
            CreatureBody.AtRest(CreatureBody.CentreOver(frame.ToLocal(member.Position.X, state.Feet, member.Position.Y), config)));
        Vector2 target = member.Position + (member.Velocity / speed * (float)(travel + AimPastMetres));
        Vector3 toward = frame.ToLocal(target.X, 0, target.Y);
        cost.Steps++;
        if (CreatureBody.Step(engine.Spatial, terrain.Session, body, config, new Vector2(toward.X, toward.Z), travel, seconds, () => ++bodySequence)
            is not CreatureBodyState moved)
        {
            cost.Refused++;
            Glide(member, state, seconds);
            return;
        }

        state.Body = moved;
        Vector3 feet = frame.ToWorld(CreatureBody.FeetUnder(moved.Centre, config));
        state.Feet = feet.Y;
        member.Position = new Vector2(feet.X, feet.Z);
    }

    /// <summary>
    /// Moves an animal along the ground by its velocity without a body: its feet take the first surface
    /// below its step reach, or the ground of the column where that finds none. Its body is set down
    /// afresh when it next steps.
    /// </summary>
    private void Glide(WildlifeMember member, MemberBody state, double seconds)
    {
        cost.Glides++;
        Vector2 next = member.Position + (member.Velocity * (float)seconds);
        state.Feet = terrain.GroundBelow(next.X, next.Y, state.Feet, CreatureNavigation.ClimbMetres) ?? GroundOf(next.X, next.Y);
        state.Body = null;
        member.Position = next;
    }

    /// <summary>
    /// How the player's blow finds an animal (#12607), as its body stands: a long one is reached at whichever end is near. One
    /// under water can't be.
    /// </summary>
    private StrikeTarget? Found(WildlifeHerd herd, WildlifeMember member, StrikeReach reach)
    {
        if (!started || !walking.Live || member.Under) return null;
        WildlifeBody body = herd.Kind.Body;
        float feet = FeetOf(member), size = member.Size * (member.Young ? herd.Kind.Young!.Scale : 1);
        StrikeBox box = new(new Vector3(member.Position.X, feet, member.Position.Y), member.Yaw,
            new Vector3((float)body.WidthMetres, (float)body.HeightMetres, (float)body.LengthMetres) * size);
        return new StrikeTarget(member, box.Met(reach.Eye, reach.Aim), feet, blow => Take(herd, member, blow));
    }

    /// <summary>Roster combat target metadata for live <see cref="Strikes"/> melee swings (#13109 R13109-1).</summary>
    private RosterCombatTarget CombatTargetFor(WildlifeHerd herd, WildlifeMember member, Actor actor) => new()
    {
        Name = member.Name,
        Defence = actor.Get<Prey>().Defence,
        Reels = WanderingFighting.DefaultCreatureReels,
        BeforeHarm = _ =>
        {
            Animals.HerdOf(herd.Record);
            member.Struck = true;
            Noticing?.ReportWildlifeStruck(herd.Key, member.Number);
        },
        AfterHarm = (_, _, damage, critical, died, _, _) =>
        {
            Vector3 hitWorld = new(member.Position.X, FeetOf(member) + (float)(herd.Kind.Body.HeightMetres / 2), member.Position.Y);
            cues.RaiseAt(died ? Cue.Defeat : Cue.Strike, frame.ToLocal(hitWorld.X, hitWorld.Y, hitWorld.Z));
            Track health = GameActors.HealthOf(actor);
            return died
                ? string.Create(CultureInfo.InvariantCulture, $"killed {member.Name} for {damage}; {Animals.Alive(herd.Record)}/{herd.Record.Founding} left; {actors.LastPay}")
                : string.Create(CultureInfo.InvariantCulture, $"hit {member.Name} for {damage}{(critical ? "!" : "")} ({health.Current:F0}/{health.MaximumValue:F0})");
        },
        OnMissed = () =>
        {
            Animals.HerdOf(herd.Record);
            member.Struck = true;
            Noticing?.ReportWildlifeStruck(herd.Key, member.Number);
            return $"missed {member.Name}";
        },
    };

    /// <summary>The player's blow falls on an animal. Landed or not, it presses the animal.</summary>
    private StrikeTaken Take(WildlifeHerd herd, WildlifeMember member, PlayerBlow blow)
    {
        ActorId who = bodies[member].Who;
        if (!actors.Roster.TryGet(who, out Actor? actor)) return new StrikeTaken(false, false, "nobody there");
        // What the herd has got back by today it had before this blow.
        Animals.HerdOf(herd.Record);
        member.Struck = true;
        Noticing?.ReportWildlifeStruck(herd.Key, member.Number);
        Vector3 hitWorld = new(member.Position.X, FeetOf(member) + (float)(herd.Kind.Body.HeightMetres / 2), member.Position.Y);
        Vector3 struck = frame.ToLocal(hitWorld.X, hitWorld.Y, hitWorld.Z);

        if (blow.Fighting is WanderingFighting fighting)
        {
            PlayerHitResolution res = fighting.ResolvePlayerBlow(new PlayerHitRequest(
                TargetName: member.Name,
                TargetCreatureId: null,
                Weapon: blow.Weapon,
                Attack: blow.Attack,
                Defence: actor.Get<Prey>().Defence,
                Roll: blow.Roll,
                FromWorld: blow.FromWorld == Vector3.Zero ? hitWorld - blow.Aim : blow.FromWorld,
                HitWorld: hitWorld,
                Aim: blow.Aim,
                IsShot: blow.IsShot,
                CanMiss: true,
                IsBystander: false,
                PushMetres: blow.Weapon.KnockbackMetres,
                Heavy: blow.Weapon.KnockbackMetres >= WanderingFighting.HeavyPushThresholdMetres,
                TargetReels: WanderingFighting.DefaultCreatureReels,
                ApplyHarm: damage =>
                {
                    HarmDone done = actors.Harm.Hurt(who, new Blow(damage, blow.Weapon.Id, actors.Player));
                    cues.RaiseAt(done.Died ? Cue.Defeat : Cue.Strike, struck);
                    Track health = GameActors.HealthOf(actor);
                    string summary = done.Died
                        ? string.Create(CultureInfo.InvariantCulture, $"killed {member.Name} for {damage}; {Animals.Alive(herd.Record)}/{herd.Record.Founding} left; {actors.LastPay}")
                        : string.Create(CultureInfo.InvariantCulture, $"hit {member.Name} for {damage} ({health.Current:F0}/{health.MaximumValue:F0})");
                    return (done.Died, summary);
                },
                TargetActorId: who));
            if (!res.Landed) return new StrikeTaken(false, false, $"missed {member.Name}");
            string text = res.Critical && !res.Died ? res.Summary.Replace($"for {res.Damage}", $"for {res.Damage}!", StringComparison.Ordinal) : res.Summary;
            return new StrikeTaken(true, res.Died, text);
        }

        AttackOutcome outcome = CombatRules.Resolve(blow.Roll, blow.Attack, actor.Get<Prey>().Defence);
        if (!outcome.Hit) return new StrikeTaken(false, false, $"missed {member.Name}");
        HarmDone fallbackDone = actors.Harm.Hurt(who, new Blow(outcome.Damage, blow.Weapon.Id, actors.Player));
        cues.RaiseAt(fallbackDone.Died ? Cue.Defeat : Cue.Strike, struck);
        Track fallbackHealth = GameActors.HealthOf(actor);
        return new StrikeTaken(true, fallbackDone.Died, fallbackDone.Died
            ? string.Create(CultureInfo.InvariantCulture, $"killed {member.Name} for {outcome.Damage}; {Animals.Alive(herd.Record)}/{herd.Record.Founding} left; {actors.LastPay}")
            : string.Create(CultureInfo.InvariantCulture, $"hit {member.Name} for {outcome.Damage}{(outcome.Critical ? "!" : "")} ({fallbackHealth.Current:F0}/{fallbackHealth.MaximumValue:F0})"));
    }

    /// <summary>Places a herd of a kind (middle of its group size) a distance east and south of the player, awake at once; it joins no region's population.</summary>
    /// <param name="pressed">A test aid: the herd answers this way when pressed, whatever its kind does.</param>
    internal string Spawn(string kindId, double? east = null, double? south = null, int size = 0, PressedResponse? pressed = null)
    {
        if (!started) return "wildlife: not started";
        if (!walking.Live) return "herds live on the land and in its caves: come back there first";
        if (!Catalog.TryKind(kindId, out WildlifeKind kind)) return $"no kind '{kindId}'; kinds: {string.Join(",", Catalog.Kinds.Select(k => k.Id))}";
        if (kind.Pressed == PressedResponse.Hunt) return $"{kindId} hunts: use craft.creatures.hunter";
        Vector3 at = player.WorldPosition;
        Vector2 point = new(at.X + (float)(east ?? (kind.Senses.NoticeMetres + SpawnBeyondNoticeMetres)), at.Z + (float)(south ?? 0));
        if (Excluded(point)) return $"({point.X:F0}, {point.Y:F0}) is in a town's sanctuary: no herd stands there";
        size = size > 0 ? size : (kind.GroupMinimum + kind.GroupMaximum) / 2;
        if (awake.Count >= Catalog.Waking.MostAwakeHerds) Release(awake.OrderByDescending(herd => Vector2.Distance(herd.Leader.Position, new Vector2(at.X, at.Z))).First());
        WildlifeKind shown = pressed is PressedResponse response ? kind with { Pressed = response } : kind;
        WildlifeHerd herd = WakeAt(Homes.Place(kind, point, size), shown, point);
        return Readout(herd);
    }

    /// <summary>Puts every awake herd to sleep; the actors keep what has happened to them.</summary>
    /// <param name="overworldOnly">Only what lives in the walking session sleeps: the dead of a separate space stay where they fell.</param>
    internal string SleepAll(bool overworldOnly = false)
    {
        foreach (WildlifeHerd herd in awake.ToArray()) Release(herd);
        lastWakeStep = null;
        ForgetFallen(body => !overworldOnly || body.Space is null);
        // The caves' small creatures go too, and come again from their homes when the caves are taken up afresh.
        Ambience.Remove(_ => true);
        foreach (string cave in Homes.Caves.ToArray()) Homes.RemoveCave(cave);
        ambientWaiting.Clear();
        Presentation.Sync(awake, fallen, [], FeetOf, Here, 0);
        return "all herds asleep";
    }

    /// <summary>A test aid (#10956): the look bodies made from now wear, of the kinds that wear pieces; "any" for each its own.</summary>
    internal string ForceWornLook(string look) => Presentation.Meshes.ForceLook(look, Catalog.Kinds);

    /// <summary>A test aid (#10984): how much of every faded body shows, a share from the head back, or auto for each its own.</summary>
    internal string ForceFade(string share)
    {
        if (share is "auto" or "")
        {
            Presentation.Meshes.ForcedFade = null;
            return "fade=auto";
        }

        if (!float.TryParse(share, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float value) || value is < 0 or > 1)
            return "fade <share 0..1>|auto";
        Presentation.Meshes.ForcedFade = value;
        return string.Create(System.Globalization.CultureInfo.InvariantCulture, $"fade={value:F2}");
    }

    /// <summary>What an animal's mesh plays now, for a creature's inspection (#10926).</summary>
    internal string BodyReadout(WildlifeMember member) => Presentation.Meshes.BodyReadout(member);

    /// <summary>The homes of the caves held near the player (#10876), for diagnosis.</summary>
    internal IEnumerable<HerdRecord> CaveHomes => Homes.CaveHomes;

    /// <summary>
    /// Test aid (#10924): forgets a cave's animals - its homes, kept or held, what its herds have lost, and its small creatures -
    /// so a cave regenerated afresh seeds the homes its new layout gives. The creatures forget its hunters themselves.
    /// </summary>
    internal void ForgetCave(string key)
    {
        Homes.ForgetCave(key);
        ambientWaiting.Remove(key);
        Ambience.Remove(creature => creature.Home.Cave == key);
        lastEvent = $"cave {key} forgotten";
    }

    /// <summary>
    /// Test aid (#10924): stands the player on a floor where their body fits, about <paramref name="metres"/> from a cave
    /// home at a bearing, facing the home. The home is named by its key, or by a kind (its home nearest the player). The
    /// bearing is <c>upwind</c> or <c>downwind</c> of a home that faces a draft, a heading in degrees (0 faces -z, 90 +x),
    /// or <c>any</c>; spots are tried out from it, nearer and farther, on the home's own floor. Says why spots failed.
    /// </summary>
    internal string StandAtHome(string which, double metres, string bearing)
    {
        Vector3 feet = player.WorldFeetPosition;
        HerdRecord? home = Homes.CaveHomes.FirstOrDefault(h => h.Key == which)
            ?? Homes.CaveHomes.Where(h => h.KindId == which).MinBy(h => Vector2.Distance(h.Home, new Vector2(feet.X, feet.Z)));
        if (home is null) return $"no cave home '{which}' held near the player; craft.wildlife.caves lists them";
        double siteY = home.Floor ?? feet.Y;
        double floor = terrain.GroundBelow(home.Home.X, home.Home.Y, siteY, StandSearchMetres) ?? siteY;
        double? wanted = bearing switch
        {
            "upwind" or "downwind" when home.Upwind is not Vector2 => null,
            "upwind" => Creatures.HunterRules.HeadingDegrees(home.Upwind!.Value),
            "downwind" => Creatures.HunterRules.HeadingDegrees(-home.Upwind!.Value),
            "any" => 0,
            _ => double.TryParse(bearing, NumberStyles.Float, CultureInfo.InvariantCulture, out double degrees) ? degrees : null,
        };
        if (wanted is not double around) return $"bearing '{bearing}' is not upwind, downwind (for a home facing a draft), any or degrees";
        double[] turns = bearing == "any" ? [.. Enumerable.Range(0, 24).Select(i => i * 15d)] : [0, 15, -15, 30, -30, 45, -45, 60, -60];
        double[] distances = [.. new[] { 0, -0.5, 0.5, -1, 1, 1.5, -1.5, 2 }.Select(d => metres + d).Where(d => d >= 1)];
        int noFloor = 0, offLevel = 0, noRoom = 0, taken = 0;
        // Not on top of an animal: the hunters about stand where they are drawn, the length of their bodies.
        (Vector2 At, double Clear)[] animals = [.. (Hunters?.Invoke() ?? []).Select(h => (h.Member.Position, (h.Kind.Body.LengthMetres / 2) + StandClearMetres))];
        foreach (double distance in distances)
        foreach (double turn in turns)
        {
            double radians = (around + turn) * Math.PI / 180;
            double x = home.Home.X + (Math.Sin(radians) * distance), z = home.Home.Y - (Math.Cos(radians) * distance);
            if (animals.Any(a => Vector2.Distance(a.At, new Vector2((float)x, (float)z)) < a.Clear)) { taken++; continue; }
            if (terrain.GroundBelow(x, z, floor, StandSearchMetres) is not float ground) { noFloor++; continue; }
            if (Math.Abs(ground - floor) > StandLevelMetres) { offLevel++; continue; }
            double? stood = StandHeights.Cast<double?>().FirstOrDefault(dy => player.TeleportExact(x, ground + dy!.Value, z) is not null);
            if (stood is not double above) { noRoom++; continue; }
            double eye = ground + above + StandEyeMetres;
            player.LookTo(Math.Atan2(home.Home.X - x, -(home.Home.Y - z)), Math.Atan2(floor + StandLookAboveFloor - eye, distance));
            return string.Create(CultureInfo.InvariantCulture,
                $"stood at {x:F2},{ground + above:F2},{z:F2} (floor {ground:F2}), {distance:F1} m from {home.Key} at {around + turn:F0} degrees (asked {bearing}), facing it; passed over {taken} spots by an animal, {noFloor} with no floor, {offLevel} off the home's level, {noRoom} with no room to stand");
        }

        return string.Create(CultureInfo.InvariantCulture,
            $"no spot near {home.Key} at {metres:F1} m {bearing}: {taken} were by an animal, {noFloor} had no floor, {offLevel} were off the home's level (floor {floor:F2}), {noRoom} had no room to stand");
    }

    /// <summary>How far above and below the home's floor <see cref="StandAtHome"/> looks for the floor a spot stands on.</summary>
    private const double StandSearchMetres = 1.5;

    /// <summary>A spot's floor stands within this of the home's, so the player is on the animal's own floor.</summary>
    private const double StandLevelMetres = 1.2;

    /// <summary>A spot stands at least this far clear of an animal's body, past half its length.</summary>
    private const double StandClearMetres = 0.6;

    /// <summary>The heights over a spot's floor a standing body is tried at.</summary>
    private static readonly double[] StandHeights = [0.6, 0.9, 1.2, 0.3, 1.5];

    /// <summary>The eye over the feet, and how far over the home's floor the view aims, so an animal lying there is in view.</summary>
    private const double StandEyeMetres = 1.6, StandLookAboveFloor = 0.5;

    /// <summary>The floor a small creature finds at a point and half a metre to each side, from a little over the point.</summary>
    internal string FloorReadout(double x, double y, double z)
    {
        const double Side = 0.5, Over = 0.6;
        string At(double dx, double dz) => AmbientFloor(x + dx, z + dz, y + Over) is float floor ? floor.ToString("F2", CultureInfo.InvariantCulture) : "none";
        return $"here={At(0, 0)} east={At(Side, 0)} west={At(-Side, 0)} south={At(0, Side)} north={At(0, -Side)} resident={terrain.IsResident(new VoxelAddress((long)Math.Floor(x), (long)Math.Floor(y + Over), (long)Math.Floor(z)))}";
    }

    /// <summary>The caves' animals (#10876): each held cave home nearest first, and every small creature.</summary>
    /// <summary>Each held cave's ruin (#10955), for the readout: its size and what it offers.</summary>
    private readonly Dictionary<string, string> caveRuins = [];

    internal string CavesReadout()
    {
        if (!started) return "wildlife: not started";
        Vector3 at = player.WorldPosition;
        IEnumerable<HerdRecord> near = Homes.HomesWithin(at.X, at.Z, 1000).Where(home => home.Floor is not null)
            .OrderBy(home => Vector2.Distance(home.Home, new Vector2(at.X, at.Z)));
        string hunters = string.Join(" | ", near.Select(home => string.Create(CultureInfo.InvariantCulture,
            $"{home.Key} at={home.Home.X:F1},{home.Floor:F1},{home.Home.Y:F1} alive={Animals.Alive(home)}/{home.Founding} d={Vector3.Distance(new Vector3(home.Home.X, home.Floor!.Value, home.Home.Y), at):F0} route={HomeRouting?.Invoke(home) ?? "unknown"}")));
        string small = string.Join(" | ", Ambience.Creatures.Select(creature => string.Create(CultureInfo.InvariantCulture,
            $"{creature.Member.Name} at={creature.Member.Position.X:F1},{creature.Feet:F1},{creature.Member.Position.Y:F1} v={creature.Member.Velocity.Length():F2} hidden={creature.Member.Under}")));
        return string.Create(CultureInfo.InvariantCulture,
            $"caves=[{string.Join(",", Homes.Caves)}] ruins=[{string.Join("; ", caveRuins.Select(entry => $"{entry.Key} {entry.Value}"))}] {Ambience.Readout()} || homes: {hunters} || small: {small}");
    }

    /// <summary>Test aid: leaves every awake animal one health.</summary>
    /// <summary>Test aid (#10995): swimmers' bodies following their heads, on or off.</summary>
    internal string SwimSwitch(string state) => Presentation.Meshes.SwimSwitch(state);

    internal string WeakenAll()
    {
        foreach (WildlifeMember member in awake.SelectMany(herd => herd.Members).ToArray()) SetHealth(member, 1);
        return string.Create(CultureInfo.InvariantCulture, $"weakened {awake.Sum(herd => herd.Members.Count)}");
    }

    /// <summary>The awake herds, their activity, alarm and animals, and what updates have cost since the last readout (which it resets).</summary>
    internal string Readout()
    {
        if (!started) return "wildlife: not started";
        Vector3 at = player.WorldPosition;
        WorldTime now = clock();
        string costs = string.Create(CultureInfo.InvariantCulture,
            $"hops={hops} under={awake.Sum(herd => herd.Members.Count(member => member.Under))} updates={cost.Count} meanMs={(cost.Count == 0 ? 0 : cost.Total / cost.Count):F3} worstMs={cost.Worst:F3} bodySteps/update={(cost.Count == 0 ? 0 : cost.Steps / (double)cost.Count):F1} glides/update={(cost.Count == 0 ? 0 : cost.Glides / (double)cost.Count):F1} refused={cost.Refused} wakePassWorstMs={parts.Wake:F2} waterSearchWorstMs={parts.Water:F2}");
        cost = default;
        parts = default;
        return string.Create(CultureInfo.InvariantCulture,
            $"step={step} day={now.Day} hour={now.DayFraction * WildlifeSchedule.HoursPerDay:F2} herds={awake.Count} animals={awake.Sum(herd => herd.Members.Count)} regions={Homes.Regions.Count()} player={at.X:F0},{at.Z:F0} {costs} {Presentation.Meshes.Readout()} {string.Join(" ", ragdolls.Select(world => $"{world.Key.Name}:{world.Value.Readout()}"))} {Ambience.Readout()} caves={Homes.Caves.Count()} fallen={fallen.Count} fallenAt={string.Join("/", fallen.Select(body => string.Create(CultureInfo.InvariantCulture, $"{body.Member.Position.X:F1},{body.Member.Position.Y:F1}")))} last={lastEvent} asleep={Asleep(at, now)} | ")
            + string.Join(" | ", awake.Select(Readout));
    }

    /// <summary>The nearest sleeping herds and why each sleeps: where its range puts it now, how far that is, and whether that ground is resident.</summary>
    private string Asleep(Vector3 at, WorldTime now)
    {
        Vector2 here = new(at.X, at.Z);
        HashSet<string> keys = [.. awake.Select(herd => herd.Key)];
        return string.Join(",", Homes.HomesWithin(at.X, at.Z, Catalog.Waking.WakeMetres + Catalog.Kinds.Max(kind => kind.Population.RangeMetres))
            .Where(record => !keys.Contains(record.Key))
            .Select(record => (Record: record, Point: WildlifeRules.WakePoint(record, Catalog.Kind(record.KindId), now, Seed, Catalog.Placement.HomeAttempts, Allowed)))
            .OrderBy(entry => Vector2.Distance(entry.Point, here))
            .Take(MostFound)
            .Select(entry => string.Create(CultureInfo.InvariantCulture,
                $"{entry.Record.Key}@{entry.Point.X:F0},{entry.Point.Y:F0}={Vector2.Distance(entry.Point, here):F0}m")));
    }

    private string Readout(WildlifeHerd herd)
    {
        Vector3 at = player.WorldPosition;
        Vector2 here = new(at.X, at.Z);
        string stages = string.Join(",", Enum.GetValues<Wariness>().Select(stage => $"{stage}={herd.Members.Count(m => m.Stage == stage)}"));
        Vector2? water = waters.GetValueOrDefault(herd.Key);
        return string.Create(CultureInfo.InvariantCulture,
            $"{herd.Key} kind={herd.Kind.Id} n={herd.Members.Count} activity={herd.Activity} alarm={herd.Alarm} [{stages}] leader={herd.Leader.Position.X:F1},{FeetOf(herd.Leader):F1},{herd.Leader.Position.Y:F1} d={Vector2.Distance(herd.Leader.Position, here):F1} goal={herd.Goal.X:F0},{herd.Goal.Y:F0} water={(water is Vector2 w ? $"{w.X:F0},{w.Y:F0}" : "none")} young={string.Join(";", herd.Members.Where(m => m.Young).Select(m => string.Create(CultureInfo.InvariantCulture, $"{m.Position.X:F1},{FeetOf(m):F1},{m.Position.Y:F1}")))} spread={herd.Members.Max(m => Vector2.Distance(m.Position, herd.Leader.Position)):F1} ids={string.Join(",", herd.Members.Select(m => $"{m.Number}{(m.Young ? "y" : "")}:{m.Stage}:{m.Clip}:{bodies[m].Health?.Current:F0}"))}");
    }

    /// <summary>The population: each seeded region's biomes and herds, with what each has left now.</summary>
    internal string RegionReadout()
    {
        if (!started) return "wildlife: not started";
        Vector3 at = player.WorldPosition;
        WildlifeRegion here = WildlifeRegion.At(at.X, at.Z, Catalog.Placement.RegionMetres);
        IEnumerable<string> regions = Homes.Regions.OrderBy(region => Math.Abs(region.Region.X - here.X) + Math.Abs(region.Region.Z - here.Z)).Select(region =>
            $"region {region.Region}{(region.Region == here ? " (here)" : "")} biomes={string.Join(",", region.Biomes.OrderByDescending(b => b.Value).Select(b => $"{b.Key}:{b.Value}"))} herds="
            + (region.Herds.Count == 0 ? "none" : string.Join(";", region.Herds.Select(HerdLine))));
        IEnumerable<string> placed = Homes.Placed.Select(herd => "placed " + HerdLine(herd));
        return string.Join(" | ", regions.Concat(placed).Prepend(actors.Readout()));
    }

    /// <summary>The nearest seeded herds of a kind within some kilometres of the player, nearest region first, seeding the regions it searches.</summary>
    internal string Find(string kindId, double kilometres)
    {
        if (!started) return "wildlife: not started";
        if (!Catalog.TryKind(kindId, out WildlifeKind kind)) return $"no kind '{kindId}'";
        Vector3 at = player.WorldPosition;
        Vector2 here = new(at.X, at.Z);
        List<HerdRecord> found = [.. Homes.HomesWithin(at.X, at.Z, kilometres * MetresPerKilometre)
            .Where(herd => herd.KindId == kind.Id)
            .OrderBy(herd => Vector2.Distance(herd.Home, here))
            .Take(MostFound)];
        return found.Count == 0 ? $"no {kind.Id} within {kilometres} km"
            : string.Join(" | ", found.Select(herd => string.Create(CultureInfo.InvariantCulture,
                $"{HerdLine(herd)} d={Vector2.Distance(herd.Home, here):F0} biome={BiomeAt(herd.Home.X, herd.Home.Y)}")));
    }

    /// <summary>The nearest ground of a biome within some kilometres, walking outward in rings: where to go to see a kind at home.</summary>
    internal string Country(string biomeName, double kilometres)
    {
        if (!started) return "wildlife: not started";
        if (!Enum.TryParse(biomeName, out MapBiome biome)) return $"no biome '{biomeName}'";
        Vector3 at = player.WorldPosition;
        for (double ring = CountryStepMetres; ring <= kilometres * MetresPerKilometre; ring += CountryStepMetres)
        {
            int points = (int)Math.Ceiling(2 * Math.PI * ring / CountryStepMetres);
            for (int i = 0; i < points; i++)
            {
                double angle = 2 * Math.PI * i / points;
                double x = at.X + (ring * Math.Cos(angle)), z = at.Z + (ring * Math.Sin(angle));
                if (BiomeAt(x, z) == biome) return string.Create(CultureInfo.InvariantCulture, $"{biome} at {x:F0},{z:F0} d={ring:F0}");
            }
        }

        return $"no {biome} within {kilometres} km";
    }

    private const double MetresPerKilometre = 1000;
    private const double CountryStepMetres = 2000;
    private const int MostFound = 5;

    private string HerdLine(HerdRecord herd) => string.Create(CultureInfo.InvariantCulture,
        $"{herd.Key} home={herd.Home.X:F0},{herd.Home.Y:F0} alive={Animals.Alive(herd)}/{herd.Founding}{(awake.Any(h => h.Key == herd.Key) ? " awake" : "")}");

    /// <summary>
    /// What a collision-navigation projection costs for each size class the kinds use (#10567), over the
    /// creatures' box around the player. <paramref name="measure"/> publishes one on a grid of its own, clears it and
    /// reports it, so the creatures' grids (#10925) are left as they were.
    /// </summary>
    internal string NavigationCost(Func<CharacterControllerConfig, string> measure)
    {
        ArgumentNullException.ThrowIfNull(measure);
        if (!started) return "wildlife: not started";
        CharacterControllerConfig baseline = engine.Spatial.DefaultCharacterControllerConfig();
        return string.Join(" | ", Catalog.Kinds.Select(kind => kind.Body.SizeClass).Distinct().Order().Select(sizeClass =>
        {
            WildlifeCapsule capsule = Catalog.SizeClasses[sizeClass];
            return string.Create(CultureInfo.InvariantCulture, $"{sizeClass} r={capsule.Radius} h={capsule.Height}: ")
                + measure(CreatureBody.Capsule(baseline, capsule.Radius, capsule.Height));
        }));
    }
}
