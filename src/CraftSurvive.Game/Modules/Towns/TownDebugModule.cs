using Rusty.Engine.Debugging;

namespace CraftSurvive.Game.Modules.Towns;

/// <summary>Live checks of the expedition's walked towns (#9895, #11405); talking goes through the shared interaction module.</summary>
public sealed class TownDebugModule(Func<string> read, Func<string> sites, Func<string, string> approach,
    Func<string, string> select, Func<string, string, string> choose, Func<string, string> go, Func<string, string> blocks,
    Func<long, long, string> probe, Func<string, string> door, Func<string> keepers, Func<string, string> swaps,
    Func<string, long, long, string, string> swap) : IDebugCommandModule
{
    [DebugCommand("craft.town.swaps", Description = "A town's development (#11407): each cell's block as laid and as it stands, since which day, and the blocks it may swap to; \"near\" for the nearest town.")]
    public string Swaps(string town) => swaps(town);

    [DebugCommand("craft.town.swap", Description = "Swap a town's block (#11407): cell column,row takes a block of its swap group by key or variant (\"back\" undoes it); the town is stood again, its ground unchanged.")]
    public string Swap(string town, long column, long row, string block) => swap(town, column, row, block);

    [DebugCommand("craft.town.goto", Description = "Stand at a town's arrival point looking into the town, by key (town:Name), name or slug (#11404); a far town waits for its ground (craft.player.where).")]
    public string Goto(string town) => go(town);

    [DebugCommand("craft.town.blocks", Description = "A town's grid (#11404): size, fit, largest step and each row's blocks from land to water with their levels; \"near\" for the nearest town.")]
    public string Blocks(string town) => blocks(town);

    [DebugCommand("craft.town.probe", Description = "What a point of a town is (#11404): block, cell, level, the 2 m ground tile's letter and what the terrain draws there, and the walked ground's height.")]
    public string Probe(long x, long z) => probe(x, z);

    [DebugCommand("craft.town.door", Description = "In the standing town, stand in front of a service's door (inn|provisioner) looking at its keeper (#11405); inn:12 stands 12 m out, to walk up on held keys (live.mjs walk).")]
    public string Door(string service) => door(service);

    [DebugCommand("craft.town.select", Description = "Talk to a service's keeper as the use key does, within reach and in sight (craft.town.door first); \"back\" ends the conversation.")]
    public string Select(string service) => select(service);

    [DebugCommand("craft.town.choose", Description = "In a conversation, take a choice by key as the menu does (real actions apply); then reads the conversation.")]
    public string Choose(string service, string choice) => choose(service, choice);

    [DebugCommand("craft.town.keepers", Description = "The standing town's services: keeper spot, door and the traveller's distance to each, and which is faced (#11405).")]
    public string Keepers() => keepers();

    [DebugCommand("craft.town.sites", Description = "This world's towns: key, kind, seat, pad height, facing toward the water, recipe and means (wealth/fortune/upkeep counts, #11486).")]
    public string Sites() => sites();

    [DebugCommand("craft.town.approach", Description = "Stand at a town's arrival point, by key or name.")]
    public string Approach(string town) => approach(town);

    [DebugCommand("craft.town.read", Description = "Conversation identity, town and recipe, the service talked to, the keeper faced, conditions, sounds and the standing town's resources.")]
    public string Read() => read();
}
