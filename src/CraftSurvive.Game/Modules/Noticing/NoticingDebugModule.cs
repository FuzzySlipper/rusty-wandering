using Rusty.Engine.Debugging;

namespace CraftSurvive.Game.Modules.Noticing;

/// <summary>
/// Developer debug commands for shared <see cref="WanderingNoticingModule"/> (#13112, <c>docs/noticing.md</c>):
/// inspect active watchers, ask what anyone knows, ask why a watcher would or wouldn't notice a subject,
/// follow how a happening spread across witnesses, inspect active traces, and emit test sounds.
/// </summary>
public sealed class NoticingDebugModule(
    Func<string> status,
    Func<string, string> knows,
    Func<string, string, string> why,
    Func<string, string> follow,
    Func<string> traces,
    Func<string, string, string> sound) : IDebugCommandModule
{
    [DebugCommand("craft.noticing.status", Description = "Reports shared Noticing watchers, suspicion counts, traces, and witness knowledge (#13112).")]
    public string Status() => status();

    [DebugCommand("craft.noticing.knows", Description = "Lists everything a watcher or resident currently knows, latest first.")]
    public string Knows(string holder) => knows(holder);

    [DebugCommand("craft.noticing.why", Description = "Explains in one sentence why a watcher would or wouldn't notice a subject right now.")]
    public string Why(string watcher, string subject = "player") => why(watcher, subject);

    [DebugCommand("craft.noticing.follow", Description = "Traces how a happening spread across every witness who remembers it.")]
    public string Follow(string happeningId) => follow(happeningId);

    [DebugCommand("craft.noticing.traces", Description = "Lists active traces and how much remains of each after weather wear.")]
    public string Traces() => traces();

    [DebugCommand("craft.noticing.sound", Description = "Emits a test sound at the player's position with carry distance in metres and a label.")]
    public string Sound(string metres, string label) => sound(metres, label);
}
