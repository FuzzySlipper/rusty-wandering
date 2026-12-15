using System.Numerics;
using CraftSurvive.Game.Modules.Player;
using CraftSurvive.Game.Modules.Terrain;
using Rusty.Engine;

namespace CraftSurvive.Game.Modules.Dungeons;

/// <summary>
/// Engine-backed dry-bank walkability query for the mist-sump guideline (#10173).
/// Publishes the Engine's collision-derived <see cref="PlayerBody"/> navigation grid on a dedicated
/// <see cref="GridId"/>, closes every standing support cell inside mist via
/// <see cref="ISpatialService.ReplaceNavigationTraversal"/>, and asks
/// <see cref="ISpatialService.EvaluateNavigationStep"/> whether a player can walk on supported,
/// climbable dry terrain between two points without entering mist.
/// The product owns the crossing/recovery rule; the Engine owns 3D collision-backed traversal.
/// </summary>
internal sealed class GuidelineDryNavigation : IDisposable
{
    /// <summary>Dedicated planar nav grid id, disjoint from creature grids (1+), DungeonRoutes (2), Measure (999), TownPeople (2000), and Surface (9001).</summary>
    internal const ulong GridId = 3_000UL;

    private const float HorizontalPaddingMetres = 20f;
    private const float MaxHorizontalSpanMetres = 112f;
    private const float VerticalDownPaddingMetres = 12f;
    private const float VerticalUpPaddingMetres = 12f;
    private const float CacheInnerMarginMetres = 8f;
    private const float QueryStepMetres = 2048f;
    private const uint QueryMaxVisited = 65_536U;
    private const uint MinimumMaximumCells = 32_768U;
    private const double MaximumDropMetres = 3.0d;
    private const uint VerticalSearchCells = 3U;
    private const double SculptedFloorSnapMetres = 0.35d;
    private const float StandingHeightToleranceMetres = 1.6f;

    private readonly IEngineContext engine;
    private SpatialSession? publishedSession;
    private Vector3 publishedInnerMin;
    private Vector3 publishedInnerMax;
    private bool disposed;

    internal GuidelineDryNavigation(IEngineContext engine)
    {
        this.engine = engine ?? throw new ArgumentNullException(nameof(engine));
    }

    /// <summary>
    /// Returns true when the Engine's collision-backed player navigation can walk on dry, supported terrain
    /// from <paramref name="fromWorldFeet"/> to <paramref name="toWorldFeet"/> without entering mist.
    /// </summary>
    internal bool IsDryWalkableConnected(
        SpatialSession session,
        Vector3 fromWorldFeet,
        Vector3 toWorldFeet,
        Func<Vector3, Vector3> toLocal,
        Func<Vector3, Vector3> toWorld,
        Func<Vector3, bool> inMist)
    {
        if (disposed) return false;

        Vector3 fromLocal = toLocal(fromWorldFeet);
        Vector3 toLocalPt = toLocal(toWorldFeet);

        EnsurePublished(session, fromLocal, toLocalPt, toWorld, inMist);

        (Vector3 Pos, PlanarNavCell Cell)? start = StandingDryNear(session, fromLocal, toWorld, inMist);
        (Vector3 Pos, PlanarNavCell Cell)? goal = StandingDryNear(session, toLocalPt, toWorld, inMist);
        if (start is not { } startSupport || goal is not { } goalSupport)
            return false;

        if (startSupport.Cell == goalSupport.Cell)
            return true;

        NavigationStepResult result = engine.Spatial.EvaluateNavigationStep(new NavigationStepRequest(
            session,
            startSupport.Pos,
            goalSupport.Pos,
            QueryStepMetres,
            QueryMaxVisited,
            GridId));
        return result.Outcome == NavigationPathOutcome.Reached;
    }

    /// <summary>Clears any published dry-bank navigation grid on the last active session.</summary>
    internal void Clear()
    {
        if (publishedSession is SpatialSession session)
        {
            publishedSession = null;
            try
            {
                engine.Spatial.ClearNavigation(new NavigationClearRequest(session, GridId));
            }
            catch (EngineCallException)
            {
                // Session may already be disposed during teardown/room switch.
            }
        }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        Clear();
    }

    private void EnsurePublished(
        SpatialSession session,
        Vector3 fromLocal,
        Vector3 toLocalPt,
        Func<Vector3, Vector3> toWorld,
        Func<Vector3, bool> inMist)
    {
        if (ReferenceEquals(publishedSession, session)
            && InsideBox(fromLocal, publishedInnerMin, publishedInnerMax)
            && InsideBox(toLocalPt, publishedInnerMin, publishedInnerMax))
        {
            return;
        }

        if (publishedSession is not null && !ReferenceEquals(publishedSession, session))
            Clear();

        float minX = MathF.Floor(MathF.Min(fromLocal.X, toLocalPt.X) - HorizontalPaddingMetres);
        float maxX = MathF.Ceiling(MathF.Max(fromLocal.X, toLocalPt.X) + HorizontalPaddingMetres);
        float minZ = MathF.Floor(MathF.Min(fromLocal.Z, toLocalPt.Z) - HorizontalPaddingMetres);
        float maxZ = MathF.Ceiling(MathF.Max(fromLocal.Z, toLocalPt.Z) + HorizontalPaddingMetres);

        // Cap oversized boxes around the midpoint so publication stays fast even across wide caves.
        if (maxX - minX > MaxHorizontalSpanMetres)
        {
            float midX = (minX + maxX) * 0.5f;
            minX = MathF.Floor(midX - (MaxHorizontalSpanMetres * 0.5f));
            maxX = MathF.Ceiling(midX + (MaxHorizontalSpanMetres * 0.5f));
        }
        if (maxZ - minZ > MaxHorizontalSpanMetres)
        {
            float midZ = (minZ + maxZ) * 0.5f;
            minZ = MathF.Floor(midZ - (MaxHorizontalSpanMetres * 0.5f));
            maxZ = MathF.Ceiling(midZ + (MaxHorizontalSpanMetres * 0.5f));
        }

        float minY = MathF.Floor(MathF.Min(fromLocal.Y, toLocalPt.Y) - VerticalDownPaddingMetres);
        float maxY = MathF.Ceiling(MathF.Max(fromLocal.Y, toLocalPt.Y) + VerticalUpPaddingMetres);

        Vector3 boxMin = new(minX, minY, minZ);
        Vector3 boxMax = new(maxX, maxY, maxZ);

        uint spanX = (uint)Math.Max(1, (int)(maxX - minX));
        uint spanZ = (uint)Math.Max(1, (int)(maxZ - minZ));
        uint maxCells = Math.Max(MinimumMaximumCells, checked(spanX * spanZ * 2U));

        CollisionNavigationConfig config = BuildConfig(maxCells);
        engine.Spatial.ReplaceCollisionNavigation(new CollisionNavigationReplaceRequest(session, boxMin, boxMax, config));
        ApplyMistTraversalMask(session, (long)minX, (long)maxX, (long)minZ, (long)maxZ, toWorld, inMist);

        publishedSession = session;
        publishedInnerMin = new Vector3(minX + CacheInnerMarginMetres, minY + 2f, minZ + CacheInnerMarginMetres);
        publishedInnerMax = new Vector3(maxX - CacheInnerMarginMetres, maxY - 2f, maxZ - CacheInnerMarginMetres);
    }

    private void ApplyMistTraversalMask(
        SpatialSession session,
        long minX,
        long maxX,
        long minZ,
        long maxZ,
        Func<Vector3, Vector3> toWorld,
        Func<Vector3, bool> inMist)
    {
        List<NavigationTraversalCell> closed = [];
        for (long cz = minZ; cz < maxZ; cz++)
        for (long cx = minX; cx < maxX; cx++)
        {
            CollisionNavigationColumnResult column = engine.Spatial.ExplainCollisionNavigationColumn(
                new CollisionNavigationColumnRequest(session, cx, cz, GridId));
            HashSet<PlanarNavCell>? seen = null;
            foreach (CollisionNavigationSample sample in column.Samples.Span)
            {
                if (sample.Outcome != CollisionNavigationSampleOutcome.Support)
                    continue;
                seen ??= [];
                if (!seen.Add(sample.Cell))
                    continue;

                Vector3 worldChest = toWorld(new Vector3(cx + 0.5f, (float)sample.StandingY + 1.0f, cz + 0.5f));
                if (inMist(worldChest))
                    closed.Add(new NavigationTraversalCell(sample.Cell, Allowed: false, TraversalCost: 1));
            }
        }

        if (closed.Count == 0)
            engine.Spatial.ClearNavigationTraversal(new NavigationTraversalClearRequest(session, GridId));
        else
            engine.Spatial.ReplaceNavigationTraversal(new NavigationTraversalReplaceRequest(session, closed.ToArray(), GridId));
    }

    private (Vector3 Pos, PlanarNavCell Cell)? StandingDryNear(
        SpatialSession session,
        Vector3 localFeet,
        Func<Vector3, Vector3> toWorld,
        Func<Vector3, bool> inMist)
    {
        long baseX = (long)MathF.Floor(localFeet.X);
        long baseZ = (long)MathF.Floor(localFeet.Z);
        (Vector3 Pos, PlanarNavCell Cell)? best = null;
        float bestDistSq = float.MaxValue;

        for (int dz = -1; dz <= 1; dz++)
        for (int dx = -1; dx <= 1; dx++)
        {
            long cx = baseX + dx;
            long cz = baseZ + dz;
            CollisionNavigationColumnResult column = engine.Spatial.ExplainCollisionNavigationColumn(
                new CollisionNavigationColumnRequest(session, cx, cz, GridId));
            foreach (CollisionNavigationSample sample in column.Samples.Span)
            {
                if (sample.Outcome != CollisionNavigationSampleOutcome.Support)
                    continue;
                float standingY = (float)sample.StandingY;
                float dy = MathF.Abs(standingY - localFeet.Y);
                if (dy > StandingHeightToleranceMetres)
                    continue;

                Vector3 standingLocal = new(cx + 0.5f, standingY, cz + 0.5f);
                Vector3 worldChest = toWorld(standingLocal + Vector3.UnitY);
                if (inMist(worldChest))
                    continue;

                float distSq = Vector3.DistanceSquared(standingLocal, localFeet);
                if (distSq < bestDistSq)
                {
                    bestDistSq = distSq;
                    best = (standingLocal, sample.Cell);
                }
            }
        }

        return best;
    }

    private CollisionNavigationConfig BuildConfig(uint maxCells)
    {
        CollisionNavigationConfig defaults = engine.Spatial.DefaultCollisionNavigationConfig();
        CharacterControllerConfig playerBody = PlayerBody.Configure(engine.Spatial.DefaultCharacterControllerConfig());
        return defaults with
        {
            GridId = GridId,
            CellSize = TerrainConstants.VoxelSize,
            ChunkSize = (uint)TerrainConstants.ChunkEdgeLength,
            MaximumCells = maxCells,
            Character = playerBody,
            DiagonalNeighbors = false,
            JumpLedges = true,
            JumpGapCells = 0U,
            MaximumDrop = MaximumDropMetres,
            VerticalSearchCells = VerticalSearchCells,
            SnapAbove = SculptedFloorSnapMetres,
            SnapBelow = SculptedFloorSnapMetres,
        };
    }

    private static bool InsideBox(Vector3 p, Vector3 min, Vector3 max) =>
        p.X >= min.X && p.X <= max.X
        && p.Y >= min.Y && p.Y <= max.Y
        && p.Z >= min.Z && p.Z <= max.Z;
}
