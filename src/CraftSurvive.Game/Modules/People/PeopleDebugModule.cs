using Rusty.Engine.Debugging;

namespace CraftSurvive.Game.Modules.People;

/// <summary>Live inspection of Wandering Years' deterministic human residents and sparse ledger (#11637, #11638).</summary>
public sealed class PeopleDebugModule(Func<string, string> census, Func<string, string, string> inspect, Func<string> ledger) : IDebugCommandModule
{
    [DebugCommand("craft.people.census", Description = "Deterministic human resident census for a settlement (#11637): households, roles, shadings, traditions and workposts; \"near\" or empty for the nearest/standing town.")]
    public string Census(string town = "near") => census(town);

    [DebugCommand("craft.people.inspect", Description = "Inspect one resolved human resident by hex id, prefix, slot key or name in a settlement (#11637); town defaults to \"near\".")]
    public string Inspect(string person, string town = "near") => inspect(person, town);

    [DebugCommand("craft.people.ledger", Description = "Sparse human resident persistence ledger readout (#11638): entry count, store status, and diverged entries (0 entries for untouched worlds).")]
    public string Ledger() => ledger();
}
