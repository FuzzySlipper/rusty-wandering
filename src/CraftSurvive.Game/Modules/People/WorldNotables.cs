using System.Globalization;
using System.Numerics;
using CraftSurvive.Game.Modules.Sky;
using CraftSurvive.Game.Modules.Towns;
using CraftSurvive.Game.Modules.WorldGen;

namespace CraftSurvive.Game.Modules.People;

/// <summary>Analytical whereabouts of one world-scope notable at a given <see cref="WorldTime"/> (#11642).</summary>
internal enum NotableLocationKind
{
    Suppressed,
    AtSettlement,
    OnTrail,
}

/// <summary>
/// One overland itinerary leg resolved over <see cref="TrailNetwork"/> (#11642): carries the ordered world-space
/// trail waypoints between two anchored settlements, its stable route identifier, and total arc length in metres.
/// </summary>
internal sealed record TrailLeg(
    string FromKey,
    string ToKey,
    string RouteId,
    (double X, double Z)[] Waypoints,
    double LengthMetres,
    bool ResolvedOnTrailNetwork);

/// <summary>Interpolated world-space position and travel heading of an <c>OnTrail</c> traveller (#11642).</summary>
internal readonly record struct TrailPosition(
    double X,
    double Z,
    float YawRadians,
    double Progress);

/// <summary>Where a <see cref="WorldNotable"/> stands at one <see cref="WorldTime"/> (#11642).</summary>
internal readonly record struct NotableWhereabouts(
    NotableLocationKind Kind,
    string? SettlementKey,
    string? TrailLabel,
    TrailLeg? ActiveLeg = null,
    TrailPosition? TrailAt = null);

/// <summary>One resolved world-scope notable and their deterministic trail-backed itinerary (#11642).</summary>
internal sealed record ResolvedNotable(
    WorldNotable Notable,
    WorldNotableSpec Spec,
    string[] CircuitSettlementKeys,
    TrailLeg[] CircuitLegs);

/// <summary>
/// Resolves Wandering Years' world-scope notables and wandering fellow explorers lazily from
/// <c>content/game/people/notables.json</c>, the world's settlement list, and <see cref="TrailNetwork"/> (#11642),
/// evaluates their analytical day-by-day settlement or live overland trail position, projects visiting notables
/// (bound to dedicated civic/office workplaces when present) and nearby trail travellers into active simulation,
/// and resolves service keepers from a town's <see cref="TownRoster"/>.
/// </summary>
internal static class WorldNotables
{
    private const int MaxExplorerCircuitStops = 4;
    private const double MiddayFraction = 0.5;
    private const float TrailWalkStride = 1.0f;
    private const double MinimumSegmentLengthMetres = 1e-4;

    /// <summary>Resolves all world-scope notables deterministically from world seed, walked settlements, and overland <see cref="TrailNetwork"/>.</summary>
    internal static IReadOnlyList<ResolvedNotable> ResolveAll(
        ulong worldSeed,
        IReadOnlyList<Settlement> settlements,
        PeopleCatalog catalog,
        TrailNetwork? trails = null)
    {
        ArgumentNullException.ThrowIfNull(settlements);
        ArgumentNullException.ThrowIfNull(catalog);

        Settlement[] walkable = [.. settlements.Where(s => s.Walked).OrderBy(s => s.Key, StringComparer.Ordinal)];
        if (walkable.Length == 0) walkable = [.. settlements.OrderBy(s => s.Key, StringComparer.Ordinal)];
        Dictionary<string, Settlement> byKey = walkable.ToDictionary(s => s.Key, StringComparer.Ordinal);
        Settlement? capital = walkable.FirstOrDefault(s => s.Capital)
            ?? walkable.FirstOrDefault(s => s.Kind == SettlementKind.Port)
            ?? walkable.FirstOrDefault();

        TrailGraph? trailGraph = trails is null ? null : TrailGraph.Build(trails, byKey);

        List<ResolvedNotable> resolved = new(catalog.Notables.Count);
        foreach (WorldNotableSpec spec in catalog.Notables)
        {
            PersonId id = TownPopulation.NotablePersonId(spec.Id);
            ulong recipeSeed = TownPopulation.NonZeroHash($"notable-recipe|{worldSeed}|{spec.Id}");
            PersonRoleSpec role = catalog.Roles[spec.RoleId];
            CulturalShadingSpec shading = catalog.Cultures.Shadings[spec.Shading];
            TraditionPeopleModifier? tradition = catalog.Cultures.Traditions.GetValueOrDefault(spec.TraditionId);

            string? homeKey = ResolveHomeKey(worldSeed, spec, walkable, capital, trailGraph);
            string[] circuit = spec.Itinerant
                ? BuildCircuit(worldSeed, spec, walkable, capital, homeKey, trailGraph)
                : (homeKey is not null ? [homeKey] : []);
            TrailLeg[] legs = spec.Itinerant && circuit.Length > 1
                ? BuildCircuitLegs(circuit, byKey, trailGraph)
                : [];

            Wealth wealth = spec.HomeKind is SettlementKind.Port or SettlementKind.Town ? Wealth.Rich : Wealth.Comfortable;
            PersonLookSpec look = BuildNotableLook(recipeSeed, spec, role, shading, tradition, wealth, catalog.Looks);

            WorldNotable notable = new(
                spec.Id,
                id,
                spec.GivenName,
                spec.Surname,
                spec.Gender,
                spec.AgeBand,
                spec.RoleId,
                role.ScheduleId,
                spec.Shading,
                spec.TraditionId,
                spec.HomeKind,
                homeKey,
                look,
                recipeSeed);

            resolved.Add(new ResolvedNotable(notable, spec, circuit, legs));
        }

        return resolved;
    }

    /// <summary>Evaluates a notable's analytical settlement or trail whereabouts on <paramref name="day"/> (at midday), respecting <see cref="PeopleLedger"/>.</summary>
    internal static NotableWhereabouts Locate(ResolvedNotable entry, ulong worldSeed, long day, PeopleLedger? ledger) =>
        Locate(entry, worldSeed, new WorldTime(day, MiddayFraction), ledger);

    /// <summary>Evaluates a notable's analytical settlement or continuous overland trail position at <paramref name="time"/>, respecting <see cref="PeopleLedger"/>.</summary>
    internal static NotableWhereabouts Locate(ResolvedNotable entry, ulong worldSeed, WorldTime time, PeopleLedger? ledger)
    {
        ArgumentNullException.ThrowIfNull(entry);
        PersonId id = entry.Notable.Id;

        if (ledger is not null && ledger.TryGet(id, out PersonLedgerEntry? diff) && diff is not null)
        {
            if (diff.Vitals?.Kind is PersonVitalKind.Dead or PersonVitalKind.Removed)
                return new(NotableLocationKind.Suppressed, null, null);

            if (diff.Location is PersonLocationDiff loc)
            {
                return loc.Kind switch
                {
                    PersonLocationKind.OffStage => new(NotableLocationKind.Suppressed, null, null),
                    PersonLocationKind.Travelling => LocateLedgerTrail(entry, time, loc.RouteId),
                    PersonLocationKind.Relocated => new(NotableLocationKind.AtSettlement, loc.SettlementKey, null),
                    _ => LocateAnalytical(entry, worldSeed, time),
                };
            }
        }

        return LocateAnalytical(entry, worldSeed, time);
    }

    /// <summary>
    /// Projects any notables currently present at <paramref name="site"/> on <paramref name="day"/> into
    /// <see cref="PersonRecord"/>s (binding their authored civic/office workplace slots when present in the town)
    /// so <see cref="TownPeopleSim"/> and <see cref="PeoplePresence"/> walk and render them alongside ordinary townsfolk.
    /// </summary>
    internal static IReadOnlyList<PersonRecord> VisitorsAt(
        TownSite site,
        TownAnchorSet anchors,
        IReadOnlyList<ResolvedNotable> notables,
        ulong worldSeed,
        long day,
        PeopleCatalog catalog,
        PeopleLedger? ledger)
    {
        ArgumentNullException.ThrowIfNull(site);
        ArgumentNullException.ThrowIfNull(anchors);
        ArgumentNullException.ThrowIfNull(notables);
        ArgumentNullException.ThrowIfNull(catalog);

        TownAnchor fallbackHome = anchors.ByKind(TownAnchorKind.InnDoor).FirstOrDefault()
            ?? anchors.ByKind(TownAnchorKind.HomeDoor).FirstOrDefault()
            ?? anchors.FallbackArrival;

        List<PersonRecord> visiting = [];
        foreach (ResolvedNotable entry in notables)
        {
            NotableWhereabouts where = Locate(entry, worldSeed, day, ledger);
            if (where.Kind != NotableLocationKind.AtSettlement
                || !string.Equals(where.SettlementKey, site.Key, StringComparison.Ordinal))
                continue;

            WorldNotable n = entry.Notable;
            PersonRoleSpec role = catalog.Roles[n.RoleId];
            CulturalShadingSpec shading = catalog.Cultures.Shadings[n.Shading];
            TraditionPeopleModifier? tradition = catalog.Cultures.Traditions.GetValueOrDefault(n.TraditionId);
            double eveningNudge = shading.ScheduleNudges.EveningSocial + (tradition?.ScheduleNudges.EveningSocial ?? 0);
            double devotionalNudge = shading.ScheduleNudges.Devotional + (tradition?.ScheduleNudges.Devotional ?? 0);

            PersonAnchorRef homeRef = new(fallbackHome.Column, fallbackHome.Row, fallbackHome.Slot, "notable.lodging", "lodging", null, fallbackHome.Service);
            PersonAnchorRef? workRef = ResolveNotableWorkAnchor(entry.Spec, anchors);

            visiting.Add(new PersonRecord(
                n.Id,
                PersonOriginKind.Notable,
                site.Key,
                $"notable:{n.NotableId}",
                n.GivenName,
                n.Surname,
                $"notable:{n.NotableId}",
                HouseholdKind.Boarding,
                n.Gender,
                n.AgeBand,
                n.RoleId,
                n.ScheduleId,
                n.Shading,
                n.TraditionId,
                site.Plan.Wealth,
                homeRef,
                workRef,
                role.TraitTags,
                eveningNudge,
                devotionalNudge,
                n.Look,
                n.RecipeSeed));
        }

        return visiting;
    }

    /// <summary>
    /// Projects any <c>OnTrail</c> travellers whose interpolated overland position along their active <see cref="TrailLeg"/>
    /// lies within <paramref name="reachMetres"/> of <paramref name="playerWorldPos"/> into live walking
    /// <see cref="ActiveTownPersonSnapshot"/>s for <see cref="PeoplePresence"/> (#11642).
    /// </summary>
    internal static IReadOnlyList<ActiveTownPersonSnapshot> TrailTravellersNear(
        IReadOnlyList<ResolvedNotable> notables,
        ulong worldSeed,
        WorldTime time,
        PeopleLedger? ledger,
        Vector3 playerWorldPos,
        float reachMetres,
        Func<double, double, double> groundAt,
        PeopleCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(notables);
        ArgumentNullException.ThrowIfNull(groundAt);
        ArgumentNullException.ThrowIfNull(catalog);

        float reachSq = reachMetres * reachMetres;
        List<ActiveTownPersonSnapshot> near = [];
        foreach (ResolvedNotable entry in notables)
        {
            NotableWhereabouts where = Locate(entry, worldSeed, time, ledger);
            if (where.Kind != NotableLocationKind.OnTrail || where.ActiveLeg is null || where.TrailAt is not TrailPosition pos)
                continue;

            float dx = (float)pos.X - playerWorldPos.X;
            float dz = (float)pos.Z - playerWorldPos.Z;
            if ((dx * dx) + (dz * dz) > reachSq)
                continue;

            double y = groundAt(pos.X, pos.Z);
            WorldNotable n = entry.Notable;
            PersonRoleSpec role = catalog.Roles[n.RoleId];
            PersonAnchorRef trailRef = new(0, 0, "trail", where.ActiveLeg.RouteId, "trail", null, null);
            PersonRecord record = new(
                n.Id,
                PersonOriginKind.Notable,
                where.ActiveLeg.FromKey,
                $"notable:{n.NotableId}",
                n.GivenName,
                n.Surname,
                $"notable:{n.NotableId}",
                HouseholdKind.Boarding,
                n.Gender,
                n.AgeBand,
                n.RoleId,
                n.ScheduleId,
                n.Shading,
                n.TraditionId,
                Wealth.Comfortable,
                trailRef,
                null,
                role.TraitTags,
                0,
                0,
                n.Look,
                n.RecipeSeed);

            TownAnchor trailAnchor = new(
                where.ActiveLeg.RouteId,
                TownAnchorKind.StreetStroll,
                (pos.X, y, pos.Z),
                pos.YawRadians,
                0,
                0,
                "trail",
                null,
                Covered: false);

            near.Add(new ActiveTownPersonSnapshot(
                record,
                TownPersonState.Walking,
                new Vector3((float)pos.X, (float)y, (float)pos.Z),
                pos.YawRadians,
                TrailWalkStride,
                "stroll",
                where.ActiveLeg.RouteId,
                trailAnchor,
                trailAnchor));
        }

        return near;
    }

    /// <summary>
    /// Resolves the deterministic <see cref="PersonRecord"/> keeping a named town service (<c>"inn"</c>,
    /// <c>"provisioner"</c>, etc.) so <see cref="TownModule"/> and <see cref="TownServices"/> bridge cleanly onto
    /// <c>Modules/People/</c> residents rather than legacy placeholder names (#11642).
    /// </summary>
    internal static PersonRecord? ResolveServiceKeeper(TownRoster roster, string service)
    {
        ArgumentNullException.ThrowIfNull(roster);
        if (string.IsNullOrWhiteSpace(service) || roster.People.Count == 0) return null;

        // 1. Exact match on a resident whose Work container matches service.<service> (e.g. service.inn, service.provisioner).
        string expectedContainer = "service." + service;
        PersonRecord? byWork = roster.People.FirstOrDefault(p =>
            p.Work is not null && string.Equals(p.Work.ContainerKey, expectedContainer, StringComparison.OrdinalIgnoreCase));
        if (byWork is not null) return byWork;

        // 2. Role affinity match for standard services.
        string[] preferredRoles = service switch
        {
            "inn" => ["innkeeper", "tavern-hand", "keeper"],
            "provisioner" => ["provisioner", "trader", "keeper", "merchant"],
            _ => [service, "keeper", "trader", "provisioner"],
        };
        foreach (string role in preferredRoles)
        {
            PersonRecord? byRole = roster.People.FirstOrDefault(p => string.Equals(p.RoleId, role, StringComparison.OrdinalIgnoreCase));
            if (byRole is not null) return byRole;
        }

        // 3. Deterministic fallback to the first resident in the settlement.
        return roster.People[0];
    }

    /// <summary>Interpolates world (X, Z) and travel heading along <paramref name="leg"/> at normalized progress <c>[0, 1]</c>.</summary>
    internal static TrailPosition SampleLeg(TrailLeg leg, double progress)
    {
        ArgumentNullException.ThrowIfNull(leg);
        double clamped = Math.Clamp(progress, 0.0, 1.0);
        (double X, double Z)[] pts = leg.Waypoints;
        if (pts.Length == 0) return new(0, 0, 0f, clamped);
        if (pts.Length == 1 || leg.LengthMetres <= MinimumSegmentLengthMetres)
            return new(pts[0].X, pts[0].Z, 0f, clamped);

        double target = clamped * leg.LengthMetres;
        double covered = 0;
        for (int i = 0; i + 1 < pts.Length; i++)
        {
            double dx = pts[i + 1].X - pts[i].X;
            double dz = pts[i + 1].Z - pts[i].Z;
            double seg = Math.Sqrt((dx * dx) + (dz * dz));
            if (seg <= MinimumSegmentLengthMetres) continue;
            if (covered + seg >= target || i + 2 == pts.Length)
            {
                double t = Math.Clamp((target - covered) / seg, 0.0, 1.0);
                double x = pts[i].X + (dx * t);
                double z = pts[i].Z + (dz * t);
                float yaw = MathF.Atan2((float)dx, (float)dz);
                return new(x, z, yaw, clamped);
            }

            covered += seg;
        }

        (double lx, double lz) = pts[^1];
        return new(lx, lz, 0f, clamped);
    }

    private static PersonAnchorRef? ResolveNotableWorkAnchor(WorldNotableSpec spec, TownAnchorSet anchors)
    {
        if (string.IsNullOrWhiteSpace(spec.WorkSlot))
            return null;

        TownAnchor? match = anchors.FindWorkSlot(spec.WorkSlot);
        if (match is null)
            return null;

        return new PersonAnchorRef(
            match.Column,
            match.Row,
            match.Slot,
            $"office.{match.Slot}",
            "office",
            KitPiece: null,
            Service: match.Service,
            PostId: spec.WorkPost);
    }

    private static NotableWhereabouts LocateLedgerTrail(ResolvedNotable entry, WorldTime time, string? routeId)
    {
        TrailLeg? leg = !string.IsNullOrWhiteSpace(routeId)
            ? entry.CircuitLegs.FirstOrDefault(l => string.Equals(l.RouteId, routeId, StringComparison.Ordinal))
            : null;
        leg ??= entry.CircuitLegs.FirstOrDefault();
        TrailPosition? pos = leg is null ? null : SampleLeg(leg, time.DayFraction);
        string label = leg?.RouteId ?? routeId ?? "trail";
        return new(NotableLocationKind.OnTrail, null, label, leg, pos);
    }

    private static NotableWhereabouts LocateAnalytical(ResolvedNotable entry, ulong worldSeed, WorldTime time)
    {
        if (entry.CircuitSettlementKeys.Length == 0)
            return new(NotableLocationKind.Suppressed, null, null);

        if (!entry.Spec.Itinerant || entry.CircuitSettlementKeys.Length == 1 || entry.CircuitLegs.Length == 0)
            return new(NotableLocationKind.AtSettlement, entry.CircuitSettlementKeys[0], null);

        int stay = Math.Max(1, entry.Spec.StayDays);
        int transit = Math.Max(1, entry.Spec.TransitDays);
        int legDays = stay + transit;
        int totalCycleDays = legDays * entry.CircuitSettlementKeys.Length;
        int phaseOffset = (int)(TownPopulation.Hash($"notable-phase|{worldSeed}|{entry.Spec.Id}") % (ulong)totalCycleDays);
        int cycleDay = (int)(((time.Day + phaseOffset) % totalCycleDays + totalCycleDays) % totalCycleDays);
        int legIndex = cycleDay / legDays;
        int dayInLeg = cycleDay % legDays;
        string fromKey = entry.CircuitSettlementKeys[legIndex];

        if (dayInLeg < stay)
            return new(NotableLocationKind.AtSettlement, fromKey, null);

        TrailLeg leg = entry.CircuitLegs[legIndex % entry.CircuitLegs.Length];
        double progress = Math.Clamp((dayInLeg - stay + time.DayFraction) / transit, 0.0, 1.0);
        TrailPosition pos = SampleLeg(leg, progress);
        return new(NotableLocationKind.OnTrail, null, leg.RouteId, leg, pos);
    }

    private static string? ResolveHomeKey(
        ulong worldSeed,
        WorldNotableSpec spec,
        Settlement[] walkable,
        Settlement? capital,
        TrailGraph? trailGraph)
    {
        if (walkable.Length == 0) return null;
        if (spec.PreferCapital && capital is not null) return capital.Key;

        // For itinerant travellers when a TrailNetwork exists, prefer trail-anchored settlements of their HomeKind.
        Settlement[] pool = spec.Itinerant && trailGraph is not null
            ? [.. walkable.Where(s => trailGraph.HasAnchor(s.Key))]
            : walkable;
        if (pool.Length == 0) pool = walkable;

        Settlement[] matching = [.. pool.Where(s => s.Kind == spec.HomeKind)];
        if (matching.Length > 0)
        {
            ulong h = TownPopulation.Hash($"notable-home|{worldSeed}|{spec.Id}");
            return matching[(int)(h % (ulong)matching.Length)].Key;
        }

        return capital is not null && pool.Any(s => s.Key == capital.Key)
            ? capital.Key
            : pool[0].Key;
    }

    private static string[] BuildCircuit(
        ulong worldSeed,
        WorldNotableSpec spec,
        Settlement[] walkable,
        Settlement? capital,
        string? homeKey,
        TrailGraph? trailGraph)
    {
        List<string> stops = [];
        if (homeKey is not null) stops.Add(homeKey);

        if (trailGraph is not null && homeKey is not null && trailGraph.HasAnchor(homeKey))
        {
            // Restrict circuit stops strictly to settlements connected to homeKey via TrailNetwork edges.
            HashSet<string> reachable = trailGraph.ReachableSettlements(homeKey);
            if (capital is not null && reachable.Contains(capital.Key) && !stops.Contains(capital.Key, StringComparer.Ordinal))
                stops.Add(capital.Key);

            // Walk direct trail neighbours first, then further trail-connected settlements in deterministic hash order.
            string current = stops[^1];
            while (stops.Count < MaxExplorerCircuitStops)
            {
                string? next = trailGraph.DirectNeighbours(current)
                    .Where(k => !stops.Contains(k, StringComparer.Ordinal))
                    .OrderBy(k => TownPopulation.Hash($"notable-stop|{worldSeed}|{spec.Id}|{k}"))
                    .FirstOrDefault();
                next ??= reachable
                    .Where(k => !stops.Contains(k, StringComparer.Ordinal))
                    .OrderBy(k => TownPopulation.Hash($"notable-stop|{worldSeed}|{spec.Id}|{k}"))
                    .FirstOrDefault();
                if (next is null) break;
                stops.Add(next);
                current = next;
            }

            return [.. stops];
        }

        if (capital is not null && !stops.Contains(capital.Key, StringComparer.Ordinal))
            stops.Add(capital.Key);

        Settlement[] ranked = [.. walkable
            .Where(s => !stops.Contains(s.Key, StringComparer.Ordinal))
            .OrderBy(s => TownPopulation.Hash($"notable-stop|{worldSeed}|{spec.Id}|{s.Key}"))];

        foreach (Settlement s in ranked)
        {
            if (stops.Count >= MaxExplorerCircuitStops) break;
            stops.Add(s.Key);
        }

        return [.. stops];
    }

    private static TrailLeg[] BuildCircuitLegs(
        string[] circuit,
        Dictionary<string, Settlement> byKey,
        TrailGraph? trailGraph)
    {
        TrailLeg[] legs = new TrailLeg[circuit.Length];
        for (int i = 0; i < circuit.Length; i++)
        {
            string fromKey = circuit[i];
            string toKey = circuit[(i + 1) % circuit.Length];
            string routeId = $"trail:{fromKey}->{toKey}";

            if (trailGraph is not null && trailGraph.ResolveWaypoints(fromKey, toKey) is ((double X, double Z)[] pts, double length))
            {
                legs[i] = new TrailLeg(fromKey, toKey, routeId, pts, length, ResolvedOnTrailNetwork: true);
                continue;
            }

            // Fallback only when no TrailNetwork was supplied (e.g. isolated non-continental unit test).
            Settlement from = byKey[fromKey];
            Settlement to = byKey[toKey];
            (double X, double Z)[] direct = [(from.X, from.Z), (to.X, to.Z)];
            double dx = to.X - from.X, dz = to.Z - from.Z;
            legs[i] = new TrailLeg(fromKey, toKey, routeId, direct, Math.Sqrt((dx * dx) + (dz * dz)), ResolvedOnTrailNetwork: false);
        }

        return legs;
    }

    /// <summary>Lightweight read-only index over <see cref="TrailNetwork"/> for deterministic settlement-to-settlement leg resolution.</summary>
    private sealed class TrailGraph
    {
        private readonly TrailNetwork trails;
        private readonly Dictionary<int, List<int>> adjacency;
        private readonly Dictionary<string, int> anchors;
        private readonly Dictionary<string, HashSet<string>> directNeighbours;
        private readonly Dictionary<(string From, string To), int[]> directRoutes;

        private TrailGraph(
            TrailNetwork trails,
            Dictionary<int, List<int>> adjacency,
            Dictionary<string, int> anchors,
            Dictionary<string, HashSet<string>> directNeighbours,
            Dictionary<(string From, string To), int[]> directRoutes)
        {
            this.trails = trails;
            this.adjacency = adjacency;
            this.anchors = anchors;
            this.directNeighbours = directNeighbours;
            this.directRoutes = directRoutes;
        }

        internal static TrailGraph Build(TrailNetwork trails, Dictionary<string, Settlement> walkable)
        {
            Dictionary<int, List<int>> adjacency = [];
            foreach ((int a, int b, int _) in trails.Edges)
            {
                (adjacency.TryGetValue(a, out List<int>? la) ? la : adjacency[a] = []).Add(b);
                (adjacency.TryGetValue(b, out List<int>? lb) ? lb : adjacency[b] = []).Add(a);
            }

            foreach (List<int> list in adjacency.Values)
                list.Sort();

            Dictionary<string, int> anchors = new(StringComparer.Ordinal);
            foreach ((string key, int node) in trails.Anchors)
            {
                if (walkable.ContainsKey(key))
                    anchors[key] = node;
            }

            Dictionary<string, HashSet<string>> directNeighbours = new(StringComparer.Ordinal);
            Dictionary<(string From, string To), int[]> directRoutes = [];
            foreach (TrailRoute route in trails.Routes)
            {
                if (!anchors.ContainsKey(route.From) || !anchors.ContainsKey(route.To) || route.Nodes.Length < 2)
                    continue;
                (directNeighbours.TryGetValue(route.From, out HashSet<string>? nf) ? nf : directNeighbours[route.From] = new(StringComparer.Ordinal)).Add(route.To);
                (directNeighbours.TryGetValue(route.To, out HashSet<string>? nt) ? nt : directNeighbours[route.To] = new(StringComparer.Ordinal)).Add(route.From);
                directRoutes.TryAdd((route.From, route.To), route.Nodes);
                int[] reversed = [.. route.Nodes];
                Array.Reverse(reversed);
                directRoutes.TryAdd((route.To, route.From), reversed);
            }

            return new TrailGraph(trails, adjacency, anchors, directNeighbours, directRoutes);
        }

        internal bool HasAnchor(string settlementKey) => anchors.ContainsKey(settlementKey);

        internal IEnumerable<string> DirectNeighbours(string settlementKey) =>
            directNeighbours.TryGetValue(settlementKey, out HashSet<string>? set) ? set : [];

        internal HashSet<string> ReachableSettlements(string fromKey)
        {
            HashSet<string> result = new(StringComparer.Ordinal);
            if (!anchors.TryGetValue(fromKey, out int startNode)) return result;
            HashSet<int> joined = trails.Joined(startNode);
            foreach ((string key, int node) in anchors)
            {
                if (joined.Contains(node))
                    result.Add(key);
            }

            return result;
        }

        internal ((double X, double Z)[] Waypoints, double LengthMetres)? ResolveWaypoints(string fromKey, string toKey)
        {
            if (directRoutes.TryGetValue((fromKey, toKey), out int[]? directNodes))
                return ToWaypoints(directNodes);

            if (!anchors.TryGetValue(fromKey, out int start) || !anchors.TryGetValue(toKey, out int goal))
                return null;

            if (start == goal)
            {
                (double x, double z) = (trails.Grid.X(start), trails.Grid.Z(start));
                return ([(x, z)], 0);
            }

            // Shortest-distance path restricted exclusively to existing TrailNetwork edges.
            PriorityQueue<int, double> open = new();
            Dictionary<int, double> dist = new() { [start] = 0 };
            Dictionary<int, int> prev = [];
            open.Enqueue(start, 0);

            while (open.TryDequeue(out int current, out double d))
            {
                if (current == goal) break;
                if (d > dist.GetValueOrDefault(current, double.PositiveInfinity)) continue;
                if (!adjacency.TryGetValue(current, out List<int>? nextList)) continue;

                double cx = trails.Grid.X(current), cz = trails.Grid.Z(current);
                foreach (int next in nextList)
                {
                    double dx = trails.Grid.X(next) - cx;
                    double dz = trails.Grid.Z(next) - cz;
                    double nd = d + Math.Sqrt((dx * dx) + (dz * dz));
                    if (nd < dist.GetValueOrDefault(next, double.PositiveInfinity))
                    {
                        dist[next] = nd;
                        prev[next] = current;
                        open.Enqueue(next, nd);
                    }
                }
            }

            if (!prev.ContainsKey(goal)) return null;
            List<int> path = [];
            for (int at = goal; ; at = prev[at])
            {
                path.Add(at);
                if (at == start) break;
            }

            path.Reverse();
            return ToWaypoints([.. path]);
        }

        private ((double X, double Z)[] Waypoints, double LengthMetres) ToWaypoints(int[] nodes)
        {
            (double X, double Z)[] pts = trails.Walked.ResolvePolyline(nodes);
            double total = 0;
            for (int i = 1; i < pts.Length; i++)
            {
                double dx = pts[i].X - pts[i - 1].X;
                double dz = pts[i].Z - pts[i - 1].Z;
                total += Math.Sqrt((dx * dx) + (dz * dz));
            }

            return (pts, total);
        }
    }

    private static PersonLookSpec BuildNotableLook(
        ulong seed,
        WorldNotableSpec spec,
        PersonRoleSpec role,
        CulturalShadingSpec shading,
        TraditionPeopleModifier? tradition,
        Wealth wealth,
        PeopleLooksConfig looks)
    {
        HashSet<string> tags = new(role.WardrobeTags, StringComparer.OrdinalIgnoreCase);
        foreach (string t in shading.WardrobeTags) tags.Add(t);
        if (tradition is not null)
            foreach (string t in tradition.WardrobeTags) tags.Add(t);

        LookProfileSpec[] genderMatches = [.. looks.Profiles.Values.Where(p => p.Genders.Contains(spec.Gender))];
        LookProfileSpec[] roleMatches = role.LookProfiles is { Length: > 0 } allowed
            ? [.. genderMatches.Where(p => allowed.Contains(p.Id, StringComparer.Ordinal))]
            : [];
        LookProfileSpec[] pool = roleMatches.Length > 0 ? roleMatches : genderMatches;

        LookProfileSpec profile = spec.LookProfile is not null
            && looks.Profiles.TryGetValue(spec.LookProfile, out LookProfileSpec? pinned)
            ? pinned
            : pool
                .OrderByDescending(p => p.MatchTags.Count(t => tags.Contains(t)) + (p.Wealths.Contains(wealth) ? 1 : 0))
                .ThenBy(p => p.Id, StringComparer.Ordinal)
                .First();
        string? ensembleId = spec.Ensemble
            ?? (profile.PreferredEnsembles.Length > 0
                ? profile.PreferredEnsembles[(int)(TownPopulation.Hash($"notable-ens|{seed}") % (ulong)profile.PreferredEnsembles.Length)]
                : null);

        string[] palettePool = [.. (tradition?.PaletteBias ?? []).Concat(shading.PaletteBias).Distinct(StringComparer.Ordinal)];
        if (palettePool.Length == 0) palettePool = [.. looks.Palettes.Keys.Order(StringComparer.Ordinal)];
        string paletteId = palettePool[(int)(TownPopulation.Hash($"notable-pal|{seed}") % (ulong)palettePool.Length)];
        string accentColour = looks.Palettes[paletteId];

        double height = profile.HeightRange.Sample(TownPopulation.Unit($"notable-h|{seed}"));
        double age = looks.AgeRanges[spec.AgeBand].Sample(TownPopulation.Unit($"notable-a|{seed}"));
        double muscle = profile.MuscleRange.Sample(TownPopulation.Unit($"notable-m|{seed}"));
        double fat = profile.FatRange.Sample(TownPopulation.Unit($"notable-f|{seed}"));

        string skin = shading.SkinTones[(int)(TownPopulation.Hash($"notable-skin|{seed}") % (ulong)shading.SkinTones.Length)];
        string hair = PickWeighted(shading.HairColours, TownPopulation.Unit($"notable-hair|{seed}"));
        string eyes = PickWeighted(shading.EyeColours, TownPopulation.Unit($"notable-eye|{seed}"));

        return new PersonLookSpec(
            profile.Id,
            profile.ArchetypeId,
            looks.SkinMode,
            looks.IrisPx,
            Math.Round(height, 3),
            Math.Round(age, 3),
            Math.Round(muscle, 3),
            Math.Round(fat, 3),
            skin,
            hair,
            eyes,
            paletteId,
            accentColour,
            profile.GarmentSlots,
            [.. tags.Order(StringComparer.Ordinal)],
            ensembleId);
    }

    private static string PickWeighted(IReadOnlyDictionary<string, double> weights, double unit)
    {
        double total = weights.Values.Sum();
        double target = Math.Clamp(unit, 0, 0.999999) * total;
        double acc = 0;
        string last = "";
        foreach ((string key, double w) in weights.OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            last = key;
            acc += w;
            if (target <= acc) return key;
        }

        return last;
    }
}
