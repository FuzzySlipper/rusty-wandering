using CraftSurvive.Game.Modules.Inventory;
using Rusty.Engine.Debugging;

namespace CraftSurvive.Game.Modules.Things;

/// <summary>Live-debug inspection and testing commands over <see cref="WorldThingsModule"/> (#13108).</summary>
public sealed class ThingsDebugModule : IDebugCommandModule
{
    private readonly Func<string> readout;
    private readonly Func<string> near;
    private readonly Func<string, string, string> useThing;
    private readonly Func<string, int, string> dropItem;

    internal ThingsDebugModule(
        Func<string> readout,
        Func<string> near,
        Func<string, string, string> useThing,
        Func<string, int, string> dropItem)
    {
        this.readout = readout ?? throw new ArgumentNullException(nameof(readout));
        this.near = near ?? throw new ArgumentNullException(nameof(near));
        this.useThing = useThing ?? throw new ArgumentNullException(nameof(useThing));
        this.dropItem = dropItem ?? throw new ArgumentNullException(nameof(dropItem));
    }

    [DebugCommand("craft.things.list", Description = "Reports active RustyWorlds Things counts (doors, shut barriers, caches, ground bags) and current prompt (#13108).")]
    public string List() => readout();

    [DebugCommand("craft.things.near", Description = "Lists reachable Things near the player with distances and states (#13108).")]
    public string Near() => near();

    [DebugCommand("craft.things.use", Description = "Uses a Thing by id and verb (pass '-' for default verb): craft.things.use <id> <verb>.")]
    public string Use(string id, string verb = "-") =>
        useThing(id, string.Equals(verb, "-", StringComparison.Ordinal) ? "" : verb);

    [DebugCommand("craft.things.drop", Description = "Drops an item from the player pack onto the ground as a loose bag: craft.things.drop <itemId> <count>.")]
    public string Drop(string itemId, int count) => dropItem(itemId, count);
}
