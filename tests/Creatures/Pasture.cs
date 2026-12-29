using System.Numerics;
using CraftSurvive.Game.Modules.Actors;
using CraftSurvive.Game.Modules.Combat;
using CraftSurvive.Game.Modules.Creatures;
using CraftSurvive.Game.Modules.Feedback;
using CraftSurvive.Game.Modules.Player;
using CraftSurvive.Game.Modules.Sky;
using CraftSurvive.Game.Modules.Wildlife;
using CraftSurvive.Game.Modules.World;

namespace CraftSurvive.Game.Tests;

/// <summary>
/// One run in the open: the game's own wildlife, and a player who is put where the run says, a tenth of a second at a time.
/// It writes down what can be seen of the herds: at every update a line for everyone who moved by a centimetre or changed.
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

    /// <summary>Where the runs play: far enough from home that none of the ground loaded round it is in reach.</summary>
    internal static readonly Vector2 Field = new(-450, 0);

    /// <summary>Where the world starts, and the one place whose ground is loaded.</summary>
    private static readonly Vector2 Home = Vector2.Zero;

    /// <summary>The runs begin on the morning of the first day.</summary>
    private const double FirstMorning = 1.25;

    private readonly Grounds grounds;
    private readonly Recording recording;
    private readonly Dictionary<string, string> shown = [];
    private readonly Dictionary<string, string> names = [];
    private readonly Dictionary<string, int> named = [];
    private readonly bool healing;
    private double day = FirstMorning;
    private int blows;

    /// <param name="healing">Whether the hurt heal. The runs about something else go without, to be the same from one version of the game to the next.</param>
    internal Pasture(Grounds grounds, string run, bool healing = false)
    {
        this.grounds = grounds;
        this.healing = healing;
        recording = new Recording(run, seed: 12606);
        (Player, Actors, Wildlife) = Begin();
    }

    internal PlayerController Player { get; private set; }

    internal GameActors Actors { get; private set; }

    internal WildlifeModule Wildlife { get; private set; }

    /// <summary>Optional hook stepped right before <see cref="Wildlife"/> each update (e.g. shared Noticing, #13112).</summary>
    internal Action<ProductStep>? BeforeWildlife { get; set; }

    internal void Call(Action<Rusty.Engine.IEngineContext> call) => grounds.Call(call);

    internal Vector3 ToLocal(Vector3 world) => grounds.Frame.ToLocal(world);

    internal Vector3 ToWorld(Vector3 local) => grounds.Frame.ToWorld(local);

    internal double ClockSeconds => day * DaySeconds;

    /// <summary>The caves near the player, as the dungeon would tell of them.</summary>
    internal IReadOnlyList<CaveSites> Caves { get; set; } = [];

    /// <summary>How often the wildlife has looked for the herds and caves near.</summary>
    internal int Looks { get; private set; }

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
        Observe();
    }

    /// <summary>The player is somewhere else at once, on the ground there.</summary>
    internal void Put(Vector2 place) => grounds.Call(_ => Player.Put(place.X, grounds.Terrain.GroundAt(place.X, place.Y), place.Y));

    /// <summary>The player is at home, at the land's own height: the loaded ground's is another, and may not be there yet.</summary>
    private void GoHome() => grounds.Call(_ => Player.Put(Home.X, grounds.Terrain.Recipe.ContinuousHeightAt((long)Home.X, (long)Home.Y), Home.Y));

    /// <summary>The player goes toward or away from a point that may move, for a while or until something is so.</summary>
    internal void Go(Func<Vector2> to, double metresPerSecond, double seconds, Func<bool>? until = null)
    {
        double each = (double)StepsPerUpdate / StepsPerSecond;
        for (double gone = 0; gone < seconds && until?.Invoke() != true; gone += each)
        {
            Vector2 way = to() - PlayerAt;
            float metres = (float)(metresPerSecond * each);
            if (way.Length() > metres) Put(PlayerAt + (Vector2.Normalize(way) * metres));
            Update(StepsPerUpdate);
        }
    }

    internal void Stand(double seconds, Func<bool>? until = null) => Go(() => PlayerAt, 0, seconds, until);

    /// <summary>Time goes by with the player far from everyone.</summary>
    internal void Pass(double seconds)
    {
        for (double gone = 0; gone < seconds; gone += (double)StepsPerUpdateAlone / StepsPerSecond) Update(StepsPerUpdateAlone);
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
    internal void Wound(WildlifeModule.SeenAnimal one, double share) => grounds.Call(_ => Wildlife.Wound(one.Name, (int)(one.Health * share)));

    internal void Slay(WildlifeModule.SeenAnimal one)
    {
        Put(Flat(one.At) + new Vector2(1, 0));
        Note($"the player kills {names[one.Name]}");
        grounds.Call(_ => Wildlife.Slay(one.Name));
        Observe();
    }

    /// <summary>The player stands a step from an animal and swings at it once.</summary>
    internal StrikeResult Strike(string name, WeaponDefinition weapon)
    {
        Put(Flat(Seen.Single(one => one.Name == name).At) + new Vector2(1, 0));
        StrikeResult blow = Swing(weapon);
        Note($"the player strikes: {blow.Summary}");
        Observe();
        return blow;
    }

    /// <summary>One blow at whoever is nearest, by the game's own rules.</summary>
    internal StrikeResult Swing(WeaponDefinition weapon) => grounds.Call(_ =>
        new PlayerStrike(Player, Seed + (ulong)++blows, Actors, new Nothing()).Swing(weapon with { MaxTargetsPerSwing = 1 }, [], (_, _) => false, aimed: false));

    /// <summary>
    /// The player goes into a debug room, or comes back to the land: from home and to home. The ground they come back to is
    /// loaded by workers, which take as long as they need, and near a herd it would change under its feet at no set moment.
    /// </summary>
    internal void Room(bool into)
    {
        if (into) GoHome();
        grounds.Call(_ =>
        {
            if (into) Check.That(Player.EnterDebugRoom(Grounds.Hall), "the debug room opens");
            else Player.ReturnFromSeparateSpace();
        });
        Note(into ? "the player goes into a debug room" : "the player comes back to the land");
        Stand(1);
    }

    /// <summary>How often everyone has been saved since the game was opened.</summary>
    internal int Saves => int.Parse(Actors.Readout().Split(' ').Single(part => part.StartsWith("saves=", StringComparison.Ordinal))["saves=".Length..], System.Globalization.CultureInfo.InvariantCulture);

    internal WildlifeKind Kind(string id) => grounds.Call(_ => Wildlife.SeenKind(id));

    internal Vector2 HomeOf(string herd) => grounds.Call(_ => Wildlife.SeenHome(herd).Home);

    internal int LeftOf(string herd) => grounds.Call(_ => Wildlife.SeenHome(herd).Left);

    /// <summary>A home of creatures that hunt, in a cave near the player.</summary>
    internal (string Home, WildlifeKind Kind) HuntersHome() => grounds.Call(_ => Wildlife.SeenHuntersHome());

    /// <summary>The player kills one of a hunter's home.</summary>
    internal void KillHunter(string home)
    {
        Note($"the player kills one of {home}: {grounds.Call(_ => Wildlife.KillHunter(home))}");
        Observe();
    }

    /// <summary>Something is done to the wildlife from outside the run.</summary>
    internal void Tell(Action<WildlifeModule> tell) => grounds.Call(_ => tell(Wildlife));

    /// <summary>The game is closed at home, for the same reason as in <see cref="Room"/>, and opened again on what it saved.</summary>
    internal void Reload()
    {
        GoHome();
        End();
        (Player, Actors, Wildlife) = Begin();
        Note("the game is closed and opened again");
    }

    internal void Note(string what) => recording.Line(Step, "run", null, what);

    /// <summary>Writes down every herd that is short of animals now, and the very moment it counts from to get one back.</summary>
    internal void Losses()
    {
        IReadOnlyList<(string Herd, int Left, int Founding, double Since)> losses = grounds.Call(_ => Wildlife.SeenLosses());
        Note(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"day {day:F2}: ") + (losses.Count == 0 ? "no herd is short" : string.Join(", ", losses.Select(herd => $"{herd.Herd} {herd.Left} of {herd.Founding} since {Day(herd.Since)}"))));
    }

    /// <summary>A moment as a day, to the tenth of a second.</summary>
    internal static string Day(double day) => day.ToString("F6", System.Globalization.CultureInfo.InvariantCulture);

    internal void Finish(string always) => recording.End(always);

    public void Dispose() => End();

    private (PlayerController Player, GameActors Actors, WildlifeModule Wildlife) Begin() => grounds.Call(engine =>
    {
        Cues cues = new();
        PlayerController player = new(engine, grounds.Terrain, grounds.Frame, grounds.Store, grounds.Ui, cues);
        player.Start();
        WalkingCreatureSpace walking = new(grounds.Terrain, grounds.Frame, () => !player.InSeparateSpace);
        WorldTime Now() => new((long)Math.Floor(day), day - Math.Floor(day));
        GameActors actors = new(engine, grounds.Store, grounds.Terrain.SaveIdentity, player, walking, Now);
        if (!healing) actors.HealingDays = double.PositiveInfinity;
        WildlifeModule wildlife = new(engine, grounds.Content, actors, grounds.Terrain, player, grounds.Frame, walking, Now, cues) { CavesNear = Look };
        wildlife.FollowDrawnGround();
        actors.Start();
        wildlife.Start();
        player.Put(Field.X, grounds.Terrain.GroundAt(Field.X, Field.Y), Field.Y);
        wildlife.KnowWaters(WorldMetres);
        return (player, actors, wildlife);
    });

    private IReadOnlyList<CaveSites> Look()
    {
        Looks++;
        return Caves;
    }

    private void End() => grounds.Call(_ =>
    {
        Wildlife.Dispose();
        Actors.Dispose();
        Player.Dispose();
    });

    private void Update(uint steps)
    {
        Step += steps;
        day += (double)steps / StepsPerSecond / DaySeconds;
        void Herds()
        {
            ProductStep step = new(Step, steps, 1d / StepsPerSecond);
            Actors.Update(step);
            BeforeWildlife?.Invoke(step);
            Wildlife.Update(step);
        }

        grounds.Call(_ =>
        {
            if (Cost is null) Herds();
            else Cost.Of(Herds);
        });
        Observe();
    }

    private void Observe()
    {
        Say("player", (Player.WorldFeetPosition.X, Player.WorldFeetPosition.Y, Player.WorldFeetPosition.Z), $"experience {Player.Progress.Experience}");
        HashSet<string> here = [];
        foreach (WildlifeModule.SeenHerd herd in Wildlife.SeenHerds())
        {
            here.Add(herd.Herd);
            Say(herd.Herd, null, $"{herd.Does} {herd.Count}");
        }

        foreach (WildlifeModule.SeenAnimal one in Seen)
        {
            string kind = one.Herd[..one.Herd.IndexOf('@')];
            if (!names.TryGetValue(one.Name, out string? who)) names[one.Name] = who = $"{kind} {named[kind] = named.GetValueOrDefault(kind) + 1}";
            here.Add(who);
            Say(who, (one.At.X, one.At.Y, one.At.Z), $"{one.Does} {one.Health}{(one.Leads ? " leads" : "")}{(one.Young ? " young" : "")}", one.Pace);
        }

        foreach (string gone in shown.Keys.Where(who => who != "player" && who != "fallen" && !here.Contains(who)).ToArray())
        {
            recording.Line(Step, gone, null, "gone");
            shown.Remove(gone);
            foreach (string name in names.Where(pair => pair.Value == gone).Select(pair => pair.Key).ToArray()) names.Remove(name);
        }

        Say("fallen", null, Wildlife.SeenFallen().Count.ToString());
    }

    private void Say(string who, (double X, double Y, double Z)? at, string does, double? pace = null)
    {
        string seen = Recording.Seen(at, does, pace);
        if (shown.GetValueOrDefault(who) == seen) return;
        shown[who] = seen;
        recording.Line(Step, who, seen);
    }

    /// <summary>Out here there is nothing to strike but who is about.</summary>
    private sealed class Nothing : IStrikable
    {
        public void InReach(in StrikeReach reach, List<StrikeTarget> into) { }
    }
}
