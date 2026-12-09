using System.Numerics;
using CraftSurvive.Game.Modules.Content;
using CraftSurvive.Game.Modules.WorldGen;

namespace CraftSurvive.Game.Modules.Terrain;

/// <summary>
/// The far field's ground rules (<see cref="FarField"/>, #9850): how deep it is sunk under the near ground
/// about the player, what a far cell is made of, and where water stands over it. Pure, so the heightfield's
/// workers may use them.
/// </summary>
internal static class FarGround
{
    /// <summary>
    /// The drawn ground stands this far above the recipe's continuous height: the top face of its unrounded
    /// top cell, where the voxels' isosurface lies (TerrainDensity). The far field and the vegetation tiles
    /// both draw there, so they meet the near ground at its own height.
    /// </summary>
    internal const double GroundTopFace = 1d;

    /// <summary>One far cell, in metres: eight keeps a ridge's shape and a valley's floor at a kilometre.</summary>
    internal const double CellMetres = 8d;

    /// <summary>
    /// How far the far field is sunk under the near ground: fully within the inner distance of the player,
    /// rising to its true height by the outer one, short of the near ground's edge, so the join is under the
    /// fog and never a drop. Six metres covers a far cell's error against the metre ground.
    /// </summary>
    internal const double SinkMetres = 6d;

    /// <summary>The sunk zone ends this far inside the near ground's edge, and is fully sunk this far inside it.</summary>
    internal const double SinkOuterInsideEdgeMetres = 16d, SinkInnerInsideEdgeMetres = 64d;

    /// <summary>How far the player walks before the sunk zone is moved onto them again.</summary>
    internal const double SinkFollowStepMetres = 24d;

    /// <summary>Ground steeper than this, in metres of rise per metre, shows rock in the far field.</summary>
    private const double RockSlope = 0.7d;

    /// <summary>
    /// How much deeper a far vertex is sunk for each metre its ground rises to a neighbour (#11246). A far cell spans eight
    /// metres in one straight slope where the metre ground may climb a canyon's cliff in four, so the far surface stands above
    /// the near one at the cliff's foot by up to half the rise; sunk by this share as well, it stays under the near cliffs.
    /// </summary>
    internal const double SteepSinkPerRise = 0.5d;

    /// <summary>
    /// Rock steeper than this, in metres of rise per metre to a neighbour, is a far cliff (#11246): drawn with the cliff
    /// material, which lays its texture by each facet's own plane, because the heightfield's vertex normals are smoothed over
    /// two cells and would lay the top-down plane down a cliff's face in stripes.
    /// </summary>
    private const double CliffSlope = 1d;

    /// <summary>The sunk zone's inner and outer distances for a near ground reaching <paramref name="nearEdgeMetres"/>.</summary>
    internal static (double Inner, double Outer) SinkBand(double nearEdgeMetres)
    {
        double inner = Math.Max(0d, nearEdgeMetres - SinkInnerInsideEdgeMetres);
        return (inner, Math.Max(inner + 1d, nearEdgeMetres - SinkOuterInsideEdgeMetres));
    }

    /// <summary>
    /// How far the far field is sunk <paramref name="away"/> metres (Chebyshev) from the sunk zone's centre, at a vertex whose
    /// ground rises <paramref name="rise"/> metres to its steepest neighbour (<see cref="SteepSinkPerRise"/>).
    /// </summary>
    internal static double Sink(double away, double inner, double outer, double rise = 0d)
    {
        double t = Math.Clamp((away - inner) / (outer - inner), 0d, 1d);
        return (SinkMetres + (SteepSinkPerRise * rise)) * (1d - (t * t * (3d - (2d * t))));
    }

    /// <summary>Whether a far vertex of this natural ground and rise (<see cref="Natural"/>) is a cliff (<see cref="CliffSlope"/>).</summary>
    internal static bool Cliff(BlockId natural, double rise, double cellMetres) => natural == BlockId.Stone && rise / cellMetres > CliffSlope;

    /// <summary>Where water stands at a place (<see cref="WaterRules"/>): the sea, a river's surface or a lake's level, unfloored (#9877).</summary>
    internal static double WaterTop(MapSample geography) => WaterRules.Surface(geography);

    /// <summary>
    /// A far cell's natural material: rock where the map says so or the ground is steep (<paramref name="rise"/>,
    /// the largest height change to a neighbouring cell), snow by climate, sand at the water or in deep desert, else
    /// meadow, sun-dried where the climate is dry (#10041).
    /// </summary>
    internal static BlockId Natural(MapSample geography, double rise, double height, double cellMetres)
    {
        if (geography.Rock >= TerrainRecipe.ExposedRockThreshold || rise / cellMetres > RockSlope) return BlockId.Stone;
        if (height <= GenerationConstants.WaterLevel + 1) return BlockId.Sand;
        if (WorldMap.Frozen(geography)) return BlockId.Snow;
        if (Soils.DeepDesert(geography)) return BlockId.Sand;
        return Soils.Dry(geography) ? BlockId.DryGrass : BlockId.Grass;
    }

    /// <summary>
    /// A far cell's ground at a vertex (<paramref name="x"/>, <paramref name="z"/>): the paving or trodden earth a town's plan
    /// lays there (#11423), so a town keeps its worked ground from afar, a field's earth or green (#11428), so the farmland reads from
    /// afar as a patchwork of earth and grass in the town set, else its <see cref="Natural"/> ground.
    /// </summary>
    internal static BlockId At(TerrainRecipe recipe, double x, double z, MapSample geography, double rise, double height, double cellMetres) =>
        recipe.TownWorkedGround(x, z) ?? recipe.FarmWorkedGround(x, z) ?? Natural(geography, rise, height, cellMetres);
}

/// <summary>The ground set a far vertex draws with (<see cref="FarGroundBlend"/>): four ground layers, then water and ice.</summary>
internal enum FarLayerSet
{
    Lush,
    Dry,
    Town,
}

/// <summary>
/// How the far field's ground blends (#10041 review). A heightfield weighed only the first four layers of a terrain
/// layer material (rusty-engine #11427 lifted that; every set now also carries water and ice, <see cref="FarShore"/>), and
/// the walking ground has more, so the far field draws with three four-layer sets that share
/// their first three: lush (meadow, rock, sand, frost), dry (meadow, rock, sand, dry meadow) and town (meadow, rock,
/// sand, trodden earth, #11423). A vertex takes the town set when a town's trodden earth lies within one cell beyond
/// its blend reach, else the dry set when dry meadow does. Then every vertex carrying the fourth layer's weight stands
/// among vertices of its set, and where the sets meet only the shared layers carry weight, so they draw alike and
/// leave no seam. Frost outside the lush set (cold and dry rarely meet) weighs as rock, and dry meadow in a town's
/// set as meadow: in dry or frozen country the ground within a few cells of a town's earth draws as meadow or rock, and
/// meets the country's own dry meadow or frost at a seam there.
/// </summary>
internal static class FarGroundBlend
{
    internal static readonly string[] LushLayers = ["sage-ground", "ochre-rock", "dune-sand", "frost-stone", FarShore.IceMap];
    internal static readonly string[] DryLayers = ["sage-ground", "ochre-rock", "dune-sand", "dry-meadow", FarShore.IceMap];
    internal static readonly string[] TownLayers = ["sage-ground", "ochre-rock", "dune-sand", "trodden-earth", FarShore.IceMap];

    /// <summary>
    /// Every set's ice layer (#11455), after its four ground layers: <see cref="FarShore"/> weighs it. Liquid water is the
    /// heightfield's water channel since #11496, over a bed of sand.
    /// </summary>
    internal const int IceLayer = 4;

    /// <summary>A set's layers, in channel order: its four ground layers, then ice.</summary>
    internal static string[] Layers(FarLayerSet set) => set switch
    {
        FarLayerSet.Dry => DryLayers,
        FarLayerSet.Town => TownLayers,
        _ => LushLayers,
    };

    /// <summary>The channel (0 to 3) a far ground block weighs into in a set.</summary>
    internal static int Channel(BlockId ground, FarLayerSet set) => ground switch
    {
        BlockId.Stone or BlockId.BeddedSandstone or BlockId.BeddedLimestone => 1,
        BlockId.Sand => 2,
        BlockId.Snow or BlockId.Gravel => set == FarLayerSet.Lush ? 3 : 1,
        BlockId.DryGrass => set == FarLayerSet.Dry ? 3 : 0,
        // A fire's scar is too small to read from afar (#10296): it weighs as the meadow it burnt.
        BlockId.BurntGround => 0,
        // A town's streets weigh as the rock their masonry is from afar (#11403).
        BlockId.Paving => 1,
        // Its lanes, yards and gardens are their trodden earth in the town set (#11423), the set every vertex near them takes.
        BlockId.TrodEarth => set == FarLayerSet.Town ? 3 : 1,
        _ => 0,
    };

    /// <summary>
    /// The set a vertex takes: the town set with trodden earth within <paramref name="reach"/> + 1 cells, else the dry set
    /// with dry meadow there, else the lush set (<paramref name="groundAt"/> gives null for water or none).
    /// </summary>
    internal static FarLayerSet SetOf(Func<int, int, BlockId?> groundAt, int reach)
    {
        bool dry = false;
        for (int dz = -(reach + 1); dz <= reach + 1; dz++)
        for (int dx = -(reach + 1); dx <= reach + 1; dx++)
        {
            BlockId? ground = groundAt(dx, dz);
            if (ground == BlockId.TrodEarth) return FarLayerSet.Town;
            dry |= ground == BlockId.DryGrass;
        }

        return dry ? FarLayerSet.Dry : FarLayerSet.Lush;
    }

    /// <summary>
    /// A vertex's layer weights in its set: each land cell within <paramref name="reach"/> weighs reach + 1 at the vertex,
    /// one less a cell outward (Chebyshev), as a voxel chunk's layers do. Zero when no land is near.
    /// </summary>
    internal static Vector4 Weights(Func<int, int, BlockId?> groundAt, int reach, FarLayerSet set)
    {
        Vector4 weights = Vector4.Zero;
        for (int dz = -reach; dz <= reach; dz++)
        for (int dx = -reach; dx <= reach; dx++)
        {
            if (groundAt(dx, dz) is not BlockId ground) continue;
            float weight = reach + 1 - Math.Max(Math.Abs(dx), Math.Abs(dz));
            weights += Channel(ground, set) switch { 0 => Vector4.UnitX, 1 => Vector4.UnitY, 2 => Vector4.UnitZ, _ => Vector4.UnitW } * weight;
        }

        float total = weights.X + weights.Y + weights.Z + weights.W;
        return total > 0 ? weights / total : Vector4.Zero;
    }
}

/// <summary>
/// Where the far field's ice meets its banks (#11455; liquid water is the heightfield's water channel since #11496, cut at
/// the bank per pixel by the Engine). The heightfield gives each triangle one material, the one most of its corners have,
/// so ice drawn as its own material followed whole eight-metre triangles and its shore zigzagged a cell wide. Ice is
/// instead the last layer of every ground set (<see cref="FarGroundBlend.IceLayer"/>), and a vertex weighs it by how far it
/// lies from the waterline (<see cref="At"/>). The shares cross a half where those
/// distances, interpolated across a triangle as the ground between its corners is, cross nought, so the waterline is drawn
/// per pixel where the bank's slope crosses the water: a straight shore is a straight line at any angle. Pure, for the workers.
/// </summary>
internal static class FarShore
{
    /// <summary>The far ice's flat map in the walking ground's set (authoring/tools/generators/make-far-ice.py).</summary>
    internal const string IceMap = "far-ice";

    /// <summary>
    /// How far from the waterline, in cells either way, a shore vertex's water share goes from a half to all or none: about
    /// one edge, so the shares change from water to land across the shore's triangles and the far field's contrast
    /// (<see cref="LayerContrast"/>) keeps the line some two metres wide, while a vertex within a cell of the line is
    /// weighed by its true distance (the line then lies within about half a metre of the bank's crossing; TerrainResidency).
    /// </summary>
    internal const double WidthCells = 1d;

    /// <summary>
    /// The far ground sets' weight contrast: how sharply a pixel goes over from one layer to the next as their weights
    /// cross. The walking ground's (blending.json, 2) spreads a change over half a metre-cell; at eight-metre cells it
    /// smeared the waterline over some ten metres, so the far field blends this much harder, its ground and its shore
    /// changing over a couple of metres.
    /// </summary>
    internal const float LayerContrast = 8f;

    /// <summary>
    /// A dry vertex beside water counts as at least this far over it, and a wet shore vertex this deep, so neither weighs a
    /// half, even where the ground lies a little under the water's top (a dry bed's lip, a levee's foot). Small, so a
    /// flat floodplain's shore is not pushed off its line.
    /// </summary>
    internal const double LeastMetres = 0.01d;

    /// <summary>The least slope (metres a metre) a bank is taken to have: a flat one's distances stay finite, and clip.</summary>
    internal const double LeastSlope = 0.01d;

    /// <summary>
    /// A traced river's line weighs this much water (#11387): it draws its water below its ground, so it has no depth of its
    /// own; three quarters keeps the stream running along the line, about half a cell wide either side.
    /// </summary>
    internal const float TracedShare = 0.75f;

    /// <summary>A lattice point as the shore reads it: its ground, its water's top, whether water stands there, whether a traced river's, and frozen.</summary>
    internal readonly record struct Point(double Ground, double Top, bool Wet, bool Traced, bool Frozen);

    /// <summary>A share of water from a distance to the waterline (cells, positive out over the water).</summary>
    internal static float Share(double cells) => (float)Math.Clamp(0.5d + (cells / (2d * WidthCells)), 0d, 1d);

    /// <summary>
    /// How much water a vertex weighs, 0 to 1, and whether as ice, from it and its eight neighbours (<paramref name="pointAt"/>
    /// by offset; null off the land), on a lattice of <paramref name="cellMetres"/>. A wet vertex with no dry neighbour is all
    /// water, a dry one with no wet neighbour none. A shore vertex weighs its distance to the waterline: its depth under the
    /// water (or, dry, its height over the water beside it, as a negative depth) over the bank's slope there, from its
    /// neighbours' ground. The distance runs on linearly across a straight bank, so the shares, interpolated across a
    /// triangle, cross a half where the bank crosses the water.
    /// </summary>
    internal static (float Water, bool Ice) At(Func<int, int, Point?> pointAt, double cellMetres)
    {
        if (pointAt(0, 0) is not Point centre) return (0f, false);
        double top = double.NegativeInfinity;
        bool frozen = false, shore = false;
        for (int dz = -1; dz <= 1; dz++)
        for (int dx = -1; dx <= 1; dx++)
        {
            if ((dx == 0 && dz == 0) || pointAt(dx, dz) is not Point neighbour) continue;
            if (neighbour.Wet != centre.Wet) shore = true;
            if (neighbour.Wet && neighbour.Top > top) (top, frozen) = (neighbour.Top, neighbour.Frozen);
        }

        if (centre.Wet && centre.Traced) return (TracedShare, centre.Frozen);
        if (!shore) return centre.Wet ? (1f, centre.Frozen) : (0f, false);
        double depth = centre.Wet ? Math.Max(centre.Top - centre.Ground, LeastMetres) : Math.Min(top - centre.Ground, -LeastMetres);
        double rise = Math.Max(Slope(pointAt, centre.Ground, cellMetres), LeastSlope) * cellMetres;
        return (Share(depth / rise), centre.Wet ? centre.Frozen : frozen);
    }

    /// <summary>The ground's slope at a vertex (metres a metre), by differences across its neighbours, or to one where the other is missing.</summary>
    private static double Slope(Func<int, int, Point?> pointAt, double ground, double cellMetres)
    {
        double Along(int dx, int dz)
        {
            Point? ahead = pointAt(dx, dz), behind = pointAt(-dx, -dz);
            return ahead is Point a && behind is Point b ? (a.Ground - b.Ground) / (2 * cellMetres)
                : ahead is Point only ? (only.Ground - ground) / cellMetres
                : behind is Point back ? (ground - back.Ground) / cellMetres : 0;
        }

        double x = Along(1, 0), z = Along(0, 1);
        return Math.Sqrt((x * x) + (z * z));
    }
}

/// <summary>
/// The far field's liquid water on the heightfield's water channel (#11496, rusty-engine #11478): a vertex's water level
/// and the data its far shader reads. The Engine draws a cell's water where all four corners have a level and cuts it per
/// pixel where the drawn ground rises through it, so the level is carried one vertex over the bank, as the near water's
/// is (#10178). Pure, for the workers.
/// </summary>
internal static class FarWater
{
    /// <summary>
    /// A wet vertex's water level is its own. A dry one beside liquid water takes the highest neighbour's level where its
    /// ground stands at or over it, so the cut, where the water less the ground crosses nought between the two, is where the
    /// bank crosses the water; where a dry lip or bed lies lower than the water, it goes the near water's
    /// <see cref="Water.WaterWaveSettings.ShoreSink"/> under its own ground, so no sheet hangs over it (#10178). None where
    /// <paramref name="barred"/> (inside the near water's square, which draws its own, or ice, a ground layer) or no
    /// liquid water is beside it.
    /// </summary>
    internal static double? Level(bool liquid, double top, bool barred, double ground, double neighbourTop)
    {
        if (liquid) return top;
        if (barred || double.IsNegativeInfinity(neighbourTop) || double.IsNaN(neighbourTop)) return null;
        return ground >= neighbourTop ? neighbourTop : ground - Water.WaterWaveSettings.ShoreSink;
    }

    /// <summary>
    /// A wet vertex's data for the far shader (water-flow.wgsl FAR, as Surface.product_data): its current (metres a
    /// second, x and z) and its waves' fetch in kilometres and sea swell share, as the near mesh carries them.
    /// </summary>
    internal static Vector4 Data(double currentX, double currentZ, Water.WaveExposure exposure) =>
        new((float)currentX, (float)currentZ, (float)(exposure.FetchMetres / MetresPerKilometre), (float)exposure.Swell);

    private const double MetresPerKilometre = 1000;
}
