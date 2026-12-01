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
    internal sealed record Placed(UndergroundSystem System, IReadOnlyList<CavePlacement> Boxes);

    /// <summary>A buried ancient tower (#11254) and its tiers as placements, ground floor's first.</summary>
    internal sealed record PlacedTower(TowerInterior Tower, IReadOnlyList<CavePlacement> Tiers);

    private readonly Lazy<IReadOnlyList<PlacedTower>> towers;

    /// <summary>A mouth as the landmark lattice sees it: its system, its index, and where it opens.</summary>
    internal readonly record struct Mouth(string SystemId, int Index, UndergroundMouth Opening);

    /// <param name="canyons">The continent's canyons (#11249), which cave systems meet; null where the world has none.</param>
    internal PlannedUnderground(WorldMap map, Func<double, double, double> walkedGround, Func<MapCanyons>? canyons = null)
    {
        planner = new UndergroundPlanner(map, UndergroundPlan.Preset(Level), walkedGround, canyons);
        this.walkedGround = walkedGround;
        systemReach = UndergroundPlan.ReachMetres(planner.Coarseness) + TendrilMarginMetres;
        towers = new(() => [.. TowerInteriors.Plan(map, walkedGround)
            .Select(t => new PlacedTower(t, [.. t.Tiers.Select(tier => CavePlacement.ForTower(t, tier))]))]);
    }

    /// <summary>The world's buried ancient towers (#11254) on the walked ground, planned once, on first asking.</summary>
    internal IReadOnlyList<PlacedTower> Towers => towers.Value;

    /// <summary>
    /// A tower's underway (#11260) and the placement that carries its passage on the tower's side (a tier no one admits, keyed
    /// apart from the tower's own), planned once, on first asking: only when the ground near the tower is.
    /// </summary>
    internal (TowerUnderway? Way, CavePlacement? Carrier) Underway(PlacedTower tower) =>
        underways.GetOrAdd(tower.Tower.Crown.Index, _ => new Lazy<(TowerUnderway?, CavePlacement?)>(() =>
        {
            if (TowerUnderways.Plan(tower.Tower, planner, walkedGround) is not TowerUnderway way) return (null, null);
            // Its box stands far below the world, so no point is ever in it: it carries the passage and is never asked for.
            TowerTier carrierTier = tower.Tower.Tiers[0] with { Index = UnderwayCarrierTier, OriginY = UnderwayCarrierY };
            return (way, CavePlacement.ForTower(tower.Tower, carrierTier, TowerUnderways.Tendrils(way, tower.Tower.Seed ^ 0x0DE4_7A11UL)));
        })).Value;

    /// <summary>
    /// A tower's underway if it is planned already, else null, setting it planning in the background (#11260): planning takes
    /// seconds (the candidate systems on the walked ground), so no reader waits on it, the walking update least of all. When it
    /// lands, its target system is built again with the underway's end, and <see cref="UnderwayRevision"/> moves so the cave
    /// reader drops what it kept.
    /// </summary>
    internal (TowerUnderway? Way, CavePlacement? Carrier) UnderwayIfReady(PlacedTower tower)
    {
        int index = tower.Tower.Crown.Index;
        if (underways.TryGetValue(index, out Lazy<(TowerUnderway?, CavePlacement?)>? known) && known.IsValueCreated) return known.Value;
        if (underwaysStarted.TryAdd(index, 0))
        {
            Task.Run(() =>
            {
                (TowerUnderway? way, _) = Underway(tower);
                if (way is not null) systems.TryRemove(way.SystemId, out _);
                Interlocked.Increment(ref underwayRevision);
            });
        }

        return (null, null);
    }

    /// <summary>Moves on each time an underway lands (#11260): the cave reader's kept lists are stale then.</summary>
    internal int UnderwayRevision => Volatile.Read(ref underwayRevision);

    private int underwayRevision;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<int, byte> underwaysStarted = new();

    /// <summary>The underway carrier's tier key: no tower has this many tiers.</summary>
    private const int UnderwayCarrierTier = 4_095;
    private const double UnderwayCarrierY = -1_000_000;

    /// <summary>How far from a tower ground is asked before its underway is planned: its reach and the column.</summary>
    private const double UnderwayAskMetres = TowerUnderways.ReachMetres + 500;

    private readonly System.Collections.Concurrent.ConcurrentDictionary<int, Lazy<(TowerUnderway?, CavePlacement?)>> underways = new();
    private readonly Func<double, double, double> walkedGround;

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
        }

        // A buried ancient tower's tiers stand in its column, top to bottom (#11254).
        foreach (PlacedTower tower in Towers)
        {
            if (tower.Tiers[0].BoxTouches(xMin, xMax, zMin, zMax)) found.AddRange(tower.Tiers);
            // Its underway (#11260), carried by a placement of its own; planned only once ground near the tower is asked for.
            double cx = (xMin + xMax) * 0.5, cz = (zMin + zMax) * 0.5;
            if (Math.Abs(cx - tower.Tower.CentreX) <= UnderwayAskMetres && Math.Abs(cz - tower.Tower.CentreZ) <= UnderwayAskMetres
                && UnderwayIfReady(tower).Carrier is CavePlacement carrier && carrier.TendrilTouches(xMin, xMax, zMin, zMax))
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

    private Placed? Build(UndergroundSite site) =>
        systems.GetOrAdd(site.Id, _ => new Lazy<Placed?>(() =>
            planner.SystemAt(site) is UndergroundSystem planned && WithUnderways(planned, site) is var system ? new Placed(system, PlannedCaves.Placements(system)) : null)).Value;

    /// <summary>A system with the end of any tower's underway that comes into it (#11260): a port and a passage out to it.</summary>
    private UndergroundSystem WithUnderways(UndergroundSystem system, UndergroundSite site)
    {
        UndergroundTrunkEnd[] ends = [.. Towers
            .Where(t => Math.Abs(site.X - t.Tower.CentreX) <= UnderwayAskMetres && Math.Abs(site.Z - t.Tower.CentreZ) <= UnderwayAskMetres)
            .Select(t => UnderwayIfReady(t).Way)
            .OfType<TowerUnderway>()
            .Where(w => w.SystemId == system.Id)
            .Select(TowerUnderways.End)];
        return ends.Length == 0 ? system : system with { Trunks = [.. system.Trunks, .. ends] };
    }
}
