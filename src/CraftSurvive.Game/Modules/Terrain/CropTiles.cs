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
    /// <summary>Crops are drawn this far, thinned from <see cref="ThinFrom"/> to <see cref="ThinShare"/> at the reach, shrinking away over the last <see cref="FadeShare"/>.</summary>
    internal const float Reach = 128;
    private const float ThinFrom = 40, ThinShare = 0.25f, ThinMaxScale = 2, FadeShare = 0.15f;

    private const uint MaximumPerLayer = 65_536;
    private const int CommitsPerUpdate = 8;
    private const double FocusStepMetres = 4;
    private const float CellCentre = 0.5f;

    private const float WindBend = 0.06f, WindFlutter = 0.06f, Roughness = 0.9f;
    private static readonly Color White = new(1, 1, 1, 1);
    private const string ModelsFolder = "models/";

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
        crops = engine.Vegetation.Create(new VegetationFieldCreateRequest(session, CropPlanting.TileMetres, CropPlanting.TileCells, VegetationFocus.At(focus.X, centre.Y, focus.Z)));

        foreach (string name in FarmCalendar.AllSpecies)
        {
            FloraSpecies species = recipe.Forest.Catalog.Species.First(s => s.Name == name && s.Role == FloraRole.Crop);
            looks[name] = [.. species.Variants.Take((int)CropPlanting.Variants).Select(variant =>
            {
                MeshResource mesh = engine.Graphics.CreateMeshResource(PropMesh.Read(content, ModelsFolder + species.Folder + "/" + variant + PropMesh.Suffix,
                    (role, texture) => texture is null ? plain : textured.For(role, texture)));
                meshes.Add(mesh);
                return engine.Graphics.CreateMeshAppearance(mesh);
            })];
        }

        Season = season;
        VegetationGround ground = new(recipe);
        streamer = new VegetationStreamer(engine.Vegetation, crops,
            new CropSampler(new CropPlanting(recipe, fields, ground), ground), Commit, CommitsPerUpdate);

        // The boundaries: each kind's meshes, one layer each, keyed in order; then the fields' own pieces (#11483).
        bounds = engine.Vegetation.Create(new VegetationFieldCreateRequest(session, CropBounds.TileMetres, CropBounds.TileCells, VegetationFocus.At(focus.X, centre.Y, focus.Z)));
        Dictionary<FieldBoundary, uint[]> boundKeys = [];
        uint next = BoundBase;
        foreach ((FieldBoundary kind, string[] names) in BoundaryMeshes)
        {
            List<uint> keys = [];
            foreach (string name in names)
            {
                FloraSpecies? species = recipe.Forest.Catalog.Species.FirstOrDefault(s => s.Name == name);
                IEnumerable<string> paths = species is null ? [FarmMesh(name)]
                    : species.Variants.Take(BoundVariants).Select(variant => ModelsFolder + species.Folder + "/" + variant + PropMesh.Suffix);
                foreach (string path in paths)
                {
                    SetBoundLayer(next, BoundLook(content, path));
                    keys.Add(next++);
                }
            }

            boundKeys[kind] = [.. keys];
        }

        FieldPieceKeys pieces = new(next, next + 1, next + 2);
        SetBoundLayer(pieces.Gate, BoundLook(content, FarmMesh(GateMesh)));
        rickLook = BoundLook(content, FarmMesh(RickMesh));
        rickKey = pieces.Rick;
        ShowRicks();
        SetBoundLayer(pieces.Scarecrow, BoundLook(content, FarmMesh(ScarecrowMesh)));

        boundStreamer = new VegetationStreamer(engine.Vegetation, bounds,
            new BoundSampler(ground, new CropBounds(recipe, fields, ground, recipe.Configuration.Seed ^ CropBounds.Seed, boundKeys, pieces)), Commit, CommitsPerUpdate);
    }

    private static string FarmMesh(string name) => ModelsFolder + FarmFolder + "/" + name + PropMesh.Suffix;

    private Appearance BoundLook(ProductContent content, string path)
    {
        MeshResource mesh = engine.Graphics.CreateMeshResource(PropMesh.Read(content, path, (role, texture) => texture is null ? plain : textured.For(role, texture)));
        meshes.Add(mesh);
        Appearance look = engine.Graphics.CreateMeshAppearance(mesh);
        boundLooks.Add(look);
        return look;
    }

    private void SetBoundLayer(uint key, Appearance look)
    {
        engine.Vegetation.SetLayer(new VegetationLayerRequest(bounds, key, look, default, 0, BoundReach) with
        {
            Grounds = ulong.MaxValue,
            Fade = BoundReach * FadeShare,
            MaximumInstances = MaximumPerLayer,
            CastsShadows = true,
        });
        engine.Vegetation.SetLayerDetail(new VegetationLayerDetailRequest(bounds, key, ReadOnlyMemory<VegetationLod>.Empty, 0,
            new[] { new VegetationThinningPoint(BoundThinFrom, 1), new VegetationThinningPoint(BoundReach, BoundThinShare) }, ThinMaxScale));
    }

    /// <summary>The hayricks stand while the season keeps them (<see cref="FarmCalendar.Ricks"/>); otherwise their layer goes and its records stay.</summary>
    private void ShowRicks()
    {
        if (bounds is null || rickLook is null) return;
        if (FarmCalendar.Ricks(season)) SetBoundLayer(rickKey, rickLook);
        else engine.Vegetation.RemoveLayer(new VegetationLayerRemoval(bounds, rickKey));
    }

    private Appearance? rickLook;
    private uint rickKey;

    /// <summary>
    /// What draws each boundary (#11428): a hedgerow of the catalog's hedging shrubs; a dry-stone wall as the town kit's wall runs
    /// laid end to end (#11483); a wattle fence as the kit's panel. Kit pieces are drawn from their prop meshes
    /// (authoring/tools/generators/kit-to-prop-mesh.py).
    /// </summary>
    private static readonly (FieldBoundary Kind, string[] Meshes)[] BoundaryMeshes =
    [
        (FieldBoundary.Hedge, ["hazel", "holly", "bush"]),
        (FieldBoundary.Wall, ["dry-stone-wall"]),
        (FieldBoundary.Wattle, ["wattle-fence"]),
    ];

    /// <summary>The fields' own kit pieces (#11483): a gate where a lane breaks a boundary, a hayrick, a scarecrow.</summary>
    private const string GateMesh = "field-gate", RickMesh = "hayrick", ScarecrowMesh = "scarecrow";

    private const string FarmFolder = "farm";
    private const int BoundVariants = 2;

    /// <summary>Boundaries are drawn this far, thinned from <see cref="BoundThinFrom"/> to <see cref="BoundThinShare"/> at the reach.</summary>
    internal const float BoundReach = 220;
    private const float BoundThinFrom = 90, BoundThinShare = 0.5f;
    private const uint BoundBase = 0xA00;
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
            ShowRicks();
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
                for (int variant = 0; variant < CropPlanting.Variants; variant++)
                {
                    uint key = CropPlanting.Key(crop, sowing, variant);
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
            engine.Vegetation.Invalidate(new VegetationInvalidateRequest(bounds, minX - CropBounds.SpacingMost, minZ - CropBounds.SpacingMost, maxX + CropBounds.SpacingMost, maxZ + CropBounds.SpacingMost));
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

    /// <summary>One crop tile on a worker: the ground's heights, then <see cref="CropPlanting"/>'s plants on them.</summary>
    private sealed class CropSampler(CropPlanting planting, VegetationGround ground) : IVegetationSampler
    {
        private readonly VegetationTiles.Sampler heights = new(ground);

        public void Sample(VegetationTileRequest tile, VegetationTileSamples samples)
        {
            heights.Sample(tile, samples);
            planting.Plant(tile, samples.Heights, samples.Records);
        }
    }

    /// <summary>One boundary tile on a worker: the tile's heights, then <see cref="CropBounds"/>' pieces on them.</summary>
    private sealed class BoundSampler(VegetationGround ground, CropBounds bounds) : IVegetationSampler
    {
        private readonly VegetationTiles.Sampler heights = new(ground);

        public void Sample(VegetationTileRequest tile, VegetationTileSamples samples)
        {
            heights.Sample(tile, samples);
            bounds.Place(tile, samples.Records);
        }
    }
}
