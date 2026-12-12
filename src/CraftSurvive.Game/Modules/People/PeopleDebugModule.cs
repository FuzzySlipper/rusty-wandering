using Rusty.Engine.Debugging;

namespace CraftSurvive.Game.Modules.People;

/// <summary>Live inspection of Wandering Years' deterministic human residents, sparse ledger and analytical schedules (#11637, #11638, #11639).</summary>
public sealed class PeopleDebugModule(
    Func<string, string> census,
    Func<string, string, string> inspect,
    Func<string> ledger,
    Func<string, string, string, string> schedule) : IDebugCommandModule
{
    [DebugCommand("craft.people.census", Description = "Deterministic human resident census for a settlement (#11637): households, roles, shadings, traditions and workposts; \"near\" or empty for the nearest/standing town.")]
    public string Census(string town = "near") => census(town);

    [DebugCommand("craft.people.inspect", Description = "Inspect one resolved human resident by hex id, prefix, slot key or name in a settlement (#11637); town defaults to \"near\".")]
    public string Inspect(string person, string town = "near") => inspect(person, town);

    [DebugCommand("craft.people.ledger", Description = "Sparse human resident persistence ledger readout (#11638): entry count, store status, and diverged entries (0 entries for untouched worlds).")]
    public string Ledger() => ledger();

    [DebugCommand("craft.people.schedule", Description = "Pure analytical schedule readout for a settlement (#11639): optional town (default \"near\"), hour (0-24, default current clock) and rain channel (0-1, default current weather).")]
    public string Schedule(string town = "near", string hour = "", string rain = "") => schedule(town, hour, rain);
}
