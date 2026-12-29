using System.Numerics;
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
    private ulong? cachedObstacleRevision;
    private CharacterObstacle[] cachedObstacles = [];

    internal WorldBarriers(
        ISpatialService spatial,
        Func<SpatialSession> currentSession,
        Func<SpatialSession> walkingSession,
        IAudioService? audio = null)
    {
        this.spatial = spatial ?? throw new ArgumentNullException(nameof(spatial));
        this.currentSession = currentSession ?? throw new ArgumentNullException(nameof(currentSession));
        this.walkingSession = walkingSession ?? throw new ArgumentNullException(nameof(walkingSession));
        this.audio = audio;
        Closed = new ClosedWays();
        Shut = new ShutDoors(Closed);
    }

    /// <summary>Shut doorways registered by <see cref="Doorways"/>.</summary>
    internal ClosedWays Closed { get; }

    /// <summary>Spatial collider and navigation-cell view over <see cref="Closed"/>.</summary>
    internal ShutDoors Shut { get; }

    /// <summary>Monotonic revision incremented whenever any door opens or shuts.</summary>
    internal ulong Revision => Shut.Revision;

    /// <summary>Live <see cref="Barriers"/> bound to the active <see cref="SpatialSession"/>.</summary>
    internal Barriers Current
    {
        get
        {
            SpatialSession live = currentSession();
            if (boundBarriers is null || !EqualityComparer<SpatialSession>.Default.Equals(live, boundSession))
            {
                boundSession = live;
                bool isWalking = EqualityComparer<SpatialSession>.Default.Equals(live, walkingSession());
                boundBarriers = new Barriers(spatial, live, isWalking ? Shut : null, rules: null, audio: audio);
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

    /// <summary>Whether a wall, floor, or shut door stands between <paramref name="from"/> and <paramref name="to"/> in the active session.</summary>
    internal bool Stops(Reaching kind, Vector3 from, Vector3 to) => Current.Stops(kind, from, to);

    /// <summary>How far from <paramref name="from"/> toward <paramref name="to"/> is clear before hitting a wall, floor, or shut door.</summary>
    internal float Clear(Reaching kind, Vector3 from, Vector3 to) => Current.Clear(kind, from, to);
}
