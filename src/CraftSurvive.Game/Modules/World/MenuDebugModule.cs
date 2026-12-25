using Rusty.Engine.Debugging;

namespace CraftSurvive.Game.Modules.World;

/// <summary>The pause menu, startup title screen, and Debug Start launcher commands (#9916, #11669).</summary>
public sealed class MenuDebugModule : IDebugCommandModule
{
    private const string DefaultPlaceholder = "-";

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

    [DebugCommand("debug.start.launch", Description = "Launches a Debug Start preset (#11669, #12661): presetId hour weather scale schematic(on|off) overlays(a,b|none); pass '-' or '' to keep a preset default (all 6 positional arguments required until Rusty.Engine.ProductGenerator supports optional parameters).")]
    public DebugCommandResult LaunchDebugStart(
        string preset,
        string hour = "",
        string weather = "",
        string scale = "",
        string schematic = "",
        string overlays = "") =>
        launchDebugStart(
            preset,
            DefaultToken(hour),
            DefaultToken(weather),
            DefaultToken(scale),
            DefaultToken(schematic),
            DefaultToken(overlays));

    private static string DefaultToken(string value) =>
        string.Equals(value, DefaultPlaceholder, StringComparison.Ordinal) ? "" : value;
}
