using System.Collections.Concurrent;
using System.Numerics;
using System.Runtime.CompilerServices;
using CraftSurvive.Game.Modules.Terrain;
using RustyWorlds.Land;

namespace CraftSurvive.Game.Modules.WorldGen;

/// <summary>
/// A continent's region tiles (#9550, Den design/continental-scale). A continent is simulated at a
/// kilometre; walking needs tens of metres. A region tile refines one square of the continent on
/// demand (<see cref="LandPieces"/>, which makes, blends and keeps them): hills, and valleys that lead down to the rivers of the
/// one drainage network (<see cref="MapDrainage"/>). A tile made again is the same. Here is what this game lays over
/// them: canyons, the rivers in them, still waters beside the great river and the quiet arrival. It also asks for the tiles about
/// a party before they are needed, and counts what is made.
/// </summary>
internal sealed class MapRegions
{
    /// <summary>Distance between tile centres: each tile owns this 16 km square of the world.</summary>
    internal const double TileSpacing = 16_384;
    /// <summary>Half the width of the band across a tile edge where neighbouring tiles blend.</summary>
    internal const double BlendHalfWidth = 512;
    /// <summary>How far past the blend a tile is worked out, so that its own border shapes no drainage near the band.</summary>
    internal const double TileMargin = 1024;
    /// <summary>A tile's simulated extent: its owned square, the blend band and the margin beyond it.</summary>
    internal const int TileExtent = (int)(TileSpacing + (2 * (BlendHalfWidth + TileMargin)));
    /// <summary>A tile's lattice: the map spacing over its whole extent.</summary>
    internal static MapGrid TileGrid { get; } = new(TileSegments, TileExtent / (double)TileSegments, TileExtent / 2d);
    private const int TileSegments = (int)(TileExtent / MapGrid.TargetSpacing);
    /// <summary>
    /// Tiles kept built (about 30 MB each): the map's region window and the walker need up to four,
    /// the route ahead a few more, so prefetching never evicts a tile still in use. A far arrival's underground plan reads the
    /// ground over a dozen or more tiles about it, gating and building its systems while the departure's tiles stay in use; at 8
    /// they evicted each other as fast as they were built and a 355 km teleport never arrived (#11489), at 16 it arrives in
    /// about 80 s.
    /// </summary>
    internal const int CacheLimit = 16;

    /// <summary>
    /// How many tiles are kept built: <see cref="CacheLimit"/> unless a tool raises it (#11126: the golden-seed exporter walks the
    /// continent a tile at a time, each reaching into its neighbours, so a game's few tiles were built again and again).
    /// </summary>
    internal int Capacity
    {
        get => capacity;
        set
        {
            capacity = value;
            if (pieces.IsValueCreated) pieces.Value.Keep = value;
        }
    }

    private int capacity = CacheLimit;
    /// <summary>Around a party or walker, the tiles within this reach are built ahead of need.</summary>
    internal const double PrefetchRadius = 2048;
    /// <summary>Along a route, tiles are built this far ahead of the party: under the cache, so prefetching never evicts the tiles in use.</summary>
    internal const double RouteAheadMetres = 12_000;
    private const double RouteProbeMetres = 2048;
    private static readonly ConditionalWeakTable<WorldMap, MapRegions> Owned = [];

    private readonly WorldMap continent;
    private readonly Lazy<MapDrainage> drainage;
    private readonly Lazy<FloodplainWaters> floodplainWaters;
    private readonly TerrainConfiguration tileConfiguration;
    private readonly MapScale tileScale;
    /// <summary>The tiles, on the drainage once it is built.</summary>
    private readonly Lazy<LandPieces> pieces;
    private readonly ConditionalWeakTable<LandPiece, RegionTile> tiles = [];
    /// <summary>The tiles asked for ahead that nobody has built yet.</summary>
    private readonly ConcurrentDictionary<(int X, int Z), byte> requested = new();
    private int built, synchronousBuilds;
    /// <summary>How often each tile has been built (#11489): a tile built again was evicted while still wanted.</summary>
    private readonly Dictionary<(int X, int Z), int> buildsOf = [];
    private string synchronousTiles = "";
    /// <summary>Set on a thread building tiles ahead of need, so a build anywhere else counts as one a consumer waited on.</summary>
    [ThreadStatic] private static bool background;

    /// <summary>Whether this thread builds tiles ahead of need (#11452): work it hands to other threads carries it (<see cref="Carrying"/>).</summary>
    internal static bool OffUpdate => background;

    /// <summary>Runs work on this thread as one building ahead of need, or not, as the thread that handed it over was (#11452).</summary>
    internal static T Carrying<T>(bool offUpdate, Func<T> work)
    {
        bool was = background;
        background = offUpdate;
        try { return work(); }
        finally { background = was; }
    }
    private double lastBuildMilliseconds, slowestBuildMilliseconds;
    private readonly Lock statsLock = new();

    internal MapRegions(WorldMap continent)
    {
        if (!continent.Scale.Continental) throw new ArgumentException("Only a continent is refined into regions.", nameof(continent));
        this.continent = continent;
        drainage = new(() => new MapDrainage(continent), LazyThreadSafetyMode.ExecutionAndPublication);
        pieces = new(() =>
        {
            MapDrainage network = Drainage;
            // A canyon's walls are the canyon layer's (#11271): its river opens no valley, and no valley side lowers the land that holds its rims.
            return new(network.Rivers, capacity,
                gorge: (x, z, river) => river is NearRiver near ? network.CanyonReaches.Contains(near.Reach) : network.Canyons.At(x, z) is not null,
                stays: (x, z) => network.Canyons.Any && NearCanyon(network.Canyons, x, z),
                made: Count);
        }, LazyThreadSafetyMode.ExecutionAndPublication);
        floodplainWaters = new(() => FloodplainWaters.Build(continent, Drainage, LandBeside), LazyThreadSafetyMode.ExecutionAndPublication);
        tileConfiguration = continent.Configuration with { Size = TileExtent };
        // A tile simulates at regional resolution but stands at continental elevations.
        tileScale = MapScale.Regional with { PeakElevation = continent.Scale.PeakElevation, MaximumElevation = continent.Scale.MaximumElevation };
    }

    internal WorldMap Continent => continent;

    /// <summary>The one region cache of a continent; it lives as long as the continent's map does.</summary>
    internal static MapRegions For(WorldMap continent) => Owned.GetValue(continent, static map => new MapRegions(map));

    /// <summary>A continent's opening tiles, built with the world so the first walk never waits: the arrival point and its surroundings.</summary>
    internal static void PrepareArrival(WorldMap map)
    {
        if (!map.Scale.Continental) return;
        MapRegions regions = For(map);
        background = true;
        try
        {
            // The settlements stand on the drainage: choose them here too, off the update, and first, since seating each town reads
            // the tiles about it and the ten towns' tiles (#11425) would otherwise push the arrival's out of the kept few.
            IReadOnlyList<Settlement> settlements = Settlements.For(map);
            // The settled land and its trails (#11454), which the walked ground treads, laid here too rather than on a worker.
            SettledLand.Country(map);
            // The walked places about the arrival and the sea port, where a new expedition starts (#9895), seated on their ground, and
            // the farmland there walked (#11428), which clears and tills it: the rest seat and walk when the world is first read about
            // them (#11514), so a world's start stays the same however many places its settled land has. Each reads the tiles about
            // it, so before the arrival's own, which are kept.
            Settlement? port = settlements.FirstOrDefault(settlement => settlement.Kind == SettlementKind.Port);
            Prepare(map, 0, 0);
            if (port is not null) Prepare(map, port.X, port.Z, port.Ground.ReachMetres);
            foreach ((int X, int Z) tile in TilesNear(0, 0, PrefetchRadius)) regions.Tile(tile);
            if (port is not null)
                foreach ((int X, int Z) tile in TilesNear(port.X, port.Z, PrefetchRadius)) regions.Tile(tile);
        }
        finally { background = false; }
    }

    /// <summary>
    /// Seats the walked places whose pads may reach within the arrival's reach of a point (#11514), and walks the farmland that may
    /// reach there, so the first chunks and the first town read there wait on neither.
    /// </summary>
    private static void Prepare(WorldMap map, double x, double z, double padMetres = 0)
    {
        double metres = Math.Max(GenerationConstants.ArrivalReachMetres, padMetres) + PrepareSlackMetres;
        Settlements.WalkedPlaces.Seat(Settlements.Walking(map).Within(x, z, metres));
        Farmland.For(map)?.Prepare(x, z, metres);
    }

    /// <summary>How far past the arrival's reach the places and farmland about it are made ready (m): a town index square's diagonal.</summary>
    private const double PrepareSlackMetres = 724;

    /// <summary>The continent's drainage network, built on first use (seconds; once per world).</summary>
    internal MapDrainage Drainage => drainage.Value;

    /// <summary>The great river's oxbows and backwaters (#11426), laid on the drainage on first use and drawn after its rivers.</summary>
    internal FloodplainWaters FloodplainWaters => floodplainWaters.Value;

    /// <summary>The canyons the walked ground is cut by (#11227): the drainage's natural canyons, applied per sample after the tiles, as the rivers are.</summary>
    internal MapCanyons Canyons => Drainage.Canyons;

    /// <summary>The canyons once the drainage is built, else none: for readers that must not build it on their own thread (the horizon).</summary>
    internal MapCanyons CanyonsIfBuilt => drainage.IsValueCreated ? drainage.Value.Canyons : MapCanyons.Empty;

    /// <summary>The walked drainage if it is built yet, for readers that must not build it on the update (#11248).</summary>
    internal MapDrainage? DrainageIfBuilt => drainage.IsValueCreated ? drainage.Value : null;

    /// <summary>The tile owning a world position.</summary>
    internal static (int X, int Z) TileAt(double x, double z) =>
        ((int)Math.Floor(x / TileSpacing + 0.5), (int)Math.Floor(z / TileSpacing + 0.5));

    internal static (double X, double Z) Centre((int X, int Z) tile) => (tile.X * TileSpacing, tile.Z * TileSpacing);

    /// <summary>Whether every tile whose blend reaches a world rectangle is built, so sampling it never waits.</summary>
    internal bool Ready(double minX, double minZ, double maxX, double maxZ)
    {
        (int X, int Z) low = TileAt(minX - BlendHalfWidth, minZ - BlendHalfWidth), high = TileAt(maxX + BlendHalfWidth, maxZ + BlendHalfWidth);
        for (int tz = low.Z; tz <= high.Z; tz++)
        for (int tx = low.X; tx <= high.X; tx++)
            if (!IsReady((tx, tz))) return false;
        return true;
    }

    /// <summary>Queue the tiles a world rectangle needs, off the calling thread.</summary>
    internal void Prefetch(double minX, double minZ, double maxX, double maxZ)
    {
        (int X, int Z) low = TileAt(minX - BlendHalfWidth, minZ - BlendHalfWidth), high = TileAt(maxX + BlendHalfWidth, maxZ + BlendHalfWidth);
        for (int tz = low.Z; tz <= high.Z; tz++)
        for (int tx = low.X; tx <= high.X; tx++)
            Request((tx, tz));
    }

    /// <summary>The drainage network's river nearest a world point, as region sampling draws it.</summary>
    internal NearRiver? RiverNear(double x, double z) => pieces.Value.RiverAt(x, z);

    /// <summary>The drainage network's river nearest a world point once drainage is built, without forcing drainage construction.</summary>
    internal NearRiver? RiverNearIfBuilt(double x, double z) => drainage.IsValueCreated ? pieces.Value.RiverAt(x, z) : null;

    /// <summary>Whether sampling a single world point will not trigger a synchronous region-tile build.</summary>
    internal bool PointReady(double x, double z) =>
        (x * x) + (z * z) < WorldMap.ArrivalReach * WorldMap.ArrivalReach
            ? IsReady((0, 0))
            : Ready(x, z, x, z);

    /// <summary>Whether a tile is built, without building it.</summary>
    internal bool IsReady((int X, int Z) tile) => pieces.IsValueCreated && pieces.Value.IsMade(tile.X, tile.Z);

    /// <summary>A tile, built on the calling thread if no one has built it yet; concurrent callers share one build.</summary>
    internal RegionTile Tile((int X, int Z) tile) => tiles.GetValue(pieces.Value.Piece(tile.X, tile.Z), piece =>
        new(new WorldMap(tileConfiguration, piece.Land, new MapRegionFrame(piece.MiddleX, piece.MiddleZ, tileScale, TileGrid)), piece.Rivers));

    /// <summary>Whether every tile whose blend reaches within <paramref name="radius"/> of a point is built (#11390), without building any.</summary>
    internal bool ReadyNear(double x, double z, double radius) => TilesNear(x, z, radius).All(IsReady);

    /// <summary>Build the tiles whose blend reaches within <paramref name="radius"/> of a point, off the calling thread.</summary>
    internal void Prefetch(double x, double z, double radius)
    {
        foreach ((int X, int Z) tile in TilesNear(x, z, radius)) Request(tile);
    }

    /// <summary>
    /// Work ahead of a party (#9550): the tiles around it, then those along the rest of its route up to
    /// <see cref="RouteAheadMetres"/>, nearest first. Cheap to call every update; each tile is queued once.
    /// </summary>
    internal void PrefetchAhead(Vector2 position, IReadOnlyList<Vector2>? route)
    {
        Prefetch(position.X, position.Y, PrefetchRadius);
        if (route is not { Count: > 1 }) return;
        int from = 0;
        for (int k = 1; k < route.Count; k++)
            if (Vector2.DistanceSquared(route[k], position) < Vector2.DistanceSquared(route[from], position)) from = k;
        double ahead = 0, sinceProbe = 0;
        Vector2 last = position;
        for (int k = from; k < route.Count && ahead < RouteAheadMetres; k++)
        {
            float leg = Vector2.Distance(last, route[k]);
            ahead += leg;
            sinceProbe += leg;
            if (sinceProbe >= RouteProbeMetres || k == route.Count - 1)
            {
                sinceProbe = 0;
                Prefetch(route[k].X, route[k].Y, PrefetchRadius);
            }
            last = route[k];
        }
    }

    /// <summary>Counts a tile that was made, on the thread that made it.</summary>
    private void Count(LandPiece piece, TimeSpan took)
    {
        (int X, int Z) key = (piece.X, piece.Z);
        double ms = took.TotalMilliseconds;
        lock (statsLock)
        {
            built++;
            buildsOf[key] = buildsOf.GetValueOrDefault(key) + 1;
            if (!background)
            {
                synchronousBuilds++;
                synchronousTiles += FormattableString.Invariant($"{key.X},{key.Z}@{Environment.CurrentManagedThreadId} ");
            }
            lastBuildMilliseconds = ms;
            slowestBuildMilliseconds = Math.Max(slowestBuildMilliseconds, ms);
        }
    }

    /// <summary>Region tile facts for diagnostics: how many are built, cached and pending, and what a build costs.</summary>
    internal string Readout()
    {
        lock (statsLock)
            return FormattableString.Invariant(
                $"regions built={built} rebuilt={buildsOf.Values.Sum(n => n - 1)} synchronous={synchronousBuilds}[{synchronousTiles.TrimEnd()}] cached={buildsOf.Keys.Count(IsReady)} pending={Pending} lastBuildMs={lastBuildMilliseconds:F0} slowestBuildMs={slowestBuildMilliseconds:F0} drainage={(drainage.IsValueCreated ? "ready" : "pending")}");
    }

    /// <summary>Each tile built more than once and how often (#11489), most rebuilt first.</summary>
    internal IReadOnlyList<((int X, int Z) Tile, int Builds)> Rebuilt()
    {
        lock (statsLock) return [.. buildsOf.Where(pair => pair.Value > 1).OrderByDescending(pair => pair.Value).Select(pair => (pair.Key, pair.Value))];
    }

    /// <summary>The builds so far, and how many of them were of a tile built before (#11489): rebuilds climbing means the kept tiles are too few for what reads them.</summary>
    internal string BuildCounts
    {
        get { lock (statsLock) return FormattableString.Invariant($"regions built={built} rebuilt={buildsOf.Values.Sum(n => n - 1)}"); }
    }

    /// <summary>Tiles a consumer had to build on its own thread because no prefetch had built them yet.</summary>
    internal int SynchronousBuilds { get { lock (statsLock) return synchronousBuilds; } }

    /// <summary>How many tiles have been built so far (#11219: what building a planned system cost in region tiles).</summary>
    internal int Built { get { lock (statsLock) return built; } }

    /// <summary>Tiles queued but not yet built.</summary>
    internal int Pending => requested.Count(pair => !IsReady(pair.Key));

    private void Request((int X, int Z) tile)
    {
        if (IsReady(tile) || !requested.TryAdd(tile, 0)) return;
        ThreadPool.QueueUserWorkItem(static state =>
        {
            background = true;
            try { state.Regions.pieces.Value.Piece(state.Tile.X, state.Tile.Z); }
            finally
            {
                background = false;
                // A tile may be let go again without a word, and can then be asked for once more.
                state.Regions.requested.TryRemove(state.Tile, out _);
            }
        }, (Regions: this, Tile: tile), false);
    }

    internal static IEnumerable<(int X, int Z)> TilesNear(double x, double z, double radius)
    {
        (int X, int Z) low = TileAt(x - radius - BlendHalfWidth, z - radius - BlendHalfWidth);
        (int X, int Z) high = TileAt(x + radius + BlendHalfWidth, z + radius + BlendHalfWidth);
        for (int tz = low.Z; tz <= high.Z; tz++)
        for (int tx = low.X; tx <= high.X; tx++)
            yield return (tx, tz);
    }

    /// <summary>
    /// Geography at a world position: the owning tile's, blended with its neighbours' across the band
    /// at tile edges, with the drainage network's rivers drawn over it.
    /// </summary>
    internal MapSample Sample(double x, double z)
    {
        MapSample blended = Blended(x, z);
        // A canyon is cut after the tiles and before the river, as the river is drawn after the tiles (#11227), its rim held
        // to the tiles' land beside it, so it is cut down into the land and never built up above it.
        MapCanyons canyons = Canyons;
        if (canyons.Any) blended = canyons.Cut(blended, x, z, LandBeside);
        // Every tile shapes the network's reaches identically, so the owning tile's share answers for all.
        MapSample shaped = RiverNear(x, z) is NearRiver river ? continent.Channel(blended, river) : blended;
        // The great river's still waters (#11426) are drawn after the rivers, each level taken from the land about it.
        return FloodplainWaters.Shape(shaped, x, z);
    }

    /// <summary>
    /// The canyon at a world position as the walked ground cuts it: its depth there held to the land beside it
    /// (<see cref="MapCanyons.Beside"/>), so what stands on its rims and walls meets the ground.
    /// </summary>
    internal CanyonInfluence? CanyonAt(double x, double z) => Canyons.At(x, z, LandBeside);

    /// <summary>The tiles' ground before canyons and rivers, read beside a canyon and about a floodplain water; off the map, no land.</summary>
    private double LandBeside(double x, double z) => continent.Contains(x, z) ? Blended(x, z).Elevation : double.NaN;

    /// <summary>The tiles' blended geography at a world position, before the network's rivers are drawn over it.</summary>
    internal MapSample Blended(double x, double z)
    {
        // The arrival's own country lies well inside the tile about it, so that tile alone answers there, with its reserve and its wet lowland.
        if ((x * x) + (z * z) < WorldMap.ArrivalReach * WorldMap.ArrivalReach) return Tile((0, 0)).Map.Broad(x, z) with { LakeSurface = continent.LakeLevelAt(x, z) };
        return WorldMap.Of(pieces.Value.WithoutRivers(x, z));
    }

    /// <summary>Whether a point lies in a canyon's reach or within <see cref="CanyonClearance"/> of it (#11271).</summary>
    private static bool NearCanyon(MapCanyons canyons, double x, double z)
    {
        if (canyons.At(x, z) is not null) return true;
        foreach ((double dx, double dz) in CanyonProbes)
            if (canyons.At(x + dx, z + dz) is not null) return true;
        return false;
    }

    /// <summary>How far past a canyon's reach the valley sides keep off (m): past where its rims read the land beside it.</summary>
    private const double CanyonClearance = 96;
    private static readonly (double, double)[] CanyonProbes =
        [(CanyonClearance, 0), (-CanyonClearance, 0), (0, CanyonClearance), (0, -CanyonClearance),
         (CanyonClearance * 0.7, CanyonClearance * 0.7), (-CanyonClearance * 0.7, CanyonClearance * 0.7), (CanyonClearance * 0.7, -CanyonClearance * 0.7), (-CanyonClearance * 0.7, -CanyonClearance * 0.7)];
}

/// <summary>One region tile (#9550) as a map of its own: its refined geography in tile-local metres, and the drainage network's reaches that cross it, in world metres.</summary>
internal sealed record RegionTile(WorldMap Map, Rivers Rivers);
