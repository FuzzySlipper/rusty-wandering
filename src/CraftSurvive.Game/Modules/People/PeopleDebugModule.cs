using Rusty.Engine.Debugging;

namespace CraftSurvive.Game.Modules.People;

/// <summary>Live inspection of Wandering Years' deterministic human residents, analytical schedules, active-town walking, runtime parahuman presence, and world notables (#11637-#11642).</summary>
public sealed class PeopleDebugModule(
    Func<string, string> census,
    Func<string, string, string> inspect,
    Func<string, string, string, string> schedule,
    Func<string, string> live,
    Func<string> presence,
    Func<string> notables,
    Func<string, int, string> hurt,
    Func<string, string, string> fit,
    Func<string>? days = null,
    Func<string, string, string>? anim = null) : IDebugCommandModule
{
    [DebugCommand("craft.people.anim", Description = "Test civilian MotionBank, MotionSequence, HeldProp, CombatTiming, and HumanoidRagdoll states (#13421, #13441): craft.people.anim status | clear [who] | <walking|carrying|working|sheltering|conversing|greeting|idle|flinch|stagger|fall|combat|ragdoll|ragdoll-active|clip-or-layer> [who|all].")]
    public string Anim(string action = "status", string target = "all") =>
        anim is not null ? anim(action, target) : "Civilian animation test unavailable.";

    [DebugCommand("craft.people.fit", Description = "Try a notable ID, face/outfit/dye[/kit] or face+hair+beard/outfit/dye[/kit+hat]. Use bare for no accessories or seed in any slot. Append @blue~m-stout:175 to select eyes, build and height. Locals are fitted automatically. Use winter town or winter <child> to try winter clothes. Use status, off or seed town. During a conversation use portrait <resident> or portrait off.")]
    public string Fit(string recipe = "status", string target = "inn") => fit(recipe, target);

    [DebugCommand("craft.people.census", Description = "Deterministic human resident census for a settlement (#11637): households, roles, shadings, traditions and workposts; \"near\" or empty for the nearest/standing town.")]
    public string Census(string town = "near") => census(town);

    [DebugCommand("craft.people.inspect", Description = "Inspect one resolved human resident by hex id, prefix, slot key or name in a settlement (#11637, #13114); includes Reasons.Explain; town defaults to \"near\".")]
    public string Inspect(string person, string town = "near") => inspect(person, town);

    [DebugCommand("craft.people.days", Description = "Shared RustyWorlds.Days summary for the active town (#13114): governing Reasons counts, inn seat usage, and active SetOut errands.")]
    public string Days() => days is not null ? days() : "People's Days unavailable.";

    [DebugCommand("craft.people.schedule", Description = "Pure analytical schedule readout for a settlement (#11639): optional town (default \"near\"), hour (0-24, default current clock) and rain channel (0-1, default current weather).")]
    public string Schedule(string town = "near", string hour = "", string rain = "") => schedule(town, hour, rain);

    [DebugCommand("craft.people.live", Description = "Active-town live simulation readout (#11640): walking/anchored/indoors counts, Engine navigation stats, and any stuck recoveries; optional filter: outdoors (default), walking, anchored, indoors, all, nav.")]
    public string Live(string filter = "") => live(filter);

    [DebugCommand("craft.people.presence", Description = "Runtime rusty-parahuman presentation readout (#11641): open bundle/overlay status, ready/preparing/animating body counts.")]
    public string Presence() => presence();

    [DebugCommand("craft.people.notables", Description = "World-scope notable figures and wandering fellow explorers (#11642): current day whereabouts, roles, shadings, and circuits.")]
    public string Notables() => notables();

    [DebugCommand("craft.people.hurt", Description = "Test aid (#12612): someone of the active town, by hex id, slot key or name, loses so many points of health as if the player had struck them: craft.people.hurt <who> <points>.")]
    public string Hurt(string who, int points) => hurt(who, points);
}
