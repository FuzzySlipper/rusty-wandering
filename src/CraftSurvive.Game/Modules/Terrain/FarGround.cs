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
    internal const double GroundTopFace = TerrainConstants.GroundTopFace;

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
    /// lays there (#11423), so a town keeps its worked ground from afar; a field's look in the season (#11428,
    /// <see cref="FarPalette.Field"/>), so the farmland reads from afar as a patchwork of earth, green and ripe crops; else its
    /// <see cref="Natural"/> ground.
    /// </summary>
    internal static FarCover At(TerrainRecipe recipe, double x, double z, MapSample geography, double rise, double height, double cellMetres,
        FarmSeason season)
    {
        if (recipe.TownWorkedGround(x, z) is BlockId town) return FarCover.Of(town);
        if (recipe.FarmFieldAt(x, z) is FieldParcel field)
        {
            int layer = FarPalette.Field(field.Crop, FarmCalendar.Phase(field.Crop, season, FarmCalendar.Sowing(field)));
            return new FarCover(layer == FarPalette.EarthLayer ? BlockId.TrodEarth : BlockId.Grass, layer);
        }

        return FarCover.Of(Natural(geography, rise, height, cellMetres));
    }
}

/// <summary>What a far vertex is made of: its ground block (for the far rules, such as a cliff) and the palette layer it draws (<see cref="FarPalette"/>).</summary>
internal readonly record struct FarCover(BlockId Block, int Layer)
{
    /// <summary>A block drawn as its own layer.</summary>
    internal static FarCover Of(BlockId block) => new(block, FarPalette.Layer(block));
}

/// <summary>
/// The far field's ground palette (#11498): every ground the far rules draw (<see cref="FarGround.At"/>), one terrain layer
/// each, in one layer material, then ice (<see cref="FarShore"/>). Until rusty-engine #11427 a heightfield weighed four layers
/// a vertex, so the far field drew with three four-layer sets (lush, dry and town) that shared three: where they met, and on
/// grounds no set had, it showed the wrong ground. A heightfield vertex now weighs all 32 of a material's layers (the Engine
/// keeps the 16 a tile weighs most and draws the four heaviest at each pixel), so each vertex weighs the real grounds about it
/// as a voxel chunk's vertices do. Liquid water is the heightfield's water channel (#11496), over a bed of sand.
/// </summary>
internal static class FarPalette
{
    /// <summary>The layers' maps, in the walking ground's set (TerrainGroundMaterials), in layer order.</summary>
    internal static readonly string[] Layers =
        ["sage-ground", "ochre-rock", "dune-sand", "frost-stone", "dry-meadow", "trodden-earth", "paving", RipeMap, FarShore.IceMap];

    internal const int MeadowLayer = 0, RockLayer = 1, SandLayer = 2, FrostLayer = 3, DryMeadowLayer = 4, EarthLayer = 5, PavingLayer = 6;

    /// <summary>
    /// Ripe and cut crops from afar (#11428's outfield patchwork): grain ripe and in stubble, hay ripe and cut, in the crops'
    /// own gold (authoring/tools/generators/make-far-layers.py), where the crops themselves are not drawn.
    /// </summary>
    internal const int RipeLayer = 7;

    /// <summary>The ice layer (#11455), last: <see cref="FarShore"/> weighs it.</summary>
    internal const int IceLayer = 8;

    /// <summary>The ripe crops' map (<see cref="RipeLayer"/>).</summary>
    internal const string RipeMap = "far-ripe";

    /// <summary>The layer a ground block draws in from afar: its walking ground's map.</summary>
    internal static int Layer(BlockId ground) => ground switch
    {
        BlockId.Stone or BlockId.BeddedSandstone or BlockId.BeddedLimestone => RockLayer,
        BlockId.Sand => SandLayer,
        BlockId.Snow or BlockId.Gravel => FrostLayer,
        BlockId.DryGrass => DryMeadowLayer,
        BlockId.TrodEarth => EarthLayer,
        BlockId.Paving => PavingLayer,
        // A fire's scar (burnt or sprouting, #10296/#10400) is too small to read from afar: it weighs as the meadow it burnt.
        _ => MeadowLayer,
    };

    /// <summary>
    /// A field's look from afar in a phase, as its crops show on foot (FarmCalendar's species): tilled earth where nothing
    /// stands or the plants are too sparse to hide it (sown grain, root rows, fallow weeds, bare grain land), meadow green where
    /// grain or hay grows green and where hay ground lies bare (it keeps its grass), and the crops' gold where they are ripe
    /// or cut (ripe and stubble grain, ripe and cut hay).
    /// </summary>
    internal static int Field(CropKind crop, CropPhase phase) => (crop, phase) switch
    {
        (CropKind.Grain or CropKind.Hay, CropPhase.Green) or (CropKind.Hay, CropPhase.Bare) => MeadowLayer,
        (CropKind.Grain or CropKind.Hay, CropPhase.Ripe or CropPhase.Stubble) or (CropKind.Hay, CropPhase.Sown) => RipeLayer,
        _ => EarthLayer,
    };

    /// <summary>
    /// A vertex's layer weights, one a layer (<see cref="Layers"/>): each land cell within <paramref name="reach"/> weighs
    /// its layer reach + 1 at the vertex, one less a cell outward (Chebyshev), as a voxel chunk's layers do. All nought when
    /// no land is near.
    /// </summary>
    internal static float[] Weights(Func<int, int, int?> layerAt, int reach)
    {
        float[] weights = new float[Layers.Length];
        float total = 0;
        for (int dz = -reach; dz <= reach; dz++)
        for (int dx = -reach; dx <= reach; dx++)
        {
            if (layerAt(dx, dz) is not int layer) continue;
            float weight = reach + 1 - Math.Max(Math.Abs(dx), Math.Abs(dz));
            weights[layer] += weight;
            total += weight;
        }

        if (total > 0)
        {
            for (int layer = 0; layer < weights.Length; layer++) weights[layer] /= total;
        }

        return weights;
    }
}

/// <summary>
/// Where the far field's ice meets its banks (#11455; liquid water is the heightfield's water channel since #11496, cut at
/// the bank per pixel by the Engine). The heightfield gives each triangle one material, the one most of its corners have,
/// so ice drawn as its own material followed whole eight-metre triangles and its shore zigzagged a cell wide. Ice is
/// instead the last layer of the far ground's palette (<see cref="FarPalette.IceLayer"/>), and a vertex weighs it by how far it
/// lies from the waterline (<see cref="At"/>). The shares cross a half where those
/// distances, interpolated across a triangle as the ground between its corners is, cross nought, so the waterline is drawn
/// per pixel where the bank's slope crosses the water: a straight shore is a straight line at any angle. Pure, for the workers.
/// </summary>
internal static class FarShore
{
    /// <summary>The far ice's flat map in the walking ground's set (authoring/tools/generators/make-far-layers.py).</summary>
    internal const string IceMap = "far-ice";

    /// <summary>
    /// How far from the waterline, in cells either way, a shore vertex's water share goes from a half to all or none: about
    /// one edge, so the shares change from water to land across the shore's triangles and the far field's contrast
    /// (<see cref="LayerContrast"/>) keeps the line some two metres wide, while a vertex within a cell of the line is
    /// weighed by its true distance (the line then lies within about half a metre of the bank's crossing; TerrainResidency).
    /// </summary>
    internal const double WidthCells = 1d;

    /// <summary>
    /// The far ground palette's weight contrast: how sharply a pixel goes over from one layer to the next as their weights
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
