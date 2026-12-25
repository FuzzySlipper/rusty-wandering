using System.Runtime.CompilerServices;
using RustyWorlds.Land;

namespace CraftSurvive.Game.Modules.WorldGen;

/// <summary>
/// How a point of a settlement's hinterland is farmed (#11428), nearest first: its close gardens, the infield's smaller fields,
/// the outfield's countryside-scale fields, and the scrub they fray into before the wild. Append only.
/// </summary>
internal enum FarmBand : byte { None, Close, Infield, Outfield, Scrub }

/// <summary>
/// One settlement's hinterland (#11428): how far its close gardens reach from its seat (m), and how far its infield, outfield and
/// the scrub past it reach as the cost of walking out over the land (m of easy walking).
/// </summary>
internal sealed record Hinterland(int Index, Settlement Settlement, double CloseMetres, double InfieldMetres, double OutfieldMetres, double ScrubMetres);

/// <summary>
/// A lattice node within some hinterland's reach: the hinterland that holds it, the cost of walking there from its seat, how good
/// the land is to farm (0 to 1), and whether it is a river's floodplain, whose fields are often water meadow, mown for hay.
/// </summary>
internal readonly record struct FarmCell(short Owner, float Cost, float Quality, bool Meadow);

/// <summary>
/// The farmland about a continent's settlements (#11428; Patch 2026-12-06, board thread den-01M9270JZFYWH1DADH6P3Y4BWY): each
/// farmed settlement's hinterland on the walked drainage's lattice, in three bands - gardens close about it, an infield of
/// smaller fields to about a kilometre, and an outfield of countryside-scale fields beyond that frays into scrub and then the
/// wild. Which settlements farm is the settlements' own decision (<see cref="Settlement.Farmed"/>, #11482: river towns, villages,
/// hamlets and farmsteads always, a port where its land would bear a farmstead, trading posts and the hold never), so a change
/// to where settlements stand flows through. A band's
/// reach is the cost of walking out from the seat (<see cref="DesignFarmland"/>): cheap over flat good land, dear up slopes, over
/// poor land and across rivers, so the fields run along valleys and river flats. Within it only land good enough to farm - flat,
/// not too cold or dry, off the rivers' channels - is farmed, a floodplain often as water meadow. Where hinterlands meet, a node belongs to the one it lies
/// furthest inside, so a farmstead's own infield sits in its town's outfield. A pure function of the map.
/// </summary>
internal sealed class Farmland
{
    /// <summary>Land must stand this far over the sea to be walked out over (m).</summary>
    private const double DryMetres = 0.5;

    /// <summary>The fraying's noise: two octaves, spread so its values cover 0 to 1.</summary>
    private const int FrayOctaves = 2;
    private const double FrayPersistence = 0.5, FraySpread = 0.8;

    private const ulong FraySalt = 0x9E3779B97F4A7C15UL, ReachSalt = 0x165667B19E3779F9UL;
    private const ulong HashBasis = 14695981039346656037UL, HashPrime = 1099511628211UL;

    private static readonly ConditionalWeakTable<WorldMap, Holder> Laid = [];

    /// <summary>The side of a square the hinterlands are indexed by (m), for what may reach a node.</summary>
    private const double IndexCellMetres = 2048;

    /// <summary>How many hinterlands are walked at once where all are asked for (the census and the checks).</summary>
    private const int WholeWorkers = 8;

    private readonly MapGrid grid;
    private readonly ulong fraySeed;
    private readonly Walker walker;
    private readonly Candidate[] candidates;
    private readonly Dictionary<(long X, long Z), Candidate[]> reaching = [];
    private readonly System.Collections.Concurrent.ConcurrentDictionary<int, FarmCell?> cells = new();
    private readonly Lazy<(IReadOnlyList<Hinterland> Hinterlands, IReadOnlyDictionary<int, FarmCell> Cells)> whole;

    private Farmland(DesignFarmland design, Walker walker, ulong seed, Candidate[] candidates)
    {
        Design = design;
        this.walker = walker;
        grid = walker.Grid;
        fraySeed = seed ^ FraySalt;
        this.candidates = candidates;
        Dictionary<(long X, long Z), List<Candidate>> reached = [];
        foreach (Candidate candidate in candidates)
        {
            double reach = candidate.ReachMetres;
            for (long cz = IndexCell(candidate.Site.Z - reach); cz <= IndexCell(candidate.Site.Z + reach); cz++)
                for (long cx = IndexCell(candidate.Site.X - reach); cx <= IndexCell(candidate.Site.X + reach); cx++)
                {
                    if (!reached.TryGetValue((cx, cz), out List<Candidate>? list)) reached[(cx, cz)] = list = [];
                    list.Add(candidate);
                }
        }

        foreach (((long X, long Z) cell, List<Candidate> list) in reached) reaching[cell] = [.. list];
        whole = new(Whole, LazyThreadSafetyMode.ExecutionAndPublication);
    }

    /// <summary>The design's farmland.</summary>
    internal DesignFarmland Design { get; }

    /// <summary>The walked drainage's lattice the hinterlands are laid on.</summary>
    internal MapGrid Grid => grid;

    /// <summary>
    /// Every farmed settlement's hinterland, in the order the settlements are listed: every walked place seated and every hinterland
    /// walked to answer it (the census and the checks). A hinterland's <see cref="Hinterland.Index"/> is its settlement's place among
    /// the farmed ones, a walked place passed over as unfit keeping its place unheld (#11514, generator 107), so it is known before
    /// any place is seated and one passed over moves no other hinterland's lanes.
    /// </summary>
    internal IReadOnlyList<Hinterland> Hinterlands => whole.Value.Hinterlands;

    /// <summary>Every lattice node within some hinterland's reach: every hinterland walked to answer it.</summary>
    internal IReadOnlyDictionary<int, FarmCell> Cells => whole.Value.Cells;

    /// <summary>How many places a hinterland's <see cref="Hinterland.Index"/> may take: what arrays by hinterland are sized by.</summary>
    internal int Slots => candidates.Length;

    /// <summary>
    /// A designed continent's farmland, laid once per map; none where the design asks for none. Each hinterland is walked when a
    /// point it may reach is first asked about (#11514), its settlement seated then.
    /// </summary>
    internal static Farmland? For(WorldMap map) =>
        map.RegionFrame is null && map.Scale.Continental && ContinentDesign.For(map.Configuration.Size) is ContinentDesign design && design.Settlements?.Farmland is not null
            ? Laid.GetValue(map, continent => new Holder(Lay(continent, design, MapRegions.For(continent).Drainage,
                [.. Settlements.Walking(continent).All, .. SettledLand.For(continent).Where(settlement => !Settlements.Walks(settlement.Kind)).Select(settlement => new WalkedPlace(settlement))]))).Farmland
            : null;

    /// <summary>Whether a settlement farms the land about it: it was placed as farmed (#11482) and the design gives its kind bands.</summary>
    internal static bool Farms(DesignFarmland design, Settlement settlement) => settlement.Farmed && design.Of(settlement.Kind) is not null;

    /// <summary>The band a lattice node is farmed in.</summary>
    internal FarmBand BandAt(int node)
    {
        if (CellAt(node) is not FarmCell cell) return FarmBand.None;
        double x = grid.X(node), z = grid.Z(node);
        return Classify(Owner(cell), cell.Cost, cell.Quality, x, z);
    }

    /// <summary>The hinterland a lattice node belongs to, or none outside every reach.</summary>
    internal Hinterland? OwnerAt(int node) => CellAt(node) is FarmCell cell ? Owner(cell) : null;

    /// <summary>
    /// The band a world point is farmed in and the hinterland it belongs to: the nearest node's hinterland, with the cost and the
    /// land's quality read between the four nodes about the point.
    /// </summary>
    internal (FarmBand Band, Hinterland? Owner) At(double x, double z)
    {
        int nearest = grid.Nearest(x, z);
        if (CellAt(nearest) is not FarmCell near) return (FarmBand.None, null);
        double fx = Math.Clamp((x + grid.Radius) / grid.Spacing, 0, grid.Segments), fz = Math.Clamp((z + grid.Radius) / grid.Spacing, 0, grid.Segments);
        int cx = Math.Min((int)fx, grid.Segments - 1), cz = Math.Min((int)fz, grid.Segments - 1);
        double u = fx - cx, v = fz - cz, cost = 0, quality = 0;
        for (int corner = 0; corner < 4; corner++)
        {
            int dx = corner & 1, dz = corner >> 1, node = ((cz + dz) * grid.Side) + cx + dx;
            double weight = (dx == 1 ? u : 1 - u) * (dz == 1 ? v : 1 - v);
            // A corner of another hinterland, or none, is read as the nearest node's cost walked on to it, and its own land.
            FarmCell? held = CellAt(node);
            bool own = held is FarmCell cell && cell.Owner == near.Owner;
            cost += weight * (own ? held!.Value.Cost : near.Cost + Distance(grid.X(node), grid.Z(node), grid.X(nearest), grid.Z(nearest)));
            quality += weight * (held?.Quality ?? 0);
        }

        Hinterland owner = Owner(near);
        return (Classify(owner, cost, quality, x, z), owner);
    }

    /// <summary>Whether a world point lies on a river's floodplain (its nearest node does), whose fields are often water meadow.</summary>
    internal bool MeadowAt(double x, double z) => CellAt(grid.Nearest(x, z)) is { Meadow: true };

    private Hinterland Owner(FarmCell cell) => candidates[cell.Owner].Hinterland!;

    /// <summary>A lattice node's cell, or none outside every reach: worked out when first asked for, from the hinterlands that may reach it.</summary>
    private FarmCell? CellAt(int node)
    {
        if (node < 0 || node >= grid.Count) return null;
        return cells.TryGetValue(node, out FarmCell? known) ? known : cells.GetOrAdd(node, Held);
    }

    /// <summary>
    /// The hinterland a node belongs to: of those whose walk reached it, the one it lies furthest inside (the least share of that
    /// hinterland's scrub reach), the earlier listed on a tie, compared as a laid cell keeps its cost.
    /// </summary>
    private FarmCell? Held(int node)
    {
        double x = grid.X(node), z = grid.Z(node);
        if (!reaching.TryGetValue((IndexCell(x), IndexCell(z)), out Candidate[]? near)) return null;
        FarmCell? held = null;
        double heldScrub = 0;
        foreach (Candidate candidate in near)
        {
            if (Distance(candidate.Site.X, candidate.Site.Z, x, z) > candidate.ReachMetres) continue;
            if (candidate.Walked is not Dictionary<int, double> walked || !walked.TryGetValue(node, out double at)) continue;
            double scrub = candidate.Hinterland!.ScrubMetres;
            if (held is FarmCell before && !(at / scrub < before.Cost / heldScrub)) continue;
            held = new FarmCell((short)candidate.Index, (float)at, walker.Quality(node), walker.OnFloodPlain(node));
            heldScrub = scrub;
        }

        return held;
    }

    private (IReadOnlyList<Hinterland> Hinterlands, IReadOnlyDictionary<int, FarmCell> Cells) Whole()
    {
        bool offUpdate = MapRegions.OffUpdate;
        Dictionary<int, double>?[] walks = [.. candidates.AsParallel().AsOrdered().WithDegreeOfParallelism(WholeWorkers)
            .Select(candidate => MapRegions.Carrying(offUpdate, () => candidate.Walked))];
        Dictionary<int, FarmCell> all = [];
        foreach (Dictionary<int, double>? walked in walks)
            if (walked is not null)
                foreach (int node in walked.Keys)
                    if (!all.ContainsKey(node) && CellAt(node) is FarmCell cell) all[node] = cell;
        return ([.. candidates.Select(candidate => candidate.Hinterland).OfType<Hinterland>()], all);
    }

    private static long IndexCell(double metres) => (long)Math.Floor(metres / IndexCellMetres);

    /// <summary>
    /// Walks every hinterland that may reach within <paramref name="metres"/> of a point, a few at a time, seating its place (#11514):
    /// what a world's arrival makes ready so its first chunks wait on none.
    /// </summary>
    internal void Prepare(double x, double z, double metres)
    {
        bool offUpdate = MapRegions.OffUpdate;
        HashSet<Candidate> near = [];
        for (long cz = IndexCell(z - metres); cz <= IndexCell(z + metres); cz++)
            for (long cx = IndexCell(x - metres); cx <= IndexCell(x + metres); cx++)
                if (reaching.TryGetValue((cx, cz), out Candidate[]? list))
                    foreach (Candidate candidate in list)
                        if (Distance(candidate.Site.X, candidate.Site.Z, x, z) <= candidate.ReachMetres + metres) near.Add(candidate);
        _ = near.AsParallel().WithDegreeOfParallelism(WholeWorkers).Select(candidate => MapRegions.Carrying(offUpdate, () => candidate.Walked)).ToArray();
    }



    /// <summary>The band a point of a hinterland is farmed in, from the cost of walking there, the land's quality and the fraying.</summary>
    internal FarmBand Classify(Hinterland hinterland, double cost, double quality, double x, double z)
    {
        if (quality <= 0) return FarmBand.None;
        if (Distance(x, z, hinterland.Settlement.X, hinterland.Settlement.Z) <= hinterland.CloseMetres) return FarmBand.Close;
        if (quality < Design.LeastQuality) return FarmBand.None;
        if (cost <= hinterland.InfieldMetres) return FarmBand.Infield;
        if (cost > hinterland.ScrubMetres) return FarmBand.None;
        double fray = Fray(x, z);
        if (cost <= hinterland.OutfieldMetres)
            return fray < Ease(hinterland.OutfieldMetres * (1 - Design.FrayShare), hinterland.OutfieldMetres, cost) ? FarmBand.Scrub : FarmBand.Outfield;
        return fray >= Ease(hinterland.OutfieldMetres, hinterland.ScrubMetres, cost) ? FarmBand.Scrub : FarmBand.None;
    }

    /// <summary>Whether a band is farmed: gardens or fields, not scrub.</summary>
    internal static bool Farmed(FarmBand band) => band is FarmBand.Close or FarmBand.Infield or FarmBand.Outfield;

    /// <summary>The fraying's noise at a world point (0 to 1), in patches about the design's wavelength across.</summary>
    internal double Fray(double x, double z) =>
        Math.Clamp(0.5 + (FraySpread * MapNoise.Fbm(fraySeed, x / Design.FrayWavelengthMetres, z / Design.FrayWavelengthMetres, FrayOctaves, FrayPersistence)), 0, 1);

    /// <summary>How many lattice nodes each hinterland has in each band, by hinterland then band.</summary>
    internal int[,] Tally()
    {
        int[,] tally = new int[Slots, Enum.GetValues<FarmBand>().Length];
        foreach ((int node, FarmCell cell) in Cells) tally[cell.Owner, (int)BandAt(node)]++;
        return tally;
    }

    /// <summary>Lays the farmland about settlements seated already: each farmed one's reach walked out over the lattice, then each node given to the hinterland it lies furthest inside.</summary>
    internal static Farmland? Lay(WorldMap continent, ContinentDesign design, MapDrainage drainage, IEnumerable<Settlement> settlements) =>
        Lay(continent, design, drainage, [.. settlements.Select(settlement => new WalkedPlace(settlement))]);

    /// <summary>
    /// Lays the farmland about a continent's places (#11514): each farmed one's hinterland walked out over the lattice when a node it
    /// may reach is first asked about, its place seated then, and each node given to the hinterland it lies furthest inside.
    /// </summary>
    private static Farmland? Lay(WorldMap continent, ContinentDesign design, MapDrainage drainage, IReadOnlyList<WalkedPlace> places)
    {
        if (design.Settlements?.Farmland is not DesignFarmland farmland) return null;
        ulong seed = continent.Configuration.GeographyNoiseSeed;
        Walker walker = new(continent, design, farmland, drainage);
        List<Candidate> candidates = [];
        foreach (WalkedPlace place in places)
        {
            if (!Farms(farmland, place.Site) || farmland.Of(place.Site.Kind) is not DesignFarmedKind kind) continue;
            double outfield = kind.OutfieldMetres[0] + ((kind.OutfieldMetres[1] - kind.OutfieldMetres[0]) * Draw(seed ^ ReachSalt, place.Site.Key));
            candidates.Add(new Candidate(candidates.Count, place, kind, outfield, outfield * (1 + farmland.ScrubShare), walker));
        }

        return new Farmland(farmland, walker, seed, [.. candidates]);
    }

    /// <summary>
    /// A settlement that may farm (#11514): its hinterland once its place is seated (none where the place is passed over as unfit), and
    /// that hinterland's walk out over the lattice, each worked out when first asked for. Its walk reaches no node farther from its
    /// site than its seat may stand off plus its scrub reach, since a step costs at least its length.
    /// </summary>
    private sealed class Candidate
    {
        private readonly Lazy<Hinterland?> hinterland;
        private readonly Lazy<Dictionary<int, double>?> walked;

        internal Candidate(int index, WalkedPlace place, DesignFarmedKind kind, double outfield, double scrub, Walker walker)
        {
            Index = index;
            Site = place.Site;
            ReachMetres = place.MoveMetres + scrub + 1;
            hinterland = new(() =>
            {
                if (!place.Stands) return null;
                Settlement settlement = place.Seated;
                // A walked town's or village's gardens reach at least past its grid's apron (#11452).
                double close = settlement.Walked ? Math.Max(kind.CloseMetres, settlement.Ground.ReachMetres) : kind.CloseMetres;
                return new Hinterland(index, settlement, close, Math.Max(close, kind.InfieldMetres), outfield, scrub);
            }, LazyThreadSafetyMode.ExecutionAndPublication);
            walked = new(() => hinterland.Value is Hinterland held ? walker.Walk(held) : null, LazyThreadSafetyMode.ExecutionAndPublication);
        }

        internal int Index { get; }

        /// <summary>Where its settlement was chosen.</summary>
        internal Settlement Site { get; }

        /// <summary>The farthest from its site a node its walk reaches may lie (m).</summary>
        internal double ReachMetres { get; }

        internal Hinterland? Hinterland => hinterland.Value;

        /// <summary>The cost of walking to each node its hinterland reaches (m), or none where it has no hinterland or no ground to start from.</summary>
        internal Dictionary<int, double>? Walked => walked.Value;
    }

    /// <summary>
    /// What a hinterland is walked out over (#11428): the lattice's passable nodes, each one's quality for farming and the rivers'
    /// costs, each worked out once and shared by every walk (#11514: walks run on whichever thread first asks).
    /// </summary>
    private sealed class Walker
    {
        private readonly WorldMap continent;
        private readonly ContinentDesign design;
        private readonly DesignFarmland farmland;
        private readonly MapDrainage drainage;
        private readonly Waterways network;
        private readonly double radius;
        private readonly int[] offsets;
        private readonly Lazy<Dictionary<int, double>> riverCost;
        private readonly System.Collections.Concurrent.ConcurrentDictionary<int, bool> passable = new();
        private readonly System.Collections.Concurrent.ConcurrentDictionary<int, float> qualities = new();

        internal Walker(WorldMap continent, ContinentDesign design, DesignFarmland farmland, MapDrainage drainage)
        {
            this.continent = continent;
            this.design = design;
            this.farmland = farmland;
            this.drainage = drainage;
            Grid = drainage.Grid;
            network = drainage.Network;
            radius = continent.Radius;
            offsets = Grid.Offsets();
            riverCost = new(RiverCosts, LazyThreadSafetyMode.ExecutionAndPublication);
        }

        internal MapGrid Grid { get; }

        internal bool OnFloodPlain(int node) => network.OnFloodPlain(node);

        // The rivers a step out crosses: canoe rivers, and the boat rivers and great river dearer still; streams cost nothing.
        private Dictionary<int, double> RiverCosts()
        {
            Dictionary<int, double> costs = [];
            foreach (Reach reach in network.Reaches)
            {
                if (reach.Class < Navigability.Canoe) continue;
                double metres = reach.Class == Navigability.Canoe ? farmland.RiverMetres : farmland.BigRiverMetres;
                foreach (int node in reach.Nodes)
                    if (node >= 0 && node < Grid.Count) costs[node] = Math.Max(costs.GetValueOrDefault(node), metres);
            }

            return costs;
        }

        private bool Playable(double x, double z) =>
            design.LandAt(x / radius, z / radius) is not { Forbidden: true } && !design.BeyondFrontier(x / radius, z / radius) && !design.InNeck(x / radius, z / radius);

        internal bool Passable(int node) => passable.TryGetValue(node, out bool known) ? known : passable.GetOrAdd(node, OpenAt);

        private bool OpenAt(int node)
        {
            double x = Grid.X(node), z = Grid.Z(node), elevation = drainage.ElevationAt(node);
            return !Grid.IsEdge(node) && elevation >= GenerationConstants.WaterLevel + DryMetres && Playable(x, z)
                && !(continent.LakeAt(x, z) is Lake lake && elevation < lake.Level)
                && !(drainage.Canyons.Any && drainage.Canyons.At(x, z) is CanyonInfluence canyon && CanyonProfile.WithinDeepCanyon(in canyon));
        }

        internal float Quality(int node) => qualities.TryGetValue(node, out float known) ? known : qualities.GetOrAdd(node, QualityAt);

        private float QualityAt(int node)
        {
            // A river's own channel is not farmed; the floodplain about it is, often as water meadow (FarmCell.Meadow).
            if (!Passable(node) || riverCost.Value.ContainsKey(node)) return 0;
            double elevation = drainage.ElevationAt(node), steepest = 0;
            int column = node % Grid.Side, row = node / Grid.Side;
            for (int k = 0; k < offsets.Length; k++)
            {
                int other = node + offsets[k], oc = other % Grid.Side, or = other / Grid.Side;
                if (other < 0 || other >= Grid.Count || Math.Abs(oc - column) > 1 || Math.Abs(or - row) > 1) continue;
                steepest = Math.Max(steepest, Math.Abs(drainage.ElevationAt(other) - elevation) / (MapGrid.StepLengths[k] * Grid.Spacing));
            }

            MapSample climate = continent.Sample(Grid.X(node), Grid.Z(node));
            return (float)((1 - Ease(farmland.FlatGrade, farmland.SteepGrade, steepest))
                * Ease(farmland.DryMoisture, farmland.MoistMoisture, climate.Moisture)
                * Ease(farmland.ColdTemperature, farmland.MildTemperature, climate.Temperature));
        }

        /// <summary>A hinterland's reach walked out from its seat, least cost first, as far as its scrub runs: the cost to each node reached.</summary>
        internal Dictionary<int, double>? Walk(Hinterland hinterland)
        {
            MapGrid grid = Grid;
            int seat = grid.Nearest(hinterland.Settlement.X, hinterland.Settlement.Z);
            if (network.Grid.NearestWhere(seat, Passable, Settlements.StandSearchCells) is not int start) return null;
            Dictionary<int, double> cost = [];
            PriorityQueue<int, double> open = new();
            double first = Distance(hinterland.Settlement.X, hinterland.Settlement.Z, grid.X(start), grid.Z(start));
            cost[start] = first;
            open.Enqueue(start, first);
            Dictionary<int, double> riverCosts = riverCost.Value;
            while (open.TryDequeue(out int node, out double at))
            {
                if (at > cost[node]) continue;
                int column = node % grid.Side, row = node / grid.Side;
                for (int k = 0; k < offsets.Length; k++)
                {
                    int next = node + offsets[k], nc = next % grid.Side, nr = next / grid.Side;
                    if (next < 0 || next >= grid.Count || Math.Abs(nc - column) > 1 || Math.Abs(nr - row) > 1 || !Passable(next)) continue;
                    double length = MapGrid.StepLengths[k] * grid.Spacing;
                    double grade = Math.Abs(drainage.ElevationAt(next) - drainage.ElevationAt(node)) / length / farmland.GradeScale;
                    double step = (length * (1 + (grade * grade))) + riverCosts.GetValueOrDefault(next);
                    if (Quality(next) < farmland.LeastQuality) step += farmland.PoorLandMetres;
                    double reached = at + step;
                    if (reached > hinterland.ScrubMetres || reached >= cost.GetValueOrDefault(next, double.PositiveInfinity)) continue;
                    cost[next] = reached;
                    open.Enqueue(next, reached);
                }
            }

            return cost;
        }
    }

    /// <summary>A stable draw from 0 to 1 for a settlement's key.</summary>
    private static double Draw(ulong seed, string key)
    {
        ulong hash = HashBasis ^ seed;
        foreach (char c in key) hash = unchecked((hash ^ c) * HashPrime);
        return MapNoise.Unit(hash, 0, 0);
    }

    private static double Distance(double ax, double az, double bx, double bz) => Math.Sqrt(((ax - bx) * (ax - bx)) + ((az - bz) * (az - bz)));

    private static double Ease(double start, double end, double value) => WorldMap.Smooth(Math.Clamp((value - start) / (end - start), 0, 1));

    /// <summary>The farmland held per map (a reference, so a map with none caches that too).</summary>
    private sealed record Holder(Farmland? Farmland);
}
