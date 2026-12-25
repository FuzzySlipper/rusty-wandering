using Rusty.Engine.Debugging;

namespace CraftSurvive.Game.Modules.World;

/// <summary>The pause menu, startup title screen, and Debug Start launcher commands (#9916, #11669).</summary>
public sealed class MenuDebugModule : IDebugCommandModule
{
    private const int MaximumLaunchArguments = 6;
    private const string DefaultPlaceholder = "-";
    private const string LaunchUsage =
        "Usage: debug.start.launch <presetId> or debug.start.launch \"<presetId> [hour] [weather] [scale] [schematic:on|off] [overlays:a,b]\" ('-' keeps a preset default).";

    private readonly Func<string, string> pause;
    private readonly Func<string, string> title;
    private readonly Func<string> listDebugStarts;
    private readonly Func<string, string, string, string, string, string, DebugCommandResult> launchDebugStart;

    internal MenuDebugModule(
        Func<string, string> pause,
        Func<string, string> title,
        Func<string> listDebugStarts,
        Func<string, string, string, string, string, string, DebugCommandResult> launchDebugStart)
    {
        this.pause = pause ?? throw new ArgumentNullException(nameof(pause));
        this.title = title ?? throw new ArgumentNullException(nameof(title));
        this.listDebugStarts = listDebugStarts ?? throw new ArgumentNullException(nameof(listDebugStarts));
        this.launchDebugStart = launchDebugStart ?? throw new ArgumentNullException(nameof(launchDebugStart));
    }

    [DebugCommand("craft.menu.pause", Description = "Assisted (#9916): holds the game under the pause menu (on), lets it run again (off) or reads it (read), as Esc and Continue do.")]
    public string Pause(string state) => pause(state);

    [DebugCommand("craft.menu.title", Description = "Controls the startup title screen (#11669): enter title (on), enter play (off), or read current startup phase (read).")]
    public string Title(string state = "read") => title(state);

    [DebugCommand("debug.start.list", Description = "Lists the product-declared Debug Start presets as JSON (#11669).")]
    public DebugCommandResult ListDebugStarts() => DebugCommandResult.Success(listDebugStarts());

    [DebugCommand("debug.start.launch", Description = "Launches a Debug Start preset (#11669, #12661): presetId, or quoted \"presetId [hour] [weather] [scale] [schematic:on|off] [overlays:a,b]\" ('-' keeps a preset default).")]
    public DebugCommandResult LaunchDebugStart(string spec)
    {
        if (string.IsNullOrWhiteSpace(spec))
            return DebugCommandResult.Failure(DebugCommandStatus.InvalidArguments, LaunchUsage);
        if (!DebugCommandLine.TryTokenize(spec, out string[] parts, out string error))
            return DebugCommandResult.Failure(DebugCommandStatus.InvalidArguments, error);
        if (parts.Length == 0 || string.IsNullOrWhiteSpace(parts[0]))
            return DebugCommandResult.Failure(DebugCommandStatus.InvalidArguments, LaunchUsage);
        if (parts.Length > MaximumLaunchArguments)
            return DebugCommandResult.Failure(
                DebugCommandStatus.InvalidArguments,
                $"Expected at most {MaximumLaunchArguments} arguments (presetId and up to 5 optional overrides), got {parts.Length}. {LaunchUsage}");

        return launchDebugStart(
            parts[0],
            OptionalPart(parts, 1),
            OptionalPart(parts, 2),
            OptionalPart(parts, 3),
            OptionalPart(parts, 4),
            OptionalPart(parts, 5));
    }

    /// <summary>Direct multi-argument entry point for managed callers and tests.</summary>
    internal DebugCommandResult LaunchDebugStart(
        string preset,
        string hour,
        string weather,
        string scale,
        string schematic,
        string overlays) =>
        launchDebugStart(preset, hour, weather, scale, schematic, overlays);

    private static string OptionalPart(string[] parts, int index) =>
        index < parts.Length && !string.Equals(parts[index], DefaultPlaceholder, StringComparison.Ordinal)
            ? parts[index]
            : "";
}
