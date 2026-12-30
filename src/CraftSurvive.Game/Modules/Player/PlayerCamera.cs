using System.Globalization;
using System.Numerics;
using Rusty.Engine;
using Rusty.Engine.Input;
using RustyWorlds.Moving;
using RustyWorlds.Playing;
using RustyWorlds.Walking;

namespace CraftSurvive.Game.Modules.Player;

/// <summary>
/// The player's first-person camera backed by shared <see cref="FirstPersonView"/> (#13264):
/// keeps one authoritative <see cref="Gaze"/> for pointing, uses, strikes, shots, and throws,
/// layers bounded, clearance-clamped visual motion (<see cref="ViewOffset"/>) scaled by Engine
/// <see cref="FpsInput.CameraMotion"/>, preserves Wandering's tangent-space ADS zoom and pistol/rifle
/// viewmodel lenses, and emits explicit discontinuity cuts only on teleport, load, origin rebase,
/// penetration recovery, or external-view return.
/// </summary>
internal sealed class PlayerCamera : IDisposable
{
    private const double DelaySeconds = PlayerConstants.CameraPresentationDelaySeconds;

    /// <summary>Shared <see cref="ViewTuning"/> preserving Wandering's eye heights, lenses, aim zoom, and clip planes.</summary>
    internal static ViewTuning DefaultTuning { get; } = new()
    {
        StandingEyeBelowTop = PlayerConstants.StandingHeight - PlayerConstants.StandingEyeHeight,
        CrouchedEyeBelowTop = PlayerConstants.CrouchedHeight - PlayerConstants.CrouchedEyeHeight,
        WorldFovDegrees = (float)PlayerConstants.CameraFieldOfViewDegrees,
        HandFovDegrees = 0f,
        NearPlane = PlayerConstants.CameraNearDistance,
        FarPlane = PlayerConstants.CameraFarDistance,
        SampleDelaySeconds = DelaySeconds,
        AimWorldScale = PlayerConstants.AimedViewScale,
        AimHandFovDegrees = 0f,
        // Aim progress is synchronized from FirstPersonHeldView's weapon-specific ADS smoothstep
        // on world time; a 1 s unit ramp maps Advance(delta) 1:1 to progress changes.
        AimTransitionSeconds = 1f,
        AimTurnScale = PlayerConstants.AimedViewScale,
    };

    private readonly IEngineContext engine;
    private readonly FirstPersonView view;
    private Camera? camera;
    private double fieldOfViewDegrees = PlayerConstants.CameraFieldOfViewDegrees;
    private double aimedViewmodelFovDegrees;
    private float? developerHandFovOverride;
    private ulong publications;
    private ulong publishedUpdate;

    internal PlayerCamera(IEngineContext engine, ViewTuning? tuning = null)
    {
        this.engine = engine ?? throw new ArgumentNullException(nameof(engine));
        view = new FirstPersonView(tuning ?? DefaultTuning);
    }

    /// <summary>Underlying shared <see cref="FirstPersonView"/> policy.</summary>
    internal FirstPersonView View => view;

    /// <summary>Authoritative Engine look angles (never mutated by purely visual motion).</summary>
    internal LookState Look => view.Look;

    /// <summary>Authoritative unit forward gaze vector.</summary>
    internal Vector3 Forward => view.Forward;

    /// <summary>The vertical field of view option, in degrees (#9759).</summary>
    internal double FieldOfViewDegrees
    {
        get => fieldOfViewDegrees;
        set
        {
            fieldOfViewDegrees = value;
            SyncHandFovOverride(BaseWorldFov(null));
        }
    }

    /// <summary>How far the player is into aiming a gun, 0 to 1. The view narrows with it.</summary>
    internal float Aiming
    {
        get => view.AimProgress;
        set
        {
            float clamped = float.IsFinite(value) ? Math.Clamp(value, 0f, 1f) : 0f;
            float current = view.AimProgress;
            if (clamped > current)
            {
                view.Aiming = true;
                view.Advance(clamped - current);
            }
            else if (clamped < current)
            {
                view.Aiming = false;
                view.Advance(current - clamped);
            }
            view.Aiming = clamped > 0f;
            SyncHandFovOverride(BaseWorldFov(null));
        }
    }

    /// <summary>The arms' and gun's own field of view when fully aimed; 0 keeps the player's unzoomed world FOV.</summary>
    internal double AimedViewmodelFovDegrees
    {
        get => aimedViewmodelFovDegrees;
        set
        {
            aimedViewmodelFovDegrees = value;
            SyncHandFovOverride(BaseWorldFov(null));
        }
    }

    /// <summary>Optional developer world FOV override in degrees (null returns to Engine option).</summary>
    internal double? DeveloperWorldFovOverride
    {
        get => view.WorldFovOverride;
        set
        {
            view.WorldFovOverride = value;
            SyncHandFovOverride(BaseWorldFov(null));
        }
    }

    /// <summary>Optional developer held-item FOV override in degrees (0 follows world, e.g. 55.1 fixed, null uses ADS/default).</summary>
    internal float? DeveloperHandFovOverride
    {
        get => developerHandFovOverride;
        set
        {
            developerHandFovOverride = value;
            SyncHandFovOverride(BaseWorldFov(null));
        }
    }

    /// <summary>How much smaller aiming makes the view, by its half width: 1 at the hip.</summary>
    internal float AimScale => 1f - ((1f - view.Tuning.AimWorldScale) * view.AimProgress);

    /// <summary>
    /// The far clip, in metres, taken on the next publication: far enough for all the far field draws
    /// (R9781-1), so its ground, not the sunk horizon beneath it, is what the player sees out to its reach.
    /// </summary>
    internal double FarDistance
    {
        get => view.FarPlaneOverride ?? view.Tuning.FarPlane;
        set => view.FarPlaneOverride = value;
    }

    /// <summary>The first-person camera once created: what the horizon's backdrop link names (#9779).</summary>
    internal Camera? Handle => camera;

    /// <summary>Latest published Engine <see cref="CameraSampleRequest"/>.</summary>
    internal CameraSampleRequest LastSample => view.LastSample;

    /// <summary>Latest drawn camera pose (including bounded, clearance-clamped visual motion).</summary>
    internal CameraPose LastDrawnPose => view.LastDrawnPose;

    /// <summary>Latest visual roll in degrees applied to the drawn camera.</summary>
    internal double LastRollDegrees => view.LastRollDegrees;

    /// <summary>Whether the next published sample will emit an explicit discontinuity cut (<c>Cut = 1</c>).</summary>
    internal bool CutPending => view.CutPending;

    /// <summary>Authoritative eye position from capsule centre and resolved body/stance.</summary>
    internal Vector3 EyesFromCentre(Vector3 centre, BodySize body, CharacterStance stance) =>
        view.EyesFromCentre(centre, body, stance);

    /// <summary>Authoritative gaze ray (eyes + forward) unaffected by purely visual motion.</summary>
    internal Gaze GazeAt(Vector3 eyes) => view.GazeAt(eyes);

    /// <summary>Resolves current world and held-item lenses from Engine <see cref="FpsInput"/> options and aim state.</summary>
    internal ViewLens Lens(FpsInput fpsInput)
    {
        ArgumentNullException.ThrowIfNull(fpsInput);
        SyncHandFovOverride(BaseWorldFov(fpsInput));
        return view.Lens(fpsInput);
    }

    /// <summary>Pure geometric frustum half-extents at <paramref name="depth"/> metres from the eye.</summary>
    internal ViewFraming Framing(FpsInput fpsInput, float depth, float aspectRatio = 16f / 9f) =>
        Lens(fpsInput).Framing(depth, aspectRatio);

    internal void Create(Vector3 eye, LookState look, FpsInput fpsInput, ulong update)
    {
        ArgumentNullException.ThrowIfNull(fpsInput);
        view.Place(ClampLook(look), resetAim: false);
        SyncHandFovOverride(BaseWorldFov(fpsInput));
        camera = engine.CameraView.CreateCamera(view.Describe(eye, fpsInput));
        engine.CameraView.SetActiveCamera(camera);
        publications = 1UL;
        publishedUpdate = update;
    }

    /// <summary>The next sample jumps rather than interpolating: a teleport, load, recovery, or rebase moved the eye.</summary>
    internal void Cut() => view.Cut();

    /// <summary>Sets authoritative facing (clamped to Engine <see cref="PlayerBody.Look"/> bounds) and requests a discontinuity cut.</summary>
    internal void Place(LookState look, bool resetAim = false)
    {
        view.Place(ClampLook(look), resetAim);
        SyncHandFovOverride(BaseWorldFov(null));
    }

    /// <summary>Sets authoritative facing directly (clamped to Engine <see cref="PlayerBody.Look"/> bounds) without altering cut state.</summary>
    internal void SetLook(LookState look) => view.SetLook(ClampLook(look));

    private static LookState ClampLook(LookState look) =>
        Rusty.Engine.Look.IntegrateClamped(new LookRequest(look, Vector2.Zero, PlayerBody.Look)).After;

    /// <summary>Marks an explicit discontinuity cut on a world-origin rebase while preserving facing and aim.</summary>
    internal void MoveOrigin() => view.MoveOrigin();

    internal void Activate()
    {
        if (camera is not null) engine.CameraView.SetActiveCamera(camera);
        view.Cut();
    }

    internal void Publish(
        Vector3 eye,
        FpsInput fpsInput,
        double sampleTimeSeconds,
        ulong update,
        in ViewOffset visualOffset = default,
        in ViewClearance clearance = default,
        bool worldHeld = false)
    {
        ArgumentNullException.ThrowIfNull(fpsInput);
        Camera active = camera ?? throw new InvalidOperationException("CraftSurvive camera is unavailable.");
        SyncHandFovOverride(BaseWorldFov(fpsInput));
        CameraSampleRequest sample = view.Sample(
            active,
            eye,
            fpsInput,
            sampleTimeSeconds,
            flying: null,
            in visualOffset,
            in clearance,
            worldHeld);
        engine.CameraView.UpdateCameraSample(sample);
        publications = checked(publications + 1UL);
        publishedUpdate = update;
    }

    internal string Readout() => string.Create(CultureInfo.InvariantCulture,
        $"cameraPresentation={CameraInterpolation.Position};cameraDelaySeconds={DelaySeconds};cameraPublications={publications};cameraPublishedUpdate={publishedUpdate};cameraCut={view.LastSample.Cut}");

    public void Dispose()
    {
        if (camera is null)
        {
            return;
        }

        engine.CameraView.ClearActiveCamera(new ClearActiveCameraRequest(0U));
        camera.Dispose();
        camera = null;
    }

    private double BaseWorldFov(FpsInput? fpsInput)
    {
        if (view.WorldFovOverride is double ov && double.IsFinite(ov) && ov > 1d && ov < 179d)
            return ov;
        if (fpsInput is not null)
            return fpsInput.FieldOfView(view.Tuning.WorldFovDegrees);
        return fieldOfViewDegrees;
    }

    private void SyncHandFovOverride(double baseWorldFov)
    {
        if (developerHandFovOverride is float devHand)
        {
            view.HandFovOverride = devHand;
            return;
        }

        float aim = view.AimProgress;
        if (aim <= 0f || aimedViewmodelFovDegrees <= 0d)
        {
            view.HandFovOverride = null;
            return;
        }

        double safeBase = double.IsFinite(baseWorldFov) && baseWorldFov > 1d && baseWorldFov < 179d
            ? baseWorldFov
            : PlayerConstants.CameraFieldOfViewDegrees;
        double ratio = Math.Tan(aimedViewmodelFovDegrees * Math.PI / 360d) / Math.Tan(safeBase * Math.PI / 360d);
        view.HandFovOverride = (float)FirstPersonView.Narrowed(safeBase, 1d + ((ratio - 1d) * aim));
    }
}
