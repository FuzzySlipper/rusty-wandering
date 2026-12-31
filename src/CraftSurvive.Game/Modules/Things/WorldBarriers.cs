using System.Numerics;
using CraftSurvive.Game.Modules.Towns;
using CraftSurvive.Game.Modules.World;
using Rusty.Engine;
using RustyWorlds.Between;
using RustyWorlds.Handling;
using RustyWorlds.Walking;

namespace CraftSurvive.Game.Modules.Things;

/// <summary>
/// Single shared owner of <see cref="ClosedWays"/>, <see cref="ShutDoors"/>, and <see cref="Barriers"/>
/// across Wandering Years (#13108, <c>docs/things.md</c> Rule 4): walls, floors, and shut doors stop
/// hands, blows, shots, looks, bodies, and paths in one place. Rebinds cleanly whenever the active
/// <see cref="SpatialSession"/> changes between overworld, dungeons, and debug rooms.
/// </summary>
internal sealed class WorldBarriers
{
    private readonly ISpatialService spatial;
    private readonly Func<SpatialSession> currentSession;
    private readonly Func<SpatialSession> walkingSession;
    private readonly IAudioService? audio;

    private SpatialSession? boundSession;
    private Barriers? boundBarriers;
    private SpatialSession? cachedWalkingSession;
    private Barriers? cachedWalkingBarriers;
    private ulong? cachedObstacleRevision;
    private CharacterObstacle[] cachedObstacles = [];

    internal WorldBarriers(
        ISpatialService spatial,
        Func<SpatialSession> currentSession,
        Func<SpatialSession> walkingSession,
        IAudioService? audio = null,
        IDoors? doors = null)
    {
        this.spatial = spatial ?? throw new ArgumentNullException(nameof(spatial));
        this.currentSession = currentSession ?? throw new ArgumentNullException(nameof(currentSession));
        this.walkingSession = walkingSession ?? throw new ArgumentNullException(nameof(walkingSession));
        this.audio = audio;
        Closed = new ClosedWays();
        Shut = new ShutDoors(doors ?? Closed);
    }

    /// <summary>Shut doorways registered by <see cref="Doorways"/>.</summary>
    internal ClosedWays Closed { get; }

    /// <summary>Spatial collider and navigation-cell view over <see cref="Closed"/>.</summary>
    internal ShutDoors Shut { get; }

    /// <summary>Monotonic revision incremented whenever any door opens or shuts.</summary>
    internal ulong Revision => Shut.Revision;

    private static readonly IBarrierRules WalkingRules = new TownKeeperBarrierRules();

    /// <summary>Stable overworld <see cref="Barriers"/> bound to the walking <see cref="SpatialSession"/>.</summary>
    internal Barriers Walking
    {
        get
        {
            SpatialSession walk = walkingSession();
            if (cachedWalkingBarriers is null || !EqualityComparer<SpatialSession>.Default.Equals(walk, cachedWalkingSession))
            {
                cachedWalkingSession = walk;
                cachedWalkingBarriers = new Barriers(spatial, walk, Shut, rules: WalkingRules, audio: audio);
            }
            return cachedWalkingBarriers;
        }
    }

    /// <summary>Live <see cref="Barriers"/> bound to the active <see cref="SpatialSession"/>.</summary>
    internal Barriers Current
    {
        get
        {
            SpatialSession live = currentSession();
            if (EqualityComparer<SpatialSession>.Default.Equals(live, walkingSession()))
            {
                boundSession = live;
                boundBarriers = Walking;
                return boundBarriers;
            }
            if (boundBarriers is null || !EqualityComparer<SpatialSession>.Default.Equals(live, boundSession))
            {
                boundSession = live;
                boundBarriers = new Barriers(spatial, live, null, rules: null, audio: audio);
            }

            return boundBarriers;
        }
    }

    /// <summary>Shut door colliders for raycasts in <paramref name="session"/> (overworld doors apply to the walking session).</summary>
    internal ReadOnlyMemory<SpatialEntityCollider> ShutCollidersFor(SpatialSession session) =>
        EqualityComparer<SpatialSession>.Default.Equals(session, walkingSession())
            ? Shut.Colliders
            : ReadOnlyMemory<SpatialEntityCollider>.Empty;

    /// <summary>Dynamic <see cref="CharacterObstacle"/>s for shut doors in <paramref name="session"/> (for player and creature body collision).</summary>
    internal ReadOnlyMemory<CharacterObstacle> ObstaclesFor(SpatialSession session)
    {
        if (!EqualityComparer<SpatialSession>.Default.Equals(session, walkingSession()))
            return ReadOnlyMemory<CharacterObstacle>.Empty;

        ulong rev = Shut.Revision;
        if (cachedObstacleRevision == rev)
            return cachedObstacles;

        cachedObstacleRevision = rev;
        ReadOnlySpan<SpatialEntityCollider> colliders = Shut.Colliders.Span;
        int count = (int)Math.Min((ulong)colliders.Length, ProductIds.WorldDoorObstacleLimit);
        if (count == 0)
        {
            cachedObstacles = [];
            return cachedObstacles;
        }

        CharacterObstacle[] obstacles = new CharacterObstacle[count];
        for (int i = 0; i < count; i++)
        {
            SpatialEntityCollider door = colliders[i];
            obstacles[i] = new CharacterObstacle(
                ProductIds.WorldDoorObstacleBase + (ulong)i,
                new Transform(Vector3.Zero, Quaternion.Identity, Vector3.One),
                door.Min,
                door.Max,
                CollisionEnabled: true,
                Vector3.Zero,
                Vector3.Zero);
        }

        cachedObstacles = obstacles;
        return cachedObstacles;
    }

    /// <summary>Padding around a shut door's collider when mapping to local navigation columns so thin leaves never leak diagonally (#13108 R13108-1).</summary>
    private const double DoorNavigationPaddingMetres = 0.05d;

    /// <summary>
    /// Navigation columns closed by shut swinging doors in <paramref name="session"/> (#13108 R13108-1):
    /// each shut door collider's local X/Z cells at its floor height, matching <c>CreatureNavigation.Closures</c>.
    /// </summary>
    internal IReadOnlyList<(long X, long Z, float Floor)> ClosedCellsFor(SpatialSession session, double cell)
    {
        if (cell <= 0d || !EqualityComparer<SpatialSession>.Default.Equals(session, walkingSession()))
            return [];

        ReadOnlySpan<SpatialEntityCollider> colliders = Shut.Colliders.Span;
        if (colliders.Length == 0)
            return [];

        List<(long X, long Z, float Floor)> closed = [];
        for (int i = 0; i < colliders.Length; i++)
        {
            SpatialEntityCollider door = colliders[i];
            long minX = (long)Math.Floor((door.Min.X - DoorNavigationPaddingMetres) / cell);
            long maxX = (long)Math.Floor((door.Max.X + DoorNavigationPaddingMetres) / cell);
            long minZ = (long)Math.Floor((door.Min.Z - DoorNavigationPaddingMetres) / cell);
            long maxZ = (long)Math.Floor((door.Max.Z + DoorNavigationPaddingMetres) / cell);
            float floor = door.Min.Y;
            for (long x = minX; x <= maxX; x++)
            for (long z = minZ; z <= maxZ; z++)
                closed.Add((x, z, floor));
        }

        return closed;
    }

    private const float SupportSegmentMetres = 32f;
    private const float SupportSegmentOverlapMetres = 0.05f;

    /// <summary>
    /// Casts straight down in the active <see cref="SpatialSession"/> from <paramref name="fromLocal"/> in bounded
    /// segments to locate actual standing support beneath roofs, cave ceilings, deep shafts/cliffs, ledges, or
    /// separate-space floors (#13108 R13108-4, R13108-8). Returns null when no resident collision lies within
    /// <paramref name="maxDistance"/> metres.
    /// </summary>
    internal float? CastSupportDown(Vector3 fromLocal, float maxDistance)
    {
        if (maxDistance <= 0f) return null;
        SpatialSession live = currentSession();
        ReadOnlyMemory<SpatialEntityCollider> shutColliders = ShutCollidersFor(live);
        SpatialQueryFilter filter = new(Terrain.TerrainConstants.CollisionGroupAll, Terrain.TerrainConstants.CollisionMaskAll);

        float searched = 0f;
        while (searched < maxDistance)
        {
            float startOffset = searched > 0f ? MathF.Max(0f, searched - SupportSegmentOverlapMetres) : 0f;
            float segmentLength = MathF.Min(SupportSegmentMetres, maxDistance - startOffset);
            if (segmentLength <= 1e-4f) break;

            Vector3 origin = fromLocal - (Vector3.UnitY * startOffset);
            SpatialHit hit = spatial.CastRay(new SpatialRaycastRequest(
                live,
                origin,
                -Vector3.UnitY,
                segmentLength,
                filter,
                shutColliders,
                ReadOnlyMemory<ulong>.Empty,
                ReadOnlyMemory<SpatialEntityCollider>.Empty));
            if (hit.Present)
                return origin.Y - (float)hit.Distance;

            searched += SupportSegmentMetres;
        }

        return null;
    }

    /// <summary>Whether a wall, floor, or shut door stands between <paramref name="from"/> and <paramref name="to"/> in the active session.</summary>
    internal bool Stops(Reaching kind, Vector3 from, Vector3 to) => Current.Stops(kind, from, to);

    /// <summary>How far from <paramref name="from"/> toward <paramref name="to"/> is clear before hitting a wall, floor, or shut door.</summary>
    internal float Clear(Reaching kind, Vector3 from, Vector3 to) => Current.Clear(kind, from, to);

    /// <summary>
    /// Lets eye-level sight and hand rays pass through a town keeper's solid walking-body collision proxy
    /// (<see cref="TownCollision.KeeperInstanceBase"/>) so counter keepers are never blinded by their own body
    /// collider while walking collision, walls, buildings, and shut doors remain fully solid (#13273).
    /// </summary>
    private sealed class TownKeeperBarrierRules : IBarrierRules
    {
        public bool Lets(Reaching what, in SpatialHit met) =>
            what is Reaching.Look or Reaching.Hand
            && met.Kind == SpatialHitKind.StaticMesh
            && TownCollision.IsKeeperSolidInstance(met.Instance);

        public float Left(in SpatialHit first, in SpatialHit last) =>
            first.Kind == SpatialHitKind.StaticMesh && TownCollision.IsKeeperSolidInstance(first.Instance)
            && last.Kind == SpatialHitKind.StaticMesh && TownCollision.IsKeeperSolidInstance(last.Instance)
                ? 1f
                : 0.5f;
    }
}
