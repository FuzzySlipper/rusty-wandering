using System.Numerics;
using CraftSurvive.Game.Modules.Towns;
using CraftSurvive.Game.Modules.World;
using Rusty.Engine;

namespace CraftSurvive.Game.Modules.People;

/// <summary>
/// Live 3D <c>rusty-parahuman</c> portrait frame for town conversations (#11641, #11642, settled by Patch 2026-12-12).
/// Renders the speaking resident's <see cref="CharacterLod.Medium"/> body at an isolated portrait stage into the
/// existing <c>town-portrait</c> UI window via <c>CameraView.SetViewportAnchor</c> and <c>SetCameraComposition</c>,
/// driving blinking, eye dart, eye gaze, and talking mouth morphs on unscaled host time via
/// <see cref="PeoplePresence.ApplyPortrait"/>.
/// </summary>
internal sealed class PeoplePortraitView(IEngineContext engine) : IDisposable
{
    private static readonly Vector3 StageOrigin = new(0f, -2048f, 0f);
    private const float PortraitDistance = 0.58f;
    private const float PortraitEyeDrop = 0.12f;
    private const float PortraitFovDegrees = 30f;
    private const float PortraitNear = 0.05f;
    private const float PortraitFar = 8f;
    private const float TalkingSpeechLevel = 0.65f;

    // Fallback normalized viewport matching TownPortraitView's 3x window on 1920x1080 when no page reports the anchor.
    private static readonly CameraViewport FallbackViewport = new(409d / 1920d, 87d / 1080d, 381d / 1920d, 381d / 1080d);

    private Camera? portraitCamera;
    private PersonId? shownPersonId;
    private CharacterBody? body;
    private Appearance? appearance;
    private AnimationInstance? instance;
    private bool inSnapshot;
    private bool talking;
    private bool composed;
    private CharacterMood mood = CharacterMood.Neutral;

    private AnimationInstance? retiredInstance;
    private Appearance? retiredAppearance;
    private RenderResource? retiredMesh;
    private bool disposed;

    internal bool Active => body is not null && appearance is not null;
    internal PersonId? ShownPersonId => shownPersonId;
    internal string Readout => !Active ? "none" : talking ? "parahuman:talk" : "parahuman:rest";

    /// <summary>Shows <paramref name="person"/>'s 3D <see cref="CharacterLod.Medium"/> portrait in the UI window, or hides if null.</summary>
    internal void Show(
        PeoplePresence? presence,
        PersonRecord? person,
        bool isTalking,
        Camera? mainCamera,
        CharacterMood portraitMood = CharacterMood.Neutral)
    {
        if (disposed) return;

        if (presence is null || person is null)
        {
            Hide(mainCamera);
            return;
        }

        if (shownPersonId != person.Id || !Active)
        {
            RetireCurrent();
            CharacterBody? built = presence.CreatePortraitBody(person, withGarments: true);
            if (built is not { Ready: true } readyBody)
            {
                Hide(mainCamera);
                return;
            }

            body = readyBody;
            appearance = engine.Animation.CreateAnimatedMeshAppearance(new(readyBody.Mesh));
            shownPersonId = person.Id;
            EnsurePortraitCamera(readyBody.Height);
        }

        bool stateChanged = talking != isTalking || mood != portraitMood;
        talking = isTalking;
        mood = portraitMood;

        if (instance is not null && stateChanged)
            presence.ApplyPortrait(instance, mood, talking ? TalkingSpeechLevel : 0f, autoBlink: true, gazeYawDegrees: 3f, gazePitchDegrees: -1f);

        if (mainCamera is not null && portraitCamera is not null && !composed)
        {
            engine.CameraView.SetCameraComposition(new CameraCompositionRequest(
                new CameraCompositionView[]
                {
                    new(mainCamera, default, CameraViewports.Full, 0UL),
                    new(portraitCamera, default, FallbackViewport, 1UL),
                },
                ReadOnlyMemory<CameraCompositionPresentation>.Empty));
            composed = true;
        }
    }

    internal void Hide(Camera? mainCamera)
    {
        if (composed)
        {
            if (mainCamera is not null)
                engine.CameraView.SetActiveCamera(mainCamera);
            composed = false;
        }

        RetireCurrent();
        shownPersonId = null;
        talking = false;
    }

    /// <summary>Emits the portrait body's <see cref="AppearanceFact"/> at the isolated portrait stage when active.</summary>
    internal AppearanceFact[] Facts()
    {
        if (disposed || appearance is not Appearance look)
        {
            inSnapshot = false;
            return [];
        }

        inSnapshot = true;
        return [new AppearanceFact(ProductIds.PeoplePortraitId, false, 0,
            new Transform(StageOrigin, Quaternion.Identity, Vector3.One), look, true, RenderLayer.Scene)];
    }

    /// <summary>Binds the portrait <see cref="AnimationInstance"/> and applies <c>SetPortrait</c>/<c>SetGaze</c> after snapshot publication.</summary>
    internal void AfterAppearanceSnapshot(PeoplePresence? presence)
    {
        if (disposed) return;
        FlushRetired();

        if (!inSnapshot || appearance is not Appearance look || presence is null) return;
        if (instance is null)
        {
            instance = engine.Animation.CreateInstance(new AnimationInstanceRequest(look, ProductIds.PeoplePortraitId));
            presence.ApplyPortrait(instance, mood, talking ? TalkingSpeechLevel : 0f, autoBlink: true, gazeYawDegrees: 3f, gazePitchDegrees: -1f);
        }
    }

    public void Dispose()
    {
        if (disposed) return;
        RetireCurrent();
        FlushRetired();
        if (portraitCamera is not null)
        {
            engine.CameraView.SetViewportAnchor(new(portraitCamera, ""));
            portraitCamera.Dispose();
            portraitCamera = null;
        }

        composed = false;
        disposed = true;
    }

    private void EnsurePortraitCamera(float bodyHeight)
    {
        float eyeY = StageOrigin.Y + MathF.Max(1.0f, bodyHeight) - PortraitEyeDrop;
        Vector3 eye = new(StageOrigin.X, eyeY, StageOrigin.Z + PortraitDistance);
        Vector3 target = new(StageOrigin.X, eyeY, StageOrigin.Z);
        CameraQueries.TryLookAtPose(eye, target, 0f, out CameraPose pose);
        CameraDescriptor descriptor = new(
            pose,
            CameraBasisMode.Derived,
            default,
            new CameraProjection(CameraProjectionKind.Perspective, PortraitFovDegrees, 0d, PortraitNear, PortraitFar),
            FallbackViewport);

        if (portraitCamera is null)
        {
            portraitCamera = engine.CameraView.CreateCamera(descriptor);
            engine.CameraView.SetViewportAnchor(new(portraitCamera, TownPortraitView.Anchor));
        }
        else
        {
            engine.CameraView.UpdateCamera(new(portraitCamera, descriptor));
        }
    }

    private void RetireCurrent()
    {
        if (instance is not null || appearance is not null || body is not null)
        {
            FlushRetired();
            retiredInstance = instance;
            retiredAppearance = appearance;
            retiredMesh = body?.Mesh;
            instance = null;
            appearance = null;
            body = null;
        }

        inSnapshot = false;
    }

    private void FlushRetired()
    {
        retiredInstance?.Dispose();
        retiredAppearance?.Dispose();
        retiredMesh?.Dispose();
        retiredInstance = null;
        retiredAppearance = null;
        retiredMesh = null;
    }
}
