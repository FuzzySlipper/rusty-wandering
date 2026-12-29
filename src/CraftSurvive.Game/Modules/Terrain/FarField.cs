using System.Globalization;
using System.Numerics;
using CraftSurvive.Game.Modules.Content;
using CraftSurvive.Game.Modules.World;
using CraftSurvive.Game.Modules.WorldGen;
using Rusty.Engine;
using Rusty.Engine.Heightfields;
using RustyWorlds.Land;

namespace CraftSurvive.Game.Modules.Terrain;

/// <summary>
/// The land beyond the drawn chunks (#9548), as an Engine heightfield (#9850, rusty-engine #9842): the
/// generated height every eight metres, sunk under the near ground about the player, made of what the far
/// rules say (<see cref="FarGround"/>), drawn as one ring of grid tiles in the scene out to the view
/// distance, with the walking ground's four terrain layers blended by per-vertex weights, ice as one more layer weighed
/// by its depth so its shore is drawn where the bank crosses it (<see cref="FarShore"/>, #11455), liquid water on the
/// heightfield's water channel over a bed of sand, cut at the bank per pixel and moving as the near water does
/// (<see cref="FarWater"/>, #11496), and steep rock as the cliff material, which lays the rock's map by each facet's own
/// plane (#11246). It has no collision and nothing lives on it. It stands in the walking session
/// at the world's origin, so a rebase moves nothing, and its tiles are sampled on the streamer's workers.
/// </summary>
internal sealed class FarField : IDisposable
{
    /// <summary>One far chunk column, in metres: a tile of sixteen far cells.</summary>
    internal const int ChunkMetres = (int)FarGround.CellMetres * TerrainConstants.ChunkEdgeLength;

    /// <summary>How many far chunk columns it reaches each way from the player's by default: a mile and a half.</summary>
    internal const int DefaultRadiusChunks = 12;

    /// <summary>
    /// The farthest it draws from the player at a radius: whole chunk columns about the player's, so up
    /// to one more column each way, to the corner of the square.
    /// </summary>
    internal static double FarthestMetres(int radiusChunks) => Math.Sqrt(2) * (Math.Max(1, radiusChunks) + 1) * ChunkMetres;

    /// <summary>Cells along a tile's side: one far chunk column.</summary>
    private const uint TileCells = (uint)TerrainConstants.ChunkEdgeLength;
    /// <summary>
    /// The materials' indices. Water and ice were their own materials (1 and 2) until #11455, now the water channel and an ice
    /// layer; the dry and town ground sets (3 and 7) are the one ground palette's since #11498 (FarPalette).
    /// </summary>
    private const uint GroundIndex = 0, CliffIndex = 4;

    /// <summary>A canyon's far walls (#11288): each bedded rock's cliff material, banded by its beds.</summary>
    private const uint SandstoneCliffIndex = 5, LimestoneCliffIndex = 6;

    /// <summary>The far cliffs' shader (#11246): the stone map laid by each facet's own plane.</summary>
    internal const string CliffShaderPath = "shaders/far-cliff.wgsl";
    /// <summary>
    /// How many sampled tiles are committed to the Engine an update: each costs the Engine's copy and meshing on the update
    /// thread, so 64 at once (a ring coming back after a cave, #10907) was some 25 ms; 16 still fills a fresh ring in a few
    /// updates.
    /// </summary>
    private const int CommitsPerUpdate = 16;
    /// <summary>The ring's focus moves onto the player once they are this far from it.</summary>
    private const double FocusStepMetres = FarGround.CellMetres;
    /// <summary>The ground's textures repeat in metres (one heightfield unit), as on the walking ground.</summary>
    private const double TextureUnitMetres = 1d;

    /// <summary>What the workers sample by: the sunk zone, replaced before the tiles it changes are invalidated.</summary>
    private sealed record Frame((double X, double Z) SinkCentre, double Inner, double Outer, FarmSeason Season);

    private readonly IEngineContext engine;
    private readonly Func<SpatialSession> walking;
    private readonly Sampler sampler;
    private readonly TerrainGroundMaterials ground;
    private readonly Material cliff, sandstoneCliff, limestoneCliff, water;
    private readonly RenderResource cliffShader;
    private readonly List<RenderResource> palettes = [];
    private Heightfield? heightfield;
    private HeightfieldStreamer? streamer;
    private int radiusChunks = DefaultRadiusChunks;
    private double sinkInner, sinkOuter;
    private (double X, double Z) sinkCentre = (double.NaN, double.NaN);
    private (double X, double Z) focus = (double.NaN, double.NaN);

    /// <param name="walking">The walking session: the heightfield stands at the world's origin in its frame.</param>
    /// <param name="waters">The water owner: where its stage has frozen water or left a bed dry (#9878), the far field shows it.</param>
    /// <param name="water">The water channel's material (#11496): the near water's far variant (Water.WaterSurfaces.FarMaterial).</param>
    /// <param name="seaShare">Returns the Engine sea's share (0..1) at a world coordinate when <c>engine.Ocean</c> is active (#12715); null or 0 draws calm sea on the heightfield.</param>
    internal FarField(IEngineContext engine, ProductContent content, TerrainRecipe recipe, Func<SpatialSession> walking, Water.WaterModel waters,
        Material water, Func<double, double, float>? seaShare = null)
    {
        this.water = water ?? throw new ArgumentNullException(nameof(water));
        this.engine = engine ?? throw new ArgumentNullException(nameof(engine));
        this.walking = walking ?? throw new ArgumentNullException(nameof(walking));
        ArgumentNullException.ThrowIfNull(recipe);
        ArgumentNullException.ThrowIfNull(waters);
        (sinkInner, sinkOuter) = FarGround.SinkBand(TerrainConstants.RequestedChunkRadius * TerrainConstants.ChunkEdgeLength);
        ground = new TerrainGroundMaterials(engine, content, TextureUnitMetres, GroundTextureSet.Walking);
        sampler = new Sampler(recipe, waters, (int)ground.Settings.TransitionCells, seaShare);
        RenderResource? madeShader = null;
        try
        {
            madeShader = engine.Graphics.OpenResource(new RenderResourceRequest(CliffShaderPath)).Handle;
            // The rock layer's own map, tile and sharpness (the far palette's rock layer), sampled by the shader itself.
            string rock = TerrainLayers.Names[TerrainLayers.Layer(BlockId.Stone)];
            (RenderResource map, float tile, float sharpness) = ground.Map(rock);
            cliff = ground.PlainWithShader(rock, new MaterialShader(madeShader, new Vector4(tile, sharpness, 0f, 0f), Vector4.Zero,
                Vector4.Zero, Vector4.Zero, map, default(RenderResourceReference)));
            // A canyon's far walls (#11288): the bedded rock's map, banded by each rock's beds as the near walls are.
            (RenderResource bedded, float beddedTile, float beddedSharpness) = ground.Map(BeddedRock.MapName);
            RenderResource palette = engine.Graphics.OpenResource(new RenderResourceRequest(BeddedRock.PalettePath, TextureFilter.Nearest, TextureWrap.Clamp)).Handle;
            palettes.Add(palette);
            Material BeddedCliff(BlockId rockBlock) =>
                ground.PlainWithShader(BeddedRock.MapName, new MaterialShader(madeShader, new Vector4(beddedTile, beddedSharpness, 0f, 0f),
                    new Vector4(BeddedRock.FormationMetres, BeddedRock.BedsPerFormation, BeddedRock.Salt, BeddedRock.BedStrength),
                    new Vector4(BeddedRock.MapMean, BeddedRock.PaletteRow(rockBlock)), Vector4.Zero, bedded, palette));

            sandstoneCliff = BeddedCliff(BlockId.BeddedSandstone);
            limestoneCliff = BeddedCliff(BlockId.BeddedLimestone);
            cliffShader = madeShader;
        }
        catch
        {
            ground.Dispose();
            madeShader?.Dispose();
            throw;
        }

        Publish();
    }

    /// <summary>How many far chunk columns it reaches each way: the view distance (#9759), taken on the next follow.</summary>
    internal int RadiusChunks
    {
        get => radiusChunks;
        set
        {
            int next = Math.Max(1, value);
            if (next == radiusChunks) return;
            radiusChunks = next;
            // The ring reaches the view distance: made again with the new reach on the next follow.
            Release();
        }
    }

    /// <summary>The near ground's edge, in metres from the player: the sunk zone keeps short of it, so the join stays under the fog.</summary>
    internal double NearEdgeMetres
    {
        set
        {
            (double inner, double outer) = FarGround.SinkBand(value);
            if (inner == sinkInner && outer == sinkOuter) return;
            double before = sinkOuter;
            (sinkInner, sinkOuter) = (inner, outer);
            Publish();
            InvalidateAround(sinkCentre, Math.Max(Changed(before), Changed(sinkOuter)));
        }
    }

    /// <summary>Where the sunk zone is centred, and how far its band reaches (Chebyshev metres): the near water squares to it (#9877).</summary>
    internal (double X, double Z) SinkCentre => sinkCentre;

    internal double SinkOuter => sinkOuter;

    /// <summary>How far a move of the sunk zone changes the far field: its band, or the near water's square, whichever reaches farther.</summary>
    private static double Changed(double outer) =>
        Math.Max(outer, (Water.NearWaterSquare.TileRadius(outer) + 1.0) * Water.NearWaterSquare.TileMetres);

    /// <summary>Keeps the ring centred on the player, and the sunk zone under them.</summary>
    internal void Follow(long worldX, long worldZ)
    {
        if (heightfield is null) Build(worldX, worldZ);
        if (Math.Max(Math.Abs(worldX - focus.X), Math.Abs(worldZ - focus.Z)) >= FocusStepMetres)
        {
            focus = (worldX, worldZ);
            engine.Heightfield.SetFocus(new HeightfieldFocusRequest(heightfield!, HeightfieldFocus.At(worldX, worldZ)));
        }

        if (!double.IsNaN(sinkCentre.X)
            && Math.Max(Math.Abs(worldX - sinkCentre.X), Math.Abs(worldZ - sinkCentre.Z)) < FarGround.SinkFollowStepMetres) return;
        (double X, double Z) previous = sinkCentre;
        sinkCentre = (worldX, worldZ);
        // The frame the workers sample by changes first, so nothing invalidated is sampled again by the old one.
        Publish();
        InvalidateAround(previous, Changed(sinkOuter));
        InvalidateAround(sinkCentre, Changed(sinkOuter));
    }

    /// <summary>Commits a bounded number of sampled tiles and starts sampling the next.</summary>
    internal void Advance() => streamer?.Update();

    internal string Readout()
    {
        if (heightfield is null || streamer is null) return "farField=none";
        HeightfieldReadout read = engine.Heightfield.Read(heightfield);
        return string.Create(CultureInfo.InvariantCulture,
            $"farField tiles={read.DrawnTiles}/{read.ResidentTiles}+{read.PendingTiles}pending vertices={read.Vertices} sampleMB={read.SampleBytes / 1048576.0:F1} meshMB={read.MeshBytes / 1048576.0:F1} inFlight={streamer.InFlight} committed={streamer.Committed} ignored={streamer.Ignored} sampleMs={streamer.SampleMilliseconds:F0} settled={read.Settled && streamer.InFlight == 0} radius={radiusChunks} sink={sinkInner:F0}-{sinkOuter:F0}m centre={sinkCentre.X:F0},{sinkCentre.Z:F0}");
    }

    public void Dispose()
    {
        Release();
        // The set disposes the cliff material it made; the shader goes after the material drawn through it.
        ground.Dispose();
        cliffShader.Dispose();
        foreach (RenderResource palette in palettes) palette.Dispose();
    }

    private void Build(long worldX, long worldZ)
    {
        double reach = (radiusChunks + 1) * (double)ChunkMetres;
        heightfield = engine.Heightfield.Create(new HeightfieldCreateRequest(TileCells,
            new HeightfieldRing[] { new(FarGround.CellMetres, reach) },
            new HeightfieldMaterial[]
            {
                new(GroundIndex, ground.LayeredOf(FarPalette.Layers, FarShore.LayerContrast)), new(CliffIndex, cliff),
                new(SandstoneCliffIndex, sandstoneCliff), new(LimestoneCliffIndex, limestoneCliff),
            },
            RenderLayer.Scene, Vector3.Zero, 1f, HeightfieldFocus.At(worldX, worldZ))
            with { Session = walking(), Anchor = new WorldOriginGlobalPosition(0, 0, 0, 0, 0, 0), Water = water });
        streamer = new HeightfieldStreamer(engine.Heightfield, heightfield, sampler, CommitsPerUpdate);
        focus = (worldX, worldZ);
        if (!visible)
        {
            engine.Heightfield.SetVisible(new HeightfieldVisibilityRequest(heightfield, false));
        }
    }

    /// <summary>Whether the far ground is drawn; hidden, it keeps its tiles and focus, so showing it again costs nothing.</summary>
    private bool visible = true;

    internal void Show(bool drawn)
    {
        visible = drawn;
        if (heightfield is not null)
        {
            engine.Heightfield.SetVisible(new HeightfieldVisibilityRequest(heightfield, drawn));
        }
    }

    private void Release()
    {
        streamer?.Dispose();
        streamer = null;
        heightfield?.Dispose();
        heightfield = null;
        focus = (double.NaN, double.NaN);
    }

    private void Publish() => sampler.Current = new Frame(sinkCentre, sinkInner, sinkOuter, season);

    private FarmSeason season = FarmSeason.EarlySummer;

    /// <summary>
    /// The season the fields show from afar (#11498, FarPalette.Field), as the near crops do (TerrainWorld.FarmSeason): setting
    /// it samples the ring's tiles again.
    /// </summary>
    internal FarmSeason Season
    {
        get => season;
        set
        {
            if (value == season) return;
            season = value;
            Publish();
            InvalidateAround(focus, (radiusChunks + 1) * (double)ChunkMetres);
        }
    }

    /// <summary>
    /// The water froze, thawed, ran dry or came back over these areas (#9878): the tiles under them that
    /// the ring holds are sampled again.
    /// </summary>
    internal void InvalidateWater(IReadOnlyList<Water.WaterBounds> changed)
    {
        if (heightfield is null || double.IsNaN(focus.X)) return;
        double reach = (radiusChunks + 1) * (double)ChunkMetres;
        foreach (Water.WaterBounds area in changed)
        {
            if (area.MaxX < focus.X - reach || area.MinX > focus.X + reach || area.MaxZ < focus.Z - reach || area.MinZ > focus.Z + reach) continue;
            engine.Heightfield.Invalidate(new HeightfieldInvalidateRequest(heightfield, area.MinX, area.MinZ, area.MaxX, area.MaxZ));
        }
    }

    /// <summary>Invalidates every tile in the current ring (e.g. when <c>engine.Ocean</c> activates or falls back to calm sea, #12715).</summary>
    internal void InvalidateAll() => InvalidateAround(focus, (radiusChunks + 1) * (double)ChunkMetres);

    /// <summary>Evaluates one world column through the live far-field water ownership rules (used by regression tests, #12715 R12715-1).</summary>
    internal (double Ground, double WaterTop, bool OceanSea, bool Frozen) SampleWaterColumn(double x, double z) =>
        sampler.SampleColumnWater(x, z);

    private void InvalidateAround((double X, double Z) centre, double extent)
    {
        if (heightfield is null || double.IsNaN(centre.X)) return;
        engine.Heightfield.Invalidate(new HeightfieldInvalidateRequest(heightfield,
            centre.X - extent, centre.Z - extent, centre.X + extent, centre.Z + extent));
    }

    /// <summary>
    /// One tile's samples on a worker: the generated ground's top face at every vertex and one more each side, less
    /// the sink, raised to the ice where water is frozen; liquid water's level on the water channel, carried one vertex
    /// over the bank (<see cref="FarWater"/>), and its current, fetch and swell for the far shader; per vertex the far
    /// rules' materials about it, each a terrain layer, weighed by nearness over the ground's transition reach as a voxel
    /// chunk's layer weights are (so patches blend over the same width), a liquid water's bed as sand, and ice by its depth.
    /// It reads only the recipe's height and geography (the map and region tiles, whose cache is
    /// concurrent; not the recipe's memo tables for trees, column bands, chunk content or crossings,
    /// which only the voxel chunk generator touches) and the published frame.
    /// </summary>
    private sealed class Sampler(TerrainRecipe recipe, Water.WaterModel waters, int transitionCells, Func<double, double, float>? seaShare) : IHeightfieldSampler
    {
        private Frame frame = new((double.NaN, double.NaN), 0, 1, FarmSeason.EarlySummer);

        internal Frame Current
        {
            get => Volatile.Read(ref frame);
            set => Volatile.Write(ref frame, value);
        }

        internal (double Ground, double WaterTop, bool OceanSea, bool Frozen) SampleColumnWater(double x, double z)
        {
            if (Math.Abs(x) > recipe.Radius || Math.Abs(z) > recipe.Radius)
                return (double.NaN, double.NegativeInfinity, false, false);
            double drawnGround = recipe.ContinuousHeightAt((long)Math.Floor(x), (long)Math.Floor(z)) + FarGround.GroundTopFace;
            MapSample geo = recipe.Geography(x, z);
            (double top, bool isOceanSea, bool isFrozen) = ResolveColumnWater(x, z, drawnGround, geo, inNearSquare: false);
            return (drawnGround, top, isOceanSea, isFrozen);
        }

        private (double WaterTop, bool OceanSea, bool Frozen) ResolveColumnWater(double x, double z, double drawnGround, MapSample geo, bool inNearSquare)
        {
            if (inNearSquare) return (double.NegativeInfinity, false, false);
            double usualTop = FarGround.WaterTop(geo);
            double floodTop = waters.FloodLevel(x, z);
            bool flooded = floodTop > drawnGround && floodTop > usualTop;
            double top = Math.Max(usualTop, floodTop);
            bool isFrozen = false;
            WaterBody body = WaterBody.None;

            // The stage's ice and dry beds (#9878): a dry bed draws as ground, frozen water as ice;
            // frozen water is never overwritten by an overbank flood, matching WaterModel.Sample.
            if (top > drawnGround)
            {
                (bool ice, bool dry) = waters.State(geo, x, z);
                if (usualTop > drawnGround && ice)
                {
                    top = usualTop;
                    isFrozen = true;
                    flooded = false;
                    body = WaterRules.Body(geo, drawnGround - FarGround.GroundTopFace);
                }
                else if (flooded)
                {
                    body = WaterBody.River;
                }
                else if (dry)
                {
                    top = double.NegativeInfinity;
                }
                else
                {
                    body = WaterRules.Body(geo, drawnGround - FarGround.GroundTopFace);
                }
            }

            // A stream the near water draws as a ribbon (#10191) is too narrow for the far cells: its deepest water met
            // a vertex here and there and drew as separate squares (#11387), so it is left out of the far field.
            if (!flooded && geo.InRiver && top > drawnGround && top == geo.RiverSurface
                && waters.ReachWidth(geo.RiverReach) < Water.StreamRibbons.WidestMetres)
            {
                top = double.NegativeInfinity;
                body = WaterBody.None;
            }

            // Where engine.Ocean owns the sea (#12715, R12715-1), apply the common EffectiveSeaShare rule so winning
            // floods and raised inland surfaces on coastal banks stay visible instead of being hidden or dipped.
            bool isOceanSea = false;
            if (seaShare is not null && !isFrozen && top > drawnGround)
            {
                float share = Water.OceanCoast.EffectiveSeaShare(seaShare(x, z), body, top, drawnGround, isFrozen);
                if (share >= 1f)
                {
                    isOceanSea = true;
                    top = double.NegativeInfinity;
                }
                else if (share > Water.OceanCoast.MouthDipStartShare)
                {
                    top -= Water.OceanCoast.MouthDip(share);
                }
            }

            return (top, isOceanSea, isFrozen);
        }

        public void Sample(HeightfieldTileRequest tile, HeightfieldTileSamples samples)
        {
            Frame now = Current;
            int side = tile.Side, reach = transitionCells;
            // A lattice reaching the transition and a cell beyond and a cell more (for each material's slope).
            int border = reach + 2, span = side + (2 * border);
            double[] ground = new double[span * span];
            double[] waterTop = new double[span * span];
            bool[] frozen = new bool[span * span];
            bool[] inNear = new bool[span * span];
            bool[] oceanSea = new bool[span * span];
            MapSample[] geography = new MapSample[span * span];
            int At(int i, int j) => ((j + border) * span) + i + border;
            for (int j = -border; j < side + border; j++)
            for (int i = -border; i < side + border; i++)
            {
                int at = At(i, j);
                double x = tile.SampleX(i), z = tile.SampleZ(j);
                if (Math.Abs(x) > recipe.Radius || Math.Abs(z) > recipe.Radius)
                {
                    ground[at] = double.NaN;
                    continue;
                }

                ground[at] = recipe.ContinuousHeightAt((long)Math.Floor(x), (long)Math.Floor(z)) + FarGround.GroundTopFace;
                geography[at] = recipe.Geography(x, z);
                // Inside the near water's square the near surfaces draw the water (#9877): here only the bed.
                // A flood (#9880) stands over its floodplain beyond the near square as well.
                inNear[at] = !double.IsNaN(now.SinkCentre.X) && Water.NearWaterSquare.CoversInside(now.SinkCentre, now.Outer, x, z);
                (waterTop[at], oceanSea[at], frozen[at]) = ResolveColumnWater(x, z, ground[at], geography[at], inNear[at]);
            }

            bool[] traced = new bool[span * span];
            TraceRivers(tile, now, border, span, ground, waterTop, frozen, traced);
            if (seaShare is not null)
            {
                for (int j = -border; j < side + border; j++)
                for (int i = -border; i < side + border; i++)
                {
                    int at = At(i, j);
                    if (!traced[at] || frozen[at]) continue;
                    float share = Water.OceanCoast.EffectiveSeaShare(
                        seaShare(tile.SampleX(i), tile.SampleZ(j)),
                        WaterBody.River,
                        waterTop[at],
                        ground[at],
                        frozen[at]);
                    if (share >= 1f)
                    {
                        oceanSea[at] = true;
                        traced[at] = false;
                        waterTop[at] = double.NegativeInfinity;
                    }
                    else if (share > Water.OceanCoast.MouthDipStartShare)
                    {
                        waterTop[at] -= Water.OceanCoast.MouthDip(share);
                    }
                }
            }

            bool Liquid(int at) => !double.IsNaN(ground[at]) && !frozen[at] && (traced[at] || waterTop[at] > ground[at]);
            bool Ice(int at) => !double.IsNaN(ground[at]) && frozen[at] && (traced[at] || waterTop[at] > ground[at]);
            for (int j = -1; j <= side; j++)
            for (int i = -1; i <= side; i++)
            {
                int at = At(i, j);
                if (double.IsNaN(ground[at]))
                {
                    samples.SetHeight(i, j, float.NaN);
                    continue;
                }

                double x = tile.SampleX(i), z = tile.SampleZ(j);
                double sink = double.IsNaN(now.SinkCentre.X) ? 0
                    : FarGround.Sink(Math.Max(Math.Abs(x - now.SinkCentre.X), Math.Abs(z - now.SinkCentre.Z)), now.Inner, now.Outer,
                        Rise(ground, at, span));
                // The real bed under liquid water (#11496): the water channel draws the water over it. Ice is the ground's
                // own top, raised to the ice. A traced river's line (#11387) is a channel cut under its water.
                double height = Ice(at) ? (traced[at] ? waterTop[at] : Math.Max(ground[at], waterTop[at]))
                    : Liquid(at) && traced[at] ? waterTop[at] - TracedBedMetres : ground[at];
                samples.SetHeight(i, j, (float)(height - sink));
                if (FarWater.Level(Liquid(at), waterTop[at], inNear[at] || Ice(at), height, NeighbourTop(at)) is double level)
                {
                    // On a sea-covered vertex beside a river mouth, dip the carried water level under engine.Ocean (#12715).
                    double drawnLevel = oceanSea[at] ? Math.Min(level, WaterRules.SeaSurface - Water.OceanCoast.MouthDipMetres) : level;
                    samples.SetWaterHeight(i, j, (float)(drawnLevel - sink));
                }
                // What the far shader's flow ripples read (water-flow.wgsl FAR): a carried bank vertex has none.
                if (i < 0 || j < 0 || i >= side || j >= side || !Liquid(at)) continue;
                Water.WaterSample here = waters.Sample((long)Math.Floor(x), (long)Math.Floor(z), ground[at] - FarGround.GroundTopFace, geography[at]);
                samples.SetWaterData(i, j, FarWater.Data(here.CurrentX, here.CurrentZ, waters.Exposure(here)));
            }

            // The highest liquid water's level among a vertex's eight neighbours, or negative infinity.
            double NeighbourTop(int at)
            {
                double best = double.NegativeInfinity;
                for (int dz = -1; dz <= 1; dz++)
                for (int dx = -1; dx <= 1; dx++)
                {
                    int near = at + (dz * span) + dx;
                    if ((dx != 0 || dz != 0) && Liquid(near)) best = Math.Max(best, waterTop[near]);
                }

                return best;
            }

            // Each cell's ground layer (FarPalette) within the transition reach of the tile and a cell beyond: a liquid water's bed
            // is sand, as the near ground's is (VegetationGround); null for none or ice.
            int margin = reach + 1, layerSpan = side + (2 * margin);
            int?[] grounds = new int?[layerSpan * layerSpan];
            uint?[] cliffs = new uint?[layerSpan * layerSpan];
            for (int j = -margin; j < side + margin; j++)
            for (int i = -margin; i < side + margin; i++)
            {
                int at = At(i, j);
                double height = ground[at];
                FarCover? natural = null;
                int cell = ((j + margin) * layerSpan) + i + margin;
                if (!double.IsNaN(height) && waterTop[at] <= height && !traced[at])
                {
                    double rise = Rise(ground, at, span);
                    natural = FarGround.At(recipe, tile.SampleX(i), tile.SampleZ(j), geography[at], rise, height - FarGround.GroundTopFace,
                        tile.CellSize, now.Season);
                    // A canyon's wall, its cliffs and ledges alike, is its bedded rock's cliff material (#11288): the far
                    // field's eight-metre cells would otherwise switch between rock and ground at every step of the wall.
                    cliffs[cell] = geography[at].CanyonWall > 0
                        ? TerrainRecipe.BeddedRock(geography[at]) == BlockId.BeddedLimestone ? LimestoneCliffIndex : SandstoneCliffIndex
                        : FarGround.Cliff(natural.Value.Block, rise, tile.CellSize) ? CliffIndex : null;
                }

                grounds[cell] = Liquid(at) ? FarPalette.SandLayer : natural?.Layer;
            }

            for (int j = 0; j < side; j++)
            for (int i = 0; i < side; i++)
            {
                int vi = i, vj = j;
                if (double.IsNaN(ground[At(i, j)])) continue;
                int? LayerAt(int dx, int dz) => grounds[((vj + dz + margin) * layerSpan) + vi + dx + margin];
                FarShore.Point? PointAt(int dx, int dz)
                {
                    int near = At(vi + dx, vj + dz);
                    return double.IsNaN(ground[near]) ? null
                        : new FarShore.Point(ground[near], waterTop[near], Ice(near), traced[near], frozen[near]);
                }

                // Ice is a layer of the palette (#11455), weighed by its depth, so its shore is drawn where the bank crosses it
                // rather than along whole triangles; the ground's own layers take the rest. Liquid water is the water channel's.
                (float water, _) = FarShore.At(PointAt, tile.CellSize);

                // One ground palette, each ground its own layer (FarPalette, #11498). A cliff (#11246) draws in the cliff material
                // instead, which lays the rock's map by each facet's own plane, unless the vertex weighs ice: the cliff material
                // has none, so a cliff's foot at the ice draws as the palette's ground.
                if (water <= 0f && cliffs[((vj + margin) * layerSpan) + vi + margin] is uint cliffIndex) samples.SetMaterial(i, j, cliffIndex);
                float[] weights = FarPalette.Weights(LayerAt, reach);
                for (int layer = 0; layer < FarPalette.IceLayer; layer++) samples.SetLayerWeight(i, j, layer, weights[layer] * (1f - water));
                samples.SetLayerWeight(i, j, FarPalette.IceLayer, water);
            }
        }

        /// <summary>
        /// Draws each river the near water's lattice draws (#11387) along its shaped centreline (<see cref="FarRiverTrace"/>),
        /// so it runs on as one stream however narrow it is beside the far cells: a traced vertex the lattice left dry draws
        /// its water at the river's own level, below its ground, unless the ground stands more than
        /// <see cref="TracedDeepestMetres"/> over it (a vertex up a gorge's wall). The near water's square, a dry bed and a
        /// stream drawn only as a ribbon are left out, as for the lattice's own water; frozen water draws as ice.
        /// </summary>
        private void TraceRivers(HeightfieldTileRequest tile, Frame now, int border, int span, double[] ground, double[] waterTop,
            bool[] frozen, bool[] traced)
        {
            if (recipe.Regions?.Drainage is not MapDrainage drainage) return;
            double cell = tile.CellSize, x0 = tile.SampleX(0), z0 = tile.SampleZ(0), extent = (tile.Side - 1) * cell;
            double pad = (border + 1) * cell;
            IReadOnlyList<Reach> reaches = drainage.Network.Reaches;
            foreach (int reach in drainage.ReachesWithin(x0 - pad, z0 - pad, x0 + extent + pad, z0 + extent + pad))
            {
                if (reach >= reaches.Count || reaches[reach].Width < Water.StreamRibbons.WidestMetres) continue;
                foreach (FarRiverTrace.Vertex vertex in FarRiverTrace.Trace(Centreline(drainage, reach), x0, z0, cell, -border, tile.Side - 1 + border))
                {
                    int at = ((vertex.J + border) * span) + vertex.I + border;
                    if (traced[at] || double.IsNaN(ground[at]) || waterTop[at] > ground[at]) continue;
                    double x = x0 + (vertex.I * cell), z = z0 + (vertex.J * cell);
                    if (!double.IsNaN(now.SinkCentre.X) && Water.NearWaterSquare.CoversInside(now.SinkCentre, now.Outer, x, z)) continue;
                    MapSample river = recipe.Geography(vertex.X, vertex.Z);
                    if (!river.InRiver || river.RiverSurface < FarGround.WaterTop(river)) continue;
                    if (ground[at] - river.RiverSurface > TracedDeepestMetres) continue;
                    (bool ice, bool dry) = waters.State(river, vertex.X, vertex.Z);
                    if (dry) continue;
                    waterTop[at] = river.RiverSurface;
                    frozen[at] = ice;
                    traced[at] = true;
                }
            }
        }

        /// <summary>
        /// How far a traced river's line is cut under its water (metres, #11387 with #11496): enough that its water shows
        /// down the line between banks that stand over it.
        /// </summary>
        private const double TracedBedMetres = 0.5;

        /// <summary>The most a traced vertex's ground may stand over its river's water and still draw it (metres): one far cell.</summary>
        private const double TracedDeepestMetres = FarGround.CellMetres;

        /// <summary>How many shaped centrelines are kept before the cache is emptied: the far ring's reaches, about.</summary>
        private const int CentrelineCacheLimit = 2048;

        /// <summary>The shaped centrelines the workers traced lately, shared between them.</summary>
        private readonly System.Collections.Concurrent.ConcurrentDictionary<(MapDrainage, int), RiverPoint[]> centrelines = new();

        private RiverPoint[] Centreline(MapDrainage drainage, int reach)
        {
            if (centrelines.Count > CentrelineCacheLimit) centrelines.Clear();
            return centrelines.GetOrAdd((drainage, reach), key => key.Item1.Shaped(key.Item2));
        }

        /// <summary>How far a lattice point's ground rises or falls to its steepest land neighbour, metres (0 for none).</summary>
        private static double Rise(double[] ground, int at, int span)
        {
            double height = ground[at], rise = 0;
            if (double.IsNaN(height)) return 0;
            foreach (int neighbour in (ReadOnlySpan<int>)[at - 1, at + 1, at - span, at + span])
            {
                if (!double.IsNaN(ground[neighbour])) rise = Math.Max(rise, Math.Abs(ground[neighbour] - height));
            }

            return rise;
        }

    }
}
