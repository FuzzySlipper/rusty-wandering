using System.Numerics;
using CraftSurvive.Game.Modules.Content;
using CraftSurvive.Game.Modules.World;
using CraftSurvive.Game.Modules.WorldGen;
using Rusty.Engine;

namespace CraftSurvive.Game.Modules.Towns;

/// <summary>
/// A service building as placed, in world metres: its stable id, entrance and selection box, and where its keeper stands at the
/// door (none without one).
/// </summary>
internal sealed record PlacedService(ulong Id, string Service, string Name, (double X, double Y, double Z) Entrance,
    (double X, double Y, double Z) Min, (double X, double Y, double Z) Max, (double X, double Y, double Z)? Keeper);

/// <summary>
/// A town standing in the world (#9895, #11403): the nearest town's kit pieces on its blocks, each on its block's level, with
/// hanging signs, lamps and chimney smoke; its streets and yards are the terrain's own ground, laid by its plan. One town is
/// placed at a time (settlements stand days apart) while the traveller is within reach, and walked like anywhere else (#11405):
/// its pieces collide (<see cref="Solids"/>) and its keepers are talked to at their doors. The kit's meshes are opened once and
/// shared; each timber palette is one tinted appearance per mesh.
/// </summary>
internal sealed class TownPresence : IDisposable
{
    /// <summary>How near (m) a town must be for it to stand in the world.</summary>
    internal const double ReachMetres = 700;

    private const float LampIntensity = 7, LampRange = 7, LampDecay = 2;
    private const float SignAmplitude = .055f, SignRadiansPerSecond = 1.35f;
    private const string SmokeSprite = "textures/fire-smoke.png";
    // A town's pieces take ids from its base up (gardens, #11423, bring a port to some hundreds), its signs from SignOffset, its
    // mill's wheel (#11487) from WheelOffset and its keepers' figures from FigureOffset, within the town's 0x1000 ids.
    private const ulong SignOffset = 0x800, WheelOffset = 0xE00, FigureOffset = 0xF00;
    // Keepers at their doors (#10027) are parts rigs posed by the Engine: pixel art, upright and turned to the eye. They
    // are lit by the scene on a flat normal: a synthetic dome spans each piece's own frame, so every part would shade apart.
    /// <summary>A figure's pieces are solid where their alpha passes one half; a block of its screen-pixel grid draws where
    /// the figure covers one half of it, a hard pixel-art edge.</summary>
    private const float FigureAlphaCutoff = .5f, FigureNormalStrength = 0, FigureBlockCoverage = .5f;
    private const int FigureRenderOrder = 0;
    // A building's doorway is a recess into its shell, which is not walked until it has an inside (#11406): a box closes it
    // behind the porch, this wide and high, from this far in front of the shell's back to this far behind the entrance.
    private const float DoorPlugWidth = 1.6f, DoorPlugHeight = 2.5f, DoorPlugBack = .3f, DoorPlugFront = .5f;
    /// <summary>A keeper at their door is solid, a body this wide and tall: walked up to, not through.</summary>
    private static readonly Vector3 KeeperBody = new(.6f, 1.7f, .6f);
    private const float SmokeRate = 2, SmokeLifeMin = 3.5f, SmokeLifeMax = 5.5f, SmokeSoftness = .5f;
    private const uint SmokeParticles = 24;
    private static readonly Vector3 LampColour = new(1, .63f, .27f);
    private static readonly Color White = new(1, 1, 1, 1);
    private static readonly Vector3 SmokeVelocityMin = new(.10f, .5f, -.09f), SmokeVelocityMax = new(.26f, .8f, .08f);
    private static readonly Vector3 SmokeAcceleration = new(.04f, .035f, 0);
    private static readonly PresentationParticleScalarKey[] SmokeSize = [new(0, .32f), new(.5f, .85f), new(1, 1.7f)];
    private static readonly PresentationParticleColorKey[] SmokeColour =
        [new(0, new Color(.52f, .55f, .55f, .48f)), new(.45f, new Color(.58f, .61f, .62f, .32f)), new(1, new Color(.58f, .61f, .62f, 0))];

    private sealed record Placement(ulong Id, Appearance Look, (double X, double Y, double Z) At, Quaternion Turn, float Scale = 1);

    private sealed record Sign(ulong Id, Appearance Look, (double X, double Y, double Z) Pivot, Vector3 Axis, Quaternion Turn);

    private sealed record Figure(ulong Id, Appearance Look, string Clip, (double X, double Y, double Z) At);

    /// <summary>A mill's wheel (#11487): turning about its axle at its spin, or standing still where it finds no water.</summary>
    private sealed record Wheel(ulong Id, Appearance Look, (double X, double Y, double Z) Axle, Vector3 Axis, Quaternion Turn, float Spin);

    private sealed class Placed(TownSite site)
    {
        internal TownSite Site { get; } = site;
        internal List<Placement> Pieces { get; } = [];
        internal List<Sign> Signs { get; } = [];
        internal List<Wheel> Wheels { get; } = [];
        internal List<Figure> Figures { get; } = [];
        internal List<(double X, double Y, double Z)> Lamps { get; } = [];
        internal List<(double X, double Y, double Z)> Chimneys { get; } = [];
        internal List<PlacedService> Services { get; } = [];
        internal List<TownSolid> Solids { get; } = [];
        internal List<((double X, double Y, double Z) Min, (double X, double Y, double Z) Max)> Blockers { get; } = [];
        internal List<Light> Lights { get; } = [];
        internal List<PresentationEmitter> Smoke { get; } = [];
    }

    private readonly IEngineContext engine;
    private readonly TownContent towns;
    private readonly WorldFrame frame;
    private readonly Func<double, double, double> groundAt;
    private readonly Dictionary<string, RenderResource> sources = [];
    private readonly Dictionary<(string Mesh, string Palette), Appearance> looks = [];
    private readonly Dictionary<string, PartsRig> rigs = [];
    private readonly Dictionary<TownFigure, Appearance> figureLooks = [];
    private Figure[] drawnFigures = [], playingFigures = [];
    private RenderResource? smokeSprite;
    private Placed? placed;
    private double swingSeconds;

    internal TownPresence(IEngineContext engine, TownContent towns, WorldFrame frame, Func<double, double, double> groundAt)
    {
        this.engine = engine;
        this.towns = towns;
        this.frame = frame;
        this.groundAt = groundAt;
        frame.Rebased += _ => Relight();
    }

    /// <summary>Suppresses legacy 2D PartsRig door figures when runtime rusty-parahuman PeoplePresence is active (#11642).</summary>
    internal bool SuppressLegacyFigures { get; set; }

    /// <summary>The town standing in the world, if any.</summary>
    internal TownSite? Site => placed?.Site;

    /// <summary>The visible ground at the placed town's seat (m): the pad its pieces stand on.</summary>
    internal double Pad { get; private set; }

    /// <summary>The placed town's kit pieces as walking collision, in world metres; none while no town stands.</summary>
    internal IReadOnlyList<TownSolid> Solids => placed?.Solids ?? [];

    /// <summary>How many times a town has stood or been withdrawn: the walking collision follows it.</summary>
    internal ulong Revision { get; private set; }

    /// <summary>The placed town's service buildings, for talking to their keepers.</summary>
    internal IReadOnlyList<PlacedService> Services => placed?.Services ?? [];

    /// <summary>The placed town's solid shapes a keeper must be seen past (world metres).</summary>
    internal IReadOnlyList<((double X, double Y, double Z) Min, (double X, double Y, double Z) Max)> Blockers =>
        placed?.Blockers ?? [];

    internal string Readout => $"placed={placed?.Site.Key ?? "none"};pieces={Pieces};figures={placed?.Figures.Count ?? 0};lights={Lights};emitters={Emitters}";

    internal int Lights => placed?.Lights.Count ?? 0;
    internal int Emitters => placed?.Smoke.Count ?? 0;
    internal int Pieces => placed?.Pieces.Count ?? 0;

    /// <summary>Stands the nearest town within reach, releasing one the traveller has left behind or one whose blocks were swapped.</summary>
    internal void Follow(IReadOnlyList<TownSite> sites, double x, double z)
    {
        TownSite? nearest = null;
        double best = ReachMetres * ReachMetres;
        foreach (TownSite site in sites)
        {
            double squared = ((site.Frame.X - x) * (site.Frame.X - x)) + ((site.Frame.Z - z) * (site.Frame.Z - z));
            if (squared >= best) continue;
            best = squared;
            nearest = site;
        }

        // The same town as it was; a town whose development changed (#11407) is a new site, stood again.
        if (ReferenceEquals(nearest, placed?.Site)) return;
        Release();
        if (nearest is not null) Place(nearest);
    }

    /// <summary>Moves the hanging signs and turns the mill wheels on host time, which keeps passing while a town is visited.</summary>
    internal void Advance(double seconds) => swingSeconds += Math.Max(0, seconds);

    internal AppearanceFact[] Facts
    {
        get
        {
            if (placed is null) return [];
            float swing = MathF.Sin((float)swingSeconds * SignRadiansPerSecond) * SignAmplitude;
            List<AppearanceFact> facts = new(placed.Pieces.Count + placed.Signs.Count + placed.Wheels.Count + placed.Figures.Count);
            foreach (Placement piece in placed.Pieces)
                facts.Add(new(piece.Id, false, 0, new(Local(piece.At), piece.Turn, new Vector3(piece.Scale)), piece.Look, true, RenderLayer.Scene));
            foreach (Sign sign in placed.Signs)
                facts.Add(new(sign.Id, false, 0, new(Local(sign.Pivot), Quaternion.CreateFromAxisAngle(sign.Axis, swing) * sign.Turn, Vector3.One),
                    sign.Look, true, RenderLayer.Scene));
            foreach (Wheel wheel in placed.Wheels)
                facts.Add(new(wheel.Id, false, 0, new(Local(wheel.Axle), Quaternion.CreateFromAxisAngle(wheel.Axis, (float)(swingSeconds * wheel.Spin % (2 * Math.PI))) * wheel.Turn,
                    Vector3.One), wheel.Look, true, RenderLayer.Scene));
            foreach (Figure figure in placed.Figures)
                facts.Add(new(figure.Id, false, 0, new(Local(figure.At), Quaternion.Identity, Vector3.One), figure.Look, true, RenderLayer.Scene));
            drawnFigures = [.. placed.Figures];
            return [.. facts];
        }
    }

    private Vector3 Local((double X, double Y, double Z) world) => frame.ToLocal(world.X, world.Y, world.Z);

    private void Place(TownSite site)
    {
        Placed town = new(site);
        placed = town;
        TownFrame at = site.Frame;
        double pad = groundAt(at.X, at.Z);
        Pad = pad;
        // Each piece stands on its block's level (#11402), drawn where the walked ground draws the seat's block.
        double drawn = TownStanding.Drawn(site.Settlement.Ground, groundAt);
        ulong next = ProductIds.TownAppearanceBase;
        foreach (StoodPiece piece in TownStanding.Pieces(site, towns.Kit, drawn)) Add(town, piece, ref next);
        foreach (StoodPiece edge in TownStanding.Edges(site, towns.Kit, drawn))
        {
            town.Pieces.Add(new(next++, Look(edge.Kit.Mesh, edge.Kit.Materials, site.Palette), edge.Origin, edge.Turn));
            town.Solids.Add(new(edge.Kit.Mesh, edge.Origin, edge.Turn));
            town.Blockers.Add(Box(edge.Origin, edge.Turn, (edge.Kit.Min + edge.Kit.Max) / 2, edge.Kit.Max - edge.Kit.Min));
        }

        Revision++;
        Relight();

        void Add(Placed town, StoodPiece stood, ref ulong id)
        {
            KitPiece piece = stood.Kit;
            (Quaternion turn, (double X, double Y, double Z) origin) = (stood.Turn, stood.Origin);
            string? service = stood.Placed?.Service;
            ulong pieceId = id++;
            town.Pieces.Add(new(pieceId, Look(piece.Mesh, piece.Materials, site.Palette), origin, turn));
            town.Solids.Add(new(piece.Mesh, origin, turn));
            // A worn or neglected building stands under its wear overlay (#11486), drawn with it and walked through.
            if (stood.Placed is { Upkeep: not Upkeep.Kept } kept && piece.Wear?.GetValueOrDefault(kept.Upkeep) is KitWear wear)
                town.Pieces.Add(new(id++, Look(wear.Mesh, wear.Materials, site.Palette), origin, turn));
            foreach (Vector3 lamp in piece.Lamps) town.Lamps.Add(stood.At(lamp));
            foreach (Vector3 chimney in piece.Chimneys) town.Chimneys.Add(stood.At(chimney));
            // Other pieces hide a keeper behind them; a service building is talked to at its own door.
            if (service is null) town.Blockers.Add(Box(origin, turn, (piece.Min + piece.Max) / 2, piece.Max - piece.Min));
            // A mill's wheel and its pit stand at the town's water (#11487), out in the stream: drawn, not walked.
            if (piece.Wheel is KitWheel mill && stood.Placed?.Wheel is StoodWheel fitted)
            {
                (double X, double Y, double Z) axle = stood.At(mill.Axle with { Y = fitted.Height });
                town.Pieces.Add(new(id++, Look(mill.PitMesh, mill.PitMaterials, site.Palette), axle, turn));
                town.Wheels.Add(new(ProductIds.TownAppearanceBase + WheelOffset + (ulong)town.Wheels.Count, Look(mill.Mesh, mill.Materials, site.Palette),
                    axle, Vector3.Transform(mill.Axis, turn), turn, fitted.Turns ? mill.Spin : 0));
            }

            if (piece.Sign is KitSign sign)
                town.Signs.Add(new(ProductIds.TownAppearanceBase + SignOffset + (ulong)town.Signs.Count, Look(sign.Mesh, sign.Materials, site.Palette),
                    stood.At(sign.Pivot), Vector3.Transform(sign.Axis, turn), turn));
            // A doorway with no room the traveller may enter is closed behind its porch; a stall's counter (#11406) is no doorway.
            if (piece.Entrance is Vector3 door && !piece.Counter)
            {
                float back = DoorPlugBack, front = door.Z - DoorPlugFront;
                town.Solids.Add(new(TownCollision.Box, stood.At(new(0, DoorPlugHeight / 2, (back + front) / 2)), turn,
                    new(DoorPlugWidth, DoorPlugHeight, front - back)));
            }

            if (service is not null && piece.Entrance is Vector3 entrance)
            {
                var box = Box(origin, turn, piece.SelectionCentre, piece.SelectionSize);
                town.Services.Add(new(ProductIds.TownServiceBase + (ulong)town.Services.Count, service, site.ServiceNames[service],
                    stood.At(entrance), box.Min, box.Max, piece.Keeper is Vector3 standing ? stood.At(standing) : null));
                if (piece.Keeper is Vector3 body)
                    town.Solids.Add(new(TownCollision.Box, stood.At(body + new Vector3(0, KeeperBody.Y / 2, 0)), turn, KeeperBody));
                if (!SuppressLegacyFigures && piece.Keeper is Vector3 spot && site.Keepers[service].Figure is TownFigure figure)
                    town.Figures.Add(new(ProductIds.TownAppearanceBase + FigureOffset + (ulong)town.Figures.Count, FigureLook(figure),
                        figure.Clip, stood.At(spot)));
            }
        }
    }

    /// <summary>The world box about a turned local box (centre and size in the piece's frame).</summary>
    private static ((double X, double Y, double Z) Min, (double X, double Y, double Z) Max) Box(
        (double X, double Y, double Z) origin, Quaternion turn, Vector3 centre, Vector3 size)
    {
        Vector3 low = new(float.MaxValue), high = new(float.MinValue);
        for (int corner = 0; corner < 8; corner++)
        {
            Vector3 point = centre + (size / 2 * new Vector3((corner & 1) == 0 ? -1 : 1, (corner & 2) == 0 ? -1 : 1, (corner & 4) == 0 ? -1 : 1));
            Vector3 turned = Vector3.Transform(point, turn);
            low = Vector3.Min(low, turned);
            high = Vector3.Max(high, turned);
        }

        return ((origin.X + low.X, origin.Y + low.Y, origin.Z + low.Z), (origin.X + high.X, origin.Y + high.Y, origin.Z + high.Z));
    }

    /// <summary>One appearance per kit mesh and palette, tinted once; every placement shares it.</summary>
    private Appearance Look(string mesh, string[] materials, string palette)
    {
        if (looks.TryGetValue((mesh, palette), out Appearance? look)) return look;
        if (!sources.TryGetValue(mesh, out RenderResource? source))
        {
            using ContentReference reference = engine.Content.OpenReference(new(mesh));
            source = engine.Animation.OpenAnimatedMeshFromContent(new(reference));
            sources[mesh] = source;
        }

        look = engine.Animation.CreateAnimatedMeshAppearance(new(source));
        IReadOnlyDictionary<string, Color> tints = towns.Palettes[palette];
        MeshMaterialFactors[] factors = [.. materials.Select((material, slot) => (material, slot))
            .Where(entry => tints.ContainsKey(entry.material))
            .Select(entry => MeshMaterialFactors.Tint((uint)entry.slot, tints[entry.material]))];
        if (factors.Length > 0) engine.Animation.UpdateAnimatedMeshMaterialFactors(new(look, factors));
        looks[(mesh, palette)] = look;
        return look;
    }

    /// <summary>
    /// A keeper's door figure: their rig, loaded once, drawn upright, smooth and lit by the scene, then cut by the Engine
    /// into blocks of whole screen pixels on one grid anchored at the rig's origin (rusty-engine #10716), so every part
    /// shares one pixel grid whatever its bone does, at any distance; its clip posed at the figure's pose rate.
    /// </summary>
    private Appearance FigureLook(TownFigure figure)
    {
        if (figureLooks.TryGetValue(figure, out Appearance? look)) return look;
        if (!rigs.TryGetValue(figure.Rig, out PartsRig? rig))
        {
            rig = engine.PartsRigs.Load(new PartsRigLoadRequest(figure.Rig, TextureFilter.Linear)).Rig;
            rigs[figure.Rig] = rig;
        }

        SpriteMaterialDescriptor lit = new(SpriteLightingMode.Synthetic, default, default, FigureNormalStrength, 0,
            SpriteAlphaMode.Mask, FigureAlphaCutoff, SpriteShadowPolicy.None);
        look = engine.PartsRigs.CreateAppearance(new PartsRigAppearanceRequest(new PartsRigView[] { new(rig, 0, false) },
            figure.MetresPerUnit, SpriteSizeMode.World, BillboardMode.Cylindrical, FigureRenderOrder, SpriteDepthPolicy.Default,
            White, lit, TexelSnap: 0, FigureDome: false, PixelGrid: figure.PixelGrid, PixelCoverage: FigureBlockCoverage,
            Palette: figure.Palette, PoseRate: figure.PoseRate));
        figureLooks[figure] = look;
        return look;
    }

    /// <summary>The lamps and chimney smoke, placed afresh in the current drawing frame.</summary>
    private void Relight()
    {
        if (placed is null) return;
        Unlight(placed);
        for (int i = 0; i < placed.Lamps.Count; i++)
        {
            LightDescriptor lamp = new(LightKind.Point, LampColour, LampIntensity, true, Local(placed.Lamps[i]), -Vector3.UnitY,
                true, LampRange, LampDecay, 0, 0, LightShadowIntent.Disabled, 0, 1, true);
            placed.Lights.Add(engine.Graphics.CreateLight(new(ProductIds.TownLightBase + (ulong)i, false, 0, lamp)));
        }

        smokeSprite ??= engine.Graphics.OpenResource(new(SmokeSprite, TextureFilter.Linear, TextureWrap.Clamp)).Handle;
        for (int i = 0; i < placed.Chimneys.Count; i++)
            placed.Smoke.Add(engine.Presentation.CreateEmitter(Smoke(ProductIds.TownEmitterBase + (ulong)i, Local(placed.Chimneys[i]))));
    }

    private PresentationParticleDescriptor Smoke(ulong id, Vector3 at) => new()
    {
        LogicalId = id,
        SignalId = "craftsurvive.town.chimney",
        Visible = true,
        Seed = id,
        Anchor = new() { Kind = PresentationAnchorKind.World, Position = at },
        Visual = PresentationParticleVisual.Billboard,
        Sprite = smokeSprite!,
        SpriteFrameCount = 1,
        SizeMode = PresentationParticleSizeMode.World,
        Blend = PresentationParticleBlendMode.Alpha,
        SoftnessMetres = SmokeSoftness,
        RatePerSecond = SmokeRate,
        MaxParticles = SmokeParticles,
        LifetimeMinSeconds = SmokeLifeMin,
        LifetimeMaxSeconds = SmokeLifeMax,
        VelocityMin = SmokeVelocityMin,
        VelocityMax = SmokeVelocityMax,
        Acceleration = SmokeAcceleration,
        SizeCurve = SmokeSize,
        ColorCurve = SmokeColour,
    };

    private static void Unlight(Placed town)
    {
        foreach (Light light in town.Lights) light.Dispose();
        town.Lights.Clear();
        foreach (PresentationEmitter emitter in town.Smoke) emitter.Dispose();
        town.Smoke.Clear();
    }

    /// <summary>Withdraws the placed town. Its shared meshes stay open for the next.</summary>
    internal void Release()
    {
        if (placed is null) return;
        Unlight(placed);
        placed = null;
        Revision++;
    }

    /// <summary>Starts the clips of the figures a snapshot first published.</summary>
    internal void AfterAppearanceSnapshot()
    {
        // A figure starts its clip once it is published; one withdrawn (the map, a released town) or shown anew under its
        // id (another town's keeper) starts again.
        foreach (Figure figure in drawnFigures.Except(playingFigures))
            engine.PartsRigs.Play(new PartsRigPlayRequest(figure.Id, figure.Clip));
        playingFigures = drawnFigures;
        drawnFigures = [];
    }

    /// <summary>Releases everything; the caller has already published a snapshot without the town.</summary>
    public void Dispose()
    {
        Release();
        AfterAppearanceSnapshot();
        foreach (Appearance look in looks.Values) look.Dispose();
        looks.Clear();
        foreach (Appearance look in figureLooks.Values) look.Dispose();
        figureLooks.Clear();
        foreach (PartsRig rig in rigs.Values) rig.Dispose();
        rigs.Clear();
        foreach (RenderResource source in sources.Values) source.Dispose();
        sources.Clear();
        smokeSprite?.Dispose();
        smokeSprite = null;
    }
}
