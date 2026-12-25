using System.Diagnostics;
using System.Globalization;
using System.Numerics;

namespace CraftSurvive.Game.Tests;

/// <summary>What an update of the creatures or the herds takes, in time and in memory made. It is only shown, never checked: another program on the machine changes it.</summary>
internal sealed class Cost
{
    private const int Rounds = 5;

    private readonly List<double> milliseconds = [];
    private long bytes;

    /// <summary>Times one update.</summary>
    internal void Of(Action update)
    {
        long made = GC.GetAllocatedBytesForCurrentThread(), began = Stopwatch.GetTimestamp();
        update();
        milliseconds.Add(Stopwatch.GetElapsedTime(began).TotalMilliseconds);
        bytes += GC.GetAllocatedBytesForCurrentThread() - made;
    }

    /// <summary>Plays each crowd so many times over, and shows what each time came to.</summary>
    internal static void Show(Grounds hall, Grounds pasture)
    {
        for (int round = 1; round <= Rounds; round++)
        {
            Hunt(hall, round);
            Brawl(hall, round);
            Graze(pasture, round);
        }
    }

    /// <summary>Two packs, a gaunt and two reapers hunt the player through the hall and round the wall.</summary>
    private static void Hunt(Grounds hall, int round)
    {
        using Arena arena = new(hall, "cost");
        arena.Jump(48, 40);
        arena.Place("drift-runner", 48, 20, 4);
        arena.Place("seep-rat", 30, 20, 5);
        arena.Place("gaunt", 60, 15);
        arena.Place("reaper", 70, 25);
        arena.Place("reaper", 20, 40);
        arena.Stand(1);
        arena.Cost = new Cost();
        arena.Stand(20);
        arena.Cost.Say($"{round} twelve hunters round the player");
        arena.Cost = new Cost();
        arena.Walk(48, 57, run: true, seconds: 10);
        arena.Walk(48, 64, run: true, seconds: 5);
        arena.Walk(85, 70, run: true, seconds: 10);
        arena.Walk(48, 75, run: true, seconds: 10);
        arena.Cost.Say($"{round} twelve hunters after a player who runs");
        arena.Cost = null;
    }

    /// <summary>As many as are ever about at once fight each other near a player whom nobody sees.</summary>
    private static void Brawl(Grounds hall, int round)
    {
        using Arena arena = new(hall, "cost");
        arena.Jump(20, 66);
        arena.Unseen(60);
        arena.Place("reaper", 10, 44, 3, "hunt");
        arena.Place("stilt-pack", 18, 40, 6, "hunt");
        arena.Place("collector", 26, 42, 3, "hunt");
        arena.Place("hummock", 12, 52, 3, "hunt");
        arena.Place("draft-hound", 20, 50, 4, "hunt");
        arena.Place("seep-rat", 30, 50, 5, "hunt");
        arena.Cost = new Cost();
        arena.Stand(8);
        arena.Cost.Say($"{round} twelve against twelve");
        arena.Cost = null;
    }

    /// <summary>As many herds as are ever awake at once graze, and then the player walks in among them.</summary>
    private static void Graze(Grounds pasture, int round)
    {
        using Pasture field = new(pasture, "cost");
        field.Place("cave-goat", 60);
        field.Place("hipparion", 100);
        field.Place("mammoth", 140);
        field.Place("ground-sloth", 180);
        field.Stand(2);
        field.Cost = new Cost();
        field.Stand(120);
        field.Cost.Say($"{round} four herds grazing");
        field.Cost = new Cost();
        field.Go(() => field.Nearest() is { } near ? Pasture.Flat(near.At) : Pasture.Field + new Vector2(100, 0), 5, 60);
        field.Cost.Say($"{round} four herds and a player among them");
        field.Cost = null;
    }

    private void Say(string what)
    {
        double[] all = [.. milliseconds.Order()];
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"{what,-52} updates {all.Length,5}  mean {all.Average():F3} ms  half under {all[all.Length / 2]:F3}  19 of 20 under {all[all.Length * 19 / 20]:F3}  worst {all[^1]:F1}  {bytes / all.Length:N0} bytes"));
    }
}
