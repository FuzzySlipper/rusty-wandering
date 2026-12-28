using System.Globalization;
using System.Numerics;
using CraftSurvive.Game.Modules.WorldGen;
using Rusty.Engine;
using RustyWorlds.Developing;
using RustyWorlds.Land;

namespace CraftSurvive.Game.Modules.People;

/// <summary>
/// Domain-owned debug overlays for Wandering Years' human NPC stack (#11668, #13098), implemented on
/// <see cref="RustyWorlds.Developing.Overlays"/> (<see cref="IOverlay"/>):
/// <list type="bullet">
/// <item><c>people.actors</c> — resident state beacons, facing arrows, activity labels, live Engine nav polylines, and per-doorway indoor occupant counts.</item>
/// <item><c>people.anchors</c> — semantic town anchors distinguishing covered vs uncovered spots.</item>
/// <item><c>people.nav</c> — active town <see cref="TownPeopleNavigation"/> (<c>GridId = 2000</c>) walkable support &amp; blocked cells cached around observer focus.</item>
/// <item><c>people.trails</c> — <see cref="TrailPaths"/> smoothed overland paths and live <c>OnTrail</c> travellers near focus.</item>
/// </list>
/// </summary>
internal static class PeopleDebugOverlays
{
    internal const string GroupName = "People";
    internal const string ActorsLayerName = "people.actors";
    internal const string AnchorsLayerName = "people.anchors";
    internal const string NavLayerName = "people.nav";
    internal const string TrailsLayerName = "people.trails";

    private static readonly OverlayPlace WorldPlace = new(OverlaySpace.World, 0, 0);

    private static readonly Color AnchoredColor = new(0.28f, 0.92f, 0.45f, 1f);
    private static readonly Color WalkingColor = new(0.25f, 0.85f, 1.00f, 1f);
    private static readonly Color ShelterColor = new(1.00f, 0.65f, 0.20f, 1f);
    private static readonly Color DownColor = new(0.85f, 0.15f, 0.15f, 1f);
    private static readonly Color HomeIndoorsColor = new(0.45f, 0.72f, 1.00f, 1f);
    private static readonly Color InnIndoorsColor = new(1.00f, 0.82f, 0.28f, 1f);
    private static readonly Color RouteColor = new(0.20f, 0.95f, 1.00f, 1f);
    private static readonly Color ShelterRouteColor = new(1.00f, 0.58f, 0.18f, 1f);
    private static readonly Color NavWalkableColor = new(0.22f, 0.85f, 0.40f, 1f);
    private static readonly Color NavBlockedColor = new(0.92f, 0.28f, 0.28f, 1f);
    private static readonly Color NavBlockedLinkColor = new(1.00f, 0.22f, 0.78f, 1f);
    private static readonly Color NavSummaryColor = new(0.95f, 0.95f, 0.95f, 1f);
    private static readonly Color TrailPathColor = new(0.94f, 0.76f, 0.36f, 1f);
    private static readonly Color TrailTravellerColor = new(1.00f, 0.38f, 0.88f, 1f);

    private const float ActorBeaconHeightMetres = 2.6f;
    private const float ActorLabelHeightMetres = 3.0f;
    private const float ActorFacingLengthMetres = 1.25f;
    private const float ActorChestHeightMetres = 1.2f;
    private const float RouteLiftMetres = 0.25f;
    private const float DoorBadgeHeightMetres = 2.5f;
    private const float AnchorLiftMetres = 0.2f;
    private const float CoveredBoxHalfWidth = 0.45f;
    private const float CoveredBoxHalfHeight = 0.55f;
    private const int NavOverlayRadiusCells = 16;
    private const int NavRecacheMoveCells = 2;
    private const float NavMarkerLiftMetres = 0.12f;
    private const float NavBlockedLinkLiftMetres = 0.28f;
    private const double TrailOverlayRadiusMetres = 600d;
    private const float TrailLiftMetres = 0.35f;

    /// <summary>Creates the four People domain overlays ready to pass to <see cref="Overlays.Are"/>.</summary>
    internal static IReadOnlyList<IOverlay> CreateLayers(
        Func<TownPeopleSim?> getSim,
        Func<TrailPaths?> getTrails,
        Func<Vector3, float, IReadOnlyList<ActiveTownPersonSnapshot>> travellersNear,
        Func<double, double, double> groundAt,
        Func<Vector3, Vector3> worldToLocal)
    {
        ArgumentNullException.ThrowIfNull(getSim);
        ArgumentNullException.ThrowIfNull(getTrails);
        ArgumentNullException.ThrowIfNull(travellersNear);
        ArgumentNullException.ThrowIfNull(groundAt);
        ArgumentNullException.ThrowIfNull(worldToLocal);

        return
        [
            new Overlay(
                ActorsLayerName,
                "Resident state beacons, facing arrows, activity labels, live Engine nav routes, and per-door indoor counts.",
                on => CollectActors(getSim(), worldToLocal, on)),
            new Overlay(
                AnchorsLayerName,
                "Town doorways, counters, workposts, markets, quays, gardens, shrines, and street stroll anchors.",
                on => CollectAnchors(getSim(), worldToLocal, on)),
            new PeopleNavOverlayLayer(getSim, worldToLocal),
            new Overlay(
                TrailsLayerName,
                "TrailPaths smoothed overland roads and live OnTrail travellers near observer focus.",
                on => CollectTrails(getTrails(), travellersNear, groundAt, worldToLocal, on)),
        ];
    }

    /// <summary>Formats the live simulation, doorway, target anchor, and playing clip readout lines for <c>craft.people.inspect</c> (#11668).</summary>
    internal static string FormatLiveInspectLines(ActivePersonDebugSnapshot? live, PersonPresenceDebugState? presence)
    {
        if (live is not ActivePersonDebugSnapshot active)
            return "live=inactive\ndoorway=none target=none clip=none";

        ActiveTownPersonSnapshot snap = active.Snapshot;
        string route = snap.State == TownPersonState.Walking
            ? string.Create(CultureInfo.InvariantCulture, $"{active.WaypointIndex}/{active.WaypointCount}{(active.EnteringIndoors ? "(entering)" : "")}")
            : "none";
        string doorway = active.OccupiedDoorAnchor is { } occ
            ? $"{occ.Id}({occ.Kind},occupied)"
            : $"{snap.DoorAnchor.Id}({snap.DoorAnchor.Kind})";
        string target = $"{snap.TargetAnchor.Id}({snap.TargetAnchor.Kind})";
        string clip = presence is { } body
            ? body.DescribeClip()
            : snap.State switch
            {
                TownPersonState.IndoorsOffStage => "off-stage(indoors)",
                _ => "none",
            };

        return string.Create(CultureInfo.InvariantCulture,
            $"live=state={snap.State} activity={snap.Activity}/{snap.Reason} schedule={snap.Person.ScheduleId} route={route}\n" +
            $"doorway={doorway} target={target} clip={clip}");
    }

    internal static void CollectActors(TownPeopleSim? sim, Func<Vector3, Vector3> worldToLocal, Drawing on)
    {
        if (sim is null || sim.ActiveSite is null) return;

        Dictionary<string, (TownAnchor Door, int Count)> indoorsByDoor = new(StringComparer.Ordinal);
        foreach (ActiveTownPersonSnapshot snap in sim.AllPeople())
        {
            if (snap.State == TownPersonState.IndoorsOffStage)
            {
                string key = snap.DoorAnchor.Id;
                indoorsByDoor[key] = indoorsByDoor.TryGetValue(key, out (TownAnchor Door, int Count) cur)
                    ? (cur.Door, cur.Count + 1)
                    : (snap.DoorAnchor, 1);
                continue;
            }

            Color color = snap.State is TownPersonState.Down or TownPersonState.Rising ? DownColor
                : snap.Activity == "shelter" ? ShelterColor
                : snap.State == TownPersonState.Walking ? WalkingColor
                : AnchoredColor;

            Vector3 feet = worldToLocal(snap.WorldPos);
            Vector3 top = feet + new Vector3(0f, ActorBeaconHeightMetres, 0f);
            Vector3 chest = feet + new Vector3(0f, ActorChestHeightMetres, 0f);
            Vector3 facing = new(MathF.Sin(snap.YawRadians) * ActorFacingLengthMetres, 0f, MathF.Cos(snap.YawRadians) * ActorFacingLengthMetres);

            on.Add(OverlayItem.Marker(WorldPlace, feet + new Vector3(0f, 0.15f, 0f), 0.30f, color, onTop: true));
            on.Add(OverlayItem.Segment(WorldPlace, feet, top, color, onTop: true));
            on.Add(OverlayItem.Segment(WorldPlace, chest, chest + facing, color, onTop: true));
            on.Add(OverlayItem.Label(
                WorldPlace,
                feet + new Vector3(0f, ActorLabelHeightMetres, 0f),
                $"{snap.Person.FullName} · {snap.Activity}",
                color,
                onTop: true));
        }

        // Active Engine navigation polylines for walking residents.
        foreach (ActiveWalkRouteSnapshot route in sim.ActiveWalkRoutes())
        {
            Color routeColor = route.Activity == "shelter" ? ShelterRouteColor : RouteColor;
            Vector3 prev = worldToLocal(route.WorldPos) + new Vector3(0f, RouteLiftMetres, 0f);
            foreach (Vector3 wp in route.RemainingWaypoints)
            {
                Vector3 next = worldToLocal(wp) + new Vector3(0f, RouteLiftMetres, 0f);
                on.Add(OverlayItem.Segment(WorldPlace, prev, next, routeColor, onTop: true));
                prev = next;
            }

            on.Add(OverlayItem.Marker(WorldPlace, prev, 0.22f, routeColor, onTop: true));
        }

        // Per-doorway IndoorsOffStage occupant count badges so overhead observation shows who is inside homes & inns.
        foreach ((TownAnchor door, int count) in indoorsByDoor.Values)
        {
            Color doorColor = door.Kind == TownAnchorKind.InnDoor ? InnIndoorsColor : HomeIndoorsColor;
            Vector3 doorPos = worldToLocal(new Vector3((float)door.WorldPos.X, (float)door.WorldPos.Y, (float)door.WorldPos.Z));
            string tag = door.Kind == TownAnchorKind.InnDoor ? "inn" : "home";
            on.Add(OverlayItem.Marker(WorldPlace, doorPos + new Vector3(0f, 0.3f, 0f), 0.35f, doorColor, onTop: true));
            on.Add(OverlayItem.Label(
                WorldPlace,
                doorPos + new Vector3(0f, DoorBadgeHeightMetres, 0f),
                string.Create(CultureInfo.InvariantCulture, $"{count} indoors ({tag})"),
                doorColor,
                onTop: true));
        }
    }

    internal static void CollectAnchors(TownPeopleSim? sim, Func<Vector3, Vector3> worldToLocal, Drawing on)
    {
        TownAnchorSet? anchors = sim?.ActiveAnchors;
        if (anchors is null) return;

        foreach (TownAnchor anchor in anchors.All)
        {
            Color color = AnchorColor(anchor.Kind);
            Vector3 local = worldToLocal(new Vector3((float)anchor.WorldPos.X, (float)anchor.WorldPos.Y, (float)anchor.WorldPos.Z));

            if (anchor.Covered)
            {
                on.Add(OverlayItem.WireBox(
                    WorldPlace,
                    local + new Vector3(0f, CoveredBoxHalfHeight, 0f),
                    new Vector3(CoveredBoxHalfWidth, CoveredBoxHalfHeight, CoveredBoxHalfWidth),
                    Quaternion.CreateFromAxisAngle(Vector3.UnitY, anchor.YawRadians),
                    color,
                    onTop: true));
            }
            else
            {
                on.Add(OverlayItem.Marker(WorldPlace, local + new Vector3(0f, AnchorLiftMetres, 0f), 0.28f, color, onTop: true));
            }

            if (anchor.Kind is TownAnchorKind.InnDoor or TownAnchorKind.Counter or TownAnchorKind.WorkPost or TownAnchorKind.Shrine)
            {
                string label = anchor.Covered ? $"{anchor.Kind} (covered)" : anchor.Kind.ToString();
                on.Add(OverlayItem.Label(WorldPlace, local + new Vector3(0f, 1.55f, 0f), label, color, onTop: true));
            }
        }
    }

    internal static void CollectTrails(
        TrailPaths? trails,
        Func<Vector3, float, IReadOnlyList<ActiveTownPersonSnapshot>> travellersNear,
        Func<double, double, double> groundAt,
        Func<Vector3, Vector3> worldToLocal,
        Drawing on)
    {
        double radiusSq = TrailOverlayRadiusMetres * TrailOverlayRadiusMetres;
        Vector3 focus = on.At;
        double fx = focus.X;
        double fz = focus.Z;

        if (trails is not null)
        {
            foreach ((int _, (double X, double Z)[] pts) in trails.Paths)
            {
                for (int i = 0; i + 1 < pts.Length; i++)
                {
                    (double ax, double az) = pts[i];
                    (double bx, double bz) = pts[i + 1];
                    double abx = bx - ax, abz = bz - az;
                    double abLenSq = (abx * abx) + (abz * abz);
                    double proj = abLenSq > 1e-9
                        ? Math.Clamp((((fx - ax) * abx) + ((fz - az) * abz)) / abLenSq, 0d, 1d)
                        : 0d;
                    double dx = ax + (abx * proj) - fx;
                    double dz = az + (abz * proj) - fz;
                    if (((dx * dx) + (dz * dz)) > radiusSq)
                        continue;

                    Vector3 a = worldToLocal(new Vector3((float)ax, (float)groundAt(ax, az) + TrailLiftMetres, (float)az));
                    Vector3 b = worldToLocal(new Vector3((float)bx, (float)groundAt(bx, bz) + TrailLiftMetres, (float)bz));
                    on.Add(OverlayItem.Segment(WorldPlace, a, b, TrailPathColor, onTop: true));
                }
            }
        }

        foreach (ActiveTownPersonSnapshot traveller in travellersNear(focus, (float)TrailOverlayRadiusMetres))
        {
            Vector3 feet = worldToLocal(traveller.WorldPos);
            Vector3 top = feet + new Vector3(0f, ActorBeaconHeightMetres + 0.6f, 0f);
            Vector3 chest = feet + new Vector3(0f, ActorChestHeightMetres, 0f);
            Vector3 heading = new(MathF.Sin(traveller.YawRadians) * 2.0f, 0f, MathF.Cos(traveller.YawRadians) * 2.0f);

            on.Add(OverlayItem.Marker(WorldPlace, feet + new Vector3(0f, 0.25f, 0f), 0.45f, TrailTravellerColor, onTop: true));
            on.Add(OverlayItem.Segment(WorldPlace, feet, top, TrailTravellerColor, onTop: true));
            on.Add(OverlayItem.Segment(WorldPlace, chest, chest + heading, TrailTravellerColor, onTop: true));
            on.Add(OverlayItem.Label(
                WorldPlace,
                top + new Vector3(0f, 0.5f, 0f),
                $"{traveller.Person.FullName} · on trail ({traveller.Reason})",
                TrailTravellerColor,
                onTop: true));
        }
    }

    private static Color AnchorColor(TownAnchorKind kind) => kind switch
    {
        TownAnchorKind.HomeDoor => HomeIndoorsColor,
        TownAnchorKind.InnDoor => InnIndoorsColor,
        TownAnchorKind.Counter => new(0.18f, 0.92f, 0.62f, 1f),
        TownAnchorKind.WorkPost => new(0.20f, 0.78f, 0.90f, 1f),
        TownAnchorKind.MarketSpot => new(0.98f, 0.88f, 0.28f, 1f),
        TownAnchorKind.Quay => new(0.28f, 0.66f, 1.00f, 1f),
        TownAnchorKind.GardenSpot => new(0.55f, 0.92f, 0.32f, 1f),
        TownAnchorKind.Shrine => new(0.84f, 0.58f, 1.00f, 1f),
        _ => new(0.75f, 0.78f, 0.82f, 1f),
    };

    /// <summary>
    /// Cached <c>people.nav</c> overlay querying <see cref="TownPeopleNavigation"/> (<c>GridId = 2000</c>)
    /// only when focus shifts by &gt;= 2 cells or the town navigation grid republishes (#11668, #13098).
    /// </summary>
    private sealed class PeopleNavOverlayLayer(Func<TownPeopleSim?> getSim, Func<Vector3, Vector3> worldToLocal) : IOverlay
    {
        private readonly List<TownNavCellSample> cachedCells = [];
        private readonly List<TownNavBlockedLink> cachedBlockedLinks = [];
        private long cachedRevision = -1;
        private long cachedCellX = long.MinValue;
        private long cachedCellZ = long.MinValue;
        private string? cachedTownKey;
        private int cachedWalkable;
        private int cachedBlocked;

        public string Name => NavLayerName;
        public string Shows => "Active town Engine navigation grid (GridId 2000) walkable support cells, blocked columns, and blocked navigation links around focus.";

        public void Off()
        {
            cachedCells.Clear();
            cachedBlockedLinks.Clear();
            cachedRevision = -1;
            cachedTownKey = null;
        }

        public void Draw(Drawing on)
        {
            TownPeopleSim? sim = getSim();
            if (sim is null || sim.ActiveSite is null || !sim.Navigation.Published)
            {
                Off();
                return;
            }

            Vector3 focus = on.At;
            long fx = (long)Math.Floor(focus.X);
            long fz = (long)Math.Floor(focus.Z);
            long rev = sim.Navigation.PublishRevision;
            string townKey = sim.ActiveSite.Key;

            bool stale = rev != cachedRevision
                || !string.Equals(townKey, cachedTownKey, StringComparison.Ordinal)
                || Math.Abs(fx - cachedCellX) >= NavRecacheMoveCells
                || Math.Abs(fz - cachedCellZ) >= NavRecacheMoveCells;

            if (stale)
            {
                cachedCells.Clear();
                cachedBlockedLinks.Clear();
                TownNavOverlaySnapshot sampled = sim.Navigation.SampleNavOverlay(focus, NavOverlayRadiusCells);
                cachedWalkable = 0;
                cachedBlocked = 0;
                foreach (TownNavCellSample cell in sampled.Cells)
                {
                    cachedCells.Add(cell);
                    if (cell.Walkable) cachedWalkable++;
                    else cachedBlocked++;
                }

                cachedBlockedLinks.AddRange(sampled.BlockedLinks);
                cachedRevision = rev;
                cachedCellX = fx;
                cachedCellZ = fz;
                cachedTownKey = townKey;
            }

            foreach (TownNavCellSample cell in cachedCells)
            {
                Vector3 local = worldToLocal(cell.WorldPos) + new Vector3(0f, NavMarkerLiftMetres, 0f);
                on.Add(OverlayItem.Marker(WorldPlace, local, cell.Walkable ? 0.14f : 0.18f, cell.Walkable ? NavWalkableColor : NavBlockedColor, onTop: !cell.Walkable));
            }

            foreach (TownNavBlockedLink link in cachedBlockedLinks)
            {
                Vector3 a = worldToLocal(link.FromWorld) + new Vector3(0f, NavBlockedLinkLiftMetres, 0f);
                Vector3 b = worldToLocal(link.ToWorld) + new Vector3(0f, NavBlockedLinkLiftMetres, 0f);
                on.Add(OverlayItem.Segment(WorldPlace, a, b, NavBlockedLinkColor, onTop: true));
            }

            Vector3 labelPos = worldToLocal(focus) + new Vector3(0f, 3.2f, 0f);
            on.Add(OverlayItem.Label(
                WorldPlace,
                labelPos,
                string.Create(CultureInfo.InvariantCulture,
                    $"people.nav grid {TownPeopleNavigation.TownPeopleGridId} · {cachedWalkable} walkable · {cachedBlocked} blocked · {cachedBlockedLinks.Count} blocked links"),
                NavSummaryColor,
                onTop: true));
        }
    }
}
