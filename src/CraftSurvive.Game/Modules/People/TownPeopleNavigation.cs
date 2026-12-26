using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using CraftSurvive.Game.Modules.Terrain;
using Rusty.Engine;

namespace CraftSurvive.Game.Modules.People;

/// <summary>Result of asking Engine <see cref="ISpatialService"/> navigation for a town walking route (#11640).</summary>
internal readonly record struct TownNavRoute(NavigationPathOutcome Outcome, Vector3[] Waypoints);

/// <summary>One sampled cell on <see cref="TownPeopleNavigation.TownPeopleGridId"/> for the <c>people.nav</c> overlay (#11668).</summary>
internal readonly record struct TownNavCellSample(Vector3 WorldPos, bool Walkable);

/// <summary>One blocked navigation transition between two supported adjacent cells on <see cref="TownPeopleNavigation.TownPeopleGridId"/> (#11668).</summary>
internal readonly record struct TownNavBlockedLink(Vector3 FromWorld, Vector3 ToWorld, CollisionNavigationEdgeOutcome Outcome);

/// <summary>Cached cell and blocked-link snapshot from Engine collision navigation on <see cref="TownPeopleNavigation.TownPeopleGridId"/> (#11668).</summary>
internal readonly record struct TownNavOverlaySnapshot(
    IReadOnlyList<TownNavCellSample> Cells,
    IReadOnlyList<TownNavBlockedLink> BlockedLinks)
{
    internal static readonly TownNavOverlaySnapshot Empty = new([], []);
}

/// <summary>
/// Engine-backed collision navigation for the single active stood town (#11640).
/// Delegates 100% of walkability projection and pathfinding to Rusty Engine's <see cref="ISpatialService"/>
/// (<see cref="ISpatialService.ReplaceCollisionNavigation"/>, <see cref="ISpatialService.EvaluateNavigationStep"/>,
/// <see cref="ISpatialService.ExplainCollisionNavigationColumn"/>, and <see cref="ISpatialService.ReplaceNavigationTraversal"/>)
/// on a dedicated <see cref="TownPeopleGridId"/> so cave/wildlife creature grids on the same <see cref="SpatialSession"/>
/// are never disturbed. Never implements product-side A* pathfinding.
/// </summary>
internal sealed class TownPeopleNavigation
{
    /// <summary>Dedicated navigation grid ID on the walking spatial session, clear of CreatureModule's 1..N and 999 grids.</summary>
    internal const ulong TownPeopleGridId = 2_000UL;

    internal const double CellSizeMetres = 1.0;
    private const uint ChunkSizeCells = 16U;
    private const uint MinimumMaximumCells = 65_536U;
    private const uint AbsoluteMaximumCells = 262_144U;
    private const float MaxBoxHalfExtentMetres = 128f;
    private const float BoxHorizontalMarginMetres = 8f;
    private const float BoxBelowMetres = 6f;
    private const float BoxAboveMetres = 10f;
    private const float RepublishMoveMetres = 24f;
    private const float QueryStepMetres = 256f;
    private const uint MaximumVisitedCells = 16_384U;

    // Human adult capsule matching CraftSurvive's player proportions so streets, ramps, piers, and doorway approaches agree.
    private const float HumanStandingHeight = 1.75f;
    private const float HumanCrouchedHeight = 1.0f;
    internal const float HumanCapsuleRadius = 0.30f;
    private const float HumanContactSkin = 0.015f;
    private const float HumanMaxSlopeDegrees = 50f;
    private const float HumanMaxStepHeight = 1.05f;
    private const double HumanMaxDropMetres = 1.5;
    private const uint VerticalSearchCells = 2U;
    private const double FeetSnapMetres = 0.8;

    private const int AnchorSearchRingCells = 6;
    private const uint AnchorConnectMaxVisited = 16_384U;
    private const double AnchorLevelSlackMetres = 1.8;
    /// <summary>People don't walk through water this deep, in a town or on the way into one.</summary>
    internal const double WaterCloseDepthMetres = 0.5;
    private const double WaterUnderBedMetres = 1.0;
    private const double ResidencyRepublishDebounceSeconds = 1.5;

    // Standing wall/corner clearance probe (#12804): two chest/eye heights clear waist-high counters/crates/fences
    // while catching building walls, door plugs, terrace retaining walls, palisades, and terrain cliffs.
    internal const float FacingProbeMaxDistanceMetres = 4.0f;
    internal const float FacingMinFrontClearanceMetres = 2.0f;
    internal const float FacingMinCornerClearanceMetres = 1.35f;
    private const float FacingLowerProbeHeightMetres = 1.15f;
    private const float FacingUpperProbeHeightMetres = 1.50f;
    private const int FacingCandidateSteps = 16;
    internal const float FacingCornerFanRadians = (MathF.PI * 2f) / FacingCandidateSteps;
    private const float FacingScoreTieToleranceMetres = 0.15f;

    private readonly IEngineContext engine;
    private readonly Func<SpatialSession> getSession;
    private readonly Func<Vector3, Vector3> toLocal;
    private readonly Func<Vector3, Vector3> toWorld;
    private readonly Func<double, double, double> groundAt;
    private readonly Func<long, long, (double Top, double Depth, bool Ice)?>? waterAt;
    private readonly ulong gridId;
    private readonly CollisionNavigationConfig baseConfig;
    private readonly Dictionary<string, Vector3> anchorCache = new(StringComparer.Ordinal);

    private string? publishedTownKey;
    private object? publishedCollisionRevision;
    private long publishedResidencyRevision;
    private long latestResidencyRevision;
    private int latestPendingResidencyAdmissions;
    private long lastPublishTimestamp;
    private TownAnchorSet? lastAnchors;
    private Vector3 lastFocusWorld;
    private object? lastCollisionRevision;
    private Vector3 publishedMinimumLocal;
    private Vector3 publishedMaximumLocal;
    private Vector3 publishedCenterWorld;
    private Vector3? streetHubWorld;
    private bool published;
    private CollisionNavigationReplaceReceipt lastReceipt;

    internal TownPeopleNavigation(
        IEngineContext engine,
        SpatialSession session,
        Func<Vector3, Vector3> toLocal,
        Func<Vector3, Vector3> toWorld,
        Func<double, double, double> groundAt,
        Func<long, long, (double Top, double Depth, bool Ice)?>? waterAt = null,
        ulong gridId = TownPeopleGridId)
        : this(engine, () => session ?? throw new ArgumentNullException(nameof(session)), toLocal, toWorld, groundAt, waterAt, gridId)
    {
        ArgumentNullException.ThrowIfNull(session);
    }

    internal TownPeopleNavigation(
        IEngineContext engine,
        Func<SpatialSession> getSession,
        Func<Vector3, Vector3> toLocal,
        Func<Vector3, Vector3> toWorld,
        Func<double, double, double> groundAt,
        Func<long, long, (double Top, double Depth, bool Ice)?>? waterAt = null,
        ulong gridId = TownPeopleGridId)
    {
        this.engine = engine ?? throw new ArgumentNullException(nameof(engine));
        this.getSession = getSession ?? throw new ArgumentNullException(nameof(getSession));
        this.toLocal = toLocal ?? throw new ArgumentNullException(nameof(toLocal));
        this.toWorld = toWorld ?? throw new ArgumentNullException(nameof(toWorld));
        this.groundAt = groundAt ?? throw new ArgumentNullException(nameof(groundAt));
        this.waterAt = waterAt;
        this.gridId = gridId;
        baseConfig = BuildConfig(engine.Spatial, gridId);
    }

    private SpatialSession Session => getSession();

    internal bool Published => published;
    internal long PublishRevision { get; private set; }
    internal ulong LastWalkableCells => lastReceipt.WalkableCellCount;
    internal double LastPublishMilliseconds { get; private set; }
    internal long Queries { get; private set; }
    internal long FailedQueries { get; private set; }
    internal string? LastFailure { get; private set; }
    internal int ClosedWaterCells { get; private set; }

    /// <summary>
    /// Ensures Engine collision navigation is published for the active town when the town, collision revision, focus,
    /// or streamed terrain chunk residency shifts (#11707). Residency-only changes are debounced while chunks are still
    /// streaming (<paramref name="pendingResidencyAdmissions"/> &gt; 0) and republished immediately once streaming settles.
    /// Returns true if a new publication ran.
    /// </summary>
    internal bool EnsurePublished(
        TownAnchorSet anchors,
        Vector3 focusWorld,
        object collisionRevision,
        bool force = false,
        long residencyRevision = 0,
        int pendingResidencyAdmissions = 0)
    {
        ArgumentNullException.ThrowIfNull(anchors);

        lastAnchors = anchors;
        lastFocusWorld = focusWorld;
        lastCollisionRevision = collisionRevision;
        latestResidencyRevision = residencyRevision;
        latestPendingResidencyAdmissions = Math.Max(0, pendingResidencyAdmissions);

        // A focus outside the box is no reason: the box is the town's, and a player who is still on the way there stays outside it.
        bool hardChange = force
            || !published
            || !string.Equals(publishedTownKey, anchors.SettlementKey, StringComparison.Ordinal)
            || !Equals(publishedCollisionRevision, collisionRevision)
            || Vector2.Distance(new(publishedCenterWorld.X, publishedCenterWorld.Z), new(focusWorld.X, focusWorld.Z)) > RepublishMoveMetres;

        if (!hardChange)
        {
            if (residencyRevision == publishedResidencyRevision)
                return false;

            if (pendingResidencyAdmissions > 0
                && lastPublishTimestamp != 0
                && Stopwatch.GetElapsedTime(lastPublishTimestamp).TotalSeconds < ResidencyRepublishDebounceSeconds)
            {
                return false;
            }
        }

        // Compute world AABB across all town anchors (and fallback arrival), clamped around focusWorld to stay within Engine cell budgets.
        float minX = float.PositiveInfinity, minY = float.PositiveInfinity, minZ = float.PositiveInfinity;
        float maxX = float.NegativeInfinity, maxY = float.NegativeInfinity, maxZ = float.NegativeInfinity;
        foreach (TownAnchor anchor in anchors.All)
        {
            float ax = (float)anchor.WorldPos.X, ay = (float)anchor.WorldPos.Y, az = (float)anchor.WorldPos.Z;
            if (ax < minX) minX = ax;
            if (ay < minY) minY = ay;
            if (az < minZ) minZ = az;
            if (ax > maxX) maxX = ax;
            if (ay > maxY) maxY = ay;
            if (az > maxZ) maxZ = az;
        }

        if (!float.IsFinite(minX))
        {
            minX = maxX = focusWorld.X;
            minY = maxY = focusWorld.Y;
            minZ = maxZ = focusWorld.Z;
        }

        // Center on the whole town when it fits within 2*MaxBoxHalfExtentMetres (every Port/Town/Village does),
        // so arrival at one edge of town never clips the far streets out of the nav box; otherwise clamp around focusWorld.
        float townMinX = minX - BoxHorizontalMarginMetres, townMaxX = maxX + BoxHorizontalMarginMetres;
        float townMinZ = minZ - BoxHorizontalMarginMetres, townMaxZ = maxZ + BoxHorizontalMarginMetres;
        float maxSpan = MaxBoxHalfExtentMetres * 2f;
        if (townMaxX - townMinX <= maxSpan)
        {
            minX = MathF.Floor(townMinX);
            maxX = MathF.Ceiling(townMaxX);
        }
        else
        {
            minX = MathF.Floor(MathF.Max(townMinX, focusWorld.X - MaxBoxHalfExtentMetres));
            maxX = MathF.Ceiling(MathF.Min(townMaxX, focusWorld.X + MaxBoxHalfExtentMetres));
        }

        if (townMaxZ - townMinZ <= maxSpan)
        {
            minZ = MathF.Floor(townMinZ);
            maxZ = MathF.Ceiling(townMaxZ);
        }
        else
        {
            minZ = MathF.Floor(MathF.Max(townMinZ, focusWorld.Z - MaxBoxHalfExtentMetres));
            maxZ = MathF.Ceiling(MathF.Min(townMaxZ, focusWorld.Z + MaxBoxHalfExtentMetres));
        }

        if (maxX <= minX) (minX, maxX) = (MathF.Floor(focusWorld.X - 32f), MathF.Ceiling(focusWorld.X + 32f));
        if (maxZ <= minZ) (minZ, maxZ) = (MathF.Floor(focusWorld.Z - 32f), MathF.Ceiling(focusWorld.Z + 32f));

        float minWorldY = MathF.Floor(MathF.Min(minY, focusWorld.Y) - BoxBelowMetres);
        float maxWorldY = MathF.Ceiling(MathF.Max(maxY, focusWorld.Y) + BoxAboveMetres);

        Vector3 localMin = toLocal(new Vector3(minX, minWorldY, minZ));
        Vector3 localMax = toLocal(new Vector3(maxX, maxWorldY, maxZ));
        Vector3 boxMin = new(MathF.Floor(MathF.Min(localMin.X, localMax.X)), MathF.Floor(MathF.Min(localMin.Y, localMax.Y)), MathF.Floor(MathF.Min(localMin.Z, localMax.Z)));
        Vector3 boxMax = new(MathF.Ceiling(MathF.Max(localMin.X, localMax.X)), MathF.Ceiling(MathF.Max(localMin.Y, localMax.Y)), MathF.Ceiling(MathF.Max(localMin.Z, localMax.Z)));

        uint spanX = (uint)Math.Max(1, (int)MathF.Ceiling((boxMax.X - boxMin.X) / (float)CellSizeMetres));
        uint spanZ = (uint)Math.Max(1, (int)MathF.Ceiling((boxMax.Z - boxMin.Z) / (float)CellSizeMetres));
        uint maxCells = Math.Clamp(checked(spanX * spanZ), MinimumMaximumCells, AbsoluteMaximumCells);

        CollisionNavigationConfig config = baseConfig with { MaximumCells = maxCells };
        long started = Stopwatch.GetTimestamp();
        lastReceipt = engine.Spatial.ReplaceCollisionNavigation(new CollisionNavigationReplaceRequest(Session, boxMin, boxMax, config));
        ApplyWaterOverlay(boxMin, boxMax);
        LastPublishMilliseconds = Stopwatch.GetElapsedTime(started).TotalMilliseconds;

        publishedMinimumLocal = boxMin;
        publishedMaximumLocal = boxMax;
        publishedCenterWorld = focusWorld;
        publishedTownKey = anchors.SettlementKey;
        publishedCollisionRevision = collisionRevision;
        publishedResidencyRevision = residencyRevision;
        lastPublishTimestamp = Stopwatch.GetTimestamp();
        published = true;
        PublishRevision++;
        anchorCache.Clear();
        streetHubWorld = PickStreetHub(anchors);
        return true;
    }

    /// <summary>Clears the town navigation grid from the Engine session when leaving town or resetting the world.</summary>
    internal void Clear()
    {
        if (published)
        {
            engine.Spatial.ClearNavigation(new NavigationClearRequest(Session, gridId));
        }

        published = false;
        publishedTownKey = null;
        publishedCollisionRevision = null;
        publishedResidencyRevision = 0;
        latestResidencyRevision = 0;
        latestPendingResidencyAdmissions = 0;
        lastPublishTimestamp = 0;
        lastAnchors = null;
        lastCollisionRevision = null;
        streetHubWorld = null;
        anchorCache.Clear();
        ClosedWaterCells = 0;
    }

    internal bool CoversWorld(Vector3 worldPos)
    {
        if (!published) return false;
        Vector3 local = toLocal(worldPos);
        return local.X >= publishedMinimumLocal.X && local.X <= publishedMaximumLocal.X
            && local.Y >= publishedMinimumLocal.Y && local.Y <= publishedMaximumLocal.Y
            && local.Z >= publishedMinimumLocal.Z && local.Z <= publishedMaximumLocal.Z;
    }

    /// <summary>
    /// Projects a semantic <see cref="TownAnchor"/> (e.g. a doorway beside a porch post or a counter beside a keeper box)
    /// onto the nearest Engine-certified walkable support cell connected to the town's street network (so hollow building
    /// interiors or enclosed pockets behind door plugs are never chosen). Cached per publication.
    /// </summary>
    internal Vector3 ResolveWalkableAnchor(TownAnchor anchor)
    {
        ArgumentNullException.ThrowIfNull(anchor);
        if (anchorCache.TryGetValue(anchor.Id, out Vector3 cached))
            return cached;

        Vector3 raw = new((float)anchor.WorldPos.X, (float)groundAt(anchor.WorldPos.X, anchor.WorldPos.Z), (float)anchor.WorldPos.Z);
        Vector3 resolved;
        if (anchor.Kind == TownAnchorKind.Counter || !CoversWorld(raw))
        {
            // Counter keepers stand behind their authored counter box (intentionally separated from street walkability).
            resolved = raw;
        }
        else
        {
            resolved = NearestConnectedSupport(raw, AnchorSearchRingCells)
                ?? FirstSupport(raw, AnchorSearchRingCells)
                ?? raw;
        }

        anchorCache[anchor.Id] = resolved;
        return resolved;
    }

    private Vector3? FirstSupport(Vector3 worldPos, int ringCells)
    {
        List<Vector3> supports = CollectSupports(worldPos, ringCells);
        return supports.Count > 0 ? supports[0] : null;
    }

    /// <summary>
    /// Returns the nearest Engine-certified walkable support cell centre near <paramref name="worldPos"/> within
    /// <paramref name="ringCells"/> cells on roughly the same level that connects to the town's open street network.
    /// Returns null if no connected support cell exists in that ring.
    /// </summary>
    internal Vector3? NearestSupport(Vector3 worldPos, int ringCells = AnchorSearchRingCells) =>
        NearestConnectedSupport(worldPos, ringCells);

    /// <summary>
    /// Returns the nearest Engine-certified, street-connected walkable support cell centre within <paramref name="ringCells"/>
    /// of <paramref name="worldPos"/> that is not already claimed according to <paramref name="isOccupied"/> (#11707).
    /// Breaks equal-distance ties deterministically from <paramref name="seedKey"/> so co-located residents fan out cleanly.
    /// </summary>
    internal Vector3? FindNearestFreeSupport(
        Vector3 worldPos,
        int ringCells,
        Func<Vector3, bool> isOccupied,
        ulong seedKey)
    {
        ArgumentNullException.ThrowIfNull(isOccupied);
        List<Vector3> candidates = CollectSupports(worldPos, ringCells);
        if (candidates.Count == 0) return null;

        // Preserve distance ordering while breaking near-equal distance rings deterministically per resident.
        candidates.Sort((a, b) =>
        {
            float da = Vector2.Distance(new(a.X, a.Z), new(worldPos.X, worldPos.Z));
            float db = Vector2.Distance(new(b.X, b.Z), new(worldPos.X, worldPos.Z));
            int band = MathF.Round(da * 4f).CompareTo(MathF.Round(db * 4f));
            if (band != 0) return band;
            double ua = TownPopulation.Unit($"free-cell|{seedKey}|{(long)MathF.Floor(a.X)},{(long)MathF.Floor(a.Z)}");
            double ub = TownPopulation.Unit($"free-cell|{seedKey}|{(long)MathF.Floor(b.X)},{(long)MathF.Floor(b.Z)}");
            return ua.CompareTo(ub);
        });

        foreach (Vector3 candidate in candidates)
        {
            if (isOccupied(candidate)) continue;
            if (IsConnectedToHub(candidate))
                return candidate;
        }

        return null;
    }

    private bool IsConnectedToHub(Vector3 candidate)
    {
        if (streetHubWorld is not Vector3 hub) return true;
        if (Vector2.Distance(new(candidate.X, candidate.Z), new(hub.X, hub.Z)) <= 1.2f)
            return true;
        // Require bidirectional reachability with the open street hub so one-way drops (porches/crates/ledges)
        // are never chosen as destinations residents cannot climb back up to.
        NavigationStepResult toHub = engine.Spatial.EvaluateNavigationStep(new NavigationStepRequest(
            Session, toLocal(candidate), toLocal(hub), QueryStepMetres, AnchorConnectMaxVisited, gridId));
        if (toHub.Outcome != NavigationPathOutcome.Reached) return false;
        NavigationStepResult fromHub = engine.Spatial.EvaluateNavigationStep(new NavigationStepRequest(
            Session, toLocal(hub), toLocal(candidate), QueryStepMetres, AnchorConnectMaxVisited, gridId));
        return fromHub.Outcome == NavigationPathOutcome.Reached;
    }

    private Vector3? NearestConnectedSupport(Vector3 worldPos, int ringCells)
    {
        List<Vector3> candidates = CollectSupports(worldPos, ringCells);
        if (candidates.Count == 0) return null;
        if (streetHubWorld is not Vector3) return candidates[0];

        foreach (Vector3 candidate in candidates)
        {
            if (IsConnectedToHub(candidate))
                return candidate;
        }

        return null;
    }

    private Vector3? PickStreetHub(TownAnchorSet anchors)
    {
        // Collect spread-out street candidates (arrival + evenly sampled StreetStroll anchors) and choose the one
        // with the largest bidirectionally-connected peer set so an isolated corner cell is never picked as the hub.
        List<Vector3> candidates = [];
        void AddCandidate(TownAnchor anchor, int ring)
        {
            Vector3 raw = new((float)anchor.WorldPos.X, (float)groundAt(anchor.WorldPos.X, anchor.WorldPos.Z), (float)anchor.WorldPos.Z);
            List<Vector3> supports = CollectSupports(raw, ring);
            if (supports.Count == 0) return;
            Vector3 support = supports[0];
            if (candidates.All(existing => Vector2.Distance(new(existing.X, existing.Z), new(support.X, support.Z)) > 2.0f))
                candidates.Add(support);
        }

        AddCandidate(anchors.FallbackArrival, ring: 3);
        IReadOnlyList<TownAnchor> strolls = anchors.ByKind(TownAnchorKind.StreetStroll);
        if (strolls.Count > 0)
        {
            const int MaxHubSamples = 8;
            int step = Math.Max(1, strolls.Count / MaxHubSamples);
            for (int i = 0; i < strolls.Count && candidates.Count < MaxHubSamples + 1; i += step)
                AddCandidate(strolls[i], ring: 1);
        }

        if (candidates.Count <= 1)
            return candidates.Count == 1 ? candidates[0] : null;

        Vector3 best = candidates[0];
        int bestReach = -1;
        for (int i = 0; i < candidates.Count; i++)
        {
            Vector3 hub = candidates[i];
            int reach = 0;
            for (int j = 0; j < candidates.Count; j++)
            {
                if (i == j) continue;
                Vector3 other = candidates[j];
                NavigationStepResult to = engine.Spatial.EvaluateNavigationStep(new NavigationStepRequest(
                    Session, toLocal(hub), toLocal(other), QueryStepMetres, AnchorConnectMaxVisited, gridId));
                if (to.Outcome != NavigationPathOutcome.Reached) continue;
                NavigationStepResult back = engine.Spatial.EvaluateNavigationStep(new NavigationStepRequest(
                    Session, toLocal(other), toLocal(hub), QueryStepMetres, AnchorConnectMaxVisited, gridId));
                if (back.Outcome == NavigationPathOutcome.Reached) reach++;
            }

            if (reach > bestReach)
            {
                bestReach = reach;
                best = hub;
            }
        }

        return best;
    }

    private List<Vector3> CollectSupports(Vector3 worldPos, int ringCells)
    {
        if (!CoversWorld(worldPos)) return [];
        Vector3 local = toLocal(worldPos);
        long cx = (long)Math.Floor(local.X / CellSizeMetres);
        long cz = (long)Math.Floor(local.Z / CellSizeMetres);
        List<(double Distance, Vector3 World)> found = [];

        for (long dz = -ringCells; dz <= ringCells; dz++)
        for (long dx = -ringCells; dx <= ringCells; dx++)
        {
            CollisionNavigationColumnResult column = engine.Spatial.ExplainCollisionNavigationColumn(
                new CollisionNavigationColumnRequest(Session, cx + dx, cz + dz, gridId));
            foreach (CollisionNavigationSample sample in column.Samples.Span)
            {
                if (sample.Outcome != CollisionNavigationSampleOutcome.Support) continue;
                if (Math.Abs(sample.StandingY - local.Y) > AnchorLevelSlackMetres) continue;
                Vector3 candidateLocal = new((float)((cx + dx + 0.5) * CellSizeMetres), (float)sample.StandingY, (float)((cz + dz + 0.5) * CellSizeMetres));
                double dist = Vector3.Distance(candidateLocal, local);
                Vector3 world = toWorld(candidateLocal);
                found.Add((dist, new Vector3(world.X, (float)groundAt(world.X, world.Z), world.Z)));
            }
        }

        found.Sort((a, b) => a.Distance.CompareTo(b.Distance));
        return [.. found.Select(item => item.World)];
    }

    /// <summary>
    /// Measures unobstructed horizontal clearance (m) along <paramref name="yawRadians"/> from <paramref name="standWorldPos"/>
    /// against the Engine collision session at chest and eye height (#12804).
    /// </summary>
    internal float RayClearance(Vector3 standWorldPos, float yawRadians, float maxDistance = FacingProbeMaxDistanceMetres)
    {
        if (!published) return maxDistance;

        Vector3 baseLocal = toLocal(standWorldPos);
        Vector3 dir = new(MathF.Sin(yawRadians), 0f, MathF.Cos(yawRadians));
        SpatialQueryFilter filter = new(TerrainConstants.CollisionGroupAll, TerrainConstants.CollisionMaskAll);

        float best = maxDistance;
        SpatialHit lower = engine.Spatial.CastRay(new SpatialRaycastRequest(
            Session,
            baseLocal + new Vector3(0f, FacingLowerProbeHeightMetres, 0f),
            dir,
            maxDistance,
            filter,
            ReadOnlyMemory<SpatialEntityCollider>.Empty,
            ReadOnlyMemory<ulong>.Empty,
            ReadOnlyMemory<SpatialEntityCollider>.Empty));
        if (lower.Present)
            best = MathF.Min(best, MathF.Max(0f, (float)lower.Distance));

        SpatialHit upper = engine.Spatial.CastRay(new SpatialRaycastRequest(
            Session,
            baseLocal + new Vector3(0f, FacingUpperProbeHeightMetres, 0f),
            dir,
            maxDistance,
            filter,
            ReadOnlyMemory<SpatialEntityCollider>.Empty,
            ReadOnlyMemory<ulong>.Empty,
            ReadOnlyMemory<SpatialEntityCollider>.Empty));
        if (upper.Present)
            best = MathF.Min(best, MathF.Max(0f, (float)upper.Distance));

        return best;
    }

    /// <summary>
    /// Returns whether standing at <paramref name="standWorldPos"/> facing <paramref name="yawRadians"/> has open room
    /// straight ahead and across the corner fan (±22.5°) without running into a close wall or corner (#12804).
    /// </summary>
    internal bool IsFacingClear(Vector3 standWorldPos, float yawRadians)
    {
        if (!published || !CoversWorld(standWorldPos)) return true;
        float center = RayClearance(standWorldPos, yawRadians);
        if (center < FacingMinFrontClearanceMetres) return false;
        float right = RayClearance(standWorldPos, yawRadians + FacingCornerFanRadians);
        if (right < FacingMinCornerClearanceMetres) return false;
        float left = RayClearance(standWorldPos, yawRadians - FacingCornerFanRadians);
        return left >= FacingMinCornerClearanceMetres;
    }

    /// <summary>
    /// Keeps <paramref name="preferredYawRadians"/> when it faces open space; if a wall or corner lies close in front,
    /// deterministically turns to the most open side (#12804).
    /// </summary>
    internal float ResolveOpenFacing(Vector3 standWorldPos, float preferredYawRadians)
    {
        float preferred = NormalizeYaw(preferredYawRadians);
        if (!published || !CoversWorld(standWorldPos))
            return preferred;

        Span<float> clears = stackalloc float[FacingCandidateSteps];
        clears[0] = RayClearance(standWorldPos, preferred);
        clears[1] = RayClearance(standWorldPos, preferred + FacingCornerFanRadians);
        clears[FacingCandidateSteps - 1] = RayClearance(standWorldPos, preferred - FacingCornerFanRadians);

        if (clears[0] >= FacingMinFrontClearanceMetres
            && MathF.Min(clears[1], clears[FacingCandidateSteps - 1]) >= FacingMinCornerClearanceMetres)
        {
            return preferred;
        }

        for (int k = 2; k < FacingCandidateSteps - 1; k++)
            clears[k] = RayClearance(standWorldPos, preferred + (k * FacingCornerFanRadians));

        int bestIndex = 0;
        float bestMinFan = -1f;
        float bestMean = -1f;
        float bestAngleDist = float.PositiveInfinity;

        for (int k = 0; k < FacingCandidateSteps; k++)
        {
            float center = clears[k];
            float right = clears[(k + 1) % FacingCandidateSteps];
            float left = clears[(k + FacingCandidateSteps - 1) % FacingCandidateSteps];
            float minFan = MathF.Min(center, MathF.Min(left, right));
            float mean = (center * 0.5f) + ((left + right) * 0.25f);
            int stepDist = Math.Min(k, FacingCandidateSteps - k);
            float angleDist = stepDist * FacingCornerFanRadians;

            bool betterMin = minFan > bestMinFan + FacingScoreTieToleranceMetres;
            bool tiedMin = MathF.Abs(minFan - bestMinFan) <= FacingScoreTieToleranceMetres;
            bool betterMean = tiedMin && mean > bestMean + FacingScoreTieToleranceMetres;
            bool tiedMean = tiedMin && MathF.Abs(mean - bestMean) <= FacingScoreTieToleranceMetres;
            bool closerAngle = tiedMean && angleDist < bestAngleDist - 1e-4f;

            if (betterMin || betterMean || closerAngle)
            {
                bestIndex = k;
                bestMinFan = minFan;
                bestMean = mean;
                bestAngleDist = angleDist;
            }
        }

        return NormalizeYaw(preferred + (bestIndex * FacingCornerFanRadians));
    }

    private static float NormalizeYaw(float radians)
    {
        float twoPi = MathF.PI * 2f;
        float wrapped = radians % twoPi;
        return wrapped < 0f ? wrapped + twoPi : wrapped;
    }

    /// <summary>
    /// Whether somebody can walk from right where they stand to the open streets, and so to every door that is on them (#12613).
    /// Unlike <see cref="PlanRoute"/> it looks no further for a start, so it can be asked again and again while the answer is no.
    /// </summary>
    internal bool IsOnTheStreets(Vector3 fromWorld) => streetHubWorld is Vector3 hub
        && CollectSupports(fromWorld, 1) is [Vector3 stands, ..] && QueryStep(stands, hub).Outcome == NavigationPathOutcome.Reached;

    /// <summary>
    /// Queries Engine navigation for a walkable path from <paramref name="fromWorld"/> to <paramref name="toWorld"/>.
    /// If either endpoint sits slightly off a walkable cell (e.g. a porch post or counter edge), snaps both endpoints to
    /// their nearest street-connected support cells before retrying once.
    /// </summary>
    internal TownNavRoute PlanRoute(Vector3 fromWorld, Vector3 toWorld)
    {
        if (!published)
            return new TownNavRoute(NavigationPathOutcome.StartNotWalkable, []);

        Vector3 start = fromWorld;
        Vector3 goal = toWorld;
        NavigationStepResult result = QueryStep(start, goal);

        if (result.Outcome != NavigationPathOutcome.Reached)
        {
            Vector3 snappedStart = NearestConnectedSupport(start, AnchorSearchRingCells) ?? start;
            Vector3 snappedGoal = NearestConnectedSupport(goal, AnchorSearchRingCells) ?? goal;
            if (snappedStart != start || snappedGoal != goal)
            {
                start = snappedStart;
                goal = snappedGoal;
                result = QueryStep(start, goal);
            }
        }

        // If newly streamed terrain chunks committed during the residency debounce window, republish immediately and retry once (#11707).
        if (result.Outcome != NavigationPathOutcome.Reached
            && latestResidencyRevision != publishedResidencyRevision
            && lastAnchors is not null
            && lastCollisionRevision is not null)
        {
            EnsurePublished(
                lastAnchors,
                lastFocusWorld,
                lastCollisionRevision,
                force: true,
                residencyRevision: latestResidencyRevision,
                pendingResidencyAdmissions: latestPendingResidencyAdmissions);
            start = NearestConnectedSupport(fromWorld, AnchorSearchRingCells) ?? fromWorld;
            goal = NearestConnectedSupport(toWorld, AnchorSearchRingCells) ?? toWorld;
            result = QueryStep(start, goal);
        }

        if (result.Outcome != NavigationPathOutcome.Reached)
        {
            FailedQueries++;
            LastFailure = string.Create(CultureInfo.InvariantCulture,
                $"{result.Outcome} ({start.X:F1},{start.Y:F1},{start.Z:F1})->({goal.X:F1},{goal.Y:F1},{goal.Z:F1}) visited={result.Visited} hub={(streetHubWorld is Vector3 h ? $"{h.X:F1},{h.Z:F1}" : "none")}");
            return new TownNavRoute(result.Outcome, []);
        }

        ReadOnlySpan<PlanarNavCell> cells = result.Path.Span;
        if (cells.Length == 0)
            return new TownNavRoute(NavigationPathOutcome.Reached, [goal]);

        Vector3[] waypoints = new Vector3[cells.Length];
        for (int i = 0; i < cells.Length; i++)
        {
            Vector3 localCell = new(
                (float)((cells[i].X + 0.5) * CellSizeMetres),
                (float)(cells[i].Y * CellSizeMetres),
                (float)((cells[i].Z + 0.5) * CellSizeMetres));
            Vector3 world = this.toWorld(localCell);
            waypoints[i] = new Vector3(world.X, (float)groundAt(world.X, world.Z), world.Z);
        }

        // Preserve exact snapped goal as the final waypoint so residents settle cleanly at their anchor.
        waypoints[^1] = new Vector3(goal.X, (float)groundAt(goal.X, goal.Z), goal.Z);
        return new TownNavRoute(NavigationPathOutcome.Reached, waypoints);
    }

    internal string Readout()
    {
        string summary = string.Create(CultureInfo.InvariantCulture,
            $"grid={gridId} published={published} rev={PublishRevision} walkable={LastWalkableCells} " +
            $"publishMs={LastPublishMilliseconds:F1} queries={Queries} failed={FailedQueries} waterClosed={ClosedWaterCells}");
        return FailedQueries > 0 && !string.IsNullOrEmpty(LastFailure)
            ? $"{summary} lastFailure=({LastFailure})"
            : summary;
    }

    /// <summary>
    /// Samples walkable support cells, blocked columns, and blocked links between supported adjacent cells on this
    /// town's dedicated <see cref="TownPeopleGridId"/> (<c>2000</c>) around <paramref name="focusWorld"/> for the
    /// <c>people.nav</c> debug overlay (#11668). Uses <see cref="ISpatialService.ExplainCollisionNavigationColumn"/>
    /// and <see cref="ISpatialService.ExplainCollisionNavigationEdge"/> because <see cref="SpatialMapRequest"/> does
    /// not accept a <c>GridId</c>.
    /// </summary>
    internal TownNavOverlaySnapshot SampleNavOverlay(Vector3 focusWorld, int radiusCells)
    {
        if (!published || radiusCells < 0) return TownNavOverlaySnapshot.Empty;

        Vector3 focusLocal = toLocal(focusWorld);
        long centerX = (long)MathF.Floor(focusLocal.X / (float)CellSizeMetres);
        long centerZ = (long)MathF.Floor(focusLocal.Z / (float)CellSizeMetres);
        int side = (radiusCells * 2) + 1;
        List<TownNavCellSample> cells = new(side * side);
        (PlanarNavCell Cell, Vector3 World)?[,] supported = new (PlanarNavCell, Vector3)?[side, side];

        for (int iz = 0; iz < side; iz++)
        for (int ix = 0; ix < side; ix++)
        {
            long cx = centerX + ix - radiusCells;
            long cz = centerZ + iz - radiusCells;
            Vector3 worldMid = toWorld(new Vector3((float)((cx + 0.5) * CellSizeMetres), focusLocal.Y, (float)((cz + 0.5) * CellSizeMetres)));
            if (!CoversWorld(worldMid)) continue;

            CollisionNavigationColumnResult column = engine.Spatial
                .ExplainCollisionNavigationColumn(new CollisionNavigationColumnRequest(Session, cx, cz, gridId));

            bool foundSupport = false;
            float bestY = float.NaN;
            float bestDist = float.PositiveInfinity;
            PlanarNavCell bestCell = default;
            foreach (CollisionNavigationSample s in column.Samples.Span)
            {
                if (s.Outcome != CollisionNavigationSampleOutcome.Support) continue;
                float standingY = (float)s.StandingY;
                float dist = MathF.Abs(standingY - focusLocal.Y);
                if (dist < bestDist)
                {
                    bestDist = dist;
                    bestY = standingY;
                    bestCell = s.Cell;
                    foundSupport = true;
                }
            }

            if (foundSupport)
            {
                Vector3 supportWorld = toWorld(new Vector3((float)((cx + 0.5) * CellSizeMetres), bestY, (float)((cz + 0.5) * CellSizeMetres)));
                supported[ix, iz] = (bestCell, supportWorld);
                cells.Add(new TownNavCellSample(supportWorld, Walkable: true));
            }
            else
            {
                double gy = groundAt(worldMid.X, worldMid.Z);
                cells.Add(new TownNavCellSample(new Vector3(worldMid.X, (float)gy, worldMid.Z), Walkable: false));
            }
        }

        List<TownNavBlockedLink> blockedLinks = [];
        for (int iz = 0; iz < side; iz++)
        for (int ix = 0; ix < side; ix++)
        {
            if (supported[ix, iz] is not (PlanarNavCell cellA, Vector3 worldA)) continue;

            if (ix + 1 < side && supported[ix + 1, iz] is (PlanarNavCell cellRight, Vector3 worldRight))
                CheckEdgeLink(cellA, worldA, cellRight, worldRight, blockedLinks);

            if (iz + 1 < side && supported[ix, iz + 1] is (PlanarNavCell cellForward, Vector3 worldForward))
                CheckEdgeLink(cellA, worldA, cellForward, worldForward, blockedLinks);
        }

        return new TownNavOverlaySnapshot(cells, blockedLinks);
    }

    private void CheckEdgeLink(
        PlanarNavCell cellA,
        Vector3 worldA,
        PlanarNavCell cellB,
        Vector3 worldB,
        List<TownNavBlockedLink> blockedLinks)
    {
        CollisionNavigationEdgeReadout ab = engine.Spatial.ExplainCollisionNavigationEdge(
            new CollisionNavigationEdgeRequest(Session, cellA, cellB, gridId));
        if (!ab.Admitted)
        {
            blockedLinks.Add(new TownNavBlockedLink(worldA, worldB, ab.Outcome));
            return;
        }

        CollisionNavigationEdgeReadout ba = engine.Spatial.ExplainCollisionNavigationEdge(
            new CollisionNavigationEdgeRequest(Session, cellB, cellA, gridId));
        if (!ba.Admitted)
            blockedLinks.Add(new TownNavBlockedLink(worldB, worldA, ba.Outcome));
    }

    private NavigationStepResult QueryStep(Vector3 startWorld, Vector3 goalWorld)
    {
        Queries++;
        return engine.Spatial.EvaluateNavigationStep(new NavigationStepRequest(
            Session,
            toLocal(startWorld),
            toLocal(goalWorld),
            QueryStepMetres,
            MaximumVisitedCells,
            gridId));
    }

    private void ApplyWaterOverlay(Vector3 boxMinLocal, Vector3 boxMaxLocal)
    {
        ClosedWaterCells = 0;
        if (waterAt is null) return;

        long minX = (long)MathF.Floor(boxMinLocal.X / (float)CellSizeMetres);
        long maxX = (long)MathF.Ceiling(boxMaxLocal.X / (float)CellSizeMetres);
        long minZ = (long)MathF.Floor(boxMinLocal.Z / (float)CellSizeMetres);
        long maxZ = (long)MathF.Ceiling(boxMaxLocal.Z / (float)CellSizeMetres);

        List<NavigationTraversalCell> closed = [];
        for (long cz = minZ; cz < maxZ; cz++)
        for (long cx = minX; cx < maxX; cx++)
        {
            Vector3 world = toWorld(new Vector3((float)((cx + 0.5) * CellSizeMetres), 0f, (float)((cz + 0.5) * CellSizeMetres)));
            if (waterAt((long)Math.Floor(world.X), (long)Math.Floor(world.Z)) is not (double top, double depth, bool ice)) continue;
            if (ice || depth < WaterCloseDepthMetres) continue;

            float localWaterTop = toLocal(new Vector3(world.X, (float)top, world.Z)).Y;
            CollisionNavigationColumnResult column = engine.Spatial.ExplainCollisionNavigationColumn(
                new CollisionNavigationColumnRequest(Session, cx, cz, gridId));
            HashSet<PlanarNavCell> seen = [];
            foreach (CollisionNavigationSample sample in column.Samples.Span)
            {
                if (sample.Outcome != CollisionNavigationSampleOutcome.Support || !seen.Add(sample.Cell)) continue;
                if (sample.StandingY < localWaterTop - depth - WaterUnderBedMetres) continue;
                if (localWaterTop - sample.StandingY >= WaterCloseDepthMetres)
                    closed.Add(new NavigationTraversalCell(sample.Cell, Allowed: false, TraversalCost: 1));
            }
        }

        try
        {
            if (closed.Count == 0)
                engine.Spatial.ClearNavigationTraversal(new NavigationTraversalClearRequest(Session, gridId));
            else
                engine.Spatial.ReplaceNavigationTraversal(new NavigationTraversalReplaceRequest(Session, closed.ToArray(), gridId));
            ClosedWaterCells = closed.Count;
        }
        catch (EngineCallException)
        {
            ClosedWaterCells = 0;
        }
    }

    private static CollisionNavigationConfig BuildConfig(ISpatialService spatial, ulong gridId)
    {
        CollisionNavigationConfig defaults = spatial.DefaultCollisionNavigationConfig();
        CharacterControllerConfig baseline = spatial.DefaultCharacterControllerConfig();
        CharacterControllerConfig human = baseline with
        {
            Shape = baseline.Shape with
            {
                StandingHeight = HumanStandingHeight,
                CrouchedHeight = HumanCrouchedHeight,
                Radius = HumanCapsuleRadius,
                ContactSkin = HumanContactSkin,
            },
            Surface = baseline.Surface with
            {
                MaximumSlopeRadians = HumanMaxSlopeDegrees * MathF.PI / 180f,
                MaximumStepHeight = HumanMaxStepHeight,
            },
        };

        return defaults with
        {
            GridId = gridId,
            CellSize = CellSizeMetres,
            ChunkSize = ChunkSizeCells,
            MaximumCells = MinimumMaximumCells,
            Character = human,
            DiagonalNeighbors = true,
            MaximumDrop = HumanMaxDropMetres,
            VerticalSearchCells = VerticalSearchCells,
            SnapAbove = FeetSnapMetres,
            SnapBelow = FeetSnapMetres,
        };
    }
}
