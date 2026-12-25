using System.Numerics;
using CraftSurvive.Game.Modules.Creatures;
using CraftSurvive.Game.Modules.Rpg;

namespace CraftSurvive.Game.Modules.Wildlife;

/// <summary>
/// What a run can see of the grazing animals and do to one. It is the one place in this lane that knows how the module
/// keeps them, so a change of that changes this file and no run.
/// </summary>
internal sealed partial class WildlifeModule
{
    /// <summary>One animal as it is seen: the herd it is of, where it stands, at what pace it goes, whether it leads, what it does, what its body shows.</summary>
    internal readonly record struct SeenAnimal(int Number, string Herd, Vector3 At, float Pace, bool Leads, bool Young, string Does, string Shows, int Health);

    /// <summary>One herd as it is seen: what it is at, and how alarmed.</summary>
    internal readonly record struct SeenHerd(string Herd, string Does, int Count);

    internal IReadOnlyList<SeenAnimal> SeenAnimals() => [.. awake.SelectMany(herd => herd.Members.Select(member => new SeenAnimal(member.Id, herd.Key,
        new Vector3(member.Position.X, FeetOf(member), member.Position.Y), member.Velocity.Length(), member == herd.Leader, member.Young,
        member.Under ? "Under" : member.Stage.ToString(), member.Clip.ToString(), member.Combat.Health)))];

    internal IReadOnlyList<SeenHerd> SeenHerds() => [.. awake.Select(herd => new SeenHerd(herd.Key, $"{herd.Activity} {herd.Alarm}", herd.Members.Count))];

    /// <summary>Where the dead lie.</summary>
    internal IReadOnlyList<(int Number, string Kind)> SeenFallen() => [.. fallen.Select(body => (body.Member.Id, body.Kind.Id))];

    /// <summary>How many are left of every herd that has lost any, by its name, now, and the day it counts from to get one back.</summary>
    internal IReadOnlyList<(string Herd, int Left, int Founding, double Since)> SeenLosses() =>
        [.. Ledger.Regions.SelectMany(region => region.Herds).Concat(Ledger.Placed).Concat(Ledger.CaveHomes)
            .Select(home => (home.Key, Left: LeftOf(home), home.Founding, Since: SinceOf(home)))
            .Where(home => home.Since is not null).Select(home => (home.Key, home.Left, home.Founding, home.Since!.Value))
            .OrderBy(home => home.Key, StringComparer.Ordinal)];

    private int LeftOf(HerdRecord home) => home.Alive(Day(clock()), Catalog.Kind(home.KindId).Population.RecoveryDays);

    /// <summary>The day a herd counts from to get its next animal back, those it has got back by now counted; null when it is whole.</summary>
    private double? SinceOf(HerdRecord home)
    {
        int left = LeftOf(home);
        return left == home.Founding ? null : home.RecoveringSince + ((left - (home.Founding - home.Lost)) * Catalog.Kind(home.KindId).Population.RecoveryDays);
    }

    /// <summary>A blow that leaves an animal some health: it answers as it does to any.</summary>
    internal void Wound(int number, int damage)
    {
        WildlifeMember member = awake.SelectMany(herd => herd.Members).Single(one => one.Id == number);
        member.Combat = member.Combat with { Health = member.Combat.Health - damage };
        member.Struck = true;
    }

    /// <summary>The player's blow kills an animal within reach: its herd is one fewer, and its body lies there.</summary>
    internal void Slay(int number)
    {
        WildlifeMember member = awake.SelectMany(herd => herd.Members).Single(one => one.Id == number);
        member.Combat = member.Combat with { Health = 1 };
        while (awake.Any(herd => herd.Members.Contains(member))) PlayerSwing();
    }

    /// <summary>The homes of the caves near, how many each has left, and since when it counts to get one back.</summary>
    internal IReadOnlyList<(string Home, string Kind, int Left, double? Since)> SeenCaveHomes() => [.. CaveHomes.Select(home => (home.Key, home.KindId, LeftOf(home), SinceOf(home)))];

    /// <summary>One of a cave home's animals is dead, as when the creatures tell of it.</summary>
    internal void LoseOne(string home)
    {
        double day = Day(clock());
        HerdRecord record = CaveHomes.Single(one => one.Key == home);
        record.Kill(day, Catalog.Kind(record.KindId).Population.RecoveryDays);
        slot.Save(Ledger.Losses(day));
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
        foreach (HerdRecord home in Ledger.HomesWithin(Here.X, Here.Y, metres)) waters[home.Key] = null;
    }

    /// <summary>A herd drinks here.</summary>
    internal void LetDrink(string herd, Vector2 water) => waters[herd] = water;
}
