using Rusty.Engine.Debugging;

namespace CraftSurvive.Game.Modules.Dungeons;

/// <summary>Live-debug inspection and control commands for the mist-sump guideline (#10173).</summary>
public sealed class GuidelineDebugModule : IDebugCommandModule
{
    private readonly Func<string> status;
    private readonly Func<string> toggle;
    private readonly Func<string> lay;
    private readonly Func<string> secure;
    private readonly Func<string> clear;
    private readonly Func<string> tug;
    private readonly Func<string> sever;

    internal GuidelineDebugModule(
        Func<string> status,
        Func<string> toggle,
        Func<string> lay,
        Func<string> secure,
        Func<string> clear,
        Func<string> tug,
        Func<string> sever)
    {
        this.status = status ?? throw new ArgumentNullException(nameof(status));
        this.toggle = toggle ?? throw new ArgumentNullException(nameof(toggle));
        this.lay = lay ?? throw new ArgumentNullException(nameof(lay));
        this.secure = secure ?? throw new ArgumentNullException(nameof(secure));
        this.clear = clear ?? throw new ArgumentNullException(nameof(clear));
        this.tug = tug ?? throw new ArgumentNullException(nameof(tug));
        this.sever = sever ?? throw new ArgumentNullException(nameof(sever));
    }

    [DebugCommand("craft.line.status", Description = "Reads the active guideline's state, length, mist exposure, integrity, active fade-ribbon attackers, and rope deflection (#10173).")]
    public string Status() => status();

    [DebugCommand("craft.line.toggle", Description = "Performs the player's L guideline action: anchor, pin piton, secure on far dry bank, or reel in (#10173).")]
    public string Toggle() => toggle();

    [DebugCommand("craft.line.lay", Description = "Anchors and begins laying a fresh guideline at the player's current feet (#10173).")]
    public string Lay() => lay();

    [DebugCommand("craft.line.secure", Description = "Ties off and secures the active guideline at the player's current spot (#10173).")]
    public string Secure() => secure();

    [DebugCommand("craft.line.clear", Description = "Clears and reels in the current guideline (#10173).")]
    public string Clear() => clear();

    [DebugCommand("craft.line.tug", Description = "Pulses a test lateral tug wave down the active guideline to inspect Verlet rope physics and visual wave propagation (#10173).")]
    public string Tug() => tug();

    [DebugCommand("craft.line.sever", Description = "Severs the active guideline at its midpoint to inspect broken-tail drop physics and lost-bearings cues (#10173).")]
    public string Sever() => sever();
}
