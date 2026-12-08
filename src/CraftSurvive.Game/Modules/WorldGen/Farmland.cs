using System.Runtime.CompilerServices;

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
/// wild. Which settlements farm comes from their kind alone (river towns, villages, hamlets and farmsteads always, ports by a
/// share drawn from their key, trading posts and the hold never), so a change to where settlements stand flows through. A band's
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

    private const ulong FraySalt = 0x9E3779B97F4A7C15UL, ShareSalt = 0xC2B2AE3D27D4EB4FUL, ReachSalt = 0x165667B19E3779F9UL;
    private const ulong HashBasis = 14695981039346656037UL, HashPrime = 1099511628211UL;

    private static readonly ConditionalWeakTable<WorldMap, Holder> Laid = [];

    private readonly MapGrid grid;
    private readonly ulong fraySeed;
    private readonly Dictionary<int, FarmCell> cells;

    private Farmland(DesignFarmland design, MapGrid grid, ulong seed, IReadOnlyList<Hinterland> hinterlands, Dictionary<int, FarmCell> cells)
    {
        Design = design;
        this.grid = grid;
        fraySeed = seed ^ FraySalt;
        Hinterlands = hinterlands;
        this.cells = cells;
    }

    /// <summary>The design's farmland.</summary>
    internal DesignFarmland Design { get; }

    /// <summary>The walked drainage's lattice the hinterlands are laid on.</summary>
    internal MapGrid Grid => grid;

    /// <summary>Every farmed settlement's hinterland, in the order the settlements are listed.</summary>
    internal IReadOnlyList<Hinterland> Hinterlands { get; }

    /// <summary>Every lattice node within some hinterland's reach.</summary>
    internal IReadOnlyDictionary<int, FarmCell> Cells => cells;

    /// <summary>A designed continent's farmland, laid once per map; none where the design asks for none.</summary>
    internal static Farmland? For(WorldMap map) =>
        map.RegionFrame is null && map.Scale.Continental && ContinentDesign.For(map.Configuration.Size) is ContinentDesign design && design.Settlements?.Farmland is not null
            ? Laid.GetValue(map, continent => new Holder(Lay(continent, design, MapRegions.For(continent).Drainage, SettledLand.All(continent)))).Farmland
            : null;

    /// <summary>Whether a settlement farms the land about it: its kind farms, and for a kind farmed only by a share, its key's draw falls within it.</summary>
    internal static bool Farms(DesignFarmland design, Settlement settlement, ulong seed) =>
        design.Of(settlement.Kind) is DesignFarmedKind kind && (kind.Share >= 1 || Draw(seed ^ ShareSalt, settlement.Key) < kind.Share);

    /// <summary>The band a lattice node is farmed in.</summary>
    internal FarmBand BandAt(int node)
    {
        if (!cells.TryGetValue(node, out FarmCell cell)) return FarmBand.None;
        double x = grid.X(node), z = grid.Z(node);
        return Classify(Hinterlands[cell.Owner], cell.Cost, cell.Quality, x, z);
    }

    /// <summary>The hinterland a lattice node belongs to, or none outside every reach.</summary>
    internal Hinterland? OwnerAt(int node) => cells.TryGetValue(node, out FarmCell cell) ? Hinterlands[cell.Owner] : null;

    /// <summary>
    /// The band a world point is farmed in and the hinterland it belongs to: the nearest node's hinterland, with the cost and the
    /// land's quality read between the four nodes about the point.
    /// </summary>
    internal (FarmBand Band, Hinterland? Owner) At(double x, double z)
    {
        int nearest = grid.Nearest(x, z);
        if (!cells.TryGetValue(nearest, out FarmCell near)) return (FarmBand.None, null);
        double fx = Math.Clamp((x + grid.Radius) / grid.Spacing, 0, grid.Segments), fz = Math.Clamp((z + grid.Radius) / grid.Spacing, 0, grid.Segments);
        int cx = Math.Min((int)fx, grid.Segments - 1), cz = Math.Min((int)fz, grid.Segments - 1);
        double u = fx - cx, v = fz - cz, cost = 0, quality = 0;
        for (int corner = 0; corner < 4; corner++)
        {
            int dx = corner & 1, dz = corner >> 1, node = ((cz + dz) * grid.Side) + cx + dx;
            double weight = (dx == 1 ? u : 1 - u) * (dz == 1 ? v : 1 - v);
            // A corner of another hinterland, or none, is read as the nearest node's cost walked on to it, and its own land.
            bool own = cells.TryGetValue(node, out FarmCell cell) && cell.Owner == near.Owner;
            cost += weight * (own ? cell.Cost : near.Cost + Distance(grid.X(node), grid.Z(node), grid.X(nearest), grid.Z(nearest)));
            quality += weight * (cells.ContainsKey(node) ? cell.Quality : 0);
        }

        Hinterland owner = Hinterlands[near.Owner];
        return (Classify(owner, cost, quality, x, z), owner);
    }

    /// <summary>Whether a world point lies on a river's floodplain (its nearest node does), whose fields are often water meadow.</summary>
    internal bool MeadowAt(double x, double z) => cells.TryGetValue(grid.Nearest(x, z), out FarmCell cell) && cell.Meadow;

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
        int[,] tally = new int[Hinterlands.Count, Enum.GetValues<FarmBand>().Length];
        foreach ((int node, FarmCell cell) in cells) tally[cell.Owner, (int)BandAt(node)]++;
        return tally;
    }

    /// <summary>Lays the farmland about a continent's settlements: each farmed one's reach walked out over the lattice, then each node given to the hinterland it lies furthest inside.</summary>
    internal static Farmland? Lay(WorldMap continent, ContinentDesign design, MapDrainage drainage, IEnumerable<Settlement> settlements)
    {
        if (design.Settlements?.Farmland is not DesignFarmland farmland) return null;
        ulong seed = continent.Configuration.Contract.GeographyNoiseSeed;
        MapGrid grid = drainage.Grid;
        WaterNetwork network = drainage.Network;
        double radius = continent.Radius;

        List<Hinterland> hinterlands = [];
        foreach (Settlement settlement in settlements)
        {
            if (!Farms(farmland, settlement, seed) || farmland.Of(settlement.Kind) is not DesignFarmedKind kind) continue;
            // A town's gardens reach at least past its grid's apron.
            double close = Settlement.IsTown(settlement.Kind) ? Math.Max(kind.CloseMetres, settlement.Ground.ReachMetres) : kind.CloseMetres;
            double outfield = kind.OutfieldMetres[0] + ((kind.OutfieldMetres[1] - kind.OutfieldMetres[0]) * Draw(seed ^ ReachSalt, settlement.Key));
            hinterlands.Add(new Hinterland(hinterlands.Count, settlement, close, Math.Max(close, kind.InfieldMetres), outfield, outfield * (1 + farmland.ScrubShare)));
        }

        // The rivers a step out crosses: canoe rivers, and the boat rivers and great river dearer still; streams cost nothing.
        Dictionary<int, double> riverCost = [];
        foreach (Reach reach in network.Reaches)
        {
            if (reach.Class < Navigability.Canoe) continue;
            double metres = reach.Class == Navigability.Canoe ? farmland.RiverMetres : farmland.BigRiverMetres;
            foreach (int node in reach.Nodes)
                if (node >= 0 && node < grid.Count) riverCost[node] = Math.Max(riverCost.GetValueOrDefault(node), metres);
        }

        bool Playable(double x, double z) =>
            design.LandAt(x / radius, z / radius) is not { Forbidden: true } && !design.BeyondFrontier(x / radius, z / radius) && !design.InNeck(x / radius, z / radius);
        Dictionary<int, bool> passable = [];
        bool Passable(int node)
        {
            if (passable.TryGetValue(node, out bool known)) return known;
            double x = grid.X(node), z = grid.Z(node), elevation = drainage.ElevationAt(node);
            bool open = !grid.IsEdge(node) && elevation >= GenerationConstants.WaterLevel + DryMetres && Playable(x, z)
                && !(continent.LakeAt(x, z) is Lake lake && elevation < lake.Level)
                && !(drainage.Canyons.Any && drainage.Canyons.At(x, z) is CanyonInfluence canyon && CrossingDistribution.WithinDeepCanyon(in canyon));
            passable[node] = open;
            return open;
        }

        int[] offsets = grid.Offsets();
        Dictionary<int, float> qualities = [];
        float Quality(int node)
        {
            if (qualities.TryGetValue(node, out float known)) return known;
            float value = 0;
            // A river's own channel is not farmed; the floodplain about it is, often as water meadow (FarmCell.Meadow).
            if (Passable(node) && !riverCost.ContainsKey(node))
            {
                double elevation = drainage.ElevationAt(node), steepest = 0;
                int column = node % grid.Side, row = node / grid.Side;
                for (int k = 0; k < offsets.Length; k++)
                {
                    int other = node + offsets[k], oc = other % grid.Side, or = other / grid.Side;
                    if (other < 0 || other >= grid.Count || Math.Abs(oc - column) > 1 || Math.Abs(or - row) > 1) continue;
                    steepest = Math.Max(steepest, Math.Abs(drainage.ElevationAt(other) - elevation) / (MapGrid.StepLengths[k] * grid.Spacing));
                }

                MapSample climate = continent.Sample(grid.X(node), grid.Z(node));
                value = (float)((1 - Ease(farmland.FlatGrade, farmland.SteepGrade, steepest))
                    * Ease(farmland.DryMoisture, farmland.MoistMoisture, climate.Moisture)
                    * Ease(farmland.ColdTemperature, farmland.MildTemperature, climate.Temperature));
            }

            qualities[node] = value;
            return value;
        }

        // Each hinterland's reach walked out from its seat, least cost first, as far as its scrub runs; a node goes to the
        // hinterland it lies furthest inside (the least share of that hinterland's scrub reach), the earlier listed on a tie.
        Dictionary<int, FarmCell> cells = [];
        Dictionary<int, double> cost = [];
        PriorityQueue<int, double> open = new();
        foreach (Hinterland hinterland in hinterlands)
        {
            cost.Clear();
            open.Clear();
            int seat = grid.Nearest(hinterland.Settlement.X, hinterland.Settlement.Z);
            if (Settlements.Stand(grid, seat, Passable) is not int start) continue;
            double first = Distance(hinterland.Settlement.X, hinterland.Settlement.Z, grid.X(start), grid.Z(start));
            cost[start] = first;
            open.Enqueue(start, first);
            while (open.TryDequeue(out int node, out double at))
            {
                if (at > cost[node]) continue;
                double share = at / hinterland.ScrubMetres;
                if (!cells.TryGetValue(node, out FarmCell held) || share < held.Cost / hinterlands[held.Owner].ScrubMetres)
                    cells[node] = new FarmCell((short)hinterland.Index, (float)at, Quality(node), network.OnFloodplain(node));
                int column = node % grid.Side, row = node / grid.Side;
                for (int k = 0; k < offsets.Length; k++)
                {
                    int next = node + offsets[k], nc = next % grid.Side, nr = next / grid.Side;
                    if (next < 0 || next >= grid.Count || Math.Abs(nc - column) > 1 || Math.Abs(nr - row) > 1 || !Passable(next)) continue;
                    double length = MapGrid.StepLengths[k] * grid.Spacing;
                    double grade = Math.Abs(drainage.ElevationAt(next) - drainage.ElevationAt(node)) / length / farmland.GradeScale;
                    double step = (length * (1 + (grade * grade))) + riverCost.GetValueOrDefault(next);
                    if (Quality(next) < farmland.LeastQuality) step += farmland.PoorLandMetres;
                    double reached = at + step;
                    if (reached > hinterland.ScrubMetres || reached >= cost.GetValueOrDefault(next, double.PositiveInfinity)) continue;
                    cost[next] = reached;
                    open.Enqueue(next, reached);
                }
            }
        }

        return new Farmland(farmland, grid, seed, hinterlands, cells);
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
