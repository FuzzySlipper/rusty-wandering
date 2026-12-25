using System.Numerics;
using CraftSurvive.Game.Modules.Creatures;
using CraftSurvive.Game.Modules.Feedback;
using CraftSurvive.Game.Modules.Player;
using CraftSurvive.Game.Modules.Sky;
using CraftSurvive.Game.Modules.Wildlife;
using CraftSurvive.Game.Modules.World;

namespace CraftSurvive.Game.Tests;

/// <summary>
/// One run in the open: the game's own wildlife, and a player who is put where the run says, a tenth of a second at a time.
/// It writes down what can be seen of the herds: every change when it happens, and everyone's place now and then.
/// </summary>
internal sealed class Pasture : IDisposable
{
    /// <summary>A world with a gentle slope at home and herds in the regions round it, and as small as holds them.</summary>
    internal const ulong Seed = 3;

    internal const int WorldMetres = 2048;

    internal const double DaySeconds = WorldClock.DaySeconds;

    private const uint StepsPerSecond = 60;

    /// <summary>An update admits this many steps while the player is about, and while only a day goes by.</summary>
    private const uint StepsPerUpdate = 6, StepsPerUpdateAlone = 12;

    /// <summary>Everyone's place is written this often while the player is about, and while only a day goes by.</summary>
    private const double PlaceEverySeconds = 1, PlaceEverySecondsAlone = 30;

    /// <summary>Where the runs play: far enough from home that none of the ground loaded round it is in reach.</summary>
    internal static readonly Vector2 Field = new(-450, 0);

    /// <summary>The runs begin on the morning of the first day.</summary>
    private const double FirstMorning = 1.25;

    private readonly Grounds grounds;
    private readonly Recording recording;
    private readonly Dictionary<string, string> shown = [];
    private readonly Dictionary<int, string> names = [];
    private readonly Dictionary<string, int> named = [];
    private double day = FirstMorning;

    internal Pasture(Grounds grounds, string run)
    {
        this.grounds = grounds;
        recording = new Recording(run, seed: 12606);
        (Player, Wildlife) = Begin();
    }

    internal PlayerController Player { get; private set; }

    internal WildlifeModule Wildlife { get; private set; }

    /// <summary>The caves near the player, as the dungeon would tell of them.</summary>
    internal IReadOnlyList<CaveSites> Caves { get; set; } = [];

    internal long Step { get; private set; }

    /// <summary>Times what the herds take, while there is one.</summary>
    internal Cost? Cost { get; set; }

    internal Vector2 PlayerAt => new(Player.WorldFeetPosition.X, Player.WorldFeetPosition.Z);

    internal IReadOnlyList<WildlifeModule.SeenAnimal> Seen => Wildlife.SeenAnimals();

    /// <summary>Everyone who can be reached: a beaver under water can't.</summary>
    internal WildlifeModule.SeenAnimal? Nearest(bool? young = null) => Seen.Where(one => one.Does != "Under" && (young is null || one.Young == young))
        .OrderBy(one => Vector2.Distance(Flat(one.At), PlayerAt)).Cast<WildlifeModule.SeenAnimal?>().FirstOrDefault();

    internal static Vector2 Flat(Vector3 at) => new(at.X, at.Z);

    /// <summary>Sets a herd of a kind down some way east of the player, as many as its kind goes about in.</summary>
    internal void Place(string kind, double east)
    {
        grounds.Call(_ => Wildlife.Spawn(kind, east, 0));
        Check.That(Seen.Count > 0, $"{kind}: a herd is set down");
        Observe(places: true);
    }

    /// <summary>The player is somewhere else at once, on the ground there.</summary>
    internal void Put(Vector2 place) => grounds.Call(_ => Player.Put(place.X, grounds.Terrain.GroundAt(place.X, place.Y), place.Y));

    /// <summary>The player goes toward or away from a point that may move, for a while or until something is so.</summary>
    internal void Go(Func<Vector2> to, double metresPerSecond, double seconds, Func<bool>? until = null)
    {
        double each = (double)StepsPerUpdate / StepsPerSecond;
        for (double gone = 0; gone < seconds && until?.Invoke() != true; gone += each)
        {
            Vector2 way = to() - PlayerAt;
            float metres = (float)(metresPerSecond * each);
            if (way.Length() > metres) Put(PlayerAt + (Vector2.Normalize(way) * metres));
            Update(StepsPerUpdate, PlaceEverySeconds);
        }
    }

    internal void Stand(double seconds, Func<bool>? until = null) => Go(() => PlayerAt, 0, seconds, until);

    /// <summary>Time goes by with the player far from everyone.</summary>
    internal void Pass(double seconds)
    {
        for (double gone = 0; gone < seconds; gone += (double)StepsPerUpdateAlone / StepsPerSecond) Update(StepsPerUpdateAlone, PlaceEverySecondsAlone);
    }

    /// <summary>The world's clock goes on by days at once, as when the player sleeps or travels, and the herds are looked at again.</summary>
    internal void Skip(double days)
    {
        day += days;
        Note($"{days:0.##} days later");
        Stand(1);
        Losses();
    }

    /// <summary>A blow that takes this share of an animal's health.</summary>
    internal void Wound(WildlifeModule.SeenAnimal one, double share) => grounds.Call(_ => Wildlife.Wound(one.Number, (int)(one.Health * share)));

    internal void Slay(WildlifeModule.SeenAnimal one)
    {
        Put(Flat(one.At) + new Vector2(1, 0));
        Note($"the player kills {names[one.Number]}");
        grounds.Call(_ => Wildlife.Slay(one.Number));
        Observe(places: false);
    }

    /// <summary>Something is done to the wildlife from outside the run.</summary>
    internal void Tell(Action<WildlifeModule> tell) => grounds.Call(_ => tell(Wildlife));

    /// <summary>The game is closed and opened again on what it saved.</summary>
    internal void Reload()
    {
        End();
        (Player, Wildlife) = Begin();
        Note("the game is closed and opened again");
    }

    internal void Note(string what) => recording.Line(Step, "run", null, what);

    /// <summary>Writes down every herd that is short of animals now.</summary>
    internal void Losses()
    {
        IReadOnlyList<(string Herd, int Left, int Founding)> losses = grounds.Call(_ => Wildlife.SeenLosses());
        Note(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"day {day:F2}: ") + (losses.Count == 0 ? "no herd is short" : string.Join(", ", losses.Select(herd => $"{herd.Herd} {herd.Left} of {herd.Founding}"))));
    }

    internal void Finish(string always) => recording.End(always);

    public void Dispose() => End();

    private (PlayerController Player, WildlifeModule Wildlife) Begin() => grounds.Call(engine =>
    {
        Cues cues = new();
        PlayerController player = new(engine, grounds.Terrain, grounds.Frame, grounds.Store, grounds.Ui, cues);
        player.Start();
        WalkingCreatureSpace walking = new(grounds.Terrain, grounds.Frame, () => !player.InSeparateSpace);
        WildlifeModule wildlife = new(engine, grounds.Content, grounds.Store, grounds.Terrain.SaveIdentity, grounds.Terrain, player, grounds.Frame, walking,
            () => new WorldTime((long)Math.Floor(day), day - Math.Floor(day)), cues) { CavesNear = () => Caves };
        wildlife.FollowDrawnGround();
        wildlife.Start();
        player.Put(Field.X, grounds.Terrain.GroundAt(Field.X, Field.Y), Field.Y);
        wildlife.KnowWaters(WorldMetres);
        return (player, wildlife);
    });

    private void End() => grounds.Call(_ =>
    {
        Wildlife.Dispose();
        Player.Dispose();
    });

    private void Update(uint steps, double placeEverySeconds)
    {
        long before = Step;
        Step += steps;
        day += (double)steps / StepsPerSecond / DaySeconds;
        void Herds() => Wildlife.Update(new ProductStep(Step, steps, 1d / StepsPerSecond));
        grounds.Call(_ =>
        {
            if (Cost is null) Herds();
            else Cost.Of(Herds);
        });
        long every = (long)(placeEverySeconds * StepsPerSecond);
        Observe(places: Step / every != before / every);
    }

    private void Observe(bool places)
    {
        Say("player", (Player.WorldFeetPosition.X, Player.WorldFeetPosition.Y, Player.WorldFeetPosition.Z), $"experience {Player.Progress.Experience}", place: false);
        HashSet<string> here = [];
        foreach (WildlifeModule.SeenHerd herd in Wildlife.SeenHerds())
        {
            here.Add(herd.Herd);
            Say(herd.Herd, null, $"{herd.Does} {herd.Count}", place: false);
        }

        foreach (WildlifeModule.SeenAnimal one in Seen)
        {
            string kind = one.Herd[..one.Herd.IndexOf('@')];
            if (!names.TryGetValue(one.Number, out string? who) || !who.StartsWith($"{kind} ", StringComparison.Ordinal)) names[one.Number] = who = $"{kind} {named[kind] = named.GetValueOrDefault(kind) + 1}";
            here.Add(who);
            Say(who, (one.At.X, one.At.Y, one.At.Z), $"{one.Does} {one.Health}{(one.Leads ? " leads" : "")}{(one.Young ? " young" : "")}", places);
        }

        foreach (string gone in shown.Keys.Where(who => who != "player" && who != "fallen" && !here.Contains(who)).ToArray())
        {
            recording.Line(Step, gone, null, "gone");
            shown.Remove(gone);
            foreach (int number in names.Where(pair => pair.Value == gone).Select(pair => pair.Key).ToArray()) names.Remove(number);
        }

        Say("fallen", null, Wildlife.SeenFallen().Count.ToString(), place: false);
    }

    private void Say(string who, (double X, double Y, double Z)? at, string does, bool place)
    {
        if (!place && shown.GetValueOrDefault(who) == does) return;
        shown[who] = does;
        recording.Line(Step, who, at, does);
    }
}
