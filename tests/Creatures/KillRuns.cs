using System.Numerics;
using CraftSurvive.Game.Modules.Actors;
using CraftSurvive.Game.Modules.Combat;
using CraftSurvive.Game.Modules.Wildlife;

namespace CraftSurvive.Game.Tests;

/// <summary>
/// Run K: the player hunts a herd of the world with a blade (#12607). What they kill is paid for and saved with the blow that
/// kills it, what they only hurt heals in two days wherever it is, and both are so after the game was closed.
/// </summary>
internal static class KillRuns
{
    private const string Always = "35EB32E7DC5DA1BA";

    private const string Herd = "hipparion@-1,-1#0", Kind = "hipparion";

    internal static void Run(Grounds grounds)
    {
        using Pasture field = new(grounds, "K-hunt", healing: true);
        WildlifeKind kind = field.Kind(Kind);
        WeaponDefinition blade = WeaponCatalog.Blade;
        int Left() => field.LeftOf(Herd);
        WildlifeModule.SeenAnimal One(string name) => field.Seen.Single(one => one.Name == name);
        bool Here(string name) => field.Seen.Any(one => one.Name == name);

        // One is struck until it dies: every blow is one roll, and the last pays.
        Check.That(HerdRuns.Find(field, Herd, field.HomeOf(Herd)), "the herd is found");
        int founding = Left();
        string prey = field.Seen.First(one => one.Herd == Herd && !one.Leads).Name;
        while (Here(prey) && field.Step < 60 * 60)
        {
            int health = One(prey).Health, experience = field.Player.Progress.Experience, saves = field.Saves;
            StrikeResult blow = field.Strike(prey, blade);
            Check.Equal(1, blow.Hits + blow.Missed, "one blow finds the one animal in reach");
            if (blow.Kills == 0)
            {
                Check.Equal(blow.Hits > 0, One(prey).Health < health, "a blow that lands hurts, and one that misses doesn't");
                Check.Equal(experience, field.Player.Progress.Experience, "a blow pays nothing");
            }
            else
            {
                Check.That(!Here(prey) && Left() == founding - 1, "a kill takes one from the herd with the blow itself");
                Check.Equal(experience + kind.ExperienceAward, field.Player.Progress.Experience, "and pays what the kind is worth");
                Check.That(blow.Summary.Contains($"xp={kind.ExperienceAward} ", StringComparison.Ordinal) && blow.Summary.Contains("meat:", StringComparison.Ordinal), $"and yields meat, was {blow.Summary}");
                Check.Equal(saves + 1, field.Saves, "and is saved at once");
            }

            field.Stand(0.6);
        }

        Check.That(!Here(prey), "the blade kills it");
        int paid = field.Player.Progress.Experience;

        // The player steps into a debug room, which is no part of the land: the herd is out of reach there, and the same after.
        field.Room(true);
        Check.That(field.Seen.Count == 0 && field.Swing(blade) == StrikeResult.Nobody, "nobody of the land is about in a debug room");
        field.Room(false);
        Check.That(HerdRuns.Find(field, Herd, field.HomeOf(Herd)) && !Here(prey) && Left() == founding - 1, "the herd is found again after it, still one fewer");

        // Another is only hurt. The game is closed and opened again: nothing is forgotten, and nobody comes back.
        string hurt = field.Seen.First(one => one.Herd == Herd && !one.Leads).Name;
        int whole = One(hurt).Health;
        Check.Equal(whole, WildlifeRules.MostHealth(kind, One(hurt).Young), "an animal nobody has struck is whole");
        while (One(hurt).Health == whole) field.Strike(hurt, blade);
        int left = One(hurt).Health;
        field.Reload();
        Check.Equal(paid, field.Player.Progress.Experience, "what was paid is kept");
        Check.That(HerdRuns.Find(field, Herd, field.HomeOf(Herd)), "the herd is found after the game was closed");
        Check.That(!Here(prey) && Left() == founding - 1, "the dead stay dead");
        Check.That(One(hurt).Health >= left && One(hurt).Health < whole, $"and the hurt one is as hurt as it was: {One(hurt).Health}, was {left} of {whole}");

        // It heals as time goes by, at the same pace whether the player is by, sleeps, or is away and the herd is asleep.
        double each = whole / GameActors.DaysToHeal;
        left = One(hurt).Health;
        field.Stand(Pasture.DaySeconds / 8);
        Near(left + (each / 8), "an eighth of a day by them");
        field.Skip(0.25);
        Near(left + (each * 3 / 8), "a quarter of a day asleep beside them");
        field.Put(new Vector2(500, 100));
        field.Stand(2);
        Check.That(!Here(hurt), "the herd sleeps when the player has gone");
        field.Skip(0.25);
        Check.That(HerdRuns.Find(field, Herd, field.HomeOf(Herd)), "the herd is found again");
        Near(left + (each * 5 / 8), "and a quarter of a day away from them");
        field.Skip(2);
        if (!Here(hurt)) Check.That(HerdRuns.Find(field, Herd, field.HomeOf(Herd)), "the herd is found two days later");
        Check.Equal(whole, One(hurt).Health, "after two days it is whole");
        void Near(double expected, string when) =>
            Check.That(Math.Abs(One(hurt).Health - Math.Min(whole, expected)) <= 1.5, $"it has healed by {when}: {One(hurt).Health}, not {expected:F1} of {whole}");

        // A creature that hunts is worth its kind's experience too, and its home counts it.
        field.Put(Pasture.Field);
        field.Caves = [HerdRuns.CaveUnder(Pasture.Field)];
        field.Stand(2);
        (string home, WildlifeKind hunts) = field.HuntersHome();
        int there = field.LeftOf(home), before = field.Player.Progress.Experience;
        field.KillHunter(home);
        Check.Equal(before + hunts.ExperienceAward, field.Player.Progress.Experience, $"a {hunts.Id} pays what its kind is worth");
        Check.Equal(there - 1, field.LeftOf(home), "and its home is one fewer");
        field.Losses();
        field.Finish(Always);
    }
}
