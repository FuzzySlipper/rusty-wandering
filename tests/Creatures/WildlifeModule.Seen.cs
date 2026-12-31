using System.Numerics;
using CraftSurvive.Game.Modules.Combat;
using CraftSurvive.Game.Modules.Sky;
using RustyWorlds.Actors;

namespace CraftSurvive.Game.Modules.Wildlife;

/// <summary>
/// What a run can see of the grazing animals and do to one. It is the one place in this lane that knows how the module
/// keeps them, so a change of that changes this file and no run.
/// </summary>
internal sealed partial class WildlifeModule
{
    /// <summary>One animal as it is seen: the herd it is of, where it stands, at what pace it goes, whether it leads, what it does, what its body shows.</summary>
    internal readonly record struct SeenAnimal(string Name, string Herd, Vector3 At, float Pace, bool Leads, bool Young, string Does, string Shows, int Health);

    /// <summary>One herd as it is seen: what it is at, and how alarmed.</summary>
    internal readonly record struct SeenHerd(string Herd, string Does, int Count);

    internal IReadOnlyList<SeenAnimal> SeenAnimals() => [.. awake.SelectMany(herd => herd.Members.Select(member => new SeenAnimal(member.Name, herd.Key,
        new Vector3(member.Position.X, FeetOf(member), member.Position.Y), member.Velocity.Length(), member == herd.Leader, member.Young,
        member.Under ? "Under" : member.Stage.ToString(), member.Clip.ToString(), (int)bodies[member].Health!.Current)))];

    internal IReadOnlyList<SeenHerd> SeenHerds() => [.. awake.Select(herd => new SeenHerd(herd.Key, $"{herd.Activity} {herd.Alarm}", herd.Members.Count))];

    /// <summary>Current facing yaw in radians of a named awake herd animal (#13266 R13266-2).</summary>
    internal float SeenYaw(string name) =>
        awake.SelectMany(herd => herd.Members).Single(member => member.Name == name).Yaw;

    /// <summary>Sets an awake herd animal's facing yaw so barrier tests can verify it does not turn toward a blocked predator (#13266 R13266-2).</summary>
    internal void SetYaw(string name, float yaw) =>
        awake.SelectMany(herd => herd.Members).Single(member => member.Name == name).Yaw = yaw;

    /// <summary>Where the dead lie.</summary>
    internal IReadOnlyList<(string Name, string Kind)> SeenFallen() => [.. fallen.Select(body => (body.Member.Name, body.Kind.Id))];

    /// <summary>How many are left of every herd that has lost any, by its name, now, and the day it counts from to get one back.</summary>
    internal IReadOnlyList<(string Herd, int Left, int Founding, double Since)> SeenLosses() =>
        [.. Homes.Regions.SelectMany(region => region.Herds).Concat(Homes.Placed).Concat(Homes.CaveHomes)
            .Select(home => (home.Key, Left: Animals.Alive(home), home.Founding, Since: SinceOf(home)))
            .Where(home => home.Since is not null).Select(home => (home.Key, home.Left, home.Founding, home.Since!.Value))
            .OrderBy(home => home.Key, StringComparer.Ordinal)];

    /// <summary>The day a herd counts from to get its next animal back; null when it is whole.</summary>
    private double? SinceOf(HerdRecord home) => Animals.HerdOf(home).Since / WorldClock.DaySeconds;

    /// <summary>A blow that leaves an animal some health: it answers as it does to any.</summary>
    internal void Wound(string name, int damage)
    {
        WildlifeMember member = awake.SelectMany(herd => herd.Members).Single(one => one.Name == name);
        actors.Harm.Hurt(bodies[member].Who, new Blow(damage, "test", actors.Player));
        member.Struck = true;
    }

    /// <summary>The player's blow kills an animal: its herd is one fewer, and its body lies there.</summary>
    internal void Slay(string name)
    {
        (WildlifeHerd herd, WildlifeMember member) = awake.SelectMany(herd => herd.Members.Select(member => (herd, member))).Single(one => one.member.Name == name);
        SetHealth(member, 1);
        Take(herd, member, new PlayerBlow(Rpg.CombatRules.MaximumRoll, player.Sheet.Unarmed, WeaponCatalog.Fists, Vector3.UnitX));
    }

    internal WildlifeKind SeenKind(string id) => Catalog.Kind(id);

    /// <summary>Every kind there is.</summary>
    internal WildlifeCatalog SeenCatalog => Catalog;

    /// <summary>Where a herd of the world's lives, and how many it has left.</summary>
    internal (Vector2 Home, int Left) SeenHome(string herd)
    {
        HerdRecord home = AnyHome(herd);
        return (home.Home, Animals.Alive(home));
    }

    internal (string Home, WildlifeKind Kind) SeenHuntersHome() => CaveHomes.Select(home => (home.Key, Kind: Catalog.Kind(home.KindId)))
        .Where(home => home.Kind.Pressed == PressedResponse.Hunt).OrderBy(home => home.Key, StringComparer.Ordinal).First();

    /// <summary>The player has killed one of a hunter's home, wherever it is: what it paid, in words.</summary>
    internal string KillHunter(string home)
    {
        HerdRecord record = AnyHome(home);
        actors.Harm.Hurt(Animals.Know(record, Animals.Numbers(record)[0]), Blow.Everything(WeaponCatalog.BladeId, actors.Player));
        return actors.LastPay;
    }

    internal void Forget(HerdRecord home) => Animals.Forget(home);

    private HerdRecord AnyHome(string key) => Homes.Regions.SelectMany(region => region.Herds).Concat(CaveHomes).Single(home => home.Key == key);

    /// <summary>The homes of the caves near, how many each has left, and since when it counts to get one back.</summary>
    internal IReadOnlyList<(string Home, string Kind, int Left, double? Since)> SeenCaveHomes() => [.. CaveHomes.Select(home => (home.Key, home.KindId, Animals.Alive(home), SinceOf(home)))];

    /// <summary>One of a cave home's animals is dead, as when the creatures tell of it.</summary>
    internal void LoseOne(string home)
    {
        HerdRecord record = CaveHomes.Single(one => one.Key == home);
        if (Animals.Numbers(record) is [int first, ..]) actors.Harm.Hurt(Animals.Know(record, first), Blow.Everything("test"));
    }

    /// <summary>
    /// Every animal follows the drawn ground, as those further from the player do: the ground a body stands on is loaded
    /// round home alone here, and by workers that take as long as they need. Called before the start.
    /// </summary>
    internal void FollowDrawnGround()
    {
        WildlifeCatalog whole = WildlifeKinds.Parse(content.ReadText(WildlifeKinds.ContentPath));
        catalog = whole with { Waking = whole.Waking with { BodyMetres = 0 } };
    }

    /// <summary>
    /// No herd round here looks for water: the search reads the rivers far round, which takes long in a world made just now.
    /// </summary>
    internal void KnowWaters(double metres)
    {
        foreach (HerdRecord home in Homes.HomesWithin(Here.X, Here.Y, metres)) waters[home.Key] = null;
    }

    /// <summary>A herd drinks here.</summary>
    internal void LetDrink(string herd, Vector2 water) => waters[herd] = water;
}
