using System.Globalization;
using System.Numerics;
using Rusty.Engine;

namespace CraftSurvive.Game.Modules.Debugging;

/// <summary>Active camera mode of <see cref="ObserverCamera"/> (#11667).</summary>
internal enum ObserverCameraMode
{
    Off,
    OverheadTown,
    FreeFly,
    Follow,
}

/// <summary>Resolved world position and display label of a followed entity for <see cref="ObserverCamera"/> (#11667).</summary>
internal readonly record struct ObserverFollowTarget(string Id, string Label, Vector3 WorldPos);

/// <summary>
/// Dedicated product observer camera for live in-game inspection (#11667).
/// Supports bird's-eye overhead town framing, free pan/orbit/zoom, and entity following while leaving the
/// player avatar anchored in place so active-town streaming, <c>TownPresence</c>, <c>TownPeopleSim</c>, and
/// <c>PeoplePresence</c> keep running uninterrupted. Also owns the diagnostic <see cref="Schematic"/> clutter
/// suppression toggle (never mutating saves or user options).
/// </summary>
internal sealed class ObserverCamera : IDisposable
{
    internal const float MinDistanceMetres = 8f;
    internal const float MaxDistanceMetres = 260f;
    internal const float DefaultOverheadDistanceMetres = 75f;
    internal const float MinOverheadDistanceMetres = 55f;
    internal const float MaxOverheadDistanceMetres = 115f;
    internal const float OverheadReachScale = 1.15f;
    internal const float FreeFlyInitialDistanceMetres = 24f;
    internal const float FollowInitialDistanceMetres = 16f;

    internal const float OverheadPitchDegrees = -78f;
    internal const float FreeFlyInitialPitchDegrees = -35f;
    internal const float FollowInitialPitchDegrees = -38f;
    internal const float MinPitchDegrees = -89f;
    internal const float MaxOverheadPitchDegrees = -10f;
    internal const float MaxFreeFlyPitchDegrees = 45f;

    private const double FieldOfViewDegrees = 55d;
    private const double NearDistanceMetres = 0.25d;
    private const double FarDistanceMetres = 2400d;
    private const double SampleSeconds = 1d / 60d;
    private const double DelaySeconds = 1d / 60d;
    private const double MaxInputStepSeconds = 0.1d;

    private const float PanSpeedMetresPerSecond = 32f;
    private const float VerticalSpeedMetresPerSecond = 24f;
    private const float KeyOrbitRadiansPerSecond = 1.6f;
    private const float KeyZoomRatePerSecond = 1.4f;
    private const float ZoomPerWheelUnit = 0.0015f;
    private const float OrbitRadiansPerViewport = MathF.PI;
    private const float OrbitRadiansPerPointerUnit = 0.006f;
    private const float DistancePanScaleBase = 40f;

    private readonly IEngineContext engine;
    private readonly Func<Vector3, Vector3> worldToLocal;

    private Camera? camera;
    private ulong samples;
    private bool keyForward, keyBackward, keyRight, keyLeft, keyUp, keyDown;
    private bool keyYawLeft, keyYawRight, keyPitchUp, keyPitchDown, keyZoomIn, keyZoomOut;
    private bool orbiting;
    private Vector2? orbitCursor;
    private bool disposed;

    internal ObserverCamera(IEngineContext engine, Func<Vector3, Vector3> worldToLocal)
    {
        this.engine = engine ?? throw new ArgumentNullException(nameof(engine));
        this.worldToLocal = worldToLocal ?? throw new ArgumentNullException(nameof(worldToLocal));
    }

    internal ObserverCameraMode Mode { get; private set; } = ObserverCameraMode.Off;
    internal bool Active => Mode != ObserverCameraMode.Off;
    internal bool Schematic { get; set; }
    internal Vector3 FocusWorldPos { get; private set; }
    internal float DistanceMetres { get; private set; } = DefaultOverheadDistanceMetres;
    internal float YawRadians { get; private set; }
    internal float PitchRadians { get; private set; } = DegreesToRadians(OverheadPitchDegrees);
    internal string? FollowTargetId { get; private set; }
    internal string? FollowTargetLabel { get; private set; }
    internal Camera? Handle => camera;

    /// <summary>Current observer camera eye position in world metres, derived from focus, distance, yaw, and pitch.</summary>
    internal Vector3 EyeWorldPos
    {
        get
        {
            float elevation = -PitchRadians;
            float horiz = MathF.Cos(elevation) * DistanceMetres;
            float vert = MathF.Sin(elevation) * DistanceMetres;
            return FocusWorldPos + new Vector3(horiz * MathF.Sin(YawRadians), vert, horiz * MathF.Cos(YawRadians));
        }
    }

    /// <summary>Snaps the observer camera into a bird's-eye view centred over a town pad without moving the player.</summary>
    internal void EnterOverheadTown(Vector3 townCentreWorld, float reachMetres)
    {
        ThrowIfDisposed();
        ClearInput();
        FollowTargetId = null;
        FollowTargetLabel = null;
        Mode = ObserverCameraMode.OverheadTown;
        FocusWorldPos = townCentreWorld;
        DistanceMetres = Math.Clamp(reachMetres * OverheadReachScale, MinOverheadDistanceMetres, MaxOverheadDistanceMetres);
        YawRadians = 0f;
        PitchRadians = DegreesToRadians(OverheadPitchDegrees);
        ActivateAndPublish();
    }

    /// <summary>Enters free pan/orbit/zoom observer mode starting near <paramref name="startWorldPos"/>.</summary>
    internal void EnterFreeFly(Vector3 startWorldPos, float startYawRadians = 0f)
    {
        ThrowIfDisposed();
        ClearInput();
        FollowTargetId = null;
        FollowTargetLabel = null;
        Mode = ObserverCameraMode.FreeFly;
        FocusWorldPos = startWorldPos;
        DistanceMetres = FreeFlyInitialDistanceMetres;
        YawRadians = NormalizeRadians(startYawRadians);
        PitchRadians = DegreesToRadians(FreeFlyInitialPitchDegrees);
        ActivateAndPublish();
    }

    /// <summary>Enters follow mode tracking <paramref name="target"/> while allowing orbit and zoom around them.</summary>
    internal void EnterFollow(ObserverFollowTarget target)
    {
        ThrowIfDisposed();
        ClearInput();
        Mode = ObserverCameraMode.Follow;
        FollowTargetId = target.Id;
        FollowTargetLabel = target.Label;
        FocusWorldPos = target.WorldPos;
        DistanceMetres = FollowInitialDistanceMetres;
        PitchRadians = DegreesToRadians(FollowInitialPitchDegrees);
        ActivateAndPublish();
    }

    /// <summary>Deactivates observer mode and invokes <paramref name="restorePlayerCamera"/> to return to first-person view.</summary>
    internal void Deactivate(Action? restorePlayerCamera = null)
    {
        ClearInput();
        FollowTargetId = null;
        FollowTargetLabel = null;
        bool wasActive = Active;
        Mode = ObserverCameraMode.Off;
        if (wasActive)
            restorePlayerCamera?.Invoke();
    }

    /// <summary>Sets observer focus, distance, and angles directly (clamped to valid bounds) and republishes if active.</summary>
    internal void SetPose(Vector3 focusWorldPos, float distanceMetres, float yawDegrees, float pitchDegrees)
    {
        FocusWorldPos = focusWorldPos;
        DistanceMetres = Math.Clamp(distanceMetres, MinDistanceMetres, MaxDistanceMetres);
        YawRadians = NormalizeRadians(DegreesToRadians(yawDegrees));
        PitchRadians = ClampPitch(DegreesToRadians(pitchDegrees));
        if (Active) Publish();
    }

    /// <summary>Clears held keyboard and pointer-drag state (e.g. when focus shifts to a menu or shell).</summary>
    internal void ClearInput()
    {
        keyForward = keyBackward = keyRight = keyLeft = keyUp = keyDown = false;
        keyYawLeft = keyYawRight = keyPitchUp = keyPitchDown = keyZoomIn = keyZoomOut = false;
        orbiting = false;
        orbitCursor = null;
    }

    /// <summary>
    /// Advances observer pan/orbit/zoom input and optional follow-target tracking, publishing the updated Engine
    /// camera descriptor. Uses host elapsed time so camera navigation remains responsive even while simulation is paused.
    /// </summary>
    internal bool Update(
        ReadOnlySpan<ProductInputEvent> events,
        double hostDeltaSeconds,
        Func<string, ObserverFollowTarget?>? resolveFollowTarget = null)
    {
        if (disposed || !Active) return false;

        foreach (ProductInputEvent input in events)
            ApplyInput(input);

        float dt = (float)Math.Clamp(hostDeltaSeconds, 0d, MaxInputStepSeconds);
        if (dt > 0f)
        {
            float heldForward = Axis(keyForward, keyBackward);
            float heldRight = Axis(keyRight, keyLeft);
            float heldUp = Axis(keyUp, keyDown);
            float heldYaw = Axis(keyYawLeft, keyYawRight);
            float heldPitch = Axis(keyPitchUp, keyPitchDown);
            float heldZoom = Axis(keyZoomOut, keyZoomIn);

            if (heldYaw != 0f || heldPitch != 0f)
                Turn(heldYaw * KeyOrbitRadiansPerSecond * dt, heldPitch * KeyOrbitRadiansPerSecond * dt);

            if (heldZoom != 0f)
                DistanceMetres = Math.Clamp(DistanceMetres * MathF.Exp(heldZoom * KeyZoomRatePerSecond * dt), MinDistanceMetres, MaxDistanceMetres);

            if (Mode != ObserverCameraMode.Follow && (heldForward != 0f || heldRight != 0f || heldUp != 0f))
            {
                // Pan speed scales gently with altitude/distance so overhead town pans feel responsive without twitching up close.
                float panScale = MathF.Max(0.4f, DistanceMetres / DistancePanScaleBase);
                Vector3 forward = new(-MathF.Sin(YawRadians), 0f, -MathF.Cos(YawRadians));
                Vector3 right = new(MathF.Cos(YawRadians), 0f, -MathF.Sin(YawRadians));
                Vector3 delta = (forward * heldForward + right * heldRight) * (PanSpeedMetresPerSecond * panScale * dt);
                if (Mode == ObserverCameraMode.FreeFly && heldUp != 0f)
                    delta.Y += heldUp * VerticalSpeedMetresPerSecond * dt;
                FocusWorldPos += delta;
            }
        }

        if (Mode == ObserverCameraMode.Follow && FollowTargetId is string id && resolveFollowTarget is not null)
        {
            if (resolveFollowTarget(id) is ObserverFollowTarget updated)
            {
                FocusWorldPos = updated.WorldPos;
                FollowTargetLabel = updated.Label;
            }
        }

        Publish();
        return true;
    }

    /// <summary>Re-activates the observer camera on the Engine (e.g. after returning from an overlay screen).</summary>
    internal void ActivateIfRunning()
    {
        if (!Active || disposed) return;
        ActivateAndPublish();
    }

    /// <summary>Resets mode, follow state, input, and schematic flag cleanly (for world reload/teardown).</summary>
    internal void Reset(Action? restorePlayerCamera = null)
    {
        Schematic = false;
        Deactivate(restorePlayerCamera);
    }

    internal string Readout() => string.Create(CultureInfo.InvariantCulture,
        $"mode={Mode} schematic={(Schematic ? "on" : "off")} " +
        $"focus={FocusWorldPos.X:F1},{FocusWorldPos.Y:F1},{FocusWorldPos.Z:F1} " +
        $"eye={EyeWorldPos.X:F1},{EyeWorldPos.Y:F1},{EyeWorldPos.Z:F1} " +
        $"dist={DistanceMetres:F1} yaw={RadiansToDegrees(YawRadians):F0} pitch={RadiansToDegrees(PitchRadians):F0} " +
        $"follow={(FollowTargetLabel ?? FollowTargetId ?? "none")}");

    public void Dispose()
    {
        if (disposed) return;
        ClearInput();
        Mode = ObserverCameraMode.Off;
        Schematic = false;
        FollowTargetId = null;
        FollowTargetLabel = null;
        if (camera is not null)
        {
            camera.Dispose();
            camera = null;
        }

        disposed = true;
    }

    private void ApplyInput(ProductInputEvent input)
    {
        switch (input.Kind)
        {
            case InputEventKind.Clear:
                ClearInput();
                break;
            case InputEventKind.Key when input.Edge != InputEdge.None:
                bool held = input.Edge is InputEdge.Pressed or InputEdge.Held;
                switch (input.Keyboard)
                {
                    case KeyboardControl.KeyW: keyForward = held; break;
                    case KeyboardControl.KeyS: keyBackward = held; break;
                    case KeyboardControl.KeyD: keyRight = held; break;
                    case KeyboardControl.KeyA: keyLeft = held; break;
                    case KeyboardControl.Space: keyUp = held; break;
                    case KeyboardControl.ShiftLeft:
                    case KeyboardControl.ShiftRight: keyDown = held; break;
                    case KeyboardControl.KeyQ: keyYawLeft = held; break;
                    case KeyboardControl.KeyE: keyYawRight = held; break;
                    case KeyboardControl.KeyR: keyPitchDown = held; break;
                    case KeyboardControl.KeyF: keyPitchUp = held; break;
                    case KeyboardControl.KeyZ: keyZoomIn = held; break;
                    case KeyboardControl.KeyX: keyZoomOut = held; break;
                }

                break;
            case InputEventKind.Wheel:
                DistanceMetres = Math.Clamp(DistanceMetres * MathF.Exp(input.Y * ZoomPerWheelUnit), MinDistanceMetres, MaxDistanceMetres);
                break;
            case InputEventKind.PointerButton when input.PointerButton == PointerButton.Secondary && input.Edge != InputEdge.None:
                bool nowOrbiting = input.Edge is InputEdge.Pressed or InputEdge.Held;
                if (nowOrbiting && !orbiting)
                    orbitCursor = input.HasPosition ? new Vector2(input.X, input.Y) : null;
                else if (!nowOrbiting)
                    orbitCursor = null;
                orbiting = nowOrbiting;
                break;
            case InputEventKind.PointerPosition when orbiting:
                Vector2 cursor = new(input.X, input.Y);
                if (orbitCursor is Vector2 from)
                    Turn(-(cursor.X - from.X) * OrbitRadiansPerViewport, (cursor.Y - from.Y) * OrbitRadiansPerViewport);
                orbitCursor = cursor;
                break;
            case InputEventKind.PointerDelta when orbiting:
                Turn(-input.X * OrbitRadiansPerPointerUnit, -input.Y * OrbitRadiansPerPointerUnit);
                break;
        }
    }

    private void ActivateAndPublish()
    {
        camera ??= engine.CameraView.CreateCamera(BuildDescriptor());
        engine.CameraView.SetActiveCamera(camera);
        Publish();
    }

    private void Publish()
    {
        if (camera is null) return;
        samples++;
        engine.CameraView.UpdateCameraSample(new CameraSampleRequest(
            camera,
            BuildDescriptor(),
            samples * SampleSeconds,
            DelaySeconds,
            CameraInterpolation.Latest,
            1));
    }

    private CameraDescriptor BuildDescriptor()
    {
        Vector3 eyeLocal = worldToLocal(EyeWorldPos);
        Vector3 focusLocal = worldToLocal(FocusWorldPos);
        if (!CameraQueries.TryLookAtPose(eyeLocal, focusLocal, 0d, out CameraPose pose))
            pose = new CameraPose(eyeLocal, RadiansToDegrees(PitchRadians), RadiansToDegrees(YawRadians));

        return new CameraDescriptor(
            pose,
            CameraBasisMode.Derived,
            default,
            new CameraProjection(CameraProjectionKind.Perspective, FieldOfViewDegrees, 0d, NearDistanceMetres, FarDistanceMetres),
            CameraViewports.Full);
    }

    private void Turn(float deltaYawRadians, float deltaPitchRadians)
    {
        YawRadians = NormalizeRadians(YawRadians + deltaYawRadians);
        PitchRadians = ClampPitch(PitchRadians + deltaPitchRadians);
    }

    private float ClampPitch(float pitchRadians)
    {
        float maxDegrees = Mode == ObserverCameraMode.FreeFly ? MaxFreeFlyPitchDegrees : MaxOverheadPitchDegrees;
        return Math.Clamp(pitchRadians, DegreesToRadians(MinPitchDegrees), DegreesToRadians(maxDegrees));
    }

    private void ThrowIfDisposed()
    {
        if (disposed) throw new ObjectDisposedException(nameof(ObserverCamera));
    }

    private static float Axis(bool positive, bool negative) => positive == negative ? 0f : positive ? 1f : -1f;
    private static float DegreesToRadians(float degrees) => degrees * (MathF.PI / 180f);
    private static float RadiansToDegrees(float radians) => radians * (180f / MathF.PI);

    private static float NormalizeRadians(float radians)
    {
        float twoPi = MathF.PI * 2f;
        float wrapped = radians % twoPi;
        return wrapped < 0f ? wrapped + twoPi : wrapped;
    }
}
