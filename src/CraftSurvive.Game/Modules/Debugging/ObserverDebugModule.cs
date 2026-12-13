using System.Numerics;
using Rusty.Engine.Debugging;

namespace CraftSurvive.Game.Modules.Debugging;

/// <summary>
/// Live-debug command adapter over <see cref="ObserverCamera"/> (#11667): switches between first-person,
/// overhead town view, free-fly, entity follow, and simplified schematic mode without mutating gameplay saves.
/// </summary>
public sealed class ObserverDebugModule : IDebugCommandModule
{
    private readonly ObserverCamera observer;
    private readonly Func<bool> hasWorld;
    private readonly Func<(Vector3 CentreWorld, float ReachMetres)?> activeTownBounds;
    private readonly Func<(Vector3 WorldPos, float YawRadians)> playerPose;
    private readonly Func<string, ObserverFollowTarget?> resolveFollow;
    private readonly Action restorePlayerCamera;
    private readonly Action<bool> onSchematicChanged;

    internal ObserverDebugModule(
        ObserverCamera observer,
        Func<bool> hasWorld,
        Func<(Vector3 CentreWorld, float ReachMetres)?> activeTownBounds,
        Func<(Vector3 WorldPos, float YawRadians)> playerPose,
        Func<string, ObserverFollowTarget?> resolveFollow,
        Action restorePlayerCamera,
        Action<bool> onSchematicChanged)
    {
        this.observer = observer ?? throw new ArgumentNullException(nameof(observer));
        this.hasWorld = hasWorld ?? throw new ArgumentNullException(nameof(hasWorld));
        this.activeTownBounds = activeTownBounds ?? throw new ArgumentNullException(nameof(activeTownBounds));
        this.playerPose = playerPose ?? throw new ArgumentNullException(nameof(playerPose));
        this.resolveFollow = resolveFollow ?? throw new ArgumentNullException(nameof(resolveFollow));
        this.restorePlayerCamera = restorePlayerCamera ?? throw new ArgumentNullException(nameof(restorePlayerCamera));
        this.onSchematicChanged = onSchematicChanged ?? throw new ArgumentNullException(nameof(onSchematicChanged));
    }

    [DebugCommand("debug.observe.readout", Description = "Reads the observer camera mode, schematic toggle, focus/eye coordinates, zoom distance, angles, and follow target.")]
    public DebugCommandResult Readout() => DebugCommandResult.Success(observer.Readout());

    [DebugCommand("debug.observe.mode", Description = "Switches observer camera mode: off, overhead, free, or follow.")]
    public DebugCommandResult Mode(string mode)
    {
        if (!hasWorld())
            return DebugCommandResult.Failure(DebugCommandStatus.Failed, "No world is active.");

        string norm = (mode ?? "").Trim().ToLowerInvariant();
        switch (norm)
        {
            case "off":
                observer.Deactivate(restorePlayerCamera);
                return DebugCommandResult.Success(observer.Readout());
            case "overhead":
                if (activeTownBounds() is (Vector3 centre, float reach))
                    observer.EnterOverheadTown(centre, reach);
                else
                    observer.EnterOverheadTown(playerPose().WorldPos, ObserverCamera.DefaultOverheadDistanceMetres / ObserverCamera.OverheadReachScale);
                return DebugCommandResult.Success(observer.Readout());
            case "free":
                (Vector3 pos, float yaw) = playerPose();
                observer.EnterFreeFly(pos, yaw);
                return DebugCommandResult.Success(observer.Readout());
            case "follow":
                if (observer.FollowTargetId is string id && resolveFollow(id) is ObserverFollowTarget existing)
                {
                    observer.EnterFollow(existing);
                    return DebugCommandResult.Success(observer.Readout());
                }

                return DebugCommandResult.Failure(DebugCommandStatus.InvalidArguments,
                    "No follow target selected. Run debug.observe.follow <id-or-name> first.");
            default:
                return DebugCommandResult.Failure(DebugCommandStatus.InvalidArguments,
                    $"Expected off, overhead, free or follow, not '{mode}'.");
        }
    }

    [DebugCommand("debug.observe.town", Description = "Snaps the observer camera into a bird's-eye view above the currently stood town while keeping the player anchored below.")]
    public DebugCommandResult Town()
    {
        if (!hasWorld())
            return DebugCommandResult.Failure(DebugCommandStatus.Failed, "No world is active.");

        if (activeTownBounds() is not (Vector3 centre, float reach))
            return DebugCommandResult.Failure(DebugCommandStatus.Failed, "No stood town is currently active near the player.");

        observer.EnterOverheadTown(centre, reach);
        return DebugCommandResult.Success(observer.Readout());
    }

    [DebugCommand("debug.observe.follow", Description = "Follows a live town resident (by hex ID prefix or name substring) in the observer camera.")]
    public DebugCommandResult Follow(string idOrName)
    {
        if (!hasWorld())
            return DebugCommandResult.Failure(DebugCommandStatus.Failed, "No world is active.");

        if (string.IsNullOrWhiteSpace(idOrName))
            return DebugCommandResult.Failure(DebugCommandStatus.InvalidArguments, "Provide a resident hex ID prefix or name substring to follow.");

        if (resolveFollow(idOrName.Trim()) is not ObserverFollowTarget target)
            return DebugCommandResult.Failure(DebugCommandStatus.Failed, $"No active resident matches '{idOrName}'.");

        observer.EnterFollow(target);
        return DebugCommandResult.Success(observer.Readout());
    }

    [DebugCommand("debug.observe.schematic", Description = "Toggles simplified schematic mode (on, off, or read): hides vegetation/flora and ambient clutter without altering saves or user options.")]
    public DebugCommandResult Schematic(string state)
    {
        string norm = (state ?? "").Trim().ToLowerInvariant();
        switch (norm)
        {
            case "on":
                observer.Schematic = true;
                if (hasWorld()) onSchematicChanged(true);
                return DebugCommandResult.Success(observer.Readout());
            case "off":
                observer.Schematic = false;
                if (hasWorld()) onSchematicChanged(false);
                return DebugCommandResult.Success(observer.Readout());
            case "read":
                return DebugCommandResult.Success(observer.Readout());
            default:
                return DebugCommandResult.Failure(DebugCommandStatus.InvalidArguments,
                    $"Expected on, off or read, not '{state}'.");
        }
    }
}
