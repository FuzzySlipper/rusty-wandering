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
        ("ground-sloth", 25, "038C0FF312E9C0BC"),
        ("hipparion", 60, "24A7FCBA84E7AB83"),
        ("giant-deer", 50, "0B5A89BE20D5772F"),
        ("entelodont", 30, "AE659C3C28343093"),
        ("giant-beaver", 20, "FF2126AF700EC17A"),
        ("cave-goat", 30, "013345B610A9A29A"),
        ("glyptodon", 15, "B72C0862FDD2D5F7"),
        ("mammoth", 60, "B813351BA0866114"),
        ("ancylotherium", 40, "2165C1CCB49C2108"),
        ("paraceratherium", 50, "4ACD4FE3FF7A227A"),
        ("diprotodon", 30, "4686AE1DF8C7EF39"),
        ("megacerops", 35, "C2201AB10AF8FEB7"),
        ("sivatherium", 45, "9B51C6691C456519"),
    ];

    private const string AlwaysLost = "0F733145C2FDD1C4";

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
        Vector2 herd = new(-528, -265), away = new(500, 100);
        bool Awake() => field.Seen.Any(one => one.Herd == Herd);
        void Visit(int kills)
        {
            // Its range is wider than an awake herd is seen from, so it is looked for round its home.
            foreach (Vector2 off in new Vector2[] { new(0, 0), new(250, 0), new(-250, 0), new(0, 250), new(0, -250) })
            {
                field.Put(herd + off);
                field.Stand(1);
                if (Awake()) break;
            }

            field.Note(Awake() ? "the herd is found" : "no herd is found");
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

    /// <summary>A cave's animals are lost, the cave is let go and taken up again, and at last grown afresh.</summary>
    private static void Cave(Pasture field)
    {
        const string Key = "cave:1,2";
        Vector2 at = Pasture.Field;
        Vector3 Floor(float x, float z) => new(at.X + x, 0, at.Y + z);
        CaveSites cave = new(Key, [Floor(0, 0)], [Floor(30, 0), Floor(0, 30), Floor(40, 40)], [], [Floor(20, 20), Floor(50, 10), Floor(10, 50), Floor(60, 60)],
            new Dictionary<CaveHabitat, IReadOnlyList<Vector3>>());
        field.Put(at);
        field.Caves = [cave];
        field.Stand(2);
        IReadOnlyList<(string Home, string Kind, int Left)> homes = [];
        void Homes(string when)
        {
            field.Tell(wildlife => homes = wildlife.SeenCaveHomes());
            field.Note($"{when}: {(homes.Count == 0 ? "no homes" : string.Join(", ", homes.Select(home => $"{home.Home} {home.Kind} {home.Left}")))}");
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
        field.Tell(wildlife => wildlife.ForgetCave(Key));
        field.Stand(2);
        field.Caves = [cave];
        field.Stand(2);
        Homes("and grown afresh");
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
