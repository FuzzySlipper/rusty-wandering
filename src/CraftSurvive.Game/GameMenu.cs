using System.Globalization;
using System.Numerics;
using CraftSurvive.Game.Modules.Debugging;
using CraftSurvive.Game.Modules.Towns;
using CraftSurvive.Game.Modules.World;
using Rusty.Engine;
using Rusty.Engine.Debugging;
using RustyWorlds.Moving;

namespace CraftSurvive.Game;

/// <summary>
/// The pause menu (#9916) and startup title screen / Debug Start launcher (#11669).
/// Esc in play, or the controller's Start button, holds the game under a centred pause menu; on launch
/// the product starts in <see cref="StartupPhase.Title"/> so players and developers can enter normal play,
/// start a new world, configure options, or launch any C#-declared <see cref="DebugStartPreset"/> in one click.
/// </summary>
public sealed partial class CraftSurviveProduct
{
    /// <summary>The world actions that control the pause menu, title screen, and Debug Start launcher (#9916, #11669).</summary>
    private const string
        MenuPauseAction = "menu-pause",
        MenuResumeAction = "menu-resume",
        MenuPlayAction = "menu-play",
        MenuTitleAction = "menu-title",
        MenuScreenFocusAction = "menu-screen-focus",
        MenuScreenStickAction = "menu-screen-stick",
        DebugStartAction = "debug-start",
        DebugRoomLeaveAction = "debug-room-leave",
        DebugRoomResetAction = "debug-room-reset";

    private const string QuitUnavailable = "Quitting is only available in the desktop window.";
    private const int MaximumScreenFocusOwnerLength = 32;

    private readonly StartupMenu startupMenu = new();
    private readonly ProductInputEvent[] interfaceAxisScratch = new ProductInputEvent[1];
    private DebugStartPlan? pendingDebugStart;
    private bool paused;
    private bool pauseHandledThisUpdate;
    private bool lastPublishedMenuPassing;
    private bool lastPublishedScreenStickOwned;
    private Vector2 lastPublishedScreenStick;
    private string lastPublishedScreenFocusOwner = string.Empty;
    private long radialOpenSequence;
    private long screenOpenSequence;
    private string screenOpenTarget = string.Empty;

    private bool OnTitle => startupMenu.OnTitle;

    private string? ResolveUnpausedScreenFocusOwner() =>
        explicitScreenFocusOwner ?? (packScreen.IsOpen ? "pack" : null);

    private string? ResolvePausedScreenFocusOwner() =>
        explicitScreenFocusOwner ?? (packScreen.IsOpen ? "pack" : null);

    private (ControlFocus Focus, string? Owner) ResolveControlFocus()
    {
        if (!watched) return (ControlFocus.Suspended, "unwatched");
        if (OnTitle) return (ControlFocus.Suspended, "title");
        if (town.Open) return (ControlFocus.Screen, explicitScreenFocusOwner ?? "town");
        if (mapOpen) return (ControlFocus.Screen, explicitScreenFocusOwner ?? "map");
        if (awaitingWeatherReveal) return (ControlFocus.Screen, "weather-reveal");
        if (observerCamera.Active) return (ControlFocus.ExternalView, "observer");
        if (paused)
        {
            string? pauseOwner = ResolvePausedScreenFocusOwner();
            return pauseOwner is not null
                ? (ControlFocus.Screen, pauseOwner)
                : (ControlFocus.Suspended, "pause");
        }
        if (ResolveUnpausedScreenFocusOwner() is string screenOwner)
            return (ControlFocus.Screen, screenOwner);
        if (worldThings.IsUseMenuOpen)
            return (ControlFocus.Screen, "use-menu");
        return (ControlFocus.World, null);
    }

    private void SyncControlFocus()
    {
        if (!worldBuilt) return;
        ControlFocus before = player.Focus;
        (ControlFocus focus, string? owner) = ResolveControlFocus();
        bool inMenuContext = OnTitle || paused || town.Open || mapOpen || awaitingWeatherReveal
            || explicitScreenFocusOwner is not null || packScreen.IsOpen;
        player.SetMenuContext(inMenuContext);
        player.SetControlFocus(focus, actions.Unified.Presses, owner);
        if (before == ControlFocus.Screen && focus == ControlFocus.World)
            player.ClearHoldsForFocusHandoff();
        SyncScreenStickProjection();
    }

    private bool CurrentScreenStickOwned => worldBuilt && !OnTitle;

    private Vector2 CurrentPublishedScreenStick =>
        worldBuilt && !OnTitle && player.Focus == ControlFocus.Screen
            ? player.ScreenStick
            : Vector2.Zero;

    private string CurrentPublishedScreenFocusOwner =>
        worldBuilt && !OnTitle && player.Focus == ControlFocus.Screen
            ? ResolveControlFocus().Owner ?? string.Empty
            : string.Empty;

    private void SyncScreenStickProjection()
    {
        bool owned = CurrentScreenStickOwned;
        Vector2 stick = CurrentPublishedScreenStick;
        string owner = CurrentPublishedScreenFocusOwner;
        bool stickChanged = (stick == Vector2.Zero) != (lastPublishedScreenStick == Vector2.Zero)
            || Vector2.DistanceSquared(stick, lastPublishedScreenStick) > 1e-6f;
        if (owned != lastPublishedScreenStickOwned
            || stickChanged
            || !string.Equals(owner, lastPublishedScreenFocusOwner, StringComparison.Ordinal))
        {
            PublishMenu();
        }
    }

    /// <summary>Hold the game under the pause menu, or let it run again.</summary>
    private void SetPaused(bool hold)
    {
        if (hold && startupMenu.OnTitle) return;
        if (paused == hold) return;
        paused = hold;
        if (worldBuilt)
        {
            if (hold)
            {
                if (!packScreen.IsOpen)
                    explicitScreenFocusOwner = "system";
                SyncControlFocus();
            }
            else
            {
                if (string.Equals(explicitScreenFocusOwner, "system", StringComparison.Ordinal))
                    explicitScreenFocusOwner = null;
                SyncControlFocus();
            }
        }
        town.ClearInput();
        PublishMenu();
    }

    /// <summary>
    /// Unified pause/resume decision (#12787, #12826 R12826-1): if a pack deed is actively passing time
    /// in pause, halts time passing via <see cref="RustyWorlds.Time.PlayTime.Stop"/> and stays paused;
    /// otherwise resumes play (unless <paramref name="stopOnly"/> was requested while the UI still saw a
    /// passing deed). Runs at most once per update so simultaneous UI claims and raw key/button edges
    /// never double-step from passing → stopped → resumed.
    /// </summary>
    private void StopOrResumeFromPause(bool stopOnly = false)
    {
        if (!paused || pauseHandledThisUpdate) return;
        pauseHandledThisUpdate = true;
        if (worldBuilt && actions.PlayTime.Stop())
        {
            engine.GameplayTime.SetRate(0);
            PublishMenu();
            return;
        }
        if (stopOnly)
        {
            SyncMenuPassingProjection();
            return;
        }
        SetPaused(false);
    }

    private bool CurrentMenuPassing => worldBuilt && paused && actions.PackUses.PassingInPause;

    private void SyncMenuPassingProjection()
    {
        if (CurrentMenuPassing != lastPublishedMenuPassing)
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
        if (worldBuilt)
        {
            player.SetMenuContext(false);
            player.SetControlFocus(ControlFocus.World, actions.Unified.Presses);
            player.ClearInput();
        }
        town.ClearInput();
        PublishMenu();
    }

    /// <summary>Returns from play or the pause menu to the startup title screen (#11669, #12510 R12510-1).</summary>
    private void ReturnToTitle()
    {
        bool wasPlaying = !startupMenu.OnTitle;
        bool changed = startupMenu.ReturnToTitle();
        if (paused)
        {
            paused = false;
            changed = true;
        }

        if (!changed) return;
        bool wasWaitingWeather = awaitingWeatherReveal;
        awaitingWeatherReveal = false;
        explicitScreenFocusOwner = null;
        observerCamera.ClearInput();
        town.Back();
        town.ClearInput();
        if (worldBuilt)
        {
            if (wasPlaying)
            {
                store.DiagnosticSavesSuppressed = simulationTime.ShouldSuppressSaves;
                if (!store.DiagnosticSavesSuppressed)
                    autosave?.SaveNow(ExpeditionAutosave.Title, evenSoSoon: true);
            }
            player.SetMenuContext(true);
            player.SetControlFocus(ControlFocus.Suspended, actions.Unified.Presses, "title");
            player.ClearInput();
        }
        PublishMenu();
        if (wasWaitingWeather) PublishWorld();
    }

    private void PublishMenu()
    {
        lastPublishedMenuPassing = CurrentMenuPassing;
        lastPublishedScreenStickOwned = CurrentScreenStickOwned;
        lastPublishedScreenStick = CurrentPublishedScreenStick;
        lastPublishedScreenFocusOwner = CurrentPublishedScreenFocusOwner;
        ui.PublishMenu(new GameMenuUiFacts(
            Paused: paused,
            QuitAvailable: QuitAvailable,
            OnTitle: startupMenu.OnTitle,
            HasWorld: worldBuilt,
            DebugStartsJson: startupMenu.DescribePresetsJson(),
            OverlayLayersJson: WanderingDeveloperPages.DescribeOverlaysJson(debugOverlays),
            ActiveDebugRoom: worldBuilt ? player.ActiveDebugRoom?.Spec.Id ?? "" : "",
            RadialOpenSequence: radialOpenSequence,
            ScreenOpenSequence: screenOpenSequence,
            ScreenOpenTarget: screenOpenTarget,
            PassingInPause: lastPublishedMenuPassing,
            ScreenStickOwned: lastPublishedScreenStickOwned,
            ScreenStickX: lastPublishedScreenStick.X,
            ScreenStickY: lastPublishedScreenStick.Y,
            ScreenFocusOwner: lastPublishedScreenFocusOwner));
    }

    /// <summary>Requests the UI Command Radial when the player presses Y, Select, or X in locked gameplay (#11783, #13264).</summary>
    private void RequestRadialOpen()
    {
        radialOpenSequence++;
        if (worldBuilt)
        {
            explicitScreenFocusOwner = "radial";
            SyncControlFocus();
        }
        PublishMenu();
    }

    /// <summary>Requests a Player Menu screen (pack/character/fieldcraft/journal/sled) from locked gameplay (#12646 R12646-7, #13110, #13264).</summary>
    private void RequestScreenOpen(string tab)
    {
        string owner = string.IsNullOrEmpty(tab)
            ? "screen"
            : string.Equals(tab, "sled", StringComparison.Ordinal)
                ? "pack"
                : tab;
        if (worldBuilt)
        {
            if (string.Equals(tab, "sled", StringComparison.Ordinal))
                packScreen.OpenSled();
            else if (string.Equals(tab, "pack", StringComparison.Ordinal) && !packScreen.IsOpen)
                packScreen.OpenPack();
            explicitScreenFocusOwner = owner;
            SyncControlFocus();
        }
        screenOpenSequence++;
        screenOpenTarget = tab;
        PublishMenu();
    }

    /// <summary>
    /// Updates UI-owned screen focus ownership (<c>radial</c>, <c>journal</c>, <c>character</c>, <c>fieldcraft</c>,
    /// <c>pack</c>, <c>system</c>, <c>options</c>, <c>casting-ring</c>, <c>confirm</c>, <c>select-list</c>, or empty
    /// when all UI overlays close) so <see cref="StickControl"/> keeps <see cref="ControlFocus.Screen"/> for the
    /// overlay's full lifetime and preserves two-way per-stick latches on open and close (#13264).
    /// </summary>
    private void SetUiScreenFocus(string? owner)
    {
        string? normalized = NormalizeScreenFocusOwner(owner);
        if (string.Equals(explicitScreenFocusOwner, normalized, StringComparison.Ordinal))
        {
            if (worldBuilt) SyncControlFocus();
            return;
        }
        explicitScreenFocusOwner = normalized;
        if (worldBuilt)
        {
            if (normalized is null && packScreen.IsOpen)
                packScreen.Close();
            SyncControlFocus();
        }
    }

    private static string? NormalizeScreenFocusOwner(string? owner)
    {
        if (string.IsNullOrEmpty(owner)) return null;
        if (owner.Length > MaximumScreenFocusOwnerLength
            || !owner.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '-' || c == '_'))
        {
            throw new FormatException("Screen focus owner must be a short lower-case identifier or empty.");
        }
        return owner;
    }

    /// <summary>
    /// Feeds a single interface-mode controller stick axis forwarded from <c>navigation.ts</c> through shared
    /// <see cref="StickControl"/> without clobbering other axes already held in <c>FpsInput.Physical</c>, so real
    /// desktop/browser sessions keep full dead-zone, stick-swap, and two-way independent latch parity (#13264).
    /// </summary>
    private void ApplyInterfaceScreenStickAxis(ControllerAxis axis, float value)
    {
        if (!worldBuilt || player.Focus != ControlFocus.Screen) return;
        interfaceAxisScratch[0] = InterfaceStickAxisEvent(axis, value);
        player.ConsumeNonWorldInput(interfaceAxisScratch, 0f, worldHeld: true);
        if (worldThings.IsUseMenuOpen && worldThings.PushScreenStick(player.ScreenStick))
        {
            ui.PublishThingsPrompt(worldThings.CurrentPrompt);
            ui.Publish();
        }
        SyncScreenStickProjection();
    }

    private static ProductInputEvent InterfaceStickAxisEvent(ControllerAxis axis, float value) => default(ProductInputEvent) with
    {
        Kind = InputEventKind.ControllerAxis,
        Device = InputDevice.Controller,
        Channel = InputChannel.Axis,
        ControllerAxis = axis,
        ValueKind = InputValueKind.Axis,
        Phase = InputPhase.Axis,
        Provenance = InputProvenance.Physical,
        X = Math.Clamp(float.IsFinite(value) ? value : 0f, -1f, 1f),
    };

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

    /// <summary>Executes <c>debug.start.launch</c> (#11669, #12661) parsing optional text overrides and launching the resolved plan.</summary>
    private DebugCommandResult LaunchDebugStartCommand(
        string preset,
        string hour,
        string weather,
        string scale,
        string schematic,
        string overlays)
    {
        if (!StartupMenu.TryParseLaunchOptions(hour, weather, scale, schematic, overlays, out DebugStartLaunchOptions options, out string error))
            return DebugCommandResult.Failure(DebugCommandStatus.InvalidArguments, error);
        try
        {
            DebugStartPlan plan = startupMenu.ResolveLaunch(preset, options);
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
                    explicitScreenFocusOwner = null;
                    if (packScreen.IsOpen) packScreen.Close();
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
                RestorePlayerCamera: () =>
                {
                    player.SetControlFocus(ControlFocus.World, actions.Unified.Presses);
                    player.ActivateCamera();
                },
                FocusWorldPos: CurrentFocusWorldPos,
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
}
