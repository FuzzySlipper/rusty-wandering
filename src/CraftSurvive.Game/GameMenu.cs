using System.Globalization;
using System.Numerics;
using CraftSurvive.Game.Modules.Debugging;
using CraftSurvive.Game.Modules.Towns;
using CraftSurvive.Game.Modules.World;
using Rusty.Engine;
using Rusty.Engine.Debugging;

namespace CraftSurvive.Game;

/// <summary>
/// The pause menu (#9916) and startup title screen / Debug Start launcher (#11669).
/// Esc in play, or the controller's Start button, holds the game under a centred pause menu; on launch
/// the product starts in <see cref="StartupPhase.Title"/> so players and developers can enter normal play,
/// start a new world, configure options, or launch any C#-declared <see cref="DebugStartPreset"/> in one click.
/// </summary>
public sealed partial class CraftSurviveProduct
{
    /// <summary>The controller's Start button (the standard gamepad's button 9) opens and closes the menu.</summary>
    private const ControllerButton MenuButton = ControllerButton.Button9;

    /// <summary>The controller's Y (button 3) and Select/View (button 8) buttons open the Command Radial from gameplay (#11783).</summary>
    private const ControllerButton RadialButton = ControllerButton.Button3;
    private const ControllerButton RadialSelectButton = ControllerButton.Button8;

    /// <summary>The world actions that control the pause menu, title screen, and Debug Start launcher (#9916, #11669).</summary>
    private const string
        MenuPauseAction = "menu-pause",
        MenuResumeAction = "menu-resume",
        MenuPlayAction = "menu-play",
        MenuTitleAction = "menu-title",
        DebugStartAction = "debug-start",
        DebugRoomLeaveAction = "debug-room-leave",
        DebugRoomResetAction = "debug-room-reset";

    private const string QuitUnavailable = "Quitting is only available in the desktop window.";

    private readonly StartupMenu startupMenu = new();
    private DebugStartPlan? pendingDebugStart;
    private bool paused;
    private long radialOpenSequence;

    private bool OnTitle => startupMenu.OnTitle;

    /// <summary>Hold the game under the pause menu, or let it run again.</summary>
    private void SetPaused(bool hold)
    {
        if (hold && startupMenu.OnTitle) return;
        if (paused == hold) return;
        paused = hold;
        if (worldBuilt) player.ClearInput();
        town.ClearInput();
        PublishMenu();
    }

    /// <summary>Leaves the startup title screen and enters live play (#11669).</summary>
    private void EnterPlay()
    {
        bool changed = startupMenu.EnterPlay();
        if (paused)
        {
            paused = false;
            changed = true;
        }

        if (!changed) return;
        if (worldBuilt) player.ClearInput();
        town.ClearInput();
        PublishMenu();
    }

    /// <summary>Returns from play or the pause menu to the startup title screen (#11669).</summary>
    private void ReturnToTitle()
    {
        bool changed = startupMenu.ReturnToTitle();
        if (paused)
        {
            paused = false;
            changed = true;
        }

        if (!changed) return;
        if (worldBuilt) player.ClearInput();
        observerCamera.ClearInput();
        town.Back();
        town.ClearInput();
        PublishMenu();
    }

    private void PublishMenu() => ui.PublishMenu(new GameMenuUiFacts(
        Paused: paused,
        QuitAvailable: QuitAvailable,
        OnTitle: startupMenu.OnTitle,
        HasWorld: worldBuilt,
        DebugStartsJson: startupMenu.DescribePresetsJson(),
        OverlayLayersJson: debugOverlays.DescribeJson(),
        ActiveDebugRoom: worldBuilt ? player.ActiveDebugRoom?.Spec.Id ?? "" : "",
        RadialOpenSequence: radialOpenSequence));

    /// <summary>Requests the UI Command Radial when the player presses Y or Select in locked gameplay (#11783).</summary>
    private void RequestRadialOpen()
    {
        radialOpenSequence++;
        if (worldBuilt) player.ClearInput();
        PublishMenu();
    }

    private bool QuitAvailable => engine.Host.Read().ExitAvailable;

    /// <summary>Close the window and stop the host, as closing the window does; saves are kept as the game runs.</summary>
    private void Quit()
    {
        if (!QuitAvailable) throw new FormatException(QuitUnavailable);
        engine.Host.RequestExit();
    }

    /// <summary>Hold the game, let it run or read it, as Esc and Continue do (craft.menu.pause).</summary>
    private string PauseReadout(string state)
    {
        switch (state)
        {
            case "on": SetPaused(true); break;
            case "off": SetPaused(false); break;
            case "read": break;
            default: return "refused: on, off or read";
        }

        return FormattableString.Invariant($"paused={paused} title={startupMenu.OnTitle} quitAvailable={QuitAvailable}");
    }

    /// <summary>Enter the title screen, dismiss it into play, or read the startup phase (craft.menu.title, #11669).</summary>
    private string TitleReadout(string state)
    {
        switch ((state ?? "read").Trim().ToLowerInvariant())
        {
            case "on": ReturnToTitle(); break;
            case "off": EnterPlay(); break;
            case "read": break;
            default: return "refused: on, off or read";
        }

        return FormattableString.Invariant($"{startupMenu.Readout()} paused={paused} hasWorld={worldBuilt}");
    }

    /// <summary>Executes <c>debug.start.launch</c> (#11669) parsing optional text overrides and launching the resolved plan.</summary>
    private DebugCommandResult LaunchDebugStartCommand(
        string preset,
        string hour,
        string weather,
        string scale,
        string schematic,
        string overlays)
    {
        try
        {
            double? parsedHour = null;
            if (!string.IsNullOrWhiteSpace(hour))
            {
                if (!double.TryParse(hour, NumberStyles.Float, CultureInfo.InvariantCulture, out double h))
                    return DebugCommandResult.Failure(DebugCommandStatus.InvalidArguments, $"Invalid hour '{hour}'.");
                parsedHour = h;
            }

            double? parsedScale = null;
            if (!string.IsNullOrWhiteSpace(scale))
            {
                if (!double.TryParse(scale, NumberStyles.Float, CultureInfo.InvariantCulture, out double s))
                    return DebugCommandResult.Failure(DebugCommandStatus.InvalidArguments, $"Invalid scale '{scale}'.");
                parsedScale = s;
            }

            bool? parsedSchematic = null;
            if (!string.IsNullOrWhiteSpace(schematic))
            {
                string norm = schematic.Trim().ToLowerInvariant();
                if (norm is "on" or "true" or "1") parsedSchematic = true;
                else if (norm is "off" or "false" or "0") parsedSchematic = false;
                else return DebugCommandResult.Failure(DebugCommandStatus.InvalidArguments, $"Expected schematic on|off, not '{schematic}'.");
            }

            IReadOnlyList<string>? parsedOverlays = null;
            if (!string.IsNullOrWhiteSpace(overlays))
            {
                string trimmed = overlays.Trim();
                parsedOverlays = string.Equals(trimmed, "none", StringComparison.OrdinalIgnoreCase)
                    ? []
                    : trimmed.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            }

            DebugStartPlan plan = startupMenu.ResolveLaunch(preset, new DebugStartLaunchOptions(
                StartHour: parsedHour,
                WeatherPreset: string.IsNullOrWhiteSpace(weather) ? null : weather,
                TimeScale: parsedScale,
                Schematic: parsedSchematic,
                Overlays: parsedOverlays));

            string result = RequestDebugStart(plan);
            return DebugCommandResult.Success(result);
        }
        catch (FormatException invalid)
        {
            return DebugCommandResult.Failure(DebugCommandStatus.InvalidArguments, invalid.Message);
        }
    }

    /// <summary>Launches <paramref name="plan"/> immediately when a world is built, or queues it for world start (#11669).</summary>
    private string RequestDebugStart(DebugStartPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        if (!worldBuilt)
        {
            pendingDebugStart = plan;
            EnterPlay();
            worldMessage = $"Queued debug start '{plan.Preset.Label}' until world finishes preparing...";
            return worldMessage;
        }

        return ExecuteDebugStart(plan);
    }

    /// <summary>Applies a queued Debug Start once <see cref="StartWorld"/> finishes preparing the world (#11669).</summary>
    private void ApplyPendingDebugStart()
    {
        if (pendingDebugStart is not DebugStartPlan queued) return;
        pendingDebugStart = null;
        ExecuteDebugStart(queued);
    }

    /// <summary>
    /// Applies a resolved <see cref="DebugStartPlan"/> against the active world through the production
    /// <see cref="DebugStartLauncher"/> (#11669).
    /// </summary>
    private string ExecuteDebugStart(DebugStartPlan plan)
    {
        DebugStartLauncher launcher = new(
            startupMenu,
            simulationTime,
            observerCamera,
            debugOverlays,
            new DebugStartHostHooks(
                CloseTransientSurfaces: () =>
                {
                    town.Back();
                    if (mapOpen) CloseMap();
                },
                IsInSeparateSpace: () => dungeons.State != Modules.Dungeons.DungeonState.Outside || player.InSeparateSpace,
                LeaveSeparateSpace: () =>
                {
                    dungeons.ExitToOverworld("debug start");
                    if (player.InSeparateSpace)
                        player.ReturnFromSeparateSpace();
                },
                VisitLandscape: target => player.VisitLandscape(target),
                EnterDebugRoom: target => DebugRoomCatalog.Find(target) is DebugRoomSpec room && player.EnterDebugRoom(room),
                GotoTown: target =>
                {
                    TownSite? site = TownNamed(target)
                        ?? townSites.FirstOrDefault(s => s.Port)
                        ?? townSites.FirstOrDefault();
                    if (site is null) return null;
                    GotoTown(site.Key);
                    FollowTowns(0);
                    Vector3 centre = new((float)site.Frame.X, (float)TownGroundAt(site.Frame.X, site.Frame.Z), (float)site.Frame.Z);
                    return new DebugStartTownArrival(site.Key, centre, (float)site.Settlement.Ground.ReachMetres);
                },
                SetHour: hour => conditions.SetHour(hour),
                ApplyWeatherOverride: channels => weather.SetDiagnosticOverride(channels),
                SyncSavePolicy: () =>
                {
                    store.DiagnosticSavesSuppressed = simulationTime.ShouldSuppressSaves;
                    simulationDriver?.SyncSavePolicy();
                },
                SetSchematicClutterHidden: hidden => terrain.SetSchematicClutterHidden(hidden),
                ClearPlayerInput: () => player.ClearInput(),
                RestorePlayerCamera: () => player.ActivateCamera(),
                CurrentOverlayContext: CurrentOverlayContext,
                OnLaunched: label =>
                {
                    paused = false;
                    worldMessage = $"Launched {label}";
                    PublishAppearanceSnapshot();
                    PublishMenu();
                    PublishWorld();
                }));

        return launcher.Execute(plan);
    }

    /// <summary>Whether the controller's menu button was pressed this update.</summary>
    private static bool MenuButtonPressed(ProductUpdate update)
    {
        foreach (ProductInputEvent input in update.Input)
        {
            if (input.Kind == InputEventKind.ControllerButton && input.ControllerButton == MenuButton && input.Edge == InputEdge.Pressed) return true;
        }

        return false;
    }

    /// <summary>Whether the controller's Command Radial button (Y or Select) was pressed this update (#11783).</summary>
    private static bool RadialButtonPressed(ProductUpdate update)
    {
        foreach (ProductInputEvent input in update.Input)
        {
            if (input.Kind == InputEventKind.ControllerButton
                && (input.ControllerButton == RadialButton || input.ControllerButton == RadialSelectButton)
                && input.Edge == InputEdge.Pressed)
            {
                return true;
            }
        }

        return false;
    }
}
