using System.Collections.Concurrent;

namespace CraftSurvive.Game.Modules.WorldGen;

/// <summary>
/// The world's natural caves, from the underground plan alone (#11220, Patch 2026-11-28: "a solid result to become the new
/// standard"): every system the plan sites, on the walked ground its boxes are buried under, on a continent and a regional world
/// alike. It answers the two questions the rest of the world asks of caves: which cave mouth (if any) an anchor cell of the
/// landmark lattice holds, so the mouths count as landmarks where cave mouths always have; and which boxes reach into a region,
/// so the chunks carve their tendrils and the walking session asks for their caves. Systems are built on demand, each once,
/// deterministic whatever is asked first, and safe to share across threads (chunk workers ask too).
/// </summary>
internal sealed class PlannedUnderground
{
    /// <summary>The plan's level every natural cave comes from (#11209 round 3, made the standard).</summary>
    internal const string Level = "fine";

    /// <summary>How far past a system's own reach its mouths' tendrils run outside its boxes, in metres.</summary>
    private const double TendrilMarginMetres = UndergroundPlan.LongestTendrilMetres;

    private readonly UndergroundPlanner planner;
    private readonly double systemReach;
    private readonly ConcurrentDictionary<string, Lazy<Placed?>> systems = new();

    /// <summary>A system and its boxes as placements, in box order.</summary>
    /// <param name="Carriers">Placements that carry passages of the system's that no box holds (a spring's grotto, #11352): never asked for.</param>
    internal sealed record Placed(UndergroundSystem System, IReadOnlyList<CavePlacement> Boxes, IReadOnlyList<CavePlacement> Carriers);

    /// <summary>A buried ancient tower (#11254) and its tiers as placements, ground floor's first.</summary>
    internal sealed record PlacedTower(TowerInterior Tower, IReadOnlyList<CavePlacement> Tiers);

    private readonly Lazy<IReadOnlyList<PlacedTower>> towers;

    /// <summary>A mouth as the landmark lattice sees it: its system, its index, and where it opens.</summary>
    internal readonly record struct Mouth(string SystemId, int Index, UndergroundMouth Opening);

    /// <param name="canyons">The continent's canyons (#11249), which cave systems meet; null where the world has none.</param>
    /// <param name="cities">The buried cities whose ruin canyons hold structures (#11286, #11287); null where the world has none.</param>
    /// <param name="water">The walked world's water (#11330), which base levels are read from; null plans from the ground alone.</param>
    /// <param name="surface">The walked ground with the karst the plan stamps on it (#11331), which a box's overburden reads; the walked ground where none is given.</param>
    internal PlannedUnderground(WorldMap map, Func<double, double, double> walkedGround, Func<MapCanyons>? canyons = null,
        Func<IReadOnlyList<BuriedCity>>? cities = null, Func<UndergroundWater>? water = null, Func<double, double, double>? surface = null)
    {
        this.surface = surface ?? walkedGround;
        planner = new UndergroundPlanner(map, UndergroundPlan.Preset(Level), walkedGround, canyons, water);
        this.water = water;
        this.map = map;
        ground = walkedGround;
        canyonsAt = canyons;
        this.cities = cities is null ? new Lazy<IReadOnlyList<BuriedCity>>(() => []) : new Lazy<IReadOnlyList<BuriedCity>>(cities, LazyThreadSafetyMode.ExecutionAndPublication);
        systemReach = UndergroundPlan.ReachMetres(planner.Coarseness) + TendrilMarginMetres;
        towers = new(() => [.. TowerInteriors.Plan(map, walkedGround)
            .Select(t => new PlacedTower(t, [.. t.Tiers.Select(tier => CavePlacement.ForTower(t, tier))]))]);
    }

    /// <summary>The world's buried ancient towers (#11254) on the walked ground, planned once, on first asking.</summary>
    internal IReadOnlyList<PlacedTower> Towers => towers.Value;

    /// <summary>
    /// A tower's underway (#11260) and the placement that carries its passage on the tower's side (a tier no one admits, keyed
    /// apart from the tower's own), planned once, on first asking, and waited for: every system within its reach is built with
    /// it (<see cref="WithUnderways"/>), so no reader ever holds a target system without its port, whatever the order things are
    /// asked in. Planning takes a few seconds, so the walking session plans every tower's in the background, one after another
    /// (<see cref="PlanUnderwaysAhead"/>), and they are ready long before the player comes near.
    /// </summary>
    internal (TowerUnderway? Way, CavePlacement? Carrier) Underway(PlacedTower tower) =>
        underways.GetOrAdd(tower.Tower.Crown.Index, _ => new Lazy<(TowerUnderway?, CavePlacement?)>(() =>
        {
            if (TowerUnderways.Plan(tower.Tower, planner, map) is not TowerUnderway way) return (null, null);
            // Its box stands far below the world, so no point is ever in it: it carries the passage and is never asked for.
            TowerTier carrierTier = tower.Tower.Tiers[0] with { Index = UnderwayCarrierTier, OriginY = UnderwayCarrierY };
            return (way, CavePlacement.ForTower(tower.Tower, carrierTier, TowerUnderways.Tendrils(way, tower.Tower.Seed ^ 0x0DE4_7A11UL)));
        })).Value;

    /// <summary>A tower's underway if it is planned already, without waiting: (false, null) until then.</summary>
    internal (bool Planned, TowerUnderway? Way) UnderwayIfPlanned(PlacedTower tower) =>
        underways.TryGetValue(tower.Tower.Crown.Index, out Lazy<(TowerUnderway?, CavePlacement?)>? known) && known.IsValueCreated
            ? (true, known.Value.Item1) : (false, null);

    /// <summary>
    /// Starts the deep drains' plan and every tower's underway planning in the background, once (the walking session, as a world
    /// starts): each takes a few seconds, and what asks for one first waits only for what is left of it.
    /// </summary>
    /// <remarks>
    /// The towers are planned one at a time, on a thread of their own (#11489). Each underway reads the ground all over its own
    /// region tiles, and the region cache keeps only <see cref="MapRegions.CacheLimit"/> tiles: every tower at once asked for
    /// far more than that, and evicted the tiles a far arrival was making ready as fast as they were built.
    /// </remarks>
    internal void PlanUnderwaysAhead()
    {
        if (Interlocked.Exchange(ref underwaysAhead, 1) != 0) return;
        // The world's deep drains (#11290): a few seconds, which every system reads, and an underway that meets no system.
        _ = Task.Run(() => planner.Drains);
        _ = Task.Factory.StartNew(() =>
        {
            foreach (PlacedTower tower in Towers)
            {
                _ = Underway(tower);
            }
        }, TaskCreationOptions.LongRunning);
    }

    private int underwaysAhead;

    /// <summary>A drain's stretch from a carved node to the next (#11290), carried by its own placement; null where it is a sump.</summary>
    private CavePlacement? DrainCarrier(DeepDrainPlan drains, int node) =>
        drainCarriers.GetOrAdd(node, n => new Lazy<CavePlacement?>(() =>
        {
            IReadOnlyList<CaveTendril> tendrils = DeepDrainPassages.Stretch(drains, n, ground, map.Configuration.Contract.GeographyNoiseSeed);
            return tendrils.Count == 0 ? null
                : CavePlacement.ForCarrier(DeepDrainPassages.KeyBase + drains.At(n)!.Value.Drain, n, drains.Grid.X(n), drains.Grid.Z(n), tendrils);
        })).Value;

    private readonly ConcurrentDictionary<int, Lazy<CavePlacement?>> drainCarriers = new();

    /// <summary>
    /// The deep drains' stretches near a point already carried for the ground about them (#11290), each by its node with its
    /// drain's flow and its passage's pieces, never building one (the update's readers).
    /// </summary>
    internal IEnumerable<(int Node, float Flow, IReadOnlyList<CaveTendril> Tendrils)> DrainStretchesNearIfBuilt(double x, double z, double radius)
    {
        if (planner.DrainsIfBuilt is not DeepDrainPlan drains) yield break;
        foreach (int node in drains.CarvedNear(x - radius, z - radius, x + radius, z + radius))
        {
            if (drainCarriers.TryGetValue(node, out Lazy<CavePlacement?>? made) && made.IsValueCreated && made.Value is CavePlacement carrier
                && drains.At(node) is DeepDrainPlan.CarvedNode at)
            {
                yield return (node, drains.Drains[at.Drain].Flow, carrier.Tendrils);
            }
        }
    }

    /// <summary>A deep drain's resurgence's grotto (#11290), carried by a placement of its own; null where it has none.</summary>
    private CavePlacement? ResurgenceCarrier(int drain, UndergroundSpring spring) =>
        resurgenceCarriers.GetOrAdd(drain, d => new Lazy<CavePlacement?>(() =>
            PlannedCaves.GrottoTendril(spring, CavePlacement.Mix(map.Configuration.Contract.GeographyNoiseSeed ^ ResurgenceSalt ^ (ulong)d)) is CaveTendril tendril
                ? CavePlacement.ForCarrier(DeepDrainPassages.KeyBase + d, ResurgenceKeyZ, spring.Grotto!.FaceX, spring.Grotto.FaceZ, [tendril])
                : null)).Value;

    private readonly ConcurrentDictionary<int, Lazy<CavePlacement?>> resurgenceCarriers = new();

    /// <summary>
    /// How many of the plan's pieces besides its systems have been asked for so far (#11390): the deep drains' resurgences,
    /// stretches and grottoes, and the towers' underways.
    /// </summary>
    internal int PiecesAsked => planner.ResurgencesAsked + drainCarriers.Count + resurgenceCarriers.Count + underways.Count;

    /// <summary>A resurgence's carrier's key beside its drain's stretches, which go by their nodes (never negative).</summary>
    private const long ResurgenceKeyZ = -1;

    private const ulong ResurgenceSalt = 0x6B1E_93D2_0A7C_45F1UL;

    /// <summary>The deep drains' resurgences near a point already made by the ground about them (#11290), each by its spring id.</summary>
    internal IEnumerable<(string Id, UndergroundSpring Spring)> ResurgencesNearIfBuilt(double x, double z, double radius) =>
        planner.ResurgencesNear(x, z, radius, ifBuilt: true).Select(r => (DeepDrainPlan.IdOf(r.Drain), r.Spring));

    /// <summary>The underway carrier's tier key: no tower has this many tiers.</summary>
    private const int UnderwayCarrierTier = 4_095;
    private const double UnderwayCarrierY = -1_000_000;

    /// <summary>How far from a tower a system or a column can be reached by its underway: its reach and the column.</summary>
    private const double UnderwayAskMetres = TowerUnderways.ReachMetres + 500;

    private readonly ConcurrentDictionary<int, Lazy<(TowerUnderway?, CavePlacement?)>> underways = new();
    private readonly WorldMap map;

    /// <summary>
    /// The walked ground at a point with the karst the plan stamps on it (#11331), given the ground before it: lowered by the
    /// deepest doline round a sinkhole or swallet within reach, and down to a collapse's floor within its shaft. A pure function of
    /// the plan, read for every column (the walked ground, the far ground), so the karst is kept by cells of the ground.
    /// </summary>
    internal double KarstGround(double x, double z, double ground)
    {
        KarstCell cell = KarstAt(x, z);
        if (cell.Dolines.Length == 0 && cell.Openings.Length == 0) return ground;
        double drop = 0;
        foreach (UndergroundDoline doline in cell.Dolines) drop = Math.Max(drop, doline.Drop(x, z));
        double karst = ground - drop;
        foreach (UndergroundOpening opening in cell.Openings)
        {
            if (opening.Inside(x, z)) karst = Math.Min(karst, opening.FloorY);
        }

        return karst;
    }

    /// <summary>Whether a column stands on a collapse's wall (#11331): within a few metres outside its shaft.</summary>
    internal bool OnOpeningWall(double x, double z)
    {
        foreach (UndergroundOpening opening in KarstAt(x, z).Openings)
        {
            double dx = x + 0.5 - opening.X, dz = z + 0.5 - opening.Z;
            double reach = (opening.Radius * (1 + UndergroundOpening.Wander)) + OpeningWallMetres;
            if ((dx * dx) + (dz * dz) <= reach * reach) return true;
        }

        return false;
    }

    /// <summary>How far outside a collapse's shaft its wall's rock reaches, metres.</summary>
    private const double OpeningWallMetres = 3;

    /// <summary>How far the dolines lower the walked ground at a point (#11331), which a river's water there is lowered by too.</summary>
    internal double DolineDrop(double x, double z)
    {
        double drop = 0;
        foreach (UndergroundDoline doline in KarstAt(x, z).Dolines) drop = Math.Max(drop, doline.Drop(x, z));
        return drop;
    }

    /// <summary>
    /// Whether a column lies on a spring's runnel (#11352): within its bed's half width of the way its water runs, from the
    /// spring to its river. Its bed is sand, as a stream's is, where no grass grows over the water's film.
    /// </summary>
    internal bool OnSpringBed(double x, double z)
    {
        double px = x + 0.5, pz = z + 0.5;
        foreach (UndergroundSpring spring in KarstAt(x, z).Springs)
        {
            // A spring with no grotto wells up in a small pool at its rising, on the same bed; a resurgence's is larger (#11290).
            double pool = SpringPoolRadius * spring.Scale, half = SpringBedHalfWidth * spring.Scale;
            if (spring.Grotto is null && ((px - spring.X) * (px - spring.X)) + ((pz - spring.Z) * (pz - spring.Z)) <= pool * pool) return true;
            // From the spring on: over its grotto the hill is untouched.
            for (int i = spring.Grotto is null ? 0 : 1; i + 1 < spring.Runnel.Count; i++)
            {
                (double ax, double az) = spring.Runnel[i];
                (double bx, double bz) = spring.Runnel[i + 1];
                double dx = bx - ax, dz = bz - az, length2 = (dx * dx) + (dz * dz);
                double t = length2 < 1e-9 ? 0 : Math.Clamp((((px - ax) * dx) + ((pz - az) * dz)) / length2, 0, 1);
                double ex = px - (ax + (dx * t)), ez = pz - (az + (dz * t));
                if ((ex * ex) + (ez * ez) <= half * half) return true;
            }
        }

        return false;
    }

    /// <summary>How far either side of a spring's runnel its bed reaches, and how far round a rise pool, metres.</summary>
    private const double SpringBedHalfWidth = 1.0, SpringPoolRadius = 1.8;

    /// <summary>The dolines, collapses and springs' runnels reaching into a cell of the ground.</summary>
    private sealed record KarstCell(UndergroundDoline[] Dolines, UndergroundOpening[] Openings, UndergroundSpring[] Springs);

    private KarstCell KarstAt(double x, double z)
    {
        long cellX = (long)Math.Floor(x / KarstCellMetres), cellZ = (long)Math.Floor(z / KarstCellMetres);
        if (!karstCells.TryGetValue((cellX, cellZ), out KarstCell cell))
        {
            cell = KarstIn(cellX, cellZ);
            karstCells.Set((cellX, cellZ), cell);
        }

        return cell;
    }

    private KarstCell KarstIn(long cellX, long cellZ)
    {
        double x0 = cellX * KarstCellMetres, z0 = cellZ * KarstCellMetres, half = KarstCellMetres * 0.5;
        bool Reaches(double x, double z, double reach) => x + reach >= x0 && x - reach <= x0 + KarstCellMetres && z + reach >= z0 && z - reach <= z0 + KarstCellMetres;
        List<UndergroundDoline> dolines = [];
        List<UndergroundOpening> openings = [];
        List<UndergroundSpring> springs = [];
        foreach (Placed placed in SystemsNear(x0 + half, z0 + half, half + Math.Max(UndergroundPlan.DolineReachMetres, UndergroundPlan.OpeningReachMetres)))
        {
            // Its rise pool's bed too, where its water runs nowhere (R11352-2).
            if (placed.System.Spring is UndergroundSpring spring
                && (spring.Runnel.Any(p => Reaches(p.X, p.Z, SpringBedHalfWidth + KarstCellMetres)) || Reaches(spring.X, spring.Z, SpringPoolRadius))) springs.Add(spring);

            foreach (UndergroundMouth mouth in placed.System.Mouths)
            {
                if (mouth.Doline is UndergroundDoline d && Reaches(d.X, d.Z, d.Radius)) dolines.Add(d);
            }

            foreach (UndergroundBox box in placed.System.Boxes)
            {
                if (box.Opening is UndergroundOpening o && Reaches(o.X, o.Z, o.Radius * (1 + UndergroundOpening.Wander))) openings.Add(o);
            }
        }

        // The deep drains' resurgences (#11290), each its drain's one spring.
        foreach ((int _, UndergroundSpring spring) in planner.ResurgencesNear(x0 + half, z0 + half, half))
        {
            if (spring.Runnel.Any(p => Reaches(p.X, p.Z, (SpringBedHalfWidth * spring.Scale) + KarstCellMetres)) || Reaches(spring.X, spring.Z, SpringPoolRadius * spring.Scale)) springs.Add(spring);
        }

        return new KarstCell([.. dolines], [.. openings], [.. springs]);
    }

    /// <summary>The cells the karst is kept by, metres, and how many are kept.</summary>
    private const double KarstCellMetres = 256;
    private const int KarstCellLimit = 16_384;
    private readonly SharedCache<(long X, long Z), KarstCell> karstCells = new(KarstCellLimit);

    /// <summary>The planner the systems come from (debug readouts and the authoring tools).</summary>
    internal UndergroundPlanner Planner => planner;

    /// <summary>A system and its placements by id, or null where the plan has none (or cut it back to nothing).</summary>
    internal Placed? System(string id) => planner.Site(id) is UndergroundSite site ? Build(site) : null;

    /// <summary>Every system whose boxes or tendrils could reach within a reach of a point.</summary>
    internal IEnumerable<Placed> SystemsNear(double x, double z, double reach)
    {
        foreach (UndergroundSite site in planner.SitesNear(x, z, reach + systemReach).OrderBy(s => s.Id, StringComparer.Ordinal))
        {
            if (Build(site) is Placed placed) yield return placed;
        }
    }

    /// <summary>
    /// The systems near a point that are built already (#11352), without building any: what the update may ask (a system takes
    /// seconds to build, and the chunk workers build those near the player soon enough).
    /// </summary>
    internal IEnumerable<UndergroundSystem> SystemsNearIfBuilt(double x, double z, double reach)
    {
        foreach (UndergroundSite site in planner.SitesNearIfBuilt(x, z, reach + systemReach))
        {
            if (systems.TryGetValue(site.Id, out Lazy<Placed?>? known) && known.IsValueCreated && known.Value is Placed placed) yield return placed.System;
        }
    }

    /// <summary>
    /// Whether everything the plan answers about the walked ground within a reach of a point is built already (#11390): every
    /// system the karst, the landmark lattice and the caves round there read, the deep drains' pieces there, the underways of
    /// the towers near it, and every ruin city's structures near it. Asking it builds nothing.
    /// </summary>
    internal bool PreparedNear(double x, double z, double reach)
    {
        double around = reach + PrepareMarginMetres + systemReach;
        if (!planner.SkeletonsBuiltNear(x, z, around)) return false;
        foreach (UndergroundSite site in planner.SitesNearIfBuilt(x, z, around))
        {
            if (!systems.TryGetValue(site.Id, out Lazy<Placed?>? known) || !known.IsValueCreated) return false;
        }

        // The deep drains (#11290): their resurgences, each carved stretch's carrier and each resurgence's grotto about the point.
        if (!planner.ResurgencesBuiltNear(x, z, around)) return false;
        if (planner.DrainsIfBuilt is DeepDrainPlan drains)
        {
            foreach (int node in drains.CarvedNear(x - around, z - around, x + around, z + around))
            {
                if (!drainCarriers.TryGetValue(node, out Lazy<CavePlacement?>? carried) || !carried.IsValueCreated) return false;
            }

            foreach ((int drain, UndergroundSpring spring) in planner.ResurgencesNear(x, z, around, ifBuilt: true))
            {
                if (spring.Grotto is not null && (!resurgenceCarriers.TryGetValue(drain, out Lazy<CavePlacement?>? grotto) || !grotto.IsValueCreated)) return false;
            }
        }

        // The underways of the towers whose reach the caves about the point ask for (#11260).
        if (!towers.IsValueCreated) return false;
        foreach (PlacedTower tower in TowersNear(x, z, reach))
        {
            if (!UnderwayIfPlanned(tower).Planned) return false;
        }

        if (canyonsAt is null) return true;
        if (!cities.IsValueCreated) return false;
        foreach (BuriedCity city in CitiesNear(x, z, reach))
        {
            if (!structures.TryGetValue(city.Id, out Lazy<IReadOnlyList<PlacedStructure>>? laid) || !laid.IsValueCreated) return false;
        }

        return true;
    }

    /// <summary>
    /// Builds, off the calling thread, what <see cref="PreparedNear"/> asks for (#11390): a far arrival's systems take minutes on
    /// one thread, so each region tile's sites are gated side by side first (what its network is made from), then the systems
    /// near the point, then the deep drains' pieces there (the world's drain plan itself is started as the world starts), the
    /// towers' underways, then the cities' structures. Every piece is built once, the same whatever asks first, so the world is
    /// as it would have been. One preparation runs per point at a time; asking again while it runs starts nothing.
    /// </summary>
    internal void PrepareNear(double x, double z, double reach)
    {
        (long, long) key = ((long)Math.Floor(x / PrepareKeyMetres), (long)Math.Floor(z / PrepareKeyMetres));
        if (!preparing.TryAdd(key, 0)) return;
        // On a thread of its own, so it never queues behind the pool's other background work (every tower's underway is
        // started as the world starts).
        _ = Task.Factory.StartNew(() =>
        {
            try
            {
                double around = reach + PrepareMarginMetres + systemReach;
                UndergroundSite[] near = [.. planner.SitesNear(x, z, around)];
                ParallelOptions options = new() { MaxDegreeOfParallelism = PrepareWorkers };
                // A region tile at a time, its sites side by side (#11489): a site is gated and built on its own tile's ground and
                // its neighbours', and the region cache keeps only a few tiles, so every tile's sites at once would evict each
                // other's ground as fast as it was built.
                foreach ((int TileX, int TileZ) tile in near.Select(s => (s.TileX, s.TileZ)).Distinct().OrderBy(t => t))
                {
                    Parallel.ForEach(planner.Skeleton(tile.TileX, tile.TileZ).Sites, options, site => planner.Gate(site));
                }

                foreach (IGrouping<(int, int), UndergroundSite> tile in near.GroupBy(s => (s.TileX, s.TileZ)).OrderBy(g => g.Key))
                {
                    Parallel.ForEach(tile, options, site => Build(site));
                }
                if (planner.Drains is DeepDrainPlan drains)
                {
                    Parallel.ForEach(drains.CarvedNear(x - around, z - around, x + around, z + around).ToArray(), options, node => _ = DrainCarrier(drains, node));
                    foreach ((int drain, UndergroundSpring spring) in planner.ResurgencesNear(x, z, around))
                    {
                        if (spring.Grotto is not null) _ = ResurgenceCarrier(drain, spring);
                    }
                }

                Parallel.ForEach(TowersNear(x, z, reach).ToArray(), options, tower => _ = Underway(tower));
                foreach (BuriedCity city in CitiesNear(x, z, reach)) _ = StructuresOf(city);
            }
            finally
            {
                preparing.TryRemove(key, out _);
            }
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
    }

    /// <summary>
    /// How far past a stretch of ground the systems it reads can stand, besides their own reach: a karst cell or a landmark
    /// cell reaches a cell's width either way from a column, and a doline or collapse its own reach past its cell.
    /// </summary>
    private const double PrepareMarginMetres = (2 * KarstCellMetres) + UndergroundPlan.OpeningReachMetres + UndergroundPlan.DolineReachMetres;

    /// <summary>Preparations are told apart by cells of this size: a second ask near a running one starts nothing.</summary>
    private const double PrepareKeyMetres = 256;

    /// <summary>How many workers one preparation builds on at once: the host's other work keeps the rest.</summary>
    private static readonly int PrepareWorkers = Math.Max(2, Environment.ProcessorCount / 4);

    private readonly ConcurrentDictionary<(long, long), byte> preparing = new();

    /// <summary>The towers whose underway the caves within a reach of a point ask for.</summary>
    private IEnumerable<PlacedTower> TowersNear(double x, double z, double reach) =>
        Towers.Where(t => Math.Abs(t.Tower.CentreX - x) <= reach + UnderwayAskMetres && Math.Abs(t.Tower.CentreZ - z) <= reach + UnderwayAskMetres);

    /// <summary>The cities whose structures could reach within a reach of a point.</summary>
    private IEnumerable<BuriedCity> CitiesNear(double x, double z, double reach)
    {
        foreach (BuriedCity city in Cities)
        {
            double r = (city.Radius * StructureCityReachShare) + StructureBoxesReachMetres + reach;
            if (Math.Abs(city.X - x) <= r && Math.Abs(city.Z - z) <= r) yield return city;
        }
    }

    /// <summary>The boxes whose box or tendril reaches into a region of columns.</summary>
    internal IReadOnlyList<CavePlacement> BoxesNear(long xMin, long xMax, long zMin, long zMax)
    {
        double half = Math.Max(xMax - xMin, zMax - zMin) * 0.5;
        List<CavePlacement> found = [];
        foreach (Placed placed in SystemsNear((xMin + xMax) * 0.5, (zMin + zMax) * 0.5, half))
        {
            foreach (CavePlacement box in placed.Boxes)
            {
                if (box.BoxTouches(xMin, xMax, zMin, zMax) || box.TendrilTouches(xMin, xMax, zMin, zMax)) found.Add(box);
            }

            // A spring's grotto (#11352), carved where its tendril reaches.
            foreach (CavePlacement carrier in placed.Carriers)
            {
                if (carrier.TendrilTouches(xMin, xMax, zMin, zMax)) found.Add(carrier);
            }
        }

        // A ruin canyon's structures (#11286, #11287): the boxes of every structure of a city whose canyons reach the region.
        foreach (PlacedStructure structure in StructuresNear((xMin + xMax) * 0.5, (zMin + zMax) * 0.5, half))
        {
            foreach (CavePlacement box in structure.Boxes)
            {
                if (box.BoxTouches(xMin, xMax, zMin, zMax) || box.TendrilTouches(xMin, xMax, zMin, zMax)) found.Add(box);
            }
        }

        // The deep drains (#11290): each carved stretch, carried by a placement of its own, where its tendrils reach the region.
        if (planner.Drains is DeepDrainPlan drains)
        {
            foreach (int node in drains.CarvedNear(xMin, zMin, xMax + 1, zMax + 1))
            {
                if (DrainCarrier(drains, node) is CavePlacement carrier && carrier.TendrilTouches(xMin, xMax, zMin, zMax)) found.Add(carrier);
            }

            // And each resurgence's grotto.
            foreach ((int drain, UndergroundSpring spring) in planner.ResurgencesNear((xMin + xMax) * 0.5, (zMin + zMax) * 0.5, Math.Max(xMax - xMin, zMax - zMin) * 0.5))
            {
                if (spring.Grotto is not null && ResurgenceCarrier(drain, spring) is CavePlacement grotto && grotto.TendrilTouches(xMin, xMax, zMin, zMax)) found.Add(grotto);
            }
        }

        // A buried ancient tower's tiers stand in its column, top to bottom (#11254).
        foreach (PlacedTower tower in Towers)
        {
            if (tower.Tiers[0].BoxTouches(xMin, xMax, zMin, zMax)) found.AddRange(tower.Tiers);
            // Its underway (#11260), carried by a placement of its own, for ground within its reach.
            double cx = (xMin + xMax) * 0.5, cz = (zMin + zMax) * 0.5;
            if (Math.Abs(cx - tower.Tower.CentreX) <= UnderwayAskMetres && Math.Abs(cz - tower.Tower.CentreZ) <= UnderwayAskMetres
                && Underway(tower).Carrier is CavePlacement carrier && carrier.TendrilTouches(xMin, xMax, zMin, zMax))
            {
                found.Add(carrier);
            }
        }

        return found;
    }

    /// <summary>
    /// The mouths whose openings lie in an anchor cell of the landmark lattice, ordered by system then mouth: the first is the
    /// cell's own landmark (<see cref="PoiPlacement.SiteAt"/>), each further one a landmark of its own under an extra key
    /// (<see cref="ExtraCellX"/>), so every planned mouth is enumerated, found and exported (#11220 R11220-1).
    /// </summary>
    internal IReadOnlyList<Mouth> MouthsIn(long cellX, long cellZ)
    {
        double centreX = (cellX + 0.5) * PoiConstants.CellSize, centreZ = (cellZ + 0.5) * PoiConstants.CellSize;
        List<Mouth> found = [];
        foreach (Placed placed in SystemsNear(centreX, centreZ, PoiConstants.CellSize))
        {
            for (int i = 0; i < placed.System.Mouths.Count; i++)
            {
                UndergroundMouth m = placed.System.Mouths[i];
                if (GridMath.FloorDivide((long)Math.Floor(m.WorldX), PoiConstants.CellSize) == cellX
                    && GridMath.FloorDivide((long)Math.Floor(m.WorldZ), PoiConstants.CellSize) == cellZ)
                {
                    found.Add(new Mouth(placed.System.Id, i, m));
                }
            }
        }

        return found;
    }

    /// <summary>
    /// The springs that are landmarks whose rising lies in an anchor cell of the landmark lattice: those with a grotto (#11352),
    /// by system, then every deep drain's resurgence (#11290), by drain.
    /// </summary>
    internal IReadOnlyList<UndergroundSpring> SpringsIn(long cellX, long cellZ)
    {
        double centreX = (cellX + 0.5) * PoiConstants.CellSize, centreZ = (cellZ + 0.5) * PoiConstants.CellSize;
        List<UndergroundSpring> found = [];
        bool InCell(UndergroundSpring spring) => GridMath.FloorDivide((long)Math.Floor(spring.X), PoiConstants.CellSize) == cellX
            && GridMath.FloorDivide((long)Math.Floor(spring.Z), PoiConstants.CellSize) == cellZ;
        foreach (Placed placed in SystemsNear(centreX, centreZ, PoiConstants.CellSize))
        {
            if (placed.System.Spring is UndergroundSpring { Grotto: not null } spring && InCell(spring)) found.Add(spring);
        }

        // A deep drain's resurgence is always a landmark, grotto or rise pool (#11290).
        foreach ((int _, UndergroundSpring spring) in planner.ResurgencesNear(centreX, centreZ, PoiConstants.CellSize * 0.5))
        {
            if (InCell(spring)) found.Add(spring);
        }

        return found;
    }

    /// <summary>
    /// The mouth a cave-mouth site stands for: its cell's first, or the further one its extra key names; null for none.
    /// </summary>
    internal Mouth? MouthOf(PoiSite site)
    {
        (long cellX, int index) = CellOf(site.CellX);
        IReadOnlyList<Mouth> mouths = MouthsIn(cellX, site.CellZ);
        return index < mouths.Count ? mouths[index] : null;
    }

    /// <summary>
    /// The anchor key a further mouth in a cell goes by: its cell's x moved by a whole <see cref="ExtraKeyStride"/> per index,
    /// far past any cell a world holds, so its identity is stable and its cell recovered from it (<see cref="CellOf"/>).
    /// </summary>
    internal static long ExtraCellX(long cellX, int index) => cellX + (index * ExtraKeyStride);

    /// <summary>A site's anchor cell and its index among its cell's mouths (0 for the cell's own site).</summary>
    internal static (long CellX, int Index) CellOf(long keyX)
    {
        long index = GridMath.FloorDivide(keyX + (ExtraKeyStride / 2), ExtraKeyStride);
        return (keyX - (index * ExtraKeyStride), (int)index);
    }

    /// <summary>The span of anchor cells one mouth index takes in an extra key: far past a world's cells.</summary>
    private const long ExtraKeyStride = 1L << 40;

    /// <summary>The box a mouth opens into, as a placement, or null.</summary>
    internal CavePlacement? BoxOf(Mouth mouth) =>
        System(mouth.SystemId) is Placed placed ? placed.Boxes[mouth.Opening.BoxIndex] : null;

    /// <summary>
    /// Which way a mouth's landmark faces into the hill, as the landmark lattice's aspect (0 +x, 1 -x, 2 +z, 3 -z), or -1 for a
    /// mouth with no face on a slope (a sinkhole opens upward). A cliff mouth faces into its cliff as a hillside one into its hill.
    /// </summary>
    internal static long AspectOf(UndergroundMouth mouth) =>
        mouth.Kind is UndergroundMouthKind.Sinkhole ? -1 : mouth.Face switch
        {
            UndergroundFace.PosX => 1,
            UndergroundFace.NegX => 0,
            UndergroundFace.PosZ => 3,
            UndergroundFace.NegZ => 2,
            _ => -1,
        };

    /// <summary>A ruin canyon's structure (#11286, #11287) and its boxes as placements, in box order.</summary>
    internal sealed record PlacedStructure(CanyonStructure Structure, IReadOnlyList<CavePlacement> Boxes);

    private readonly Func<double, double, double> ground;
    private readonly Func<MapCanyons>? canyonsAt;
    private readonly Func<UndergroundWater>? water;
    private readonly Lazy<IReadOnlyList<BuriedCity>> cities;
    private readonly ConcurrentDictionary<int, Lazy<IReadOnlyList<PlacedStructure>>> structures = new();

    /// <summary>A city's structures reach no further from its centre than this share of its radius, plus a structure's boxes.</summary>
    private const double StructureCityReachShare = CanyonStructures.MostCentreShare;
    private const double StructureBoxesReachMetres = 3 * CavePlacement.SizeX;

    /// <summary>A structure keeps this far clear of every natural cave box and tower column.</summary>
    private const double StructureClearMetres = 16;

    /// <summary>The walked ground the plan is buried under (a megastructure's boxes are cut against it where the canyon tore them).</summary>
    internal Func<double, double, double> Ground => ground;

    /// <summary>
    /// The walked ground as the world stands, with the karst the plan stamps on it (#11331): what a box's overburden is read from
    /// (<see cref="Dungeons.PlannedCaveSettings.For"/>), since the seal keeps a cave under it.
    /// </summary>
    internal Func<double, double, double> Surface => surface;

    private readonly Func<double, double, double> surface;

    /// <summary>The buried cities (#11248) whose structures this world has.</summary>
    internal IReadOnlyList<BuriedCity> Cities => cities.Value;

    /// <summary>Every structure in the world (the authoring tools and debug readouts: it lays out every city's).</summary>
    internal IReadOnlyList<PlacedStructure> Structures => [.. Cities.SelectMany(StructuresOf)];

    /// <summary>The structures of every city whose canyons could reach within a reach of a point.</summary>
    internal IEnumerable<PlacedStructure> StructuresNear(double x, double z, double reach)
    {
        if (canyonsAt is null) yield break;
        foreach (BuriedCity city in CitiesNear(x, z, reach))
        {
            foreach (PlacedStructure structure in StructuresOf(city)) yield return structure;
        }
    }

    /// <summary>
    /// The structures of every city near a point that are laid out already, without waiting; a city not yet laid out starts
    /// laying out in the background (the walking session asks from its update, which must never wait on a city's plan).
    /// </summary>
    internal IEnumerable<PlacedStructure> StructuresNearIfLaid(double x, double z, double reach) => StructuresLaidSoFar(x, z, reach, out _);

    /// <summary>
    /// <see cref="StructuresNearIfLaid"/>, saying whether it left out a city near still laying out (#11398 review): told by the
    /// same pass that skipped the city, so a plan completing during or after the gathering cannot hide that it was skipped, and
    /// a caller that was told so gathers again once <see cref="StructuresLaidNear"/> holds.
    /// </summary>
    internal IReadOnlyList<PlacedStructure> StructuresLaidSoFar(double x, double z, double reach, out bool complete)
    {
        complete = true;
        if (canyonsAt is null) return [];
        return LaidSoFar(CitiesNear(x, z, reach), city =>
            structures.TryGetValue(city.Id, out Lazy<IReadOnlyList<PlacedStructure>>? known) && known.IsValueCreated ? known.Value : null,
            city =>
            {
                if (layingOut.TryAdd(city.Id, 0)) _ = Task.Run(() => StructuresOf(city));
            }, out complete);
    }

    /// <summary>
    /// What a pass over some cities finds laid out: each city's structures if its plan is done, else it is started and the pass is
    /// incomplete. Kept apart from the plan so a check can complete a plan between the skip and the caller's reading of the result.
    /// </summary>
    internal static List<T> LaidSoFar<TCity, T>(IEnumerable<TCity> cities, Func<TCity, IReadOnlyList<T>?> laid, Action<TCity> startLaying, out bool complete)
    {
        complete = true;
        List<T> found = [];
        foreach (TCity city in cities)
        {
            IReadOnlyList<T>? done = laid(city);
            if (done is null)
            {
                complete = false;
                startLaying(city);
                continue;
            }

            found.AddRange(done);
        }

        return found;
    }

    /// <summary>
    /// Whether every city near a point has its structures laid out (#11398 review): a caller that met a city still laying out
    /// in the background asks again until it is, rather than only when it moves on.
    /// </summary>
    internal bool StructuresLaidNear(double x, double z, double reach)
    {
        if (canyonsAt is null) return true;
        foreach (BuriedCity city in CitiesNear(x, z, reach))
        {
            if (!structures.TryGetValue(city.Id, out Lazy<IReadOnlyList<PlacedStructure>>? known) || !known.IsValueCreated) return false;
        }

        return true;
    }

    private readonly ConcurrentDictionary<int, byte> layingOut = new();

    /// <summary>
    /// A city's structures (#11286, #11287), laid out once, on first asking: from its own gates alone, so the same whatever is asked
    /// first. A structure that would meet a natural cave's box or a tower's column is not laid out there.
    /// </summary>
    internal IReadOnlyList<PlacedStructure> StructuresOf(BuriedCity city) =>
        structures.GetOrAdd(city.Id, cityId => new Lazy<IReadOnlyList<PlacedStructure>>(() => LayOut(city), LazyThreadSafetyMode.ExecutionAndPublication)).Value;

    /// <summary>A city's structures laid out afresh, saying why each gate turned down was (the census's reasons).</summary>
    internal IReadOnlyList<PlacedStructure> LayOut(BuriedCity city, Action<string>? log = null)
    {
        {
            if (canyonsAt is null) return [];
            MapCanyons canyons = canyonsAt();
            List<PlacedStructure> placed = [];
            bool Fits(CanyonStructureSite site)
            {
                if (Lay(site, (city.Id * CanyonStructure.PerCityStride) + placed.Count) is not PlacedStructure laid)
                {
                    log?.Invoke($"  {site.Kind} gate {site.Gate}: its kind does not fit there");
                    return false;
                }

                if (!Clear(laid))
                {
                    // An excavation keeps its way in and hall without its spoil fan where only the fan's box meets another (#11327).
                    if (WithoutSpoil(laid) is not PlacedStructure bare || !Clear(bare))
                    {
                        log?.Invoke($"  {site.Kind} gate {site.Gate}: meets a natural cave's box or a tower");
                        return false;
                    }

                    log?.Invoke($"  {site.Kind} gate {site.Gate}: its spoil box meets a natural cave's box or a tower, so it has no spoil fan");
                    laid = bare;
                }

                placed.Add(laid);
                return true;
            }

            _ = CanyonStructures.SitesOf(city, planner.Gates, Cities, canyons, planner.GateCave, ground, Fits, map.Configuration.Seed, log);
            return placed;
        }
    }

    /// <summary>A site's structure laid out with its boxes as placements, or null where its kind does not fit there.</summary>
    private PlacedStructure? Lay(CanyonStructureSite site, int index)
    {
        CanyonStructure structure;
        if (site.Kind == CanyonStructureKind.Excavation)
        {
            if (Excavations.Lay(site, ground) is not (IReadOnlyList<StructureBoxPlan> boxes, ExcavationPlan plan)) return null;
            structure = new(index, site, boxes, plan);
            DiggerWaterWorks? works = DiggerWaterWorksPlanner.Plan(structure, ground, water?.Invoke().Drainage?.Invoke(), out string why);
            structure = structure with { Water = works, NoWater = works is null ? why : null };
        }
        else
        {
            if (Megastructures.Lay(site, ground, index % CanyonStructure.PerCityStride) is not (IReadOnlyList<StructureBoxPlan> boxes, MegastructurePlan plan)) return null;
            structure = new(index, site, boxes, Megastructure: plan);
        }

        IReadOnlyList<StructureBoxPlan> laid = structure.Boxes;
        return new PlacedStructure(structure, [.. laid.Select(b => CavePlacement.ForStructure(structure, b, CanyonStructureTendrils.Of(structure, b)))]);
    }

    /// <summary>An excavation laid without its spoil box (its last), or null where it has none.</summary>
    private static PlacedStructure? WithoutSpoil(PlacedStructure laid)
    {
        int spoil = laid.Structure.Boxes.Count - 1;
        if (laid.Structure.Excavation is null || spoil < 0 || laid.Structure.Boxes[spoil].Role != StructureBoxRole.Spoil) return null;
        return new PlacedStructure(laid.Structure with { Boxes = [.. laid.Structure.Boxes.Take(spoil)] }, [.. laid.Boxes.Take(spoil)]);
    }

    /// <summary>Whether a structure's boxes keep clear of every natural cave box and tower column about it.</summary>
    private bool Clear(PlacedStructure laid)
    {
        foreach (CavePlacement box in laid.Boxes)
        {
            double cx = (box.BoxMinimum.X + box.BoxMaximum.X) * 0.5, cz = (box.BoxMinimum.Z + box.BoxMaximum.Z) * 0.5;
            foreach (Placed system in SystemsNear(cx, cz, CavePlacement.SizeX))
            {
                if (system.Boxes.Any(other => Overlap(box, other))) return false;
            }

            if (Towers.Any(t => t.Tiers.Any(other => Overlap(box, other)))) return false;
        }

        return true;
    }

    private static bool Overlap(CavePlacement a, CavePlacement b) =>
        a.BoxMinimum.X - StructureClearMetres <= b.BoxMaximum.X && b.BoxMinimum.X - StructureClearMetres <= a.BoxMaximum.X
        && a.BoxMinimum.Y - StructureClearMetres <= b.BoxMaximum.Y && b.BoxMinimum.Y - StructureClearMetres <= a.BoxMaximum.Y
        && a.BoxMinimum.Z - StructureClearMetres <= b.BoxMaximum.Z && b.BoxMinimum.Z - StructureClearMetres <= a.BoxMaximum.Z;

    private Placed? Build(UndergroundSite site) =>
        systems.GetOrAdd(site.Id, _ => new Lazy<Placed?>(() =>
            planner.SystemAt(site) is UndergroundSystem planned && WithUnderways(planned, site) is var system
                ? new Placed(system, PlannedCaves.Placements(system), PlannedCaves.SpringCarrier(system) is CavePlacement spring ? [spring] : [])
                : null)).Value;

    /// <summary>
    /// A system with the end of any tower's underway that comes into it (#11260): a port and a passage out to it. A system within
    /// a tower's reach waits for its underway, so it is built once, whole.
    /// </summary>
    private UndergroundSystem WithUnderways(UndergroundSystem system, UndergroundSite site)
    {
        UndergroundTrunkEnd[] ends = [.. Towers
            .Where(t => Math.Abs(site.X - t.Tower.CentreX) <= UnderwayAskMetres && Math.Abs(site.Z - t.Tower.CentreZ) <= UnderwayAskMetres)
            .Select(t => Underway(t).Way)
            .OfType<TowerUnderway>()
            .Where(w => w.SystemId == system.Id)
            .Select(TowerUnderways.End)];
        return ends.Length == 0 ? system : system with { Trunks = [.. system.Trunks, .. ends] };
    }
}
