using System.Numerics;
using CraftSurvive.Game.Modules.Debugging;
using CraftSurvive.Game.Modules.Player;

namespace CraftSurvive.Game;

/// <summary>
/// Test-only observation probes on <see cref="CraftSurviveProduct"/> compiled solely into
/// <c>tests/Actions</c> so baseline recordings can inspect real product routing (observer-camera
/// handoff #11667, Command Radial button handling #11783) without altering production sources.
/// </summary>
public sealed partial class CraftSurviveProduct
{
    internal PlayerController ProbePlayer => player;

    internal ObserverCamera ProbeObserverCamera => observerCamera;

    internal bool ProbePaused => paused;

    internal bool ProbeOnTitle => OnTitle;

    internal long ProbeRadialOpenSequence => radialOpenSequence;

    internal void ProbeEnterPlay() => EnterPlay();

    internal void ProbeEnterObserverOverhead(Vector3 focusWorld, float altitudeMetres) =>
        observerCamera.EnterOverheadTown(focusWorld, altitudeMetres);

    internal void ProbeExitObserver() => observerCamera.Reset(() => player.ActivateCamera());
}
