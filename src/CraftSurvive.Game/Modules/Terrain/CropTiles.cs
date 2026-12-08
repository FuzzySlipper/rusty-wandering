using System.Globalization;
using System.Numerics;
using CraftSurvive.Game.Modules.Content;
using CraftSurvive.Game.Modules.WorldGen;
using Rusty.Engine;
using Rusty.Engine.VegetationTiles;

namespace CraftSurvive.Game.Modules.Terrain;

/// <summary>
/// The crops of the walked fields (#11428), as Engine vegetation records: grain and root crops in rows running the way the
/// field's furrows run (<see cref="FarmFields.Rows"/>), hay and the fallow's weeds scattered, never on a headland, a lane or
/// an edited column. A record names its crop, its field's sowing and a variant, never its phase: the season
/// (<see cref="Season"/>) sets which species each layer shows, so switching the season swaps the looks and keeps the records,
/// and a bare layer is not grown. Placed on the tiles' workers from pure hashes, like <see cref="PlantTiles"/>.
/// </summary>
internal sealed class CropTiles : IDisposable
{
    private const double TileMetres = 32;
    private const uint TileCells = 8;

    /// <summary>Crops are drawn this far, thinned from <see cref="ThinFrom"/> to <see cref="ThinShare"/> at the reach, shrinking away over the last <see cref="FadeShare"/>.</summary>
    internal const float Reach = 128;
    private const float ThinFrom = 40, ThinShare = 0.25f, ThinMaxScale = 2, FadeShare = 0.15f;

    /// <summary>Each crop's spacing: across its rows and along them (m); hay and the fallow's weeds stand one to a cell of the first.</summary>
    private static readonly (double Across, double Along, bool InRows, double Kept)[] Spacing =
    [
        (0.6, 0.45, true, 1),
        (0.8, 0.5, true, 1),
        (0.8, 0.8, false, 1),
        (1.2, 1.2, false, 0.5),
    ];

    /// <summary>How far a plant strays from its place in a row: along it, and across it (shares of the spacing).</summary>
    private const double AlongJitter = 0.35, AcrossJitter = 0.08;

    /// <summary>The field probe's spacing (m): a field narrower than this could be missed, and none is (its shorter side is at least 12 m).</summary>
    private const double ProbeMetres = 2;

    private const float Sink = 0.05f;
    private const double ScaleMinimum = 0.85, ScaleMaximum = 1.15;

    /// <summary>Layer keys: one per crop, sowing and variant.</summary>
    private const uint CropBase = 0x900, Variants = 2;
    private const uint MaximumPerLayer = 65_536;
    private const int CommitsPerUpdate = 8;
    private const double FocusStepMetres = 4;
    private const float CellCentre = 0.5f;

    private const float WindBend = 0.06f, WindFlutter = 0.06f, Roughness = 0.9f;
    private static readonly Color White = new(1, 1, 1, 1);
    private const string ModelsFolder = "models/";
    private const ulong PlacementSeed = 0x5EED_F10A_0000_0003UL;

    private readonly IEngineContext engine;
    private readonly Func<TerrainOverlayState> overlay;
    private readonly Material plain;
    private readonly PropMaterials textured;
    private readonly List<MeshResource> meshes = [];
    private readonly Dictionary<string, Appearance[]> looks = [];
    private readonly VegetationField crops, bounds;
    private readonly VegetationStreamer streamer, boundStreamer;
    private (double X, double Z) focus;

    internal CropTiles(IEngineContext engine, ProductContent content, TerrainRecipe recipe, FarmFields fields, SpatialSession session,
        Func<TerrainOverlayState> overlay, VoxelAddress centre, FarmSeason season)
    {
        this.engine = engine ?? throw new ArgumentNullException(nameof(engine));
        this.overlay = overlay ?? throw new ArgumentNullException(nameof(overlay));
        plain = engine.Graphics.CreateMaterial(new MaterialRequest(White, default(RenderResourceReference), Roughness, White, Vector3.Zero, 0, true) with
        {
            FlatShading = true,
            WindBend = WindBend,
            WindFlutter = WindFlutter,
        });
        textured = new PropMaterials(engine, _ => new PropMaterials.Finish(Roughness, WindBend, WindFlutter));
        focus = (centre.X + CellCentre, centre.Z + CellCentre);
        crops = engine.Vegetation.Create(new VegetationFieldCreateRequest(session, TileMetres, TileCells, VegetationFocus.At(focus.X, centre.Y, focus.Z)));

        foreach (string name in FarmCalendar.AllSpecies)
        {
            FloraSpecies species = recipe.Forest.Catalog.Species.First(s => s.Name == name && s.Role == FloraRole.Crop);
            looks[name] = [.. species.Variants.Take((int)Variants).Select(variant =>
            {
                MeshResource mesh = engine.Graphics.CreateMeshResource(PropMesh.Read(content, ModelsFolder + species.Folder + "/" + variant + PropMesh.Suffix,
                    (role, texture) => texture is null ? plain : textured.For(role, texture)));
                meshes.Add(mesh);
                return engine.Graphics.CreateMeshAppearance(mesh);
            })];
        }

        Season = season;
        VegetationGround ground = new(recipe);
        streamer = new VegetationStreamer(engine, crops,
            new CropSampler(recipe, fields, ground, recipe.Configuration.Seed ^ PlacementSeed), Commit, CommitsPerUpdate);

        // The boundaries: each kind's meshes, one layer each, keyed in order.
        bounds = engine.Vegetation.Create(new VegetationFieldCreateRequest(session, BoundTileMetres, BoundTileCells, VegetationFocus.At(focus.X, centre.Y, focus.Z)));
        Dictionary<FieldBoundary, uint[]> boundKeys = [];
        uint next = BoundBase;
        foreach ((FieldBoundary kind, string[] names) in BoundaryMeshes)
        {
            List<uint> keys = [];
            foreach (string name in names)
            {
                FloraSpecies? species = recipe.Forest.Catalog.Species.FirstOrDefault(s => s.Name == name);
                IEnumerable<string> paths = species is null ? [ModelsFolder + FarmFolder + "/" + name + PropMesh.Suffix]
                    : species.Variants.Take(BoundVariants).Select(variant => ModelsFolder + species.Folder + "/" + variant + PropMesh.Suffix);
                foreach (string path in paths)
                {
                    MeshResource mesh = engine.Graphics.CreateMeshResource(PropMesh.Read(content, path, (role, texture) => texture is null ? plain : textured.For(role, texture)));
                    meshes.Add(mesh);
                    Appearance look = engine.Graphics.CreateMeshAppearance(mesh);
                    boundLooks.Add(look);
                    engine.Vegetation.SetLayer(new VegetationLayerRequest(bounds, next, look, default, 0, BoundReach) with
                    {
                        Grounds = ulong.MaxValue,
                        Fade = BoundReach * FadeShare,
                        MaximumInstances = MaximumPerLayer,
                        CastsShadows = true,
                    });
                    engine.Vegetation.SetLayerDetail(new VegetationLayerDetailRequest(bounds, next, ReadOnlyMemory<VegetationLod>.Empty, 0,
                        new[] { new VegetationThinningPoint(BoundThinFrom, 1), new VegetationThinningPoint(BoundReach, BoundThinShare) }, ThinMaxScale));
                    keys.Add(next++);
                }
            }

            boundKeys[kind] = [.. keys];
        }

        boundStreamer = new VegetationStreamer(engine, bounds,
            new BoundSampler(recipe, fields, ground, recipe.Configuration.Seed ^ BoundSeed, boundKeys), Commit, CommitsPerUpdate);
    }

    /// <summary>
    /// What draws each boundary (#11428): a hedgerow of the catalog's hedging shrubs; a dry-stone wall, until the kit has one,
    /// as a close-set line of field stones; a wattle fence as the town kit's panel (authoring/tools/generators/kit-to-prop-mesh.py).
    /// </summary>
    private static readonly (FieldBoundary Kind, string[] Meshes)[] BoundaryMeshes =
    [
        (FieldBoundary.Hedge, ["hazel", "holly", "bush"]),
        (FieldBoundary.Wall, ["scree-rock"]),
        (FieldBoundary.Wattle, ["wattle-fence"]),
    ];

    private const string FarmFolder = "farm";
    private const int BoundVariants = 2;
    private const double BoundTileMetres = 64;
    private const uint BoundTileCells = 8;

    /// <summary>Boundaries are drawn this far, thinned from <see cref="BoundThinFrom"/> to <see cref="BoundThinShare"/> at the reach.</summary>
    internal const float BoundReach = 220;
    private const float BoundThinFrom = 90, BoundThinShare = 0.5f;
    private const uint BoundBase = 0xA00;
    private const ulong BoundSeed = 0x5EED_F10A_0000_0004UL;
    private readonly List<Appearance> boundLooks = [];

    /// <summary>
    /// The season the crops show: setting it sets every layer's look to its crop's species for its sowing's phase, keeping the
    /// records; a bare layer is removed, and set again when its phase comes round.
    /// </summary>
    internal FarmSeason Season
    {
        get => season;
        set
        {
            season = value;
            // A season when every crop is bare hides the field instead: a field left with no layers drops its tiles, and would
            // sample them all again when the crops came back.
            bool allBare = Enum.GetValues<CropKind>().All(crop => Enumerable.Range(0, FarmCalendar.Sowings).All(sowing => FarmCalendar.Phase(crop, value, sowing) == CropPhase.Bare));
            barren = allBare;
            engine.Vegetation.SetVisible(new VegetationVisibilityRequest(crops, shown && !barren));
            if (allBare) return;
            foreach (CropKind crop in Enum.GetValues<CropKind>())
            for (int sowing = 0; sowing < FarmCalendar.Sowings; sowing++)
            {
                string? species = FarmCalendar.SpeciesOf(crop, FarmCalendar.Phase(crop, value, sowing));
                for (int variant = 0; variant < Variants; variant++)
                {
                    uint key = Key(crop, sowing, variant);
                    // A bare layer is not grown: its copies go, and its tiles' records stay for when it grows again.
                    if (species is null)
                    {
                        engine.Vegetation.RemoveLayer(new VegetationLayerRemoval(crops, key));
                        continue;
                    }

                    engine.Vegetation.SetLayer(new VegetationLayerRequest(crops, key, looks[species][variant], default, 0, Reach) with
                    {
                        Grounds = ulong.MaxValue,
                        Fade = Reach * FadeShare,
                        MaximumInstances = MaximumPerLayer,
                        CastsShadows = false,
                    });
                    engine.Vegetation.SetLayerDetail(new VegetationLayerDetailRequest(crops, key, ReadOnlyMemory<VegetationLod>.Empty, 0,
                        new[] { new VegetationThinningPoint(ThinFrom, 1), new VegetationThinningPoint(Reach, ThinShare) }, ThinMaxScale));
                }
            }
        }
    }

    private FarmSeason season;
    private bool shown = true, barren;

    /// <summary>Keeps the field centred on the player, re-asks the tiles under new edits, and streams tiles.</summary>
    internal void Follow(VoxelAddress centre, (long MinX, long MinZ, long MaxX, long MaxZ)? changed)
    {
        (double X, double Z) at = (centre.X + CellCentre, centre.Z + CellCentre);
        if (Math.Max(Math.Abs(at.X - focus.X), Math.Abs(at.Z - focus.Z)) >= FocusStepMetres)
        {
            focus = at;
            engine.Vegetation.SetFocus(new VegetationFocusRequest(crops, VegetationFocus.At(at.X, centre.Y, at.Z)));
            engine.Vegetation.SetFocus(new VegetationFocusRequest(bounds, VegetationFocus.At(at.X, centre.Y, at.Z)));
        }

        if (changed is var (minX, minZ, maxX, maxZ))
        {
            engine.Vegetation.Invalidate(new VegetationInvalidateRequest(crops, minX - 1, minZ - 1, maxX + 1, maxZ + 1));
            engine.Vegetation.Invalidate(new VegetationInvalidateRequest(bounds, minX - BoundSpacingMost, minZ - BoundSpacingMost, maxX + BoundSpacingMost, maxZ + BoundSpacingMost));
        }

        streamer.Update();
        boundStreamer.Update();
    }

    internal string Readout()
    {
        static string Field(string name, VegetationReadout r, VegetationStreamer streamer) => string.Create(CultureInfo.InvariantCulture,
            $"{name} tiles={r.Tiles} pending={r.PendingTiles} copies={r.Instances} overBudget={r.OverBudget} deferred={r.Deferred} sampleMs={streamer.SampleMilliseconds:F0} settled={r.PendingTiles == 0 && r.Deferred == 0 && streamer.InFlight == 0}");
        return $"crops season={season} " + Field("crops", engine.Vegetation.Read(crops), streamer) + " " + Field("bounds", engine.Vegetation.Read(bounds), boundStreamer);
    }

    /// <summary>Draws the crops or not; hidden, they keep their tiles.</summary>
    internal void Show(bool drawn)
    {
        shown = drawn;
        engine.Vegetation.SetVisible(new VegetationVisibilityRequest(crops, drawn && !barren));
        engine.Vegetation.SetVisible(new VegetationVisibilityRequest(bounds, drawn));
    }

    public void Dispose()
    {
        streamer.Dispose();
        boundStreamer.Dispose();
        crops.Dispose();
        bounds.Dispose();
        foreach (Appearance look in boundLooks) look.Dispose();
        boundLooks.Clear();
        foreach (Appearance look in looks.Values.SelectMany(variants => variants)) look.Dispose();
        looks.Clear();
        foreach (MeshResource mesh in meshes) mesh.Dispose();
        meshes.Clear();
        textured.Dispose();
        plain.Dispose();
    }

    private void Commit(VegetationTileSamples samples) => PlantTiles.DropEdited(samples, overlay());

    private static uint Key(CropKind crop, int sowing, int variant) =>
        CropBase + (((((uint)crop * FarmCalendar.Sowings) + (uint)sowing) * Variants) + (uint)variant);

    /// <summary>The independent choices hashed from a plant's hash.</summary>
    private enum Draw
    {
        Along = 1,
        Across,
        Variant,
        Yaw,
        Scale,
        Kept,
    }

    private static double Part(ulong hash, Draw part) => TerrainRecipe.HashUnit(TerrainRecipe.CoordinateHash(hash, (long)part, 0));

    /// <summary>
    /// One crop tile on a worker: the fields the tile touches, found on a <see cref="ProbeMetres"/> lattice, then each field's
    /// plants on its own lattice in its rows' frame, kept where they fall inside the tile, inside that field and off its headland.
    /// </summary>
    private sealed class CropSampler(TerrainRecipe recipe, FarmFields fields, VegetationGround ground, ulong placement) : IVegetationSampler
    {
        private readonly VegetationTiles.Sampler heights = new(ground);

        public void Sample(VegetationTileRequest tile, VegetationTileSamples samples)
        {
            heights.Sample(tile, samples);
            double size = tile.TileCells * tile.CellSize;
            Dictionary<ulong, FieldParcel> touched = [];
            int probes = (int)Math.Ceiling(size / ProbeMetres);
            for (int i = 0; i <= probes; i++)
            for (int j = 0; j <= probes; j++)
            {
                double px = Math.Min(tile.OriginX + (i * ProbeMetres), tile.OriginX + size), pz = Math.Min(tile.OriginZ + (j * ProbeMetres), tile.OriginZ + size);
                if (fields.At(px, pz) is (FarmGroundKind.Field or FarmGroundKind.Headland, FieldParcel parcel)) touched.TryAdd(parcel.Id, parcel);
            }

            Dictionary<(long X, long Z), bool> soil = [];
            foreach (FieldParcel parcel in touched.Values) Plant(tile, size, parcel, samples, soil);
        }

        /// <summary>The ground's top is read once a cell this size (m) for all the plants in it; their heights come from the tile's lattice.</summary>
        private const double SoilCellMetres = 2;

        /// <summary>Whether a crop may grow at a point: its <see cref="SoilCellMetres"/> cell's ground, read once a tile into <paramref name="soil"/>.</summary>
        private bool Arable(Dictionary<(long X, long Z), bool> soil, double x, double z)
        {
            (long X, long Z) cell = ((long)Math.Floor(x / SoilCellMetres), (long)Math.Floor(z / SoilCellMetres));
            if (soil.TryGetValue(cell, out bool known)) return known;
            long column = (long)Math.Floor((cell.X + 0.5) * SoilCellMetres), line = (long)Math.Floor((cell.Z + 0.5) * SoilCellMetres);
            bool arable = ground.At(column, line) is var (_, top, _, underwater) && !underwater && Arable(top) && !recipe.InTownYard(column, line);
            soil[cell] = arable;
            return arable;
        }

        /// <summary>The drawn ground's height at a point of the tile, bilinear between its height lattice's samples.</summary>
        private static double HeightAt(VegetationTileRequest tile, VegetationTileSamples samples, double x, double z)
        {
            int side = tile.HeightSide;
            double fx = Math.Clamp(((x - tile.OriginX) / tile.CellSize) + 1, 0, side - 1.000001), fz = Math.Clamp(((z - tile.OriginZ) / tile.CellSize) + 1, 0, side - 1.000001);
            int i = (int)fx, j = (int)fz;
            double u = fx - i, v = fz - j;
            float[] h = samples.Heights;
            return ((h[(j * side) + i] * (1 - u)) + (h[(j * side) + i + 1] * u)) * (1 - v)
                + ((h[((j + 1) * side) + i] * (1 - u)) + (h[((j + 1) * side) + i + 1] * u)) * v;
        }

        private void Plant(VegetationTileRequest tile, double size, FieldParcel parcel, VegetationTileSamples samples, Dictionary<(long X, long Z), bool> soil)
        {
            (double Across, double Along, bool InRows, double Kept) spacing = Spacing[(int)parcel.Crop];
            (double rx, double rz) = fields.Rows(parcel);
            (double ax, double az) = (-rz, rx);
            // The tile's corners in the rows' frame: u along the rows, v across them.
            double uMin = double.MaxValue, uMax = double.MinValue, vMin = double.MaxValue, vMax = double.MinValue;
            foreach ((double cx, double cz) in (ReadOnlySpan<(double, double)>)[(tile.OriginX, tile.OriginZ), (tile.OriginX + size, tile.OriginZ),
                (tile.OriginX, tile.OriginZ + size), (tile.OriginX + size, tile.OriginZ + size)])
            {
                double u = (cx * rx) + (cz * rz), v = (cx * ax) + (cz * az);
                uMin = Math.Min(uMin, u);
                uMax = Math.Max(uMax, u);
                vMin = Math.Min(vMin, v);
                vMax = Math.Max(vMax, v);
            }

            ulong fieldHash = TerrainRecipe.CoordinateHash(placement, (long)parcel.Id, (long)(parcel.Id >> 32));
            int sowing = FarmCalendar.Sowing(parcel);
            for (long row = (long)Math.Floor(vMin / spacing.Across); row <= (long)Math.Ceiling(vMax / spacing.Across); row++)
            for (long step = (long)Math.Floor(uMin / spacing.Along); step <= (long)Math.Ceiling(uMax / spacing.Along); step++)
            {
                ulong hash = TerrainRecipe.CoordinateHash(fieldHash, row, step);
                if (spacing.Kept < 1 && Part(hash, Draw.Kept) >= spacing.Kept) continue;
                double u, v;
                if (spacing.InRows)
                {
                    u = (step + 0.5 + (AlongJitter * ((2 * Part(hash, Draw.Along)) - 1))) * spacing.Along;
                    v = (row + (AcrossJitter * ((2 * Part(hash, Draw.Across)) - 1))) * spacing.Across;
                }
                else
                {
                    u = (step + Part(hash, Draw.Along)) * spacing.Along;
                    v = (row + Part(hash, Draw.Across)) * spacing.Across;
                }

                double x = (u * rx) + (v * ax), z = (u * rz) + (v * az);
                if (x < tile.OriginX || z < tile.OriginZ || x >= tile.OriginX + size || z >= tile.OriginZ + size) continue;
                if (fields.KindIn(parcel, x, z) != FarmGroundKind.Field) continue;
                if (!Arable(soil, x, z)) continue;
                double height = HeightAt(tile, samples, x, z);
                if (double.IsNaN(height)) continue;
                int variant = (int)(Part(hash, Draw.Variant) * Variants);
                double scale = ScaleMinimum + ((ScaleMaximum - ScaleMinimum) * Part(hash, Draw.Scale));
                samples.Records.Add(new VegetationRecord(Key(parcel.Crop, sowing, variant),
                    new Vector3((float)(x - tile.OriginX), (float)(height - Sink), (float)(z - tile.OriginZ)), (float)(Part(hash, Draw.Yaw) * Math.Tau), (float)scale));
            }
        }

        /// <summary>The tops a crop grows in: the tilled earth, or the grass of a hay field, never rock, sand or snow.</summary>
        internal static bool Arable(BlockId top) => top is BlockId.TrodEarth or BlockId.Grass or BlockId.DryGrass or BlockId.Dirt;
    }

    /// <summary>Each boundary's spacing along a field's edge (m), how far a piece strays across it, and its size range.</summary>
    private static readonly Dictionary<FieldBoundary, (double Spacing, double Stray, double Smallest, double Largest, float Sink)> BoundShapes = new()
    {
        [FieldBoundary.Hedge] = (0.85, 0.3, 0.9, 1.35, 0.1f),
        [FieldBoundary.Wall] = (0.45, 0.08, 1.5, 2.1, 0.15f),
        [FieldBoundary.Wattle] = (3.9, 0, 1, 1, 0.05f),
    };

    /// <summary>The widest a boundary's spacing gets: an edit re-asks the boundary tiles this far about it.</summary>
    private const long BoundSpacingMost = 4;

    /// <summary>
    /// One boundary tile on a worker: the enclosed fields the tile touches, and along each field's edges in the frame they were cut in
    /// its boundary's pieces, kept where they fall inside the tile on the field's headland; a field lane through an edge leaves a gap,
    /// its gateway. Each field draws its west and north edges, and its east and south ones only where no field lies beyond, so a
    /// shared edge is drawn once.
    /// </summary>
    private sealed class BoundSampler(TerrainRecipe recipe, FarmFields fields, VegetationGround ground, ulong placement,
        IReadOnlyDictionary<FieldBoundary, uint[]> keys) : IVegetationSampler
    {
        private const double BoundProbeMetres = 4, OutsideMetres = 2;

        private readonly VegetationTiles.Sampler heights = new(ground);

        public void Sample(VegetationTileRequest tile, VegetationTileSamples samples)
        {
            heights.Sample(tile, samples);
            double size = tile.TileCells * tile.CellSize;
            Dictionary<ulong, FieldParcel> touched = [];
            int probes = (int)Math.Ceiling(size / BoundProbeMetres);
            for (int i = 0; i <= probes; i++)
            for (int j = 0; j <= probes; j++)
            {
                double px = Math.Min(tile.OriginX + (i * BoundProbeMetres), tile.OriginX + size), pz = Math.Min(tile.OriginZ + (j * BoundProbeMetres), tile.OriginZ + size);
                if (fields.At(px, pz) is (FarmGroundKind.Field or FarmGroundKind.Headland, FieldParcel parcel)) touched.TryAdd(parcel.Id, parcel);
            }

            foreach (FieldParcel parcel in touched.Values)
            {
                if (!fields.Enclosed(parcel) || fields.Farmland.At(parcel.CentreX, parcel.CentreZ).Owner is not Hinterland owner) continue;
                FieldBoundary kind = fields.BoundaryOf(owner);
                if (kind == FieldBoundary.None || !keys.TryGetValue(kind, out uint[]? layers) || layers.Length == 0) continue;
                double maxX = parcel.MinX + parcel.Width, maxZ = parcel.MinZ + parcel.Depth;
                Edge(tile, size, samples, parcel, kind, layers, 0, parcel.MinX, parcel.MinZ, maxX, parcel.MinZ, 0, -1, always: true);
                Edge(tile, size, samples, parcel, kind, layers, 1, parcel.MinX, parcel.MinZ, parcel.MinX, maxZ, -1, 0, always: true);
                Edge(tile, size, samples, parcel, kind, layers, 2, maxX, parcel.MinZ, maxX, maxZ, 1, 0, always: false);
                Edge(tile, size, samples, parcel, kind, layers, 3, parcel.MinX, maxZ, maxX, maxZ, 0, 1, always: false);
            }
        }

        /// <summary>One edge of a field, from one corner to another in the warped frame, its outward normal (nx, nz).</summary>
        private void Edge(VegetationTileRequest tile, double size, VegetationTileSamples samples, FieldParcel parcel, FieldBoundary kind, uint[] layers,
            int edge, double ax, double az, double bx, double bz, double nx, double nz, bool always)
        {
            (double spacing, double stray, double smallest, double largest, float sink) = BoundShapes[kind];
            double length = Math.Abs(bx - ax) + Math.Abs(bz - az), dx = (bx - ax) / length, dz = (bz - az) / length;
            // Cheap reject: the edge's world box (the warp moves a point a few metres at most) misses the tile.
            const double Slack = 10;
            if (Math.Max(ax, bx) < tile.OriginX - Slack || Math.Min(ax, bx) > tile.OriginX + size + Slack
                || Math.Max(az, bz) < tile.OriginZ - Slack || Math.Min(az, bz) > tile.OriginZ + size + Slack) return;
            ulong edgeHash = TerrainRecipe.CoordinateHash(placement, (long)parcel.Id, ((long)(parcel.Id >> 32) * 4) + edge);
            int count = (int)Math.Floor(length / spacing);
            for (int step = 0; step <= count; step++)
            {
                ulong hash = TerrainRecipe.CoordinateHash(edgeHash, step, 0);
                double t = Math.Min(length, (step + 0.5) * spacing);
                double across = stray * ((2 * Part(hash, Draw.Across)) - 1);
                double wx = ax + (dx * t) + (nx * across), wz = az + (dz * t) + (nz * across);
                (double x, double z) = fields.Unwarp(wx, wz);
                if (x < tile.OriginX || z < tile.OriginZ || x >= tile.OriginX + size || z >= tile.OriginZ + size) continue;
                if (fields.At(x, z).Kind != FarmGroundKind.Headland) continue;
                if (!always)
                {
                    (double ox, double oz) = fields.Unwarp(wx + (nx * OutsideMetres), wz + (nz * OutsideMetres));
                    if (fields.At(ox, oz).Kind is FarmGroundKind.Field or FarmGroundKind.Headland) continue;
                }

                long column = (long)Math.Floor(x), line = (long)Math.Floor(z);
                if (recipe.OnTrail(column, line) || recipe.InTownYard(column, line)) continue;
                if (ground.At(column, line) is not var (height, top, _, underwater) || underwater || !CropSampler.Arable(top)) continue;
                float yaw;
                if (kind == FieldBoundary.Wattle)
                {
                    // The panel's +X along the edge: the Engine turns +X by the yaw about +Y to (cos, -sin).
                    (double fx, double fz) = fields.Unwarp(wx + dx, wz + dz);
                    yaw = (float)Math.Atan2(-(fz - z), fx - x);
                }
                else
                {
                    yaw = (float)(Part(hash, Draw.Yaw) * Math.Tau);
                }

                uint layer = layers[(int)(Part(hash, Draw.Variant) * layers.Length)];
                double scale = smallest + ((largest - smallest) * Part(hash, Draw.Scale));
                samples.Records.Add(new VegetationRecord(layer, new Vector3((float)(x - tile.OriginX), (float)(height - sink), (float)(z - tile.OriginZ)), yaw, (float)scale));
            }
        }
    }
}
