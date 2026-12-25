using System.Numerics;
using CraftSurvive.Game.Modules.Wildlife;

namespace CraftSurvive.Game.Tests;

/// <summary>Runs B and C: how each grazing kind spends a day and answers a player, and how herds lose animals and get them back.</summary>
internal static class HerdRuns
{
    /// <summary>A herd is set down this far beyond where its kind notices the player.</summary>
    private const double BeyondNoticeMetres = 10;

    /// <summary>A player walks up at this pace, and leaves at this one.</summary>
    private const double ComeMetresPerSecond = 3, LeaveMetresPerSecond = 6;

    /// <summary>A herd's water lies this far south of its home.</summary>
    private const float WaterMetres = 40;

    /// <summary>Every grazing kind: how far it notices, and what its run always came to.</summary>
    internal static readonly (string Kind, double Notices, string Always)[] All =
    [
        ("ground-sloth", 25, "E41FE53768F43D75"),
        ("hipparion", 60, "5563303E1812AF1F"),
        ("giant-deer", 50, "6CFDAD67BD0B6D93"),
        ("entelodont", 30, "53563D8E90F7712A"),
        ("giant-beaver", 20, "487A0EAE8452F344"),
        ("cave-goat", 30, "C4CF8461959498F3"),
        ("glyptodon", 15, "26073E9F94EC18A0"),
        ("mammoth", 60, "75A7986458076DC9"),
        ("ancylotherium", 40, "75298CE5E3B4A55B"),
        ("paraceratherium", 50, "18DB844D9B21DA7D"),
        ("diprotodon", 30, "BF0DF152DB362979"),
        ("megacerops", 35, "BB7140F98FF80D2A"),
        ("sivatherium", 45, "DE3E4429CB4AF2F1"),
    ];

    private const string AlwaysLost = "9EF1D6DF2F5EF81E";

    /// <summary>Run B for one kind.</summary>
    internal static void Run(Grounds grounds, string kind, double notices, string always)
    {
        using Pasture field = new(grounds, $"B-{kind}");
        field.Place(kind, notices + BeyondNoticeMetres);
        Vector2 home = Pasture.Flat(field.Seen[0].At);
        string herd = field.Seen[0].Herd;
        field.Tell(wildlife => wildlife.LetDrink(herd, home + new Vector2(0, WaterMetres)));
        field.Note("a day goes by");
        field.Pass(Pasture.DaySeconds);
        Meet(field);
        field.Note("the player walks up to them and stays by the nearest");
        field.Go(() => field.Nearest() is { } near ? Pasture.Flat(near.At) : field.PlayerAt, ComeMetresPerSecond, 45);
        field.Note("the player leaves");
        Vector2 from = Pasture.Flat(field.Nearest()?.At ?? new Vector3(home.X, 0, home.Y));
        field.Go(() => from - new Vector2(200, 0), LeaveMetresPerSecond, 20);
        field.Stand(40);
        foreach (double share in new[] { 0.3, 0.6 })
        {
            WildlifeModule.SeenAnimal struck = Beside(field);
            field.Note($"the player strikes the nearest for {share * 100:F0} of a hundred of its health");
            field.Wound(struck, share);
            field.Stand(12);
        }

        field.Slay(Beside(field));
        field.Stand(15);
        if (field.Nearest(young: true) is { } young)
        {
            field.Slay(young);
            field.Stand(10);
        }

        field.Losses();
        field.Finish(always);
    }

    /// <summary>Run C: herds of the world, and a cave's, are hunted, recover, are saved and come back.</summary>
    internal static void Losses(Grounds grounds)
    {
        const string Herd = "hipparion@-1,-1#0";
        using Pasture field = new(grounds, "C-losses");
        Vector2 home = new(-528, -265), away = new(500, 100);
        bool Awake() => field.Seen.Any(one => one.Herd == Herd);
        void Visit(int kills)
        {
            Find(field, Herd, home);
            for (int i = 0; i < kills && Awake(); i++)
            {
                field.Slay(field.Seen.First(one => one.Herd == Herd));
                field.Stand(1);
            }

            field.Losses();
        }

        Visit(kills: 3);
        field.Put(away);
        field.Note("the player goes home, and the herd sleeps");
        field.Stand(2);
        for (int i = 0; i < 6; i++) field.Skip(1);
        Visit(kills: 0);
        field.Note("half a day into the next, two more");
        field.Skip(0.5);
        Visit(kills: 2);
        field.Reload();
        field.Losses();
        Visit(kills: 0);
        for (int i = 0; i < 12; i++) field.Skip(2.5);
        Visit(kills: 20);
        field.Note("none is left");
        field.Put(away);
        for (int i = 0; i < 4; i++) field.Skip(4);
        Visit(kills: 0);
        Cave(field);
        field.Finish(AlwaysLost);
    }

    /// <summary>The herds near are looked for twice a second and no oftener, also where there are none; and at once when the player comes to the land (#12607).</summary>
    internal static void Search(Grounds grounds)
    {
        const int Seconds = 5, LooksASecond = 2;
        // Where a run begins, no herd of the world is in reach.
        using Pasture field = new(grounds, "search");
        void Looks(int expected, double seconds, string what)
        {
            int before = field.Looks;
            field.Stand(seconds);
            Check.Equal(0, field.Seen.Count, $"no herd is near: {what}");
            Check.Equal(expected, field.Looks - before, what);
        }

        Looks(1, 0.1, "they are looked for at once when the game begins");
        Looks(Seconds * LooksASecond, Seconds, "then twice a second");
        field.Room(true);
        Looks(0, Seconds, "not from a debug room");
        int before = field.Looks;
        field.Room(false);
        Check.Equal(1 + LooksASecond, field.Looks - before, "at once when the player is back, and on from there");
        Looks(Seconds * LooksASecond, Seconds, "then twice a second again");
    }

    /// <summary>The player looks for a herd of the world round its home, since its range is wider than an awake herd is seen from.</summary>
    internal static bool Find(Pasture field, string herd, Vector2 home)
    {
        bool Awake() => field.Seen.Any(one => one.Herd == herd);
        foreach (Vector2 off in new Vector2[] { new(0, 0), new(250, 0), new(-250, 0), new(0, 250), new(0, -250) })
        {
            field.Put(home + off);
            field.Stand(1);
            if (Awake()) break;
        }

        field.Note(Awake() ? "the herd is found" : "no herd is found");
        return Awake();
    }

    /// <summary>A cave's animals are lost, the cave is let go and taken up again, and at last grown afresh.</summary>
    private static void Cave(Pasture field)
    {
        CaveSites cave = CaveUnder(Pasture.Field);
        field.Put(Pasture.Field);
        field.Caves = [cave];
        field.Stand(2);
        IReadOnlyList<(string Home, string Kind, int Left, double? Since)> homes = [];
        void Homes(string when)
        {
            field.Tell(wildlife => homes = wildlife.SeenCaveHomes());
            field.Note($"{when}: {(homes.Count == 0 ? "no homes" : string.Join(", ", homes.Select(home => $"{home.Home} {home.Kind} {home.Left}{(home.Since is double since ? $" since {Pasture.Day(since)}" : "")}")))}");
        }

        Homes("a cave is near");
        string robbed = homes.OrderByDescending(home => home.Left).ThenBy(home => home.Home, StringComparer.Ordinal).First().Home;
        field.Tell(wildlife => wildlife.LoseOne(robbed));
        field.Tell(wildlife => wildlife.LoseOne(robbed));
        Homes($"two of {robbed} are dead");
        field.Caves = [];
        field.Stand(2);
        Homes("the cave is let go");
        field.Caves = [cave];
        field.Stand(2);
        Homes("the cave is near again");
        field.Caves = [];
        field.Reload();
        field.Stand(2);
        field.Caves = [cave];
        field.Stand(2);
        Homes("and after the game was closed");
        field.Caves = [];
        field.Tell(wildlife => wildlife.ForgetCave(cave.Key));
        field.Stand(2);
        field.Caves = [cave];
        field.Stand(2);
        Homes("and grown afresh");
    }

    /// <summary>A cave with a mouth and floors enough for a home or two, as the dungeon would tell of it.</summary>
    internal static CaveSites CaveUnder(Vector2 at)
    {
        Vector3 Floor(float x, float z) => new(at.X + x, 0, at.Y + z);
        return new CaveSites("cave:1,2", [Floor(0, 0)], [Floor(30, 0), Floor(0, 30), Floor(40, 40)], [], [Floor(20, 20), Floor(50, 10), Floor(10, 50), Floor(60, 60)],
            new Dictionary<CaveHabitat, IReadOnlyList<Vector3>>());
    }

    /// <summary>The player is put where the herd is, beyond where it notices them; one gone too far for that is found where it is.</summary>
    private static void Meet(Pasture field)
    {
        field.Note("the player looks for them");
        Vector2 at = Pasture.Flat(field.Seen.Count > 0 ? field.Seen[0].At : new Vector3(Pasture.Field.X, 0, Pasture.Field.Y));
        field.Put(at - new Vector2(70, 0));
        field.Stand(5);
    }

    /// <summary>The player is put beside the nearest grown animal; ones under water are waited for from further off.</summary>
    private static WildlifeModule.SeenAnimal Beside(Pasture field)
    {
        if (field.Nearest(young: false) is null)
        {
            field.Put(Pasture.Flat(field.Seen[0].At) - new Vector2(100, 0));
            field.Stand(120, until: () => field.Nearest(young: false) is not null);
        }

        WildlifeModule.SeenAnimal near = field.Nearest(young: false)!.Value;
        field.Put(Pasture.Flat(near.At) + new Vector2(1.5f, 0));
        return near;
    }
}
