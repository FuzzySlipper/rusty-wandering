using System.Globalization;
using System.Numerics;
using CraftSurvive.Game.Modules.Content;
using CraftSurvive.Game.Modules.World;
using Rusty.Engine;

namespace CraftSurvive.Game.Modules.Weather;

/// <summary>
/// Footprints and ground marks on the Engine's <c>engine.GroundMarks</c> in pixel steps
/// (<see cref="GroundTrackPolicy.TexelsPerMetre"/> = 32 texels/m, #12498): boots and beast paws press into
/// weather snow, permanent snow, wet unfrozen mud, and sand on the ground's own texel grid. Marks stay
/// anchored to the walking <see cref="SpatialSession"/> across world-origin rebases, hide cleanly on the
/// world map or in separate spaces/caves, and fill back in as fresh snow falls or wet ground dries.
/// </summary>
internal sealed class SnowTracks : IProductModule
{
    /// <summary>Prints are made in weather snow once this much snow lies (metres).</summary>
    internal const double TracksFrom = GroundTrackPolicy.SnowTracksFrom;

    /// <summary>Creatures this near the player leave tracks (metres).</summary>
    internal const double CreatureMetres = 60;

    /// <summary>Strides, metres: one foot falls each this far (the player's), and a creature's.</summary>
    private const float PlayerStride = 0.72f, CreatureStride = 0.9f;

    /// <summary>Each foot falls this far either side of the way walked.</summary>
    private const float PlayerFootSpread = 0.14f, CreatureFootSpread = 0.16f;

    /// <summary>Footprint dimensions (width, length in metres): ~5x11 texels for boots, ~9x11 for beast paws.</summary>
    private static readonly Vector2 BootSize = new(0.15f, 0.34f);
    private static readonly Vector2 PawSize = new(0.28f, 0.34f);

    /// <summary>A body that jumps farther than this between updates (a teleport, a respawn) starts a new trail.</summary>
    private const float GapMetres = 6f;

    /// <summary>Minimum change in mud depth or standing-water depth before re-sending <c>SetGrounds</c>.</summary>
    private const float MudGroundUpdateStep = 0.005f;

    /// <summary>Accumulated fill threshold before calling <c>engine.GroundMarks.Fill</c> (metres).</summary>
    private const float MinFillStepMetres = 0.001f;

    /// <summary>Diagnostic fill pattern: rows and spacing (metres) around the player.</summary>
    private const int FillPairs = 16;
    private const float FillSpacing = 0.65f;

    private readonly IEngineContext engine;
    private readonly WorldFrame frame;
    private readonly Func<SpatialSession> walkingSession;
    private readonly Func<Material?> walkingMaterial;
    private readonly Func<Vector3, BlockId> surfaceBlockAt;
    private readonly SnowCover cover;
    private readonly Func<double> hours;
    private readonly Func<float> groundWetness;
    private readonly Func<bool> isFreezing;
    private readonly Func<(Vector3 Feet, bool Grounded, bool Open)> player;
    private readonly Func<IEnumerable<(int Id, Vector3 Feet)>> creatures;

    private readonly Dictionary<int, (Vector3 Last, float Walked, bool Left)> walkers = [];
    private (Vector3 Last, float Walked, bool Left, bool Grounded, Vector2 Facing)? walking;
    private GroundMarks? marks;
    private bool shown;
    private bool overlayVisible = true;
    private bool surfacesBound;
    private float appliedMudDepth = float.NaN;
    private float appliedMudWater = float.NaN;
    private double lastFillHours = double.NaN;
    private double lastFallenAtPlayer = double.NaN;
    private Vector3 lastFillPlayerAt = new(float.NaN, float.NaN, float.NaN);
    private float pendingSnowFill, pendingMudFill, pendingSandFill;
    private bool hadSnowMarks;
    private long snowStamped, mudStamped, sandStamped;
    private long refused;
    private string lastFailure = "none";

    internal SnowTracks(
        IEngineContext engine,
        WorldFrame frame,
        Func<SpatialSession> walkingSession,
        Func<Material?> walkingMaterial,
        Func<Vector3, BlockId> surfaceBlockAt,
        SnowCover cover,
        Func<double> hours,
        Func<float> groundWetness,
        Func<bool> isFreezing,
        Func<(Vector3 Feet, bool Grounded, bool Open)> player,
        Func<IEnumerable<(int Id, Vector3 Feet)>> creatures)
    {
        this.engine = engine ?? throw new ArgumentNullException(nameof(engine));
        this.frame = frame ?? throw new ArgumentNullException(nameof(frame));
        this.walkingSession = walkingSession ?? throw new ArgumentNullException(nameof(walkingSession));
        this.walkingMaterial = walkingMaterial ?? throw new ArgumentNullException(nameof(walkingMaterial));
        this.surfaceBlockAt = surfaceBlockAt ?? throw new ArgumentNullException(nameof(surfaceBlockAt));
        this.cover = cover ?? throw new ArgumentNullException(nameof(cover));
        this.hours = hours ?? throw new ArgumentNullException(nameof(hours));
        this.groundWetness = groundWetness ?? throw new ArgumentNullException(nameof(groundWetness));
        this.isFreezing = isFreezing ?? throw new ArgumentNullException(nameof(isFreezing));
        this.player = player ?? throw new ArgumentNullException(nameof(player));
        this.creatures = creatures ?? throw new ArgumentNullException(nameof(creatures));
    }

    internal long Stamped => snowStamped + mudStamped + sandStamped;

    internal bool Shown => shown;

    public void Start()
    {
        if (marks is not null)
        {
            return;
        }

        SpatialSession session = walkingSession();
        marks = engine.GroundMarks.Create(new GroundMarksCreateRequest(
            session,
            new WorldOriginGlobalPosition(0, 0, 0, 0, 0, 0))
        {
            CellSize = GroundTrackPolicy.CellSizeMetres,
        });

        SyncGrounds(force: true);
        engine.GroundMarks.SetStamp(marks, GroundTrackPolicy.BootStampId, GroundSole.Boot());
        engine.GroundMarks.SetStamp(marks, GroundTrackPolicy.PawStampId, GroundTrackPolicy.PawSole());
        BindSurfaces();

        (_, _, bool open) = player();
        SyncVisibility(open && overlayVisible);
    }

    /// <summary>
    /// Explicitly shows or hides ground marks when an overlay view (such as the world map) pauses walking updates.
    /// </summary>
    internal void SetVisible(bool visible)
    {
        overlayVisible = visible;
        if (marks is null)
        {
            return;
        }

        (_, _, bool open) = player();
        SyncVisibility(open && overlayVisible);
    }

    /// <summary>Samples the mark at a world-space point, converting through <see cref="WorldFrame"/>.</summary>
    internal GroundMark SampleAt(Vector3 worldPoint) =>
        marks is null ? default : engine.GroundMarks.Sample(marks, frame.ToLocal(worldPoint));

    /// <summary>Current Engine tile/byte readout for these ground marks.</summary>
    internal GroundMarksReadout ReadMarks() =>
        marks is null ? default : engine.GroundMarks.Read(marks);

    public void Update(ProductStep step)
    {
        if (marks is null)
        {
            return;
        }

        if (!surfacesBound)
        {
            BindSurfaces();
        }

        double now = hours();
        float wet = groundWetness();
        bool freezing = isFreezing();
        (Vector3 feet, bool grounded, bool open) = player();

        SyncVisibility(open && overlayVisible);
        SyncGrounds(force: false);
        AdvanceFills(feet, now, wet, freezing);

        if (open && overlayVisible)
        {
            WalkPlayer(feet, grounded, now, wet, freezing);

            HashSet<int> seen = [];
            foreach ((int id, Vector3 at) in creatures())
            {
                seen.Add(id);
                (Vector3 Last, float Walked, bool Left)? state = walkers.TryGetValue(id, out var known) ? known : null;
                WalkCreature(ref state, at, now, wet, freezing);
                if (state is { } kept)
                {
                    walkers[id] = kept;
                }
            }

            foreach (int gone in walkers.Keys.Where(id => !seen.Contains(id)).ToList())
            {
                walkers.Remove(gone);
            }
        }
        else
        {
            walking = null;
        }
    }

    private void BindSurfaces()
    {
        if (marks is null)
        {
            return;
        }

        Material? layered = walkingMaterial();
        SoftSurface[] surfaces = GroundTrackPolicy.BuildSoftSurfaces(layered);
        engine.GroundMarks.SetSurfaces(
            marks,
            GroundTrackPolicy.SnowGroundId,
            GroundTrackPolicy.TexelsPerMetre,
            surfaces);
        surfacesBound = layered is not null;
    }

    private void SyncGrounds(bool force)
    {
        if (marks is null)
        {
            return;
        }

        float wet = groundWetness();
        bool freezing = isFreezing();
        float targetDepth = GroundTrackPolicy.MudDepth(wet, freezing);
        float targetWater = GroundTrackPolicy.MudWaterLevel(wet, freezing);
        if (!force
            && !float.IsNaN(appliedMudDepth)
            && !float.IsNaN(appliedMudWater)
            && MathF.Abs(targetDepth - appliedMudDepth) < MudGroundUpdateStep
            && MathF.Abs(targetWater - appliedMudWater) < MudGroundUpdateStep)
        {
            return;
        }

        appliedMudDepth = targetDepth;
        appliedMudWater = targetWater;
        engine.GroundMarks.SetGrounds(marks, GroundTrackPolicy.BuildSoftGrounds(wet, freezing));
    }

    private void SyncVisibility(bool wantShown)
    {
        if (marks is null || wantShown == shown)
        {
            return;
        }

        if (wantShown)
        {
            engine.GroundMarks.Show(marks);
        }
        else
        {
            engine.GroundMarks.Hide(marks);
        }

        shown = wantShown;
    }

    private void AdvanceFills(Vector3 feet, double now, float wet, bool freezing)
    {
        if (marks is null)
        {
            return;
        }

        bool jumped = float.IsNaN(lastFillPlayerAt.X) || Vector3.Distance(lastFillPlayerAt, feet) > GapMetres;
        double fallenNow = cover.FallenAt(feet.X, feet.Z, now);
        double depthNow = cover.DepthAt(feet.X, feet.Z, now);

        if (!double.IsNaN(lastFillHours) && now > lastFillHours)
        {
            double deltaHours = now - lastFillHours;
            double deltaFallen = !jumped && !double.IsNaN(lastFallenAtPlayer)
                ? Math.Max(0d, fallenNow - lastFallenAtPlayer)
                : 0d;

            pendingSnowFill += GroundTrackPolicy.SnowFillMetres(deltaFallen, deltaHours);
            pendingMudFill += GroundTrackPolicy.MudFillMetres(deltaHours, wet, freezing);
            pendingSandFill += GroundTrackPolicy.SandFillMetres(deltaHours);
        }

        lastFillHours = now;
        lastFallenAtPlayer = fallenNow;
        lastFillPlayerAt = feet;

        // If snow has completely melted away on non-frozen ground, flush remaining snow marks promptly.
        if (hadSnowMarks && depthNow < GroundTrackPolicy.SnowMeltedBelow && surfaceBlockAt(feet) != BlockId.Snow)
        {
            ApplyFill(GroundTrackPolicy.SnowGroundId, GroundTrackPolicy.SnowMaxDepth);
            pendingSnowFill = 0f;
            hadSnowMarks = false;
        }
        else if (pendingSnowFill >= MinFillStepMetres)
        {
            ApplyFill(GroundTrackPolicy.SnowGroundId, pendingSnowFill);
            pendingSnowFill = 0f;
        }

        if (pendingMudFill >= MinFillStepMetres)
        {
            ApplyFill(GroundTrackPolicy.MudGroundId, pendingMudFill);
            pendingMudFill = 0f;
        }

        if (pendingSandFill >= MinFillStepMetres)
        {
            ApplyFill(GroundTrackPolicy.SandGroundId, pendingSandFill);
            pendingSandFill = 0f;
        }
    }

    private void ApplyFill(uint groundId, float metres)
    {
        if (marks is null || metres <= 0f)
        {
            return;
        }

        try
        {
            engine.GroundMarks.Fill(marks, groundId, metres);
        }
        catch (EngineCallException exception)
        {
            refused++;
            lastFailure = exception.Message;
        }
    }

    private void WalkPlayer(Vector3 feet, bool grounded, double now, float wet, bool freezing)
    {
        if (walking is not { } s || Vector3.Distance(s.Last, feet) > GapMetres)
        {
            walking = (feet, 0f, false, grounded, -Vector2.UnitY);
            return;
        }

        Vector2 moved = new(feet.X - s.Last.X, feet.Z - s.Last.Z);
        float stepDistance = moved.Length();
        Vector2 facing = stepDistance > 1e-4f ? moved / stepDistance : s.Facing;
        float walked = s.Walked + stepDistance;
        bool left = s.Left;

        // Touching down from a jump/fall presses both boots side-by-side slightly deeper.
        if (!s.Grounded && grounded)
        {
            Stamp(feet, facing, left: true, PlayerFootSpread, isPaw: false, isLanding: true, now, wet, freezing);
            Stamp(feet, facing, left: false, PlayerFootSpread, isPaw: false, isLanding: true, now, wet, freezing);
            walked = 0f;
        }
        else if (grounded && walked >= PlayerStride && stepDistance > 1e-4f)
        {
            walked %= PlayerStride;
            left = !left;
            Stamp(feet, facing, left, PlayerFootSpread, isPaw: false, isLanding: false, now, wet, freezing);
        }

        walking = (feet, grounded ? walked : s.Walked, left, grounded, facing);
    }

    private void WalkCreature(ref (Vector3 Last, float Walked, bool Left)? state, Vector3 feet, double now, float wet, bool freezing)
    {
        if (state is not { } s || Vector3.Distance(s.Last, feet) > GapMetres)
        {
            state = (feet, 0f, false);
            return;
        }

        Vector2 moved = new(feet.X - s.Last.X, feet.Z - s.Last.Z);
        float stepDistance = moved.Length();
        float walked = s.Walked + stepDistance;
        bool left = s.Left;
        if (walked >= CreatureStride && stepDistance > 1e-4f)
        {
            walked %= CreatureStride;
            left = !left;
            Stamp(feet, moved / stepDistance, left, CreatureFootSpread, isPaw: true, isLanding: false, now, wet, freezing);
        }

        state = (feet, walked, left);
    }

    private void Stamp(
        Vector3 feet,
        Vector2 way,
        bool left,
        float spread,
        bool isPaw,
        bool isLanding,
        double now,
        float wet,
        bool freezing)
    {
        if (marks is null)
        {
            return;
        }

        Vector3 side = new(-way.Y, 0f, way.X);
        Vector3 footWorld = feet + (side * (left ? -spread : spread));
        BlockId groundBlock = surfaceBlockAt(footWorld);
        double snowDepth = cover.DepthAt(footWorld.X, footWorld.Z, now);
        (uint groundId, float sink) = GroundTrackPolicy.ResolvePress(groundBlock, snowDepth, wet, freezing, isPaw, isLanding);
        if (groundId == 0u || sink <= 0f)
        {
            return;
        }

        PressMark(groundId, isPaw ? GroundTrackPolicy.PawStampId : GroundTrackPolicy.BootStampId, footWorld, way, isPaw ? PawSize : BootSize, sink);
    }

    private void PressMark(uint groundId, uint stampId, Vector3 footWorld, Vector2 way, Vector2 size, float sink)
    {
        if (marks is null)
        {
            return;
        }

        Vector3 forward = way.LengthSquared() > 1e-6f
            ? Vector3.Normalize(new Vector3(way.X, 0f, way.Y))
            : -Vector3.UnitZ;
        Vector3 local = frame.ToLocal(footWorld);
        GroundPress press = GroundPresses.Foot(groundId, stampId, local, forward, size, sink);
        try
        {
            engine.GroundMarks.Press(marks, press);
            if (groundId == GroundTrackPolicy.SnowGroundId)
            {
                snowStamped++;
                hadSnowMarks = true;
            }
            else if (groundId == GroundTrackPolicy.MudGroundId)
            {
                mudStamped++;
            }
            else if (groundId == GroundTrackPolicy.SandGroundId)
            {
                sandStamped++;
            }
        }
        catch (EngineCallException exception)
        {
            refused++;
            lastFailure = exception.Message;
        }
    }

    /// <summary>For measuring (#10068, #12498): presses a grid of boot and paw prints around the player.</summary>
    internal string Fill()
    {
        if (marks is null)
        {
            return "tracks marks=uninitialized";
        }

        (Vector3 feet, _, _) = player();
        double now = hours();
        float wet = groundWetness();
        bool freezing = isFreezing();
        int side = (int)Math.Ceiling(Math.Sqrt(FillPairs * 2));
        for (int i = 0; i < FillPairs * 2; i++)
        {
            Vector3 at = feet + new Vector3(((i % side) - (side / 2)) * FillSpacing, 0f, ((i / side) - (side / 2)) * FillSpacing);
            bool isPaw = i % 3 == 0;
            BlockId block = surfaceBlockAt(at);
            double snowDepth = cover.DepthAt(at.X, at.Z, now);
            (uint groundId, float sink) = GroundTrackPolicy.ResolvePress(block, snowDepth, wet, freezing, isPaw);
            if (groundId == 0u)
            {
                groundId = GroundTrackPolicy.SnowGroundId;
                sink = GroundTrackPolicy.MinSnowSink;
            }

            PressMark(groundId, isPaw ? GroundTrackPolicy.PawStampId : GroundTrackPolicy.BootStampId, at, -Vector2.UnitY, isPaw ? PawSize : BootSize, sink);
        }

        return Readout();
    }

    public void Restart()
    {
        if (marks is not null)
        {
            engine.GroundMarks.Clear(marks);
        }

        walking = null;
        walkers.Clear();
        lastFillHours = double.NaN;
        lastFallenAtPlayer = double.NaN;
        lastFillPlayerAt = new Vector3(float.NaN, float.NaN, float.NaN);
        pendingSnowFill = 0f;
        pendingMudFill = 0f;
        pendingSandFill = 0f;
        hadSnowMarks = false;
        snowStamped = 0;
        mudStamped = 0;
        sandStamped = 0;
    }

    public void Dispose()
    {
        if (marks is null)
        {
            return;
        }

        if (shown)
        {
            engine.GroundMarks.Hide(marks);
            shown = false;
        }

        marks.Dispose();
        marks = null;
    }

    internal string Readout()
    {
        GroundMarksReadout held = ReadMarks();
        (Vector3 feet, _, _) = player();
        GroundMark here = SampleAt(feet);
        return string.Create(CultureInfo.InvariantCulture,
            $"tracks mode=ground-marks texelsPerMetre={GroundTrackPolicy.TexelsPerMetre:F0} shown={shown} tiles={held.Tiles} bytes={held.Bytes} ")
            + string.Create(CultureInfo.InvariantCulture,
            $"stamped={Stamped}(snow={snowStamped},mud={mudStamped},sand={sandStamped}) walkers={walkers.Count} ")
            + string.Create(CultureInfo.InvariantCulture,
            $"wetness={groundWetness():F2} mudDepth={appliedMudDepth:F3}m mudWater={appliedMudWater:F3}m here=(g={here.Ground},pressed={here.Pressed:F3}m) refused={refused} failure={lastFailure}");
    }
}
