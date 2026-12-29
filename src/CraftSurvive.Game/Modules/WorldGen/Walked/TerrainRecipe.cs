using System.Numerics;
using CraftSurvive.Game.Modules.Content;
using CraftSurvive.Game.Modules.Terrain;
using RustyWorlds.Land;

namespace CraftSurvive.Game.Modules.WorldGen;

/// <summary>
/// The world generator: the material at every voxel, as a pure function of the generator
/// contract. It emits material facts and an unquantized height; TerrainDensity describes the
/// scalar field and the Engine reconstructs the admitted samples.
/// </summary>
internal sealed class TerrainRecipe : ITerrainColumns
{
    internal const double ExposedRockThreshold = 0.6;
    private readonly TerrainConfiguration configuration;
    private readonly ITerrainDraws draws;
    private readonly long radius;
    // The recipe's caches are read by the chunk workers as well as the update thread (#10907). A full one lets go of its oldest
    // quarter, not all of it (#10889 R10889-2): clearing one whole made the next plan sample the map again for every column of
    // the ring at once, a stall of tens of milliseconds wherever a walk went.
    private readonly SharedCache<(long X, long Z), TreeShape?> featureCells = new(GenerationConstants.FeatureCacheLimit);
    private readonly SharedCache<(long X, long Z), ColumnBand> columnBands = new(ColumnBandCacheLimit);

    /// <summary>
    /// A chunk column's band (<see cref="ChunkColumnBand"/>) and the top of its highest column's content: its ground, or a wall's
    /// top, as the content predicate reads them (#11390), or <see cref="long.MinValue"/> where no column lies in the world.
    /// </summary>
    private readonly record struct ColumnBand(long Minimum, long Maximum, long Top);

    /// <summary>
    /// Whether a chunk holds generated content, remembered: the answer is a pure function of the
    /// recipe, and residency asks it of every candidate on every plan (#9578).
    /// </summary>
    private readonly SharedCache<TerrainChunkAddress, bool> chunkContent = new(ChunkContentCacheLimit);
    private const int ChunkContentCacheLimit = 65_536;
    /// <summary>Chunks kept below a column's lowest surface, so its surface always has solid footing to mesh against.</summary>
    private const long BandFootingChunks = 1;
    private const int ColumnBandCacheLimit = 4096;
    private readonly PoiPlacement pois;
    private readonly CrossingPlacement crossings;

    /// <param name="townGround">
    /// The ground each town's plan lays (#11403, #11487), from the product's block library: what its grid's ground tiles are laid
    /// with and where its mill's wheel turns; without it every grid is yard and no town keeps a mill.
    /// </param>
    internal TerrainRecipe(TerrainConfiguration configuration, ITerrainDraws draws, WorldMap? map = null,
        Func<Settlement, TownGround?>? townGround = null)
    {
        this.configuration = configuration.Validate();
        // Farmland (#11428) clears the wild growth from its fields, lanes and, by half, its scrub.
        Forest = new Forest(FloraCatalog.Shared, configuration.Seed, (x, z) => FarmCleared(x, z));
        this.draws = draws ?? throw new ArgumentNullException(nameof(draws));
        Map = map ?? WorldMapGenerator.Generate(configuration);
        if (Map.Configuration != configuration) throw new ArgumentException("Terrain and map must share an identity.", nameof(map));
        radius = configuration.Size / 2;
        regions = Map.Scale.Continental ? MapRegions.For(Map) : null;
        design = ContinentDesign.For(configuration.Size);
        // Every walked town and village (#11452), indexed by where its pad reaches.
        towns = new(() => new TownIndex(Settlements.Walking(Map), townGround), LazyThreadSafetyMode.ExecutionAndPublication);
        // The trails (#11454) on a designed continent; laid with its settled land, on arrival (MapRegions.PrepareArrival).
        trails = new(() => regions is null ? null : SettledLand.Country(Map).Paths, LazyThreadSafetyMode.ExecutionAndPublication);
        // The farm fields (#11428) about the settlements; their farmland is laid with the settled land, on arrival.
        farmFields = new(() => regions is null || Farmland.For(Map) is not Farmland farmland ? null
            : new FarmFields(farmland, configuration.Seed, (x, z) => ContinuousHeightAt((long)Math.Floor(x), (long)Math.Floor(z)), Geography, Map.Sample),
            LazyThreadSafetyMode.ExecutionAndPublication);
        settlementSeats = new(() =>
        {
            List<(double X, double Z)> seats = [];
            foreach (Settlement settlement in Settlements.For(Map)) seats.Add((settlement.X, settlement.Z));
            if (FrontierBound.For(Map) is FrontierBound bound)
            {
                foreach (PlacedSite site in bound.Sites) seats.Add((site.X, site.Z));
            }

            return [.. seats];
        }, LazyThreadSafetyMode.ExecutionAndPublication);
        // The canyons (#11249) only on a continent, whose regions cut them; read when a system is first built.
        // The plan reads the ground and water before the karst it stamps on them (#11331).
        underground = new(() => new PlannedUnderground(Map, (x, z) => BaseContinuousHeightAt((long)Math.Floor(x), (long)Math.Floor(z)), regions is null ? null : () => regions.Canyons,
            regions is null ? null : () => regions.Drainage.RuinPlan.Cities, () => UndergroundWater, (x, z) => ContinuousHeightAt((long)Math.Floor(x), (long)Math.Floor(z))),
            LazyThreadSafetyMode.ExecutionAndPublication);
        pois = new PoiPlacement(configuration.Contract, draws, this, radius, (cellX, cellZ) => Underground.MouthsIn(cellX, cellZ),
            (cellX, cellZ) => Underground.SpringsIn(cellX, cellZ));
        crossings = new CrossingPlacement(configuration.Contract, draws, this, radius);
        caves = new CaveUnderground(() => Underground);
    }

    private readonly CaveUnderground caves;
    private readonly Lazy<PlannedUnderground> underground;

    /// <summary>
    /// The walked world's water as the underground plan reads it (#11330): the water standing over a point, and on a continent
    /// the drainage's river nodes, its reaches' running water and its streams' sinks. The authoring tools hand a planner of their own the same reading.
    /// </summary>
    internal UndergroundWater UndergroundWater => new(
        (x, z) => WaterRules.Surface(BaseGeography(Math.Floor(x), Math.Floor(z))),
        regions is null ? null : (x, z, reach) => regions.Drainage.RiverNodesWithin(x, z, reach),
        regions is null ? null : (reach, x, z) => regions.Drainage.RunningWaterNear(reach, x, z),
        regions is null ? null : () => [.. Enumerable.Range(0, regions.Drainage.Sinks.Count).Select(regions.Drainage.SinkAt)],
        regions is null ? null : () => regions.Drainage);

    /// <summary>The world's natural caves, from the underground plan (#11220): its mouths and boxes.</summary>
    internal PlannedUnderground Underground => underground.Value;

    /// <summary>The caves under the world (#10889): every cave mouth's tendril, and the caves generated so far, read into the chunks.</summary>
    internal CaveUnderground Caves => caves;

    /// <summary>The versioned identity every feature draw is keyed from.</summary>
    internal TerrainGeneratorContract Contract => configuration.Contract;

    /// <summary>Where this world's crossings are, for the pass that walks over water.</summary>
    internal CrossingPlacement Crossings => crossings;

    /// <summary>Where this world's places are, for the pass that records finding them.</summary>
    internal PoiPlacement Placement => pois;

    /// <summary>The recipe as the column source placement reads, so callers need no cast.</summary>
    internal ITerrainColumns Columns => this;

    internal TerrainConfiguration Configuration => configuration;

    /// <summary>Where the forests stand and what grows in them (#10032).</summary>
    internal Forest Forest { get; }

    /// <summary>Each tree owns one cell this many metres square (#10032: crowns touch in a closed forest).</summary>
    internal int TreeCellMetres => GenerationConstants.TreeCellSize;
    internal int TreeCacheCells => featureCells.Count;
    internal int TreeCacheClears => featureCells.Trims;

    internal WorldMap Map { get; }

    /// <summary>A continent's region tiles, which walking terrain samples instead of the kilometre lattice (#9551).</summary>
    internal MapRegions? Regions => regions;

    private readonly MapRegions? regions;

    /// <summary>
    /// Geography at a world point: a continent's region tiles, or a regional world's one map, with a river's water lowered with
    /// its ground where a doline takes it (#11331), so a stream runs down into its sink.
    /// </summary>
    internal MapSample Geography(double x, double z)
    {
        MapSample sample = BaseGeography(x, z);
        if (sample.InRiver && Underground.DolineDrop(x, z) is double drop and > 0) sample = sample with { RiverSurface = sample.RiverSurface - drop };
        return sample;
    }

    /// <summary>
    /// Geography before the karst (#11331): what the underground plan reads, since the karst on the surface comes from the plan.
    /// </summary>
    internal MapSample BaseGeography(double x, double z) => regions?.Sample(x, z) ?? Map.Sample(x, z);

    private const long MinimumMaterialYValue = -GenerationConstants.TerrainDepth;

    internal long MinimumMaterialY => MinimumMaterialYValue;

    internal long MaximumMaterialY => (long)(MapScale.For(configuration.Size).MaximumElevation + WorldMap.LocalReliefLimit)
        + Math.Max(GenerationConstants.TerrainHeadroom, GenerationConstants.WorldWallRise);

    internal ushort MaterialAt(VoxelAddress address) => MaterialAt(address, ColumnAt(address.X, address.Z));

    // Height and slope depend on x/z only. Dense chunk generation evaluates
    // them once per column, while individual voxel queries share the same rules.
    internal TerrainColumn ColumnAt(long x, long z)
    {
        if (x < -radius || x > radius || z < -radius || z > radius) return default;
        (long surface, double waterSurface, MapSample geography) = Ground(x, z);
        return new TerrainColumn(surface, CardinalSlope(x, z, surface), waterSurface, geography);
    }

    /// <summary>
    /// The one thing site placement needs from the recipe: the ground and its slope.
    /// Explicit, so the recipe's own column query stays internal to the product.
    /// </summary>
    TerrainColumn ITerrainColumns.ColumnAt(long x, long z) => ColumnAt(x, z);

    /// <summary>The column's ground and water alone, as <see cref="ColumnAt"/> has them, without its slope (#11126).</summary>
    (long Surface, long WaterTop) ITerrainColumns.WaterAt(long x, long z)
    {
        if (x < -radius || x > radius || z < -radius || z > radius)
        {
            TerrainColumn outside = default;
            return (outside.Surface, outside.WaterTop);
        }

        (long surface, double waterSurface, _) = Ground(x, z);
        return (surface, new TerrainColumn(surface, 0, waterSurface).WaterTop);
    }

    bool ITerrainColumns.InTown(long x, long z) => InTown(x, z);

    PoiContext ITerrainColumns.PoiContextAt(long x, long z)
    {
        double normX = x / (double)radius, normZ = z / (double)radius;
        if (design is not null && design.BeyondFrontier(normX, normZ))
        {
            return new PoiContext(MapBiome.Sea, 0, double.PositiveInfinity, BeyondFrontier: true, InNeck: false);
        }

        bool inNeck = design is not null && design.InNeck(normX, normZ);
        MapSample geography = Geography(x, z);
        double nearestSq = double.PositiveInfinity;
        foreach ((double sx, double sz) in settlementSeats.Value)
        {
            double dx = x - sx, dz = z - sz;
            double d2 = (dx * dx) + (dz * dz);
            if (d2 < nearestSq) nearestSq = d2;
        }

        double settlementDistance = double.IsPositiveInfinity(nearestSq) ? double.PositiveInfinity : Math.Sqrt(nearestSq);
        bool buried = regions is not null && regions.Drainage.BuriedCityAt(x, z) is not null;
        return new PoiContext(WorldMap.Biome(geography), geography.Rock, settlementDistance, BeyondFrontier: false, InNeck: inNeck, geography.CanyonDepth, buried);
    }

    CrossingContext ITerrainColumns.CrossingContextAt(long x, long z)
    {
        double normX = x / (double)radius, normZ = z / (double)radius;
        if (design is not null && design.BeyondFrontier(normX, normZ))
        {
            return new CrossingContext(double.PositiveInfinity, BeyondFrontier: true, InNeck: false, OpenSea: false);
        }

        if (FrontierBound.For(Map) is FrontierBound bound && bound.SeaMetres(x, z) > FrontierBound.OpenSeaMetres)
        {
            return new CrossingContext(double.PositiveInfinity, BeyondFrontier: false, InNeck: false, OpenSea: true);
        }

        bool inNeck = design is not null && design.InNeck(normX, normZ);
        double nearestSq = double.PositiveInfinity;
        foreach ((double sx, double sz) in settlementSeats.Value)
        {
            double dx = x - sx, dz = z - sz;
            double d2 = (dx * dx) + (dz * dz);
            if (d2 < nearestSq) nearestSq = d2;
        }

        double settlementDistance = double.IsPositiveInfinity(nearestSq) ? double.PositiveInfinity : Math.Sqrt(nearestSq);
        return new CrossingContext(settlementDistance, BeyondFrontier: false, InNeck: inNeck, OpenSea: false);
    }

    CanyonInfluence? ITerrainColumns.CanyonAt(double x, double z) => regions is null ? null : regions.CanyonAt(x, z);

    /// <summary>Whether <paramref name="x"/>, <paramref name="z"/> lies in a canyon and whether that canyon is a ruin canyon.</summary>
    internal (bool InCanyon, bool IsRuin) CanyonKindAt(double x, double z)
    {
        if (regions?.CanyonAt(x, z) is not CanyonInfluence ci)
            return (false, false);
        IReadOnlyList<Canyon> canyons = regions.Canyons.Canyons;
        bool isRuin = ci.Canyon >= 0 && ci.Canyon < canyons.Count && canyons[ci.Canyon].Source == CanyonSource.Ruin;
        return (true, isRuin);
    }

    IReadOnlyList<RiverCrossingCandidate>? ITerrainColumns.RiverCandidatesInCell(long cellX, long cellZ)
    {
        if (regions is null)
        {
            return null;
        }

        MapDrainage drainage = regions.Drainage;
        long cell = PoiConstants.CellSize;
        double minX = cellX * cell, maxX = minX + cell;
        double minZ = cellZ * cell, maxZ = minZ + cell;
        double innerMinX = minX + CrossingDistribution.CellEdgeMargin, innerMaxX = maxX - CrossingDistribution.CellEdgeMargin;
        double innerMinZ = minZ + CrossingDistribution.CellEdgeMargin, innerMaxZ = maxZ - CrossingDistribution.CellEdgeMargin;

        IReadOnlyCollection<int> reachIds = drainage.ReachesWithin(minX, minZ, maxX, maxZ);
        if (reachIds.Count == 0)
        {
            return null;
        }

        List<RiverCrossingCandidate>? candidates = null;
        foreach (int reachId in reachIds)
        {
            Reach meta = drainage.Network.Reaches[reachId];
            if (meta.Flow < CrossingDistribution.MinimumFlow || meta.Class >= Navigability.Boat)
            {
                continue;
            }

            if (!shapedReaches.TryGetValue(reachId, out RiverPoint[]? points))
            {
                points = drainage.Shaped(reachId);
                shapedReaches.Set(reachId, points);
            }

            if (points.Length < 2)
            {
                continue;
            }

            for (int k = 0; k < points.Length; k++)
            {
                RiverPoint pt = points[k];
                // No crossing over a bed whose stream has sunk, or where it dwindles (#11330).
                if (pt.Wet < KarstStreams.WetFull)
                {
                    continue;
                }

                if (pt.X < innerMinX || pt.X > innerMaxX || pt.Z < innerMinZ || pt.Z > innerMaxZ)
                {
                    continue;
                }

                int prev = Math.Max(0, k - 1), next = Math.Min(points.Length - 1, k + 1);
                double dx = points[next].X - points[prev].X;
                double dz = points[next].Z - points[prev].Z;
                double len = double.Hypot(dx, dz);
                if (len < 1e-6)
                {
                    continue;
                }

                bool inLake = Map.LakeAt(pt.X, pt.Z) is not null;
                (candidates ??= []).Add(new RiverCrossingCandidate(
                    pt.X, pt.Z, dx / len, dz / len, pt.HalfWidth, pt.Surface, meta.Flow, meta.Class, inLake));
            }
        }

        return candidates;
    }

    /// <summary>
    /// Samples every column and continuous height of a chunk in one pass (#11179): evaluates ground once per
    /// interior column and once along its four one-cell halo edges (320 evaluations instead of 1,536 for a
    /// 16x16 chunk), computing exact cardinal slopes from the shared surface buffer.
    /// </summary>
    internal (TerrainColumn[] Columns, double[] Heights) SampleChunkColumns(VoxelAddress origin, int edge)
    {
        TerrainColumn[] columns = new TerrainColumn[edge * edge];
        double[] heights = new double[edge * edge];
        int stride = edge + 2;
        Span<long> surfaces = stride * stride <= 1024 ? stackalloc long[stride * stride] : new long[stride * stride];
        for (int z = 0; z < edge; z++)
        {
            long wz = origin.Z + z;
            int row = z * edge;
            int surfaceRow = (z + 1) * stride;
            for (int x = 0; x < edge; x++)
            {
                long wx = origin.X + x;
                (double continuous, long surface, double waterSurface, MapSample geography) = GroundFull(wx, wz);
                heights[row + x] = continuous;
                surfaces[surfaceRow + x + 1] = surface;
                columns[row + x] = wx < -radius || wx > radius || wz < -radius || wz > radius
                    ? default
                    : new TerrainColumn(surface, 0, waterSurface, geography);
            }
        }

        // Four halo edges for cardinal slopes (matching CardinalSlope -> TerrainSurface, which samples Ground directly).
        for (int i = 0; i < edge; i++)
        {
            surfaces[i + 1] = GroundFull(origin.X + i, origin.Z - 1).Surface;
            surfaces[((edge + 1) * stride) + i + 1] = GroundFull(origin.X + i, origin.Z + edge).Surface;
            surfaces[(i + 1) * stride] = GroundFull(origin.X - 1, origin.Z + i).Surface;
            surfaces[((i + 1) * stride) + edge + 1] = GroundFull(origin.X + edge, origin.Z + i).Surface;
        }

        for (int z = 0; z < edge; z++)
        {
            long wz = origin.Z + z;
            if (wz < -radius || wz > radius) continue;
            int row = z * edge;
            int surfaceRow = (z + 1) * stride;
            for (int x = 0; x < edge; x++)
            {
                long wx = origin.X + x;
                if (wx < -radius || wx > radius) continue;
                int s = surfaceRow + x + 1;
                long top = surfaces[s];
                long slope = Math.Max(
                    Math.Max(Math.Abs(top - surfaces[s - 1]), Math.Abs(top - surfaces[s + 1])),
                    Math.Max(Math.Abs(top - surfaces[s - stride]), Math.Abs(top - surfaces[s + stride])));
                columns[row + x] = columns[row + x] with { Slope = slope };
            }
        }

        return (columns, heights);
    }

    /// <summary>One column's ground and continuous height in a single sampling pass (#11179), for edit patching.</summary>
    internal (TerrainColumn Column, double Height) ColumnAndHeightAt(long x, long z)
    {
        (double continuous, long surface, double waterSurface, MapSample geography) = GroundFull(x, z);
        TerrainColumn column = x < -radius || x > radius || z < -radius || z > radius
            ? default
            : new TerrainColumn(surface, CardinalSlope(x, z, surface), waterSurface, geography);
        return (column, continuous);
    }

    /// <summary>
    /// Pre-gathered feature sets whose bounds overlap one chunk (#11179), so the 16^3 voxel loop skips
    /// empty structure/cave/tree passes with zero per-voxel cache lookups. Crossings are meshes (#11186).
    /// </summary>
    internal readonly struct ChunkFeatures
    {
        internal PoiSite[] Pois { get; }
        internal CavePlacement[] Caves { get; }
        private readonly TreeShape?[] trees;
        private readonly long treeOriginX;
        private readonly long treeOriginZ;
        private readonly int treeSideX;

        internal ChunkFeatures(PoiSite[] pois, CavePlacement[] caves, TreeShape?[] trees, long treeOriginX, long treeOriginZ, int treeSideX)
        {
            Pois = pois;
            Caves = caves;
            this.trees = trees;
            this.treeOriginX = treeOriginX;
            this.treeOriginZ = treeOriginZ;
            this.treeSideX = treeSideX;
        }

        internal bool HasTrees => trees.Length > 0;

        internal bool TryGetTree(long anchorX, long anchorZ, out TreeShape tree)
        {
            int index = (int)(((anchorZ - treeOriginZ) * treeSideX) + (anchorX - treeOriginX));
            if ((uint)index < (uint)trees.Length && trees[index] is TreeShape found)
            {
                tree = found;
                return true;
            }

            tree = default;
            return false;
        }
    }

    internal ChunkFeatures PrepareChunkFeatures(TerrainChunkAddress address)
    {
        long edge = TerrainConstants.ChunkEdgeLength;
        long x0 = address.X * edge, y0 = address.Y * edge, z0 = address.Z * edge;
        long x1 = x0 + edge - 1, y1 = y0 + edge - 1, z1 = z0 + edge - 1;

        long cell = PoiConstants.CellSize;
        long poiReach = PoiConstants.MaximumStructureReach;
        long firstPoiX = GridMath.FloorDivide(x0 - poiReach, cell), lastPoiX = GridMath.FloorDivide(x1 + poiReach, cell);
        long firstPoiZ = GridMath.FloorDivide(z0 - poiReach, cell), lastPoiZ = GridMath.FloorDivide(z1 + poiReach, cell);
        List<PoiSite>? overlappingPois = null;
        for (long anchorX = firstPoiX; anchorX <= lastPoiX; anchorX++)
        for (long anchorZ = firstPoiZ; anchorZ <= lastPoiZ; anchorZ++)
        {
            foreach (PoiSite site in pois.SitesAt(anchorX, anchorZ))
            {
                if (site.X + poiReach >= x0 && site.X - poiReach <= x1
                    && site.Z + poiReach >= z0 && site.Z - poiReach <= z1
                    && site.Ground + PoiConstants.MaximumStructureHeight >= y0
                    && site.Ground - PoiConstants.MaximumCarveDepth <= y1)
                {
                    (overlappingPois ??= []).Add(site);
                }
            }
        }

        CavePlacement[] columnCaves = caves.NearChunkColumn(address.X, address.Z);
        CavePlacement[] overlappingCaves = [];
        if (columnCaves.Length > 0)
        {
            List<CavePlacement>? filtered = null;
            foreach (CavePlacement cave in columnCaves)
            {
                if (caves.AffectsChunk(cave, address))
                {
                    (filtered ??= []).Add(cave);
                }
            }

            if (filtered is not null) overlappingCaves = [.. filtered];
        }

        long treeCell = TreeCellMetres;
        long firstTreeX = GridMath.FloorDivide(x0, treeCell), lastTreeX = GridMath.FloorDivide(x1, treeCell);
        long firstTreeZ = GridMath.FloorDivide(z0, treeCell), lastTreeZ = GridMath.FloorDivide(z1, treeCell);
        int treeSideX = (int)(lastTreeX - firstTreeX + 1);
        int treeSideZ = (int)(lastTreeZ - firstTreeZ + 1);
        TreeShape?[]? overlappingTrees = null;
        for (long tz = firstTreeZ; tz <= lastTreeZ; tz++)
        for (long tx = firstTreeX; tx <= lastTreeX; tx++)
        {
            if (TreeAt(tx, tz) is TreeShape tree
                && tree.GroundY <= y1 && tree.GroundY + GenerationConstants.TreeCoreHeight - 1 >= y0)
            {
                overlappingTrees ??= new TreeShape?[treeSideX * treeSideZ];
                overlappingTrees[((tz - firstTreeZ) * treeSideX) + (tx - firstTreeX)] = tree;
            }
        }

        return new ChunkFeatures(
            overlappingPois is null ? [] : [.. overlappingPois],
            overlappingCaves,
            overlappingTrees ?? [],
            firstTreeX,
            firstTreeZ,
            treeSideX);
    }

    internal ushort GeneratedAt(VoxelAddress address, TerrainColumn column, double height, in ChunkFeatures features, out float? magnitude)
    {
        if (features.Caves.Length > 0 && caves.InCave(address, column.Surface, features.Caves, out ushort inside, out float within))
        {
            magnitude = within;
            return inside;
        }

        ushort material = SurfaceMaterialAt(address, column, in features);
        if (features.Caves.Length > 0 && caves.At(address, column.Surface, height, material, features.Caves) is (ushort underground, float distance))
        {
            magnitude = distance;
            return underground;
        }

        magnitude = null;
        return material;
    }

    private ushort SurfaceMaterialAt(VoxelAddress address, TerrainColumn column, in ChunkFeatures features)
    {
        ushort material = BaseMaterialAt(address, column, in features);
        if (features.Pois.Length > 0)
        {
            PoiVoxel poi = PoiVoxel.None;
            foreach (PoiSite site in features.Pois)
            {
                if (PoiStructures.MaterialAt(site, address.X, address.Y, address.Z) is { IsNone: false } voxel)
                {
                    poi = voxel;
                    break;
                }
            }

            material = StructurePasses.ApplySite(material, poi, address.Y, column);
        }

        return material;
    }

    private ushort BaseMaterialAt(VoxelAddress address, TerrainColumn column, in ChunkFeatures features)
    {
        if (address.X < -radius || address.X > radius || address.Z < -radius || address.Z > radius)
        {
            return TerrainConstants.EmptyMaterial;
        }

        if (IsWorldFloor(address.Y) || IsWorldWall(address.X, address.Z, address.Y, column))
        {
            return (ushort)BlockId.Bedrock;
        }

        ushort material = NaturalMaterialAt(address, column);
        if (material == TerrainConstants.EmptyMaterial && features.HasTrees)
        {
            long cell = TreeCellMetres;
            long anchorX = GridMath.FloorDivide(address.X, cell);
            long anchorZ = GridMath.FloorDivide(address.Z, cell);
            if (features.TryGetTree(anchorX, anchorZ, out TreeShape tree)
                && address.X == (anchorX * cell) + tree.OffsetX && address.Z == (anchorZ * cell) + tree.OffsetZ
                && address.Y >= tree.GroundY && address.Y < tree.GroundY + GenerationConstants.TreeCoreHeight)
            {
                return (ushort)BlockId.TreeCore;
            }
        }

        return material;
    }

    internal ushort MaterialAt(VoxelAddress address, TerrainColumn column)
    {
        // Structures answer last, because they are the one pass that may take material away
        // and the only pass that may pave the course it stands on. Crossings come after sites
        // for the same reason sites come after the ground: a bridge is built over water, and
        // water is what the ground pass leaves behind.
        if (caves.InCave(address, column.Surface, out ushort inside, out _))
        {
            return inside;
        }

        ushort material = SurfaceMaterialAt(address, column);
        // Underground last (#10889): a cave mouth's tendril takes away what the passes above left, and an admitted cave's
        // box below its seal is the cave's own.
        return caves.At(address, column.Surface, column.Surface, material) is (ushort underground, _) ? underground : material;
    }

    /// <summary>
    /// A voxel's generated material and, where a tendril or a cave reaches it, its density magnitude (#10889): the
    /// chunk generator's one question, so a cave's smooth walls are not the height field's.
    /// </summary>
    internal ushort GeneratedAt(VoxelAddress address, TerrainColumn column, double height, out float? magnitude)
    {
        // Deep in an admitted cave's box the cave answers alone.
        if (caves.InCave(address, column.Surface, out ushort inside, out float within))
        {
            magnitude = within;
            return inside;
        }

        ushort material = SurfaceMaterialAt(address, column);
        if (caves.At(address, column.Surface, height, material) is (ushort underground, float distance))
        {
            magnitude = distance;
            return underground;
        }

        magnitude = null;
        return material;
    }

    /// <summary>The overworld's own voxel, before anything underground: the ground and the places' voxel cuts/lamp (crossings are meshes, #11186).</summary>
    private ushort SurfaceMaterialAt(VoxelAddress address, TerrainColumn column)
    {
        ushort material = BaseMaterialAt(address, column);
        return StructurePasses.ApplySite(material, PoiAt(address.X, address.Y, address.Z), address.Y, column);
    }

    /// <summary>
    /// The world without its structures: bounds, floor, border wall, natural material,
    /// water, and the surface features. It is split out because the chunk-content
    /// predicate has to know what the structure pass *changed*, and the only honest way
    /// to answer that is to compare this against what <see cref="MaterialAt"/> produces
    /// for the same voxel.
    /// </summary>
    private ushort BaseMaterialAt(VoxelAddress address, TerrainColumn column)
    {
        if (address.X < -radius || address.X > radius || address.Z < -radius || address.Z > radius)
        {
            return TerrainConstants.EmptyMaterial;
        }

        if (IsWorldFloor(address.Y) || IsWorldWall(address.X, address.Z, address.Y, column))
        {
            return (ushort)BlockId.Bedrock;
        }

        ushort material = NaturalMaterialAt(address, column);

        // Water is not voxels (#9877): the air over a submerged column stays air, and the water
        // surfaces, the swim volume and every view read where water stands from WaterRules.

        // Features only fill air, so they never displace terrain: a canopy that
        // meets a slope loses to the slope rather than leaving a floating leaf. Where trees grow at all is
        // the forest's decision (#10032), dry and cold country included.
        if (material == TerrainConstants.EmptyMaterial)
        {
            material = FeatureMaterialAt(address.X, address.Y, address.Z);
        }

        return material;
    }

    /// <summary>The world's floor: bedrock under everything, at the stated depth.</summary>
    private static bool IsWorldFloor(long y) => y < MinimumMaterialYValue + GenerationConstants.WorldFloorThickness;

    /// <summary>
    /// The world's border wall. It stands at this world's own extent edge on all four sides up
    /// to a stated height above the column's ground (or water), so the finite world has an
    /// authored edge rather than a void the player can walk into.
    /// </summary>
    private bool IsWorldWall(long x, long z, long y, TerrainColumn column) =>
        y >= MinimumMaterialYValue && y <= WallTop(column) && IsWallColumn(x, z);

    /// <summary>The highest cell any part of which lies under a water surface.</summary>
    private static long CellUnder(double surface) => (long)Math.Ceiling(surface) - 1;

    private static long WallTop(TerrainColumn column) =>
        Math.Max(column.Surface, column.WaterTop) + GenerationConstants.WorldWallRise;

    private bool IsWallColumn(long x, long z)
    {
        long limit = radius;
        long inner = limit - GenerationConstants.WorldWallThickness;
        bool onEdge = x <= -inner || x >= inner || z <= -inner || z >= inner;
        bool inside = x >= -limit && x <= limit && z >= -limit && z <= limit;
        return onEdge && inside;
    }

    /// <summary>
    /// What a ruin canyon's wall layer is drawn as (#11248), in the overworld's own ground layers: pale worn stone (gravel's
    /// frost-stone) for the masonry band, pale silt (sand) and dark ash (burnt ground's charred layer) in turn for the fill's
    /// bands, unlike the ochre country rock below. Earth would draw as grass. Burn scars track only the ground they burnt, so
    /// a wall's ash is left as it is.
    /// </summary>
    internal static ushort RuinWallMaterial(int layer) => layer == CanyonProfile.MasonryLayer
        ? (ushort)BlockId.Gravel
        : (layer - CanyonProfile.FirstFillLayer) % 2 == 0 ? (ushort)BlockId.Sand : (ushort)BlockId.BurntGround;

    /// <summary>The bedded rock a canyon's wall is cut through (#11288): limestone's, or sandstone's for any other layered rock.</summary>
    internal static BlockId BeddedRock(MapSample geography) =>
        geography.CanyonRock == RockKind.Limestone ? BlockId.BeddedLimestone : BlockId.BeddedSandstone;

    /// <summary>A canyon ledge's cover, by a noise this many metres across (#11288): most of it bare rock, then dust, then a plant patch.</summary>
    private const int LedgeCoverScale = 5;
    private const double LedgeDustFrom = 0.52, LedgePlantsFrom = 0.74;
    private const ulong LedgeCoverSalt = 0x11288_1ED6E5UL;

    /// <summary>
    /// What a canyon's wall is made of (#11288): bedded rock, but on a ledge's level top (a bench, Rock 0) bare rock, the
    /// beds' fallen dust (sand) or now and then a patch of what the climate grows, so a ledge carries sparse plants rather
    /// than a strip of turf. Snow lies on frozen ledges.
    /// </summary>
    internal BlockId CanyonWallMaterial(long x, long z, long depthFromSurface, long slope, MapSample geography)
    {
        BlockId rock = BeddedRock(geography);
        if (depthFromSurface != 0 || geography.Rock >= ExposedRockThreshold || slope > GenerationConstants.TopsoilSlopeMaximum) return rock;
        if (WorldMap.Frozen(geography)) return BlockId.Snow;
        double cover = ValueNoise(Contract.Seed ^ LedgeCoverSalt, x, z, LedgeCoverScale);
        return cover >= LedgePlantsFrom ? Topsoil(x, z, geography) : cover >= LedgeDustFrom ? BlockId.Sand : rock;
    }

    private ushort NaturalMaterialAt(VoxelAddress address, TerrainColumn column)
    {
        long top = column.Surface;
        if (address.Y < MinimumMaterialY || address.Y > top)
        {
            return TerrainConstants.EmptyMaterial;
        }

        long slope = column.Slope;
        MapSample geography = column.Geography;
        // A town's ground (#9895, #11403, #11423): its streets paved, its lanes, yards and gardens trodden earth (where no grass,
        // flowers or stones grow), its grass the country's topsoil, each over dirt; a tile its plan leaves natural is the country's own.
        if (TownTop(address.X, address.Z, geography) is BlockId town)
            return address.Y == top ? (ushort)town : TerrainConstants.DirtMaterial;
        // A ruin canyon's wall (#11248): the buried city's old ground as a band of pale masonry, the burial fill above it in bands.
        if (geography.RuinLayer > 0) return RuinWallMaterial(geography.RuinLayer);
        // A canyon's wall (#11288): bedded rock, its ledges' tops dust and a few plants over the rock.
        if (geography.CanyonWall > 0) return (ushort)CanyonWallMaterial(address.X, address.Z, top - address.Y, slope, geography);
        // A collapse's wall (#11331) is the cave's own rock, as the cave's shaft below it is, so the pit shows one rock top to floor.
        if (slope > GenerationConstants.SubsoilSlopeMaximum && Underground.OnOpeningWall(address.X, address.Z)) return (ushort)BlockId.CaveLimestone;
        // Steep and resistant ground is bare stone; submerged ground is a sand bed.
        if (geography.Rock >= ExposedRockThreshold)
            return TerrainConstants.StoneMaterial;
        if (top <= column.WaterTop && top - address.Y <= GenerationConstants.SubsoilDepthMaximum)
            return (ushort)BlockId.Sand;
        if (slope <= GenerationConstants.TopsoilSlopeMaximum)
        {
            if (WorldMap.Frozen(geography)) return (ushort)BlockId.Snow;
            if (Soils.DeepDesert(geography)) return (ushort)BlockId.Sand;
        }
        long depthFromSurface = top - address.Y;
        // A spring's runnel (#11352) runs over a sand bed, as a stream's does, where no grass grows over its water.
        if (depthFromSurface <= 1 && Underground.OnSpringBed(address.X, address.Z)) return (ushort)BlockId.Sand;
        if (depthFromSurface == 0 && slope <= GenerationConstants.TopsoilSlopeMaximum)
        {
            // A trail treads its topsoil to earth (#11454).
            return (ushort)(Worked(address.X, address.Z) ? BlockId.TrodEarth : Topsoil(address.X, address.Z, geography));
        }

        // Frozen ground has no soil: too steep for snow, it is bare stone (#10629).
        return depthFromSurface <= GenerationConstants.SubsoilDepthMaximum
            && slope <= GenerationConstants.SubsoilSlopeMaximum
            && !WorldMap.Frozen(geography)
            ? TerrainConstants.DirtMaterial
            : TerrainConstants.StoneMaterial;
    }

    /// <summary>
    /// The structure voxel at one position, asked of whichever of the nine anchor cells around
    /// this one owns a site covering it. Each cell decides for itself from its own coordinates
    /// and the contract, so two chunks that share a structure agree about it without
    /// communicating and without an order.
    /// </summary>
    private PoiVoxel PoiAt(long x, long y, long z) =>
        FirstInNeighbourhood<PoiVoxel>(x, z, PoiConstants.CellSize, (anchorX, anchorZ) =>
            pois.SitesAt(anchorX, anchorZ).Select(site => PoiStructures.MaterialAt(site, x, y, z)).Cast<PoiVoxel?>()
                .FirstOrDefault(voxel => voxel is { IsNone: false })) ?? PoiVoxel.None;

    /// <summary>How far beyond a place's own reach trees stay away (metres), so a canopy does not hide it.</summary>
    private const long PlaceTreeClearance = 4;

    /// <summary>Whether a column is within a place's footprint or its clearance (#9992).</summary>
    private bool OnPlace(long x, long z)
    {
        long cell = PoiConstants.CellSize, reach = PoiConstants.MaximumStructureReach + PlaceTreeClearance;
        long cellX = GridMath.FloorDivide(x, cell), cellZ = GridMath.FloorDivide(z, cell);
        for (long anchorX = cellX - 1; anchorX <= cellX + 1; anchorX++)
        {
            for (long anchorZ = cellZ - 1; anchorZ <= cellZ + 1; anchorZ++)
            {
                if (pois.SitesAt(anchorX, anchorZ).Any(site => Math.Abs(x - site.X) <= reach && Math.Abs(z - site.Z) <= reach))
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>Whether a column is within a crossing bridge's deck/ramp clearance (#11186), so trees do not grow through bridges.</summary>
    private bool OnCrossing(long x, long z)
    {
        long cell = PoiConstants.CellSize;
        long cellX = GridMath.FloorDivide(x, cell), cellZ = GridMath.FloorDivide(z, cell);
        for (long anchorX = cellX - 1; anchorX <= cellX + 1; anchorX++)
        {
            for (long anchorZ = cellZ - 1; anchorZ <= cellZ + 1; anchorZ++)
            {
                if (crossings.SiteAt(anchorX, anchorZ) is not CrossingSite site) continue;
                double deckTop = site.DeckY + CrossingLayout.GroundTopOffset;
                double maxRamp = Math.Max(
                    CrossingLayout.RampRunFor(deckTop, site.EffectiveNearBankY + CrossingLayout.GroundTopOffset),
                    CrossingLayout.RampRunFor(deckTop, site.EffectiveFarBankY + CrossingLayout.GroundTopOffset));
                long pad = (long)Math.Ceiling(maxRamp + CrossingLayout.StoneDeckWidth);
                if (x >= Math.Min(site.FromX, site.ToX) - pad && x <= Math.Max(site.FromX, site.ToX) + pad
                    && z >= Math.Min(site.FromZ, site.ToZ) - pad && z <= Math.Max(site.FromZ, site.ToZ) + pad)
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>
    /// The first answer from the nine anchor cells of a lattice around a column: its own cell
    /// and the eight that touch it. Every anchored pass - trees, sites, crossings - reaches at
    /// most one cell beyond its anchor, so these nine are all that can cover the column.
    /// </summary>
    private static T? FirstInNeighbourhood<T>(long x, long z, long cellSize, Func<long, long, T?> probe)
        where T : struct
    {
        long cellX = GridMath.FloorDivide(x, cellSize);
        long cellZ = GridMath.FloorDivide(z, cellSize);
        for (long anchorX = cellX - 1; anchorX <= cellX + 1; anchorX++)
        {
            for (long anchorZ = cellZ - 1; anchorZ <= cellZ + 1; anchorZ++)
            {
                if (probe(anchorX, anchorZ) is T found)
                {
                    return found;
                }
            }
        }

        return null;
    }

    private long TerrainSurface(long x, long z) => Ground(x, z).Surface;

    /// <summary>The rounded surface, the water surface over it (<see cref="WaterRules"/>), and the geography both came from.</summary>
    private (long Surface, double WaterSurface, MapSample Geography) Ground(long x, long z)
    {
        (_, long surface, double waterSurface, MapSample geography) = GroundFull(x, z);
        return (surface, waterSurface, geography);
    }

    private (double Continuous, long Surface, double WaterSurface, MapSample Geography) GroundFull(long x, long z)
    {
        MapSample geography = Geography(x, z);
        double continuous = ContinuousHeight(geography, x, z);
        long surface = (long)Math.Round(continuous, MidpointRounding.AwayFromZero);
        return (continuous, surface, WaterRules.Surface(geography), geography);
    }

    /// <summary>The generated surface height at a column, for callers that must reason about the world.</summary>
    internal long SurfaceAt(long x, long z) => TerrainSurface(x, z);

    /// <summary>The highest cell under water over a column (<see cref="TerrainColumn.WaterTop"/>), without computing slope (#11179).</summary>
    internal long WaterTopAt(long x, long z) => ((ITerrainColumns)this).WaterAt(x, z).WaterTop;

    /// <summary>The water surface over a column, in fractional metres: the sea, a river's surface or a lake's level.</summary>
    internal double WaterSurfaceAt(long x, long z) => WaterRules.Surface(Geography(x, z));

    /// <summary>The half-extent of the finite world this recipe generates.</summary>
    internal long Radius => radius;

    /// <summary>
    /// The vertical chunk range that can hold this chunk column's generated surface: from one
    /// chunk below its lowest ground to its highest ground, water or wall plus feature headroom.
    /// Chunks outside it are either empty air or buried solid rock with no surface to show.
    /// </summary>
    /// <summary>Whether a chunk column's band is known already (no map sampling to answer it).</summary>
    internal bool KnowsColumnBand(long chunkX, long chunkZ) => columnBands.ContainsKey((chunkX, chunkZ));

    /// <summary>Whether every chunk column's band within a radius of chunk columns of one is known already (#11390).</summary>
    internal bool BandsKnownNear(long chunkX, long chunkZ, int radius)
    {
        for (long x = chunkX - radius; x <= chunkX + radius; x++)
        {
            for (long z = chunkZ - radius; z <= chunkZ + radius; z++)
            {
                if (!columnBands.ContainsKey((x, z))) return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Works out the bands within a radius of chunk columns of one on workers (#11390): a far arrival's residency plan asks for
    /// every one of them at once, a few hundred thousand columns of ground. A band is the ground alone, which workers read
    /// as the update does; asking again while it runs starts nothing.
    /// </summary>
    internal void PrepareBandsNear(long chunkX, long chunkZ, int radius)
    {
        if (Interlocked.Exchange(ref preparingBands, 1) != 0) return;
        // On a thread of its own, so it never queues behind the pool's other background work.
        _ = Task.Factory.StartNew(() =>
        {
            try
            {
                int side = (2 * radius) + 1;
                Parallel.For(0, side * side, new ParallelOptions { MaxDegreeOfParallelism = BandWorkers },
                    i => _ = Band(chunkX - radius + (i / side), chunkZ - radius + (i % side)));
            }
            finally
            {
                Volatile.Write(ref preparingBands, 0);
            }
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
    }

    private int preparingBands;

    /// <summary>How many workers work out an arrival's bands at once: the host's other work keeps the rest.</summary>
    private static readonly int BandWorkers = Math.Max(2, Environment.ProcessorCount / 4);

    /// <summary>Whether a chunk's content is known already (no scan to answer it).</summary>
    internal bool KnowsChunkContent(TerrainChunkAddress address) => chunkContent.ContainsKey(address);

    internal (long Minimum, long Maximum) ChunkColumnBand(long chunkX, long chunkZ)
    {
        ColumnBand band = Band(chunkX, chunkZ);
        return (band.Minimum, band.Maximum);
    }

    private ColumnBand Band(long chunkX, long chunkZ)
    {
        if (columnBands.TryGetValue((chunkX, chunkZ), out ColumnBand cached)) return cached;
        long edge = TerrainConstants.ChunkEdgeLength;
        long lowest = long.MaxValue, highest = long.MinValue;
        for (long x = chunkX * edge; x < chunkX * edge + edge; x++)
        for (long z = chunkZ * edge; z < chunkZ * edge + edge; z++)
        {
            if (x < -radius || x > radius || z < -radius || z > radius) continue;
            (long surface, double water, _) = Ground(x, z);
            lowest = Math.Min(lowest, surface);
            // Water is not voxels (#9877): only the wall stands to the water's height.
            highest = Math.Max(highest, IsWallColumn(x, z) ? Math.Max(surface, CellUnder(water)) + GenerationConstants.WorldWallRise : surface);
        }
        ColumnBand band = lowest == long.MaxValue
            ? new(1, 0, long.MinValue)
            : new(GridMath.FloorDivide(lowest, edge) - BandFootingChunks,
                GridMath.FloorDivide(highest + GenerationConstants.TerrainHeadroom, edge), highest);
        columnBands.Set((chunkX, chunkZ), band);
        return band;
    }

    /// <summary>
    /// Whether a chunk holds any non-empty voxel, answered from the generation contract
    /// without generating it.
    ///
    /// It exists because the residency policy decides what to request and what to keep by
    /// filtering on a chunk's solid voxel count, so it currently has to generate every
    /// candidate in its retained ring - 49 chunks, about 70 ms, on the first update of a
    /// run. This predicate is the cheaper question: a chunk is empty only when nothing the
    /// generator produces reaches into its vertical span.
    ///
    /// It is deliberately conservative. Answering "empty" for a chunk that holds content
    /// would evict live chunks and thrash the stream, which is a worse failure than
    /// retaining an empty one, so anything not provably empty answers "content".
    /// </summary>
    internal bool ChunkHasContent(TerrainChunkAddress address)
    {
        if (chunkContent.TryGetValue(address, out bool known)) return known;
        bool content = ScanChunkContent(address);
        chunkContent.Set(address, content);
        return content;
    }

    private bool ScanChunkContent(TerrainChunkAddress address)
    {
        long edge = TerrainConstants.ChunkEdgeLength;
        long yMinimum = address.Y * edge;
        long yMaximum = yMinimum + edge - 1;

        // The floor and the border wall are authored everywhere they apply.
        if (yMinimum <= MinimumMaterialY)
        {
            return true;
        }

        // Some column's ground reaches into the chunk, or a wall's top does: the band's top is the highest of them (#11390), so
        // the chunk's columns are not sampled again, one by one, for every chunk of the column.
        if (Band(address.X, address.Z).Top >= yMinimum)
        {
            return true;
        }

        long xStart = address.X * edge;
        long zStart = address.Z * edge;
        return ChunkFeaturesReach(xStart, xStart + edge - 1, yMinimum, yMaximum, zStart, zStart + edge - 1)
            || ChunkPoisChange(xStart, xStart + edge - 1, yMinimum, yMaximum, zStart, zStart + edge - 1);
    }

    /// <summary>
    /// Whether any tree's voxels fall inside the chunk, using the generator's own cached
    /// per-cell decisions rather than a bound. This is exact for features - the same
    /// `TreeAt` answer the generator uses, tested against the same trunk and canopy
    /// conditions - which is what allows the residency policy to trust it for retention
    /// once it is wired in.
    /// </summary>
    private bool ChunkFeaturesReach(long xStart, long xEnd, long yMinimum, long yMaximum, long zStart, long zEnd)
    {
        long cell = TreeCellMetres;
        // A tree's voxels are its trunk core, inside its own anchor cell.
        for (long anchorX = GridMath.FloorDivide(xStart, cell); anchorX <= GridMath.FloorDivide(xEnd, cell); anchorX++)
        {
            for (long anchorZ = GridMath.FloorDivide(zStart, cell); anchorZ <= GridMath.FloorDivide(zEnd, cell); anchorZ++)
            {
                if (TreeAt(anchorX, anchorZ) is not TreeShape tree)
                {
                    continue;
                }

                long trunkX = (anchorX * cell) + tree.OffsetX;
                long trunkZ = (anchorZ * cell) + tree.OffsetZ;
                long baseY = tree.GroundY;
                if (trunkX >= xStart && trunkX <= xEnd && trunkZ >= zStart && trunkZ <= zEnd
                    && baseY <= yMaximum && baseY + GenerationConstants.TreeCoreHeight - 1 >= yMinimum)
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>
    /// Whether the structure pass changes whether any voxel in the chunk is empty - by
    /// building into air, or by cutting a way in.
    ///
    /// It answers the generator's own question rather than approximating it, because
    /// residency trusts this predicate with two opposite mistakes: a chunk wrongly called
    /// empty is evicted while it holds content, and a chunk wrongly called content stays
    /// resident while it holds nothing. Both cost real work in a streamed world, so the
    /// test is exact - it evaluates the same structure voxel and the same base material
    /// that generation would.
    /// </summary>
    private bool ChunkPoisChange(long xStart, long xEnd, long yMinimum, long yMaximum, long zStart, long zEnd)
    {
        long reach = PoiConstants.MaximumStructureReach;
        long cell = PoiConstants.CellSize;
        long firstCellX = GridMath.FloorDivide(xStart - reach, cell);
        long lastCellX = GridMath.FloorDivide(xEnd + reach, cell);
        long firstCellZ = GridMath.FloorDivide(zStart - reach, cell);
        long lastCellZ = GridMath.FloorDivide(zEnd + reach, cell);
        for (long anchorX = firstCellX; anchorX <= lastCellX; anchorX++)
        {
            for (long anchorZ = firstCellZ; anchorZ <= lastCellZ; anchorZ++)
            {
                foreach (PoiSite site in pois.SitesAt(anchorX, anchorZ))
                {
                    long xMinimum = Math.Max(xStart, site.X - reach);
                    long xMaximum = Math.Min(xEnd, site.X + reach);
                    long zMinimum = Math.Max(zStart, site.Z - reach);
                    long zMaximum = Math.Min(zEnd, site.Z + reach);
                    long yTop = Math.Min(yMaximum, site.Ground + PoiConstants.MaximumStructureHeight);
                    long yBottom = Math.Max(yMinimum, site.Ground - PoiConstants.MaximumCarveDepth);
                    for (long y = yBottom; y <= yTop; y++)
                    {
                        for (long x = xMinimum; x <= xMaximum; x++)
                        {
                            for (long z = zMinimum; z <= zMaximum; z++)
                            {
                                PoiVoxel poi = PoiStructures.MaterialAt(site, x, y, z);
                                if (poi.IsNone)
                                {
                                    continue;
                                }

                                TerrainColumn column = ColumnAt(x, z);
                                ushort before = BaseMaterialAt(new VoxelAddress(x, y, z), column);
                                ushort after = StructurePasses.ApplySite(before, poi, y, column);
                                if ((before == TerrainConstants.EmptyMaterial)
                                    != (after == TerrainConstants.EmptyMaterial))
                                {
                                    return true;
                                }
                            }
                        }
                    }
                }
            }
        }

        return false;
    }

    /// <summary>Whether the chunk overlaps the authored border wall's band.</summary>
    /// <summary>The unquantized height at a column's sample centre; DC receives this shape instead of stair steps.</summary>
    internal double ContinuousHeightAt(long x, long z) => ContinuousHeight(Geography(x, z), x, z);

    /// <summary>The ground's continuous height at a column and the geography it came from, in one sampling (#9877).</summary>
    internal (double Ground, MapSample Geography) GroundAt(long x, long z)
    {
        MapSample geography = Geography(x, z);
        return (ContinuousHeight(geography, x, z), geography);
    }

    /// <summary>The nearest shaped river at a world point, for blending river mouths into the Engine's sea (#12715).</summary>
    internal NearRiver? RiverNear(double x, double z) =>
        regions is not null
            ? regions.RiverNearIfBuilt(x, z)
            : Map.Rivers.Nearest(Math.Clamp(x, -radius, radius), Math.Clamp(z, -radius, radius));

    /// <summary>
    /// The drawn ground height (voxel/far-field top face) and geography at a world point for the sea's coast (#12715).
    /// On a continent, unbuilt 16 km region tiles fall back to the coarse continent map rather than blocking synchronously.
    /// </summary>
    internal (double DrawnGround, MapSample Geography, bool Approximate) CoastSampleAt(double x, double z)
    {
        long ix = (long)Math.Floor(x), iz = (long)Math.Floor(z);
        if (regions is not null && !regions.PointReady(ix, iz))
        {
            MapSample coarse = Map.Sample(ix, iz);
            return (NaturalGround(Contract.GeographyNoiseSeed, coarse, ix, iz) + TerrainConstants.GroundTopFace, coarse, true);
        }

        MapSample geography = Geography(ix, iz);
        return (ContinuousHeight(geography, ix, iz) + TerrainConstants.GroundTopFace, geography, false);
    }

    /// <summary>
    /// The drawn ground height at a world point as it would stand had no river cut its bed or raised its banks (#12715),
    /// matching <see cref="CoastSampleAt"/>'s non-blocking region-tile fallback.
    /// </summary>
    internal double DrawnGroundWithoutRiversAt(double x, double z)
    {
        long ix = (long)Math.Floor(x), iz = (long)Math.Floor(z);
        if (regions is not null)
        {
            if (!regions.PointReady(ix, iz))
            {
                MapSample coarse = Map.WithoutRiversSample(ix, iz);
                return NaturalGround(Contract.GeographyNoiseSeed, coarse, ix, iz) + TerrainConstants.GroundTopFace;
            }

            MapSample blended = regions.Blended(ix, iz);
            MapCanyons canyons = regions.CanyonsIfBuilt;
            if (canyons.Any)
            {
                blended = canyons.Cut(blended, ix, iz, (cx, cz) =>
                    !Map.Contains(cx, cz) ? double.NaN
                    : regions.PointReady(cx, cz) ? regions.Blended(cx, cz).Elevation
                    : Map.WithoutRiversSample(cx, cz).Elevation);
            }

            return ContinuousHeight(blended, ix, iz) + TerrainConstants.GroundTopFace;
        }

        MapSample withoutRivers = Map.WithoutRiversSample(ix, iz);
        return ContinuousHeight(withoutRivers, ix, iz) + TerrainConstants.GroundTopFace;
    }

    /// <summary>How far above the water the walking ground's rising relief comes in fully (#11148).</summary>
    private const double ShoreReliefMetres = 4;

    /// <summary>
    /// The walked ground before the karst (#11331): what the underground plan buries its boxes under and stamps its dolines into.
    /// </summary>
    internal double BaseContinuousHeightAt(long x, long z) => ContinuousHeight(BaseGeography(x, z), x, z, karst: false);

    private double ContinuousHeight(MapSample geography, long x, long z, bool karst = true)
    {
        double ground = NaturalGround(Contract.GeographyNoiseSeed, geography, x, z);
        // The karst's dolines and collapses (#11331), from the plan, which read the ground without them.
        if (karst) ground = Underground.KarstGround(x, z, ground);
        // A town's pad (#9895): flat ground beside its water, eased into the country around it.
        foreach (TownGround town in TownsNear(x, z)) ground = town.Level(ground, x, z);
        // A mill's wheel pit (#11487): the bed under its wheel cut down below the water, so the river fills it and the wheel turns.
        foreach (TownGround town in TownsNear(x, z))
            if (town.Wheels is not null) ground = town.Pit(ground, x, z, WaterRules.Surface(geography));
        return ground;
    }

    /// <summary>
    /// The walked ground from the geography alone, before the karst and the town pads: what a town measures its shore on
    /// (#10004), since the pads are seated from it and may not read themselves.
    /// </summary>
    internal static double NaturalGround(ulong seed, MapSample geography, double x, double z) =>
        RegionalTerrain.NaturalGround(seed, geography, x, z);

    /// <summary>
    /// The ground every walked town and village stands on whose pad reaches a point: none away from a designed continent. Read lazily,
    /// once, because the far field's workers sample heights concurrently and the settlements need the drainage.
    /// </summary>
    private TownGround[] TownsNear(double x, double z) => towns.Value.Near(x, z);

    /// <summary>
    /// The walked places' grounds by the squares of the world their pads reach into (#11452), each square's read when first asked
    /// for (#11514): the places that may reach it are seated then, so a world seats only the places about where it is read.
    /// </summary>
    private sealed class TownIndex(Settlements.WalkedPlaces places, Func<Settlement, TownGround?>? townGround)
    {
        /// <summary>The side of a square the index keeps (m).</summary>
        private const double CellMetres = 512;

        private readonly System.Collections.Concurrent.ConcurrentDictionary<(long X, long Z), TownGround[]> cells = new();
        private readonly System.Collections.Concurrent.ConcurrentDictionary<string, TownGround> grounds = new();

        /// <summary>The towns whose pads may reach a point, in the walked places' order.</summary>
        internal TownGround[] Near(double x, double z)
        {
            (long X, long Z) cell = (Cell(x), Cell(z));
            return cells.TryGetValue(cell, out TownGround[]? near) ? near : cells.GetOrAdd(cell, Resolve);
        }

        private TownGround[] Resolve((long X, long Z) cell)
        {
            double half = CellMetres / 2, middleX = (cell.X * CellMetres) + half, middleZ = (cell.Z * CellMetres) + half;
            WalkedPlace[] reaching = [.. places.Within(middleX, middleZ, half * Math.Sqrt(2))];
            List<TownGround> near = [];
            foreach (Settlement seated in Settlements.WalkedPlaces.Seat(reaching))
            {
                if (seated.Ground.Grid.Fit is TownFit.Steep or TownFit.Wet) continue;
                TownGround ground = grounds.GetOrAdd(seated.Key, _ => townGround?.Invoke(seated) ?? seated.Ground);
                double reach = ground.ReachMetres + half;
                if (Math.Abs(ground.X - middleX) <= reach && Math.Abs(ground.Z - middleZ) <= reach) near.Add(ground);
            }

            return [.. near];
        }

        private static long Cell(double metres) => (long)Math.Floor(metres / CellMetres);
    }

    private readonly ContinentDesign? design;
    private readonly Lazy<TownIndex> towns;
    private readonly Lazy<(double X, double Z)[]> settlementSeats;
    private readonly Lazy<TrailPaths?> trails;

    /// <summary>
    /// Whether a column is on a trail's trodden earth (#11454): where its topsoil would be, a trail treads it to earth and nothing
    /// grows. The far field draws no trails: they are a few metres wide, under its eight-metre cells. Safe on workers.
    /// </summary>
    internal bool OnTrail(long x, long z) => trails.Value?.IsTrodden(x + ColumnMiddle, z + ColumnMiddle) == true;

    private readonly Lazy<FarmFields?> farmFields;

    /// <summary>The farm fields about the settlements (#11428), on a designed continent with farmland; none elsewhere.</summary>
    internal FarmFields? Fields => farmFields.Value;

    /// <summary>
    /// Whether a column's topsoil is worked to earth (#11454, #11428): a trail's trodden path, a field lane, or a tilled field of grain,
    /// root crops or fallow; hay and pasture keep their grass. Safe on workers.
    /// </summary>
    internal bool Worked(long x, long z) => OnTrail(x, z) || farmFields.Value?.Tilled(x + ColumnMiddle, z + ColumnMiddle) == true;

    /// <summary>
    /// The field at a world point, for the far field (#11428, #11498), which draws its look in the season where its crops are not
    /// drawn (Terrain.FarPalette.Field); null elsewhere and on lanes and headlands, too narrow to read from afar. Safe on workers.
    /// </summary>
    internal FieldParcel? FarmFieldAt(double x, double z) => farmFields.Value?.At(x, z) is (FarmGroundKind.Field, FieldParcel field)
        ? field
        : null;

    /// <summary>How cleared of trees and wild plants a point is by farmland (#11428), 0 to 1. Safe on workers.</summary>
    internal double FarmCleared(double x, double z) => farmFields.Value?.Cleared(x, z) ?? 0;
    private const int ShapedReachCacheLimit = 512;
    private readonly SharedCache<int, RiverPoint[]> shapedReaches = new(ShapedReachCacheLimit);

    /// <summary>Whether a point lies on a town's pad or near enough its edge that nothing natural grows there. Safe on workers (the towns are built once).</summary>
    internal bool InTown(long x, long z) => TownsNear(x, z).Any(town => town.Weight(x, z) > 0);

    /// <summary>Whether a column is a town's yard: trodden earth where nothing grows. Safe on workers (the towns are built once).</summary>
    internal bool InTownYard(long x, long z) => TownsNear(x, z).Any(town => town.InYard(x, z));

    /// <summary>Where a column's middle is, from its corner (m).</summary>
    private const double ColumnMiddle = .5;

    /// <summary>
    /// The top block a town's plan lays at a column (#11403, #11423): paving on a street, trodden earth on a lane, yard or garden,
    /// the country's topsoil on grass;
    /// none off every grid or where the plan leaves the ground natural.
    /// </summary>
    /// <remarks>A column takes the tile under its middle: a turned town's tile edges cross its corners.</remarks>
    internal BlockId? TownTop(long x, long z, MapSample geography)
    {
        foreach (TownGround town in TownsNear(x + ColumnMiddle, z + ColumnMiddle))
            if (town.SurfaceAt(x + ColumnMiddle, z + ColumnMiddle) is TownSurface surface)
                return surface switch
                {
                    TownSurface.Paving => BlockId.Paving,
                    TownSurface.Earth => BlockId.TrodEarth,
                    TownSurface.Grass => Topsoil(x, z, geography),
                    _ => null,
                };
        return null;
    }

    /// <summary>
    /// The worked ground a town's plan lays at a point, paving or trodden earth, as the far field draws it (#11423); none on
    /// its grass (which the far field draws as the country's own), off every grid, or where the plan leaves the ground natural.
    /// Safe on workers (the towns are built once).
    /// </summary>
    internal BlockId? TownWorkedGround(double x, double z)
    {
        foreach (TownGround town in TownsNear(x, z))
            if (town.SurfaceAt(x, z) is TownSurface surface)
                return surface switch
                {
                    TownSurface.Paving => BlockId.Paving,
                    TownSurface.Earth => BlockId.TrodEarth,
                    _ => null,
                };
        return null;
    }

    private long CardinalSlope(long x, long z, long top)
    {
        long west = Math.Abs(top - TerrainSurface(x - 1, z));
        long east = Math.Abs(top - TerrainSurface(x + 1, z));
        long north = Math.Abs(top - TerrainSurface(x, z - 1));
        long south = Math.Abs(top - TerrainSurface(x, z + 1));
        return Math.Max(Math.Max(west, east), Math.Max(north, south));
    }

    internal static double ValueNoise(ulong seed, double x, double z, int scale) => MapNoise.Value(seed, x, z, scale);

    /// <summary>The cubic smoothstep, 3t^2 - 2t^3, which eases a blend in and out of each cell.</summary>
    private static double Smoothstep(double value) => value * value * (3d - (2d * value));

    private static double Lerp(double left, double right, double amount) => left + ((right - left) * amount);

    internal static double HashUnit(ulong value) => MapNoise.HashUnit(value);

    internal static ulong CoordinateHash(ulong seed, long x, long z) => MapNoise.CoordinateHash(seed, x, z);

    /// <summary>
    /// The surface feature covering one air voxel, or empty. A tree's voxels are its trunk core,
    /// a short column inside the anchor cell that owns it; the cell decides from its own
    /// coordinates and the world's contract, so two chunks agree about it without communicating.
    /// </summary>
    private ushort FeatureMaterialAt(long x, long y, long z)
    {
        long cell = TreeCellMetres;
        long anchorX = GridMath.FloorDivide(x, cell);
        long anchorZ = GridMath.FloorDivide(z, cell);
        if (TreeAt(anchorX, anchorZ) is not TreeShape tree
            || x != (anchorX * cell) + tree.OffsetX || z != (anchorZ * cell) + tree.OffsetZ)
        {
            return TerrainConstants.EmptyMaterial;
        }

        long baseY = tree.GroundY;
        return y >= baseY && y < baseY + GenerationConstants.TreeCoreHeight
            ? (ushort)BlockId.TreeCore
            : TerrainConstants.EmptyMaterial;
    }

    /// <summary>The tree whose trunk stands in this column, if any.</summary>
    internal TerrainTree? TreeAtColumn(long x, long z)
    {
        long cell = TreeCellMetres;
        long anchorX = GridMath.FloorDivide(x, cell);
        long anchorZ = GridMath.FloorDivide(z, cell);
        return TreeAt(anchorX, anchorZ) is TreeShape tree && x == (anchorX * cell) + tree.OffsetX && z == (anchorZ * cell) + tree.OffsetZ
            ? new TerrainTree(x, tree.GroundY, z, tree.Species, tree.Variant, tree.Scale, tree.Yaw)
            : null;
    }

    /// <summary>
    /// The trees whose trunks stand in a rectangle of columns (inclusive), for the tree
    /// presenter: where each stands, what it is and how it is turned and sized. The same
    /// decisions as the voxels, so a drawn tree always stands on its trunk core.
    /// </summary>
    internal void TreesIn(long minimumX, long minimumZ, long maximumX, long maximumZ, List<TerrainTree> into)
    {
        long cell = TreeCellMetres;
        for (long anchorX = GridMath.FloorDivide(minimumX, cell); anchorX <= GridMath.FloorDivide(maximumX, cell); anchorX++)
        {
            for (long anchorZ = GridMath.FloorDivide(minimumZ, cell); anchorZ <= GridMath.FloorDivide(maximumZ, cell); anchorZ++)
            {
                if (TreeAt(anchorX, anchorZ) is not TreeShape tree)
                {
                    continue;
                }

                long x = (anchorX * cell) + tree.OffsetX;
                long z = (anchorZ * cell) + tree.OffsetZ;
                if (x < minimumX || x > maximumX || z < minimumZ || z > maximumZ)
                {
                    continue;
                }

                into.Add(new TerrainTree(x, tree.GroundY, z, tree.Species, tree.Variant, tree.Scale, tree.Yaw));
            }
        }
    }

    /// <summary>
    /// The tree one anchor cell owns and that stands as generated, if any, decided afresh rather
    /// than through the feature cache, for a presenter that keeps its own (the distant trees,
    /// #9677): a sweep over thousands of distant cells must not evict the decisions chunk
    /// generation is using. A structure pass (a cave mouth's carve, a crossing) may take a planted
    /// tree's core or footing; such a tree is read back through the final materials and left out
    /// if it does not stand. Only those few trees touch the materials, so the sweep stays bounded.
    /// </summary>
    internal TerrainTree? TreeInCell(long anchorX, long anchorZ) =>
        TreeInCellWithGround(anchorX, anchorZ)?.Tree;

    /// <summary>
    /// The standing tree one anchor cell owns and its continuous ground height (#11184), so
    /// <see cref="TreeTiles"/> does not re-sample geography and relief a second time per tree.
    /// </summary>
    internal (TerrainTree Tree, double Ground)? TreeInCellWithGround(long anchorX, long anchorZ)
    {
        if (DecideTree(anchorX, anchorZ, TreeCellDraw(anchorX, anchorZ), out double continuousGround) is not TreeShape shape)
        {
            return null;
        }

        long x = (anchorX * TreeCellMetres) + shape.OffsetX;
        long z = (anchorZ * TreeCellMetres) + shape.OffsetZ;
        TerrainTree tree = new(x, shape.GroundY, z, shape.Species, shape.Variant, shape.Scale, shape.Yaw);
        bool structured = TerrainTree.Core(tree).Append(TerrainTree.Support(tree))
            .Any(cell => !PoiAt(cell.X, cell.Y, cell.Z).IsNone);
        return !structured || TerrainTree.Stands(tree, MaterialAt) ? (tree, continuousGround) : null;
    }

    /// <summary>
    /// Whether one anchor cell owns a tree, and its shape. Decisions are cached
    /// because every voxel in the neighbourhood asks the same nine questions;
    /// clearing the cache is always safe because a decision is a pure function of
    /// the cell and the contract.
    /// </summary>
    private TreeShape? TreeAt(long anchorX, long anchorZ)
    {
        if (featureCells.TryGetValue((anchorX, anchorZ), out TreeShape? cached))
        {
            return cached;
        }

        TreeShape? shape = DecideTree(anchorX, anchorZ);
        featureCells.Set((anchorX, anchorZ), shape);
        return shape;
    }

    /// <summary>
    /// The one keyed draw a tree cell's choices are hashed from (#11179: zero-alloc worker-callable KeyedRng).
    /// </summary>
    private ulong TreeCellDraw(long anchorX, long anchorZ) =>
        (ulong)Contract.DrawLong(draws, "tree.cell", anchorX, anchorZ, 0, GenerationConstants.TreeCellDrawMaximum, TerrainGeneratorContract.TreeSeedVersion);

    private TreeShape? DecideTree(long anchorX, long anchorZ) => DecideTree(anchorX, anchorZ, TreeCellDraw(anchorX, anchorZ), out _);

    private TreeShape? DecideTree(long anchorX, long anchorZ, ulong cell, out double continuousGround)
    {
        continuousGround = 0;
        // One keyed draw per cell; every choice about its tree is hashed from it. The vegetation tiles
        // decide a 128 m tile's thousand cells at once, where a keyed draw per choice cost tens of
        // milliseconds a tile (#10032); the draws are made on the update's thread and the choices on a worker (#10907).
        double Part(TreeDraw part) => HashUnit(CoordinateHash(cell, (long)part, 0));

        long offsetX = (long)(Part(TreeDraw.OffsetX) * TreeCellMetres);
        long offsetZ = (long)(Part(TreeDraw.OffsetZ) * TreeCellMetres);
        long trunkX = (anchorX * TreeCellMetres) + offsetX;
        long trunkZ = (anchorZ * TreeCellMetres) + offsetZ;
        if (trunkX < -radius || trunkX > radius || trunkZ < -radius || trunkZ > radius)
        {
            return null;
        }

        // A canopy tree with a chance from how closed the forest is here, otherwise an open-country tree
        // from what suits the open ground; the species mostly the stand's own (Forest). Decided from the
        // map alone first, so most open cells never build their column.
        MapSample geography = Geography(trunkX, trunkZ);
        double canopy = Forest.Canopy(trunkX, trunkZ, geography);
        double inCanopy = canopy * Forest.CanopyTreesPerCell;
        double present = Part(TreeDraw.Present);
        // Farmland (#11428) clears its open-country trees as it does its canopy.
        if (present >= inCanopy + ((1 - canopy) * Forest.OpenTrees(geography) * (1 - Forest.Cleared(trunkX, trunkZ))))
        {
            return null;
        }

        if (InTown(trunkX, trunkZ))
        {
            // A town grows no wild trees on its pad: its plan says what stands there.
            return null;
        }

        if (OnPlace(trunkX, trunkZ) || OnCrossing(trunkX, trunkZ))
        {
            // Places (#9992) and bridges (#11186) are meshes, not voxels: nothing in the ground stops a tree
            // growing through them, so their footprints stay clear.
            return null;
        }

        // Reuse geography sampled above and reject submerged columns before sampling cardinal slope (#11184).
        continuousGround = ContinuousHeight(geography, trunkX, trunkZ);
        long ground = (long)Math.Round(continuousGround, MidpointRounding.AwayFromZero);
        double waterSurface = WaterRules.Surface(geography);
        if (ground <= CellUnder(waterSurface))
        {
            return null;
        }

        TerrainColumn column = new(ground, CardinalSlope(trunkX, trunkZ, ground), waterSurface, geography);
        if (!TreeGround(new VoxelAddress(trunkX, ground, trunkZ), column))
        {
            // Water, a steep bank or a built surface is no place for a tree.
            return null;
        }

        FloraSpecies? species = Forest.TreeSpecies(geography, present < inCanopy, Forest.StandDraw(trunkX, trunkZ), Part(TreeDraw.Mix), Part(TreeDraw.Kind));
        if (species is null)
        {
            return null;
        }

        double scale = GenerationConstants.TreeScaleMinimum
            + ((GenerationConstants.TreeScaleMaximum - GenerationConstants.TreeScaleMinimum) * Part(TreeDraw.Scale));
        if (Part(TreeDraw.Giant) < GenerationConstants.TreeGiantShare)
        {
            // Now and then an old giant towers over its stand.
            scale *= GenerationConstants.TreeGiantScale;
        }

        return new TreeShape(offsetX, offsetZ, ground + 1, species.Id, Part(TreeDraw.Variant), scale, Part(TreeDraw.Yaw) * Math.Tau);
    }

    /// <summary>The choices hashed from a tree cell's one draw.</summary>
    private enum TreeDraw
    {
        OffsetX = 1,
        OffsetZ,
        Present,
        Mix,
        Kind,
        Scale,
        Giant,
        Variant,
        Yaw,
    }

    /// <summary>
    /// Whether a tree may root in a column's top cell: gentle, dry natural ground (meadow, forest floor,
    /// dry sand, rock or snow) outside a town's yard. Which species suit it is the forest's question.
    /// </summary>
    private bool TreeGround(VoxelAddress top, TerrainColumn column)
    {
        if (top.Y <= column.WaterTop || column.Slope > GenerationConstants.TopsoilSlopeMaximum || InTownYard(top.X, top.Z) || Worked(top.X, top.Z) || FarmCleared(top.X, top.Z) >= 1) return false;
        ushort material = NaturalMaterialAt(top, column);
        return material is TerrainConstants.GrassMaterial or TerrainConstants.StoneMaterial or TerrainConstants.DirtMaterial
            || (BlockId)material is BlockId.Sand or BlockId.Snow or BlockId.DryGrass;
    }

    /// <summary>
    /// The top cell of open, gentle ground that is neither frozen nor deep desert: forest floor under a closed canopy
    /// (#10032; Dirt grows meadow grass only as the forest's shade grass), else meadow, lush or sun-dried by the climate
    /// (<see cref="Soils"/>, #10041).
    /// </summary>
    internal BlockId Topsoil(long x, long z, MapSample geography) =>
        Forest.Canopy(x, z, geography) >= Forest.FloorFromCanopy ? BlockId.Dirt
        : Soils.Dry(geography, x, z, Contract.Seed) ? BlockId.DryGrass
        : BlockId.Grass;

    /// <summary>A decided tree; <c>GroundY</c> is its trunk's lowest cell, the one above the generated ground.</summary>
    internal readonly record struct TreeShape(long OffsetX, long OffsetZ, long GroundY, ushort Species, double Variant, double Scale, double Yaw);

}
