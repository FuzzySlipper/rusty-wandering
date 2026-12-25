using CraftSurvive.Game.Modules.Actors;
using CraftSurvive.Game.Modules.Combat;
using CraftSurvive.Game.Modules.People;
using CraftSurvive.Game.Modules.Sky;
using RustyWorlds.Actors;

namespace CraftSurvive.Game.Tests;

/// <summary>
/// The people of a town under the player's blows (#12612): who is struck, what it does to them, and how they get over it. What
/// their town does about it is tested with the towns.
/// </summary>
internal static class TownRuns
{
    private const float X = 40, Z = 80, Chest = 1.2f;

    /// <summary>Enough blows at someone with no armour that some of them land.</summary>
    private const int Blows = 6;

    private const double Hour = 1d / 24d;

    /// <summary>What they have when they get up: a quarter of thirty, rounded up.</summary>
    private const int UpAgain = 8;

    internal static (string Name, Action<Grounds> Play)[] All { get; } =
        [("M-aimed", Aimed), ("M-beside", BesideACreature), ("M-down", Down), ("M-heals", Heals), ("M-afraid", Afraid)];

    /// <summary>A blade and a gun find them only when the player aims right at them, from near enough, and nobody stands before them.</summary>
    private static void Aimed(Grounds grounds)
    {
        using Arena arena = new(grounds, "M-aimed");
        Townsperson At(string name, float x, float from)
        {
            Townsperson one = arena.Stands(Someone(name), x, Z);
            arena.Jump(x, Z - from);
            return one;
        }

        void UntilHit(float x)
        {
            for (int i = 0; i < Blows && !arena.TownHeard.Contains(true); i++) arena.StrikeAt(x, Chest, Z);
            Check.That(arena.TownHeard.Contains(true), $"one of {arena.TownHeard.Count} blows aimed at them lands");
        }

        float x = X;
        foreach ((string weapon, float from) in new[] { (WeaponCatalog.BladeId, 1.6f), (Arena.Gun, 8f) })
        {
            Townsperson one = At(weapon, x, from);
            arena.Weapon(weapon);
            for (int i = 0; i < Blows; i++) arena.StrikeAt(x + 0.6f, Chest, Z);
            for (int i = 0; i < Blows; i++) arena.StrikeAt(x, Chest + 1.2f, Z);
            Check.Equal((TownFolk.MostHealth, 0), (Health(one), arena.TownHeard.Count), $"{weapon}: a blow beside them or over their head finds nobody");
            UntilHit(x);
            Check.That(Health(one) < TownFolk.MostHealth, $"{weapon}: which hurts them: {Health(one)} left");
            arena.TownHeard.Clear();
            x += 8;
        }

        arena.Weapon(WeaponCatalog.BladeId);
        At("far", x, 6);
        for (int i = 0; i < Blows; i++) arena.StrikeAt(x, Chest, Z);
        Check.Equal(0, arena.TownHeard.Count, "a blade doesn't reach them from six metres");

        x += 8;
        Townsperson first = At("first", x, 1.6f), behind = arena.Stands(Someone("behind"), x, Z + 0.7f);
        UntilHit(x);
        Check.That(Health(first) < TownFolk.MostHealth && Health(behind) == TownFolk.MostHealth, $"of two in a row only the first is struck: {Health(first)} and {Health(behind)}");
    }

    /// <summary>Somebody who stands beside a creature or behind it is not struck with it.</summary>
    private static void BesideACreature(Grounds grounds)
    {
        const string Kind = "skitterer";
        using Arena arena = new(grounds, "M-beside");
        arena.Unseen(double.PositiveInfinity);
        arena.Jump(X, Z - 1.6f);
        arena.Place(Kind, X, Z);
        Townsperson left = arena.Stands(Someone("left"), X - 0.8f, Z), right = arena.Stands(Someone("right"), X + 0.8f, Z), behind = arena.Stands(Someone("behind"), X, Z + 0.7f);
        for (int i = 0; i < 40 && arena.Seen.Any(one => one.Health > 0); i++) arena.Strike(Kind);
        Check.That(!arena.Seen.Any(one => one.Health > 0), "the creature between them is killed");
        Check.Equal((TownFolk.MostHealth, TownFolk.MostHealth, TownFolk.MostHealth, 0), (Health(left), Health(right), Health(behind), arena.TownHeard.Count), "and nobody of those round it is touched");
    }

    /// <summary>No blow kills them, and nobody strikes someone who is down.</summary>
    private static void Down(Grounds grounds)
    {
        using Arena arena = new(grounds, "M-down");
        Townsperson one = arena.Stands(Someone("down"), X, Z);
        arena.Jump(X, Z - 1.6f);
        for (int i = 0; i < 60 && !arena.IsDown(one); i++) arena.StrikeAt(X, Chest, Z);
        Check.Equal((true, TownPersonState.Down, 0, Fate.Down), (arena.IsDown(one), one.State, Health(one), arena.Actors.Ledger.FateOf(one.Who)), "struck again and again they go down");
        Check.Equal(0, arena.Player.Progress.Experience, "which pays nothing");
        arena.TownHeard.Clear();
        for (int i = 0; i < Blows; i++) arena.StrikeAt(X, 0.2f, Z);
        Check.Equal(0, arena.TownHeard.Count, "someone who lies there can't be struck");

        HarmDone again = arena.Actors.Harm.Hurt(one.Who, Blow.Everything("test", arena.Actors.Player));
        Check.Equal((Fate.Down, false), (again.Is, again.Died), "and nothing at all kills them");
        Townsperson other = arena.Stands(Someone("other"), X, Z + 3);
        Check.That(arena.Actors.Harm.Hurt(other.Who, Blow.Everything("test")).WentDown, "whoever is hurt beyond bearing goes down");
    }

    /// <summary>They lie for three hours of the day, get up with a quarter of their health and are whole in the two days anyone takes, whether the player waits or not, also when the game is closed in between.</summary>
    private static void Heals(Grounds grounds)
    {
        using Grounds saved = new(saves: true);
        PersonRecord waited = Someone("waited"), slept = Someone("slept"), left = Someone("left"), wounded = Someone("wounded");
        const double Struck = 1.5;
        using (Arena arena = new(saved, "M-heals", day: Struck))
        {
            arena.Actors.HealingDays = GameActors.DaysToHeal;
            Townsperson one = arena.Stands(waited, X, Z);
            arena.Actors.Harm.Hurt(one.Who, Blow.Everything("test"));
            int steps = (int)(TownFolk.LiesSeconds * Arena.StepsPerSecond);
            arena.Advance(steps - 60);
            Check.Equal((0, TownPersonState.Down), (Health(one), one.State), "they lie there for nearly three hours");
            arena.Advance(120);
            Check.Equal((UpAgain, TownPersonState.Rising, Fate.Alive), (Health(one), one.State, arena.Actors.Ledger.FateOf(one.Who)), "and then get up with a quarter of their health");
            Check.That(one.KeepsToTheHouse, "with which they stay at home");
            arena.Skip(12 * Hour);
            Check.That(Health(one) is >= UpAgain + 7 and <= UpAgain + 8 && !one.KeepsToTheHouse, $"half a day later they are out again: {Health(one)}");
        }

        using (Arena arena = new(saved, "M-heals, slept", day: Struck + 1))
        {
            arena.Actors.HealingDays = GameActors.DaysToHeal;
            Townsperson one = arena.Stands(slept, X, Z), other = arena.Stands(left, X + 5, Z), third = arena.Stands(wounded, X + 10, Z);
            foreach (Townsperson hurt in new[] { one, other }) arena.Actors.Harm.Hurt(hurt.Who, Blow.Everything("test"));
            arena.Actors.Harm.Hurt(third.Who, new Blow(20, "test"));
            arena.GoesHome(other);
            arena.Skip(9 * Hour);
            Check.That(Health(one) is >= UpAgain + 3 and <= UpAgain + 4 && one.State == TownPersonState.Rising, $"nine hours at once are three of lying and six of healing: {Health(one)}");
            Townsperson again = arena.Stands(left, X + 5, Z);
            Check.Equal((Health(one), Fate.Alive), (Health(again), arena.Actors.Ledger.FateOf(again.Who)), "and the same for someone whom nobody saw");
            arena.Actors.Harm.Hurt(again.Who, Blow.Everything("test"));
        }

        using (Arena arena = new(saved, "M-heals, opened again", day: Struck + 1 + (10 * Hour)))
        {
            arena.Actors.HealingDays = GameActors.DaysToHeal;
            Townsperson one = arena.Stands(left, X, Z), other = arena.Stands(wounded, X + 5, Z);
            Check.Equal((true, 0), (arena.IsDown(one), Health(one)), "whoever was down when the game was closed is down when it is opened again an hour later");
            Check.That(Health(other) is >= 10 + 6 and <= 10 + 7, $"and whoever was hurt has healed for the ten hours since: {Health(other)}");
            arena.Skip(2 * Hour);
            Check.Equal((false, UpAgain), (arena.IsDown(one), Health(one)), "two hours later they are up");
            arena.Skip(2);
            Check.Equal((TownFolk.MostHealth, TownFolk.MostHealth), (Health(one), Health(other)), "and after two days both are whole");
        }
    }

    /// <summary>Whoever takes fright at a blow is afraid for as long when the game is closed and opened again meanwhile, also when nobody was hurt (R12612-2).</summary>
    private static void Afraid(Grounds grounds)
    {
        using Grounds saved = new(saves: true);
        PersonRecord witness = Someone("witness");
        const double Struck = 1.5;
        double until = (Struck * WorldClock.DaySeconds) + TownPeopleSim.AfraidForSeconds;
        using (Arena arena = new(saved, "M-afraid", day: Struck))
        {
            Townsperson aimedAt = arena.Stands(Someone("aimed at"), X, Z), near = arena.Stands(witness, X + 5, Z);
            // The town isn't here to say who is near.
            near.AfraidUntil = until;
            arena.Jump(X, Z - 1.6f);
            for (int i = 0; i < Blows && arena.TownHeard.Count == 0; i++) arena.StrikeAt(X, Chest, Z);
            Check.Equal(1, arena.TownHeard.Count, "a blow is heard");
        }

        using (Arena arena = new(saved, "M-afraid, opened again", day: Struck + (Hour / 2)))
        {
            Check.Equal(until, arena.Stands(witness, X, Z).AfraidUntil, "half an hour later the witness is afraid until the same time as before");
        }

        using (Arena arena = new(saved, "M-afraid, opened later", day: Struck + (2 * Hour)))
        {
            Townsperson near = arena.Stands(witness, X, Z);
            Check.Equal(null, near.StillAfraidUntil(arena.Actors.Roster.Now), "two hours later no longer");
        }
    }

    private static int Health(Townsperson one) => (int)one.Health!.Current;

    private static PersonRecord Someone(string slot) => new(new PersonId((ulong)slot.Length), PersonOriginKind.TownSlot, "test", slot, slot, "", "none", HouseholdKind.None,
        PersonGender.Female, PersonAgeBand.Adult, "labourer", "labourer", "", "", Wealth: default, Home: new PersonAnchorRef(0, 0, "hall", "", "", null, null), Work: null, TraitTags: [], 0, 0,
        new PersonLookSpec("", "", "", 0, HeightMetres: 1.7, 0, 0, 0, "", "", "", "", "", new Dictionary<string, string>(), []), 0);
}
