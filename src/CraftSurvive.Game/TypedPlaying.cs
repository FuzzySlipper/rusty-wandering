using System.Globalization;
using System.Numerics;
using CraftSurvive.Game.Modules.Actions;
using CraftSurvive.Game.Modules.Debugging;
using CraftSurvive.Game.Modules.Dungeons;
using RustyWorlds.Playing;

namespace CraftSurvive.Game;

/// <summary>
/// Wires <see cref="CraftSurviveProduct"/> into <see cref="WanderingTypedGame"/> (Channel 1 player-blind
/// <see cref="ITypedGame"/> adapter for <see cref="AgentSession"/>, #13418).
/// </summary>
public sealed partial class CraftSurviveProduct
{
    private WanderingTypedGame? activeTypedGame;

    /// <summary>
    /// Creates and attaches a player-blind <see cref="WanderingTypedGame"/> bound to this product's live
    /// gameplay modules (<see cref="worldThings"/>, <see cref="packScreen"/>, <see cref="worldBarriers"/>,
    /// <see cref="noticing"/>, and <see cref="expeditionRoads"/>). Disposing the returned adapter detaches it.
    /// </summary>
    internal WanderingTypedGame CreateTypedGame(Action<List<Thing>>? extraThings = null)
    {
        activeTypedGame?.Dispose();
        WanderingTypedGameBindings bindings = new(
            Things: worldThings,
            PackScreen: packScreen,
            Barriers: worldBarriers,
            Noticing: () => noticing,
            Roads: () => expeditionRoads,
            SceneName: ResolveTypedSceneName,
            FeetLocal: () => player.LocalFeetPosition,
            EyesLocal: () => player.LocalEyePosition,
            FeetWorld: () => player.WorldFeetPosition,
            YawRadians: () => player.YawRadians,
            IsLoading: () => !worldBuilt || worlds.Preparing || awaitingWeatherReveal || expeditionRoads?.HoldsLoading == true,
            LoadingMessage: () => !worldBuilt ? "Preparing world"
                : worlds.Preparing ? "Loading region"
                : awaitingWeatherReveal ? "Updating weather"
                : expeditionRoads?.HoldsLoading == true ? "Landing on ground"
                : null,
            ResolveFocus: ResolveTypedFocus,
            IsPaused: () => paused,
            IsHardHeld: () => OnTitle || town.Open || mapOpen || awaitingWeatherReveal || simulationTime.Paused,
            ClockSeconds: () => noticing?.ClockNow ?? conditions.Time.Seconds,
            BusyPackUse: () => actions.PlayTime.BusyWith,
            TurnTowardLocal: TurnPlayerTowardLocal,
            StepPlayerLocal: StepPlayerToLocal,
            EverythingExtra: () => string.Create(
                CultureInfo.InvariantCulture,
                $"pause:{(paused ? '1' : '0')}|title:{(OnTitle ? '1' : '0')}|map:{(mapOpen ? '1' : '0')}|town:{(town.Open ? '1' : '0')}"),
            OnCloseScreen: () =>
            {
                if (string.Equals(explicitScreenFocusOwner, "pack", StringComparison.Ordinal))
                {
                    explicitScreenFocusOwner = null;
                    SyncControlFocus();
                }
            },
            ExtraThings: extraThings,
            HasLiveBody: () => expeditionRoads?.IsActive != true);

        WanderingTypedGame created = new(bindings);
        activeTypedGame = created;
        return created;
    }

    private string ResolveTypedSceneName()
    {
        if (OnTitle) return "title";
        if (player.ActiveDebugRoom is DebugRoomSession room) return room.Spec.Id;
        if (dungeons.ActiveSpace is DungeonSpace) return "dungeon";
        if (townPresence?.Site is { } site) return site.Key;
        return "overworld";
    }

    private FocusState ResolveTypedFocus()
    {
        if (!worldBuilt || worlds.Preparing || awaitingWeatherReveal || expeditionRoads?.HoldsLoading == true)
            return FocusState.Loading();
        if (OnTitle) return FocusState.OnScreen("title");
        if (town.Open) return FocusState.OnScreen(explicitScreenFocusOwner ?? "town");
        if (mapOpen) return FocusState.OnScreen(explicitScreenFocusOwner ?? "map");
        if (paused)
        {
            string? pauseOwner = ResolvePausedScreenFocusOwner();
            return pauseOwner is not null && !string.Equals(pauseOwner, "system", StringComparison.Ordinal)
                ? FocusState.OnScreen(pauseOwner)
                : FocusState.Modal("paused");
        }
        if (ResolveUnpausedScreenFocusOwner() is string screenOwner)
            return FocusState.OnScreen(screenOwner);
        if (worldThings.IsUseMenuOpen)
            return FocusState.OnScreen("use-menu");
        return FocusState.World;
    }

    private void TurnPlayerTowardLocal(Vector3 localTarget)
    {
        Vector3 delta = localTarget - player.LocalEyePosition;
        delta.Y = 0f;
        if (delta.LengthSquared() < 1e-6f) return;
        float yaw = MathF.Atan2(delta.X, -delta.Z);
        player.LookTo(yaw, 0d);
        RustyWorlds.Playing.Gaze gaze = player.LocalGaze;
        worldThings.RefreshGaze(gaze.Eyes, gaze.Forward);
    }

    private const double PlayerStandingCenterOffsetMetres = 0.95d;
    private const float SupportCastOriginHeightMetres = 0.6f;
    private const float SupportCastMaxDistanceMetres = 4.0f;

    private void StepPlayerToLocal(Vector3 localFeet, float yawRadians)
    {
        if (player.InSeparateSpace)
        {
            player.MoveWithinSeparateSpace(localFeet);
            player.LookTo(yawRadians, 0d);
            RustyWorlds.Playing.Gaze separateGaze = player.LocalGaze;
            worldThings.RefreshGaze(separateGaze.Eyes, separateGaze.Forward);
            return;
        }

        Vector3 worldFeet = frame.ToWorld(localFeet);
        double feetY = worldBarriers.CastSupportDown(localFeet + (Vector3.UnitY * SupportCastOriginHeightMetres), SupportCastMaxDistanceMetres) is float supportLocalY
            ? frame.ToWorld(localFeet with { Y = supportLocalY }).Y
            : terrain.GroundAt(worldFeet.X, worldFeet.Z);
        player.Teleport(worldFeet.X, feetY + PlayerStandingCenterOffsetMetres, worldFeet.Z);
        player.LookTo(yawRadians, 0d);
        RustyWorlds.Playing.Gaze gaze = player.LocalGaze;
        worldThings.RefreshGaze(gaze.Eyes, gaze.Forward);
    }
}
