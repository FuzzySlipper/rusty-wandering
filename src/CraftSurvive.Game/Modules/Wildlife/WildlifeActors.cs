using CraftSurvive.Game.Modules.Actors;
using CraftSurvive.Game.Modules.Sky;
using Rusty.Engine.Entities;
using RustyWorlds.Actors;
using RustyWorlds.Walking;

namespace CraftSurvive.Game.Modules.Wildlife;

/// <summary>
/// The animals among the actors (#12607). A herd's animals have numbers that nobody else ever gets, and an animal's body,
/// coat, worth and health follow from its number, so it is the same animal each time it is met. The herd counts who is left
/// wherever they died, and gets one back for every so many days its kind takes.
/// </summary>
internal sealed class WildlifeActors
{
    private readonly GameActors actors;
    private readonly WildlifeCatalog catalog;
    private readonly ulong seed;
    private readonly HashSet<string> passing = [];

    internal WildlifeActors(GameActors actors, WildlifeCatalog catalog, ulong seed)
    {
        this.actors = actors ?? throw new ArgumentNullException(nameof(actors));
        this.catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        this.seed = seed;
    }

    /// <summary>Whether a herd was only set down for now, by an ambush, a brood or a test, and is no part of the world.</summary>
    internal bool Passes(string herd) => passing.Contains(herd);

    /// <summary>How many of a herd are left.</summary>
    internal int Alive(HerdRecord home) => HerdOf(home).Count;

    /// <summary>The numbers of a herd's living, in the order they came to it.</summary>
    internal int[] Numbers(HerdRecord home) => [.. HerdOf(home).Members.Select(one => (int)one.Seed)];

    /// <summary>One animal of a herd, by its number.</summary>
    internal ActorId Know(HerdRecord home, int number)
    {
        HerdOf(home);
        return actors.Ledger.Know(OriginOf(home, number));
    }

    internal static ActorOrigin OriginOf(HerdRecord home, int number) => ActorOrigin.Born(home.Key, (ulong)number);

    /// <summary>A herd as it is today, with every animal it has got back since it was last asked for.</summary>
    internal Herd HerdOf(HerdRecord home)
    {
        if (home.Passing) passing.Add(home.Key);
        Herd herd = actors.Ledger.KnowHerd(home.Key, home.Founding);
        double takes = catalog.Kind(home.KindId).Population.RecoveryDays * WorldClock.DaySeconds;
        while (herd.Since is double since && actors.Roster.Now - since >= takes)
        {
            herd.Bear(since + takes);
            actors.Changed();
        }

        return herd;
    }

    /// <summary>Test aid (#10924): a herd is as if nobody had ever met it, as its cave is made anew.</summary>
    internal void Forget(HerdRecord home)
    {
        actors.Roster.ForgetHerd(home.Key, "its cave is made anew");
        actors.Changed();
    }

    /// <summary>Gives an animal what makes it one: itself, its body, how it takes a blow and what it is worth, and its health.</summary>
    internal void Make(Actor actor, ActorOrigin origin, ActorChanges? kept)
    {
        WildlifeKind kind = catalog.Kind(origin.Name[..origin.Name.IndexOf('@')]);
        WildlifeMember animal = WildlifeRules.Animal(kind, catalog.Variety, seed, origin.Name, (int)origin.Seed);
        WildlifeYoung? young = animal.Young ? kind.Young : null;
        WildlifeCapsule capsule = catalog.SizeClasses[young?.SizeClass ?? kind.Body.SizeClass];
        actor.Add(animal);
        actor.Add(new Body(new BodySize(capsule.Radius, capsule.Height)));
        actor.Add(new Prey(kind.Defence, young is null ? kind.ExperienceAward : Math.Max(1, (int)(kind.ExperienceAward * young.YieldShare)), young?.Loot ?? kind.Loot));
        if (WildlifeSides.Of(catalog, kind) is string side) actor.Add(new Side(side));
        actor.Add(GameActors.Numbers(WildlifeRules.MostHealth(kind, animal.Young), kept?.Health));
        if (kept?.Mind is MindSave savedMind) actor.Add(savedMind);
        if (kind.Hunt?.GrowsBackSeconds is not double growsBack) return;
        Reserve reserve = new(growsBack, kept?.Used);
        actor.Add(reserve);
        // A bearer whose pods split not long ago is met with them still split (#10961).
        if (kind.Hunt.Brood is WildlifeBrood brood && reserve.Used > 0) animal.WornLook = brood.SplitLook;
    }
}
