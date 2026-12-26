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
    private const int LocalReverseCheckHops = 6;
    private const uint LocalReverseMaxVisited = 4_096U;
    private const uint TransitiveReversePerHopVisited = 48U;
    private const float DisconnectedGoalLocalRangeMetres = 12f;
    private const int WaterInvalidationRadiusCells = 8;
    internal const int ExplainColumnWorkCost = 1;
    internal const int HubCheckWorkCost = 12;
    internal const int RoutePlanWorkCost = 12;
    internal const int FacingCheckWorkCost = 12;
    private const double AnchorLevelSlackMetres = 1.8;
    /// <summary>People don't walk through water this deep, in a town or on the way into one.</summary>
    internal const double WaterCloseDepthMetres = 0.5;
    private const double WaterUnderBedMetres = 1.0;
    private const double ResidencyRepublishDebounceSeconds = 1.5;
    // Incremental water scan budgets (#12696): keeps water-level refreshes well under frame budget on 23,400-column Port Lee.
    private const int WaterColumnsPerUpdate = 64;
    private const int MaxWaterExplainsPerUpdate = 8;
    private const int MaxHubSamples = 5;
    private const float FacingSkipUpperRayThresholdMetres = 0.5f;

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

    private readonly record struct CachedSupport(PlanarNavCell Cell, double StandingY, Vector3 WorldPos);
    private readonly record struct CachedAnchor(Vector3 WorldPos, PlanarNavCell? Cell, bool ConnectedToHub = true);

    private readonly IEngineContext engine;
    private readonly Func<SpatialSession> getSession;
    private readonly Func<Vector3, Vector3> toLocal;
    private readonly Func<Vector3, Vector3> toWorld;
    private readonly Func<double, double, double> groundAt;
    private readonly Func<long, long, (double Top, double Depth, bool Ice)?>? waterAt;
    private readonly ulong gridId;
    private readonly bool deferredPublish;
    private readonly bool incrementalWater;
    private readonly CollisionNavigationConfig baseConfig;
    private readonly Dictionary<string, CachedAnchor> anchorCache = new(StringComparer.Ordinal);
    private readonly Dictionary<(long Cx, long Cz), CachedSupport[]> columnSupportCache = [];
    private readonly Dictionary<PlanarNavCell, bool> hubConnectedCache = [];
    private readonly Dictionary<(long Qx, long Qz, int YawBucket), float> openFacingCache = [];
    private readonly HashSet<PlanarNavCell> appliedWaterClosed = [];
    private readonly HashSet<(long Cx, long Cz)> appliedWaterClosedColumns = [];
    private readonly HashSet<PlanarNavCell> pendingWaterClosed = [];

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
    private bool publishedCoversWholeTown;
    private (Vector3 WorldPos, PlanarNavCell? Cell)? streetHub;
    private bool gridInstalled;
    private bool waterReady;
    private bool pendingHubPick;
    private CollisionNavigationReplaceReceipt lastReceipt;
    private ulong installedNavigationRevision;
    private ulong installedProjectionHash;

    // Deferred ReplaceCollisionNavigation tracking (#12696).
    private bool deferredPending;
    private string? deferredTownKey;
    private object? deferredCollisionRevision;
    private long deferredResidencyRevision;
    private Vector3 deferredBoxMin;
    private Vector3 deferredBoxMax;
    private Vector3 deferredFocusWorld;
    private bool deferredCoversWholeTown;
    private TownAnchorSet? deferredAnchors;

    // Incremental row-sliced water traversal scan state (#12696).
    private bool waterInitialized;
    private bool waterScanActive;
    private long requestedWaterRevision = long.MinValue;
    private long waterMinX, waterMaxX, waterMinZ, waterMaxZ;
    private long waterScanX, waterScanZ;

    internal TownPeopleNavigation(
        IEngineContext engine,
        SpatialSession session,
        Func<Vector3, Vector3> toLocal,
        Func<Vector3, Vector3> toWorld,
        Func<double, double, double> groundAt,
        Func<long, long, (double Top, double Depth, bool Ice)?>? waterAt = null,
        ulong gridId = TownPeopleGridId,
        bool deferredPublish = false,
        bool incrementalWater = false)
        : this(engine, () => session ?? throw new ArgumentNullException(nameof(session)), toLocal, toWorld, groundAt, waterAt, gridId, deferredPublish, incrementalWater)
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
        ulong gridId = TownPeopleGridId,
        bool deferredPublish = false,
        bool incrementalWater = false)
    {
        this.engine = engine ?? throw new ArgumentNullException(nameof(engine));
        this.getSession = getSession ?? throw new ArgumentNullException(nameof(getSession));
        this.toLocal = toLocal ?? throw new ArgumentNullException(nameof(toLocal));
        this.toWorld = toWorld ?? throw new ArgumentNullException(nameof(toWorld));
        this.groundAt = groundAt ?? throw new ArgumentNullException(nameof(groundAt));
        this.waterAt = waterAt;
        this.gridId = gridId;
        this.deferredPublish = deferredPublish;
        this.incrementalWater = incrementalWater;
        baseConfig = BuildConfig(engine.Spatial, gridId);
    }

    private SpatialSession Session => getSession();

    internal bool Published => gridInstalled && waterReady;
    internal bool DeferredPublishEnabled => deferredPublish;
    internal long PublishRevision { get; private set; }
    internal long GraphRevision { get; private set; }
    internal long SolidGraphRevision { get; private set; }
    internal ulong LastWalkableCells => lastReceipt.WalkableCellCount;
    internal double LastPublishMilliseconds { get; private set; }
    internal long Queries { get; private set; }
    internal long FailedQueries { get; private set; }
    internal string? LastFailure { get; private set; }
    internal int ClosedWaterCells { get; private set; }
    internal int CollisionReplaces { get; private set; }
    internal int HubPicks { get; private set; }
    internal int ColumnExplains { get; private set; }
    internal int TraversalApplies { get; private set; }
    internal bool WaterScanPending => waterScanActive;
    internal bool DeferredPublishPending => deferredPending;

    /// <summary>
    /// Ensures Engine collision navigation is published for the active town when the town, solid collision revision,
    /// focus (only for oversized towns), or streamed terrain chunk residency shifts (#11707, #12696).
    /// Water-level moves (<paramref name="waterRevision"/>) are decoupled from solid rebuilds and scanned incrementally,
    /// calling <see cref="ISpatialService.ReplaceNavigationTraversal"/> only when the closed cell set changes.
    /// Returns true if a new solid/residency publication installed during this call.
    /// </summary>
    internal bool EnsurePublished(
        TownAnchorSet anchors,
        Vector3 focusWorld,
        object collisionRevision,
        bool force = false,
        long residencyRevision = 0,
        int pendingResidencyAdmissions = 0,
        long waterRevision = 0)
    {
        ArgumentNullException.ThrowIfNull(anchors);

        lastAnchors = anchors;
        lastFocusWorld = focusWorld;
        lastCollisionRevision = collisionRevision;
        latestResidencyRevision = residencyRevision;
        latestPendingResidencyAdmissions = Math.Max(0, pendingResidencyAdmissions);

        bool newlyInstalled = PollDeferredPublish(waterRevision);

        bool townChanged = !string.Equals(publishedTownKey, anchors.SettlementKey, StringComparison.Ordinal);
        bool collisionChanged = !Equals(publishedCollisionRevision, collisionRevision);
        bool focusMoved = gridInstalled
            && !publishedCoversWholeTown
            && Vector2.Distance(new(publishedCenterWorld.X, publishedCenterWorld.Z), new(focusWorld.X, focusWorld.Z)) > RepublishMoveMetres;

        bool hardChange;
        if (deferredPending)
        {
            // Only supersede an in-flight deferred derivation when the target town or solid collision changed since it was queued.
            hardChange = !string.Equals(deferredTownKey, anchors.SettlementKey, StringComparison.Ordinal)
                || !Equals(deferredCollisionRevision, collisionRevision);
        }
        else
        {
            hardChange = force
                || !gridInstalled
                || townChanged
                || collisionChanged
                || focusMoved;
        }

        bool needsResidencyRepublish = false;
        if (!hardChange && !deferredPending && gridInstalled)
        {
            if (residencyRevision != publishedResidencyRevision)
            {
                bool debounced = pendingResidencyAdmissions > 0
                    && lastPublishTimestamp != 0
                    && Stopwatch.GetElapsedTime(lastPublishTimestamp).TotalSeconds < ResidencyRepublishDebounceSeconds;
                needsResidencyRepublish = !debounced;
            }
        }

        if (hardChange || needsResidencyRepublish)
        {
            (Vector3 boxMin, Vector3 boxMax, bool coversWholeTown) = ComputeTownBox(anchors, focusWorld);
            uint spanX = (uint)Math.Max(1, (int)MathF.Ceiling((boxMax.X - boxMin.X) / (float)CellSizeMetres));
            uint spanZ = (uint)Math.Max(1, (int)MathF.Ceiling((boxMax.Z - boxMin.Z) / (float)CellSizeMetres));
            uint maxCells = Math.Clamp(checked(spanX * spanZ), MinimumMaximumCells, AbsoluteMaximumCells);
            CollisionNavigationConfig config = baseConfig with { MaximumCells = maxCells };

            long started = Stopwatch.GetTimestamp();
            if (deferredPublish)
            {
                CollisionNavigationReplaceReceipt receipt = engine.Spatial.ReplaceCollisionNavigation(
                    new CollisionNavigationReplaceRequest(Session, boxMin, boxMax, config, Deferred: true));
                CollisionReplaces++;
                LastPublishMilliseconds = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
                if (receipt.Pending)
                {
                    deferredPending = true;
                    deferredTownKey = anchors.SettlementKey;
                    deferredCollisionRevision = collisionRevision;
                    deferredResidencyRevision = residencyRevision;
                    deferredBoxMin = boxMin;
                    deferredBoxMax = boxMax;
                    deferredFocusWorld = focusWorld;
                    deferredCoversWholeTown = coversWholeTown;
                    deferredAnchors = anchors;
                }
                else
                {
                    deferredPending = false;
                    OnNavigationInstalled(receipt, anchors, boxMin, boxMax, focusWorld, coversWholeTown, collisionRevision, residencyRevision, waterRevision);
                    newlyInstalled = true;
                }
            }
            else
            {
                CollisionNavigationReplaceReceipt receipt = engine.Spatial.ReplaceCollisionNavigation(
                    new CollisionNavigationReplaceRequest(Session, boxMin, boxMax, config));
                CollisionReplaces++;
                deferredPending = false;
                OnNavigationInstalled(receipt, anchors, boxMin, boxMax, focusWorld, coversWholeTown, collisionRevision, residencyRevision, waterRevision);
                LastPublishMilliseconds = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
                newlyInstalled = true;
            }
        }

        // Complete deferred dry street-hub selection one frame after the initial water closure pass finishes (#12696 R12696-1).
        if (gridInstalled && pendingHubPick)
        {
            pendingHubPick = false;
            streetHub = PickStreetHub(anchors);
            if (streetHub is (_, PlanarNavCell hubCell))
                hubConnectedCache[hubCell] = true;
            waterReady = true;
            return true;
        }

        // Advance water traversal independently of solid collision rebuilds (#12696).
        if (gridInstalled && waterAt is not null)
        {
            if (!waterInitialized || waterRevision != requestedWaterRevision)
                StartWaterScan(waterRevision);
            if (waterScanActive)
                AdvanceWaterScan(incrementalWater ? WaterColumnsPerUpdate : int.MaxValue, incrementalWater ? MaxWaterExplainsPerUpdate : int.MaxValue);
        }

        return newlyInstalled;
    }

    private bool PollDeferredPublish(long waterRevision)
    {
        if (!deferredPending) return false;
        CollisionNavigationReadout readout = engine.Spatial.ReadCollisionNavigation(
            new CollisionNavigationReadRequest(Session, gridId));
        if (readout.Pending) return false;

        deferredPending = false;
        if (readout.Refused || readout.Installed.NavigationRevision == 0 || deferredAnchors is null || deferredCollisionRevision is null)
            return false;

        if (readout.Installed.NavigationRevision == installedNavigationRevision && gridInstalled)
            return false;

        long started = Stopwatch.GetTimestamp();
        OnNavigationInstalled(
            readout.Installed,
            deferredAnchors,
            deferredBoxMin,
            deferredBoxMax,
            deferredFocusWorld,
            deferredCoversWholeTown,
            deferredCollisionRevision,
            deferredResidencyRevision,
            waterRevision);
        LastPublishMilliseconds = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        return true;
    }

    private void OnNavigationInstalled(
        CollisionNavigationReplaceReceipt receipt,
        TownAnchorSet anchors,
        Vector3 boxMin,
        Vector3 boxMax,
        Vector3 focusWorld,
        bool coversWholeTown,
        object collisionRevision,
        long residencyRevision,
        long waterRevision)
    {
        bool hadGrid = gridInstalled;
        bool sameTown = hadGrid && string.Equals(publishedTownKey, anchors.SettlementKey, StringComparison.Ordinal);
        bool sameBox = hadGrid && boxMin == publishedMinimumLocal && boxMax == publishedMaximumLocal;
        bool projectionChanged = !hadGrid || !sameTown || !sameBox || receipt.ProjectionHash != installedProjectionHash;

        lastReceipt = receipt;
        installedNavigationRevision = receipt.NavigationRevision;
        installedProjectionHash = receipt.ProjectionHash;
        publishedMinimumLocal = boxMin;
        publishedMaximumLocal = boxMax;
        publishedCenterWorld = focusWorld;
        publishedCoversWholeTown = coversWholeTown;
        publishedTownKey = anchors.SettlementKey;
        publishedCollisionRevision = collisionRevision;
        publishedResidencyRevision = residencyRevision;
        lastPublishTimestamp = Stopwatch.GetTimestamp();
        gridInstalled = true;
        PublishRevision++;

        if (projectionChanged)
        {
            columnSupportCache.Clear();
            hubConnectedCache.Clear();
            openFacingCache.Clear();
            anchorCache.Clear();
            appliedWaterClosed.Clear();
            appliedWaterClosedColumns.Clear();
            pendingWaterClosed.Clear();
            ClosedWaterCells = 0;
            waterInitialized = false;
            waterScanActive = false;
            pendingHubPick = false;
            streetHub = null;
            requestedWaterRevision = long.MinValue;
            GraphRevision++;
            SolidGraphRevision++;

            if (waterAt is null)
            {
                waterReady = true;
                streetHub = PickOrKeepStreetHub(anchors, canReuseExisting: sameTown && sameBox);
                if (streetHub is (_, PlanarNavCell hubCell))
                    hubConnectedCache[hubCell] = true;
            }
            else if (!incrementalWater)
            {
                // Synchronous water mode: close deep water before picking the street hub so wet cells are never reachable.
                StartWaterScan(waterRevision);
                AdvanceWaterScan(int.MaxValue, int.MaxValue);
                waterReady = true;
                streetHub = PickOrKeepStreetHub(anchors, canReuseExisting: sameTown && sameBox);
                if (streetHub is (_, PlanarNavCell hubCell))
                    hubConnectedCache[hubCell] = true;
            }
            else
            {
                // Incremental water mode (#12696 R12696-1): keep Published false until the water scan closes wet cells
                // and a dry street hub is selected so no placement, snap, or route can cross water during the pending scan.
                waterReady = false;
                StartWaterScan(waterRevision);
            }
        }
        else if (appliedWaterClosed.Count > 0)
        {
            // ReplaceCollisionNavigation clears traversal overlays on the replaced grid even when 0 columns changed:
            // re-install the cached closed water cells directly in O(closed) without re-scanning waterAt.
            ReapplyCachedWaterOverlay();
        }
    }

    private (Vector3 BoxMin, Vector3 BoxMax, bool CoversWholeTown) ComputeTownBox(TownAnchorSet anchors, Vector3 focusWorld)
    {
        // Compute world AABB from the town's own anchors (including FallbackArrival) so vertical box bounds never churn with focusWorld.Y (#12696).
        float minX = (float)anchors.FallbackArrival.WorldPos.X, maxX = minX;
        float minY = (float)anchors.FallbackArrival.WorldPos.Y, maxY = minY;
        float minZ = (float)anchors.FallbackArrival.WorldPos.Z, maxZ = minZ;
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
        bool fitsX = townMaxX - townMinX <= maxSpan;
        bool fitsZ = townMaxZ - townMinZ <= maxSpan;
        if (fitsX)
        {
            minX = MathF.Floor(townMinX);
            maxX = MathF.Ceiling(townMaxX);
        }
        else
        {
            minX = MathF.Floor(MathF.Max(townMinX, focusWorld.X - MaxBoxHalfExtentMetres));
            maxX = MathF.Ceiling(MathF.Min(townMaxX, focusWorld.X + MaxBoxHalfExtentMetres));
        }

        if (fitsZ)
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

        float minWorldY = MathF.Floor(minY - BoxBelowMetres);
        float maxWorldY = MathF.Ceiling(maxY + BoxAboveMetres);

        Vector3 localMin = toLocal(new Vector3(minX, minWorldY, minZ));
        Vector3 localMax = toLocal(new Vector3(maxX, maxWorldY, maxZ));
        Vector3 boxMin = new(MathF.Floor(MathF.Min(localMin.X, localMax.X)), MathF.Floor(MathF.Min(localMin.Y, localMax.Y)), MathF.Floor(MathF.Min(localMin.Z, localMax.Z)));
        Vector3 boxMax = new(MathF.Ceiling(MathF.Max(localMin.X, localMax.X)), MathF.Ceiling(MathF.Max(localMin.Y, localMax.Y)), MathF.Ceiling(MathF.Max(localMin.Z, localMax.Z)));
        return (boxMin, boxMax, fitsX && fitsZ);
    }

    /// <summary>Clears the town navigation grid from the Engine session when leaving town or resetting the world.</summary>
    internal void Clear()
    {
        if (gridInstalled || deferredPending)
        {
            engine.Spatial.ClearNavigation(new NavigationClearRequest(Session, gridId));
        }

        gridInstalled = false;
        waterReady = false;
        pendingHubPick = false;
        deferredPending = false;
        deferredAnchors = null;
        deferredTownKey = null;
        deferredCollisionRevision = null;
        installedNavigationRevision = 0;
        installedProjectionHash = 0;
        publishedTownKey = null;
        publishedCollisionRevision = null;
        publishedResidencyRevision = 0;
        publishedCoversWholeTown = false;
        latestResidencyRevision = 0;
        latestPendingResidencyAdmissions = 0;
        lastPublishTimestamp = 0;
        lastAnchors = null;
        lastCollisionRevision = null;
        streetHub = null;
        anchorCache.Clear();
        columnSupportCache.Clear();
        hubConnectedCache.Clear();
        openFacingCache.Clear();
        appliedWaterClosed.Clear();
        appliedWaterClosedColumns.Clear();
        pendingWaterClosed.Clear();
        waterInitialized = false;
        waterScanActive = false;
        requestedWaterRevision = long.MinValue;
        ClosedWaterCells = 0;
    }

    internal bool CoversWorld(Vector3 worldPos)
    {
        if (!Published) return false;
        Vector3 local = toLocal(worldPos);
        return local.X >= publishedMinimumLocal.X && local.X <= publishedMaximumLocal.X
            && local.Y >= publishedMinimumLocal.Y && local.Y <= publishedMaximumLocal.Y
            && local.Z >= publishedMinimumLocal.Z && local.Z <= publishedMaximumLocal.Z;
    }

    /// <summary>Returns whether <paramref name="worldPos"/> lies in unfrozen water at least <see cref="WaterCloseDepthMetres"/> deep (#12696 R12696-1).</summary>
    internal bool IsWaterClosedAt(Vector3 worldPos)
    {
        if (waterAt is null) return false;
        if (waterAt((long)Math.Floor(worldPos.X), (long)Math.Floor(worldPos.Z)) is not (double top, double depth, bool ice))
            return false;
        return !ice && depth >= WaterCloseDepthMetres && (top - worldPos.Y) >= WaterCloseDepthMetres;
    }

    /// <summary>
    /// Projects a semantic <see cref="TownAnchor"/> (e.g. a doorway beside a porch post or a counter beside a keeper box)
    /// onto the nearest Engine-certified walkable support cell connected to the town's street network (so hollow building
    /// interiors or enclosed pockets behind door plugs are never chosen). Cached per publication.
    /// </summary>
    internal Vector3 ResolveWalkableAnchor(TownAnchor anchor)
    {
        int unlimited = int.MaxValue;
        TryResolveWalkableAnchor(anchor, ref unlimited, out Vector3 resolved);
        return resolved;
    }

    /// <summary>
    /// Budgeted variant of <see cref="ResolveWalkableAnchor"/> (#12696): deducts uncached column explains and hub-connectivity
    /// checks from <paramref name="workBudget"/>. Returns false if the frame budget runs out mid-search; all partial column
    /// and connectivity results stay cached so the next update resumes in O(1) without repeating work.
    /// </summary>
    internal bool TryResolveWalkableAnchor(TownAnchor anchor, ref int workBudget, out Vector3 worldPos)
    {
        ArgumentNullException.ThrowIfNull(anchor);
        if (anchorCache.TryGetValue(anchor.Id, out CachedAnchor cached))
        {
            worldPos = cached.WorldPos;
            return true;
        }

        Vector3 raw = new((float)anchor.WorldPos.X, (float)groundAt(anchor.WorldPos.X, anchor.WorldPos.Z), (float)anchor.WorldPos.Z);
        if (anchor.Kind == TownAnchorKind.Counter || !CoversWorld(raw))
        {
            // Counter keepers stand behind their authored counter box (intentionally separated from street walkability).
            // Don't cache raw fallback before navigation is published so anchors snap cleanly once deferred nav installs.
            if (anchor.Kind == TownAnchorKind.Counter)
                anchorCache[anchor.Id] = new CachedAnchor(raw, null);
            worldPos = raw;
            return true;
        }

        if (!TryNearestConnectedSupportCell(raw, AnchorSearchRingCells, ref workBudget, out CachedAnchor? connected))
        {
            worldPos = raw;
            return false;
        }

        CachedAnchor resolved;
        if (connected is CachedAnchor ok)
        {
            resolved = ok;
        }
        else if (FirstSupportCell(raw, AnchorSearchRingCells) is CachedAnchor fallback)
        {
            resolved = fallback with { ConnectedToHub = false };
            if (fallback.Cell is PlanarNavCell fallbackCell)
                hubConnectedCache[fallbackCell] = false;
        }
        else
        {
            resolved = new CachedAnchor(raw, null, ConnectedToHub: false);
        }

        anchorCache[anchor.Id] = resolved;
        worldPos = resolved.WorldPos;
        return true;
    }

    private bool CoversInstalledGrid(Vector3 worldPos)
    {
        if (!gridInstalled) return false;
        Vector3 local = toLocal(worldPos);
        return local.X >= publishedMinimumLocal.X && local.X <= publishedMaximumLocal.X
            && local.Y >= publishedMinimumLocal.Y && local.Y <= publishedMaximumLocal.Y
            && local.Z >= publishedMinimumLocal.Z && local.Z <= publishedMaximumLocal.Z;
    }

    private CachedAnchor? FirstSupportCell(Vector3 worldPos, int ringCells)
    {
        if (!CoversInstalledGrid(worldPos)) return null;
        Vector3 local = toLocal(worldPos);
        long cx = (long)Math.Floor(local.X / CellSizeMetres);
        long cz = (long)Math.Floor(local.Z / CellSizeMetres);
        List<(double Distance, CachedSupport Support)> ringFound = [];

        for (int ring = 0; ring <= ringCells; ring++)
        {
            ringFound.Clear();
            CollectSupportsOnRing(cx, cz, local, ring, ringFound);
            if (ringFound.Count == 0) continue;
            ringFound.Sort((a, b) => a.Distance.CompareTo(b.Distance));
            CachedSupport best = ringFound[0].Support;
            return new CachedAnchor(best.WorldPos, best.Cell);
        }

        return null;
    }

    /// <summary>
    /// Returns the nearest Engine-certified walkable support cell centre near <paramref name="worldPos"/> within
    /// <paramref name="ringCells"/> cells on roughly the same level that connects to the town's open street network.
    /// Returns null if no connected support cell exists in that ring.
    /// </summary>
    internal Vector3? NearestSupport(Vector3 worldPos, int ringCells = AnchorSearchRingCells) =>
        NearestConnectedSupportCell(worldPos, ringCells)?.WorldPos;

    /// <summary>Budgeted variant of <see cref="NearestSupport"/> (#12696).</summary>
    internal bool TryNearestSupport(Vector3 worldPos, int ringCells, ref int workBudget, out Vector3? resolved)
    {
        if (!TryNearestConnectedSupportCell(worldPos, ringCells, ref workBudget, out CachedAnchor? found))
        {
            resolved = null;
            return false;
        }

        resolved = found?.WorldPos;
        return true;
    }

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
        int unlimited = int.MaxValue;
        TryFindNearestFreeSupport(worldPos, ringCells, isOccupied, seedKey, ref unlimited, out Vector3? found);
        return found;
    }

    /// <summary>Budgeted variant of <see cref="FindNearestFreeSupport"/> (#12696).</summary>
    internal bool TryFindNearestFreeSupport(
        Vector3 worldPos,
        int ringCells,
        Func<Vector3, bool> isOccupied,
        ulong seedKey,
        ref int workBudget,
        out Vector3? found)
    {
        ArgumentNullException.ThrowIfNull(isOccupied);
        if (!CoversWorld(worldPos))
        {
            found = null;
            return true;
        }

        Vector3 local = toLocal(worldPos);
        long cx = (long)Math.Floor(local.X / CellSizeMetres);
        long cz = (long)Math.Floor(local.Z / CellSizeMetres);
        List<(double Distance, CachedSupport Support)> ringFound = [];

        for (int ring = 0; ring <= ringCells; ring++)
        {
            ringFound.Clear();
            if (!TryCollectSupportsOnRing(cx, cz, local, ring, ringFound, ref workBudget))
            {
                found = null;
                return false;
            }

            if (ringFound.Count == 0) continue;

            // Preserve distance ordering while breaking near-equal distance rings deterministically per resident.
            ringFound.Sort((a, b) =>
            {
                float da = Vector2.Distance(new(a.Support.WorldPos.X, a.Support.WorldPos.Z), new(worldPos.X, worldPos.Z));
                float db = Vector2.Distance(new(b.Support.WorldPos.X, b.Support.WorldPos.Z), new(worldPos.X, worldPos.Z));
                int band = MathF.Round(da * 4f).CompareTo(MathF.Round(db * 4f));
                if (band != 0) return band;
                double ua = TownPopulation.Unit($"free-cell|{seedKey}|{(long)MathF.Floor(a.Support.WorldPos.X)},{(long)MathF.Floor(a.Support.WorldPos.Z)}");
                double ub = TownPopulation.Unit($"free-cell|{seedKey}|{(long)MathF.Floor(b.Support.WorldPos.X)},{(long)MathF.Floor(b.Support.WorldPos.Z)}");
                return ua.CompareTo(ub);
            });

            foreach ((_, CachedSupport support) in ringFound)
            {
                if (isOccupied(support.WorldPos)) continue;
                if (!TryIsConnectedToHub(support.Cell, support.WorldPos, ref workBudget, out bool connected))
                {
                    found = null;
                    return false;
                }

                if (connected)
                {
                    found = support.WorldPos;
                    return true;
                }
            }
        }

        found = null;
        return true;
    }

    private bool TryIsConnectedToHub(PlanarNavCell cell, Vector3 candidate, ref int workBudget, out bool connected)
    {
        if (appliedWaterClosed.Contains(cell))
        {
            connected = false;
            return true;
        }

        if (hubConnectedCache.TryGetValue(cell, out bool known))
        {
            connected = known;
            return true;
        }

        if (streetHub is not (Vector3 hub, _))
        {
            connected = true;
            return true;
        }

        if (Vector2.Distance(new(candidate.X, candidate.Z), new(hub.X, hub.Z)) <= 1.2f)
        {
            hubConnectedCache[cell] = true;
            connected = true;
            return true;
        }

        if (workBudget <= 0)
        {
            connected = false;
            return false;
        }

        if (workBudget != int.MaxValue)
            workBudget -= HubCheckWorkCost;

        connected = IsConnectedToHubUncached(cell, candidate, hub);
        return true;
    }

    private bool IsConnectedToHubUncached(PlanarNavCell cell, Vector3 candidate, Vector3 hub)
    {
        // Require bidirectional reachability with the open street hub so one-way drops (porches/crates/ledges)
        // are never chosen as destinations residents cannot climb back up to (#11707, #12696).
        // 1. Forward search candidate -> hub (enclosed interior pockets exhaust in <0.1 ms).
        Vector3 candidateLocal = toLocal(candidate);
        Vector3 hubLocal = toLocal(hub);
        NavigationStepResult toHub = engine.Spatial.EvaluateNavigationStep(new NavigationStepRequest(
            Session, candidateLocal, hubLocal, QueryStepMetres, AnchorConnectMaxVisited, gridId));
        if (toHub.Outcome != NavigationPathOutcome.Reached)
        {
            hubConnectedCache[cell] = false;
            return false;
        }

        ReadOnlySpan<PlanarNavCell> toPath = toHub.Path.Span;
        if (toPath.Length <= 1)
        {
            hubConnectedCache[cell] = true;
            return true;
        }

        // 2. Fast local reverse check from a few steps down the path back to candidate: rejects one-way porch/crate/ledge drops
        // in ~0.5-4 ms instead of exhausting a 16,384-cell full-town reverse search (#12696).
        int localIdx = Math.Min(LocalReverseCheckHops, toPath.Length - 1);
        if (!CanReachFromCell(toPath[localIdx], candidateLocal, LocalReverseMaxVisited))
        {
            hubConnectedCache[cell] = false;
            return false;
        }

        // 3. Transitivity shortcut: if any cell along toPath is already certified bidirectionally connected to hub,
        // proving that cell reaches candidate proves hub <-> candidate without crossing the whole town (#12696).
        int knownIdx = -1;
        for (int i = 1; i < toPath.Length; i++)
        {
            if (hubConnectedCache.TryGetValue(toPath[i], out bool ok) && ok)
            {
                knownIdx = i;
                break;
            }
        }

        if (knownIdx >= 0)
        {
            bool connectedViaKnown;
            if (knownIdx <= localIdx)
            {
                // hub -> toPath[knownIdx] -> toPath[localIdx] (along toPath) -> candidate (localBack).
                connectedViaKnown = true;
            }
            else
            {
                uint budget = Math.Min(AnchorConnectMaxVisited, checked((uint)knownIdx * TransitiveReversePerHopVisited + LocalReverseMaxVisited));
                connectedViaKnown = CanReachFromCell(toPath[knownIdx], candidateLocal, budget);
            }

            hubConnectedCache[cell] = connectedViaKnown;
            if (connectedViaKnown)
            {
                for (int i = 0; i <= knownIdx; i++)
                    hubConnectedCache[toPath[i]] = true;
            }

            return connectedViaKnown;
        }

        // 4. First branch in a fresh town: run full reverse check hub -> candidate and warm the cache with both paths.
        NavigationStepResult fromHub = engine.Spatial.EvaluateNavigationStep(new NavigationStepRequest(
            Session, hubLocal, candidateLocal, QueryStepMetres, AnchorConnectMaxVisited, gridId));
        bool connected = fromHub.Outcome == NavigationPathOutcome.Reached;
        hubConnectedCache[cell] = connected;
        if (connected)
        {
            for (int i = 0; i < toPath.Length; i++)
                hubConnectedCache[toPath[i]] = true;
            ReadOnlySpan<PlanarNavCell> fromPath = fromHub.Path.Span;
            for (int i = 0; i < fromPath.Length; i++)
                hubConnectedCache[fromPath[i]] = true;
        }

        return connected;
    }

    private bool CanReachFromCell(PlanarNavCell fromCell, Vector3 targetLocal, uint maxVisited)
    {
        Vector3 startLocal = CellToLocalCenter(fromCell, out bool exactStandingY);
        NavigationWaypointReadout check = engine.Spatial.EvaluateNavigationWaypoint(new NavigationStepRequest(
            Session, startLocal, targetLocal, QueryStepMetres, maxVisited, gridId));
        if (check.Outcome == NavigationPathOutcome.Reached)
            return true;

        // On elevated decks/bridges/porches where StandingY differs from groundAt, query the column's exact StandingY once.
        if (!exactStandingY && check.Outcome is NavigationPathOutcome.StartNotWalkable or NavigationPathOutcome.StartBlocked)
        {
            CachedSupport[] supports = GetColumnSupports(fromCell.X, fromCell.Z);
            for (int i = 0; i < supports.Length; i++)
            {
                if (supports[i].Cell.Equals(fromCell))
                {
                    Vector3 exactLocal = new((float)((fromCell.X + 0.5) * CellSizeMetres), (float)supports[i].StandingY, (float)((fromCell.Z + 0.5) * CellSizeMetres));
                    return engine.Spatial.EvaluateNavigationWaypoint(new NavigationStepRequest(
                        Session, exactLocal, targetLocal, QueryStepMetres, maxVisited, gridId)).Outcome == NavigationPathOutcome.Reached;
                }
            }
        }

        return false;
    }

    private Vector3 CellToLocalCenter(PlanarNavCell cell, out bool exactStandingY)
    {
        if (columnSupportCache.TryGetValue((cell.X, cell.Z), out CachedSupport[]? supports))
        {
            for (int i = 0; i < supports.Length; i++)
            {
                if (supports[i].Cell.Equals(cell))
                {
                    exactStandingY = true;
                    return new Vector3((float)((cell.X + 0.5) * CellSizeMetres), (float)supports[i].StandingY, (float)((cell.Z + 0.5) * CellSizeMetres));
                }
            }
        }

        exactStandingY = false;
        Vector3 xzLocal = new((float)((cell.X + 0.5) * CellSizeMetres), 0f, (float)((cell.Z + 0.5) * CellSizeMetres));
        Vector3 world = toWorld(xzLocal);
        float groundedLocalY = toLocal(new Vector3(world.X, (float)groundAt(world.X, world.Z), world.Z)).Y;
        return new Vector3(xzLocal.X, groundedLocalY, xzLocal.Z);
    }

    /// <summary>Returns whether any remaining waypoint or goal passes through a closed water cell (#12696).</summary>
    internal bool IntersectsClosedWater(Vector3[] waypoints, int startIndex, Vector3 goalWorldPos)
    {
        if (appliedWaterClosedColumns.Count == 0)
            return false;

        bool IsPointClosed(Vector3 point)
        {
            Vector3 local = toLocal(point);
            long cx = (long)Math.Floor(local.X / CellSizeMetres);
            long cz = (long)Math.Floor(local.Z / CellSizeMetres);
            if (!appliedWaterClosedColumns.Contains((cx, cz)))
                return false;
            if (!columnSupportCache.TryGetValue((cx, cz), out CachedSupport[]? supports))
                return true;
            for (int s = 0; s < supports.Length; s++)
            {
                if (appliedWaterClosed.Contains(supports[s].Cell)
                    && Math.Abs(supports[s].StandingY - local.Y) <= AnchorLevelSlackMetres)
                {
                    return true;
                }
            }

            return false;
        }

        int first = Math.Max(0, startIndex);
        for (int i = first; i < waypoints.Length; i++)
        {
            if (IsPointClosed(waypoints[i]))
                return true;
        }

        return IsPointClosed(goalWorldPos);
    }

    private bool IsBidirectionallyConnected(Vector3 a, Vector3 b)
    {
        NavigationWaypointReadout to = engine.Spatial.EvaluateNavigationWaypoint(new NavigationStepRequest(
            Session, toLocal(a), toLocal(b), QueryStepMetres, AnchorConnectMaxVisited, gridId));
        if (to.Outcome != NavigationPathOutcome.Reached) return false;
        NavigationWaypointReadout back = engine.Spatial.EvaluateNavigationWaypoint(new NavigationStepRequest(
            Session, toLocal(b), toLocal(a), QueryStepMetres, AnchorConnectMaxVisited, gridId));
        return back.Outcome == NavigationPathOutcome.Reached;
    }

    private CachedAnchor? NearestConnectedSupportCell(Vector3 worldPos, int ringCells)
    {
        int unlimited = int.MaxValue;
        TryNearestConnectedSupportCell(worldPos, ringCells, ref unlimited, out CachedAnchor? found);
        return found;
    }

    private bool TryNearestConnectedSupportCell(Vector3 worldPos, int ringCells, ref int workBudget, out CachedAnchor? found)
    {
        if (!CoversWorld(worldPos))
        {
            found = null;
            return true;
        }

        Vector3 local = toLocal(worldPos);
        long cx = (long)Math.Floor(local.X / CellSizeMetres);
        long cz = (long)Math.Floor(local.Z / CellSizeMetres);
        List<(double Distance, CachedSupport Support)> ringFound = [];

        // Search ring by ring so already-walkable spots check 1 column instead of 169 (#12696).
        for (int ring = 0; ring <= ringCells; ring++)
        {
            ringFound.Clear();
            if (!TryCollectSupportsOnRing(cx, cz, local, ring, ringFound, ref workBudget))
            {
                found = null;
                return false;
            }

            if (ringFound.Count == 0) continue;
            ringFound.Sort((a, b) => a.Distance.CompareTo(b.Distance));

            if (streetHub is null)
            {
                CachedSupport first = ringFound[0].Support;
                found = new CachedAnchor(first.WorldPos, first.Cell);
                return true;
            }

            foreach ((_, CachedSupport support) in ringFound)
            {
                if (!TryIsConnectedToHub(support.Cell, support.WorldPos, ref workBudget, out bool connected))
                {
                    found = null;
                    return false;
                }

                if (connected)
                {
                    found = new CachedAnchor(support.WorldPos, support.Cell);
                    return true;
                }
            }
        }

        found = null;
        return true;
    }

    private (Vector3 WorldPos, PlanarNavCell? Cell)? PickOrKeepStreetHub(TownAnchorSet anchors, bool canReuseExisting)
    {
        // Keep the existing hub when the town and box are unchanged and it still sits on open street connected to peers (#12696).
        if (canReuseExisting && streetHub is { WorldPos: Vector3 existingPos, Cell: var existingCell } && CoversInstalledGrid(existingPos))
        {
            CachedAnchor? verified = FirstSupportCell(existingPos, ringCells: 0);
            if (verified is CachedAnchor ok && (existingCell is null || !appliedWaterClosed.Contains(existingCell.Value)))
            {
                IReadOnlyList<TownAnchor> strolls = anchors.ByKind(TownAnchorKind.StreetStroll);
                int checkedPeers = 0, reachedPeers = 0;
                int stride = Math.Max(1, strolls.Count / 3);
                for (int i = 0; i < strolls.Count && checkedPeers < 2; i += stride)
                {
                    Vector3 raw = new((float)strolls[i].WorldPos.X, (float)groundAt(strolls[i].WorldPos.X, strolls[i].WorldPos.Z), (float)strolls[i].WorldPos.Z);
                    if (FirstSupportCell(raw, ringCells: 1) is not CachedAnchor peer) continue;
                    if (Vector2.Distance(new(peer.WorldPos.X, peer.WorldPos.Z), new(ok.WorldPos.X, ok.WorldPos.Z)) <= 2.0f) continue;
                    checkedPeers++;
                    if (IsBidirectionallyConnected(ok.WorldPos, peer.WorldPos))
                        reachedPeers++;
                }

                if (checkedPeers == 0 || reachedPeers > 0)
                    return (ok.WorldPos, ok.Cell);
            }
        }

        return PickStreetHub(anchors);
    }

    private (Vector3 WorldPos, PlanarNavCell? Cell)? PickStreetHub(TownAnchorSet anchors)
    {
        HubPicks++;
        // Collect spread-out street candidates (arrival + evenly sampled StreetStroll anchors) and group them by
        // bidirectional reachability equivalence classes so an all-connected town runs O(N) waypoint checks instead of O(N^2) (#12696).
        List<CachedAnchor> candidates = [];
        void AddCandidate(TownAnchor anchor, int ring)
        {
            Vector3 raw = new((float)anchor.WorldPos.X, (float)groundAt(anchor.WorldPos.X, anchor.WorldPos.Z), (float)anchor.WorldPos.Z);
            if (FirstSupportCell(raw, ring) is not CachedAnchor support) return;
            if (candidates.All(existing => Vector2.Distance(new(existing.WorldPos.X, existing.WorldPos.Z), new(support.WorldPos.X, support.WorldPos.Z)) > 2.0f))
                candidates.Add(support);
        }

        AddCandidate(anchors.FallbackArrival, ring: 3);
        IReadOnlyList<TownAnchor> strolls = anchors.ByKind(TownAnchorKind.StreetStroll);
        if (strolls.Count > 0)
        {
            int step = Math.Max(1, strolls.Count / MaxHubSamples);
            for (int i = 0; i < strolls.Count && candidates.Count < MaxHubSamples + 1; i += step)
                AddCandidate(strolls[i], ring: 1);
        }

        if (candidates.Count <= 1)
            return candidates.Count == 1 ? (candidates[0].WorldPos, candidates[0].Cell) : null;

        List<(CachedAnchor Rep, List<PlanarNavCell> PathCells, int Count)> components = [(candidates[0], [], 1)];
        for (int i = 1; i < candidates.Count; i++)
        {
            CachedAnchor candidate = candidates[i];
            bool joined = false;
            for (int c = 0; c < components.Count; c++)
            {
                if (TryConnectBidirectionalPaths(components[c].Rep.WorldPos, candidate.WorldPos, components[c].PathCells))
                {
                    components[c] = (components[c].Rep, components[c].PathCells, components[c].Count + 1);
                    joined = true;
                    break;
                }
            }

            if (!joined)
                components.Add((candidate, [], 1));
        }

        int bestIdx = 0;
        for (int c = 1; c < components.Count; c++)
        {
            if (components[c].Count > components[bestIdx].Count)
                bestIdx = c;
        }

        CachedAnchor best = components[bestIdx].Rep;
        if (best.Cell is PlanarNavCell bestCell)
            hubConnectedCache[bestCell] = true;
        List<PlanarNavCell> backbone = components[bestIdx].PathCells;
        for (int i = 0; i < backbone.Count; i++)
            hubConnectedCache[backbone[i]] = true;

        return (best.WorldPos, best.Cell);
    }

    private bool TryConnectBidirectionalPaths(Vector3 a, Vector3 b, List<PlanarNavCell> pathCells)
    {
        NavigationStepResult to = engine.Spatial.EvaluateNavigationStep(new NavigationStepRequest(
            Session, toLocal(a), toLocal(b), QueryStepMetres, AnchorConnectMaxVisited, gridId));
        if (to.Outcome != NavigationPathOutcome.Reached) return false;
        NavigationStepResult back = engine.Spatial.EvaluateNavigationStep(new NavigationStepRequest(
            Session, toLocal(b), toLocal(a), QueryStepMetres, AnchorConnectMaxVisited, gridId));
        if (back.Outcome != NavigationPathOutcome.Reached) return false;

        ReadOnlySpan<PlanarNavCell> toSpan = to.Path.Span;
        for (int i = 0; i < toSpan.Length; i++) pathCells.Add(toSpan[i]);
        ReadOnlySpan<PlanarNavCell> backSpan = back.Path.Span;
        for (int i = 0; i < backSpan.Length; i++) pathCells.Add(backSpan[i]);
        return true;
    }

    private CachedSupport[] GetColumnSupports(long cx, long cz)
    {
        if (columnSupportCache.TryGetValue((cx, cz), out CachedSupport[]? cached))
            return cached;

        ColumnExplains++;
        CollisionNavigationColumnResult column = engine.Spatial.ExplainCollisionNavigationColumn(
            new CollisionNavigationColumnRequest(Session, cx, cz, gridId));
        ReadOnlySpan<CollisionNavigationSample> samples = column.Samples.Span;
        if (samples.Length == 0)
        {
            columnSupportCache[(cx, cz)] = [];
            return [];
        }

        List<CachedSupport>? found = null;
        for (int i = 0; i < samples.Length; i++)
        {
            CollisionNavigationSample sample = samples[i];
            if (sample.Outcome != CollisionNavigationSampleOutcome.Support) continue;
            bool duplicate = false;
            if (found is not null)
            {
                for (int j = 0; j < found.Count; j++)
                {
                    if (found[j].Cell.Equals(sample.Cell))
                    {
                        duplicate = true;
                        break;
                    }
                }
            }

            if (duplicate) continue;
            Vector3 candidateLocal = new((float)((cx + 0.5) * CellSizeMetres), (float)sample.StandingY, (float)((cz + 0.5) * CellSizeMetres));
            Vector3 world = toWorld(candidateLocal);
            Vector3 grounded = new(world.X, (float)groundAt(world.X, world.Z), world.Z);
            (found ??= []).Add(new CachedSupport(sample.Cell, sample.StandingY, grounded));
        }

        CachedSupport[] result = found is null ? [] : [.. found];
        columnSupportCache[(cx, cz)] = result;
        return result;
    }

    private void CollectSupportsOnRing(
        long centerX,
        long centerZ,
        Vector3 queryLocal,
        int ring,
        List<(double Distance, CachedSupport Support)> target)
    {
        int unlimited = int.MaxValue;
        TryCollectSupportsOnRing(centerX, centerZ, queryLocal, ring, target, ref unlimited);
    }

    private bool TryCollectSupportsOnRing(
        long centerX,
        long centerZ,
        Vector3 queryLocal,
        int ring,
        List<(double Distance, CachedSupport Support)> target,
        ref int workBudget)
    {
        bool VisitColumn(long cx, long cz, ref int budget)
        {
            if (!columnSupportCache.ContainsKey((cx, cz)))
            {
                if (budget <= 0) return false;
                if (budget != int.MaxValue) budget -= ExplainColumnWorkCost;
            }

            CachedSupport[] supports = GetColumnSupports(cx, cz);
            for (int i = 0; i < supports.Length; i++)
            {
                CachedSupport support = supports[i];
                if (appliedWaterClosed.Contains(support.Cell)) continue;
                if (Math.Abs(support.StandingY - queryLocal.Y) > AnchorLevelSlackMetres) continue;
                Vector3 candidateLocal = new((float)((cx + 0.5) * CellSizeMetres), (float)support.StandingY, (float)((cz + 0.5) * CellSizeMetres));
                double dist = Vector3.Distance(candidateLocal, queryLocal);
                target.Add((dist, support));
            }

            return true;
        }

        if (ring == 0)
            return VisitColumn(centerX, centerZ, ref workBudget);

        for (long dx = -ring; dx <= ring; dx++)
        {
            if (!VisitColumn(centerX + dx, centerZ - ring, ref workBudget)) return false;
            if (!VisitColumn(centerX + dx, centerZ + ring, ref workBudget)) return false;
        }

        for (long dz = -ring + 1; dz <= ring - 1; dz++)
        {
            if (!VisitColumn(centerX - ring, centerZ + dz, ref workBudget)) return false;
            if (!VisitColumn(centerX + ring, centerZ + dz, ref workBudget)) return false;
        }

        return true;
    }

    /// <summary>
    /// Measures unobstructed horizontal clearance (m) along <paramref name="yawRadians"/> from <paramref name="standWorldPos"/>
    /// against the Engine collision session at chest and eye height (#12804).
    /// </summary>
    internal float RayClearance(Vector3 standWorldPos, float yawRadians, float maxDistance = FacingProbeMaxDistanceMetres)
    {
        if (!gridInstalled) return maxDistance;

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

        if (best <= FacingSkipUpperRayThresholdMetres)
            return best;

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
        if (!Published || !CoversWorld(standWorldPos)) return true;
        float center = RayClearance(standWorldPos, yawRadians);
        if (center < FacingMinFrontClearanceMetres) return false;
        float right = RayClearance(standWorldPos, yawRadians + FacingCornerFanRadians);
        if (right < FacingMinCornerClearanceMetres) return false;
        float left = RayClearance(standWorldPos, yawRadians - FacingCornerFanRadians);
        return left >= FacingMinCornerClearanceMetres;
    }

    /// <summary>
    /// Keeps <paramref name="preferredYawRadians"/> when it faces open space; if a wall or corner lies close in front,
    /// deterministically turns to the most open side (#12804). Cached per solid publication (#12696).
    /// </summary>
    internal float ResolveOpenFacing(Vector3 standWorldPos, float preferredYawRadians)
    {
        int unlimited = int.MaxValue;
        TryResolveOpenFacing(standWorldPos, preferredYawRadians, ref unlimited, out float yaw);
        return yaw;
    }

    /// <summary>Returns a cached open-facing yaw for <paramref name="standWorldPos"/> without casting rays (#12696).</summary>
    internal bool TryGetCachedOpenFacing(Vector3 standWorldPos, float preferredYawRadians, out float openYaw)
    {
        float preferred = NormalizeYaw(preferredYawRadians);
        if (!Published || !CoversWorld(standWorldPos))
        {
            openYaw = preferred;
            return true;
        }

        return openFacingCache.TryGetValue(FacingCacheKey(standWorldPos, preferred), out openYaw);
    }

    /// <summary>Budgeted variant of <see cref="ResolveOpenFacing"/> (#12696): cache hits cost 0, misses deduct <see cref="FacingCheckWorkCost"/>.</summary>
    internal bool TryResolveOpenFacing(Vector3 standWorldPos, float preferredYawRadians, ref int workBudget, out float openYaw)
    {
        float preferred = NormalizeYaw(preferredYawRadians);
        if (!Published || !CoversWorld(standWorldPos))
        {
            openYaw = preferred;
            return true;
        }

        (long Qx, long Qz, int YawBucket) key = FacingCacheKey(standWorldPos, preferred);
        if (openFacingCache.TryGetValue(key, out openYaw))
            return true;

        if (workBudget <= 0)
        {
            openYaw = preferred;
            return false;
        }

        if (workBudget != int.MaxValue)
            workBudget -= FacingCheckWorkCost;

        Span<float> clears = stackalloc float[FacingCandidateSteps];
        clears[0] = RayClearance(standWorldPos, preferred);
        clears[1] = RayClearance(standWorldPos, preferred + FacingCornerFanRadians);
        clears[FacingCandidateSteps - 1] = RayClearance(standWorldPos, preferred - FacingCornerFanRadians);

        if (clears[0] >= FacingMinFrontClearanceMetres
            && MathF.Min(clears[1], clears[FacingCandidateSteps - 1]) >= FacingMinCornerClearanceMetres)
        {
            openYaw = preferred;
            openFacingCache[key] = openYaw;
            return true;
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

        openYaw = NormalizeYaw(preferred + (bestIndex * FacingCornerFanRadians));
        openFacingCache[key] = openYaw;
        return true;
    }

    private (long Qx, long Qz, int YawBucket) FacingCacheKey(Vector3 standWorldPos, float normalizedPreferred)
    {
        Vector3 local = toLocal(standWorldPos);
        return ((long)Math.Round(local.X * 2.0), (long)Math.Round(local.Z * 2.0), (int)Math.Round(normalizedPreferred * 100f));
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
    internal bool IsOnTheStreets(Vector3 fromWorld) => streetHub is (Vector3 hub, _)
        && FirstSupportCell(fromWorld, ringCells: 1) is CachedAnchor stands
        && engine.Spatial.EvaluateNavigationWaypoint(new NavigationStepRequest(
            Session, toLocal(stands.WorldPos), toLocal(hub), QueryStepMetres, MaximumVisitedCells, gridId)).Outcome == NavigationPathOutcome.Reached;

    /// <summary>
    /// Queries Engine navigation for a walkable path from <paramref name="fromWorld"/> to <paramref name="toWorld"/>.
    /// Ensures both endpoints sit on street-connected walkable support cells before running A*.
    /// </summary>
    internal TownNavRoute PlanRoute(Vector3 fromWorld, Vector3 toWorld)
    {
        int unlimited = int.MaxValue;
        TryPlanRoute(fromWorld, toWorld, ref unlimited, out TownNavRoute route);
        return route;
    }

    /// <summary>
    /// Budgeted variant of <see cref="PlanRoute"/> (#12696): ensures both endpoints sit on hub-connected walkable support
    /// cells within <paramref name="workBudget"/> before running A*, so failed snaps or disconnected pockets never spike a frame.
    /// Returns false if <paramref name="workBudget"/> runs out mid-snap; partial column/connectivity caches stay warm for the next update.
    /// </summary>
    internal bool TryPlanRoute(Vector3 fromWorld, Vector3 toWorld, ref int workBudget, out TownNavRoute route)
    {
        if (!Published)
        {
            route = new TownNavRoute(NavigationPathOutcome.StartNotWalkable, []);
            return true;
        }

        Vector3 start = fromWorld;
        Vector3 goal = toWorld;

        if (!TryEnsureEndpointConnected(fromWorld, ref workBudget, out Vector3 snappedStart, out bool startConnected))
        {
            route = default;
            return false;
        }

        if (!TryEnsureEndpointConnected(toWorld, ref workBudget, out Vector3 snappedGoal, out bool goalConnected))
        {
            route = default;
            return false;
        }

        start = snappedStart;
        goal = snappedGoal;

        // If either endpoint has no hub-connected cell within AnchorSearchRingCells and they are far apart (and no newer
        // terrain chunks are waiting to be republished), skip a futile 16,384-cell flood-fill (#12696).
        if ((!startConnected || !goalConnected)
            && latestResidencyRevision == publishedResidencyRevision
            && Vector2.Distance(new(start.X, start.Z), new(goal.X, goal.Z)) > DisconnectedGoalLocalRangeMetres)
        {
            Queries++;
            FailedQueries++;
            LastFailure = string.Create(CultureInfo.InvariantCulture,
                $"NoPath(cached) ({start.X:F1},{start.Y:F1},{start.Z:F1})->({goal.X:F1},{goal.Y:F1},{goal.Z:F1})");
            route = new TownNavRoute(NavigationPathOutcome.NoPath, []);
            return true;
        }

        if (workBudget <= 0)
        {
            route = default;
            return false;
        }

        if (workBudget != int.MaxValue)
            workBudget -= RoutePlanWorkCost;

        NavigationStepResult result = QueryStep(start, goal);

        // If newly streamed terrain chunks committed during the residency debounce window, republish and retry (#11707).
        // When deferredPublish is enabled, queue the deferred rebuild without blocking the main thread (#12696).
        if (result.Outcome != NavigationPathOutcome.Reached
            && latestResidencyRevision != publishedResidencyRevision
            && lastAnchors is not null
            && lastCollisionRevision is not null)
        {
            if (deferredPublish)
            {
                if (!deferredPending)
                {
                    EnsurePublished(
                        lastAnchors,
                        lastFocusWorld,
                        lastCollisionRevision,
                        force: true,
                        residencyRevision: latestResidencyRevision,
                        pendingResidencyAdmissions: latestPendingResidencyAdmissions,
                        waterRevision: requestedWaterRevision == long.MinValue ? 0 : requestedWaterRevision);
                }
            }
            else
            {
                EnsurePublished(
                    lastAnchors,
                    lastFocusWorld,
                    lastCollisionRevision,
                    force: true,
                    residencyRevision: latestResidencyRevision,
                    pendingResidencyAdmissions: latestPendingResidencyAdmissions,
                    waterRevision: requestedWaterRevision == long.MinValue ? 0 : requestedWaterRevision);
                start = NearestConnectedSupportCell(fromWorld, AnchorSearchRingCells)?.WorldPos ?? fromWorld;
                goal = NearestConnectedSupportCell(toWorld, AnchorSearchRingCells)?.WorldPos ?? toWorld;
                result = QueryStep(start, goal);
            }
        }

        if (result.Outcome != NavigationPathOutcome.Reached)
        {
            FailedQueries++;
            LastFailure = string.Create(CultureInfo.InvariantCulture,
                $"{result.Outcome} ({start.X:F1},{start.Y:F1},{start.Z:F1})->({goal.X:F1},{goal.Y:F1},{goal.Z:F1}) visited={result.Visited} hub={(streetHub is (Vector3 h, _) ? $"{h.X:F1},{h.Z:F1}" : "none")}");
            route = new TownNavRoute(result.Outcome, []);
            return true;
        }

        ReadOnlySpan<PlanarNavCell> cells = result.Path.Span;
        if (cells.Length == 0)
        {
            route = new TownNavRoute(NavigationPathOutcome.Reached, [goal]);
            return true;
        }

        // Every cell along a path between two hub-connected endpoints is itself bidirectionally connected to streetHub (#12696).
        bool warmHubCache = startConnected && goalConnected && streetHub is not null;
        Vector3[] waypoints = new Vector3[cells.Length];
        for (int i = 0; i < cells.Length; i++)
        {
            if (warmHubCache)
                hubConnectedCache[cells[i]] = true;
            Vector3 localCell = new(
                (float)((cells[i].X + 0.5) * CellSizeMetres),
                (float)(cells[i].Y * CellSizeMetres),
                (float)((cells[i].Z + 0.5) * CellSizeMetres));
            Vector3 world = this.toWorld(localCell);
            waypoints[i] = new Vector3(world.X, (float)groundAt(world.X, world.Z), world.Z);
        }

        // Preserve exact snapped goal as the final waypoint so residents settle cleanly at their anchor.
        waypoints[^1] = new Vector3(goal.X, (float)groundAt(goal.X, goal.Z), goal.Z);
        route = new TownNavRoute(NavigationPathOutcome.Reached, waypoints);
        return true;
    }

    private bool TryEnsureEndpointConnected(Vector3 worldPos, ref int workBudget, out Vector3 snappedWorldPos, out bool connectedToHub)
    {
        if (!CoversWorld(worldPos))
        {
            snappedWorldPos = worldPos;
            connectedToHub = false;
            return true;
        }

        // Fast path: already standing on a cached, non-flooded, hub-connected support cell -> preserve exact sub-cell coords at 0 cost.
        Vector3 local = toLocal(worldPos);
        long cx = (long)Math.Floor(local.X / CellSizeMetres);
        long cz = (long)Math.Floor(local.Z / CellSizeMetres);
        if (columnSupportCache.TryGetValue((cx, cz), out CachedSupport[]? supports))
        {
            for (int i = 0; i < supports.Length; i++)
            {
                CachedSupport s = supports[i];
                if (appliedWaterClosed.Contains(s.Cell)) continue;
                if (Math.Abs(s.StandingY - local.Y) > AnchorLevelSlackMetres) continue;
                if (streetHub is null || (hubConnectedCache.TryGetValue(s.Cell, out bool known) && known))
                {
                    snappedWorldPos = worldPos;
                    connectedToHub = true;
                    return true;
                }
            }
        }

        if (!TryNearestConnectedSupportCell(worldPos, AnchorSearchRingCells, ref workBudget, out CachedAnchor? found))
        {
            snappedWorldPos = worldPos;
            connectedToHub = false;
            return false;
        }

        if (found is CachedAnchor ok)
        {
            snappedWorldPos = ok.WorldPos;
            connectedToHub = true;
            return true;
        }

        snappedWorldPos = worldPos;
        connectedToHub = false;
        return true;
    }

    internal string Readout()
    {
        string summary = string.Create(CultureInfo.InvariantCulture,
            $"grid={gridId} published={Published} rev={PublishRevision} walkable={LastWalkableCells} " +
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
        if (!Published || radiusCells < 0) return TownNavOverlaySnapshot.Empty;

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
        Vector3 startLocal = toLocal(startWorld);
        Vector3 goalLocal = toLocal(goalWorld);
        NavigationStepResult result = engine.Spatial.EvaluateNavigationStep(new NavigationStepRequest(
            Session,
            startLocal,
            goalLocal,
            QueryStepMetres,
            MaximumVisitedCells,
            gridId));

        // On stepped terraces, porches, or elevated decks where groundAt differs from the real collision support
        // StandingY by more than FeetSnapMetres (#12826 / #12798), retry once with the column's exact StandingY.
        if (result.Outcome is NavigationPathOutcome.StartNotWalkable or NavigationPathOutcome.StartBlocked
            or NavigationPathOutcome.GoalNotWalkable or NavigationPathOutcome.GoalBlocked)
        {
            Vector3 adjustedStart = TrySnapLocalToSupportY(startLocal);
            Vector3 adjustedGoal = TrySnapLocalToSupportY(goalLocal);
            if (adjustedStart != startLocal || adjustedGoal != goalLocal)
            {
                result = engine.Spatial.EvaluateNavigationStep(new NavigationStepRequest(
                    Session,
                    adjustedStart,
                    adjustedGoal,
                    QueryStepMetres,
                    MaximumVisitedCells,
                    gridId));
            }
        }

        return result;
    }

    private Vector3 TrySnapLocalToSupportY(Vector3 localPos)
    {
        long cx = (long)Math.Floor(localPos.X / CellSizeMetres);
        long cz = (long)Math.Floor(localPos.Z / CellSizeMetres);
        CachedSupport[] supports = GetColumnSupports(cx, cz);
        double bestDiff = AnchorLevelSlackMetres;
        double? bestY = null;
        for (int i = 0; i < supports.Length; i++)
        {
            if (appliedWaterClosed.Contains(supports[i].Cell)) continue;
            double diff = Math.Abs(supports[i].StandingY - localPos.Y);
            if (diff <= bestDiff)
            {
                bestDiff = diff;
                bestY = supports[i].StandingY;
            }
        }

        return bestY is double y ? new Vector3(localPos.X, (float)y, localPos.Z) : localPos;
    }

    private void StartWaterScan(long waterRevision)
    {
        requestedWaterRevision = waterRevision;
        waterInitialized = true;
        waterMinX = (long)MathF.Floor(publishedMinimumLocal.X / (float)CellSizeMetres);
        waterMaxX = (long)MathF.Ceiling(publishedMaximumLocal.X / (float)CellSizeMetres);
        waterMinZ = (long)MathF.Floor(publishedMinimumLocal.Z / (float)CellSizeMetres);
        waterMaxZ = (long)MathF.Ceiling(publishedMaximumLocal.Z / (float)CellSizeMetres);
        waterScanX = waterMinX;
        waterScanZ = waterMinZ;
        pendingWaterClosed.Clear();
        waterScanActive = waterAt is not null && waterMinX < waterMaxX && waterMinZ < waterMaxZ;
    }

    private void AdvanceWaterScan(int maxColumns, int maxNewExplains)
    {
        if (!waterScanActive || waterAt is null) return;

        int scanned = 0;
        int newExplains = 0;
        while (waterScanZ < waterMaxZ && scanned < maxColumns && newExplains < maxNewExplains)
        {
            long cx = waterScanX;
            long cz = waterScanZ;
            waterScanX++;
            if (waterScanX >= waterMaxX)
            {
                waterScanX = waterMinX;
                waterScanZ++;
            }

            scanned++;
            Vector3 world = toWorld(new Vector3((float)((cx + 0.5) * CellSizeMetres), 0f, (float)((cz + 0.5) * CellSizeMetres)));
            if (waterAt((long)Math.Floor(world.X), (long)Math.Floor(world.Z)) is not (double top, double depth, bool ice))
                continue;
            if (ice || depth < WaterCloseDepthMetres)
                continue;

            float localWaterTop = toLocal(new Vector3(world.X, (float)top, world.Z)).Y;
            if (!columnSupportCache.ContainsKey((cx, cz)))
                newExplains++;
            CachedSupport[] supports = GetColumnSupports(cx, cz);
            for (int i = 0; i < supports.Length; i++)
            {
                CachedSupport sample = supports[i];
                if (sample.StandingY < localWaterTop - depth - WaterUnderBedMetres) continue;
                if (localWaterTop - sample.StandingY >= WaterCloseDepthMetres)
                    pendingWaterClosed.Add(sample.Cell);
            }
        }

        if (waterScanZ < waterMaxZ) return;

        waterScanActive = false;
        if (!pendingWaterClosed.SetEquals(appliedWaterClosed))
            ApplyWaterClosedSet(pendingWaterClosed);

        if (!waterReady)
        {
            if (incrementalWater)
                pendingHubPick = true;
            else
                waterReady = true;
        }
    }

    private void ApplyWaterClosedSet(HashSet<PlanarNavCell> nextClosed)
    {
        try
        {
            if (nextClosed.Count == 0)
            {
                engine.Spatial.ClearNavigationTraversal(new NavigationTraversalClearRequest(Session, gridId));
            }
            else
            {
                NavigationTraversalCell[] cells = new NavigationTraversalCell[nextClosed.Count];
                int idx = 0;
                foreach (PlanarNavCell cell in nextClosed)
                    cells[idx++] = new NavigationTraversalCell(cell, Allowed: false, TraversalCost: 1);
                engine.Spatial.ReplaceNavigationTraversal(new NavigationTraversalReplaceRequest(Session, cells, gridId));
            }

            List<PlanarNavCell> newlyClosed = [];
            bool anyNewlyOpened = false;
            foreach (PlanarNavCell cell in nextClosed)
            {
                if (!appliedWaterClosed.Contains(cell))
                    newlyClosed.Add(cell);
            }

            foreach (PlanarNavCell cell in appliedWaterClosed)
            {
                if (!nextClosed.Contains(cell))
                {
                    anyNewlyOpened = true;
                    break;
                }
            }

            appliedWaterClosed.Clear();
            appliedWaterClosedColumns.Clear();
            foreach (PlanarNavCell cell in nextClosed)
            {
                appliedWaterClosed.Add(cell);
                appliedWaterClosedColumns.Add((cell.X, cell.Z));
            }

            ClosedWaterCells = appliedWaterClosed.Count;
            TraversalApplies++;
            GraphRevision++;

            // Selectively invalidate hubConnectedCache near changed water cells instead of discarding the entire dry town (#12696).
            InvalidateHubCacheForWaterDelta(newlyClosed, anyNewlyOpened);

            List<string>? invalidatedAnchors = null;
            foreach (KeyValuePair<string, CachedAnchor> kv in anchorCache)
            {
                bool flooded = kv.Value.Cell is PlanarNavCell cell && appliedWaterClosed.Contains(cell);
                bool mightReopen = anyNewlyOpened && !kv.Value.ConnectedToHub;
                if (flooded || mightReopen)
                    (invalidatedAnchors ??= []).Add(kv.Key);
            }

            if (invalidatedAnchors is not null)
            {
                for (int i = 0; i < invalidatedAnchors.Count; i++)
                    anchorCache.Remove(invalidatedAnchors[i]);
            }

            if (streetHub is (_, PlanarNavCell hubCell) && appliedWaterClosed.Contains(hubCell) && lastAnchors is not null)
                streetHub = PickStreetHub(lastAnchors);
        }
        catch (EngineCallException)
        {
            ClosedWaterCells = 0;
        }
    }

    private void InvalidateHubCacheForWaterDelta(List<PlanarNavCell> newlyClosed, bool anyNewlyOpened)
    {
        if (hubConnectedCache.Count == 0) return;
        if (newlyClosed.Count == 0 && !anyNewlyOpened) return;

        long minX = long.MaxValue, maxX = long.MinValue, minZ = long.MaxValue, maxZ = long.MinValue;
        for (int i = 0; i < newlyClosed.Count; i++)
        {
            PlanarNavCell c = newlyClosed[i];
            if (c.X < minX) minX = c.X;
            if (c.X > maxX) maxX = c.X;
            if (c.Z < minZ) minZ = c.Z;
            if (c.Z > maxZ) maxZ = c.Z;
        }

        List<PlanarNavCell>? toRemove = null;
        foreach (KeyValuePair<PlanarNavCell, bool> kv in hubConnectedCache)
        {
            if (anyNewlyOpened && !kv.Value)
            {
                (toRemove ??= []).Add(kv.Key);
                continue;
            }

            if (newlyClosed.Count == 0) continue;
            PlanarNavCell key = kv.Key;
            if (appliedWaterClosed.Contains(key))
            {
                (toRemove ??= []).Add(key);
                continue;
            }

            if (key.X < minX - WaterInvalidationRadiusCells || key.X > maxX + WaterInvalidationRadiusCells
                || key.Z < minZ - WaterInvalidationRadiusCells || key.Z > maxZ + WaterInvalidationRadiusCells)
            {
                continue;
            }

            for (int i = 0; i < newlyClosed.Count; i++)
            {
                PlanarNavCell c = newlyClosed[i];
                if (Math.Abs(key.X - c.X) <= WaterInvalidationRadiusCells && Math.Abs(key.Z - c.Z) <= WaterInvalidationRadiusCells)
                {
                    (toRemove ??= []).Add(key);
                    break;
                }
            }
        }

        if (toRemove is not null)
        {
            for (int i = 0; i < toRemove.Count; i++)
                hubConnectedCache.Remove(toRemove[i]);
        }
    }

    private void ReapplyCachedWaterOverlay()
    {
        if (appliedWaterClosed.Count == 0) return;
        try
        {
            NavigationTraversalCell[] cells = new NavigationTraversalCell[appliedWaterClosed.Count];
            int idx = 0;
            foreach (PlanarNavCell cell in appliedWaterClosed)
                cells[idx++] = new NavigationTraversalCell(cell, Allowed: false, TraversalCost: 1);
            engine.Spatial.ReplaceNavigationTraversal(new NavigationTraversalReplaceRequest(Session, cells, gridId));
            ClosedWaterCells = appliedWaterClosed.Count;
            TraversalApplies++;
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
