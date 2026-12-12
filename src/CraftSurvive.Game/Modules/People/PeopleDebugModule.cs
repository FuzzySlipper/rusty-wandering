using Rusty.Engine.Debugging;

namespace CraftSurvive.Game.Modules.People;

/// <summary>Live inspection of Wandering Years' deterministic human residents (#11637).</summary>
public sealed class PeopleDebugModule(Func<string, string> census, Func<string, string, string> inspect) : IDebugCommandModule
{
    [DebugCommand("craft.people.census", Description = "Deterministic human resident census for a settlement (#11637): households, roles, shadings, traditions and workposts; \"near\" or empty for the nearest/standing town.")]
    public string Census(string town = "near") => census(town);

    [DebugCommand("craft.people.inspect", Description = "Inspect one resolved human resident by hex id, prefix, slot key or name in a settlement (#11637); town defaults to \"near\".")]
    public string Inspect(string person, string town = "near") => inspect(person, town);
}
