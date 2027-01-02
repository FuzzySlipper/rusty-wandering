using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using System.Text;
using CraftSurvive.Game.Modules.Content;
using CraftSurvive.Game.Modules.Debugging;
using CraftSurvive.Game.Modules.Inventory;
using CraftSurvive.Game.Modules.Noticing;
using CraftSurvive.Game.Modules.People;
using CraftSurvive.Game.Modules.Sky;
using CraftSurvive.Game.Modules.Survival;
using CraftSurvive.Game.Modules.Things;
using CraftSurvive.Game.Modules.Towns;
using CraftSurvive.Game.Modules.Water;
using CraftSurvive.Game.Modules.Weather;
using CraftSurvive.Game.Modules.World;
using CraftSurvive.Game.Modules.WorldGen;
using CraftSurvive.Game.Tests;
using Rusty.Engine;
using Rusty.Engine.Debugging;
using Rusty.Engine.Interaction;
using Rusty.Engine.Testing;
using RustyWorlds.Actors;
using RustyWorlds.Days;
using RustyWorlds.Developing;
using RustyWorlds.Footwork;
using RustyWorlds.Land;
using RustyWorlds.Motion;
using RustyWorlds.Presentation;
using RustyWorlds.Residents;
using RustyWorlds.Settling;
using WorldsBuilding = RustyWorlds.Towns.Building;
using WorldsRoomFor = RustyWorlds.Towns.RoomFor;

const ulong TestWorldSeed = 19UL;
const double PadHeight = 10;

string directory = Path.Combine(AppContext.BaseDirectory, "Content");
Dictionary<string, ReadOnlyMemory<byte>> files = Directory.GetFiles(directory, "*", SearchOption.AllDirectories)
    .ToDictionary(file => Path.GetRelativePath(directory, file).Replace('\\', '/'), file => (ReadOnlyMemory<byte>)File.ReadAllBytes(file));
ProductContent content = new(files.Select(file => new ProductContentFile(Encoding.UTF8.GetBytes(file.Key), file.Value)).ToArray());

TownContent towns = TownContent.Read(content);
TownCulture culture = TownCulture.Read(content.ReadText("culture/catalog.json"));
PeopleCatalog people = PeopleCatalog.Read(content, culture);

// Offline clothing previews use the same selection, tints and exclusions as a resident.
if (args is ["wardrobe", string samplePath])
{
    WardrobeSamples.Write(people, samplePath);
    return 0;
}

static Settlement Seated(string name, SettlementKind kind, double x, double z, bool capital = false, bool farmed = true, bool inland = false)
{
    Settlement settlement = new(name, kind, x, z, 0, SettlementReason.Mouth, 1)
    {
        Capital = capital && kind == SettlementKind.Port,
        Farmed = farmed,
        Walked = true,
    };
    return settlement with
    {
        Ground = TownGround.Stood(kind, settlement.Key, x, z, 1, 0, PadHeight) with
        {
            Inland = inland,
            WheelWater = inland ? 0 : ulong.MaxValue,
        },
    };
}

static double Flat(double x, double z) => PadHeight;
static bool Dry(double x, double z) => false;

// What the people of a village and of Port Lee do for a day, and where the explorers are for a month, as the game had it before
// they became Rusty Worlds' actors (#12616), but for this: a new day no longer starts everyone afresh (#12611), so from the first
// waking on they glance about at other moments and give way a little otherwise. `-- record` plays these alone, and
// `-- compare <old> <new> [metres] [degrees]` says where two of their texts differ.
if (args is ["compare", string oldRecord, string newRecord, .. string[] tolerance])
{
    double Allowed(int place, double otherwise) => tolerance.Length > place ? double.Parse(tolerance[place], CultureInfo.InvariantCulture) : otherwise;
    (int apart, string report) = PeopleRecord.Compare(File.ReadAllText(oldRecord), File.ReadAllText(newRecord), metres: Allowed(0, 0.01), degrees: Allowed(1, 1));
    Console.WriteLine(report);
    return apart == 0 ? 0 : 1;
}

Check.Section("two written runs differ only by more than their tolerance (#12616)", () =>
{
    const string Old = "0 | ann | 1.00 0.00 5.00 | walking @359 - door:0 work\n0 | bob | - | town\n1 | ann | 1.36 0.00 5.00 | walking @359 - door:0 work\n3 | bob | - | gone\n";
    int Apart(string from, string to) => PeopleRecord.Compare(Old, Old.Replace(from, to, StringComparison.Ordinal), metres: 0.01, degrees: 1).Steps;
    Check.Equal(0, Apart("1.36", "1.37"), "a place that rounds the other way");
    Check.Equal(0, Apart("@359", "@0"), "a facing that rounds past north");
    Check.Equal(3, Apart("1.36", "1.38"), "a place two centimetres off, for as long as they stand there");
    Check.Equal(4, Apart("@359", "@1"), "a facing two degrees off");
    Check.Equal(4, Apart("door:0", "door:1"), "another spot");
    Check.Equal(4, Apart("walking", "there"), "another state");
    Check.Equal(1, Apart("3 | bob | - | gone\n", ""), "someone who stays");
    Check.Equal(4, Apart("0 | bob", "0 | cat | - | town\n0 | bob"), "someone who should not be there");
});

// The trails as the game draws them on the ground.
static TrailPaths Walked(TrailNetwork trails) => new(trails, TestWorldSeed ^ TrailRules.PathSalt, TrailRules.Path);

static (Settlement[] Places, TrailPaths Trails) RecordedWorld()
{
    Settlement[] places =
    [
        Seated("Port Lee", SettlementKind.Port, -1000, -1000, capital: true, farmed: false),
        Seated("Stonebridge", SettlementKind.Town, 0, 0, farmed: true),
        Seated("Cedar Run", SettlementKind.Village, 1000, 1000, farmed: true),
    ];
    TrailNetwork trails = new(new LandGrid(Segments: 20, Spacing: 250.0, Radius: 2500.0));
    static int Node(int column, int row) => (row * 21) + column;
    int port = Node(6, 6), stone = Node(10, 10), cedar = Node(14, 14);
    trails.Begin(places[0].Key, port);
    trails.Begin(places[1].Key, stone);
    trails.Begin(places[2].Key, cedar);
    trails.Add(new TrailRoute(places[0].Key, places[1].Key, [port, Node(10, 6), stone], 2000.0, 0, 0, 0, 0));
    trails.Add(new TrailRoute(places[1].Key, places[2].Key, [stone, Node(14, 10), cedar], 2000.0, 0, 0, 0, 0));
    return (places, Walked(trails));
}

// A day in one of the recorded towns from 05:00, with rain from 8:30 to 11:00: a midnight lived through, a rest until evening
// and a night slept through, until 08:00 two days later. An explorer comes to either town in the first night, and one leaves the
// village in the second. `each` makes every step's update, steps the actors, and is told the time and where you are.
void LiveTownDay(int place, double stepSeconds, Action<Action, TownPeopleSim, TownActors, WorldTime, Vector3, IEngineContext> each)
{
    const long FirstDay = 6;
    const double WalkMetresPerSecond = 3, LeaveMetresPerSecond = 40;
    (Settlement[] places, TrailPaths trails) = RecordedWorld();
    IReadOnlyList<ResolvedNotable> notables = WorldNotables.ResolveAll(TestWorldSeed, places, people, trails);
    TownSite site = TownSite.For(places[place], towns, Flat)!;
    TownRoster roster = TownPopulation.Resolve(TestWorldSeed, site, towns, $"valley:{places[place].Name}", culture, people);
    TownAnchorSet spots = TownAnchors.Build(site, towns);
    Vector3 origin = new((float)site.Frame.X, 0f, (float)site.Frame.Z);
    Vector3 arrival = new((float)site.Arrival.X, (float)PadHeight, (float)site.Arrival.Z);
    Vector3 away = new((float)(site.Frame.X + site.Settlement.Ground.ReachMetres + TownPeopleSim.ActiveRangeMarginMetres + 50), (float)PadHeight, (float)site.Frame.Z);
    Vector3 Spot(TownAnchorKind kind) => spots.ByKind(kind) is [TownAnchor first, ..]
        ? new((float)first.WorldPos.X, (float)PadHeight, (float)first.WorldPos.Z) : arrival;
    // You walk among them, so they give way and look at you. You leave at noon and come back, quickly: while you are just outside
    // the town its walking grid is made anew every step.
    (double Hour, Vector3 To, double Speed)[] walk =
    [
        (7, Spot(TownAnchorKind.MarketSpot), WalkMetresPerSecond), (9, Spot(TownAnchorKind.InnDoor), WalkMetresPerSecond),
        (11, Spot(TownAnchorKind.StreetStroll), WalkMetresPerSecond), (12, away, LeaveMetresPerSecond), (14, arrival, LeaveMetresPerSecond),
        (16, Spot(TownAnchorKind.WorkPost), WalkMetresPerSecond), (19, Spot(TownAnchorKind.InnDoor), WalkMetresPerSecond), (21, arrival, WalkMetresPerSecond),
    ];
    EnvironmentChannels storm = new(Precipitation: 0.80, Cloud: 0.95, Wind: 0.55, Cold: 0.40, Murk: 0.25, Arcane: 0);

    using EngineTestHost host = EngineTestHost.Create(new EngineTestHostOptions { Content = files });
    host.Call(engine =>
    {
        SpatialSession session = engine.Spatial.CreateSession(new SpatialSessionConfig(1.0, 16, VoxelSurfaceMode.GreedyCubes));
        UploadTownCollision(engine, session, site, towns, content, origin);
        TownActors actors = new();
        TownPeopleSim sim = new(towns, people, new TownPeopleNavigation(engine, session, w => w - origin, l => l + origin, Flat), Flat, actors.Folk);
        WorldTime time = new(FirstDay, 5d / 24d);
        Vector3 you = arrival;

        void Live(double hours)
        {
            for (int steps = (int)Math.Round(hours * WorldClock.DaySeconds / 24d / stepSeconds); steps > 0; steps--)
            {
                double hour = time.DayFraction * 24d;
                (double _, Vector3 to, double speed) = walk.LastOrDefault(leg => leg.Hour <= hour, (0, arrival, WalkMetresPerSecond));
                float far = Vector3.Distance(you, to), pace = (float)(speed * stepSeconds);
                you = far <= pace ? to : you + ((to - you) * (pace / far));
                EnvironmentChannels weather = time.Day == FirstDay && hour is >= 8.5 and < 11 ? storm : EnvironmentChannels.Clear;
                each(() => sim.Update(site, _ => roster, time, weather, you, collisionRevision: 1, stepSeconds, notables: notables), sim, actors, time, you, engine);
                time = WorldClock.Advance(time, stepSeconds);
            }
        }

        void Pass(double until) => time = WorldClock.Advance(time, WorldClock.SecondsUntil(time.DayFraction, until));

        Live(19.5);
        Pass(WorldClock.WakingFraction);
        Live(1);
        Pass(21.75 / 24d);
        Live(0.5);
        Pass(WorldClock.WakingFraction);
        Live(1.5);
        Check.Equal(FirstDay + 2, time.Day, "a midnight is lived through and another slept through");
        Check.Equal(0, actors.Saved, "a day in town changes nobody for good, so a save has nothing to say of them");
    });
}

if (args is ["cost"])
{
    // What the people of both towns cost an update, on the same day at the game's own 60 updates a second, and what their
    // bodies cost for an hour of the afternoon, drawing left out. The game makes bodies in the background; the test host makes them at once.
    const double UpdateSeconds = 1d / 60d;
    foreach ((string name, int place) in new[] { ("village", 2), ("port", 0) })
    {
        Dictionary<string, List<double>> costs = [];
        long minute = -1;
        int outdoors = 0, bodies = 0;
        PeoplePresence? presence = null;
        void Add(string kind, double took) => (costs.TryGetValue(kind, out List<double>? of) ? of : costs[kind] = []).Add(took);
        static double Milliseconds(Action action)
        {
            long started = Stopwatch.GetTimestamp();
            action();
            return Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        }

        LiveTownDay(place, UpdateSeconds, (update, sim, actors, time, you, engine) =>
        {
            Add("the actors' own step", Milliseconds(() => actors.Roster.Step(time.Seconds)));
            (long grids, int placed) = (sim.Navigation.PublishRevision, sim.Reconciliations);
            double took = Milliseconds(update);
            long now = PeopleWeatherShelterClock.TotalMinutes(time);
            string kind = sim.Reconciliations != placed ? "everyone placed anew: arriving, midnight, waking"
                : sim.ActiveSite is null ? "you are away"
                : sim.Navigation.PublishRevision != grids ? "the walking grid made anew"
                : now != minute ? "the minute turns"
                : "any other update";
            minute = now;
            outdoors = Math.Max(outdoors, sim.OutdoorsCount);
            Add(kind, took);

            if (sim.ActiveSite is TownSite site && presence is null && bodies == 0 && time.DayFraction * 24d is >= 15 and < 16)
            {
                Vector3 origin = new((float)site.Frame.X, 0f, (float)site.Frame.Z);
                presence = new PeoplePresence(engine, world => world - origin, people.Archetypes, people.Animations, deferredBodies: false);
            }

            if (presence is null) return;
            if (time.DayFraction * 24d is >= 15 and < 16)
            {
                int made = presence.ReadyBodyCount;
                double shown = Milliseconds(() =>
                {
                    presence.Sync(sim.ActiveSite!.Key, sim.VisiblePeople(), you);
                    presence.BeforeAppearanceSnapshot(drawn: true);
                    engine.Graphics.PublishSnapshot(presence.Facts(visible: true));
                    presence.AfterAppearanceSnapshot(drawn: true, UpdateSeconds);
                });
                Add(presence.ReadyBodyCount > made ? "showing the bodies, some of them new" : "showing the bodies", shown);
                bodies = Math.Max(bodies, presence.ReadyBodyCount);
                return;
            }

            engine.Graphics.PublishSnapshot([]);
            presence.Dispose();
            presence = null;
        });
        Console.WriteLine($"{name}: at most {outdoors} people outdoors and {bodies} bodies");
        Console.WriteLine($"  {"milliseconds an update",-50} {"updates",8} {"mean",9} {"median",9} {"95%",9} {"most",9}");
        foreach ((string kind, List<double> took) in costs.OrderByDescending(one => one.Value.Count))
        {
            took.Sort();
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"  {kind,-50} {took.Count,8} {took.Average(),9:F4} {took[took.Count / 2],9:F4} {took[took.Count * 95 / 100],9:F4} {took[^1],9:F3}"));
        }
    }

    // The explorers on the trail, whose ways in the whole world have some three thousand bends.
    (Settlement[] places, TrailPaths trails) = RecordedWorld();
    ResolvedNotable[] explorers = [.. WorldNotables.ResolveAll(TestWorldSeed, places, people, trails).Where(one => one.Spec.Itinerant)
        .Select(one => one with { CircuitLegs = [.. one.CircuitLegs.Select(leg => leg with { Waypoints = [.. Enumerable.Range(0, 3000).Select(i => WorldNotables.SampleLeg(leg, i / 2999d)).Select(at => (at.X, at.Z))] })] })];
    foreach (float away in new[] { 0f, 1000f })
    {
        TownActors actors = new();
        TrailFolk trail = new(actors.Folk, people, Flat, _ => null, Dry);
        WorldTime time = new(0, 0.3);
        List<double> took = [];
        int near = 0;
        for (int i = 0; i < 6000; i++)
        {
            Vector3 you = WorldNotables.Locate(explorers[0], TestWorldSeed, time).TrailAt is TrailPosition at ? new((float)at.X + away, 0, (float)at.Z) : default;
            actors.Roster.Step(time.Seconds);
            long started = Stopwatch.GetTimestamp();
            trail.Update(explorers, TestWorldSeed, time, you, UpdateSeconds);
            near = Math.Max(near, trail.People().Count);
            took.Add(Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            time = WorldClock.Advance(time, UpdateSeconds);
        }

        took.Sort();
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"trail: {near} near  {took.Count} updates  mean {took.Average():F4}  median {took[took.Count / 2]:F4}  95% {took[took.Count * 95 / 100]:F4}  most {took[^1]:F3}"));
    }

    return 0;
}

// The town-day recordings include children, their departures from home,
// shared street space and return indoors. The explorer run below is independent.
// #13411 (Engine 0.1.0-dev.8b14b121db16 crowd/body stepping fixes #13241/#13312/#13318/#13319):
// H-port-lee 4AFFB5341C154027 -> 7E41E884CC347CFF (all 513k+ invariants & H-village unchanged).
// #13422 (adopt RustyWorlds.Days WeatherShelter post-rain leave jitter & SocialVisits DayDraw attendance/jitter):
// H-village C700F382E9F741AF -> 09EDD863A8769FCE, H-port-lee 7E41E884CC347CFF -> 91D9CC67158FDDE8 (all invariants intact).
// #13442 (route live TownPopulation.Resolve work assignments through WorkplaceMatcher — load-balancing Port Lee's multi-quay/workplace anchors):
// H-port-lee 91D9CC67158FDDE8 -> 2E5C0071CE86BD5A (H-village unchanged, all 524k+ invariants intact).
foreach ((string name, int place, string always) in new[] { ("H-village", 2, "09EDD863A8769FCE"), ("H-port-lee", 0, "2E5C0071CE86BD5A") })
{
    Check.Section($"{name}: its people spend a day, a midnight and a night slept through as they always did (#12616)", () =>
    {
        PeopleRecord record = new(name);
        long day = -1;
        int midnights = 0, astray = 0;
        HashSet<PersonId> about = [];
        LiveTownDay(place, stepSeconds: 0.25, (update, sim, actors, time, _, _) =>
        {
            actors.Roster.Step(time.Seconds);
            (int leaps, (int Came, int Went) before) = (sim.Reconciliations, actors.Moves);
            update();
            HashSet<PersonId> now = [.. sim.AllPeople().Select(one => one.Person.Id)];
            if (day >= 0 && time.Day != day && sim.Reconciliations == leaps)
            {
                midnights++;
                Check.Equal((now.Count(who => !about.Contains(who)), about.Count(who => !now.Contains(who))), (actors.Moves.Came - before.Came, actors.Moves.Went - before.Went),
                    "at midnight a named visitor may come or go, and nobody else is taken away or put back (#12611)");
            }

            (day, about) = (time.Day, now);
            astray += sim.AllPeople().Count(one => !actors.HasThem(one));
            record.Step(time, sim.AllPeople().Select(PeopleRecord.Townsperson));
        });
        Check.Equal(1, midnights, "midnights lived through");
        Check.Equal(0, astray, "the actors know where everyone is, and who is behind a door (#12611)");
        record.End(always);
    });
}

Check.Section("I: the explorers are where they always were, each hour for a month (#12616)", () =>
{
    const int Days = 30;
    (Settlement[] places, TrailPaths trails) = RecordedWorld();
    ResolvedNotable[] explorers = [.. WorldNotables.ResolveAll(TestWorldSeed, places, people, trails).Where(one => one.Spec.Itinerant)];
    Check.Equal(3, explorers.Length, "explorers on the trails");
    PeopleRecord record = new("I-explorers");
    for (int hour = 0; hour < Days * 24; hour++)
    {
        WorldTime time = new(hour / 24, hour % 24 / 24d);
        record.Step(time, explorers.Select(one => PeopleRecord.Explorer(one, WorldNotables.Locate(one, TestWorldSeed, time))));
    }

    record.End("A4C4D58D1150DCAA");
});

if (args is ["record"]) return Check.Finish("People");

Check.Section("Fitted wardrobe resolves each frame independently", () =>
{
    FittedFrame[] frames = FittedFrame.Read(content.ReadText(FittedWardrobe.Catalog), content.ReadText(FittedWardrobe.Bodies));
    FittedFrame body = frames.Single(frame => frame.Id == "m_med_nrw");
    foreach (var frame in frames)
    {
        var urban = Enumerable.Range(0, 4096).Select(i => frame.Bodies.Pick((ulong)i, SettlementKind.Port)).ToArray();
        var rural = Enumerable.Range(0, 4096).Select(i => frame.Bodies.Pick((ulong)i, SettlementKind.Farmstead)).ToArray();
        var other = frames.Single(f => f != frame);
        Check.That(urban.Average(b => b.HeightCm) < rural.Average(b => b.HeightCm),
            "the farm draw is taller on average without excluding shorter residents");
        Check.That(urban.Count(b => b.Key.EndsWith("-lean")) > rural.Count(b => b.Key.EndsWith("-lean")),
            "the town draw favours leaner builds");
        Check.That(urban.Select(b => b.Key).Distinct().Count() == 8 && rural.Select(b => b.Key).Distinct().Count() == 8,
            "both settlement mixes can draw every approved build");
        foreach (var roll in urban.Distinct())
        {
            Check.That(frame.Bodies.Preview(roll.Key, roll.HeightCm) == roll &&
                other.Bodies.Preview(roll.Key, roll.HeightCm) is null,
                "explicit builds resolve only against the right frame and reproduce the same scale");
        }
    }
    var custom = body.Faces[0] with { Id = "custom", TownPool = null };
    var limited = body with { Faces = [custom, body.Faces[1]] };
    Check.That(limited.Resolve(TestWorldSeed, custom.Id, "tartan", "hearth")?.Face == custom &&
        limited.Resolve(TestWorldSeed, "seed", "tartan", "hearth")?.Face == body.Faces[1],
        "a custom head stays addressable but never participates in the automatic mix");
    HashSet<string> keys = [];
    HashSet<string> parts = [];
    foreach (string face in new[] { "victor", "lorenzo" })
    foreach (string cut in new[] { "tartan", "frock" })
    foreach (string dye in new[] { "hearth", "harbour" })
    {
        FittedLook look = body.Resolve(TestWorldSeed, face, cut, dye)!;
        Check.That(look is not null && look.Key == $"{face}/{cut}/{dye}", "resolve the requested combination");
        keys.Add(look!.Key);
        parts.UnionWith([look.Face.Town, look.Face.Portrait, look.Cut.Mesh]);
        Check.That(look.Face.Town != look.Face.Portrait, "each identity has a separate close-up head");
        FittedLook swapped = body.Resolve(TestWorldSeed, face, cut, dye == "hearth" ? "harbour" : "hearth")!;
        Check.That(swapped.Cut == look.Cut && swapped.Face == look.Face && swapped.Dye.Outer != look.Dye.Outer,
            "changing dye keeps the fit and the face");
    }
    Check.That(keys.Count == 8 && parts.Count == 6, "eight recipes share four heads and two garment sets");
    FittedFrame botanist = frames.Single(frame => frame.Id == "f_med_nrw");
    foreach (string cut in new[] { "skirt", "dress" })
    foreach (string dye in new[] { "field", "orchard" })
    {
        FittedLook look = botanist.Resolve(TestWorldSeed, "vivian", cut, dye)!;
        Check.Equal($"vivian/{cut}/{dye}", look.Key, "the Botanist can wear either cut in either palette");
        FittedLook changed = botanist.Resolve(TestWorldSeed, "vivian", cut, dye == "field" ? "orchard" : "field")!;
        Check.That(changed.Face == look.Face && changed.Cut == look.Cut && changed.Dye.Shirt != look.Dye.Shirt,
            "the dye changes the blouse or dress on the same fitted mesh");
        keys.Add(look.Key);
        parts.UnionWith([look.Face.Town, look.Face.Portrait, look.Cut.Mesh]);
    }
    Check.That(keys.Count == 12 && parts.Count == 10, "the two women's outfits share the same town and portrait heads");
    string[] apronIds = ["forge", "butcher", "inn", "market", "pinafore"];
    var aprons = frames.SelectMany(f => f.Outfits.Where(c => apronIds.Contains(c.Id))
        .Select(c => (Frame: f, Cut: c))).ToArray();
    Check.Equal(apronIds.Length, aprons.Length, "the five apron fits are available");
    foreach (var (frame, cut) in aprons)
    {
        foreach (string profile in cut.Profiles)
        {
            var source = people.Looks.Profiles[profile];
            Check.That(source.Genders.Contains(frame.Gender) && source.PreferredEnsembles.Contains(cut.Ensemble!),
                $"{cut.Id} follows an existing compatible ensemble");
        }
        foreach (var face in frame.Faces)
        foreach (var dye in cut.Dyes)
        {
            FittedLook look = frame.Resolve(TestWorldSeed, face.Id, cut.Id, dye.Id)!;
            keys.Add(look.Key);
            parts.UnionWith([look.Face.Town, look.Face.Portrait, look.Cut.Mesh]);
            Check.That(look.Face == face && look.Cut == cut && look.Dye == dye, "switching aprons uses existing heads");
        }
    }
    int apronLooks = aprons.Sum(a => a.Frame.Faces.Length * a.Cut.Dyes.Length);
    Check.That(keys.Count == 12 + apronLooks && parts.Count == 4 + aprons.Length + frames.Sum(f => 2 * f.Faces.Length),
        "each apron is shared by every face and dye in its frame");
    foreach (var frame in frames)
    foreach (var face in frame.Faces)
    foreach (var hair in face.Hair)
    foreach (var beard in face.Beards)
    {
        var cut = frame.Outfits[0];
        var chosen = frame.Resolve(TestWorldSeed, $"{face.Id}+{hair}+{beard}", cut.Id, cut.Dyes[0].Id)!;
        Check.That(chosen.Face == face && chosen.Hair == hair && chosen.Beard == beard,
            "changing hair and beard keeps the same identity");
        Check.That(files.ContainsKey(FittedWardrobe.Root + chosen.HairMesh) &&
            (chosen.BeardMesh is not string piece || files.ContainsKey(FittedWardrobe.Root + piece)),
            $"the selected grooming exists for {chosen.Key}");
        if (hair is "receding" or "thinning" or "balding")
        {
            Check.That(face.Age != "young" && beard != "shadow" &&
                chosen.FacePaint(true) == $"groom/{face.Id}-scalp-portrait.png" &&
                chosen.FacePaint(false) == $"groom/{face.Id}-scalp-town.png" &&
                files.ContainsKey(FittedWardrobe.Root + chosen.FacePaint(true)) &&
                files.ContainsKey(FittedWardrobe.Root + chosen.FacePaint(false)),
                "exposed scalp has its own paint on both heads and keeps the beard slot free");
        }
        else if (beard == "shadow")
        {
            Check.That(chosen.BeardMesh == null && chosen.FacePaint(true) != chosen.FacePaint(false) &&
                files.ContainsKey(FittedWardrobe.Root + chosen.FacePaint(true)) &&
                files.ContainsKey(FittedWardrobe.Root + chosen.FacePaint(false)),
                "the shadow uses each head's own texture layout and no beard attachment");
        }
        else Check.That(chosen.FacePaint(true) == null && chosen.FacePaint(false) == null &&
            (chosen.BeardMesh == null) == (beard == "none"), "clean skin and separate whiskers keep the original paint");
    }
    var loose = body.Resolve(TestWorldSeed, "walter+short+long", "woodsman", "oat", "bare")!;
    var scarf = body.Resolve(TestWorldSeed, "walter+short+long", "woodsman", "oat", "trapline")!;
    Check.That(loose.BeardMesh != null && loose.BeardMesh == scarf.BeardMesh &&
        loose.Kit!.BeardDrape == 0 && scarf.Kit!.BeardDrape is > 0 and <= 1,
        "a scarf lifts the same long beard worn over an open shirt");
    var wrapped = botanist.Resolve(TestWorldSeed, "zuri", "stroll", "lake", "walk")!;
    var waves = botanist.Resolve(TestWorldSeed, "elsie+long-waves+none", "pelisse", "mulberry", "bare")!;
    var withFur = botanist.Resolve(TestWorldSeed, "elsie+long-waves+none", "pelisse", "mulberry", "fur")!;
    var withShawl = botanist.Resolve(TestWorldSeed, "elsie+long-waves+none", "stroll", "lake", "reading")!;
    Check.That(waves.HairMesh == withFur.HairMesh && waves.HairMesh == withShawl.HairMesh &&
        waves.HairFit == "hair_coat" && withFur.HairFit == "hair_fur" && withShawl.HairFit == "hair_wrap",
        "the same loose hair lies over the active coat or the extra layer worn over it");
    var uncovered = botanist.Resolve(TestWorldSeed, "zuri", "stroll", "lake", "bare")!;
    Check.That(wrapped.Hair == uncovered.Hair && wrapped.HairMesh != uncovered.HairMesh &&
        files.ContainsKey(FittedWardrobe.Root + wrapped.HairMesh), "the same braids clear the shawl");
    Check.That(wrapped.Headwear == HatFit.Bonnet && wrapped.HairMesh == "groom/zuri-two-braids-wrap.glb" &&
        wrapped.Accessories().First() == "gear/zuri-poke-bonnet-two-braids.glb",
        "a gathered bonnet fits around the original braids, including the separate shawl fit");
    foreach (var face in botanist.Faces)
    foreach (string bonnet in botanist.Bonnets)
    foreach (string hair in face.Hair)
    {
        var bonnetLook = botanist.Resolve(TestWorldSeed, $"{face.Id}+{hair}+none", "stroll", "lake", $"reading+{bonnet}")!;
        var bareLook = botanist.Resolve(TestWorldSeed, $"{face.Id}+{hair}+none", "stroll", "lake", "bare")!;
        var accessories = bonnetLook.Accessories().ToArray();
        Check.That(bonnetLook.Headwear == HatFit.Bonnet && bonnetLook.Face == bareLook.Face &&
            bonnetLook.Hair == bareLook.Hair && !bonnetLook.HairMesh.EndsWith("-hat.glb", StringComparison.Ordinal) &&
            accessories[0] == $"gear/{face.Id}-{bonnet}-{hair}.glb" &&
            accessories.Contains($"gear/{face.Id}-round-spectacles.glb") &&
            files.ContainsKey(FittedWardrobe.Root + accessories[0]), $"bonnet and glasses follow {face.Id} with {hair}");
    }
    var brim = botanist.Resolve(TestWorldSeed, "zuri", "stroll", "lake", "walk+straw-sunhat")!;
    Check.That(brim.HairMesh == "groom/zuri-two-braids-wrap-hat.glb" && brim.Kit?.Neck == wrapped.Kit?.Neck &&
        brim.Kit?.Hat == "straw-sunhat" && brim.Hair == wrapped.Hair,
        "the hat fit preserves the braids' shawl clearance and kit");
    var bowler = body.Resolve(TestWorldSeed, "isaiah", "greatcoat", "bottle", "road")!;
    var silk = body.Resolve(TestWorldSeed, "isaiah", "greatcoat", "bottle", "road+stovepipe-hat")!;
    var coatOnly = body.Resolve(TestWorldSeed, "isaiah", "greatcoat", "bottle", "bare")!;
    Check.That(bowler.HairMesh == silk.HairMesh && silk.HairMesh != coatOnly.HairMesh &&
        silk.Face == coatOnly.Face && silk.Hair == coatOnly.Hair && silk.BeardMesh == coatOnly.BeardMesh &&
        silk.Kit!.Glasses == bowler.Kit!.Glasses && silk.Kit.Carry == bowler.Kit.Carry &&
        silk.Key == "isaiah/greatcoat/bottle/road+stovepipe-hat",
        "switching hats keeps the same resident, glasses and pack and removing them releases the hair");
    Check.That(body.Resolve(TestWorldSeed, "isaiah", "greatcoat", "bottle", "road+unfitted") == null &&
        botanist.Resolve(TestWorldSeed, "zuri", "stroll", "lake", "walk+bowler-felt") == null,
        "hat overrides require an actual fitting on the chosen frame");
    foreach (var frame in frames)
    foreach (var face in frame.Faces)
    foreach (string hat in frame.BlockedHats)
    foreach (string hair in face.Hair)
    {
        var cut = frame.Outfits[0];
        var worn = frame.Resolve(TestWorldSeed, $"{face.Id}+{hair}+none", cut.Id, cut.Dyes[0].Id, $"bare+{hat}")!;
        Check.That(worn.Headwear == HatFit.Blocked && files.ContainsKey(FittedWardrobe.Root + worn.HairMesh) &&
            files.ContainsKey(FittedWardrobe.Root + worn.Accessories().Single()),
            $"both hair and hat pieces exist for {worn.Key}");
    }
    Check.That(body.Resolve(TestWorldSeed, "mateo+short+full", "frock", "hearth") == null &&
        botanist.Resolve(TestWorldSeed, "aera+short+none", "skirt", "field") == null,
        "only styles fitted to the chosen head can be selected");
    // A fabric variant shares a settled garment. The swatch changes only the
    // appearance that wears it, including the close-up used in dialogue.
    foreach (var frame in frames)
    foreach (var cut in frame.Outfits.Where(c => c.Fabric != null))
    {
        Check.That(frame.Outfits.Any(c => c.Mesh == cut.Mesh && c.Fabric == null),
            $"{cut.Id} uses an existing fit on the same frame");
        Check.That(files.ContainsKey(FittedWardrobe.Root + cut.Fabric), $"missing fabric for {cut.Id}");
    }
    var dayPrints = botanist.Outfits.Where(c => c.Ensemble == "parlor-day-dress").ToArray();
    Check.That(dayPrints.Select(c => c.Mesh).Distinct().Count() == 1 &&
        dayPrints.Select(c => c.Fabric).Distinct().Count() >= 4, "four day-dress fabrics share a single mesh");
    var satchel = body.Resolve(TestWorldSeed, "victor", "surveyor", "moss")!;
    var pack = body.Resolve(TestWorldSeed, "victor", "surveyor", "moss", "pack")!;
    var bare = body.Resolve(TestWorldSeed, "victor", "surveyor", "moss", "bare")!;
    Check.That(satchel.Key == "victor/surveyor/moss/satchel" && pack.Kit?.Carry == "field-pack" &&
        satchel.Cut == pack.Cut && pack.Cut == bare.Cut && !bare.Accessories().Any(),
        "switching the bag or taking off the kit preserves the survey coat");
    Check.That(body.Resolve(TestWorldSeed, "victor", "reefer", "sea", "pack") == null,
        "a harness can only be worn over a compatible coat");
    var soldier = body.Resolve(TestWorldSeed, "victor", "infantry", "madder", "issue")!;
    Check.That(soldier.Headwear == HatFit.Blocked && soldier.Accessories().SequenceEqual(new[]
    {
        "gear/victor-line-shako.glb", "gear/infantry-kit.glb"
    }), "a soldier wears the shako fitted to his head and the equipment fitted to his coat");
    Check.That(Enumerable.Range(0, 128).All(i =>
        body.Resolve((ulong)i, "seed", "seed", "seed")!.Cut.Profiles.Length > 0),
        "a random civilian outfit never selects unassigned service equipment");
    var traveller = body.Resolve(TestWorldSeed, "victor", "wayfarer", "moss", "pass")!;
    Check.That(traveller.Accessories().SequenceEqual(new[]
    {
        "gear/victor-knit-watchcap.glb", "gear/victor-round-spectacles.glb",
        "gear/victor-wayfarer-cape.glb", "gear/wayfarer-pack.glb"
    }), "the covered pack, cape, glasses and winter hat share a single recipe");
    var winter = body.Resolve(TestWorldSeed, "lorenzo", "capote", "fjord", "pack")!;
    Check.That(winter.Kit!.Neck == "berry-wool" && winter.Accessories().Contains("gear/lorenzo-berry-wool.glb"),
        "neckwear is fitted to the chosen face");
    foreach (var frame in frames)
    foreach (var cut in frame.Outfits)
    foreach (var kit in cut.Kits)
    foreach (var face in frame.Faces)
    {
        var pieces = frame.Resolve(TestWorldSeed, face.Id, cut.Id, cut.Dyes[0].Id, kit.Id)!.Accessories().ToArray();
        Check.That((ulong)pieces.Length + 4 <= FittedFigure.Slots, "grooming and accessories stay in the resident's ID range");
        foreach (string piece in pieces)
            Check.That(files.ContainsKey(FittedWardrobe.Root + piece), $"missing accessory {piece}");
    }
    Check.That(frames.All(frame => frame.Resolve(TestWorldSeed, "vivian", "tartan", "hearth") == null &&
        frame.Resolve(TestWorldSeed, "victor", "dress", "field") == null), "a cut cannot cross frames");
    foreach (string part in parts)
        Check.That(files.ContainsKey(FittedWardrobe.Root + part), $"missing fitted part {part}");

    FittedLook seeded = body.Resolve(TestWorldSeed, "seed", "seed", "seed")!;
    Check.That(body.Resolve(TestWorldSeed, "seed", "seed", "seed") == seeded, "re-entering a town keeps the same look");
    Check.That(body.Resolve(TestWorldSeed, "seed", "frock", "hearth")!.Face == seeded.Face, "changing clothes keeps a seeded identity");
    Check.That(body.Resolve(TestWorldSeed, "victor", "absent", "hearth") == null, "a missing cut leaves the wearer alone");
});

Check.Section("people catalogs load and cross-validate cleanly against TownCulture", () =>
{
    Check.That(people.Roles.Count >= 15, "expected at least 15 defined roles");
    Check.That(people.Roles.ContainsKey("keeper"), "expected counter keeper role");
    Check.That(people.Roles["reckoner"].Placed && !people.Roles["traveller"].Placed, "reckoner is placed on offices (#11727); traveller stays unplaced for itinerant notables");
    Check.That(people.Cultures.Shadings.ContainsKey("english")
        && people.Cultures.Shadings.ContainsKey("french")
        && people.Cultures.Shadings.ContainsKey("spanish"), "expected english, french and spanish shadings");
    Check.That(people.Looks.SkinMode == "amiga-pixel" && people.Looks.IrisPx == 9, "looks.json should match parahuman pixel/iris defaults");
    Check.That(people.Schedules.Profiles.ContainsKey(ChildBand.Role), "children have their own daytime schedule");
    Check.That(people.Schedules.InnCapacity > 0, "expected positive inn capacity in schedules.json");

    string settlementsJson = content.ReadText(PeopleCatalog.SettlementsFile);
    string rolesJson = content.ReadText(PeopleCatalog.RolesFile);
    string culturesJson = content.ReadText(PeopleCatalog.CulturesFile);
    string looksJson = content.ReadText(PeopleCatalog.LooksFile);
    string schedulesJson = content.ReadText(PeopleCatalog.SchedulesFile);

    // Reject referencing an unplaced role inside settlements.json.
    Check.Throws<InvalidDataException>(() =>
        PeopleCatalog.Read(settlementsJson.Replace("\"dockhand\"", "\"traveller\""), rolesJson, culturesJson, looksJson, schedulesJson, culture),
        "settlements referencing placed=false role must fail");

    // Reject unknown TownCulture tradition in cultures.json.
    Check.Throws<InvalidDataException>(() =>
        PeopleCatalog.Read(settlementsJson, rolesJson, culturesJson.Replace("\"steady-glass\"", "\"no-such-tradition\""), looksJson, schedulesJson, culture),
        "cultures referencing unknown tradition must fail");

    // Reject unknown palette in cultures.json.
    Check.Throws<InvalidDataException>(() =>
        PeopleCatalog.Read(settlementsJson, rolesJson, culturesJson.Replace("\"slate-blue\"", "\"neon-pink\""), looksJson, schedulesJson, culture),
        "cultures referencing unknown palette must fail");

    // Reject missing 'child' band in roles.json.
    Check.Throws<InvalidDataException>(() =>
        PeopleCatalog.Read(settlementsJson, rolesJson.Replace("\"child\",\n    \"youngAdult\"", "\"youngAdult\""), culturesJson, looksJson, schedulesJson, culture),
        "roles missing child age band must fail");

    // Reject invalid hex colour in looks.json.
    Check.Throws<InvalidDataException>(() =>
        PeopleCatalog.Read(settlementsJson, rolesJson, culturesJson, looksJson.Replace("#4c6278", "not-a-color"), schedulesJson, culture),
        "looks with invalid hex colour must fail");

    // Reject role referencing an unknown lookProfile in looks.json (#11727 R11727-2).
    Check.Throws<InvalidDataException>(() =>
        PeopleCatalog.Read(settlementsJson, rolesJson.Replace("\"townsman-scholar\"", "\"no-such-look-profile\""), culturesJson, looksJson, schedulesJson, culture),
        "roles referencing unknown lookProfile must fail");

    // Reject role referencing an unknown schedule profile in schedules.json.
    Check.Throws<InvalidDataException>(() =>
        PeopleCatalog.Read(settlementsJson, rolesJson.Replace("\"shopkeeper\"", "\"no-such-schedule\""), culturesJson, looksJson, schedulesJson, culture),
        "roles referencing unknown scheduleId must fail");

    // Reject malformed schedule block with equal start and end minutes.
    Check.Throws<InvalidDataException>(() =>
        PeopleCatalog.Read(settlementsJson, rolesJson, culturesJson, looksJson, schedulesJson.Replace("\"startMinute\": 390, \"endMinute\": 450", "\"startMinute\": 390, \"endMinute\": 390"), culture),
        "schedule block with zero-length window must fail");

    // Reject out-of-range continuous weather threshold.
    Check.Throws<InvalidDataException>(() =>
        PeopleCatalog.Read(settlementsJson, rolesJson, culturesJson, looksJson, schedulesJson.Replace("\"shelterRainThreshold\": 0.45", "\"shelterRainThreshold\": 1.5"), culture),
        "schedule with out-of-range shelterRainThreshold must fail");
});

Check.Section("lazy town resolution is deterministic and covers every walkable settlement kind", () =>
{
    Settlement[] sample =
    [
        Seated("Port Lee", SettlementKind.Port, -183_800, 133_400, capital: true, farmed: false),
        Seated("Stonebridge", SettlementKind.Town, -122_780, 110_810, farmed: true),
        Seated("Cedar Run", SettlementKind.Village, -90_000, 75_000, farmed: true),
        Seated("Clover Hill", SettlementKind.Hamlet, -75_000, 62_000, farmed: true),
        Seated("Long Acre", SettlementKind.Farmstead, -72_000, 60_000, farmed: true),
        Seated("Cairn Post", SettlementKind.TradingPost, 45_000, -15_000, farmed: false, inland: true),
    ];

    foreach (Settlement settlement in sample)
    {
        TownSite site = TownSite.For(settlement, towns, Flat)
            ?? throw new InvalidOperationException($"Expected laid town plan for {settlement.Key}.");
        TownRoster first = TownPopulation.Resolve(TestWorldSeed, site, towns, $"valley:{settlement.Name}", culture, people);
        TownRoster second = TownPopulation.Resolve(TestWorldSeed, site, towns, $"valley:{settlement.Name}", culture, people);

        Check.That(first.People.Count > 0, $"{settlement.Key} should have at least one resident");
        Check.That(first.Households.Count > 0, $"{settlement.Key} should have at least one household");
        Check.That(first.People.Count == second.People.Count, $"{settlement.Key} resolution must be deterministic");
        Check.That(first.People.Select(p => p.Id).Distinct().Count() == first.People.Count, $"{settlement.Key} PersonIds must be unique");
        foreach (IGrouping<string, PersonRecord> house in first.People.GroupBy(p => p.HouseholdId))
            Check.That(house.Select(p => p.GivenName).Distinct(StringComparer.OrdinalIgnoreCase).Count() == house.Count(),
                $"{settlement.Key} household {house.Key} must not repeat given names");

        for (int i = 0; i < first.People.Count; i++)
        {
            PersonRecord a = first.People[i], b = second.People[i];
            Check.That(a.Id == b.Id && a.FullName == b.FullName && a.RoleId == b.RoleId && a.Look.ProfileId == b.Look.ProfileId
                && a.RecipeSeed == b.RecipeSeed, $"repeated resolution for {settlement.Key} must match exactly");
            bool child = a.AgeBand == PersonAgeBand.Child;
            Check.Equal(child, a.SlotKey.Contains("/child/"), "only separate child slots get child looks");
            if (child)
            {
                Check.That(a.Work == null && a.RoleId == ChildBand.Role && a.HouseholdKind == HouseholdKind.Family,
                    "children belong to households and cannot take an adult post");
                Check.That(a.Look.Childhood != null && a.Look.Childhood == b.Look.Childhood, "stable child band");
            }
            Check.That(people.Roles[a.RoleId].Placed, $"assigned role '{a.RoleId}' must be marked placed=true");
            Check.That(first.Find(a.Id) == a, "Find(PersonId) must locate resident");
        }
    }

    // TradingPost has no house slot — must still populate live-in traders in its trading house.
    TownSite postSite = TownSite.For(Seated("Shard Post", SettlementKind.TradingPost, 60_000, 10_000, farmed: false, inland: true), towns, Flat)!;
    TownRoster postRoster = TownPopulation.Resolve(TestWorldSeed, postSite, towns, "valley:frontier", culture, people);
    Check.That(postRoster.People.Count >= 1 && postRoster.People.Any(p => p.RoleId is "trader" or "provisioner"),
        "TradingPost without house slots must populate live-in trader/provisioner");
});

Check.Section("exported plan reconstruction preserves river-town mills and matches game roster identically (#11637)", () =>
{
    Settlement riverTown = new("Alder Reach", SettlementKind.Town, -109_078, 138_607, 0, SettlementReason.Confluence, 1)
    {
        Farmed = true,
        Walked = true,
        Ground = TownGround.Stood(SettlementKind.Town, "town:Alder Reach", -109_078, 138_607, -0.4423, -0.8969, 8) with
        {
            Inland = false,
            WheelWater = ulong.MaxValue,
        },
    };
    TownSite gameSite = TownSite.For(riverTown, towns, Flat)
        ?? throw new InvalidOperationException("Expected laid plan for river town Alder Reach.");
    Check.That(gameSite.Plan.All().Any(c => TownPlanner.Mill(towns.Variants[c.Cell.Variant])),
        "river town with measured WheelWater must lay a mill block");

    const string Valley = "reach:-109000:138000";
    TownRoster gameRoster = TownPopulation.Resolve(TestWorldSeed, gameSite, towns, Valley, culture, people);
    Check.That(gameRoster.WorkPosts.Any(w => w.RoleId == "millwright"),
        "river town game roster must include a millwright workpost");

    // Simulate golden-seed preview where WheelWater is not persisted (0): replanning drops the mill,
    // while FromCells over the exported cells preserves the exact plan and resolves the exact same roster.
    Settlement unmeasured = riverTown with { Ground = riverTown.Ground with { WheelWater = 0 } };
    TownPlan replanned = TownPlanner.For(unmeasured, towns)
        ?? throw new InvalidOperationException("Expected fallback plan without WheelWater.");
    Check.That(!replanned.All().Any(c => TownPlanner.Mill(towns.Variants[c.Cell.Variant])),
        "replanning without WheelWater drops the mill");

    TownPlan exported = TownPlanner.FromCells(unmeasured, towns, gameSite.Plan.Source, gameSite.Plan.Columns, gameSite.Plan.Rows,
        gameSite.Plan.Cells, gameSite.Plan.Arrival)
        ?? throw new InvalidOperationException("FromCells must reconstruct exported river-town plan.");
    Check.Equal(gameSite.Plan.Describe, exported.Describe, "reconstructed plan description must match game plan");
    Check.Equal(gameSite.Plan.ArrivalColumn, exported.ArrivalColumn, "reconstructed arrival column must match game plan");
    Check.Equal(gameSite.Plan.Fills.Count, exported.Fills.Count, "reconstructed fill count must match game plan");
    foreach (KeyValuePair<(int Column, int Row, string Slot), string> fill in gameSite.Plan.Fills)
        Check.Equal(fill.Value, exported.Fills[fill.Key], $"reconstructed fill at {fill.Key} must match game plan");

    TownRoster previewRoster = TownPopulation.Resolve(TestWorldSeed, unmeasured, exported, towns, Valley, culture, people);
    Check.Equal(gameRoster.People.Count, previewRoster.People.Count, "preview and game people count must match");
    Check.Equal(gameRoster.Households.Count, previewRoster.Households.Count, "preview and game household count must match");
    Check.Equal(gameRoster.WorkPosts.Count, previewRoster.WorkPosts.Count, "preview and game workpost count must match");
    Check.That(previewRoster.WorkPosts.Any(w => w.RoleId == "millwright"),
        "preview roster must preserve the millwright workpost");

    for (int i = 0; i < gameRoster.People.Count; i++)
    {
        PersonRecord a = gameRoster.People[i], b = previewRoster.People[i];
        Check.That(a.Id == b.Id && a.SlotKey == b.SlotKey && a.FullName == b.FullName && a.RoleId == b.RoleId
            && a.ScheduleId == b.ScheduleId && a.Home.Key == b.Home.Key && a.Work?.Key == b.Work?.Key
            && a.Look.ProfileId == b.Look.ProfileId && a.Look.PaletteId == b.Look.PaletteId
            && a.Look.AccentColour == b.Look.AccentColour && a.RecipeSeed == b.RecipeSeed,
            $"preview resident #{i} ({b.FullName}) must match game resident ({a.FullName}) identically");
    }
});

Check.Section("valley shading drives household composition decoupled from religion, with cosmopolitan ports (#11726)", () =>
{
    // Find valleys whose deterministic geographic primary shading is english, french, and spanish.
    string? englishValley = null, frenchValley = null, spanishValley = null;
    for (int v = 0; v < 500 && (englishValley is null || frenchValley is null || spanishValley is null); v++)
    {
        string valley = $"reach:{v * 1000}:0";
        string primary = ValleyRegion.PrimaryShading(valley, ValleyGeography.River | ValleyGeography.Wet);
        if (englishValley is null && primary == "english") englishValley = valley;
        if (frenchValley is null && primary == "french") frenchValley = valley;
        if (spanishValley is null && primary == "spanish") spanishValley = valley;
    }

    Check.That(englishValley is not null && frenchValley is not null && spanishValley is not null,
        "expected deterministic valleys with english, french, and spanish primary shadings");

    TownSite villageSite = TownSite.For(Seated("Birch Glen", SettlementKind.Village, -40_000, 20_000, farmed: true), towns, Flat)!;
    TownRoster spanishRoster = TownPopulation.Resolve(TestWorldSeed, villageSite, towns, spanishValley!, culture, people, ValleyGeography.Dry);
    TownRoster frenchRoster = TownPopulation.Resolve(TestWorldSeed, villageSite, towns, frenchValley!, culture, people, ValleyGeography.River | ValleyGeography.Wet);

    int spanishCount = spanishRoster.People.Count(p => p.Shading == "spanish");
    int frenchCount = frenchRoster.People.Count(p => p.Shading == "french");
    Check.Equal("spanish", spanishRoster.ValleyShading, "roster exposes valley primary shading");
    Check.Equal("french", frenchRoster.ValleyShading, "french valley roster exposes french primary shading");
    Check.That(spanishCount > spanishRoster.People.Count / 2, $"village in a spanish-shaded valley should have a spanish majority ({spanishCount}/{spanishRoster.People.Count})");
    Check.That(frenchCount > frenchRoster.People.Count / 2, $"village in a french-shaded valley should have a french majority ({frenchCount}/{frenchRoster.People.Count})");
    Check.That(spanishRoster.People.Select(p => p.FullName).SequenceEqual(frenchRoster.People.Select(p => p.FullName)) == false,
        "different valley shadings must change resolved resident names/cultural composition");

    // Editing people/cultures.json mixedWeights adjusts cosmopolitan draws without changing any valley's primary shading (#11726 R11726-3).
    // Verify specifically on a wet river valley near the English/French boundary (seed 19 Saint-Luc: reach:-31500:217000, draw ~0.6014).
    const string SaintLucValley = "reach:-31500:217000";
    ValleyGeography saintLucGeo = ValleyGeography.Wet | ValleyGeography.River | ValleyGeography.Coastal;
    Check.Equal("french", ValleyRegion.PrimaryShading(SaintLucValley, saintLucGeo), "Saint-Luc's wet river valley is authoritatively french");
    string editedCulturesJson = content.ReadText(PeopleCatalog.CulturesFile)
        .Replace("\"english\": 0.62", "\"english\": 0.67")
        .Replace("\"french\": 0.22", "\"french\": 0.19")
        .Replace("\"spanish\": 0.16", "\"spanish\": 0.14");
    PeopleCatalog editedPeople = PeopleCatalog.Read(
        content.ReadText(PeopleCatalog.SettlementsFile),
        content.ReadText(PeopleCatalog.RolesFile),
        editedCulturesJson,
        content.ReadText(PeopleCatalog.LooksFile),
        content.ReadText(PeopleCatalog.SchedulesFile),
        culture);
    TownRoster saintLucEdited = TownPopulation.Resolve(TestWorldSeed, villageSite, towns, SaintLucValley, culture, editedPeople, saintLucGeo);
    Check.Equal("french", saintLucEdited.ValleyShading, "editing mixedWeights must not flip Saint-Luc's authoritative valley primary shading");
    Check.That(saintLucEdited.People.Count(p => p.Shading == "french") > saintLucEdited.People.Count / 2,
        "anchored village households in Saint-Luc's valley stay french-majority after editing cosmopolitan mixedWeights");

    // Cosmopolitan capital port: mixes english, french, and spanish households regardless of Lee-wide traditions.
    TownSite capitalSite = TownSite.For(Seated("Port Lee", SettlementKind.Port, -183_800, 133_400, capital: true, farmed: false), towns, Flat)!;
    TownRoster capitalRoster = TownPopulation.Resolve(TestWorldSeed, capitalSite, towns, frenchValley!, culture, people, ValleyGeography.Coastal | ValleyGeography.Keld | ValleyGeography.Wet);
    Check.That(capitalRoster.People.Any(p => p.Shading == "english")
        && capitalRoster.People.Any(p => p.Shading == "french")
        && capitalRoster.People.Any(p => p.Shading == "spanish"),
        "capital port must mix english, french, and spanish households cosmopolitically");

    // Decoupling from religion (banquet approach): across several settlements, households with the same Lee-wide
    // tradition (e.g. providence-chapels, whose tradition.Shading is 'english') include non-english households,
    // and households are never hard-locked to tradition.Shading.
    List<HouseholdRecord> sampleHouseholds = [.. capitalRoster.Households];
    for (int i = 0; i < 12; i++)
    {
        Settlement town = Seated($"Town {i}", SettlementKind.Town, -100_000 + (i * 5000), 80_000, farmed: true);
        if (TownSite.For(town, towns, Flat) is TownSite ts)
            sampleHouseholds.AddRange(TownPopulation.Resolve(TestWorldSeed, ts, towns, i % 2 == 0 ? spanishValley! : frenchValley!, culture, people, ValleyGeography.River).Households);
    }

    Check.That(sampleHouseholds.Any(h => h.TraditionId == "providence-chapels" && h.Shading != "english"),
        "french and spanish households may keep providence-chapels under the banquet approach (not hard-locked to tradition.Shading)");
    Check.That(sampleHouseholds.GroupBy(h => h.TraditionId).Any(g => g.Select(h => h.Shading).Distinct().Count() >= 2),
        "a single tradition is shared across households of different cultural shadings");
});

Check.Section("block swaps (#11407) preserve existing residents' PersonIds and adult/child slot keys stay disjoint", () =>
{
    // Verify adult slot key vs child slot key never collide.
    PersonId adult0 = TownPopulation.TownSlotId("town:Port Lee", TownPopulation.AdultSlotKey(1, 0, "house-north", 0));
    PersonId child0 = TownPopulation.TownSlotId("town:Port Lee", TownPopulation.ChildSlotKey(1, 0, "house-north", 0));
    Check.That(adult0 != child0, "adult and child slot keys must hash to distinct PersonIds");

    // Take a town with a house-lot block (or swap a houses block to its -lot variant) and verify surviving houses keep identical IDs/names.
    Settlement townSettlement = Seated("Alder Reach", SettlementKind.Town, -50_000, 35_000, farmed: true);
    TownSite baseSite = TownSite.For(townSettlement, towns, Flat)!;
    (int Column, int Row, PlanCell Cell, string SwapTo)? target = null;
    foreach ((int col, int row, PlanCell cell) in baseSite.Plan.All())
    {
        if (!towns.SwapGroups.TryGetValue(cell.Variant, out string[]? alternatives) || alternatives is null) continue;
        string? swapVariant = alternatives.FirstOrDefault(v =>
            towns.Variants[v].Buildings.Count(b => b.Type == "house") != towns.Variants[cell.Variant].Buildings.Count(b => b.Type == "house"));
        if (swapVariant is not null)
        {
            target = (col, row, cell, swapVariant);
            break;
        }
    }

    Check.That(target is not null, "expected at least one swappable houses/houses-lot cell in a river town");
    (int sCol, int sRow, _, string swappedVariant) = target!.Value;
    TownSite swappedSite = TownSite.For(townSettlement, towns, Flat, swaps: [new TownSwap(sCol, sRow, swappedVariant, 10)])!;

    TownRoster before = TownPopulation.Resolve(TestWorldSeed, baseSite, towns, "valley:alder", culture, people);
    TownRoster after = TownPopulation.Resolve(TestWorldSeed, swappedSite, towns, "valley:alder", culture, people);

    Check.That(before.People.Count != after.People.Count, "swapping between houses and houses-lot should add or remove the lot's residents");

    // Every resident whose home building still exists after the swap keeps the exact same PersonId, surname, given name, gender, age and recipe seed.
    HashSet<string> sharedHomeKeys = before.Households.Select(h => h.Home.Key).Intersect(after.Households.Select(h => h.Home.Key), StringComparer.Ordinal).ToHashSet(StringComparer.Ordinal);
    Check.That(sharedHomeKeys.Count > 0, "expected surviving houses after single-cell swap");
    foreach (PersonRecord pBefore in before.People.Where(p => sharedHomeKeys.Contains(p.Home.Key)))
    {
        PersonRecord? pAfter = after.Find(pBefore.Id);
        Check.That(pAfter is not null, $"surviving resident {pBefore.FullName} ({pBefore.SlotKey}) must keep PersonId across block swap");
        Check.That(pAfter!.FullName == pBefore.FullName && pAfter.Gender == pBefore.Gender
            && pAfter.AgeBand == pBefore.AgeBand && pAfter.RecipeSeed == pBefore.RecipeSeed,
            $"surviving resident {pBefore.FullName} must keep identity & recipe seed across block swap");
    }
});

Check.Section("WorldNotable contract builds stable notable IDs without requiring a fixed settlement key", () =>
{
    PersonId id = TownPopulation.NotablePersonId("port-lee-reckoner-chief");
    WorldNotable notable = new(
        "port-lee-reckoner-chief",
        id,
        "Gideon",
        "Caldwell",
        PersonGender.Male,
        PersonAgeBand.MiddleAged,
        "reckoner",
        "scholar",
        "english",
        "steady-glass",
        SettlementKind.Port,
        HomeSettlementKey: null,
        people.Roles["reckoner"].Placed
            ? new PersonLookSpec("townsman-scholar", "wy-town-official", people.Looks.SkinMode, people.Looks.IrisPx,
                1.78, 0.56, 0.35, 0.25, "#ddb496", "#3b2a1e", "#4d6a7a", "charcoal", "#35393e",
                new Dictionary<string, string>(), ["dark-coat"])
            : throw new InvalidOperationException("reckoner should be placed (#11727)"),
        TownPopulation.NonZeroHash("notable|port-lee-reckoner-chief"));

    Check.That(notable.Id == TownPopulation.NotablePersonId("port-lee-reckoner-chief") && notable.FullName == "Gideon Caldwell",
        "WorldNotable contract should produce stable ID and full name");
});

static bool IsFiniteAnchor(TownAnchor anchor) =>
    double.IsFinite(anchor.WorldPos.X) && double.IsFinite(anchor.WorldPos.Y) && double.IsFinite(anchor.WorldPos.Z)
    && float.IsFinite(anchor.YawRadians);

Check.Section("TownAnchors extracts valid doorway, counter, workpost, market, quay, garden, street, and shrine anchors (#11639)", () =>
{
    Settlement[] sample =
    [
        Seated("Port Lee", SettlementKind.Port, -183_800, 133_400, capital: true, farmed: false),
        Seated("Stonebridge", SettlementKind.Town, -122_780, 110_810, farmed: true),
        Seated("Cedar Run", SettlementKind.Village, -90_000, 75_000, farmed: true),
        Seated("Clover Hill", SettlementKind.Hamlet, -75_000, 62_000, farmed: true),
        Seated("Long Acre", SettlementKind.Farmstead, -72_000, 60_000, farmed: true),
        Seated("Cairn Post", SettlementKind.TradingPost, 45_000, -15_000, farmed: false, inland: true),
    ];

    foreach (Settlement settlement in sample)
    {
        TownSite site = TownSite.For(settlement, towns, Flat)!;
        TownRoster roster = TownPopulation.Resolve(TestWorldSeed, site, towns, $"valley:{settlement.Name}", culture, people);
        TownAnchorSet anchors = TownAnchors.Build(site, towns);

        Check.That(anchors.All.Count > 0 && anchors.All.All(IsFiniteAnchor), $"{settlement.Key} anchors must be non-empty and finite");
        Check.That(anchors.ByKind(TownAnchorKind.StreetStroll).Count > 0, $"{settlement.Key} must have at least one StreetStroll anchor");
        Check.That(anchors.ByKind(TownAnchorKind.Shrine).Count > 0, $"{settlement.Key} must have a Shrine anchor");
        Check.That(anchors.ByKind(TownAnchorKind.HomeDoor).Count > 0, $"{settlement.Key} must have at least one HomeDoor anchor");

        foreach (PersonRecord person in roster.People)
        {
            TownAnchor homeDoor = anchors.HomeDoorFor(person.Home);
            Check.That(IsFiniteAnchor(homeDoor) && homeDoor.Kind == TownAnchorKind.HomeDoor,
                $"{settlement.Key} resident {person.FullName} must resolve a real HomeDoor anchor");

            if (person.Work is not null)
            {
                TownAnchor? workAnchor = anchors.WorkAnchorFor(person.Work, person.Id.Value);
                Check.That(workAnchor is not null && IsFiniteAnchor(workAnchor),
                    $"{settlement.Key} resident {person.FullName} work ref '{person.Work.Key}' must resolve a valid anchor");
            }
        }
    }

    // Port Lee should have counters (marked Covered), inn doors, quays, and market spots.
    TownSite portSite = TownSite.For(sample[0], towns, Flat)!;
    TownAnchorSet portAnchors = TownAnchors.Build(portSite, towns);
    Check.That(portAnchors.ByKind(TownAnchorKind.Counter).Count > 0 && portAnchors.ByKind(TownAnchorKind.Counter).All(a => a.Covered),
        "Port Lee counters must be marked Covered");
    Check.That(portAnchors.ByKind(TownAnchorKind.InnDoor).Count > 0, "Port Lee must expose InnDoor anchors");
    Check.That(portAnchors.ByKind(TownAnchorKind.Quay).Count > 0, "Port Lee must expose Quay anchors");
});

Check.Section("PeopleSchedulePolicy resolves time-of-day rhythms purely and deterministically (#11639)", () =>
{
    TownSite portSite = TownSite.For(Seated("Port Lee", SettlementKind.Port, -183_800, 133_400, capital: true, farmed: false), towns, Flat)!;
    TownRoster roster = TownPopulation.Resolve(TestWorldSeed, portSite, towns, "valley:Port Lee", culture, people);
    TownAnchorSet anchors = TownAnchors.Build(portSite, towns);

    WorldTime night = new(Day: 3, DayFraction: 2.0 / 24.0);
    WorldTime morning = new(Day: 3, DayFraction: 10.0 / 24.0);
    WorldTime evening = new(Day: 3, DayFraction: 19.5 / 24.0);

    IReadOnlyList<ScheduledActivity> atNight = PeopleSchedulePolicy.EvaluateTown(
        roster, anchors, people, night, EnvironmentChannels.Clear, PeopleShelterElapsed.Settled);
    IReadOnlyList<ScheduledActivity> atMorning = PeopleSchedulePolicy.EvaluateTown(
        roster, anchors, people, morning, EnvironmentChannels.Clear, PeopleShelterElapsed.Settled);
    IReadOnlyList<ScheduledActivity> atEvening = PeopleSchedulePolicy.EvaluateTown(
        roster, anchors, people, evening, EnvironmentChannels.Clear, PeopleShelterElapsed.Settled);

    // Night (02:00): every resident is sleeping indoors off-stage behind their HomeDoor.
    Check.Equal(roster.People.Count, atNight.Count, "night evaluation covers every resident");
    Check.That(atNight.All(a => a.Presence == PersonPresenceMode.IndoorsOffStage && a.Activity == "sleep" && a.DoorAnchor.Kind == TownAnchorKind.HomeDoor),
        "at 02:00 all residents should be IndoorsOffStage sleeping behind their HomeDoor");

    // Midday clear (10:00): strong outdoor presence across workposts, counters, market, and streets.
    int morningOutdoors = atMorning.Count(a => a.Presence == PersonPresenceMode.Outdoors);
    Check.That(morningOutdoors >= roster.People.Count / 2, "at 10:00 clear weather most residents should be outdoors");
    Check.That(atMorning.Any(a => a.Presence == PersonPresenceMode.Outdoors && a.Anchor.Kind == TownAnchorKind.Counter),
        "at 10:00 counter keepers should stand at Covered Counter anchors");

    // Evening (19:30): inn doors host evening social crowd up to inn capacity, remainder stay home indoors or work inn.
    int innCap = anchors.ByKind(TownAnchorKind.InnDoor).Count * people.Schedules.InnCapacity;
    int eveningInnCount = atEvening.Count(a => a.Anchor.Kind == TownAnchorKind.InnDoor);
    Check.That(eveningInnCount > 0 && eveningInnCount <= innCap,
        $"evening inn crowd ({eveningInnCount}) must be positive and within inn capacity ({innCap})");

    // Pure time-jump determinism: jumping forward and back yields identical placements.
    IReadOnlyList<ScheduledActivity> atMorningAgain = PeopleSchedulePolicy.EvaluateTown(
        roster, anchors, people, morning, EnvironmentChannels.Clear, PeopleShelterElapsed.Settled);
    Check.That(atMorning.SequenceEqual(atMorningAgain), "analytical schedule evaluation must be purely deterministic across time jumps");
});

Check.Section("PeopleSchedulePolicy reads continuous EnvironmentChannels with staggered shelter onset (#11639)", () =>
{
    TownSite portSite = TownSite.For(Seated("Port Lee", SettlementKind.Port, -183_800, 133_400, capital: true, farmed: false), towns, Flat)!;
    TownRoster roster = TownPopulation.Resolve(TestWorldSeed, portSite, towns, "valley:Port Lee", culture, people);
    TownAnchorSet anchors = TownAnchors.Build(portSite, towns);

    WorldTime midday = new(Day: 4, DayFraction: 10.0 / 24.0);
    EnvironmentChannels clear = EnvironmentChannels.Clear;
    EnvironmentChannels lightRain = new(Precipitation: 0.30, Cloud: 0.65, Wind: 0.20, Cold: 0.25, Murk: 0.10, Arcane: 0);
    EnvironmentChannels heavyRain = new(Precipitation: 0.75, Cloud: 0.90, Wind: 0.45, Cold: 0.35, Murk: 0.25, Arcane: 0);
    EnvironmentChannels bitterCold = new(Precipitation: 0.0, Cloud: 0.40, Wind: 0.30, Cold: 0.85, Murk: 0.05, Arcane: 0);

    IReadOnlyList<ScheduledActivity> inClear = PeopleSchedulePolicy.EvaluateTown(
        roster, anchors, people, midday, clear, PeopleShelterElapsed.Settled);
    IReadOnlyList<ScheduledActivity> inLightRain = PeopleSchedulePolicy.EvaluateTown(
        roster, anchors, people, midday, lightRain, PeopleShelterElapsed.Settled);
    IReadOnlyList<ScheduledActivity> inHeavyRain = PeopleSchedulePolicy.EvaluateTown(
        roster, anchors, people, midday, heavyRain, PeopleShelterElapsed.Settled);
    IReadOnlyList<ScheduledActivity> inBitterCold = PeopleSchedulePolicy.EvaluateTown(
        roster, anchors, people, midday, bitterCold, PeopleShelterElapsed.Settled);

    // Light rain (0.30): sensitive profiles (0.25 threshold) shelter, while hardy day-labour (0.55) and covered counters stay out.
    int lightRainSheltered = inLightRain.Count(a => a.Activity == "shelter");
    int clearOutdoors = inClear.Count(a => a.Presence == PersonPresenceMode.Outdoors);
    int lightRainOutdoors = inLightRain.Count(a => a.Presence == PersonPresenceMode.Outdoors);
    Check.That(lightRainSheltered > 0 && lightRainOutdoors > 0 && lightRainOutdoors < clearOutdoors,
        "light rain (0.30) must shelter sensitive townsfolk while leaving hardy/covered workers outdoors");
    Check.That(inLightRain.Any(a => a.Presence == PersonPresenceMode.Outdoors && a.Anchor.Covered),
        "covered counter workers should stay outdoors in light rain");
    Check.That(inLightRain.Any(a => a.Presence == PersonPresenceMode.Outdoors && a.ScheduleId == "day-labour"),
        "hardy day-labourers (threshold 0.55) should stay outdoors in light rain (0.30)");

    // Heavy rain (0.75) and bitter cold (0.85): nearly all shelter-eligible outdoor townsfolk move indoors.
    int heavyRainOutdoors = inHeavyRain.Count(a => a.Presence == PersonPresenceMode.Outdoors);
    int bitterColdOutdoors = inBitterCold.Count(a => a.Presence == PersonPresenceMode.Outdoors);
    Check.That(heavyRainOutdoors < lightRainOutdoors, "heavy rain (0.75) must shelter more residents than light rain");
    Check.That(bitterColdOutdoors < clearOutdoors, "bitter cold (0.85) must shelter outdoor residents without needing rain");

    // Staggered shelter clock: live transition from clear -> light rain lingers during first minute, then settles by 15 minutes.
    PeopleWeatherShelterClock clock = new();
    PeopleShelterElapsed atClear = clock.Observe(clear, midday);
    Check.Equal(0, atClear.RainElapsedMinutes, "clear weather has 0 elapsed rain minutes");

    WorldTime rainStart = new(Day: 4, DayFraction: 10.0 / 24.0);
    PeopleShelterElapsed atOnset = clock.Observe(lightRain, rainStart);
    Check.Equal(0, atOnset.RainElapsedMinutes, "first minute of rain starts elapsed timer at 0");

    WorldTime oneMinuteLater = new(Day: 4, DayFraction: (601.0) / 1440.0);
    PeopleShelterElapsed atOneMin = clock.Observe(lightRain, oneMinuteLater);
    Check.Equal(1, atOneMin.RainElapsedMinutes, "1 minute into rain reports elapsed=1");

    IReadOnlyList<ScheduledActivity> atOnsetEval = PeopleSchedulePolicy.EvaluateTown(
        roster, anchors, people, oneMinuteLater, lightRain, atOneMin);
    Check.That(atOnsetEval.Any(a => a.Reason.EndsWith("-weather-linger", StringComparison.Ordinal)),
        "at 1 minute after rain onset, sensitive residents should linger before their 2..10m delay elapses");
    Check.Equal(0, atOnsetEval.Count(a => a.Activity == "shelter"),
        "no resident should shelter before the minimum 2-minute shelter delay");

    WorldTime fifteenMinutesLater = new(Day: 4, DayFraction: (615.0) / 1440.0);
    PeopleShelterElapsed atFifteenMin = clock.Observe(lightRain, fifteenMinutesLater);
    Check.Equal(15, atFifteenMin.RainElapsedMinutes, "15 minutes into rain reports elapsed=15");
    IReadOnlyList<ScheduledActivity> atFifteenEval = PeopleSchedulePolicy.EvaluateTown(
        roster, anchors, people, fifteenMinutesLater, lightRain, atFifteenMin);
    Check.That(atFifteenEval.Count(a => a.Activity == "shelter") > 0,
        "after 15 minutes of rain, sensitive residents have sheltered indoors");

    // Fresh clock observed directly in rain settles immediately (e.g. loading save or entering town during rain).
    PeopleWeatherShelterClock loadInRain = new();
    PeopleShelterElapsed settledOnLoad = loadInRain.Observe(lightRain, midday);
    Check.Equal(int.MaxValue, settledOnLoad.RainElapsedMinutes, "initial observation during rain settles immediately");
});

Check.Section("PeopleSchedulePolicy enforces inn capacity overflow (#11639)", () =>
{
    TownSite portSite = TownSite.For(Seated("Port Lee", SettlementKind.Port, -183_800, 133_400, capital: true, farmed: false), towns, Flat)!;
    TownRoster roster = TownPopulation.Resolve(TestWorldSeed, portSite, towns, "valley:Port Lee", culture, people);
    TownAnchorSet anchors = TownAnchors.Build(portSite, towns);

    WorldTime evening = new(Day: 5, DayFraction: 19.5 / 24.0);
    EnvironmentChannels heavyStorm = new(Precipitation: 0.80, Cloud: 0.95, Wind: 0.75, Cold: 0.75, Murk: 0.30, Arcane: 0);

    // Verify storm shelter and evening inn capacity both respect the per-inn cap and overflow cleanly to home indoors.
    IReadOnlyList<ScheduledActivity> stormActs = PeopleSchedulePolicy.EvaluateTown(
        roster, anchors, people, new WorldTime(Day: 5, DayFraction: 10.0 / 24.0), heavyStorm, PeopleShelterElapsed.Settled);
    int innCap = anchors.ByKind(TownAnchorKind.InnDoor).Count * people.Schedules.InnCapacity;
    Check.That(stormActs.Count(a => a.Anchor.Kind == TownAnchorKind.InnDoor) <= innCap,
        "storm inn shelter crowd must not exceed innCapacity");

    // With innCapacity artificially lowered to 1, verify overflow redirects excess inn visitors back to HomeDoor.
    PeopleCatalog tightInnCatalog = PeopleCatalog.Read(
        content.ReadText(PeopleCatalog.SettlementsFile),
        content.ReadText(PeopleCatalog.RolesFile),
        content.ReadText(PeopleCatalog.CulturesFile),
        content.ReadText(PeopleCatalog.LooksFile),
        content.ReadText(PeopleCatalog.SchedulesFile).Replace("\"innCapacity\": 10", "\"innCapacity\": 1"),
        culture);
    IReadOnlyList<ScheduledActivity> tightEvening = PeopleSchedulePolicy.EvaluateTown(
        roster, anchors, tightInnCatalog, evening, EnvironmentChannels.Clear, PeopleShelterElapsed.Settled);
    int tightCap = anchors.ByKind(TownAnchorKind.InnDoor).Count;
    int tightInnCount = tightEvening.Count(a => a.Anchor.Kind == TownAnchorKind.InnDoor);
    Check.That(tightInnCount <= tightCap, "tight innCapacity=1 must be strictly enforced");
    Check.That(tightEvening.Any(a => a.Reason.EndsWith("-inn-overflow-home", StringComparison.Ordinal) && a.Presence == PersonPresenceMode.IndoorsOffStage && a.Anchor.Kind == TownAnchorKind.HomeDoor),
        "overflowing inn visitors must fall back cleanly to IndoorsOffStage behind their HomeDoor");
});

Check.Section("TownAnchors grounds doorway positions on building floor including rotated buildings (#11639)", () =>
{
    const double DrawnOffset = 0.5;
    Settlement alder = new("Alder Reach", SettlementKind.Town, -109_078, 138_607, 0, SettlementReason.Confluence, 1)
    {
        Farmed = true,
        Walked = true,
        Ground = TownGround.Stood(SettlementKind.Town, "town:Alder Reach", -109_078, 138_607, -0.4423, -0.8969, 8) with
        {
            Inland = false,
            WheelWater = ulong.MaxValue,
        },
    };
    TownSite alderSite = TownSite.For(alder, towns, Flat)!;
    TownAnchorSet anchors = TownAnchors.Build(alderSite, towns, drawnGroundOffset: DrawnOffset);
    IReadOnlyList<StoodPiece> stoodPieces = TownStanding.Pieces(alderSite, towns.Kit, DrawnOffset);

    int rotatedBuildingsChecked = 0;
    foreach ((int column, int row, PlanCell cell) in alderSite.Plan.All())
    {
        TownBlock block = towns.Variants[cell.Variant];
        double expectedFloorY = alderSite.Settlement.Ground.Grid.Level(column, row) + DrawnOffset;
        foreach (BlockBuilding building in block.Buildings)
        {
            if (building.Type == TownBlock.LotType) continue;
            if (!alderSite.Plan.Fills.TryGetValue((column, row, building.Slot), out string? fill) || !towns.Kit.TryGetValue(fill, out KitPiece? kit) || kit.Lot)
                continue;
            if (kit.Entrance is not Vector3 entrance) continue;

            if (building.Type is "house" or "service" or "shop")
            {
                PersonAnchorRef homeRef = new(column, row, building.Slot, "house.cottage", building.Type, fill, building.Service);
                TownAnchor door = anchors.HomeDoorFor(homeRef);
                Check.That(Math.Abs(door.WorldPos.Y - expectedFloorY) < 1e-4,
                    $"HomeDoor {door.Id} Y={door.WorldPos.Y:F3} must sit on building floor {expectedFloorY:F3} (not elevated +{entrance.Y:F1}m)");

                // Match TownStanding's exact rotated doorway ground projection piece.At(entrance with { Y = 0 }).
                StoodPiece? stood = stoodPieces.FirstOrDefault(p =>
                    p.Kit.Key == fill
                    && Math.Abs(p.Origin.X - alderSite.Frame.World(new(TownPlanner.InFrame(alderSite.Settlement.Ground, column, row, building.At).X, 0, TownPlanner.InFrame(alderSite.Settlement.Ground, column, row, building.At).Y)).X) < 1e-3
                    && Math.Abs(p.Origin.Z - alderSite.Frame.World(new(TownPlanner.InFrame(alderSite.Settlement.Ground, column, row, building.At).X, 0, TownPlanner.InFrame(alderSite.Settlement.Ground, column, row, building.At).Y)).Z) < 1e-3);
                Check.That(stood is not null, $"expected matching StoodPiece for {fill} at {column},{row}/{building.Slot}");
                if (stood is not null)
                {
                    (double ex, double ey, double ez) = stood.At(entrance with { Y = 0f });
                    Check.That(Math.Abs(door.WorldPos.X - ex) < 1e-3 && Math.Abs(door.WorldPos.Y - ey) < 1e-3 && Math.Abs(door.WorldPos.Z - ez) < 1e-3,
                        $"HomeDoor {door.Id} must match StoodPiece.At(entrance with Y=0) even when rotated (yaw={building.Yaw})");
                    if (Math.Abs(building.Yaw % 360f) > 0.1f) rotatedBuildingsChecked++;
                }
            }
        }
    }

    Check.That(rotatedBuildingsChecked > 0, "regression must cover at least one rotated building with non-zero yaw");
    foreach (TownAnchor anchor in anchors.ByKind(TownAnchorKind.InnDoor))
    {
        double expectedY = alderSite.Settlement.Ground.Grid.Level(anchor.Column, anchor.Row) + DrawnOffset;
        Check.That(Math.Abs(anchor.WorldPos.Y - expectedY) < 1e-4,
            $"InnDoor {anchor.Id} Y={anchor.WorldPos.Y:F3} must sit on building floor {expectedY:F3}");
    }
});

Check.Section("Multi-post buildings and EvaluateTown enforce zero duplicate outdoor occupancy (#11639)", () =>
{
    Settlement alder = new("Alder Reach", SettlementKind.Town, -109_078, 138_607, 0, SettlementReason.Confluence, 1)
    {
        Farmed = true,
        Walked = true,
        Ground = TownGround.Stood(SettlementKind.Town, "town:Alder Reach", -109_078, 138_607, -0.4423, -0.8969, 8) with
        {
            Inland = false,
            WheelWater = ulong.MaxValue,
        },
    };
    TownSite alderSite = TownSite.For(alder, towns, Flat)!;
    TownRoster alderRoster = TownPopulation.Resolve(TestWorldSeed, alderSite, towns, "reach:-109000:138000", culture, people);
    TownAnchorSet alderAnchors = TownAnchors.Build(alderSite, towns);

    // Verify multi-post buildings exist in Alder Reach (innkeeper + tavern-hands, or two millwrights) and resolve distinct work anchors.
    var multiPostGroups = alderRoster.People
        .Where(p => p.Work is not null && !p.Work.ContainerKey.StartsWith("block.", StringComparison.Ordinal))
        .GroupBy(p => TownAnchorSet.BaseBuildingKey(p.Work!), StringComparer.Ordinal)
        .Where(g => g.Count() >= 2)
        .ToList();
    Check.That(multiPostGroups.Count > 0, "Alder Reach must contain at least one multi-post building (inn or mill)");

    foreach (var group in multiPostGroups)
    {
        List<TownAnchor> workPositions = [.. group.Select(p => alderAnchors.WorkAnchorFor(p.Work, p.Id.Value)!)];
        for (int i = 0; i < workPositions.Count; i++)
            for (int j = i + 1; j < workPositions.Count; j++)
            {
                double dx = workPositions[i].WorldPos.X - workPositions[j].WorldPos.X;
                double dz = workPositions[i].WorldPos.Z - workPositions[j].WorldPos.Z;
                double dist = Math.Sqrt((dx * dx) + (dz * dz));
                Check.That(dist >= 0.85,
                    $"multi-post building {group.Key} posts {workPositions[i].Id} and {workPositions[j].Id} must be >= 0.85m apart (got {dist:F2}m)");
            }
    }

    // Across Alder Reach and Port Lee at clear 07:00, 10:00, 14:00, and 17:00, no two Outdoors residents may overlap.
    TownSite portSite = TownSite.For(Seated("Port Lee", SettlementKind.Port, -183_800, 133_400, capital: true, farmed: false), towns, Flat)!;
    TownRoster portRoster = TownPopulation.Resolve(TestWorldSeed, portSite, towns, "valley:Port Lee", culture, people);
    TownAnchorSet portAnchors = TownAnchors.Build(portSite, towns);

    foreach ((string label, TownRoster r, TownAnchorSet a) in new[] { ("Alder Reach", alderRoster, alderAnchors), ("Port Lee", portRoster, portAnchors) })
    {
        foreach (double hour in new[] { 7.0, 10.0, 14.0, 17.0 })
        {
            WorldTime t = new(Day: 3, DayFraction: hour / 24.0);
            IReadOnlyList<ScheduledActivity> acts = PeopleSchedulePolicy.EvaluateTown(
                r, a, people, t, EnvironmentChannels.Clear, PeopleShelterElapsed.Settled);
            ScheduledActivity[] outdoors = [.. acts.Where(x => x.Presence == PersonPresenceMode.Outdoors)];
            Check.That(outdoors.Length > 0, $"{label} at {hour:F0}:00 must have outdoor residents");

            for (int i = 0; i < outdoors.Length; i++)
                for (int j = i + 1; j < outdoors.Length; j++)
                {
                    double dx = outdoors[i].Anchor.WorldPos.X - outdoors[j].Anchor.WorldPos.X;
                    double dz = outdoors[i].Anchor.WorldPos.Z - outdoors[j].Anchor.WorldPos.Z;
                    double dist = Math.Sqrt((dx * dx) + (dz * dz));
                    Check.That(dist >= 0.85 - 1e-6,
                        $"{label} at {hour:F0}:00 outdoor residents {outdoors[i].PersonId.ShortHex} and {outdoors[j].PersonId.ShortHex} overlap ({dist:F2}m at {outdoors[i].Anchor.Id})");
                }
        }
    }
});

Check.Section("Light-rain elapsed time does not eliminate staggered onset when severe rain or bitter cold starts (#11639)", () =>
{
    TownSite portSite = TownSite.For(Seated("Port Lee", SettlementKind.Port, -183_800, 133_400, capital: true, farmed: false), towns, Flat)!;
    TownRoster roster = TownPopulation.Resolve(TestWorldSeed, portSite, towns, "valley:Port Lee", culture, people);
    TownAnchorSet anchors = TownAnchors.Build(portSite, towns);

    EnvironmentChannels clear = EnvironmentChannels.Clear;
    EnvironmentChannels lightRain = new(Precipitation: 0.30, Cloud: 0.65, Wind: 0.20, Cold: 0.25, Murk: 0.10, Arcane: 0);
    EnvironmentChannels heavyRain = new(Precipitation: 0.75, Cloud: 0.90, Wind: 0.45, Cold: 0.35, Murk: 0.25, Arcane: 0);
    EnvironmentChannels bitterColdWithLightRain = new(Precipitation: 0.30, Cloud: 0.65, Wind: 0.20, Cold: 0.85, Murk: 0.10, Arcane: 0);

    WorldTime AtMinute(int m) => new(Day: 4, DayFraction: m / 1440.0);

    // 1. Light rain (0.30) for 20 minutes -> severe rain (0.75) starts at minute 620.
    PeopleWeatherShelterClock rainToSevere = new();
    rainToSevere.Observe(clear, AtMinute(599));
    rainToSevere.Observe(lightRain, AtMinute(600));
    PeopleShelterElapsed afterLight = rainToSevere.Observe(lightRain, AtMinute(620));
    Check.Equal(20, afterLight.RainElapsedMinutes, "20 minutes of 0.30 light rain accumulates RainElapsedMinutes=20");
    Check.Equal(0, afterLight.SevereElapsedMinutes, "0.30 light rain must keep SevereElapsedMinutes=0");

    IReadOnlyList<ScheduledActivity> beforeSevere = PeopleSchedulePolicy.EvaluateTown(
        roster, anchors, people, AtMinute(620), lightRain, afterLight);
    HashSet<PersonId> unshelteredInLight = [.. beforeSevere
        .Where(a => a.Presence == PersonPresenceMode.Outdoors && a.ScheduleId is "shopkeeper" or "day-labour")
        .Select(a => a.PersonId)];
    HashSet<PersonId> shelteredInLight = [.. beforeSevere
        .Where(a => a.Activity == "shelter")
        .Select(a => a.PersonId)];
    Check.That(unshelteredInLight.Count >= 3, "expected shopkeeper/day-labour residents still outdoors during 0.30 light rain");
    Check.That(shelteredInLight.Count > 0, "expected sensitive residents already sheltered during 0.30 light rain");

    // Onset of 0.75 severe rain at minute 620: previously unsheltered shopkeeper/day-labour must linger, not instantly shelter.
    PeopleShelterElapsed atSevereStart = rainToSevere.Observe(heavyRain, AtMinute(620));
    Check.Equal(0, atSevereStart.SevereElapsedMinutes, "severe rain onset starts SevereElapsedMinutes at 0");
    IReadOnlyList<ScheduledActivity> evalSevereStart = PeopleSchedulePolicy.EvaluateTown(
        roster, anchors, people, AtMinute(620), heavyRain, atSevereStart);
    Dictionary<PersonId, ScheduledActivity> byIdStart = evalSevereStart.ToDictionary(a => a.PersonId);
    Check.That(unshelteredInLight.All(id => byIdStart[id].Presence == PersonPresenceMode.Outdoors && byIdStart[id].Reason.EndsWith("-weather-linger", StringComparison.Ordinal)),
        "previously unsheltered shopkeeper/day-labour must linger at severe rain onset despite 20m prior light rain");
    Check.That(shelteredInLight.All(id => byIdStart[id].Activity == "shelter"),
        "residents already sheltered in light rain must stay sheltered when severe rain starts");

    // Mid-window (5 minutes into severe rain): staggered transition (some newly sheltered, some still lingering).
    PeopleShelterElapsed atSevereMid = rainToSevere.Observe(heavyRain, AtMinute(625));
    IReadOnlyList<ScheduledActivity> evalSevereMid = PeopleSchedulePolicy.EvaluateTown(
        roster, anchors, people, AtMinute(625), heavyRain, atSevereMid);
    Dictionary<PersonId, ScheduledActivity> byIdMid = evalSevereMid.ToDictionary(a => a.PersonId);
    int newlyShelteredMid = unshelteredInLight.Count(id => byIdMid[id].Activity == "shelter");
    int stillLingeringMid = unshelteredInLight.Count(id => byIdMid[id].Presence == PersonPresenceMode.Outdoors);
    Check.That(newlyShelteredMid > 0 && stillLingeringMid > 0,
        $"5m into severe rain should show staggered sheltering (sheltered={newlyShelteredMid}, lingering={stillLingeringMid})");

    // Past max delay (15 minutes into severe rain): all previously unsheltered shopkeeper/day-labour have sheltered.
    PeopleShelterElapsed atSevereSettled = rainToSevere.Observe(heavyRain, AtMinute(635));
    IReadOnlyList<ScheduledActivity> evalSevereSettled = PeopleSchedulePolicy.EvaluateTown(
        roster, anchors, people, AtMinute(635), heavyRain, atSevereSettled);
    Dictionary<PersonId, ScheduledActivity> byIdSettled = evalSevereSettled.ToDictionary(a => a.PersonId);
    Check.That(unshelteredInLight.All(id => byIdSettled[id].Activity == "shelter"),
        "15m into severe rain all eligible shopkeeper/day-labour residents should have staggered indoors");

    // 2. Light rain (0.30) for 20 minutes -> bitter cold (0.85) starts at minute 620: stale rain timer must not bypass cold onset.
    PeopleWeatherShelterClock rainToCold = new();
    rainToCold.Observe(clear, AtMinute(599));
    rainToCold.Observe(lightRain, AtMinute(600));
    rainToCold.Observe(lightRain, AtMinute(620));
    PeopleShelterElapsed atColdStart = rainToCold.Observe(bitterColdWithLightRain, AtMinute(620));
    IReadOnlyList<ScheduledActivity> evalColdStart = PeopleSchedulePolicy.EvaluateTown(
        roster, anchors, people, AtMinute(620), bitterColdWithLightRain, atColdStart);
    Dictionary<PersonId, ScheduledActivity> byIdColdStart = evalColdStart.ToDictionary(a => a.PersonId);
    Check.That(unshelteredInLight.All(id => byIdColdStart[id].Presence == PersonPresenceMode.Outdoors && byIdColdStart[id].Reason.EndsWith("-weather-linger", StringComparison.Ordinal)),
        "prior light rain must not bypass staggered onset when bitter cold starts");

    PeopleShelterElapsed atColdSettled = rainToCold.Observe(bitterColdWithLightRain, AtMinute(635));
    IReadOnlyList<ScheduledActivity> evalColdSettled = PeopleSchedulePolicy.EvaluateTown(
        roster, anchors, people, AtMinute(635), bitterColdWithLightRain, atColdSettled);
    Dictionary<PersonId, ScheduledActivity> byIdColdSettled = evalColdSettled.ToDictionary(a => a.PersonId);
    Check.That(unshelteredInLight.All(id => byIdColdSettled[id].Activity == "shelter"),
        "15m into bitter cold all eligible residents should have sheltered");
});

static void UploadTownCollision(
    IEngineContext engine,
    SpatialSession session,
    TownSite site,
    TownContent townContent,
    ProductContent productContent,
    Vector3 originOffset,
    IReadOnlyList<TownSolid>? extraSolids = null)
{
    TownCollision townCollision = new(productContent);
    List<StaticMeshAsset> assets = [];
    List<Vector3> vertices = [];
    List<Triangle> triangles = [];
    List<StaticMeshInstance> instances = [];

    // Ground slab covering the entire town pad + margin, top face at PadHeight.
    const float PadThickness = 2f;
    float padHalf = (float)(site.Settlement.Ground.ReachMetres + 32.0);
    List<TownSolid> solids =
    [
        new TownSolid(TownCollision.Box, (site.Frame.X, PadHeight - (PadThickness * 0.5), site.Frame.Z), Quaternion.Identity,
            new Vector3(padHalf * 2f, PadThickness, padHalf * 2f)),
    ];

    foreach (StoodPiece piece in TownStanding.Pieces(site, townContent.Kit, 0))
        solids.Add(new TownSolid(piece.Kit.Mesh, piece.Origin, piece.Turn));
    foreach (StoodPiece edge in TownStanding.Edges(site, townContent.Kit, 0))
        solids.Add(new TownSolid(edge.Kit.Mesh, edge.Origin, edge.Turn));
    if (extraSolids is not null)
        solids.AddRange(extraSolids);

    townCollision.Add(solids, assets, vertices, triangles, instances);
    for (int i = 0; i < instances.Count; i++)
    {
        StaticMeshInstance inst = instances[i];
        instances[i] = inst with { Transform = inst.Transform with { Translation = inst.Transform.Translation - originOffset } };
    }

    engine.Spatial.ReplaceCollision(new CollisionReplaceRequest(session, assets.ToArray(), vertices.ToArray(), triangles.ToArray(), instances.ToArray()));
}

Check.Section("TownPeopleNavigation publishes on dedicated GridId over real town kit GLBs without disturbing creature grids (#11640)", () =>
{
    Settlement village = Seated("Cedar Run", SettlementKind.Village, -90_000, 75_000, farmed: true);
    TownSite site = TownSite.For(village, towns, Flat)!;
    TownRoster roster = TownPopulation.Resolve(TestWorldSeed, site, towns, "valley:Cedar Run", culture, people);
    TownAnchorSet anchors = TownAnchors.Build(site, towns);
    Vector3 origin = new((float)site.Frame.X, 0f, (float)site.Frame.Z);

    using EngineTestHost host = EngineTestHost.Create();
    host.Call(engine =>
    {
        SpatialSession session = engine.Spatial.CreateSession(new SpatialSessionConfig(1.0, 16, VoxelSurfaceMode.GreedyCubes));
        UploadTownCollision(engine, session, site, towns, content, origin);

        // Publish an independent creature grid (GridId = 1) first to prove town navigation (GridId = 2000) coexists cleanly.
        CollisionNavigationConfig creatureCfg = engine.Spatial.DefaultCollisionNavigationConfig() with { GridId = 1UL, CellSize = 1.0, ChunkSize = 16, MaximumCells = 65_536 };
        CollisionNavigationReplaceReceipt creatureReceipt = engine.Spatial.ReplaceCollisionNavigation(
            new CollisionNavigationReplaceRequest(session, new Vector3(-32, 4, -32), new Vector3(32, 20, 32), creatureCfg));
        Check.That(creatureReceipt.WalkableCellCount > 0, "creature grid should publish walkable cells on shared session");

        TownPeopleNavigation nav = new(engine, session, w => w - origin, l => l + origin, Flat);
        Vector3 arrival = new((float)site.Arrival.X, (float)PadHeight, (float)site.Arrival.Z);
        Check.That(nav.EnsurePublished(anchors, arrival, collisionRevision: 1), "first EnsurePublished runs publication");
        Check.That(!nav.EnsurePublished(anchors, arrival, collisionRevision: 1), "second EnsurePublished with same revision is a no-op");
        Check.That(nav.Published && nav.LastWalkableCells > 100, $"town nav should publish walkable cells (got {nav.LastWalkableCells})");

        // Every resident's home door and workpost resolves to a walkable support, and routes between HomeDoor -> WorkPost/Market succeed.
        int checkedRoutes = 0;
        foreach (PersonRecord person in roster.People)
        {
            Vector3 doorPos = nav.ResolveWalkableAnchor(anchors.HomeDoorFor(person.Home));
            Check.That(nav.CoversWorld(doorPos), $"resolved HomeDoor for {person.FullName} lies inside published town box");
            TownAnchor? workAnchor = anchors.WorkAnchorFor(person.Work, person.Id.Value) ?? anchors.ByKind(TownAnchorKind.StreetStroll).FirstOrDefault();
            if (workAnchor is not null)
            {
                Vector3 workPos = nav.ResolveWalkableAnchor(workAnchor);
                TownNavRoute route = nav.PlanRoute(doorPos, workPos);
                Check.Equal(NavigationPathOutcome.Reached, route.Outcome,
                    $"Engine route for {person.FullName} from {anchors.HomeDoorFor(person.Home).Id} to {workAnchor.Id} must succeed");
                Check.That(route.Waypoints.Length > 0, "successful Engine route must contain waypoints");
                checkedRoutes++;
            }
        }

        Check.That(checkedRoutes > 0, "expected at least one verified HomeDoor -> WorkPost/Street Engine route");

        // Clearing town nav must not disturb the independent creature grid (GridId = 1).
        nav.Clear();
        Check.That(!nav.Published, "Clear resets Published flag");
        NavigationStepResult creatureQuery = engine.Spatial.EvaluateNavigationStep(
            new NavigationStepRequest(session, new Vector3(0, (float)PadHeight, 0), new Vector3(4, (float)PadHeight, 4), 64f, 4096, 1UL));
        Check.That(creatureQuery.Outcome is NavigationPathOutcome.Reached or NavigationPathOutcome.StartNotWalkable or NavigationPathOutcome.GoalNotWalkable,
            "creature grid remains intact after town nav Clear()");
    });
});

Check.Section("TownPeopleSim reconciles arrival/time-jumps, walks live dawn & rain transitions via Engine nav, and leaves nothing to save (#11640)", () =>
{
    Settlement village = Seated("Cedar Run", SettlementKind.Village, -90_000, 75_000, farmed: true);
    TownSite site = TownSite.For(village, towns, Flat)!;
    TownRoster roster = TownPopulation.Resolve(TestWorldSeed, site, towns, "valley:Cedar Run", culture, people);
    Vector3 origin = new((float)site.Frame.X, 0f, (float)site.Frame.Z);
    Vector3 arrival = new((float)site.Arrival.X, (float)PadHeight, (float)site.Arrival.Z);

    using EngineTestHost host = EngineTestHost.Create();
    host.Call(engine =>
    {
        SpatialSession session = engine.Spatial.CreateSession(new SpatialSessionConfig(1.0, 16, VoxelSurfaceMode.GreedyCubes));
        UploadTownCollision(engine, session, site, towns, content, origin);

        TownPeopleNavigation nav = new(engine, session, w => w - origin, l => l + origin, Flat);
        TownActors actors = new();
        TownPeopleSim sim = new(towns, people, nav, Flat, actors.Folk);

        // 1. Arrive at night (02:00 clear): everyone reconciles to IndoorsOffStage (0 visible).
        WorldTime night = new(Day: 1, DayFraction: 2.0 / 24.0);
        sim.Update(site, _ => roster, night, EnvironmentChannels.Clear, arrival, collisionRevision: 1, deltaSeconds: 0.1, enforceRange: false);
        Check.Equal(1, sim.Reconciliations, "initial arrival triggers analytical reconciliation");
        Check.Equal(roster.People.Count, sim.IndoorsCount, "at 02:00 all residents reconcile to IndoorsOffStage");
        Check.Equal(0, sim.VisiblePeople().Count, "sleeping residents stay unmaterialized off-stage");

        // 2. Time-jump to early morning (05:00 clear) then advance live minute-by-minute across dawn (05:00 -> 08:30)
        //    so residents emerge from HomeDoors and walk via Engine navigation to their daytime anchors.
        WorldTime preDawn = new(Day: 1, DayFraction: 5.0 / 24.0);
        sim.Update(site, _ => roster, preDawn, EnvironmentChannels.Clear, arrival, collisionRevision: 1, deltaSeconds: 0.1, enforceRange: false);
        Check.Equal(2, sim.Reconciliations, "time jump > 5m triggers instant reconciliation");

        int peakWalkers = 0;
        for (int minuteOffset = 1; minuteOffset <= 210; minuteOffset++)
        {
            WorldTime t = new(Day: 1, DayFraction: (300.0 + minuteOffset) / 1440.0);
            // Step 4 seconds of walking per in-game minute (matches 20m real = 24h game -> ~0.83s/min, faster here so routes finish cleanly).
            for (int tick = 0; tick < 16; tick++)
            {
                sim.Update(site, _ => roster, t, EnvironmentChannels.Clear, arrival, collisionRevision: 1, deltaSeconds: 0.25, enforceRange: false);
                if (sim.WalkingCount > peakWalkers) peakWalkers = sim.WalkingCount;
            }
        }

        Check.That(sim.RoutesDispatched > 0, $"dawn transitions must dispatch live Engine walking routes (got {sim.RoutesDispatched})");
        Check.That(peakWalkers > 0, "residents must spend time actively walking between anchors during dawn");
        Check.That(sim.RoutesCompleted > 0, $"walkers must complete their Engine-backed routes (completed={sim.RoutesCompleted}/{sim.RoutesDispatched})");
        Check.Equal(0, sim.StuckRecoveries, $"expected zero stuck walkers on Village kit geometry (readout: {sim.LiveReadout("all")})");
        Check.That(sim.OutdoorsCount >= roster.People.Count / 2, "by 08:30 clear weather, most residents should be outdoors");

        // Verify every visible resident stands grounded at PadHeight with finite coordinates.
        foreach (ActiveTownPersonSnapshot snap in sim.VisiblePeople())
        {
            Check.That(float.IsFinite(snap.WorldPos.X) && float.IsFinite(snap.WorldPos.Y) && float.IsFinite(snap.WorldPos.Z),
                $"visible resident {snap.Person.FullName} must have finite coordinates");
            Check.That(Math.Abs(snap.WorldPos.Y - PadHeight) < 0.05,
                $"visible resident {snap.Person.FullName} must stay grounded at PadHeight");
        }

        // 3. Live heavy rain onset at 08:30 -> residents stagger shelter routes to doorways and transition cleanly to IndoorsOffStage.
        int outdoorsBeforeRain = sim.OutdoorsCount;
        EnvironmentChannels storm = new(Precipitation: 0.80, Cloud: 0.95, Wind: 0.55, Cold: 0.40, Murk: 0.25, Arcane: 0);
        for (int minuteOffset = 1; minuteOffset <= 25; minuteOffset++)
        {
            WorldTime t = new(Day: 1, DayFraction: (510.0 + minuteOffset) / 1440.0);
            for (int tick = 0; tick < 20; tick++)
            {
                sim.Update(site, _ => roster, t, storm, arrival, collisionRevision: 1, deltaSeconds: 0.25, enforceRange: false);
            }
        }

        Check.That(sim.OutdoorsCount < outdoorsBeforeRain && sim.IndoorsCount > 0,
            $"heavy rain onset must walk residents to doorways and transition them IndoorsOffStage (outdoors {outdoorsBeforeRain} -> {sim.OutdoorsCount}, indoors={sim.IndoorsCount})");
        Check.Equal(0, sim.StuckRecoveries, $"rain shelter walks must complete with zero stuck recoveries (failedQueries={nav.FailedQueries}, last={nav.LastFailure})");
        Check.That(sim.LiveReadout().Contains($"active={roster.SettlementKey}", StringComparison.Ordinal), "craft.people.live readout reports active town");

        // 4. Leaving active range releases sim and clears Engine navigation.
        Vector3 farAway = arrival + new Vector3(5_000f, 0f, 5_000f);
        sim.Update(site, _ => roster, new WorldTime(1, 0.5), EnvironmentChannels.Clear, farAway, collisionRevision: 1, deltaSeconds: 0.1, enforceRange: true);
        Check.That(sim.ActiveSite is null && sim.TotalCount == 0 && !nav.Published,
            "leaving active town range must release live residents and clear Engine navigation");
        Check.Equal((roster.People.Count, roster.People.Count, 0), (actors.Moves.Came, actors.Moves.Went, actors.Saved), "everyone came once and went home, and a save has nothing to say of them (#12611)");
    });
});

// A village, or Port Lee with its inn, in the middle of the day, and what follows when the player strikes somebody there (#12612).
// `play` is given the town, its people and actors, and what makes the game go on by so many seconds, or by a leap.
void Struck(SettlementKind kind, double hour, Action<TownPeopleSim, TownActors, Action<double>, Action<double>> play)
{
    const double StepSeconds = 0.25;
    Settlement place = kind == SettlementKind.Village ? Seated("Cedar Run", kind, -90_000, 75_000, farmed: true) : Seated("Port Lee", kind, -183_800, 133_400, capital: true, farmed: false);
    TownSite site = TownSite.For(place, towns, Flat)!;
    TownRoster roster = TownPopulation.Resolve(TestWorldSeed, site, towns, $"valley:{place.Name}", culture, people);
    Vector3 origin = new((float)site.Frame.X, 0f, (float)site.Frame.Z);
    Vector3 arrival = new((float)site.Arrival.X, (float)PadHeight, (float)site.Arrival.Z);

    using EngineTestHost host = EngineTestHost.Create();
    host.Call(engine =>
    {
        SpatialSession session = engine.Spatial.CreateSession(new SpatialSessionConfig(1.0, 16, VoxelSurfaceMode.GreedyCubes));
        UploadTownCollision(engine, session, site, towns, content, origin);
        TownActors actors = new();
        TownPeopleSim sim = new(towns, people, new TownPeopleNavigation(engine, session, w => w - origin, l => l + origin, Flat), Flat, actors.Folk);
        WorldTime time = new(1, hour / 24d);
        void Step(double seconds)
        {
            actors.Roster.Step(time.Seconds);
            sim.Update(site, _ => roster, time, EnvironmentChannels.Clear, arrival, collisionRevision: 1, seconds, enforceRange: false);
        }

        void Live(double seconds)
        {
            for (double left = seconds; left > 0; left -= StepSeconds)
            {
                time = WorldClock.Advance(time, StepSeconds);
                Step(StepSeconds);
            }
        }

        void Leap(double seconds)
        {
            time = WorldClock.Advance(time, seconds);
            Step(StepSeconds);
        }

        Step(StepSeconds);
        play(sim, actors, Live, Leap);
    });
}

static bool IsOut(Townsperson one) => one.State != TownPersonState.IndoorsOffStage;
static bool IsAfraid(Townsperson one) => one.Reason.StartsWith("afraid", StringComparison.Ordinal);
static float Apart(Vector3 one, Vector3 other) => Vector2.Distance(new(one.X, one.Z), new(other.X, other.Z));

Check.Section("those near someone who is struck run indoors and stay there for an hour (#12612)", () => { foreach (SettlementKind kind in new[] { SettlementKind.Village, SettlementKind.Port }) Struck(kind, 11.25, (sim, actors, live, _) =>
{
    Townsperson[] everyone = [.. actors.Townspeople()];
    Dictionary<Townsperson, Vector3> stood = everyone.ToDictionary(one => one, one => one.WorldPos);
    Townsperson[] Near(Townsperson of) => [.. everyone.Where(one => IsOut(one) && Apart(stood[one], stood[of]) <= TownPeopleSim.AfraidWithinMetres)];
    int Beyond(Townsperson of) => everyone.Count(IsOut) - Near(of).Length;
    Townsperson struck = everyone.Where(IsOut).OrderByDescending(one => Math.Min(Near(one).Length - 1, Beyond(one))).First();
    Townsperson[] near = Near(struck), indoors = [.. everyone.Where(one => !IsOut(one))];
    Townsperson[] far = [.. everyone.Where(one => IsOut(one) && !near.Contains(one))];
    Check.That(near.Length > 2 && far.Length > 1, $"some are near and some are not: {near.Length} and {far.Length}, {indoors.Length} indoors");

    sim.Struck(struck, landed: true);
    Check.Equal(1f, struck.Flinch, "whoever is hit starts");
    live(0.5);
    Check.That(near.All(IsAfraid), $"all those near are afraid at once, also the one struck: {string.Join(", ", near.Select(one => one.Reason))}");
    Check.That(!far.Any(IsAfraid) && !indoors.Any(IsAfraid), "nobody further off is, nor anybody indoors");
    Check.Equal(0f, struck.Flinch, "a start is short");

    double tookSeconds = 0;
    float fastest = 0;
    for (; near.Any(IsOut) && tookSeconds < 60; tookSeconds += 1)
    {
        Dictionary<Townsperson, Vector3> before = near.ToDictionary(one => one, one => one.WorldPos);
        live(1);
        fastest = Math.Max(fastest, near.Max(one => Apart(one.WorldPos, before[one])));
    }

    Check.That(!near.Any(IsOut), $"they are all indoors within the minute: {sim.LiveReadout()}");
    Check.That(fastest > 3, $"they run: {fastest:F1} m in the fastest second");
    Check.Equal(0, sim.StuckRecoveries, "and nobody gets stuck");
    for (double left = TownPeopleSim.AfraidForSeconds - tookSeconds - 3; left > 0; left -= 1)
    {
        live(1);
        if (near.Any(IsOut)) break;
    }

    Check.That(near.All(one => !IsOut(one)), "nobody comes out before the hour is over");
    live(TownPeopleSim.AfraidForSeconds);
    Check.That(near.Any(IsOut) && near.All(one => one.Activity != "shelter"), $"after it they are about their day again, {near.Count(IsOut)} of {near.Length} of them out of doors");
    Check.That(!everyone.Any(IsAfraid), "and nobody is afraid any more");

    // A blow that misses frightens as much, and hurts nobody.
    Townsperson missed = everyone.First(one => one.State == TownPersonState.Anchored);
    sim.Struck(missed, landed: false);
    Check.Equal(0f, missed.Flinch, "nobody starts at a blow that misses");
    live(0.5);
    Check.That(IsAfraid(missed), "but they run from it");

    // Going away and coming back doesn't end their hour, and doesn't begin it again (R12612-2).
    PersonRecord[] afraid = [.. everyone.Where(IsAfraid).Select(one => one.Person)];
    Townsperson[] Those() => [.. actors.Townspeople().Where(one => afraid.Contains(one.Person))];
    live((TownPeopleSim.AfraidForSeconds / 2) - 0.5);
    sim.Release();
    Check.Equal(afraid.Length, actors.Saved, "a save says of each of them that they are afraid, and nothing of anyone else");
    live(0.25);
    Check.That(Those().Length == afraid.Length && Those().All(one => !everyone.Contains(one) && !IsOut(one) && IsAfraid(one)), $"when the player comes back within the hour they are all indoors: {sim.LiveReadout()}");
    Check.That(actors.Townspeople().Any(IsOut), "while others are out of doors");
    for (double left = (TownPeopleSim.AfraidForSeconds / 2) - 2; left > 0 && !Those().Any(IsOut); left -= 1) live(1);
    Check.That(!Those().Any(IsOut), "they stay in until their hour is over");
    live(4);
    Check.That(!Those().Any(IsAfraid) && Those().Any(IsOut), $"and then are about their day again: {sim.LiveReadout()}");
    Check.Equal(0, actors.Saved, "and a save has nothing more to say of them");
}); });

Check.Section("someone struck down lies there, gets up, goes home and stays there until they are better (#12612)", () => Struck(SettlementKind.Village, 10, (sim, actors, live, leap) =>
{
    Townsperson struck = actors.Townspeople().First(one => one.State == TownPersonState.Anchored);
    void Hurt(Townsperson one, double points) => actors.Harm.Hurt(one.Who, new Blow(points, "test"));
    void Heal(Townsperson one, double points) => actors.Harm.Heal(one.Who, points, "time");

    Vector3 fell = struck.WorldPos;
    Hurt(struck, 1000);
    sim.Struck(struck, landed: true);
    Check.Equal((TownPersonState.Down, 0f, true), (struck.State, struck.Flinch, actors.Folk.IsDown(struck.Person)), "no blow does more than bring them down");
    live(1);
    float falling = sim.VisiblePeople().Single(one => one.Person == struck.Person).Fallen;
    live(3);
    float fallen = sim.VisiblePeople().Single(one => one.Person == struck.Person).Fallen;
    Check.That(falling is > 0.2f and < 0.6f && fallen == 1f, $"they fall and then lie: {falling:F2}, {fallen:F2}");
    live(60);
    Check.Equal((TownPersonState.Down, fell), (struck.State, struck.WorldPos), "they lie where they fell, whatever their day has for them");
    leap(3600d / 24d);
    Check.Equal((TownPersonState.Down, fell), (struck.State, struck.WorldPos), "also after a leap in time");

    Heal(struck, 8);
    Check.Equal((TownPersonState.Rising, false), (struck.State, actors.Folk.IsDown(struck.Person)), "with some health they begin to get up");
    live(1);
    Check.That(struck.State == TownPersonState.Rising && struck.Fallen is > 0.4f and < 0.8f, $"which takes a while: {struck.Fallen:F2}");
    live(2);
    Check.Equal((0f, "recover", "hurt"), (struck.Fallen, struck.Activity, struck.Reason), "and once on their feet they are off home");
    live(90);
    TownAnchor home = sim.ActiveAnchors!.HomeDoorFor(struck.Person.Home);
    Check.Equal((TownPersonState.IndoorsOffStage, home.Id), (struck.State, struck.DoorAnchor.Id), $"where they stay: {struck.Reason}");
    leap(WorldClock.DaySeconds - 200);
    Check.Equal((TownPersonState.IndoorsOffStage, "recover"), (struck.State, struck.Activity), "also the next day");
    Heal(struck, 7);
    live(2);
    Check.That(struck.Activity != "recover", $"until they have half their health again: {struck.Activity}");
}));

Check.Section("someone left lying in the street has been taken in when the player comes back (#12612)", () => Struck(SettlementKind.Village, 10, (sim, actors, live, leap) =>
{
    Townsperson struck = actors.Townspeople().First(one => one.State == TownPersonState.Anchored);
    PersonRecord person = struck.Person;
    actors.Harm.Hurt(struck.Who, new Blow(TownFolk.MostHealth, "test"));
    Check.Equal(1, actors.Folk.FateChanges, "the town hears that someone went down");
    sim.Release();
    Check.Equal((1, true), (actors.Saved, actors.Folk.IsDown(person)), "they are down also while the player is away, and it is saved");
    live(0.25);
    Townsperson again = sim.Find(person.FullName)!;
    Check.That(again != struck && again.Person == person, "the player meets the same person");
    Check.Equal((Fate.Down, TownPersonState.IndoorsOffStage, "recover"), (actors.Ledger.FateOf(again.Who), again.State, again.Activity), "who is down, but indoors");
    Check.Equal(1, actors.Folk.FateChanges, "which is no news");
    actors.Harm.Heal(again.Who, 8, "time");
    live(5);
    Check.Equal((TownPersonState.IndoorsOffStage, 0f, false), (again.State, again.Fallen, actors.Folk.IsDown(person)), "they get up in there, and stay in until they are better");
    actors.Harm.Heal(again.Who, TownFolk.MostHealth, "time");
    sim.Release();
    Check.Equal(0, actors.Saved, "healed, they are as if nothing had been");
}));

Check.Section("an explorer on the trail can be struck: they run on, or lie there and go on later (#12613)", () =>
{
    const double StepSeconds = 0.25;
    (Settlement[] places, TrailPaths trails) = RecordedWorld();
    IReadOnlyList<ResolvedNotable> notables = WorldNotables.ResolveAll(TestWorldSeed, places, people, trails);
    ResolvedNotable helen = notables.Single(one => one.Spec.Id == "explorer-helen-kestrel");
    TownActors actors = new();
    TrailFolk trail = new(actors.Folk, people, Flat, _ => null, Dry);
    // She sets out at midnight, her way is straight at first, and by her timetable she would walk a little faster than anyone does.
    WorldTime time = new(0, 0.2 / 24d);
    Vector3 you = default;
    Townsperson? beside = null;
    Vector3 Timetable() => WorldNotables.Locate(helen, TestWorldSeed, time).TrailAt is TrailPosition at ? new((float)at.X, (float)PadHeight, (float)at.Z) : throw new InvalidOperationException("she is not on her way");
    void Step(double seconds)
    {
        time = WorldClock.Advance(time, seconds);
        actors.Roster.Step(time.Seconds);
        if (beside is not null) you = beside.WorldPos;
        trail.Update(notables, TestWorldSeed, time, you, StepSeconds);
    }

    void Live(double seconds)
    {
        for (double left = seconds; left > 0; left -= StepSeconds) Step(StepSeconds);
    }

    you = Timetable() + new Vector3(0, 0, TrailFolk.ReachMetres + 10);
    Step(StepSeconds);
    Check.Equal(0, trail.People().Count, "nobody is near yet");
    you = Timetable();
    Live(1);
    Townsperson her = actors.Townspeople().Single(one => one.Person.Id == helen.Notable.Id);
    Check.Equal((1, TownPersonState.Walking), (trail.People().Count, her.State), "she is there within a minute of the day, and nobody else is");
    beside = her;
    const float walks = TownPeopleSim.WalkSpeedMetresPerSecond;
    Vector3 was = her.WorldPos;
    Live(60);
    Check.That(Math.Abs(Apart(was, her.WorldPos) - (60 * walks)) < 0.1f, $"she goes at a walk, whatever her timetable says: {Apart(was, her.WorldPos):F1} m in a minute");
    long before = GC.GetAllocatedBytesForCurrentThread();
    for (int i = 0; i < 100; i++) trail.Update(notables, TestWorldSeed, time, you, 0);
    Check.Equal(0L, GC.GetAllocatedBytesForCurrentThread() - before, "bytes that a hundred updates with someone near leave behind");

    // Struck, she runs on along her way for an hour of the day, and then walks on from where she has got to.
    trail.Struck(her);
    was = her.WorldPos;
    Live(10);
    Check.That(Apart(was, her.WorldPos) is > 38 and < 40, $"she runs: {Apart(was, her.WorldPos):F1} m in ten seconds, where she walked {10 * walks:F1}");
    Check.That(trail.People().Single(one => one.Person.Id == helen.Notable.Id).Stride > 2, "and is shown running");
    Live(TownPeopleSim.AfraidForSeconds);
    was = her.WorldPos;
    Live(10);
    Check.That(Math.Abs(Apart(was, her.WorldPos) - (10 * walks)) < 0.1f, "after an hour of the day she walks again");
    float ahead = Apart(her.WorldPos, Timetable());
    Check.That(ahead > 100, $"{ahead:F0} m ahead of her timetable");

    // Struck down she lies there, and goes on from there.
    actors.Harm.Hurt(her.Who, new Blow(1000, "test"));
    trail.Struck(her);
    was = her.WorldPos;
    Live(60);
    ActiveTownPersonSnapshot shown = trail.People().Single(one => one.Person.Id == helen.Notable.Id);
    Check.Equal((TownPersonState.Down, was, 1f), (shown.State, shown.WorldPos, shown.Fallen), "she lies where she fell");
    Step(600);
    Check.Equal((TownPersonState.Down, was), (her.State, her.WorldPos), "also after a leap in time");
    actors.Harm.Heal(her.Who, 8, "time");
    Live(1);
    Check.Equal((TownPersonState.Rising, was), (her.State, her.WorldPos), "with some health she gets up");
    Live(10);
    Check.Equal((TownPersonState.Walking, "stroll", 1f), (her.State, her.Activity, her.Stride), "and walks on");
    Check.That(Apart(was, her.WorldPos) is > 5 and < 20, $"from where she lay: {Apart(was, her.WorldPos):F1} m on");
    Check.That(Apart(her.WorldPos, Timetable()) > 500, "long after her timetable");

    // A leap in time, or the player losing sight of her, puts her where her timetable has her.
    beside = null;
    Step(3600d / 24d);
    you = Timetable();
    Live(1);
    her = actors.Townspeople().Single(one => one.Person.Id == helen.Notable.Id);
    Check.That(Apart(her.WorldPos, Timetable()) < 1f, "after a leap in time she is where her timetable has her");
    Check.Equal(8d, her.Health!.Current, "as badly hurt as she was");

    // Left lying, she is not there again before she can walk.
    actors.Harm.Hurt(her.Who, new Blow(1000, "test"));
    you = Timetable() + new Vector3(0, 0, 1000);
    Live(1);
    you = Timetable();
    Live(20);
    Check.Equal((true, 1), (trail.Find("Kestrel") is null, actors.Saved), "left lying, she isn't on the trail when the player comes back, and a save knows of her");
    Live(TownFolk.LiesSeconds);
    you = Timetable();
    Live(1);
    Check.That(trail.Find("Kestrel") is { State: TownPersonState.Walking }, "she is once she can walk");
    trail.Release();
    Check.Equal((0, actors.Moves.Came), (trail.People().Count, actors.Moves.Went), "and goes when the player leaves the land");
});

Check.Section("an explorer walks beside the player into the town, past midnight, as the same person in the same body (#12613, R12613-1)", () =>
{
    (Settlement[] places, TrailPaths trails) = RecordedWorld();
    ResolvedNotable helen = WorldNotables.ResolveAll(TestWorldSeed, places, people, trails).Single(one => one.Spec.Id == "explorer-helen-kestrel");
    TownSite site = TownSite.For(places[1], towns, Flat)!;
    TownRoster roster = TownPopulation.Resolve(TestWorldSeed, site, towns, "valley:Stonebridge", culture, people);
    Vector3 origin = new((float)site.Frame.X, 0f, (float)site.Frame.Z);

    // Once her trail ends in the middle of the town, and once well short of it, as most do: then she crosses the land between. And
    // once the player runs ahead and loses sight of her, and once she lies so long that by her day she has left the town again.
    foreach ((double share, string what) in new[] { (1, "beside"), (0.85, "beside"), (1, "ahead"), (1, "late") })
    {
        TrailLeg Cut(TrailLeg leg) => leg with { LengthMetres = leg.LengthMetres * share, Waypoints = [.. Enumerable.Range(0, 200).Select(i => WorldNotables.SampleLeg(leg, i / 199d * share)).Select(at => (at.X, at.Z))] };
        ResolvedNotable[] notables = [helen with { CircuitLegs = [.. helen.CircuitLegs.Select(Cut)] }];
        using EngineTestHost host = EngineTestHost.Create(new EngineTestHostOptions { Content = files });
        host.Call(engine =>
        {
            SpatialSession session = engine.Spatial.CreateSession(new SpatialSessionConfig(1.0, 16, VoxelSurfaceMode.GreedyCubes));
            UploadTownCollision(engine, session, site, towns, content, origin);
            TownActors actors = new();
            TownPeopleSim sim = new(towns, people, new TownPeopleNavigation(engine, session, w => w - origin, l => l + origin, Flat), Flat, actors.Folk);
            TrailFolk trail = new(actors.Folk, people, Flat, key => key == site.Key ? site.Arrival : null, Dry);
            using PeoplePresence presence = new(engine, w => w - origin, people.Archetypes, people.Animations, deferredBodies: false, slotLimit: 200);
            // She sets out at midnight. The player goes beside her, and a step is what the game does in one update.
            WorldTime time = new(0, 0);
            (double startX, double startZ) = WorldNotables.JourneyOf(notables[0], TestWorldSeed, time)!.Value.Leg.Waypoints[0];
            Vector3 you = new((float)startX, (float)PadHeight, (float)startZ);
            ActiveTownPersonSnapshot? Step(double seconds)
            {
                time = WorldClock.Advance(time, seconds);
                actors.Roster.Step(time.Seconds);
                TownSite? near = Vector2.Distance(new(you.X, you.Z), new((float)site.Frame.X, (float)site.Frame.Z)) < TownPresence.ReachMetres ? site : null;
                sim.Update(near, _ => roster, time, EnvironmentChannels.Clear, you, collisionRevision: 1, seconds, notables: notables, trail: trail);
                trail.Update(notables, TestWorldSeed, time, you, seconds);
                ActiveTownPersonSnapshot[] shown = [.. sim.VisiblePeople().Concat(trail.People()).Where(one => one.Person.Id == helen.Notable.Id)];
                Check.That(shown.Length <= 1, "there are never two of her");
                if (shown is not [ActiveTownPersonSnapshot her]) return null;
                you = her.WorldPos + new Vector3(3, 0, 0);
                return her;
            }

            ulong[] Show(ActiveTownPersonSnapshot her)
            {
                presence.Sync(sim.ActiveSite?.Key ?? "overworld:trails", [her], you);
                engine.Graphics.PublishSnapshot(presence.Facts(visible: true));
                presence.AfterAppearanceSnapshot(drawn: true, 0.25);
                return [.. presence.Facts(visible: true).Select(fact => fact.ObjectId)];
            }

            ActiveTownPersonSnapshot last = Step(1) ?? throw new InvalidOperationException("she is not on her way");
            Townsperson onTrail = trail.Find(helen.Notable.Id.ShortHex)!;
            ulong[] body = Show(last);
            // Struck down on the way she loses time, so that midnight finds her well outside the town.
            actors.Harm.Hurt(onTrail.Who, new Blow(1000, "test"));
            for (double lies = TownFolk.LiesSeconds; lies > 0; lies--) last = Step(1)!.Value;
            actors.Harm.Heal(onTrail.Who, TownFolk.MostHealth - 12, "time");
            while (time.Day == 0) last = Step(1)!.Value;
            float short_ = Apart(last.WorldPos, new((float)site.Frame.X, 0, (float)site.Frame.Z));
            Check.That(short_ is > 200 and < 300 && sim.ActiveSite is null, $"at midnight she still has {short_:F0} m to go, and the town's people aren't there yet: {sim.ActiveSite?.Key ?? "none"}");

            Townsperson? inTown = null;
            if (what == "ahead")
            {
                you = new((float)site.Arrival.X, (float)PadHeight, (float)site.Arrival.Z);
                Check.That(Step(0.25) is null && trail.Find("Kestrel") is null, "the player who runs ahead loses sight of her");
                Step(0.25);
                inTown = sim.Find("Kestrel");
                Check.That(inTown is { State: TownPersonState.IndoorsOffStage } && inTown.Who == onTrail.Who && inTown.Health!.Current == TownFolk.MostHealth - 12, "and by her day she is asleep in the town, as hurt as she was");
                return;
            }

            if (what == "late")
            {
                actors.Harm.Hurt(onTrail.Who, new Blow(1000, "test"));
                while (WorldNotables.Locate(notables[0], TestWorldSeed, time.Day).SettlementKey == site.Key) last = Step(1)!.Value;
                actors.Harm.Heal(onTrail.Who, 8, "time");
                for (int i = 0; i < 600; i++) last = Step(1)!.Value;
                Check.That(sim.ActiveSite == site && trail.Find("Kestrel") == onTrail && last.Stride == 0 && Apart(last.WorldPos, new((float)site.Arrival.X, 0, (float)site.Arrival.Z)) < 1,
                    $"she comes to the town and stands where one comes in, for it doesn't expect her any more: {trail.Readout(helen.Notable.Id)}");
                return;
            }

            float furthest = 0, tookOverAt = 0;
            bool sameBody = true;
            double seconds = 0;
            for (; seconds < 600 && Step(0.25) is ActiveTownPersonSnapshot her; seconds += 0.25)
            {
                furthest = Math.Max(furthest, Apart(her.WorldPos, last.WorldPos));
                sameBody &= body.SequenceEqual(Show(her));
                if (inTown is null && sim.Find("Kestrel") is Townsperson one)
                {
                    inTown = one;
                    tookOverAt = Apart(her.WorldPos, new((float)site.Frame.X, 0, (float)site.Frame.Z));
                }

                last = her;
            }

            Check.That(inTown is not null && inTown.Who == onTrail.Who && trail.Find("Kestrel") is null, $"the town takes her in, {tookOverAt:F0} m from its middle, and she is the same person: {sim.LiveReadout("all")}");
            Check.That(body.Length > 0 && sameBody, $"all the way she keeps her body of {body.Length} parts");
            Check.That(sim.Navigation.PublishRevision is > 0 and < 20, $"while the player is still outside, the town's walking ground isn't laid out in every step: {sim.Navigation.PublishRevision} times in all");
            Check.That(furthest is > 0.3f and < 1f, $"and never jumps: {furthest:F2} m at most in a quarter of a second");
            Check.Equal((TownPersonState.IndoorsOffStage, TownAnchors.Build(site, towns, 0).HomeDoorFor(inTown!.Person.Home).Id), (inTown.State, inTown.DoorAnchor.Id), $"after {seconds:F0} s she goes in where she sleeps");
            Check.Equal(0, sim.StuckRecoveries, "by a way she found");
            Check.Equal(TownFolk.MostHealth - 12d, inTown.Health!.Current, "as hurt as she was on the trail");
            Step(0.25);
            Check.Equal(1, actors.Townspeople().Count(one => one.Person.Id == helen.Notable.Id), "and she is there once");
            sim.Release();
            trail.Release();
            Check.Equal(actors.Moves.Came, actors.Moves.Went, "everyone who came has gone");
            engine.Graphics.PublishSnapshot(ReadOnlySpan<AppearanceFact>.Empty);
            presence.AfterAppearanceSnapshot(drawn: true, 0.25);
        });
    }
});

Check.Section("an explorer leaves the trail where it is nearest to the way into the town (#12613)", () =>
{
    (Settlement[] places, TrailPaths trails) = RecordedWorld();
    ResolvedNotable helen = WorldNotables.ResolveAll(TestWorldSeed, places, people, trails).Single(one => one.Spec.Id == "explorer-helen-kestrel");
    // A trail that goes by the town and ends a hundred metres beyond it.
    ResolvedNotable[] notables = [helen with { CircuitLegs = [.. helen.CircuitLegs.Select(leg => leg with { LengthMetres = 1200, Waypoints = [(0, 0), (700, 0), (1200, 0)] })] }];
    (double X, double Z) wayIn = (1100, 30);
    foreach ((string what, Vector3 comesTo) in new[]
    {
        ("she turns off to it, never goes past it, and waits", new Vector3(1100, 0, 30)),
        ("with a river before it she waits on the bank", new Vector3(1100, 0, 19)),
        ("in a town that hasn't been laid out yet she waits at the trail's end", new Vector3(1200, 0, 0)),
    })
    {
        TownActors actors = new();
        TrailFolk trail = new(actors.Folk, people, Flat, _ => comesTo.X > wayIn.X ? null : wayIn, (_, z) => comesTo.Z < wayIn.Z && z > 19);
        WorldTime time = new(0, 0.8);
        Vector3 you = new(1000, 0, 5);
        float furthest = 0;
        for (int i = 0; i < 1000; i++)
        {
            time = WorldClock.Advance(time, 0.25);
            actors.Roster.Step(time.Seconds);
            trail.Update(notables, TestWorldSeed, time, you, 0.25);
            if (trail.Find("Kestrel") is not Townsperson her) continue;
            furthest = Math.Max(furthest, her.WorldPos.X);
            you = her.WorldPos + new Vector3(3, 0, 0);
        }

        Townsperson there = trail.Find("Kestrel")!;
        Check.That(Apart(there.WorldPos, comesTo) < (comesTo.Z == 19 ? 0.5f : 0.01f) && there.WorldPos.Z <= comesTo.Z && furthest < comesTo.X + 0.5f && there.Stride == 0,
            $"{what}: {there.WorldPos.X:F1},{there.WorldPos.Z:F1}, at most {furthest:F1} along");
        trail.Release();
    }
});

Check.Section("another of the house keeps a counter while its keeper is down, or nobody (#12612)", () =>
{
    Settlement port = Seated("Port Lee", SettlementKind.Port, -183_800, 133_400, capital: true, farmed: false);
    TownSite site = TownSite.For(port, towns, Flat)!;
    TownRoster roster = TownPopulation.Resolve(TestWorldSeed, site, towns, "valley:Port Lee", culture, people);
    TownAnchorSet anchors = TownAnchors.Build(site, towns, 0);
    // One house has a second hand, who is found before the one at the counter.
    PersonRecord atInn = WorldNotables.ResolveServiceKeeper(roster, "inn")!, hand = roster.People.First(one => one.Work is null);
    roster = roster with { People = [hand with { Work = atInn.Work! with { PostId = "assistant" } }, .. roster.People.Where(one => one != hand)] };
    int relieved = 0, staffed = 0;
    foreach (string service in site.ServiceNames.Keys)
    {
        List<PersonRecord> down = [];
        while (down.Count < roster.People.Count && WorldNotables.ResolveServiceKeeper(roster, service, down.Contains) is PersonRecord keeper)
        {
            Check.That(!down.Contains(keeper), $"{service}: whoever serves is on their feet");
            Check.That(keeper.Work?.Service == service || (keeper.RoleId == down.FirstOrDefault(keeper).RoleId && !roster.People.Any(one => one.Work?.Service == service)),
                $"{service}: {keeper.FullName} the {keeper.RoleId} belongs there");
            down.Add(keeper);
        }

        Check.That(down.Count < roster.People.Count, $"{service}: with those of the house down nobody serves");
        Check.Equal(down.FirstOrDefault(), WorldNotables.ResolveServiceKeeper(roster, service), $"{service}: with nobody down the first of them does");
        if (down is [{ Work: { } counter }, ..] && counter.Service == service)
        {
            staffed++;
            Check.Equal(anchors.All.Single(spot => spot.Id == $"work:{counter.Column},{counter.Row}/{counter.Slot}").WorldPos, anchors.WorkAnchorFor(counter, down[0].Id.Value)!.WorldPos,
                $"{service}: the player talks to whoever stands at the counter");
        }

        if (down.Count > 1) relieved++;
    }

    Check.Equal((site.ServiceNames.Count, 1), (staffed, relieved), "every house that serves has somebody of its own, and the inn another to take over");
});

Check.Section("TownPeopleSim handles Port Lee scale and TownDevelopment block swaps cleanly (#11640)", () =>
{
    Settlement port = Seated("Port Lee", SettlementKind.Port, -183_800, 133_400, capital: true, farmed: false);
    TownSite portSite = TownSite.For(port, towns, Flat)!;
    TownRoster portRoster = TownPopulation.Resolve(TestWorldSeed, portSite, towns, "valley:Port Lee", culture, people);
    Vector3 origin = new((float)portSite.Frame.X, 0f, (float)portSite.Frame.Z);
    Vector3 arrival = new((float)portSite.Arrival.X, (float)PadHeight, (float)portSite.Arrival.Z);

    // Also build a block-swapped Port Lee site (#11407) to verify clean re-activation on TownSite replacement.
    (int Column, int Row, string SwapTo)? swap = null;
    foreach ((int col, int row, PlanCell cell) in portSite.Plan.All())
    {
        if (towns.SwapGroups.TryGetValue(cell.Variant, out string[]? alts) && alts is { Length: > 0 })
        {
            string? alt = alts.FirstOrDefault(v => !string.Equals(v, cell.Variant, StringComparison.Ordinal));
            if (alt is not null)
            {
                swap = (col, row, alt);
                break;
            }
        }
    }

    Check.That(swap is not null, "expected at least one swappable block in Port Lee");
    TownSite swappedSite = TownSite.For(port, towns, Flat, swaps: [new TownSwap(swap!.Value.Column, swap.Value.Row, swap.Value.SwapTo, 10)])!;
    TownRoster swappedRoster = TownPopulation.Resolve(TestWorldSeed, swappedSite, towns, "valley:Port Lee", culture, people);

    using EngineTestHost host = EngineTestHost.Create();
    host.Call(engine =>
    {
        SpatialSession session = engine.Spatial.CreateSession(new SpatialSessionConfig(1.0, 16, VoxelSurfaceMode.GreedyCubes));
        UploadTownCollision(engine, session, portSite, towns, content, origin);

        TownPeopleNavigation nav = new(engine, session, w => w - origin, l => l + origin, Flat);
        TownPeopleSim sim = new(towns, people, nav, Flat, new TownActors().Folk);

        // Arrive at midday clear (10:00), then step across evening transition (18:00 -> 19:00) so workers walk to inns/homes.
        WorldTime midday = new(Day: 2, DayFraction: 10.0 / 24.0);
        sim.Update(portSite, _ => portRoster, midday, EnvironmentChannels.Clear, arrival, collisionRevision: 1, deltaSeconds: 0.1, enforceRange: false);
        Check.That(sim.OutdoorsCount > 0 && nav.LastWalkableCells > 500,
            $"Port Lee midday should have active outdoor residents and rich Engine nav mesh (outdoors={sim.OutdoorsCount}, walkable={nav.LastWalkableCells})");

        WorldTime duskStart = new(Day: 2, DayFraction: 17.75 / 24.0);
        sim.Update(portSite, _ => portRoster, duskStart, EnvironmentChannels.Clear, arrival, collisionRevision: 1, deltaSeconds: 0.1, enforceRange: false);
        for (int minuteOffset = 1; minuteOffset <= 60; minuteOffset++)
        {
            WorldTime t = new(Day: 2, DayFraction: (1065.0 + minuteOffset) / 1440.0);
            for (int tick = 0; tick < 16; tick++)
                sim.Update(portSite, _ => portRoster, t, EnvironmentChannels.Clear, arrival, collisionRevision: 1, deltaSeconds: 0.25, enforceRange: false);
        }

        Check.That(sim.RoutesDispatched > 0 && sim.RoutesCompleted > 0,
            $"Port Lee dusk must dispatch and complete Engine routes ({sim.RoutesCompleted}/{sim.RoutesDispatched})");
        Check.Equal(0, sim.StuckRecoveries,
            $"Port Lee dusk walks must finish with zero stuck recoveries (failedQueries={nav.FailedQueries}, last={nav.LastFailure})");

        // Block swap replaces TownSite and bumps collision revision: sim cleanly re-activates with updated roster.
        UploadTownCollision(engine, session, swappedSite, towns, content, origin);
        sim.Update(swappedSite, _ => swappedRoster, midday, EnvironmentChannels.Clear, arrival, collisionRevision: 2, deltaSeconds: 0.1, enforceRange: false);
        Check.That(ReferenceEquals(sim.ActiveSite, swappedSite) && sim.TotalCount == swappedRoster.People.Count,
            "TownDevelopment block swap must cleanly re-activate TownPeopleSim for the new TownSite");
    });
});

Check.Section("TownPeopleSim preserves occupied indoor doorway across inn shelter-to-clear and inn-to-home bedtime transitions (#11640)", () =>
{
    Settlement port = Seated("Port Lee", SettlementKind.Port, -183_800, 133_400, capital: true, farmed: false);
    TownSite portSite = TownSite.For(port, towns, Flat)!;
    TownRoster portRoster = TownPopulation.Resolve(TestWorldSeed, portSite, towns, "valley:Port Lee", culture, people);
    TownAnchorSet portAnchors = TownAnchors.Build(portSite, towns);
    Vector3 origin = new((float)portSite.Frame.X, 0f, (float)portSite.Frame.Z);
    Vector3 arrival = new((float)portSite.Arrival.X, (float)PadHeight, (float)portSite.Arrival.Z);
    EnvironmentChannels heavyRain = new(Precipitation: 0.80, Cloud: 0.95, Wind: 0.45, Cold: 0.35, Murk: 0.25, Arcane: 0);

    static double HorzDist((double X, double Y, double Z) a, Vector3 b) =>
        double.Hypot(a.X - b.X, a.Z - b.Z);

    static double HorzDistAnchor(TownAnchor a, TownAnchor b) =>
        double.Hypot(a.WorldPos.X - b.WorldPos.X, a.WorldPos.Z - b.WorldPos.Z);

    using EngineTestHost host = EngineTestHost.Create();
    host.Call(engine =>
    {
        SpatialSession session = engine.Spatial.CreateSession(new SpatialSessionConfig(1.0, 16, VoxelSurfaceMode.GreedyCubes));
        UploadTownCollision(engine, session, portSite, towns, content, origin);

        TownPeopleNavigation nav = new(engine, session, w => w - origin, l => l + origin, Flat);

        // 1. Inn shelter -> rain clears (live transitions, zero analytical re-reconciliation):
        //    Resident enters InnDoor during heavy rain, then when rain clears must emerge from InnDoor (NOT HomeDoor).
        TownPeopleSim shelterSim = new(towns, people, nav, Flat, new TownActors().Folk);
        int startMin = 10 * 60;
        shelterSim.Update(portSite, _ => portRoster, new WorldTime(3, startMin / 1440.0), EnvironmentChannels.Clear, arrival, 1, 0.1, enforceRange: false);
        Check.Equal(1, shelterSim.Reconciliations, "initial midday arrival performs one analytical reconciliation");

        int minute = startMin;
        for (int step = 1; step <= 25; step++)
        {
            minute = startMin + step;
            WorldTime t = new(3, minute / 1440.0);
            for (int tick = 0; tick < 28; tick++)
                shelterSim.Update(portSite, _ => portRoster, t, heavyRain, arrival, 1, 0.25, enforceRange: false);
        }

        Check.Equal(1, shelterSim.Reconciliations, "minute-by-minute rain sheltering must not trigger analytical reconciliation");

        ActiveTownPersonSnapshot? innSheltered = shelterSim.AllPeople()
            .Where(p => p.State == TownPersonState.IndoorsOffStage
                && p.DoorAnchor.Kind == TownAnchorKind.InnDoor
                && HorzDistAnchor(p.DoorAnchor, portAnchors.HomeDoorFor(p.Person.Home)) > 10.0)
            .Cast<ActiveTownPersonSnapshot?>()
            .FirstOrDefault();
        Check.That(innSheltered is not null, "expected at least one Port Lee resident sheltering indoors at an InnDoor >10m from their HomeDoor");

        if (innSheltered is ActiveTownPersonSnapshot sheltered)
        {
            TownAnchor innDoor = sheltered.DoorAnchor;
            TownAnchor homeDoor = portAnchors.HomeDoorFor(sheltered.Person.Home);
            Vector3 innWalkable = nav.ResolveWalkableAnchor(innDoor);

            // Clear the rain on the very next minute and step clear minutes with dt=0 until WeatherShelter's
            // staggered post-rain leave jitter elapses, inspecting the exact emergence position before walking steps (#11640, #13422).
            ActiveTownPersonSnapshot emerged = sheltered;
            for (int clearStep = 0; clearStep < 6 && emerged.State == TownPersonState.IndoorsOffStage; clearStep++)
            {
                minute++;
                shelterSim.Update(portSite, _ => portRoster, new WorldTime(3, minute / 1440.0), EnvironmentChannels.Clear, arrival, 1, 0.0, enforceRange: false);
                emerged = shelterSim.AllPeople().Single(p => p.Person.Id == sheltered.Person.Id);
            }
            Check.Equal(1, shelterSim.Reconciliations, "clearing rain minutes later must stay on live transition path");

            Check.Equal(TownPersonState.Walking, emerged.State,
                $"inn-sheltered resident {sheltered.Person.FullName} must emerge walking when rain clears");
            double distFromInn = double.Hypot(emerged.WorldPos.X - innWalkable.X, emerged.WorldPos.Z - innWalkable.Z);
            double distFromHome = HorzDist(homeDoor.WorldPos, emerged.WorldPos);
            Check.That(distFromInn < 0.75 && distFromHome > 8.0,
                $"resident {sheltered.Person.FullName} must emerge from InnDoor ({distFromInn:F2}m from inn, {distFromHome:F2}m from home) rather than teleporting home");

            // Step walking until arrival and confirm clean completion with zero stuck recoveries.
            for (int tick = 0; tick < 240; tick++)
                shelterSim.Update(portSite, _ => portRoster, new WorldTime(3, minute / 1440.0), EnvironmentChannels.Clear, arrival, 1, 0.25, enforceRange: false);
            ActiveTownPersonSnapshot arrived = shelterSim.AllPeople().Single(p => p.Person.Id == sheltered.Person.Id);
            Check.Equal(TownPersonState.Anchored, arrived.State, "resident emerging from inn reaches outdoor anchor cleanly");
            Check.Equal(0, shelterSim.StuckRecoveries, "inn-to-outdoors walk finishes with zero stuck recoveries");
        }

        // 2. Inn occupant -> bedtime sleep at home (live transitions, zero analytical re-reconciliation):
        //    Resident currently IndoorsOffStage at InnDoor (direct evening-social -> sleep schedule) must emerge from
        //    InnDoor, walk to HomeDoor, and enter HomeDoor on arrival instead of staying off-stage.
        TownPeopleSim bedtimeSim = new(towns, people, nav, Flat, new TownActors().Folk);
        int eveningMin = 19 * 60 + 30;
        bedtimeSim.Update(portSite, _ => portRoster, new WorldTime(4, eveningMin / 1440.0), EnvironmentChannels.Clear, arrival, 1, 0.1, enforceRange: false);
        Check.Equal(1, bedtimeSim.Reconciliations, "initial evening arrival performs one analytical reconciliation");

        ActiveTownPersonSnapshot? innPatron = bedtimeSim.AllPeople()
            .Where(p => p.State == TownPersonState.IndoorsOffStage
                && p.DoorAnchor.Kind == TownAnchorKind.InnDoor
                && p.Person.ScheduleId is "day-labour" or "town-stroll" or "homemaker" or "scholar"
                && HorzDistAnchor(p.DoorAnchor, portAnchors.HomeDoorFor(p.Person.Home)) > 10.0)
            .Cast<ActiveTownPersonSnapshot?>()
            .FirstOrDefault();
        Check.That(innPatron is not null, "expected at least one evening inn occupant with direct inn->sleep transition >10m from HomeDoor");

        if (innPatron is ActiveTownPersonSnapshot patron)
        {
            TownAnchor innDoor = patron.DoorAnchor;
            TownAnchor homeDoor = portAnchors.HomeDoorFor(patron.Person.Home);
            Vector3 innWalkable = nav.ResolveWalkableAnchor(innDoor);
            bool sawWalkHome = false;
            bool enteredHome = false;
            TownPersonState prevState = patron.State;
            string prevDoorId = patron.DoorAnchor.Id;

            for (int m = eveningMin + 1; m <= 23 * 60 + 30; m++)
            {
                WorldTime t = new(4, m / 1440.0);
                // First tick with dt=0 catches the exact transition frame.
                bedtimeSim.Update(portSite, _ => portRoster, t, EnvironmentChannels.Clear, arrival, 1, 0.0, enforceRange: false);
                ActiveTownPersonSnapshot now = bedtimeSim.AllPeople().Single(p => p.Person.Id == patron.Person.Id);

                if (!sawWalkHome && now.Activity == "sleep")
                {
                    Check.Equal(TownPersonState.IndoorsOffStage, prevState, "patron must still be IndoorsOffStage at InnDoor immediately before bedtime");
                    Check.Equal(innDoor.Id, prevDoorId, "patron's occupied door immediately before bedtime must still be InnDoor");
                    Check.Equal(TownPersonState.Walking, now.State,
                        $"bedtime transition from InnDoor to HomeDoor for {patron.Person.FullName} must walk instead of staying IndoorsOffStage");
                    Check.Equal(homeDoor.Id, now.TargetAnchor.Id,
                        "bedtime walker from inn must target their HomeDoor");
                    double distFromInn = double.Hypot(now.WorldPos.X - innWalkable.X, now.WorldPos.Z - innWalkable.Z);
                    double distFromHome = HorzDist(homeDoor.WorldPos, now.WorldPos);
                    Check.That(distFromInn < 0.75 && distFromHome > 8.0,
                        $"bedtime transition must emerge at InnDoor ({distFromInn:F2}m from inn, {distFromHome:F2}m from home)");
                    sawWalkHome = true;
                }

                for (int tick = 0; tick < 8; tick++)
                    bedtimeSim.Update(portSite, _ => portRoster, t, EnvironmentChannels.Clear, arrival, 1, 0.25, enforceRange: false);

                ActiveTownPersonSnapshot afterWalk = bedtimeSim.AllPeople().Single(p => p.Person.Id == patron.Person.Id);
                prevState = afterWalk.State;
                prevDoorId = afterWalk.DoorAnchor.Id;
                if (sawWalkHome && afterWalk.State == TownPersonState.IndoorsOffStage && afterWalk.DoorAnchor.Id == homeDoor.Id)
                {
                    enteredHome = true;
                    break;
                }
            }

            Check.Equal(1, bedtimeSim.Reconciliations, "minute-by-minute evening-to-bedtime steps must not trigger analytical reconciliation");
            Check.That(sawWalkHome, $"inn patron {patron.Person.FullName} must emerge and walk home at bedtime");
            Check.That(enteredHome, $"inn patron {patron.Person.FullName} must arrive at and enter HomeDoor after walking from inn");
            Check.Equal(0, bedtimeSim.StuckRecoveries, "inn-to-home bedtime walk must complete with zero stuck recoveries");
        }
    });
});

Check.Section("PersonRecipeBuilder emits deterministic ~1 KB parahuman/1 JSON recipes without role branching (#11641)", () =>
{
    TownSite site = TownSite.For(Seated("Cedar Run", SettlementKind.Village, -90_000, 75_000, farmed: true), towns, Flat)!;
    TownRoster roster = TownPopulation.Resolve(TestWorldSeed, site, towns, "valley:Cedar Run", culture, people);

    PersonRecord? male = roster.People.FirstOrDefault(p => p.Gender == PersonGender.Male);
    PersonRecord? female = roster.People.FirstOrDefault(p => p.Gender == PersonGender.Female);
    Check.That(male is not null && female is not null, "expected both male and female residents in Cedar Run");

    byte[] clothedA = PersonRecipeBuilder.BuildUtf8(male!, people.Archetypes, includeGarments: true);
    byte[] clothedB = PersonRecipeBuilder.BuildUtf8(male!, people.Archetypes, includeGarments: true);
    byte[] minimal = PersonRecipeBuilder.BuildUtf8(female!, people.Archetypes, includeGarments: false);

    Check.That(clothedA.SequenceEqual(clothedB), "recipe builder must be byte-for-byte deterministic");
    Check.That(clothedA.Length is > 400 and < 2048, $"parahuman/1 recipe should be ~1 KB (got {clothedA.Length} bytes)");

    string clothedText = Encoding.UTF8.GetString(clothedA);
    string minimalText = Encoding.UTF8.GetString(minimal);
    Check.That(clothedText.Contains("\"schema\":\"parahuman/1\"", StringComparison.Ordinal)
        && clothedText.Contains("\"surfaceMode\":\"styled\"", StringComparison.Ordinal)
        && clothedText.Contains("\"amiga-pixel\"", StringComparison.Ordinal)
        && clothedText.Contains("\"nearest\":true", StringComparison.Ordinal)
        && clothedText.Contains("\"irisPx\":9", StringComparison.Ordinal)
        && clothedText.Contains("\"body.height\":", StringComparison.Ordinal)
        && clothedText.Contains("\"body.weight\":", StringComparison.Ordinal)
        && clothedText.Contains("\"frame.headSize\":", StringComparison.Ordinal)
        && !clothedText.Contains("\"body.proportions\":0.8", StringComparison.Ordinal)
        && clothedText.Contains("\"outfit.cloakColor\":\"#", StringComparison.Ordinal)
        && clothedText.Contains("\"garmentTextures\":{", StringComparison.Ordinal),
        "clothed recipe must carry parahuman/1 schema, surfaceMode=styled, grounded body.height/body.weight/frame.headSize/proportions, garmentTextures, outfit.cloakColor, and amiga-pixel nearest/irisPx=9 defaults");
    Check.That(!minimalText.Contains("\"garmentTextures\"", StringComparison.Ordinal)
        && !minimalText.Contains("\"garmentTints\"", StringComparison.Ordinal),
        "minimal/unclothed baseline recipe omits garmentTextures and garmentTints cleanly");

    // Every -tintable garment texture must always be paired with a matching hex entry in garmentTints (#11654).
    int tintableGarmentCount = 0;
    int tintedWardrobeCount = 0;
    foreach (PersonRecord p in roster.People)
    {
        using System.Text.Json.JsonDocument doc = System.Text.Json.JsonDocument.Parse(PersonRecipeBuilder.BuildUtf8(p, people.Archetypes, includeGarments: true));
        System.Text.Json.JsonElement root = doc.RootElement;
        if (root.TryGetProperty("garmentTextures", out System.Text.Json.JsonElement gt))
        {
            bool hasTints = root.TryGetProperty("garmentTints", out System.Text.Json.JsonElement tints);
            foreach (System.Text.Json.JsonProperty slot in gt.EnumerateObject())
            {
                if (slot.Value.GetString()?.EndsWith("-tintable", StringComparison.Ordinal) == true)
                {
                    tintableGarmentCount++;
                    Check.That(hasTints && tints.TryGetProperty(slot.Name, out System.Text.Json.JsonElement dye)
                        && dye.GetString()?.StartsWith('#') == true,
                        $"tintable garment {slot.Name}={slot.Value.GetString()} must have a hex garmentTints entry");
                }
            }
        }
        if (root.TryGetProperty("wardrobeTints", out _))
            tintedWardrobeCount++;
    }
    Check.That(tintableGarmentCount > 0, "roster should exercise runtime dye-tinted -tintable 1840s garments (#11654)");
    Check.That(tintedWardrobeCount > 0, "roster should exercise runtime dye-tinted hats/neckwear via wardrobeTints (#11654)");
});

Check.Section("Coherent data-driven archetype ensembles: all 12 archetypes, 2400 seeds, 0 collisions & notable pinning (#11711)", () =>
{
    Check.That(people.Archetypes is not null, "PeopleCatalog.Read(ProductContent) must load staged overlay archetypes");
    ParahumanArchetypeCatalog archetypes = people.Archetypes!;
    Check.Equal(12, archetypes.All.Count, "all 12 1840s archetypes must be loaded from staged overlay");

    // Every profile in looks.json must resolve to a real staged archetype and valid preferred ensembles.
    foreach (LookProfileSpec prof in people.Looks.Profiles.Values)
    {
        Check.That(archetypes.TryGet(prof.ArchetypeId, out ParahumanArchetype arch),
            $"looks.json profile '{prof.Id}' references unknown archetype '{prof.ArchetypeId}'");
        foreach (string ensId in prof.PreferredEnsembles)
            Check.That(arch.Ensembles.ContainsKey(ensId), $"profile '{prof.Id}' references unknown ensemble '{ensId}' on '{prof.ArchetypeId}'");
    }

    // Stress-test 200 seeds per archetype (2,400 rolls total): verify 0 collisions, valid asset IDs, tintable coverage, and live poncho cloak support (#11712).
    int checkedRolls = 0;
    int ponchoRolls = 0;
    foreach (ParahumanArchetype arch in archetypes.All.Values.OrderBy(a => a.Id, StringComparer.Ordinal))
    {
        Check.That(arch.EnsembleList.Length >= 2, $"archetype '{arch.Id}' should define at least 2 coherent ensembles");
        for (ulong s = 1; s <= 200; s++)
        {
            PersonLookSpec synthLook = new(
                ProfileId: $"stress-{arch.Id}",
                ArchetypeId: arch.Id,
                SkinMode: "amiga-pixel",
                IrisPx: 9,
                HeightMetres: arch.Gender == PersonGender.Male ? 1.78 : 1.64,
                AgeParam: (s % 5) switch { 0 => 0.20, 4 => 0.78, _ => 0.42 },
                MuscleParam: 0.45,
                FatParam: 0.25,
                SkinTone: "#ddb496",
                HairColour: "#3b2a1e",
                EyeColour: "#4d6a7a",
                PaletteId: "slate-blue",
                AccentColour: "#4c6278",
                GarmentSlots: new Dictionary<string, string>(),
                WardrobeTags: []);

            byte[] bytes = PersonRecipeBuilder.BuildUtf8(synthLook, arch.Gender, (s * 2654435761UL) ^ (ulong)arch.Id.GetHashCode(StringComparison.Ordinal), archetypes, includeGarments: true);
            Check.That(bytes.Length is > 350 and < 2048, $"recipe size out of range for {arch.Id} seed {s}: {bytes.Length}B");

            using System.Text.Json.JsonDocument doc = System.Text.Json.JsonDocument.Parse(bytes);
            System.Text.Json.JsonElement root = doc.RootElement;
            System.Text.Json.JsonElement prm = root.GetProperty("params");
            string top = prm.GetProperty("outfit.top").GetString()!;
            string bottom = prm.GetProperty("outfit.bottom").GetString()!;
            string cloak = prm.GetProperty("outfit.cloak").GetString()!;
            string belt = prm.GetProperty("outfit.belt").GetString()!;
            bool hasRigidBelt = root.GetProperty("wardrobe").TryGetProperty("belt", out _);

            Check.That(!(top == "robe" && (bottom == "long-skirt" || cloak is "coat" or "waistcoat")),
                $"robe collision on {arch.Id} seed {s}: top={top} bottom={bottom} cloak={cloak}");
            Check.That(!(cloak == "apron" && (belt != "none" || hasRigidBelt)),
                $"apron belt collision on {arch.Id} seed {s}: belt={belt} rigidBelt={hasRigidBelt}");
            Check.That(!(top == "robe" && arch.Gender == PersonGender.Female && hasRigidBelt),
                $"female robe dress must omit rigid 3D belt on {arch.Id} seed {s}");
            if (cloak == "poncho") ponchoRolls++;

            if (root.TryGetProperty("garmentTextures", out System.Text.Json.JsonElement gt))
            {
                bool hasTints = root.TryGetProperty("garmentTints", out System.Text.Json.JsonElement tints);
                foreach (System.Text.Json.JsonProperty slot in gt.EnumerateObject())
                {
                    string texId = slot.Value.GetString()!;
                    Check.That(archetypes.KnownGarments.Contains(texId), $"unknown garment texture '{texId}' on {arch.Id}");
                    if (archetypes.IsGarmentTintable(texId))
                        Check.That(hasTints && tints.TryGetProperty(slot.Name, out _), $"missing garmentTints.{slot.Name} for '{texId}'");
                }
            }

            foreach (System.Text.Json.JsonProperty wSlot in root.GetProperty("wardrobe").EnumerateObject())
            {
                string pieceId = wSlot.Value.GetString()!;
                Check.That(archetypes.KnownWardrobe.Contains(pieceId), $"unknown wardrobe piece '{pieceId}' on {arch.Id}");
            }

            checkedRolls++;
        }
    }
    Check.Equal(2400, checkedRolls, "expected 2,400 archetype rolls validated");
    Check.That(ponchoRolls > 0, $"expected live poncho rolls across 2,400 archetype draws once guard lifted (#11712, got {ponchoRolls})");

    // Notable signature pinning: Chief Reckoner Gideon Caldwell must always wear formal official attire (never flannel) across 50 world seeds.
    Settlement portLee = Seated("Port Lee", SettlementKind.Port, -183_801, 133_434, capital: true);
    for (ulong ws = 1; ws <= 50; ws++)
    {
        IReadOnlyList<ResolvedNotable> notables = WorldNotables.ResolveAll(ws, [portLee], people);
        ResolvedNotable gideon = notables.First(n => n.Spec.Id == "port-lee-chief-reckoner");
        Check.Equal("townsman-scholar", gideon.Notable.Look.ProfileId, "Gideon Caldwell pinned to townsman-scholar");
        Check.Equal("wy-town-official", gideon.Notable.Look.ArchetypeId, "Gideon Caldwell uses wy-town-official");
        Check.Equal("chief-reckoner-frock", gideon.Notable.Look.EnsembleId, "Gideon Caldwell pinned to chief-reckoner-frock");
        string gideonJson = Encoding.UTF8.GetString(PersonRecipeBuilder.BuildUtf8(gideon.Notable.Look, gideon.Notable.Gender, gideon.Notable.RecipeSeed, archetypes, includeGarments: true));
        Check.That(!gideonJson.Contains("flannel", StringComparison.OrdinalIgnoreCase),
            $"Chief Reckoner Gideon Caldwell must never roll lumberjack flannel (seed {ws})");
        Check.That(gideonJson.Contains("\"outfit.cloak\":\"coat\"", StringComparison.Ordinal),
            $"Chief Reckoner Gideon Caldwell must wear formal frock coat (seed {ws})");
    }
});

Check.Section("Townsfolk 3-tier animation catalog, validation & periodic idle variety (#11720)", () =>
{
    PeopleAnimationsConfig anim = people.Animations;
    Check.Equal("people/parahuman/townsfolk.clips.glb", anim.ClipPackPath, "animations.json targets townsfolk.clips.glb");
    Check.Equal(21, anim.Clips.Length, "animations.json declares all 21 audited Mixamo + retargeted UAL clips");
    Check.That(anim.States.Count >= 13, $"expected at least 13 declarative states (got {anim.States.Count})");
    foreach (string requiredState in new[]
    {
        "locomotion.walk", "locomotion.stroll", "locomotion.hurry",
        "idle.default", "idle.work", "idle.errand", "idle.midday", "idle.evening-social", "idle.morning-yard",
        "idle.talk", "idle.sit", "idle.kneel", "idle.lantern",
    })
    {
        Check.That(anim.States.ContainsKey(requiredState), $"missing required state '{requiredState}' in animations.json");
    }

    foreach (string requiredLayer in new[]
    {
        "upper-body-work", "upper-body-crossed", "upper-body-talk", "upper-body-interact", "upper-body-lantern", "additive-idle-breathe",
    })
    {
        Check.That(anim.Layers.TryGetValue(requiredLayer, out PeopleAnimationLayerSpec? layer)
            && layer.JointWeights.Count > 0, $"missing or empty layer '{requiredLayer}' in animations.json");
    }

    Check.That(anim.PoseControls.LookAtMaxDistanceMetres > 5f && anim.PoseControls.LookAtMaxYawDegrees is > 10f and <= 60f,
        "poseControls look-at bounds must be sensible");

    // Validation guard: undeclared clip references must fail fast.
    bool threwBadClip = false;
    try
    {
        PeopleAnimationsConfig.Read("""
        {
          "clipPack": "people/parahuman/townsfolk.clips.glb",
          "defaults": { "fadeSeconds": 0.2, "animateDistanceMetres": 75, "idleVariationMinSeconds": 9, "idleVariationMaxSeconds": 18, "hurryStrideThreshold": 1.35 },
          "clips": ["idle"],
          "states": {
            "locomotion.walk": { "fadeSeconds": 0.2, "minRate": 0.8, "maxRate": 1.2, "choices": [{ "clip": "missing_clip", "weight": 1 }] },
            "locomotion.stroll": { "fadeSeconds": 0.2, "minRate": 0.8, "maxRate": 1.2, "choices": [{ "clip": "idle", "weight": 1 }] },
            "idle.default": { "fadeSeconds": 0.2, "minRate": 0.8, "maxRate": 1.2, "choices": [{ "clip": "idle", "weight": 1 }] }
          },
          "layers": {},
          "poseControls": { "lookAtEnabled": true, "lookAtMaxDistanceMetres": 14, "lookAtMaxYawDegrees": 38, "lookAtMaxPitchDegrees": 18, "lookAtNeckShare": 0.35, "lookAtHeadShare": 0.65, "lookAtBlendSpeed": 5.5 }
        }
        """);
    }
    catch (InvalidDataException) { threwBadClip = true; }
    Check.That(threwBadClip, "PeopleAnimationsConfig.Read must reject undeclared clip IDs");

    // Locomotion & periodic idle variation check (zero role branching).
    Settlement village = Seated("Cedar Run", SettlementKind.Village, -90_000, 75_000, farmed: true);
    TownSite site = TownSite.For(village, towns, Flat)!;
    TownRoster roster = TownPopulation.Resolve(TestWorldSeed, site, towns, "valley:Cedar Run", culture, people);
    var resident = roster.People[0];

    TownAnchor anchor = default!;
    ActiveTownPersonSnapshot walkSnap = new(resident, TownPersonState.Walking, Vector3.Zero, 0f, 1.0f, "errand", "", anchor, anchor);
    ActiveTownPersonSnapshot strollSnap = new(resident, TownPersonState.Walking, Vector3.Zero, 0f, 0.85f, "stroll", "", anchor, anchor);
    ActiveTownPersonSnapshot hurrySnap = new(resident, TownPersonState.Walking, Vector3.Zero, 0f, 1.60f, "errand", "", anchor, anchor);
    ActiveTownPersonSnapshot workIdleSnap = new(resident, TownPersonState.Anchored, Vector3.Zero, 0f, 0f, "work", "", anchor, anchor);

    (string walkClip, _, _) = PeoplePresence.SelectClip(walkSnap, anim, variantEpoch: 0);
    (string strollClip, _, _) = PeoplePresence.SelectClip(strollSnap, anim, variantEpoch: 0);
    (string hurryClip, _, _) = PeoplePresence.SelectClip(hurrySnap, anim, variantEpoch: 0);
    Check.That(walkClip is "walk" or "walk_gentle" or "walk_easy" or "walk_formal", $"walk gait selected unexpected clip '{walkClip}'");
    Check.That(strollClip is "stroll" or "stroll_gentle" or "walk_formal", $"stroll gait selected unexpected clip '{strollClip}'");
    Check.Equal("hurry", hurryClip, "hurry stride threshold selects hurry clip");

    HashSet<string> idleVarieties = [];
    for (int epoch = 0; epoch < 24; epoch++)
        idleVarieties.Add(PeoplePresence.SelectClip(workIdleSnap, anim, variantEpoch: epoch).ClipId);
    Check.That(idleVarieties.Count >= 3, $"periodic idle cycling should vary across clips (got [{string.Join(", ", idleVarieties)}])");
});

Check.Section("PeoplePresence loads base bundle + 1840s overlay + Mixamo clips, animates visible Low crowds, and builds Medium 3D portraits (#11641)", () =>
{
    Settlement village = Seated("Cedar Run", SettlementKind.Village, -90_000, 75_000, farmed: true);
    TownSite site = TownSite.For(village, towns, Flat)!;
    TownRoster roster = TownPopulation.Resolve(TestWorldSeed, site, towns, "valley:Cedar Run", culture, people);
    Vector3 origin = new((float)site.Frame.X, 0f, (float)site.Frame.Z);
    Vector3 arrival = new((float)site.Arrival.X, (float)PadHeight, (float)site.Arrival.Z);

    using EngineTestHost host = EngineTestHost.Create(new EngineTestHostOptions { Content = files });
    host.Call(engine =>
    {
        SpatialSession session = engine.Spatial.CreateSession(new SpatialSessionConfig(1.0, 16, VoxelSurfaceMode.GreedyCubes));
        UploadTownCollision(engine, session, site, towns, content, origin);

        TownPeopleNavigation nav = new(engine, session, w => w - origin, l => l + origin, Flat);
        TownPeopleSim sim = new(towns, people, nav, Flat, new TownActors().Folk);
        WorldTime midday = new(Day: 1, DayFraction: 10.0 / 24.0);
        sim.Update(site, _ => roster, midday, EnvironmentChannels.Clear, arrival, collisionRevision: 1, deltaSeconds: 0.1, enforceRange: false);

        IReadOnlyList<ActiveTownPersonSnapshot> visible = sim.VisiblePeople();
        Check.That(visible.Count > 0, "expected outdoors residents at 10:00 in Cedar Run");

        // Cap test sample to 4 visible residents (male + female mix) so EngineTestHost stays fast in CI while testing real crowd flow.
        List<ActiveTownPersonSnapshot> sample = [.. visible.Take(4)];
        // Place player 3 m in front of sample[0] along its facing yaw so Tier 3 head/neck look-at engages cleanly (#11720).
        Vector3 facing0 = new(MathF.Sin(sample[0].YawRadians), 0f, MathF.Cos(sample[0].YawRadians));
        Vector3 nearPlayer = sample[0].WorldPos + (facing0 * 3f) + new Vector3(0.75f, 0f, 0f);

        using PeoplePresence presence = new(engine, w => w - origin, people.Archetypes, people.Animations, deferredBodies: false, includeGarments: true);
        presence.Sync(site.Key, sample, nearPlayer);

        Check.That(presence.ResourcesReady, $"PeoplePresence should open base bundle & clip pack cleanly (err={presence.InitError})");
        Check.That(presence.OverlayLoaded, "PeoplePresence should layer Wandering Years 1840s overlay via ExtendBundle");
        Check.Equal(sample.Count, presence.ReadyBodyCount, "all sampled CharacterLod.Low bodies must build cleanly");
        Check.Equal(0, presence.FailedBodyCount, "no resident body build should fail");
        Check.That(presence.Readout().Contains("clips=21", StringComparison.Ordinal),
            $"PeoplePresence readout should report 21 clips (got: {presence.Readout()})");

        AppearanceFact[] facts = presence.Facts(visible: true);
        Check.Equal(sample.Count, facts.Length, "Facts emits one AppearanceFact per ready visible resident");
        Check.That(facts.All(f => f.ObjectId >= ProductIds.PeopleAppearanceBase
            && f.ObjectId < ProductIds.PeopleAppearanceBase + (ulong)ProductIds.PeopleAppearanceLimit),
            "people appearance IDs must stay inside ProductIds.PeopleAppearanceBase range");

        // Publish snapshot and drive Tier 1 base playback + Tier 3 head/neck look-at while visible/watched (#11720).
        engine.Graphics.PublishSnapshot(facts);
        presence.AfterAppearanceSnapshot(drawn: true, deltaSeconds: 0.25);
        Check.Equal(sample.Count, presence.AnimatingCount, "all nearby visible residents should play direct lowercase clips");
        Check.That(presence.LookAtCount >= 1, $"nearby resident facing player within 14 m should engage Tier 3 SetPose look-at (readout: {presence.Readout()})");

        // Tier 2 masked upper-body layer via SetLayers (#11720).
        Check.That(presence.TrySetLayer(sample[0].Person.Id, "upper-body-crossed", timeSeconds: 0.4f, weightScale: 0.75f),
            "TrySetLayer should accept declared upper-body-crossed layer");
        presence.AfterAppearanceSnapshot(drawn: true, deltaSeconds: 0.25);
        Check.That(presence.LayeredCount >= 1, "active masked layer must register on resident");
        Check.That(presence.TryGetDebugState(sample[0].Person.Id, out PersonPresenceDebugState st0)
            && st0.ActiveLayer == "upper-body-crossed" && st0.LookAtActive,
            $"debug state must reflect active layer and look-at (layer={st0.ActiveLayer}, lookAt={st0.LookAtActive})");
        Check.That(presence.TrySetLayer(sample[0].Person.Id, null), "TrySetLayer(null) clears explicit layer override");
        presence.AfterAppearanceSnapshot(drawn: true, deltaSeconds: 0.25);
        Check.That(presence.TryGetDebugState(sample[0].Person.Id, out PersonPresenceDebugState st0Cleared)
            && st0Cleared.ActiveLayer != "upper-body-crossed",
            $"clearing explicit layer must drop upper-body-crossed (got '{st0Cleared.ActiveLayer}')");

        // Visibility gating (#10569/#10014): when not drawn (e.g. map open / unwatched), animation pauses immediately.
        presence.AfterAppearanceSnapshot(drawn: false);
        Check.Equal(0, presence.AnimatingCount, "animation must pause when scene is not drawn");

        // Distance gating: moving player > 75 m away pauses distant crowd animation & clears layers/look-at even while drawn.
        presence.Sync(site.Key, sample, nearPlayer + new Vector3(150f, 0f, 0f));
        presence.AfterAppearanceSnapshot(drawn: true, deltaSeconds: 0.25);
        Check.Equal(0, presence.AnimatingCount, "animation must pause beyond AnimateDistanceMetres");
        Check.Equal(0, presence.LayeredCount, "Tier 2 layers must clear when player moves beyond AnimateDistanceMetres");
        Check.Equal(0, presence.LookAtCount, "Tier 3 look-at must clear when player moves beyond LookAtMaxDistanceMetres");

        // Reserved 3D Portrait Seam (#11641): Medium body carries 8 facial morph targets and accepts SetPortrait + SetGaze.
        CharacterBody? portraitBody = presence.CreatePortraitBody(sample[0].Person, withGarments: true);
        Check.That(portraitBody is { Ready: true } && portraitBody.Value.Height > 1.0f,
            "Medium 3D portrait body must build ready with realistic human height");
        string[] morphTargets = [.. engine.Animation.ReadMorphTargets(portraitBody!.Value.Mesh).ToArray().Select(t => t.Name)];
        Check.That(morphTargets.Length == 8
            && morphTargets.Contains("blink_L")
            && morphTargets.Contains("mouth_open")
            && morphTargets.Contains("brow_furrow"),
            $"Medium portrait body must expose 8 facial morph targets (got [{string.Join(", ", morphTargets)}])");

        Appearance portraitAppearance = engine.Animation.CreateAnimatedMeshAppearance(new(portraitBody.Value.Mesh));
        engine.Graphics.PublishSnapshot([new AppearanceFact(ProductIds.PeoplePortraitId, false, 0,
            new Transform(Vector3.Zero, Quaternion.Identity, Vector3.One), portraitAppearance, true, RenderLayer.Scene)]);
        AnimationInstance portraitInstance = engine.Animation.CreateInstance(new(portraitAppearance, ProductIds.PeoplePortraitId));
        presence.ApplyPortrait(portraitInstance, CharacterMood.Happy, speechLevel: 0.65f, autoBlink: true, gazeYawDegrees: 12f, gazePitchDegrees: -4f);
        engine.Characters.ClearPortrait(portraitInstance);

        // Clean teardown: publish empty snapshot before disposing instances/appearances/meshes.
        presence.ReleaseTown();
        engine.Graphics.PublishSnapshot(ReadOnlySpan<AppearanceFact>.Empty);
        presence.AfterAppearanceSnapshot(drawn: false);
        portraitInstance.Dispose();
        portraitAppearance.Dispose();
        portraitBody.Value.Mesh.Dispose();
        Check.Equal(0, presence.ActiveBodyCount, "ReleaseTown must cleanly retire all active resident bodies");
    });
});

Check.Section("PeoplePresence allocates unique ObjectIds across resident turnover wraps and defers recycling until retirement flush (#11641)", () =>
{
    // 1. Full ProductIds.PeopleAppearanceLimit wrap test (retaining slot 0 past creation 1,025+).
    PeoplePresence.AppearanceIdPool pool = new(ProductIds.PeopleAppearanceBase, ProductIds.PeopleAppearanceLimit);
    Check.That(pool.TryRent(out ulong retainedId), "first resident rents slot 0 cleanly");
    Check.Equal(ProductIds.PeopleAppearanceBase, retainedId, "first rented ID starts at PeopleAppearanceBase");

    int wraps = ProductIds.PeopleAppearanceLimit + 64;
    for (int i = 0; i < wraps; i++)
    {
        Check.That(pool.TryRent(out ulong transientId), $"transient rent #{i + 1} succeeds");
        Check.That(transientId != retainedId, $"transient rent #{i + 1} must never collide with retained ID across wrap");
        Check.That(transientId >= ProductIds.PeopleAppearanceBase
            && transientId < ProductIds.PeopleAppearanceBase + (ulong)ProductIds.PeopleAppearanceLimit,
            "rented ID stays inside ProductIds.PeopleAppearanceBase range");
        pool.Release(transientId);
    }

    Check.Equal(1, pool.AllocatedCount, "only retained resident remains allocated after releasing transient IDs");

    // 2. End-to-end PeoplePresence turnover regression with real EngineTestHost snapshots across multiple wraps (slotLimit=4).
    Settlement village = Seated("Cedar Run", SettlementKind.Village, -90_000, 75_000, farmed: true);
    TownSite site = TownSite.For(village, towns, Flat)!;
    TownRoster roster = TownPopulation.Resolve(TestWorldSeed, site, towns, "valley:Cedar Run", culture, people);
    Vector3 origin = new((float)site.Frame.X, 0f, (float)site.Frame.Z);
    Vector3 arrival = new((float)site.Arrival.X, (float)PadHeight, (float)site.Arrival.Z);

    using EngineTestHost host = EngineTestHost.Create(new EngineTestHostOptions { Content = files });
    host.Call(engine =>
    {
        SpatialSession session = engine.Spatial.CreateSession(new SpatialSessionConfig(1.0, 16, VoxelSurfaceMode.GreedyCubes));
        UploadTownCollision(engine, session, site, towns, content, origin);

        TownPeopleNavigation nav = new(engine, session, w => w - origin, l => l + origin, Flat);
        TownPeopleSim sim = new(towns, people, nav, Flat, new TownActors().Folk);
        sim.Update(site, _ => roster, new WorldTime(1, 10.0 / 24.0), EnvironmentChannels.Clear, arrival, 1, 0.1, enforceRange: false);

        IReadOnlyList<ActiveTownPersonSnapshot> visible = sim.VisiblePeople();
        Check.That(visible.Count >= 3, "expected at least 3 visible residents in Cedar Run for turnover regression");

        ActiveTownPersonSnapshot residentA = visible[0];
        ActiveTownPersonSnapshot residentB = visible[1];
        ActiveTownPersonSnapshot residentC = visible[2];
        Vector3 nearPlayer = residentA.WorldPos + new Vector3(2f, 0f, 2f);

        using PeoplePresence presence = new(engine, w => w - origin, deferredBodies: false, includeGarments: false, slotLimit: 4);

        // Initial frame: retain resident A while resident B enters.
        presence.Sync(site.Key, [residentA, residentB], nearPlayer);
        AppearanceFact[] initialFacts = presence.Facts(visible: true);
        Check.Equal(2, initialFacts.Length, "both A and B emit facts initially");
        Check.Equal(2, initialFacts.Select(f => f.ObjectId).Distinct().Count(), "initial facts have distinct ObjectIds");
        ulong residentAId = initialFacts[0].ObjectId;
        engine.Graphics.PublishSnapshot(initialFacts);
        presence.AfterAppearanceSnapshot(drawn: true);

        // Repeatedly retire and re-add resident B 12 times (3 full wraps of slotLimit=4) while resident A stays retained.
        for (int cycle = 0; cycle < 12; cycle++)
        {
            // Retire B (A stays).
            presence.Sync(site.Key, [residentA], nearPlayer);
            AppearanceFact[] onlyA = presence.Facts(visible: true);
            Check.Equal(1, onlyA.Length, $"cycle {cycle}: only A emits fact while B is indoors");
            Check.Equal(residentAId, onlyA[0].ObjectId, $"cycle {cycle}: retained resident A preserves its ObjectId");
            engine.Graphics.PublishSnapshot(onlyA);
            presence.AfterAppearanceSnapshot(drawn: true);

            // Re-add B alongside retained A.
            presence.Sync(site.Key, [residentA, residentB], nearPlayer);
            AppearanceFact[] both = presence.Facts(visible: true);
            Check.Equal(2, both.Length, $"cycle {cycle}: both A and re-added B emit facts");
            Check.Equal(2, both.Select(f => f.ObjectId).Distinct().Count(),
                $"cycle {cycle}: live AppearanceFact.ObjectIds must stay unique across allocator wrap");
            Check.That(both.Any(f => f.ObjectId == residentAId), $"cycle {cycle}: retained resident A keeps its original ObjectId");
            engine.Graphics.PublishSnapshot(both);
            presence.AfterAppearanceSnapshot(drawn: true);
            Check.Equal(2, presence.AnimatingCount, $"cycle {cycle}: both residents animate on distinct object identities");
        }

        // Same-frame turnover before FlushRetired: swap B out and C in on the same Sync so B's ID is pending retirement
        // and MUST NOT be handed to C until after PublishSnapshot + AfterAppearanceSnapshot flush B.
        ulong bIdBeforeSwap = presence.Facts(visible: true).Single(f => f.ObjectId != residentAId).ObjectId;
        presence.Sync(site.Key, [residentA, residentC], nearPlayer);
        AppearanceFact[] withC = presence.Facts(visible: true);
        Check.Equal(2, withC.Length, "same-frame swap emits facts for A and C");
        ulong cId = withC.Single(f => f.ObjectId != residentAId).ObjectId;
        Check.That(cId != residentAId && cId != bIdBeforeSwap,
            "newly created resident C must not reuse retained A's ID or pending-retirement B's ID before FlushRetired");
        engine.Graphics.PublishSnapshot(withC);
        presence.AfterAppearanceSnapshot(drawn: true);

        presence.ReleaseTown();
        engine.Graphics.PublishSnapshot(ReadOnlySpan<AppearanceFact>.Empty);
        presence.AfterAppearanceSnapshot(drawn: false);
    });
});

Check.Section("WorldNotables resolves Port Lee Reckoning House figures and circulating fellow explorers cleanly (#11642)", () =>
{
    Check.That(people.Notables.Count >= 6, "notables.json should define initial Port Lee notables and trail explorers");
    string notablesJson = content.ReadText(PeopleCatalog.NotablesFile);
    Check.Throws<InvalidDataException>(() => PeopleCatalog.Read(
        content.ReadText(PeopleCatalog.SettlementsFile),
        content.ReadText(PeopleCatalog.RolesFile),
        content.ReadText(PeopleCatalog.CulturesFile),
        content.ReadText(PeopleCatalog.LooksFile),
        content.ReadText(PeopleCatalog.SchedulesFile),
        culture,
        notablesJson.Replace("\"reckoner\"", "\"no-such-role\"")),
        "notables referencing unknown role must fail");

    Settlement[] worldSettlements =
    [
        Seated("Port Lee", SettlementKind.Port, -1000, -1000, capital: true, farmed: false),
        Seated("Stonebridge", SettlementKind.Town, 0, 0, farmed: true),
        Seated("Cedar Run", SettlementKind.Village, 1000, 1000, farmed: true),
        Seated("Cairn Post", SettlementKind.TradingPost, 2000, 2000, farmed: false, inland: true),
    ];

    // Build a real TrailNetwork with 90-degree bends and a multi-arm junction so TrailPaths applies 3 passes of
    // corner-cutting + lateral wander (connecting Port Lee <-> Stonebridge <-> Cedar Run, leaving Cairn Post off-network) (#11642).
    LandGrid trailGrid = new(Segments: 20, Spacing: 250.0, Radius: 2500.0);
    TrailNetwork trails = new(trailGrid);
    int nPort = (6 * 21) + 6;      // (-1000, -1000)
    int nElbow1 = (6 * 21) + 10;   // (0, -1000)  -- 90-degree bend (1000 m x 1000 m)
    int nStone = (10 * 21) + 10;   // (0, 0)      -- settlement + 3-way junction
    int nElbow2 = (10 * 21) + 14;  // (1000, 0)   -- second 90-degree bend
    int nCedar = (14 * 21) + 14;   // (1000, 1000)
    int nSpur = (12 * 21) + 8;     // (-500, 500) -- 3rd arm off Stonebridge junction
    trails.Begin(worldSettlements[0].Key, nPort);
    trails.Begin(worldSettlements[1].Key, nStone);
    trails.Begin(worldSettlements[2].Key, nCedar);
    trails.Add(new TrailRoute(worldSettlements[0].Key, worldSettlements[1].Key, [nPort, nElbow1, nStone], 2000.0, 0, 0, 0, 0));
    trails.Add(new TrailRoute(worldSettlements[1].Key, worldSettlements[2].Key, [nStone, nElbow2, nCedar], 2000.0, 0, 0, 0, 0));
    trails.Add(new TrailRoute(worldSettlements[1].Key, TrailRouter.TrailSide, [nStone, nSpur], 707.1, 0, 0, 0, 0));

    TrailPaths paths = Walked(trails);

    static double DistanceToWalkedPaths(TrailPaths walked, double x, double z)
    {
        double bestSq = double.PositiveInfinity;
        foreach ((int _, (double X, double Z)[] pts) in walked.Paths)
        {
            for (int i = 0; i + 1 < pts.Length; i++)
            {
                double ax = pts[i].X, az = pts[i].Z, dx = pts[i + 1].X - ax, dz = pts[i + 1].Z - az;
                double lenSq = (dx * dx) + (dz * dz);
                double t = lenSq > 0 ? Math.Clamp((((x - ax) * dx) + ((z - az) * dz)) / lenSq, 0, 1) : 0;
                double ex = x - ax - (dx * t), ez = z - az - (dz * t);
                double distSq = (ex * ex) + (ez * ez);
                if (distSq < bestSq) bestSq = distSq;
            }
        }

        return Math.Sqrt(bestSq);
    }

    IReadOnlyList<ResolvedNotable> resolved = WorldNotables.ResolveAll(TestWorldSeed, worldSettlements, people, paths);
    Check.Equal(people.Notables.Count, resolved.Count, "every notable spec resolves deterministically");

    ResolvedNotable chiefReckoner = resolved.First(n => n.Spec.Id == "port-lee-chief-reckoner");
    Check.Equal("town:Port Lee", chiefReckoner.Notable.HomeSettlementKey, "Chief Reckoner anchors to Capital Port Lee");
    Check.Equal("townsman-scholar", chiefReckoner.Notable.Look.ProfileId, "Chief Reckoner picks scholar look profile");
    Check.That(chiefReckoner.Notable.Look.GarmentSlots.ContainsKey("satchel"), "scholar/explorer profiles carry surveyor satchel");
    Check.Equal("reckoning-house", chiefReckoner.Spec.WorkSlot, "Chief Reckoner spec targets the reckoning-house office slot");

    // Verify itinerant explorer resolves legs exclusively over TrailNetwork.Walked geometry (bent legs + multi-chain
    // junctions + forward/reverse directions), and materializes on the trodden trail when near the player.
    ResolvedNotable explorer = resolved.First(n => n.Spec.Itinerant);
    Check.That(explorer.CircuitSettlementKeys.Length == 3,
        $"trail-connected circuit must span the 3 trailed settlements (got {explorer.CircuitSettlementKeys.Length})");
    Check.That(!explorer.CircuitSettlementKeys.Contains(worldSettlements[3].Key),
        "TrailNetwork circuit must not include settlements unconnected by overland trails");
    Check.That(explorer.CircuitLegs.Length == explorer.CircuitSettlementKeys.Length
        && explorer.CircuitLegs.All(leg => leg.ResolvedOnTrailNetwork && leg.Waypoints.Length > 8 && leg.LengthMetres > 1000),
        "every itinerary leg must carry smoothed TrailPaths waypoints resolved on TrailNetwork");

    foreach (TrailLeg leg in explorer.CircuitLegs)
    {
        int fromNode = trails.Places[leg.FromKey];
        int toNode = trails.Places[leg.ToKey];
        Check.That(double.Hypot(leg.Waypoints[0].X - trailGrid.X(fromNode), leg.Waypoints[0].Z - trailGrid.Z(fromNode)) < 1e-6
            && double.Hypot(leg.Waypoints[^1].X - trailGrid.X(toNode), leg.Waypoints[^1].Z - trailGrid.Z(toNode)) < 1e-6,
            $"leg {leg.RouteId} endpoints must match FromKey -> ToKey in exact travel direction");

        for (int s = 0; s <= 20; s++)
        {
            TrailPosition pos = WorldNotables.SampleLeg(leg, s / 20.0);
            double offTrail = DistanceToWalkedPaths(paths, pos.X, pos.Z);
            Check.That(offTrail < 1e-6 && paths.IsTrodden(pos.X, pos.Z),
                $"leg {leg.RouteId} at progress {pos.Progress:F2} must sit directly on TrailPaths geometry (off={offTrail:F4}m)");
        }
    }

    // Specifically verify a 90-degree bent leg (Port Lee <-> Stonebridge) stays inside the smoothed curve at midpoint,
    // far from the raw lattice elbow (0, -1000) which sits ~177 m off the drawn trail (#11642 review R11642-4).
    TrailLeg? bentLeg = explorer.CircuitLegs.FirstOrDefault(l =>
        (l.FromKey == worldSettlements[0].Key && l.ToKey == worldSettlements[1].Key)
        || (l.FromKey == worldSettlements[1].Key && l.ToKey == worldSettlements[0].Key));
    Check.That(bentLeg is not null, "expected explorer circuit to traverse the 90-degree bent Port Lee <-> Stonebridge leg");
    if (bentLeg is not null)
    {
        TrailPosition mid = WorldNotables.SampleLeg(bentLeg, 0.5);
        double distFromRawCorner = double.Hypot(mid.X - trailGrid.X(nElbow1), mid.Z - trailGrid.Z(nElbow1));
        Check.That(paths.IsTrodden(mid.X, mid.Z) && distFromRawCorner > 100.0,
            $"bent leg midpoint must follow the smoothed TrailPaths curve (distFromRawCorner={distFromRawCorner:F1}m, trodden={paths.IsTrodden(mid.X, mid.Z)})");
    }

    HashSet<string> visitedTowns = new(StringComparer.Ordinal);
    long? sampleTrailDay = null;
    for (long day = 0; day < 20; day++)
    {
        NotableWhereabouts where = WorldNotables.Locate(explorer, TestWorldSeed, day);
        if (where.Kind == NotableLocationKind.AtSettlement && where.SettlementKey is not null) visitedTowns.Add(where.SettlementKey);
        if (where.Kind == NotableLocationKind.OnTrail && where.ActiveLeg is not null && where.TrailAt is not null)
            sampleTrailDay ??= day;
    }

    Check.That(visitedTowns.Count >= 2 && sampleTrailDay is not null,
        $"explorer circuit must alternate between multiple trail-connected settlements ({visitedTowns.Count}) and resolved trail legs");

    WorldTime morning = new(sampleTrailDay!.Value, 0.15);
    WorldTime evening = new(sampleTrailDay.Value, 0.85);
    NotableWhereabouts startPos = WorldNotables.Locate(explorer, TestWorldSeed, morning);
    NotableWhereabouts endPos = WorldNotables.Locate(explorer, TestWorldSeed, evening);
    Check.That(startPos.TrailAt is { } p0 && endPos.TrailAt is { } p1 && p1.Progress > p0.Progress
        && double.Hypot(p1.X - p0.X, p1.Z - p0.Z) > 200.0
        && paths.IsTrodden(p0.X, p0.Z) && paths.IsTrodden(p1.X, p1.Z),
        "OnTrail whereabouts must interpolate continuous world coordinates directly along TrailPaths");

    // Player standing near the interpolated trail coordinate sees the traveller walking right on the drawn trail; far away hides them.
    Vector3 nearRoad = new((float)startPos.TrailAt!.Value.X + 10f, (float)PadHeight, (float)startPos.TrailAt.Value.Z);
    TrailFolk trail = new(new TownActors().Folk, people, Flat, _ => null, Dry);
    trail.Update(resolved, TestWorldSeed, morning, nearRoad, 0);
    IReadOnlyList<ActiveTownPersonSnapshot> nearTravellers = trail.People();
    ActiveTownPersonSnapshot? liveExplorer = nearTravellers.FirstOrDefault(t => t.Person.Id == explorer.Notable.Id);
    Check.That(liveExplorer is { State: TownPersonState.Walking, Activity: "stroll" }
        && paths.IsTrodden(liveExplorer.Value.WorldPos.X, liveExplorer.Value.WorldPos.Z),
        "an explorer near the player walks on the drawn trail");
    trail.Update(resolved, TestWorldSeed, morning, nearRoad + new Vector3(10_000f, 0f, 0f), 0);
    Check.That(trail.People().All(t => t.Person.Id != explorer.Notable.Id), "and is gone once the player is out of reach");

});

Check.Section("Civic/office town blocks, workplace binding, retired legacy keepers, and 3D PeoplePortraitView (#11642)", () =>
{
    // Verify legacy placeholder towns/people.json is fully retired.
    Check.That(!files.ContainsKey("towns/people.json"), "legacy content/game/towns/people.json must be retired");

    // Verify new civic/office town blocks pass TownBlock.Problems cleanly.
    bool hasReckoning = towns.Blocks.TryGetValue("reckoning-house", out TownBlock? reckoningBlock);
    bool hasCivicHall = towns.Blocks.TryGetValue("civic-hall", out TownBlock? civicHallBlock);
    Check.That(hasReckoning && hasCivicHall,
        "reckoning-house and civic-hall town blocks must be loaded in TownContent");
    Check.Equal(0, reckoningBlock!.Problems(towns.Kit, [.. towns.Services.Keys]).Count, "reckoning-house block must pass TownBlock.Problems");
    Check.Equal(0, civicHallBlock!.Problems(towns.Kit, [.. towns.Services.Keys]).Count, "civic-hall block must pass TownBlock.Problems");

    Settlement port = Seated("Port Lee", SettlementKind.Port, -183_800, 133_400, capital: true, farmed: false);
    TownSite portSite = TownSite.For(port, towns, Flat)!;
    TownAnchorSet portAnchors = TownAnchors.Build(portSite, towns, 0);
    Check.That(portAnchors.FindWorkSlot("reckoning-house") is not null && portAnchors.FindWorkSlot("harbour-office") is not null,
        "Port Lee must expose dedicated reckoning-house and harbour-office workplace anchors");
    TownRoster portRoster = TownPopulation.Resolve(TestWorldSeed, portSite, towns, "valley:Port Lee", culture, people);

    // Service keepers bridge directly to deterministic People residents without legacy TownSite.Keepers.
    PersonRecord? innKeeper = WorldNotables.ResolveServiceKeeper(portRoster, "inn");
    PersonRecord? provKeeper = WorldNotables.ResolveServiceKeeper(portRoster, "provisioner");
    Check.That(innKeeper is not null && provKeeper is not null, "Port Lee must resolve real People residents for inn and provisioner");
    Check.That(innKeeper!.Id != provKeeper!.Id, "distinct services resolve distinct residents when staffed");

    TownServices bridgedServices = new(towns, portSite, svc => WorldNotables.ResolveServiceKeeper(portRoster, svc)?.FullName);
    TownServiceUiFacts described = bridgedServices.Describe("inn", new TownConditions(false, false, true), _ => null);
    Check.Equal(innKeeper.FullName, described.Speaker, "TownServices speaker comes from Modules/People/ resident");
    Check.That(!described.Text.Contains("{host}", StringComparison.Ordinal), "bridged dialogue substitutes {host} cleanly");

    // Verify anchored Port Lee notables bind directly to reckoning-house and harbour-office work anchors (non-overlapping posts).
    IReadOnlyList<ResolvedNotable> notables = WorldNotables.ResolveAll(TestWorldSeed, [port], people);
    IReadOnlyList<PersonRecord> visitors = WorldNotables.VisitorsAt(portSite, portAnchors, notables, TestWorldSeed, day: 1, people);
    PersonRecord gideon = visitors.First(v => v.Id == TownPopulation.NotablePersonId("port-lee-chief-reckoner"));
    PersonRecord miriam = visitors.First(v => v.Id == TownPopulation.NotablePersonId("port-lee-almanac-clerk"));
    PersonRecord mateo = visitors.First(v => v.Id == TownPopulation.NotablePersonId("port-lee-harbour-factor"));
    Check.That(gideon.Work is { Slot: "reckoning-house", PostId: "chief" }, "Chief Reckoner must bind to reckoning-house/chief");
    Check.That(miriam.Work is { Slot: "reckoning-house", PostId: "assistant" }, "Almanac Clerk must bind to reckoning-house/assistant");
    Check.That(mateo.Work is { Slot: "harbour-office", PostId: "chief" }, "Harbour Factor must bind to harbour-office/chief");
    TownAnchor gideonPost = portAnchors.WorkAnchorFor(gideon.Work!, gideon.Id.Value)!;
    TownAnchor miriamPost = portAnchors.WorkAnchorFor(miriam.Work!, miriam.Id.Value)!;
    foreach (var officer in new[] { gideon, miriam, mateo })
    {
        var door = portAnchors.HomeDoorFor(officer.Work!);
        var post = portAnchors.WorkAnchorFor(officer.Work!, officer.Id.Value)!;
        double forward = (post.WorldPos.X - door.WorldPos.X) * Math.Sin(door.YawRadians)
            + (post.WorldPos.Z - door.WorldPos.Z) * Math.Cos(door.YawRadians);
        Check.That(forward >= 0.9, $"{officer.FullName} stands past the outer tread");
    }
    Check.That(double.Hypot(gideonPost.WorldPos.X - miriamPost.WorldPos.X, gideonPost.WorldPos.Z - miriamPost.WorldPos.Z) >= 0.8,
        "Chief Reckoner and Almanac Clerk must occupy distinct non-overlapping posts at the Reckoning House");

    // Full EngineTestHost check: visiting notables join TownPeopleSim + PeoplePresence, TownPresence emits zero legacy
    // figures without any suppression toggle, and PeoplePortraitView renders a 3D CharacterLod.Medium portrait.
    Vector3 origin = new((float)portSite.Frame.X, 0f, (float)portSite.Frame.Z);
    Vector3 arrival = new((float)portSite.Arrival.X, (float)PadHeight, (float)portSite.Arrival.Z);

    using EngineTestHost host = EngineTestHost.Create(new EngineTestHostOptions { Content = files });
    host.Call(engine =>
    {
        SpatialSession session = engine.Spatial.CreateSession(new SpatialSessionConfig(1.0, 16, VoxelSurfaceMode.GreedyCubes));
        UploadTownCollision(engine, session, portSite, towns, content, origin);

        TownPeopleNavigation nav = new(engine, session, w => w - origin, l => l + origin, Flat);
        TownPeopleSim sim = new(towns, people, nav, Flat, new TownActors().Folk);
        WorldTime midday = new(Day: 1, DayFraction: 10.0 / 24.0);
        sim.Update(portSite, _ => portRoster, midday, EnvironmentChannels.Clear, arrival, collisionRevision: 1, deltaSeconds: 0.1, enforceRange: false, notables: notables);

        Check.That(sim.TotalCount > portRoster.People.Count,
            $"Port Lee live sim should include anchored notables (total={sim.TotalCount} > base={portRoster.People.Count})");
        Check.That(sim.AllPeople().Any(p => p.Person.Id == TownPopulation.NotablePersonId("port-lee-chief-reckoner")),
            "Chief Reckoner Gideon Caldwell must be present in Port Lee");

        // Verify TownPresence has retired legacy 2D figures cleanly.
        WorldFrame frame = new();
        using TownPresence townPresence = new(engine, towns, frame, Flat);
        townPresence.Follow([portSite], arrival.X, arrival.Z);
        Check.That(!townPresence.Readout.Contains("figures=", StringComparison.Ordinal),
            "TownPresence must not emit legacy 2D PartsRig door figures");

        // Verify 3D PeoplePortraitView builds, composes camera over mainCamera, talks, and tears down cleanly.
        CameraQueries.TryLookAtPose(new Vector3(0, 2, 5), Vector3.Zero, 0f, out CameraPose mainPose);
        using Camera mainCamera = engine.CameraView.CreateCamera(new CameraDescriptor(
            mainPose, CameraBasisMode.Derived, default,
            new CameraProjection(CameraProjectionKind.Perspective, 70d, 0d, 0.05d, 100d),
            CameraViewports.Full));
        engine.CameraView.SetActiveCamera(mainCamera);

        using PeoplePresence presence = new(engine, w => w - origin, people.Archetypes, deferredBodies: false, includeGarments: true);
        using PeoplePortraitView portraitView = new(engine);
        portraitView.Show(presence, innKeeper, isTalking: true, mainCamera);
        Check.That(portraitView.Active && portraitView.ShownPersonId == innKeeper.Id && portraitView.Readout == "parahuman:talk",
            "PeoplePortraitView should activate Medium 3D portrait for service keeper");
        AppearanceFact[] portraitFacts = portraitView.Facts();
        Check.Equal(1, portraitFacts.Length, "active portrait emits one AppearanceFact");
        engine.Graphics.PublishSnapshot(portraitFacts);
        portraitView.AfterAppearanceSnapshot(presence);

        // Change outfits on a live keeper without changing the resident ID or closing the conversation.
        FittedFrame[] frames = FittedFrame.Read(content.ReadText(FittedWardrobe.Catalog), content.ReadText(FittedWardrobe.Bodies));
        Lazy<FittedFrame[]> wardrobeFrames = new(() => frames);
        var signatures = frames.SelectMany(f => f.Signatures.Values).ToArray();
        Check.Equal(people.Notables.Count, signatures.Length, "every named person has one signature fit");
        Check.Equal(signatures.Length, signatures.Select(s => s.Face.Id).Distinct().Count(), "each notable has a private head");
        var mainCast = FittedFrame.ForTown(frames, portRoster.People, portRoster.Kind);
        var adultCast = FittedFrame.ForTown(frames, portRoster.People.Where(p => p.AgeBand != PersonAgeBand.Child), portRoster.Kind);
        foreach (var (id, fit) in adultCast)
            Check.Equal(fit, mainCast[id], "children never displace an adult identity");
        var localChildren = portRoster.People.Where(p => p.AgeBand == PersonAgeBand.Child).ToArray();
        Check.That(localChildren.Select(c => c.Look.Childhood).ToHashSet().SetEquals(ChildBand.All),
            "the seed-19 Port Lee families exercise all three age bands");
        var sources = frames.SelectMany(f => f.Children).ToDictionary(f => f.Face.Id, f => f.Source);
        Check.Equal(localChildren.Length, localChildren.Select(p => sources[mainCast[p.Id].Face.Id]).Distinct().Count(),
            "different ages of the same source are still a repeat in Port Lee");
        var reversedChildren = FittedFrame.ForTown(frames, localChildren.Reverse());
        foreach (var child in localChildren)
        {
            var look = mainCast[child.Id];
            Check.Equal(look, reversedChildren[child.Id], "roster ordering never reshuffles children");
            var home = portRoster.Households.Single(h => h.Id == child.HouseholdId);
            Check.That(home.Members.Contains(child.Id) && home.Surname == child.Surname &&
                home.Members.Any(id => portRoster.Find(id)?.AgeBand != PersonAgeBand.Child),
                "a child shares their family's home and name");
            Check.That(portRoster.WorkPosts.All(post => post.AssigneeId != child.Id),
                "children cannot fill work posts");
            Check.That(look.Body.HeightCm == child.Look.Childhood!.HeightCm && look.Face.Age == child.Look.Childhood.Id &&
                look.EyeColour == child.Look.EyeColour && look.Beard == "none" && look.Kit == null,
                "town and portrait share child stage, body and eye paint");
        }
        foreach (var childFrame in frames)
        foreach (var band in ChildBand.All)
        {
            var options = childFrame.Children.Where(c => c.Face.Age == band.Id).ToArray();
            Check.That(options.Select(f => f.Source).Distinct().Count() >= 3, $"at least three faces per gender for {band.Id}");
            var crowd = Enumerable.Range(1, options.Length * 2 + 1).Select(n => localChildren[0] with
            {
                Gender = childFrame.Gender,
                Id = new PersonId((ulong)n),
                RecipeSeed = (ulong)n,
                Look = localChildren[0].Look with { Childhood = band },
            }).ToArray();
            var looks = FittedFrame.ForTown(frames, crowd).Values;
            var counts = looks.GroupBy(l => l.Face.Id).Select(g => g.Count()).ToArray();
            Check.That(counts.Length == options.Length && counts.Max() - counts.Min() <= 1,
                "balance repeats when there are more children than heads");
            Check.That(looks.Select(l => l.Hair).Distinct().Count() > 1 && looks.Select(l => l.Cut.Id).Distinct().Count() > 1,
                "crowds change hair and garments as well as dyes");
            foreach (var option in options)
            {
                var head = option.Face;
                Check.That(head.Hair.Distinct().Count() >= 2 && option.Cuts.Select(c => c.Id).Distinct().Count() >= 2,
                    "each child's head can change both outfit and hair");
                var winter = option.Winter;
                var kit = winter.Kits.Single();
                Check.That(kit.Hat != null && kit.Neck != null, "winter gear includes a fitted cap and scarf");
                string[] pieces = [head.Town, head.Portrait, head.Id + ".clips.glb",
                    winter.Mesh, $"gear/{head.Id}-{kit.Hat}.glb", $"gear/{head.Id}-{kit.Neck}.glb",
                    .. head.Hair.Select(style => $"groom/{head.Id}-{style}-hat.glb"),
                    .. option.Cuts.Select(c => c.Mesh), .. head.Hair.Select(style => $"groom/{head.Id}-{style}.glb")];
                foreach (string file in pieces)
                    Check.That(files.ContainsKey(FittedWardrobe.Root + file), "child piece staged: " + file);
            }
        }
        var visitingCast = FittedFrame.ForTown(frames, sim.ActiveRoster!.People, portRoster.Kind);
        foreach (var entry in mainCast)
            Check.Equal(entry.Value, visitingCast[entry.Key], "named visitors never displace a local face");
        var namedPeople = WorldNotables.ResolveAll(TestWorldSeed, RecordedWorld().Item1, people);
        Check.Equal(people.Notables.Count, namedPeople.Count, "the sample world has all named identities");
        foreach (var entry in namedPeople)
        {
            WorldNotable n = entry.Notable;
            var person = innKeeper with { Id = n.Id, Origin = PersonOriginKind.Notable, Gender = n.Gender,
                AgeBand = n.AgeBand, RecipeSeed = n.RecipeSeed, Look = n.Look };
            var look = FittedFrame.ForResident(frames, person)!;
            Check.That(look != null && look.Cut.Ensemble == n.Look.EnsembleId && look.EyeColour == n.Look.EyeColour &&
                look.Face.TownPool == null && look.Face.Fits(n.AgeBand), "signature appearance for " + n.FullName);
            if (!entry.Spec.Itinerant) continue;
            var traveller = WorldNotables.OnTrail(n, entry.CircuitLegs[0], people);
            var step = sim.VisiblePeople()[0] with { Person = traveller, State = TownPersonState.Walking };
            presence.Fittings.Cast(null, wardrobeFrames, travellers: [step]);
            Check.Equal(look!, presence.FittedFor(n.Id)!, "the same signature on a road without any town");
            presence.Fittings.Cast(portRoster with { People = [.. portRoster.People, person] }, wardrobeFrames);
            Check.Equal(look!, presence.FittedFor(n.Id)!, "a visitor keeps the same build and face on arrival");
        }
        using (PeoplePresence automatic = new(engine, w => w - origin))
        {
            automatic.Fittings.Cast(sim.ActiveRoster, wardrobeFrames);
            var standing = sim.VisiblePeople().First(p => p.Person.Id == gideon.Id);
            foreach (var state in new[] { TownPersonState.Anchored, TownPersonState.Down, TownPersonState.Rising, TownPersonState.Walking })
            {
                automatic.Sync(portSite.Key, [standing with { State = state, Fallen = state == TownPersonState.Down ? 1 : 0.5f }], arrival);
                var facts = automatic.Facts(true);
                Check.That(!automatic.ResourcesReady && facts.Length >= 3, "a fitted notable never opens the old character bundle");
                engine.Graphics.PublishSnapshot(facts);
                automatic.AfterAppearanceSnapshot(true);
                Check.That(automatic.Fittings.TryRead(gideon.Id, out var motion) &&
                    motion.Clip == (state is TownPersonState.Down or TownPersonState.Rising ? "fall" :
                        state == TownPersonState.Walking ? "Walk" : "Standing-Idle"), "fitted pose follows " + state);
            }
            engine.Graphics.PublishSnapshot(ReadOnlySpan<AppearanceFact>.Empty);
            automatic.AfterAppearanceSnapshot(false);
        }
        presence.Fittings.Cast(portRoster, wardrobeFrames);
        foreach (var child in localChildren)
        {
            var look = mainCast[child.Id];
            portraitView.Show(presence, child, isTalking: true, mainCamera);
            Check.Equal($"fitted:{look.Key}:talk", portraitView.Readout, "the portrait uses the actual child resident");
            var portrait = portraitView.Facts();
            Check.Equal(4, portrait.Length, "child portrait has a head, hair, clothes and a backdrop");
            engine.Graphics.PublishSnapshot(portrait);
            portraitView.AfterAppearanceSnapshot(presence, 0.1);
        }
        var firstChild = localChildren[0];
        Check.Equal(0, presence.Fittings.PreviewWinter(frames, innKeeper.Id), "no child cuts on adults");
        Check.Equal(1, presence.Fittings.PreviewWinter(frames, firstChild.Id), "preview just one child");
        Check.That(localChildren.Skip(1).All(c => presence.FittedFor(c.Id) == mainCast[c.Id]),
            "one winter fitting leaves the rest of town alone");
        Check.Equal(localChildren.Length, presence.Fittings.PreviewWinter(frames), "all three bands have winter clothes");
        foreach (var child in localChildren)
        {
            var normal = mainCast[child.Id];
            var warm = presence.FittedFor(child.Id)!;
            Check.That(warm.Face == normal.Face && warm.Body == normal.Body && warm.Hair == normal.Hair &&
                warm.EyeColour == normal.EyeColour && warm.Headwear == HatFit.Blocked &&
                warm.Cut != normal.Cut && warm.HairMesh != normal.HairMesh,
                "bundle up without changing the child or flattening the everyday hair");
            portraitView.Show(presence, child, isTalking: true, mainCamera);
            Check.Equal($"fitted:{warm.Key}:talk", portraitView.Readout, "winter portrait uses the same child fit");
            var dressed = portraitView.Facts();
            Check.Equal(6, dressed.Length, "head, pressed hair, clothes, cap, scarf and portrait backdrop");
            engine.Graphics.PublishSnapshot(dressed);
            portraitView.AfterAppearanceSnapshot(presence, 0.1);
        }
        Check.That(adultCast.All(entry => presence.FittedFor(entry.Key) == entry.Value), "winter trial preserves adult fittings");
        presence.Fittings.Cast(portRoster, wardrobeFrames, reset: true);
        Check.That(localChildren.All(c => presence.FittedFor(c.Id) == mainCast[c.Id]), "seed restores the everyday cast");
        var keeperFit = presence.FittedFor(innKeeper.Id)!;
        Check.That(keeperFit.Body == frames.Single(f => f.Id == keeperFit.Frame).Bodies.Pick(innKeeper.RecipeSeed, portRoster.Kind),
            "the regular Port Lee keeper gets a stable body from the urban mix");
        portraitView.Show(presence, innKeeper, isTalking: true, mainCamera);
        Check.Equal($"fitted:{keeperFit.Key}:talk", portraitView.Readout, "a normal conversation uses the town casting");
        engine.Graphics.PublishSnapshot(portraitView.Facts());
        portraitView.AfterAppearanceSnapshot(presence);
        presence.Fittings.Assigned.Clear();
        presence.Fittings.Cast(portRoster, wardrobeFrames);
        Check.That(presence.Fittings.Assigned.Count == 0, "off survives the next frame");
        presence.Fittings.Cast(portRoster, wardrobeFrames, reset: true);
        Check.Equal(keeperFit, presence.FittedFor(innKeeper.Id)!, "seeding again restores the same build, grooming and outfit");
        presence.Fittings.Cast(null, wardrobeFrames);
        Check.That(presence.Fittings.Assigned.Count == 0, "leaving releases the cast");
        PersonRecord dockhand = innKeeper with
        {
            Origin = PersonOriginKind.TownSlot,
            Gender = PersonGender.Male,
            AgeBand = PersonAgeBand.Adult,
            Look = innKeeper.Look with { ProfileId = "townsman-dockside", EnsembleId = null },
        };
        Check.That(FittedFrame.ForResident(frames, dockhand)?.Cut.Id == "tartan", "a dockhand uses a working cut");
        var palette = people.Looks.EyeColours.Values.ToArray();
        for (int i = 0; i < palette.Length; i++)
        {
            Check.Equal(palette[i], people.Looks.Eyes((i + 0.5) / palette.Length), "each eye colour gets one equal interval");
            Check.That(files.ContainsKey(FittedWardrobe.Root + "eyes/" + palette[i][1..] + ".png"), "every iris has shared paint");
        }
        // Make everyone request exactly the same initial look. There are
        // enough residents to fill this particular pool more than twice.
        var first = FittedFrame.ForResident(frames, dockhand)!;
        var twinPool = frames.Single(f => f.Id == first.Frame).Faces
            .Where(face => face.Fits(dockhand.AgeBand) && face.TownPool == first.Face.TownPool).ToArray();
        var twins = Enumerable.Range(1, 2 * twinPool.Length + 1).Select(i => dockhand with
        {
            Id = new PersonId((ulong)i),
            Look = dockhand.Look with { EyeColour = palette[i % palette.Length] }
        }).ToArray();
        var cast = FittedFrame.ForTown(frames, twins);
        var reversed = FittedFrame.ForTown(frames, twins.Reverse());
        var usage = cast.Values.GroupBy(l => l.Face).Select(g => g.Count()).ToArray();
        Check.That(usage.Length == twinPool.Length && usage.Max() - usage.Min() == 1, "use every eligible head before repeating one");
        foreach (var twin in twins)
        {
            var look = cast[twin.Id];
            Check.That(look == reversed[twin.Id] && look.Face.TownPool == first.Face.TownPool &&
                look.Face.Fits(twin.AgeBand) && look.Cut == first.Cut && look.Dye == first.Dye &&
                look.Kit == first.Kit && look.EyeColour == twin.Look.EyeColour,
                "town casting is independent of enumeration order and preserves pool, clothing and both eyes");
        }
        Check.That(FittedFrame.ForResident(frames, dockhand with { Origin = PersonOriginKind.Notable }) == null,
            "the automatic trial preserves named outfits");
        Check.That(FittedFrame.ForResident(frames, dockhand with { Gender = PersonGender.Female }) == null,
            "the men's frame stays within its fitted group");
        Check.That(FittedFrame.ForResident(frames, dockhand with { AgeBand = PersonAgeBand.Child }) == null,
            "a child cannot inherit the adult frame");
        PersonRecord scholar = dockhand with
        {
            Gender = PersonGender.Female,
            Look = dockhand.Look with { ProfileId = "townswoman-scholar" },
        };
        FittedLook? fieldLook = FittedFrame.ForResident(frames, scholar);
        Check.That(fieldLook?.Face.Fits(scholar.AgeBand) == true && fieldLook == FittedFrame.ForResident(frames.Reverse(), scholar),
            "the scholar keeps an age-compatible identity regardless of frame order");
        foreach (var wearer in new[] { dockhand, scholar })
        foreach (var age in new[] { PersonAgeBand.YoungAdult, PersonAgeBand.Adult, PersonAgeBand.MiddleAged, PersonAgeBand.Elder })
        {
            const int samples = 4096;
            var sampleFrame = frames.Single(f => f.Gender == wearer.Gender);
            var eligible = sampleFrame.Faces.Where(f => f.Fits(age) && f.TownPool != null).ToArray();
            var picks = Enumerable.Range(0, samples).Select(n =>
                FittedFrame.ForResident(frames, wearer with { AgeBand = age, RecipeSeed = (ulong)n })!.Face).ToArray();
            Check.That(picks.ToHashSet().SetEquals(eligible), $"all and only eligible town faces appear for {wearer.Gender} {age}");
            foreach (var (pool, weight) in sampleFrame.TownWeights)
            {
                double share = (double)picks.Count(f => f.TownPool == pool) / samples;
                Check.That(Math.Abs(share - weight / sampleFrame.TownWeights.Values.Sum()) < 0.03,
                    $"{wearer.Gender} {age} samples {pool} by weight, independent of the number of faces ({share:P1})");
            }
        }
        foreach (var frameFit in frames)
        foreach (var trade in frameFit.Outfits.Where(c => c.Ensemble != null))
        {
            var worker = dockhand with
            {
                Gender = frameFit.Gender,
                Look = dockhand.Look with { ProfileId = trade.Profiles[0], EnsembleId = trade.Ensemble }
            };
            var fittedTrade = FittedFrame.ForResident(frames, worker);
            Check.That(fittedTrade?.Cut.Ensemble == trade.Ensemble && fittedTrade == FittedFrame.ForResident(frames, worker),
                $"the exact {trade.Ensemble} choice takes priority with a repeatable fabric and dye");
            var other = worker with { Look = worker.Look with { EnsembleId = null } };
            Check.That(FittedFrame.ForResident(frames, other)?.Cut.Ensemble is null,
                "a shared town profile alone cannot select a trade apron");
            Check.That(FittedFrame.ForResident(frames, worker with { Origin = PersonOriginKind.Notable }) is null,
                "a mapped ensemble still preserves a notable's own outfit");
        }
        var dayLooks = Enumerable.Range(0, 256).Select(seed => FittedFrame.ForResident(frames, scholar with
        {
            RecipeSeed = (ulong)seed,
            Look = scholar.Look with { ProfileId = "townswoman-working", EnsembleId = "parlor-day-dress" }
        })).ToArray();
        Check.That(dayLooks.All(l => l?.Cut.Ensemble == "parlor-day-dress") &&
            dayLooks.Select(l => (l!.Cut.Id, l.Dye.Id)).Distinct().Count() == frames.SelectMany(f => f.Outfits)
                .Where(c => c.Ensemble == "parlor-day-dress").Sum(c => c.Dyes.Length),
            "the seeded dress trial reaches every print and palette without selecting another outfit");
        Check.That(FittedFrame.ForResident(frames, scholar with { Origin = PersonOriginKind.Notable }) == null &&
            FittedFrame.ForResident(frames, scholar with { AgeBand = PersonAgeBand.Child }) == null,
            "the women's frame preserves signature outfits and child looks");

        PersonRecord local = portRoster.People.First(p => p.Id != innKeeper.Id);
        PersonRecord? Select(string query) =>
            FittedResidents.FindTarget(portRoster, query, ["inn"], _ => innKeeper);
        Check.That(Select(local.Id.ShortHex)?.Id == local.Id, "a resident ID never falls back to another keeper");
        Check.That(Select("missing-person") == null, "a typo leaves all residents unchanged");
        Check.That(Select("INN")?.Id == innKeeper.Id, "an actual service resolves its keeper");

        foreach (FittedFrame bodyFrame in frames)
        foreach (FittedFace face in bodyFrame.Faces)
        foreach (FittedCut cut in bodyFrame.Outfits)
        foreach (FittedDye dye in cut.Dyes)
        foreach (var kit in cut.Kits.Select(k => k.Id).DefaultIfEmpty())
        {
            FittedLook selected = bodyFrame.Resolve(innKeeper.RecipeSeed, face.Id, cut.Id, dye.Id, kit)!;
            presence.Fittings.Assigned[innKeeper.Id] = selected;
            portraitView.Show(presence, innKeeper, isTalking: true, mainCamera);
            Check.Equal($"fitted:{selected.Key}:talk", portraitView.Readout, "the portrait uses the wearer's recipe");
            AppearanceFact[] fitted = portraitView.Facts();
            Check.Equal(4 + (selected.BeardMesh is null ? 0 : 1) + selected.Accessories().Count(), fitted.Length,
                "the portrait adds a backdrop to the same grooming, clothes, headwear, glasses and carried gear");
            engine.Graphics.PublishSnapshot(fitted);
            portraitView.AfterAppearanceSnapshot(presence, 0.1);
        }
        presence.Fittings.Assigned.Clear();

        // Switch to resting and then hide cleanly.
        portraitView.Show(presence, innKeeper, isTalking: false, mainCamera);
        Check.Equal("parahuman:rest", portraitView.Readout, "portrait transitions cleanly to resting speechLevel=0");
        portraitView.Hide(mainCamera);
        engine.Graphics.PublishSnapshot(ReadOnlySpan<AppearanceFact>.Empty);
        portraitView.AfterAppearanceSnapshot(presence);
        Check.That(!portraitView.Active && portraitView.Readout == "none", "Hide clears active 3D portrait cleanly");

        townPresence.Release();
        engine.Graphics.PublishSnapshot(ReadOnlySpan<AppearanceFact>.Empty);
        townPresence.AfterAppearanceSnapshot();
    });
});

Check.Section("SimulationTimeControl and SimulationTickDriver drive/pause active world ticks and suppress diagnostic saves (#11666)", () =>
{
    SimulationTimeControl control = new();
    Check.Equal(1d, control.Scale, "default simulation scale is 1x");
    Check.That(!control.Paused && !control.FastForward && !control.ShouldSuppressSaves && control.WeatherPreset == WeatherOverridePreset.Auto && control.WeatherOverrideChannels is null,
        "initial SimulationTimeControl runs 1x with auto weather and saves enabled");

    Check.That(!control.TrySetScale(-1d) && !control.TrySetScale(61d) && !control.TrySetScale(double.NaN),
        "out-of-range and NaN scales are refused");
    Check.That(control.TrySetScale(0d) && control.Paused && !control.FastForward && control.ShouldSuppressSaves, "scale=0 sets Paused and suppresses saves");
    Check.That(control.TrySetScale(30d) && !control.Paused && control.FastForward && control.ShouldSuppressSaves, "scale=30 sets FastForward and suppresses saves");

    // Verify bounded sub-step splitting & maxSteps capping.
    List<double> slices = [];
    (int steps, double applied) = SimulationTimeControl.AdvanceSubSteps(1.1d, slices.Add);
    Check.Equal(5, steps, "1.1 s splits into 5 sub-steps (4 x 0.25 + 0.10)");
    Check.That(Math.Abs(applied - 1.1d) < 1e-9 && slices.All(dt => dt > 0d && dt <= SimulationTimeControl.MaxSubStepSeconds + 1e-9),
        "every sub-step stays within MaxSubStepSeconds (0.25 s)");
    (int cappedSteps, double cappedApplied) = SimulationTimeControl.AdvanceSubSteps(20d, _ => { }, maxSteps: SimulationTimeControl.MaxSubStepsPerFrame);
    Check.Equal(SimulationTimeControl.MaxSubStepsPerFrame, cappedSteps, "maxSteps caps per-frame sub-step count");
    Check.That(Math.Abs(cappedApplied - (SimulationTimeControl.MaxSubStepsPerFrame * SimulationTimeControl.MaxSubStepSeconds)) < 1e-9,
        "capped applied time matches maxSteps * MaxSubStepSeconds");

    // Verify weather override presets & validation.
    foreach (string preset in new[] { "clear", "light-rain", "heavy-rain", "storm", "cold", "auto" })
        Check.That(control.TrySetWeatherPreset(preset), $"weather override preset '{preset}' parses cleanly");
    Check.That(!control.TrySetWeatherPreset("monsoon"), "unknown weather override preset is rejected");

    // Full real-owner integration over real PersistenceRoot:
    // WorldConditionsModule + SurvivalRules/ProductSaveSlot + RiverStage/ProductSaveSlot + TownPeopleSim
    // driven through the shared SimulationTickDriver (pause, 30x fast-forward, debug.time.step, weather override, Dispose).
    Settlement village = Seated("Cedar Run", SettlementKind.Village, -90_000, 75_000, farmed: true);
    TownSite site = TownSite.For(village, towns, Flat)!;
    TownRoster roster = TownPopulation.Resolve(TestWorldSeed, site, towns, "valley:Cedar Run", culture, people);
    Vector3 origin = new((float)site.Frame.X, 0f, (float)site.Frame.Z);
    Vector3 arrival = new((float)site.Arrival.X, (float)PadHeight, (float)site.Arrival.Z);

    string diagRoot = Path.Combine(Path.GetTempPath(), $"craftsurvive-diag-time-{Guid.NewGuid():N}");
    Directory.CreateDirectory(diagRoot);
    try
    {
        using EngineTestHost host = EngineTestHost.Create(new() { PersistenceRoot = diagRoot });
        host.Call(engine =>
        {
            SpatialSession session = engine.Spatial.CreateSession(new SpatialSessionConfig(1.0, 16, VoxelSurfaceMode.GreedyCubes));
            UploadTownCollision(engine, session, site, towns, content, origin);

            SaveIdentity identity = new(1U, TestWorldSeed);
            using ProductStore store = new(engine);
            using ProductUiPublisher ui = new(engine);
            ui.OpenStream();
            WorldConditionsModule conditions = new(engine, store, identity, sky: null, () => false, ui);
            conditions.Start();

            // Put diagnostic session at 04:30 before entering diagnostic mode so we start cleanly pre-dawn.
            control.Reset();
            ProductSaveSlot<WorldConditionsState> conditionsProbe = new(engine, store, SaveManifest.WorldConditions, new WorldConditionsCodec(identity));
            ProductSaveSlot<CarriedItems> survivalSlot = new(engine, store, SaveManifest.PlayerInventory, new InventoryCodec(identity));
            ProductSaveSlot<RiverStageState> riverSlot = new(engine, store, SaveManifest.WaterStage, new RiverStageCodec(identity));

            // Real survival-rules & river-stage autosaving simulation modules exercising the exact save intervals.
            SurvivalSimTestModule survivalModule = new(survivalSlot, () => conditions.Difficulty);
            RiverAutosaveTestModule riverModule = new(riverSlot, () => conditions.Time.Day * 24d + (conditions.Time.DayFraction * 24d));

            TownPeopleNavigation nav = new(engine, session, w => w - origin, l => l + origin, Flat);
            TownPeopleSim sim = new(towns, people, nav, Flat, new TownActors().Folk);

            EnvironmentChannels? activeOverride = null;
            EnvironmentChannels CurrentWeather() => activeOverride ?? EnvironmentChannels.Clear;

            // Advance clock analytically to Day 1 04:30 without saving before starting the diagnostic observation run.
            conditions.Pass((WorldClock.DaySeconds * (1d + (4.5 / 24d))) - (WorldClock.DaySeconds * (conditions.Time.Day + conditions.Time.DayFraction)), save: false);

            // Initial arrival at 04:30 clear: analytical reconciliation #1 places everyone IndoorsOffStage.
            sim.Update(site, _ => roster, conditions.Time, CurrentWeather(), arrival, 1, 0.1, enforceRange: false);
            Check.Equal(1, sim.Reconciliations, "initial pre-dawn arrival performs one analytical reconciliation");
            Check.Equal(roster.People.Count, sim.IndoorsCount, "all residents start asleep indoors at 04:30");

            IProductModule[] simModules = [conditions, survivalModule, riverModule];
            SimulationTickDriver driver = new(
                control,
                store,
                simModules,
                dt => sim.Update(site, _ => roster, conditions.Time, CurrentWeather(), arrival, 1, dt, enforceRange: false));

            TimeDebugModule timeDebug = new(
                control,
                () => true,
                () => conditions.Time,
                simSeconds => driver.StepExplicit(simSeconds),
                ch => activeOverride = ch,
                driver.SyncSavePolicy);

            Check.Equal(DebugCommandStatus.InvalidArguments, timeDebug.Scale(99d).Status, "debug.time.scale rejects > 60x");
            Check.Equal(DebugCommandStatus.InvalidArguments, timeDebug.Step(0d).Status, "debug.time.step rejects <= 0");
            Check.Equal(DebugCommandStatus.InvalidArguments, timeDebug.WeatherOverride("hail").Status, "debug.weather.override rejects unknown preset");

            // 1. Pause (scale = 0): zero ticks reach WorldConditionsModule, SurvivalRules, RiverStage, or TownPeopleSim (R11666-2).
            Check.That(timeDebug.Scale(0d).Succeeded, "debug.time.scale 0 pauses simulation cleanly");
            WorldTime pausedTime = conditions.Time;
            double pausedSatiety = survivalModule.State.Satiety;
            long engineStep = 0;
            const double FrameDt = 1d / 60d;
            for (int f = 0; f < 350; f++)
            {
                engineStep++;
                (int s, double dt) = driver.AdvanceFrame(new ProductStep(engineStep, 1U, FrameDt));
                Check.That(s == 0 && dt == 0d, "paused frame advances zero simulation sub-steps");
            }

            Check.Equal(pausedTime, conditions.Time, "paused WorldConditionsModule does not advance the clock");
            Check.Equal(pausedSatiety, survivalModule.State.Satiety, "paused SurvivalRules.Advance receives zero elapsed time (R11666-2)");
            Check.Equal(0, survivalModule.UpdateCount, "paused survival module receives zero Update calls");
            Check.Equal(0, sim.RoutesDispatched, "paused TownPeopleSim dispatches zero routes");

            // 2. 30x fast-forward through the shared SimulationTickDriver (450 frames @ 60 Hz = 225 s = 4.5 game hours: 04:30 -> 09:00,
            // plus enough sub-steps to cross WorldConditionsModule & SurvivalModule SaveIntervalSteps=300 and RiverStage 6h save).
            Check.That(timeDebug.Scale(30d).Succeeded, "debug.time.scale 30 succeeds");
            for (int f = 0; f < 650; f++)
            {
                engineStep++;
                driver.AdvanceFrame(new ProductStep(engineStep, 1U, FrameDt));
            }

            double expectedFastForwardSeconds = 650 * FrameDt * 30d; // 325 s = 6.5 game hours (04:30 -> 11:00)
            Check.That(Math.Abs(survivalModule.TotalElapsedSeconds - expectedFastForwardSeconds) < 1e-6,
                $"30x fast-forward feeds full simulated seconds ({survivalModule.TotalElapsedSeconds:F2}s vs {expectedFastForwardSeconds:F2}s) to SurvivalRules (R11666-2)");
            Check.That(survivalModule.State.Satiety < pausedSatiety - 1d,
                $"30x fast-forward advances SurvivalState.Satiety proportionally ({pausedSatiety:F2} -> {survivalModule.State.Satiety:F2})");
            Check.Equal(1, sim.Reconciliations, "30x sub-stepped multi-hour fast-forward triggers zero analytical re-reconciliations");
            Check.That(sim.RoutesDispatched > 0 && sim.RoutesCompleted > 0,
                $"30x fast-forward dispatches and completes live Engine walking routes ({sim.RoutesCompleted}/{sim.RoutesDispatched})");
            Check.Equal(0, sim.StuckRecoveries, "30x fast-forward dawn transitions finish with zero stuck recoveries");
            Check.That(sim.OutdoorsCount >= roster.People.Count / 2,
                $"after 30x fast-forward most residents are outdoors (outdoors={sim.OutdoorsCount}/{roster.People.Count})");

            // 3. Explicit debug.time.step under live heavy-rain override advances ALL simulation modules + TownPeopleSim together.
            int outdoorsBeforeRain = sim.OutdoorsCount;
            double survivalElapsedBeforeStep = survivalModule.TotalElapsedSeconds;
            Check.That(timeDebug.WeatherOverride("heavy-rain").Succeeded && activeOverride is { Precipitation: >= 0.75 },
                "debug.weather.override heavy-rain applies continuous heavy rain channels");
            double stepSimSeconds = 25d / (24d * 60d) * WorldClock.DaySeconds;
            DebugCommandResult stepRes = timeDebug.Step(stepSimSeconds);
            Check.That(stepRes.Succeeded, "debug.time.step advances bounded sub-steps cleanly under heavy-rain override");
            Check.That(Math.Abs((survivalModule.TotalElapsedSeconds - survivalElapsedBeforeStep) - stepSimSeconds) < 1e-6,
                "debug.time.step drives SurvivalRules by exact stepped simulation seconds (R11666-2)");
            Check.Equal(1, sim.Reconciliations, "debug.time.step under heavy rain stays on live transition path");
            Check.That(sim.OutdoorsCount < outdoorsBeforeRain && sim.IndoorsCount > 0,
                $"heavy-rain override shelters outdoor residents via live routes (outdoors {outdoorsBeforeRain} -> {sim.OutdoorsCount}, indoors={sim.IndoorsCount})");
            Check.Equal(0, sim.StuckRecoveries, "heavy-rain override shelter routes complete with zero stuck recoveries");

            // 4. Verify ZERO bytes persisted across ALL saving owners (including autosaves and Dispose flushes!) (R11666-1).
            Check.That(store.DiagnosticSavesSuppressed && store.SuppressedSaveAttempts >= 3,
                $"diagnostic policy suppressed autosave attempts from WorldConditions, Survival, and RiverStage (suppressed={store.SuppressedSaveAttempts})");
            Check.That(timeDebug.WeatherOverride("auto").Succeeded && activeOverride is null, "debug.weather.override auto clears override");
            Check.That(timeDebug.Scale(1d).Succeeded && store.DiagnosticSavesSuppressed,
                "returning to 1x after diagnostic fast-forward keeps save suppression latched for the diagnostic session");

            conditions.Dispose();
            survivalModule.Dispose();
            riverModule.Dispose();

            Check.Equal((false, 0), conditionsProbe.Probe(), "WorldConditions save holds 0 bytes after diagnostic run + Dispose (R11666-1)");
            Check.Equal((false, 0), survivalSlot.Probe(), "PlayerInventory (with survival) save holds 0 bytes after diagnostic run + Dispose (R11666-1)");
            Check.Equal((false, 0), riverSlot.Probe(), "WaterStage save holds 0 bytes after diagnostic run + Dispose (R11666-1)");

            control.Reset();
            Check.That(control.Scale == 1d && !control.Paused && !control.FastForward && !control.ShouldSuppressSaves && control.WeatherPreset == WeatherOverridePreset.Auto,
                "Reset restores 1x scale, auto weather, and normal persistence policy");
        });
    }
    finally
    {
        if (Directory.Exists(diagRoot)) Directory.Delete(diagRoot, recursive: true);
    }

    // 5. Control check: normal 1x play without diagnostic controls still persists WorldConditions and Survival cleanly.
    string normalRoot = Path.Combine(Path.GetTempPath(), $"craftsurvive-normal-time-{Guid.NewGuid():N}");
    Directory.CreateDirectory(normalRoot);
    try
    {
        using EngineTestHost normalHost = EngineTestHost.Create(new() { PersistenceRoot = normalRoot });
        normalHost.Call(engine =>
        {
            SaveIdentity identity = new(1U, TestWorldSeed);
            using ProductStore store = new(engine);
            using ProductUiPublisher ui = new(engine);
            ui.OpenStream();
            SimulationTimeControl normalControl = new();
            WorldConditionsModule conditions = new(engine, store, identity, sky: null, () => false, ui);
            conditions.Start();
            ProductSaveSlot<WorldConditionsState> conditionsProbe = new(engine, store, SaveManifest.WorldConditions, new WorldConditionsCodec(identity));
            ProductSaveSlot<CarriedItems> survivalSlot = new(engine, store, SaveManifest.PlayerInventory, new InventoryCodec(identity));
            SurvivalSimTestModule survivalModule = new(survivalSlot, () => conditions.Difficulty);

            SimulationTickDriver normalDriver = new(normalControl, store, [conditions, survivalModule], _ => { });
            for (long s = 1; s <= 350; s++)
                normalDriver.AdvanceFrame(new ProductStep(s, 1U, 1d / 60d));

            Check.That(!store.DiagnosticSavesSuppressed && store.SuppressedSaveAttempts == 0,
                "normal 1x play leaves diagnostic save suppression off");
            (bool condPresent, int condBytes) = conditionsProbe.Probe();
            (bool survPresent, int survBytes) = survivalSlot.Probe();
            Check.That(condPresent && condBytes > 0, $"normal 1x play autosaves WorldConditions ({condBytes} B)");
            Check.That(survPresent && survBytes > 0, $"normal 1x play autosaves PlayerSurvival ({survBytes} B)");
        });
    }
    finally
    {
        if (Directory.Exists(normalRoot)) Directory.Delete(normalRoot, recursive: true);
    }
});

Check.Section("PeopleDebugOverlays emits valid finite geometry for actors, anchors, nav, and trails across live states (#11668)", () =>
{
    Settlement[] settlements =
    [
        Seated("Port Lee", SettlementKind.Port, -1000, -1000, capital: true, farmed: false),
        Seated("Stonebridge", SettlementKind.Town, 0, 0, farmed: true),
        Seated("Cedar Run", SettlementKind.Village, 1000, 1000, farmed: true),
    ];
    LandGrid trailGrid = new(Segments: 20, Spacing: 250.0, Radius: 2500.0);
    TrailNetwork trails = new(trailGrid);
    int nPort = (6 * 21) + 6;
    int nElbow = (6 * 21) + 10;
    int nStone = (10 * 21) + 10;
    int nMid = (12 * 21) + 12;
    int nCedar = (14 * 21) + 14;
    trails.Begin(settlements[0].Key, nPort);
    trails.Begin(settlements[1].Key, nStone);
    trails.Begin(settlements[2].Key, nCedar);
    trails.Add(new TrailRoute(settlements[0].Key, settlements[1].Key, [nPort, nElbow, nStone], 2000.0, 0, 0, 0, 0));
    trails.Add(new TrailRoute(settlements[1].Key, settlements[2].Key, [nStone, nMid, nCedar], 1414.2, 0, 0, 0, 0));

    TrailPaths paths = Walked(trails);
    IReadOnlyList<ResolvedNotable> notables = WorldNotables.ResolveAll(TestWorldSeed, settlements, people, paths);
    ResolvedNotable explorer = notables.First(n => n.Spec.Itinerant);
    WorldTime? trailTime = null;
    TrailPosition? trailPos = null;
    for (long day = 0; day < 20; day++)
    {
        WorldTime candidate = new(day, 0.45);
        NotableWhereabouts where = WorldNotables.Locate(explorer, TestWorldSeed, candidate);
        if (where.Kind == NotableLocationKind.OnTrail && where.TrailAt is TrailPosition tp)
        {
            trailTime = candidate;
            trailPos = tp;
            break;
        }
    }

    Check.That(trailTime is not null && trailPos is not null, "expected an OnTrail day for explorer overlay check");

    TownSite site = TownSite.For(settlements[0], towns, Flat)!;
    TownRoster roster = TownPopulation.Resolve(TestWorldSeed, site, towns, "valley:Port Lee", culture, people);
    Vector3 origin = new((float)site.Frame.X, 0f, (float)site.Frame.Z);
    Vector3 arrival = new((float)site.Arrival.X, (float)PadHeight, (float)site.Arrival.Z);

    static bool IsFiniteOverlay(OverlayItem item) =>
        float.IsFinite(item.A.X) && float.IsFinite(item.A.Y) && float.IsFinite(item.A.Z)
        && float.IsFinite(item.B.X) && float.IsFinite(item.B.Y) && float.IsFinite(item.B.Z)
        && float.IsFinite(item.Size);

    using EngineTestHost host = EngineTestHost.Create();
    host.Call(engine =>
    {
        SpatialSession session = engine.Spatial.CreateSession(new SpatialSessionConfig(1.0, 16, VoxelSurfaceMode.GreedyCubes));
        // Place a thin 0.16 m x 2.0 m fence right along a cell boundary near town arrival so the two
        // flanking cells remain supported on the pad while the navigation link between them is blocked (#11668 R11668-3).
        double fenceX = origin.X + Math.Floor(arrival.X - origin.X) + 2.0;
        double fenceZ = origin.Z + Math.Floor(arrival.Z - origin.Z) + 0.5;
        TownSolid[] barrier =
        [
            new TownSolid(TownCollision.Box, (fenceX, PadHeight + 1.0, fenceZ), Quaternion.Identity, new Vector3(0.16f, 2.0f, 6.0f)),
        ];
        UploadTownCollision(engine, session, site, towns, content, origin, barrier);

        TownPeopleNavigation nav = new(engine, session, w => w - origin, l => l + origin, Flat);
        TownPeopleSim sim = new(towns, people, nav, Flat, new TownActors().Folk);

        // Start at 06:00 clear so we have a mix of IndoorsOffStage, Anchored, and live Walking residents (via dawn steps).
        WorldTime clock = new(Day: 2, DayFraction: 6.0 / 24.0);
        sim.Update(site, _ => roster, clock, EnvironmentChannels.Clear, arrival, 1, 0.1, enforceRange: false);
        for (int step = 0; step < 90; step++)
        {
            clock = WorldClock.Advance(clock, 0.25);
            sim.Update(site, _ => roster, clock, EnvironmentChannels.Clear, arrival, 1, 0.25, enforceRange: false);
            if (sim.WalkingCount > 0 && sim.AnchoredCount > 0 && sim.IndoorsCount > 0) break;
        }

        // If dawn hasn't hit all 3 active states simultaneously yet, step a rain transition so walkers and indoors coexist.
        if (sim.WalkingCount == 0 || sim.IndoorsCount == 0)
        {
            EnvironmentChannels rain = SimulationTimeControl.HeavyRainChannels;
            for (int step = 0; step < 80 && (sim.WalkingCount == 0 || sim.IndoorsCount == 0); step++)
            {
                clock = WorldClock.Advance(clock, 0.25);
                sim.Update(site, _ => roster, clock, rain, arrival, 1, 0.25, enforceRange: false);
            }
        }

        List<(string Name, OverlayItem[] Items)> captured = [];
        List<OverlaySetShowRequest> shown = [];
        Overlays overlayHost = new(r => captured.Add((r.Name, r.Items.ToArray())), shown.Add);
        WorldTime overlayTime = trailTime!.Value;
        TrailFolk onTrail = new(new TownActors().Folk, people, Flat, _ => null, Dry);
        overlayHost.Are(PeopleDebugOverlays.CreateLayers(
            () => sim, () => paths, (place, metres) => onTrail.PeopleNear(notables, TestWorldSeed, overlayTime, place, metres), Flat, w => w - origin));

        Check.Equal(4, overlayHost.Here.Count, "PeopleDebugOverlays registers 4 domain overlays on RustyWorlds.Developing.Overlays");

        // Enable actors, anchors, and nav centred on town arrival.
        Check.That(overlayHost.Switch(PeopleDebugOverlays.ActorsLayerName, true)
            && overlayHost.Switch(PeopleDebugOverlays.AnchorsLayerName, true)
            && overlayHost.Switch(PeopleDebugOverlays.NavLayerName, true),
            "actors, anchors, and nav layers enable cleanly");
        Check.Equal(3, shown.Count(s => s == new OverlaySetShowRequest(s.Name, true)), "enabling 3 overlays signals ShowOverlaySet(true) for each");
        overlayHost.Draw("town", arrival, 1, fromWithin: false);

        Check.Equal(3, captured.Count, "3 enabled layers publish 3 OverlaySetRequests");
        (string Name, OverlayItem[] Items) actorsReq = captured.Single(r => r.Name == PeopleDebugOverlays.ActorsLayerName);
        (string Name, OverlayItem[] Items) anchorsReq = captured.Single(r => r.Name == PeopleDebugOverlays.AnchorsLayerName);
        (string Name, OverlayItem[] Items) navReq = captured.Single(r => r.Name == PeopleDebugOverlays.NavLayerName);

        OverlayItem[] actorItems = actorsReq.Items;
        Check.That(actorItems.Length > 0 && actorItems.All(IsFiniteOverlay),
            $"people.actors emits finite beacons/routes/door badges (count={actorItems.Length})");
        Check.That(actorItems.Any(i => i.Shape == OverlayShape.Segment) && actorItems.Any(i => i.Shape == OverlayShape.Label),
            "people.actors emits segments (beacons/routes) and labels");
        Check.That(anchorsReq.Items.Length >= sim.ActiveAnchors!.All.Count && anchorsReq.Items.All(IsFiniteOverlay),
            $"people.anchors emits finite geometry for all town anchors (items={anchorsReq.Items.Length})");
        Check.That(anchorsReq.Items.Any(i => i.Shape == OverlayShape.WireBox),
            "people.anchors distinguishes covered anchors with WireBox primitives");

        OverlayItem[] navItems = navReq.Items;
        TownNavOverlaySnapshot navSnap = nav.SampleNavOverlay(arrival, 16);
        Check.That(navItems.Length > 10 && navItems.All(IsFiniteOverlay),
            $"people.nav emits finite walkable/blocked cells from GridId 2000 (items={navItems.Length})");
        Check.That(navSnap.BlockedLinks.Count > 0 && navItems.Any(i => i.Shape == OverlayShape.Segment),
            $"people.nav exposes blocked navigation links between supported cells on GridId 2000 (blockedLinks={navSnap.BlockedLinks.Count}, R11668-3)");
        Check.That(navItems.Any(i => i.Shape == OverlayShape.Label && i.Text.Contains("blocked links", StringComparison.Ordinal)),
            "people.nav summary label reports blocked navigation link count");

        // Verify live resident schedule/doorway/clip inspect readout across outdoors and indoors states (#11668 R11668-1).
        ActiveTownPersonSnapshot outdoorsSnap = sim.VisiblePeople()[0];
        Check.That(sim.TryGetDebugSnapshot(outdoorsSnap.Person.Id, out ActivePersonDebugSnapshot outdoorsDebug),
            "TownPeopleSim.TryGetDebugSnapshot finds active outdoors resident");
        string outdoorsReadout = PeopleDebugOverlays.FormatLiveInspectLines(
            outdoorsDebug,
            new PersonPresenceDebugState(Ready: true, Failed: false, Playing: true, Clip: PeoplePresence.ClipWalk, Speed: 1.0f));
        Check.That(outdoorsReadout.Contains($"schedule={outdoorsSnap.Person.ScheduleId}", StringComparison.Ordinal)
            && outdoorsReadout.Contains("doorway=", StringComparison.Ordinal)
            && outdoorsReadout.Contains("clip=walk@1.0x", StringComparison.Ordinal),
            $"live inspect readout exposes outdoors schedule, doorway, and playing clip ({outdoorsReadout})");

        ActiveTownPersonSnapshot indoorsSnap = sim.AllPeople().First(p => p.State == TownPersonState.IndoorsOffStage);
        Check.That(sim.TryGetDebugSnapshot(indoorsSnap.Person.Id, out ActivePersonDebugSnapshot indoorsDebug),
            "TownPeopleSim.TryGetDebugSnapshot finds IndoorsOffStage resident");
        string indoorsReadout = PeopleDebugOverlays.FormatLiveInspectLines(indoorsDebug, null);
        Check.That(indoorsReadout.Contains("state=IndoorsOffStage", StringComparison.Ordinal)
            && indoorsReadout.Contains("occupied", StringComparison.Ordinal)
            && indoorsReadout.Contains("clip=off-stage(indoors)", StringComparison.Ordinal),
            $"live inspect readout exposes occupied doorway and off-stage clip when indoors ({indoorsReadout})");

        // Enable trails centred on the OnTrail explorer's interpolated world position.
        captured.Clear();
        overlayHost.AllOff();
        captured.Clear();
        Check.That(overlayHost.Switch(PeopleDebugOverlays.TrailsLayerName, true), "people.trails enables cleanly");
        Vector3 trailFocus = new((float)trailPos!.Value.X, (float)PadHeight, (float)trailPos.Value.Z);
        overlayHost.Draw("trail", trailFocus, 1, fromWithin: false);
        (string Name, OverlayItem[] Items) trailsReq = captured.Single(r => r.Name == PeopleDebugOverlays.TrailsLayerName);
        Check.That(trailsReq.Items.Length > 5 && trailsReq.Items.All(IsFiniteOverlay),
            $"people.trails emits finite TrailPaths segments and traveller beacon (items={trailsReq.Items.Length})");
        Check.That(trailsReq.Items.Any(i => i.Shape == OverlayShape.Label && i.Text.Contains("on trail", StringComparison.Ordinal)),
            "people.trails labels active OnTrail traveller near focus");
    });
});

Check.Section("TownPeopleNavigation republishes on terrain residency streaming, retries failed routes, and surfaces LastFailure (#11707)", () =>
{
    Settlement village = Seated("Cedar Run", SettlementKind.Village, -90_000, 75_000, farmed: true);
    TownSite site = TownSite.For(village, towns, Flat)!;
    TownAnchorSet anchors = TownAnchors.Build(site, towns);
    Vector3 origin = new((float)site.Frame.X, 0f, (float)site.Frame.Z);
    Vector3 arrival = new((float)site.Arrival.X, (float)PadHeight, (float)site.Arrival.Z);

    // Pick a far anchor at least 20m away from arrival so a small partial slab around arrival leaves it unwalkable.
    TownAnchor farAnchor = anchors.All
        .Where(a => a.Kind is TownAnchorKind.HomeDoor or TownAnchorKind.WorkPost or TownAnchorKind.StreetStroll)
        .OrderByDescending(a => double.Hypot(a.WorldPos.X - arrival.X, a.WorldPos.Z - arrival.Z))
        .First();
    Vector3 farPos = new((float)farAnchor.WorldPos.X, (float)PadHeight, (float)farAnchor.WorldPos.Z);
    Check.That(Vector2.Distance(new(arrival.X, arrival.Z), new(farPos.X, farPos.Z)) >= 16f,
        "expected far anchor at least 16m from arrival for partial-residency test");

    using EngineTestHost host = EngineTestHost.Create();
    host.Call(engine =>
    {
        SpatialSession session = engine.Spatial.CreateSession(new SpatialSessionConfig(1.0, 16, VoxelSurfaceMode.GreedyCubes));

        // 1. Initial partial ground: only a small 14x14m slab right under arrival (simulating initial chunk streaming).
        TownCollision partialCollision = new(content);
        List<StaticMeshAsset> pAssets = [];
        List<Vector3> pVerts = [];
        List<Triangle> pTris = [];
        List<StaticMeshInstance> pInsts = [];
        partialCollision.Add(
            [new TownSolid(TownCollision.Box, (arrival.X, PadHeight - 1.0, arrival.Z), Quaternion.Identity, new Vector3(14f, 2f, 14f))],
            pAssets, pVerts, pTris, pInsts);
        for (int i = 0; i < pInsts.Count; i++)
            pInsts[i] = pInsts[i] with { Transform = pInsts[i].Transform with { Translation = pInsts[i].Transform.Translation - origin } };
        engine.Spatial.ReplaceCollision(new CollisionReplaceRequest(session, pAssets.ToArray(), pVerts.ToArray(), pTris.ToArray(), pInsts.ToArray()));

        TownPeopleNavigation nav = new(engine, session, w => w - origin, l => l + origin, Flat);
        Check.That(nav.EnsurePublished(anchors, arrival, collisionRevision: 1, residencyRevision: 1, pendingResidencyAdmissions: 12),
            "initial publish runs with partial ground");
        ulong partialWalkable = nav.LastWalkableCells;
        long revAfterPartial = nav.PublishRevision;

        // Route to far unstreamed anchor must fail and surface LastFailure in Readout().
        TownNavRoute failedRoute = nav.PlanRoute(arrival, farPos);
        Check.That(failedRoute.Outcome != NavigationPathOutcome.Reached, "route onto unstreamed far ground fails");
        Check.That(nav.FailedQueries >= 1 && !string.IsNullOrEmpty(nav.LastFailure), "failed query populates LastFailure");
        Check.That(nav.Readout().Contains("lastFailure=(", StringComparison.Ordinal),
            $"Readout() must surface LastFailure when FailedQueries > 0 (got: {nav.Readout()})");

        // 2. Full town ground streams in while hard collisionRevision stays unchanged (still 1).
        UploadTownCollision(engine, session, site, towns, content, origin);

        // While pendingResidencyAdmissions > 0 inside the debounce window, EnsurePublished defers republishing...
        Check.That(!nav.EnsurePublished(anchors, arrival, collisionRevision: 1, residencyRevision: 2, pendingResidencyAdmissions: 8),
            "residency-only change during active streaming is debounced inside the debounce window");
        Check.Equal(revAfterPartial, nav.PublishRevision, "debounced EnsurePublished leaves PublishRevision unchanged");

        // ...but a PlanRoute failure when residencyRevision > publishedResidencyRevision forces an immediate republish and succeeds!
        TownNavRoute recoveredRoute = nav.PlanRoute(arrival, farPos);
        Check.Equal(NavigationPathOutcome.Reached, recoveredRoute.Outcome,
            $"PlanRoute must force-republish newly streamed residency and succeed (readout: {nav.Readout()})");
        Check.That(nav.PublishRevision > revAfterPartial && nav.LastWalkableCells > partialWalkable * 2,
            $"forced residency republish grew walkable cells ({partialWalkable} -> {nav.LastWalkableCells})");

        // 3. When streaming settles (pendingResidencyAdmissions == 0) with a newer residencyRevision, EnsurePublished republishes immediately.
        long revBeforeSettle = nav.PublishRevision;
        Check.That(!nav.EnsurePublished(anchors, arrival, collisionRevision: 1, residencyRevision: 3, pendingResidencyAdmissions: 4),
            "subsequent streaming tick inside debounce window stays debounced");
        Check.That(nav.EnsurePublished(anchors, arrival, collisionRevision: 1, residencyRevision: 3, pendingResidencyAdmissions: 0),
            "settling to pendingResidencyAdmissions=0 republishes immediately");
        Check.Equal(revBeforeSettle + 1, nav.PublishRevision, "settled residency republish advances PublishRevision");
    });
});

Check.Section("Stepped multi-tier Alder Reach (@10/@9/@8 terrace-steps) navigates cleanly and fans out co-located anchors (#11707)", () =>
{
    double[] levels = [9, 10, 9, 8, 9, 9, 8, 8, 8];
    TownGround baseGround = TownGround.Stood(SettlementKind.Town, "town:Alder Reach", -109_078, 138_607, -0.4423, -0.8969, 8);
    TownGround steppedGround = baseGround with
    {
        Grid = baseGround.Grid with { Levels = levels, Fit = TownFit.Level },
        Inland = false,
        WheelWater = ulong.MaxValue,
    };
    Settlement alder = new("Alder Reach", SettlementKind.Town, -109_078, 138_607, 0, SettlementReason.Confluence, 1)
    {
        Farmed = true,
        Walked = true,
        Ground = steppedGround,
    };
    double SteppedGroundAt(double x, double z) => steppedGround.Level(8, x, z) + 1.0;
    TownSite site = TownSite.For(alder, towns, SteppedGroundAt)!;
    TownRoster roster = TownPopulation.Resolve(TestWorldSeed, site, towns, "reach:-123000:112000", culture, people);
    double drawn = TownStanding.Drawn(steppedGround, SteppedGroundAt);
    TownAnchorSet anchors = TownAnchors.Build(site, towns, drawn);
    Vector3 origin = new((float)site.Frame.X, 0f, (float)site.Frame.Z);
    Vector3 arrival = new((float)site.Arrival.X, (float)SteppedGroundAt(site.Arrival.X, site.Arrival.Z), (float)site.Arrival.Z);

    using EngineTestHost host = EngineTestHost.Create();
    host.Call(engine =>
    {
        SpatialSession session = engine.Spatial.CreateSession(new SpatialSessionConfig(1.0, 16, VoxelSurfaceMode.GreedyCubes));
        TownCollision townCollision = new(content);
        List<StaticMeshAsset> assets = [];
        List<Vector3> vertices = [];
        List<Triangle> triangles = [];
        List<StaticMeshInstance> instances = [];

        List<TownSolid> solids =
        [
            new TownSolid(TownCollision.Box, (site.Frame.X, 9.0 - 2.0, site.Frame.Z), Quaternion.Identity, new Vector3(220, 4, 220)),
        ];
        Quaternion frameTurn = site.Frame.Turn(0);
        for (int c = 0; c < steppedGround.Grid.Columns; c++)
        for (int r = 0; r < steppedGround.Grid.Rows; r++)
        {
            double along = steppedGround.Landward + ((c + 0.5) * TownGround.BlockMetres);
            double across = steppedGround.Grid.AcrossMin + ((r + 0.5) * TownGround.BlockMetres);
            (double wx, double wz) = steppedGround.World(along, across);
            double topY = steppedGround.Grid.Level(c, r) + drawn;
            solids.Add(new TownSolid(TownCollision.Box, (wx, topY - 2.0, wz), frameTurn,
                new Vector3((float)TownGround.BlockMetres, 4f, (float)TownGround.BlockMetres)));
        }

        foreach (StoodPiece piece in TownStanding.Pieces(site, towns.Kit, drawn))
            solids.Add(new TownSolid(piece.Kit.Mesh, piece.Origin, piece.Turn));
        foreach (StoodPiece edge in TownStanding.Edges(site, towns.Kit, drawn))
            solids.Add(new TownSolid(edge.Kit.Mesh, edge.Origin, edge.Turn));

        townCollision.Add(solids, assets, vertices, triangles, instances);
        for (int i = 0; i < instances.Count; i++)
            instances[i] = instances[i] with { Transform = instances[i].Transform with { Translation = instances[i].Transform.Translation - origin } };
        engine.Spatial.ReplaceCollision(new CollisionReplaceRequest(session, assets.ToArray(), vertices.ToArray(), triangles.ToArray(), instances.ToArray()));

        TownPeopleNavigation nav = new(engine, session, w => w - origin, l => l + origin, SteppedGroundAt);
        nav.EnsurePublished(anchors, arrival, collisionRevision: 1);

        // 1. Every HomeDoor and WorkPost across @8/@9/@10 routes cleanly to and from the elevated @10 inn-yard@90 across terrace-steps.
        TownAnchor innDoor = anchors.ByKind(TownAnchorKind.InnDoor)[0];
        Vector3 innPos = nav.ResolveWalkableAnchor(innDoor);
        foreach (TownAnchor a in anchors.ByKind(TownAnchorKind.HomeDoor).Concat(anchors.ByKind(TownAnchorKind.WorkPost)))
        {
            Vector3 p = nav.ResolveWalkableAnchor(a);
            TownNavRoute toInn = nav.PlanRoute(p, innPos);
            TownNavRoute fromInn = nav.PlanRoute(innPos, p);
            Check.Equal(NavigationPathOutcome.Reached, toInn.Outcome, $"route {a.Id} -> {innDoor.Id} failed ({nav.LastFailure})");
            Check.Equal(NavigationPathOutcome.Reached, fromInn.Outcome, $"route {innDoor.Id} -> {a.Id} failed ({nav.LastFailure})");
        }

        // 2. Run live sim across dawn (06:30), work (10:30), heavy rain shelter, and clear recovery:
        //    verify 0 stuck recoveries, zero co-located anchored stacking (< 0.35m), and Counter keepers stay pinned.
        TownPeopleSim sim = new(towns, people, nav, SteppedGroundAt, new TownActors().Folk);
            void AssertNoAnchoredStackingAndCountersPinned(string stage)
        {
            ActiveTownPersonSnapshot[] anchored = [.. sim.VisiblePeople().Where(p => p.State == TownPersonState.Anchored)];
            for (int i = 0; i < anchored.Length; i++)
            {
                if (anchored[i].TargetAnchor.Kind == TownAnchorKind.Counter)
                {
                    double dc = double.Hypot(
                        anchored[i].WorldPos.X - anchored[i].TargetAnchor.WorldPos.X,
                        anchored[i].WorldPos.Z - anchored[i].TargetAnchor.WorldPos.Z);
                    Check.That(dc <= 0.05, $"{stage}: counter keeper {anchored[i].Person.FullName} drifted {dc:F2}m from {anchored[i].TargetAnchor.Id}");
                }

                for (int j = i + 1; j < anchored.Length; j++)
                {
                    double d = double.Hypot(anchored[i].WorldPos.X - anchored[j].WorldPos.X, anchored[i].WorldPos.Z - anchored[j].WorldPos.Z);
                    Check.That(d >= 0.35,
                        $"{stage}: anchored residents {anchored[i].Person.FullName} ({anchored[i].TargetAnchor.Id}) and {anchored[j].Person.FullName} ({anchored[j].TargetAnchor.Id}) stacked at {d:F2}m");
                }
            }
        }

        // Reconcile at 06:30 (dawn shrine worshippers + household door pairs) and 10:30 (multi-post inn/mill/counter workers).
        sim.Update(site, _ => roster, new WorldTime(1, 6.5 / 24.0), EnvironmentChannels.Clear, arrival, 1, 0.1, enforceRange: false);
        AssertNoAnchoredStackingAndCountersPinned("06:30 reconcile");

        sim.Update(site, _ => roster, new WorldTime(1, 10.5 / 24.0), EnvironmentChannels.Clear, arrival, 1, 0.1, enforceRange: false);
        AssertNoAnchoredStackingAndCountersPinned("10:30 reconcile");
        Check.That(sim.VisiblePeople().Any(p => p.TargetAnchor.Kind == TownAnchorKind.Counter),
            "Alder Reach at 10:30 must include at least one active Counter keeper");

        // Live heavy rain shelter + clear recovery across the stepped @10/@9/@8 town.
        EnvironmentChannels storm = SimulationTimeControl.HeavyRainChannels;
        for (int minuteOffset = 1; minuteOffset <= 25; minuteOffset++)
        {
            WorldTime t = new(1, (630.0 + minuteOffset) / 1440.0);
            for (int tick = 0; tick < 20; tick++)
                sim.Update(site, _ => roster, t, storm, arrival, 1, 0.25, enforceRange: false);
        }

        Check.Equal(0, sim.StuckRecoveries, $"Alder Reach stepped rain shelter must have 0 stuck recoveries ({nav.Readout()})");
        Check.That(sim.IndoorsCount > 0, "heavy rain must shelter residents indoors");

        for (int minuteOffset = 26; minuteOffset <= 55; minuteOffset++)
        {
            WorldTime t = new(1, (630.0 + minuteOffset) / 1440.0);
            for (int tick = 0; tick < 20; tick++)
                sim.Update(site, _ => roster, t, EnvironmentChannels.Clear, arrival, 1, 0.25, enforceRange: false);
        }

        Check.Equal(0, sim.StuckRecoveries, $"Alder Reach stepped clear recovery must have 0 stuck recoveries ({nav.Readout()})");
        AssertNoAnchoredStackingAndCountersPinned("post-rain clear recovery");
    });
});

Check.Section("Compact 2x2 and 2x3 river towns populate households, fill workposts, and navigate from all service-block houses (#11708)", () =>
{
    (string Name, int Cols, int Rows)[] targets =
    [
        ("Stonebridge", 2, 2),
        ("Providence", 2, 2),
        ("Santa Clara", 2, 3),
        ("Wending", 3, 2),
        ("Alder Reach", 3, 3),
    ];

    TownSite? compact2x2Site = null;
    TownRoster? compact2x2Roster = null;
    TownSite? compact2x3Site = null;
    TownRoster? compact2x3Roster = null;

    foreach ((string name, int cols, int rows) in targets)
    {
        Settlement settlement = new(name, SettlementKind.Town, -120_000 + (cols * 500), 110_000 + (rows * 500), 0, SettlementReason.Confluence, 1)
        {
            Farmed = true,
            Walked = true,
            Ground = new TownGround(-120_000 + (cols * 500), 110_000 + (rows * 500), 1, 0, PadHeight)
            {
                Grid = TownGround.Unlevelled(cols, rows, PadHeight),
                Inland = false,
                WheelWater = ulong.MaxValue,
            },
        };
        TownSite site = TownSite.For(settlement, towns, Flat)
            ?? throw new InvalidOperationException($"Expected town plan for {name} ({cols}x{rows}).");
        TownRoster roster = TownPopulation.Resolve(TestWorldSeed, site, towns, $"valley:{name}", culture, people);

        int filledPosts = roster.WorkPosts.Count(p => p.AssigneeId is not null);
        double fillRatio = roster.WorkPosts.Count == 0 ? 1.0 : (double)filledPosts / roster.WorkPosts.Count;
        Check.That(roster.Households.Count >= 5,
            $"{name} ({cols}x{rows}) must have at least 5 households (got {roster.Households.Count}, plan={site.Plan.Describe})");
        Check.That(roster.People.Count >= 10,
            $"{name} ({cols}x{rows}) must not be starved below 10 residents (got {roster.People.Count}, plan={site.Plan.Describe})");
        Check.That(fillRatio >= 0.85,
            $"{name} ({cols}x{rows}) workpost fill ratio must be >= 85% (got {filledPosts}/{roster.WorkPosts.Count} = {fillRatio:P0}, pop={roster.People.Count})");

        if (name == "Stonebridge") { compact2x2Site = site; compact2x2Roster = roster; }
        if (name == "Santa Clara") { compact2x3Site = site; compact2x3Roster = roster; }
    }

    // Verify Engine navigation from every HomeDoor (including new service-block houses) to every WorkPost on both 2x2 and 2x3 Towns.
    using EngineTestHost host = EngineTestHost.Create();
    host.Call(engine =>
    {
        foreach ((TownSite site, TownRoster roster) in new[] { (compact2x2Site!, compact2x2Roster!), (compact2x3Site!, compact2x3Roster!) })
        {
            Vector3 origin = new((float)site.Frame.X, 0f, (float)site.Frame.Z);
            Vector3 arrival = new((float)site.Arrival.X, (float)PadHeight, (float)site.Arrival.Z);
            SpatialSession session = engine.Spatial.CreateSession(new SpatialSessionConfig(1.0, 16, VoxelSurfaceMode.GreedyCubes));
            UploadTownCollision(engine, session, site, towns, content, origin);

            TownAnchorSet anchors = TownAnchors.Build(site, towns);
            TownPeopleNavigation nav = new(engine, session, w => w - origin, l => l + origin, Flat);
            Check.That(nav.EnsurePublished(anchors, arrival, collisionRevision: 1), $"{site.Key} nav publishes cleanly");

            foreach (PersonRecord person in roster.People)
            {
                TownAnchor door = anchors.HomeDoorFor(person.Home);
                Vector3 doorPos = nav.ResolveWalkableAnchor(door);
                TownAnchor? target = anchors.WorkAnchorFor(person.Work, person.Id.Value) ?? anchors.ByKind(TownAnchorKind.StreetStroll).FirstOrDefault();
                if (target is null || target.Kind == TownAnchorKind.Counter) continue;
                Vector3 targetPos = nav.ResolveWalkableAnchor(target);
                TownNavRoute toWork = nav.PlanRoute(doorPos, targetPos);
                TownNavRoute backHome = nav.PlanRoute(targetPos, doorPos);
                Check.Equal(NavigationPathOutcome.Reached, toWork.Outcome,
                    $"{site.Key}: route {person.FullName} {door.Id} -> {target.Id} failed ({nav.LastFailure})");
                Check.Equal(NavigationPathOutcome.Reached, backHome.Outcome,
                    $"{site.Key}: route {person.FullName} {target.Id} -> {door.Id} failed ({nav.LastFailure})");
            }

            session.Dispose();
        }
    });
});

Check.Section("Villages and hamlets expose garden, outdoor craft workpost, and gathering anchors with low StreetStroll fallback (#11709)", () =>
{
    Settlement village = new("Loma Alta", SettlementKind.Village, -115_000, 118_000, 0, SettlementReason.StreamMeeting, 1)
    {
        Farmed = true,
        Walked = true,
        Ground = new TownGround(-115_000, 118_000, 1, 0, PadHeight)
        {
            Grid = TownGround.Unlevelled(2, 2, PadHeight),
            Inland = true,
        },
    };
    Settlement hamlet = new("Rye Flats", SettlementKind.Hamlet, -75_000, 62_000, 0, SettlementReason.Outfield, 1)
    {
        Farmed = true,
        Walked = true,
        Ground = new TownGround(-75_000, 62_000, 1, 0, PadHeight)
        {
            Grid = TownGround.Unlevelled(2, 1, PadHeight),
            Inland = true,
        },
    };
    Settlement farmstead = Seated("Long Acre", SettlementKind.Farmstead, -72_000, 60_000, farmed: true, inland: true);

    TownSite villageSite = TownSite.For(village, towns, Flat)!;
    TownSite hamletSite = TownSite.For(hamlet, towns, Flat)!;
    TownSite farmSite = TownSite.For(farmstead, towns, Flat)!;

    TownRoster villageRoster = TownPopulation.Resolve(TestWorldSeed, villageSite, towns, "valley:Loma Alta", culture, people);
    TownRoster hamletRoster = TownPopulation.Resolve(TestWorldSeed, hamletSite, towns, "valley:Rye Flats", culture, people);
    TownRoster farmRoster = TownPopulation.Resolve(TestWorldSeed, farmSite, towns, "valley:Long Acre", culture, people);

    TownAnchorSet villageAnchors = TownAnchors.Build(villageSite, towns);
    TownAnchorSet hamletAnchors = TownAnchors.Build(hamletSite, towns);
    TownAnchorSet farmAnchors = TownAnchors.Build(farmSite, towns);

    // 1. Verify authored rural anchor extraction across Village, Hamlet, and Farmstead.
    Check.That(villageAnchors.ByKind(TownAnchorKind.GardenSpot).Count >= 4,
        $"village must expose >= 4 GardenSpot anchors from authored kitchen gardens (got {villageAnchors.ByKind(TownAnchorKind.GardenSpot).Count})");
    Check.That(villageAnchors.ByKind(TownAnchorKind.WorkPost).Any(TownAnchorSet.IsOutdoorYardWorkPost),
        "village must expose outdoor yard/craft WorkPost anchors (cutting-table, crates/sacks)");
    Check.That(villageAnchors.ByKind(TownAnchorKind.MarketSpot).Count >= 2,
        $"village must expose >= 2 gathering/trade MarketSpot anchors even without a market block (got {villageAnchors.ByKind(TownAnchorKind.MarketSpot).Count})");
    Check.That(villageRoster.WorkPosts.Any(w => w.Anchor.ContainerKey == "block.yard" && w.AssigneeId is not null),
        "village with a working yard must assign block.yard workposts to residents");

    Check.That(hamletAnchors.ByKind(TownAnchorKind.GardenSpot).Count >= 4,
        $"hamlet must expose >= 4 GardenSpot anchors from farmstead gardens (got {hamletAnchors.ByKind(TownAnchorKind.GardenSpot).Count})");
    Check.That(hamletAnchors.ByKind(TownAnchorKind.WorkPost).Count(TownAnchorSet.IsOutdoorYardWorkPost) >= 2,
        "hamlet must expose outdoor farm/hayrick/barn WorkPost anchors");
    Check.That(hamletAnchors.ByKind(TownAnchorKind.MarketSpot).Count >= 2,
        $"hamlet must expose >= 2 farmyard gathering MarketSpot anchors (got {hamletAnchors.ByKind(TownAnchorKind.MarketSpot).Count})");

    Check.That(farmAnchors.ByKind(TownAnchorKind.GardenSpot).Count >= 2,
        $"farmstead must expose >= 2 GardenSpot anchors (got {farmAnchors.ByKind(TownAnchorKind.GardenSpot).Count})");
    Check.That(farmAnchors.ByKind(TownAnchorKind.WorkPost).Any(TownAnchorSet.IsOutdoorYardWorkPost),
        "farmstead must expose outdoor farm WorkPost anchors");

    // 2. Verify daytime work hours (09:30 and 14:30) distribute Village & Hamlet residents onto purposeful anchors (< 35% StreetStroll).
    foreach ((string label, TownRoster r, TownAnchorSet a) in new[] { ("Village", villageRoster, villageAnchors), ("Hamlet", hamletRoster, hamletAnchors) })
    {
        foreach (double hour in new[] { 9.5, 14.5 })
        {
            IReadOnlyList<ScheduledActivity> acts = PeopleSchedulePolicy.EvaluateTown(
                r, a, people, new WorldTime(3, hour / 24.0), EnvironmentChannels.Clear, PeopleShelterElapsed.Settled);
            ScheduledActivity[] outdoors = [.. acts.Where(x => x.Presence == PersonPresenceMode.Outdoors)];
            Check.That(outdoors.Length > 0, $"{label} at {hour:F1}h must have outdoor residents");
            int strollCount = outdoors.Count(x => x.Anchor.Kind == TownAnchorKind.StreetStroll);
            double strollShare = (double)strollCount / outdoors.Length;
            Check.That(strollShare <= 0.35,
                $"{label} at {hour:F1}h must not fall back predominantly to StreetStroll (got {strollCount}/{outdoors.Length} = {strollShare:P0}; kinds={string.Join(",", outdoors.GroupBy(x => x.Anchor.Kind).Select(g => $"{g.Key}:{g.Count()}"))})");
            Check.That(outdoors.Any(x => x.Anchor.Kind is TownAnchorKind.GardenSpot or TownAnchorKind.WorkPost or TownAnchorKind.Counter),
                $"{label} at {hour:F1}h must place workers on GardenSpot/WorkPost/Counter anchors");
        }
    }

    // 3. Verify Engine navigation reaches every extracted GardenSpot, outdoor WorkPost, and MarketSpot on Village & Hamlet.
    using EngineTestHost host = EngineTestHost.Create();
    host.Call(engine =>
    {
        foreach ((TownSite site, TownAnchorSet anchors) in new[] { (villageSite, villageAnchors), (hamletSite, hamletAnchors), (farmSite, farmAnchors) })
        {
            Vector3 origin = new((float)site.Frame.X, 0f, (float)site.Frame.Z);
            Vector3 arrival = new((float)site.Arrival.X, (float)PadHeight, (float)site.Arrival.Z);
            SpatialSession session = engine.Spatial.CreateSession(new SpatialSessionConfig(1.0, 16, VoxelSurfaceMode.GreedyCubes));
            UploadTownCollision(engine, session, site, towns, content, origin);

            TownPeopleNavigation nav = new(engine, session, w => w - origin, l => l + origin, Flat);
            Check.That(nav.EnsurePublished(anchors, arrival, collisionRevision: 1), $"{site.Key} nav publishes cleanly");
            Vector3 hub = nav.ResolveWalkableAnchor(anchors.FallbackArrival);

            TownAnchor[] ruralTargets =
            [
                .. anchors.ByKind(TownAnchorKind.GardenSpot),
                .. anchors.ByKind(TownAnchorKind.WorkPost).Where(TownAnchorSet.IsOutdoorYardWorkPost),
                .. anchors.ByKind(TownAnchorKind.MarketSpot),
            ];
            Check.That(ruralTargets.Length > 0, $"{site.Key} has rural targets to verify");

            foreach (TownAnchor target in ruralTargets)
            {
                Vector3 pos = nav.ResolveWalkableAnchor(target);
                TownNavRoute toTarget = nav.PlanRoute(hub, pos);
                TownNavRoute backToHub = nav.PlanRoute(pos, hub);
                Check.Equal(NavigationPathOutcome.Reached, toTarget.Outcome,
                    $"{site.Key}: route arrival -> {target.Id} failed ({nav.LastFailure})");
                Check.Equal(NavigationPathOutcome.Reached, backToHub.Outcome,
                    $"{site.Key}: route {target.Id} -> arrival failed ({nav.LastFailure})");
            }

            session.Dispose();
        }
    });
});

Check.Section("Institutional austere culture, resident Reckoners on offices/signal houses, and working-professional look profiles (#11727)", () =>
{
    Dictionary<string, CultureTradition> traditionsById = culture.All.ToDictionary(t => t.Id, StringComparer.Ordinal);

    // 1. Port Lee: reckoning-house and harbour-office containers draw austere Lee-wide traditions, and reckoning-house staffs a live resident reckoner.
    Settlement port = Seated("Port Lee", SettlementKind.Port, -183_800, 133_400, capital: true, farmed: false);
    TownSite portSite = TownSite.For(port, towns, Flat)!;
    TownRoster portRoster = TownPopulation.Resolve(TestWorldSeed, portSite, towns, "valley:Port Lee", culture, people);
    HouseholdRecord[] portOffices = [.. portRoster.Households.Where(h => h.Home.BuildingType == "office")];
    Check.That(portOffices.Length >= 2, $"Port Lee must have at least 2 institutional office households (got {portOffices.Length})");
    foreach (HouseholdRecord office in portOffices)
    {
        Check.That(traditionsById[office.TraditionId].Austere,
            $"Port Lee office {office.Home.Key} ({office.Home.ContainerKey}) must draw an austere Lee-wide tradition (got {office.TraditionId})");
    }

    PersonRecord[] portReckoners = [.. portRoster.People.Where(p => p.RoleId == "reckoner")];
    Check.That(portReckoners.Length >= 1, "Port Lee reckoning-house must staff at least one resident reckoner");
    Check.That(portReckoners.All(r => traditionsById[r.TraditionId].Austere),
        "Port Lee resident reckoners must belong to an austere Lee-wide tradition");

    // Port Lee's resident Reckoning House clerk must stand at a distinct workplace position from both Gideon (chief) and Miriam (assistant) (R11727-4).
    TownAnchorSet portAnchors11727 = TownAnchors.Build(portSite, towns, 0);
    IReadOnlyList<ResolvedNotable> portNotables11727 = WorldNotables.ResolveAll(TestWorldSeed, [port], people);
    IReadOnlyList<PersonRecord> portVisitors11727 = WorldNotables.VisitorsAt(portSite, portAnchors11727, portNotables11727, TestWorldSeed, day: 1, people);
    PersonRecord gideon11727 = portVisitors11727.First(v => v.Id == TownPopulation.NotablePersonId("port-lee-chief-reckoner"));
    PersonRecord miriam11727 = portVisitors11727.First(v => v.Id == TownPopulation.NotablePersonId("port-lee-almanac-clerk"));
    PersonRecord clerk11727 = portReckoners.First(r => r.Work is { Slot: "reckoning-house" });
    TownAnchor gideonSpot = portAnchors11727.WorkAnchorFor(gideon11727.Work!, gideon11727.Id.Value)!;
    TownAnchor miriamSpot = portAnchors11727.WorkAnchorFor(miriam11727.Work!, miriam11727.Id.Value)!;
    TownAnchor clerkSpot = portAnchors11727.WorkAnchorFor(clerk11727.Work!, clerk11727.Id.Value)!;
    double clerkToChief = double.Hypot(clerkSpot.WorldPos.X - gideonSpot.WorldPos.X, clerkSpot.WorldPos.Z - gideonSpot.WorldPos.Z);
    double clerkToAssistant = double.Hypot(clerkSpot.WorldPos.X - miriamSpot.WorldPos.X, clerkSpot.WorldPos.Z - miriamSpot.WorldPos.Z);
    Check.That(clerkToChief >= 0.8 && clerkToAssistant >= 0.8,
        $"Port Lee resident clerk must have a distinct workplace position from chief ({clerkToChief:0.2} m) and assistant ({clerkToAssistant:0.2} m)");

    // 2. River town: quay-signal-house or reckoning-house draws austere tradition and staffs a resident reckoner with a grounded work anchor.
    Settlement riverTown = new("Alderford", SettlementKind.Town, 12_000, 4_000, 2, SettlementReason.Confluence, 1)
    {
        Ground = new TownGround(12_000, 4_000, 1, 0, PadHeight) { Grid = TownGround.Unlevelled(2, 2, PadHeight) },
        Farmed = true,
    };
    TownSite riverSite = TownSite.For(riverTown, towns, Flat)!;
    TownRoster riverRoster = TownPopulation.Resolve(TestWorldSeed, riverSite, towns, "reach:alderford", culture, people, ValleyGeography.River);
    TownAnchorSet riverAnchors = TownAnchors.Build(riverSite, towns, 0);
    PersonRecord[] riverReckoners = [.. riverRoster.People.Where(p => p.RoleId == "reckoner")];
    Check.That(riverReckoners.Length >= 1, $"River town {riverTown.Name} must staff a resident reckoner on its signal house/office");
    foreach (PersonRecord rec in riverReckoners)
    {
        Check.That(traditionsById[rec.TraditionId].Austere, $"River town reckoner {rec.FullName} must carry an austere tradition (got {rec.TraditionId})");
        Check.That(rec.Work is not null && riverAnchors.WorkAnchorFor(rec.Work, rec.Id.Value) is not null,
            $"River town reckoner {rec.FullName} must resolve a live workplace anchor");
    }

    // 3. Rural 2x2 villages: signal-house draws austere Lee-wide tradition and staffs a live reckoner, contrasting with regional-folk village shops.
    int villageSignalOffices = 0, villageReckoners = 0, villageShops = 0, villageRegionalShops = 0;
    foreach (string name in new[] { "Hawkridge", "Marsh Gibbon", "Kettlewell", "Brookend", "Ashby", "Fenwick", "Sedgewick", "Oakhurst" })
    {
        Settlement village = new(name, SettlementKind.Village, 24_000, 8_000, 3, SettlementReason.StreamMeeting, 1)
        {
            Ground = new TownGround(24_000, 8_000, 1, 0, PadHeight) { Grid = TownGround.Unlevelled(2, 2, PadHeight) },
            Farmed = true,
        };
        TownSite villageSite = TownSite.For(village, towns, Flat)!;
        TownRoster villageRoster = TownPopulation.Resolve(TestWorldSeed, villageSite, towns, $"reach:{name}", culture, people, ValleyGeography.River | ValleyGeography.Wet);
        TownAnchorSet villageAnchors = TownAnchors.Build(villageSite, towns, 0);

        HouseholdRecord[] signalHouses = [.. villageRoster.Households.Where(h => h.Home.Slot == "signal-house")];
        Check.Equal(1, signalHouses.Length, $"2x2 village {name} must have 1 signal-house household");
        villageSignalOffices += signalHouses.Length;
        Check.That(traditionsById[signalHouses[0].TraditionId].Austere,
            $"Village {name} signal-house must draw an austere Lee-wide tradition (got {signalHouses[0].TraditionId})");

        PersonRecord[] recs = [.. villageRoster.People.Where(p => p.RoleId == "reckoner")];
        Check.That(recs.Length >= 1, $"Village {name} signal-house must staff at least one resident reckoner");
        villageReckoners += recs.Length;
        foreach (PersonRecord rec in recs)
        {
            Check.That(rec.Work is { Slot: "signal-house", PostId: "reckoner" }, $"Village reckoner {rec.FullName} must staff signal-house/reckoner");
            TownAnchor? workAnchor = villageAnchors.WorkAnchorFor(rec.Work!, rec.Id.Value);
            Check.That(workAnchor is not null, $"Village reckoner {rec.FullName} must resolve a grounded signal-house anchor");
        }

        foreach (HouseholdRecord shop in villageRoster.Households.Where(h => h.Home.Service is not null))
        {
            villageShops++;
            CultureTradition shopTradition = traditionsById[shop.TraditionId];
            Check.That(!shopTradition.Austere, $"Village shop {shop.Home.Key} must never draw austere institutional tradition");
            if (shopTradition.Scope == CultureScope.Regional) villageRegionalShops++;
        }
    }

    Check.Equal(8, villageSignalOffices, "all 8 sampled 2x2 villages must host a signal-house");
    Check.That(villageReckoners >= 8, $"all 8 sampled 2x2 villages must staff resident reckoners (got {villageReckoners})");
    Check.That(villageShops > 0 && villageRegionalShops > villageShops / 2,
        $"village shops must remain predominantly regional folkways beside austere signal houses ({villageRegionalShops}/{villageShops} regional)");

    // 3b. Compact 1x1 Crossroads village (Belle Rive fixture, R11727-1): retains its service AND staffs an austere signal-house reckoner.
    Settlement belleRive = new("Belle Rive", SettlementKind.Village, 18_000, -12_000, -1, SettlementReason.Crossroads, 1)
    {
        Ground = new TownGround(18_000, -12_000, 1, 0, PadHeight) { Grid = TownGround.Unlevelled(1, 1, PadHeight), Inland = true },
        Farmed = true,
    };
    TownSite belleSite = TownSite.For(belleRive, towns, Flat)!;
    TownRoster belleRoster = TownPopulation.Resolve(TestWorldSeed, belleSite, towns, "cell:belle-rive", culture, people, ValleyGeography.Dry);
    TownAnchorSet belleAnchors = TownAnchors.Build(belleSite, towns, 0);
    HouseholdRecord[] belleOffices = [.. belleRoster.Households.Where(h => h.Home.Slot == "signal-house")];
    Check.Equal(1, belleOffices.Length, "1x1 Crossroads village Belle Rive must host a signal-house household");
    Check.That(traditionsById[belleOffices[0].TraditionId].Austere, "Belle Rive signal-house must draw an austere Lee-wide tradition");
    PersonRecord[] belleReckoners = [.. belleRoster.People.Where(p => p.RoleId == "reckoner")];
    Check.That(belleReckoners.Length >= 1, "Belle Rive signal-house must staff a live resident reckoner");
    Check.That(belleReckoners.All(r => r.Work is { Slot: "signal-house", PostId: "reckoner" } && belleAnchors.WorkAnchorFor(r.Work, r.Id.Value) is not null),
        "Belle Rive signal-house reckoner must resolve a grounded workplace anchor");

    // 4. Working-professional look profiles for procedural & notable Reckoners ("professionals, not professors", R11727-2).
    LookProfileSpec femaleScholar = people.Looks.Profiles["townswoman-scholar"];
    LookProfileSpec maleScholar = people.Looks.Profiles["townsman-scholar"];
    Check.Equal("wy-townswoman", femaleScholar.ArchetypeId, "townswoman-scholar uses practical wy-townswoman rather than aristocratic wy-gentry-woman");
    Check.That(femaleScholar.PreferredEnsembles.Contains("field-naturalist") && femaleScholar.PreferredEnsembles.Contains("parlor-spencer"),
        "townswoman-scholar uses working field-naturalist / parlor-spencer ensembles");
    Check.That(femaleScholar.Wealths.Contains(Wealth.Modest) && maleScholar.Wealths.Contains(Wealth.Modest),
        "scholar/reckoner look profiles cover Modest rural signal-house wealth as well as Comfortable and Rich");
    Check.That(people.Looks.Profiles.TryGetValue("townswoman-gentry", out LookProfileSpec? femaleGentry)
        && femaleGentry.ArchetypeId == "wy-gentry-woman",
        "townswoman-gentry preserves wy-gentry-woman for prosperous Rich townswomen");

    // Verify procedural Reckoners across 40 seeds (explicitly including seed 14 Port Lee 1,0/reckoning-house/0, river town quay, and Belle Rive) never draw gentry/parlor looks.
    string[] allowedReckonerProfiles = ["townsman-scholar", "townswoman-scholar"];
    string[] forbiddenGentryEnsembles = ["parlor-pelisse", "equestrian-spencer", "carriage-mantle", "gentry-frock-formal", "gentry-parlor-waistcoat", "gentry-greatcoat"];
    int checkedProceduralReckoners = 0;
    for (ulong seed = 1; seed <= 40; seed++)
    {
        foreach ((TownSite site, string valley, ValleyGeography geo) in new[]
        {
            (portSite, "valley:Port Lee", ValleyGeography.Coastal),
            (riverSite, "reach:alderford", ValleyGeography.River),
            (belleSite, "cell:belle-rive", ValleyGeography.Dry),
        })
        {
            TownRoster r = TownPopulation.Resolve(seed, site, towns, valley, culture, people, geo);
            foreach (PersonRecord rec in r.People.Where(p => p.RoleId == "reckoner"))
            {
                checkedProceduralReckoners++;
                Check.That(allowedReckonerProfiles.Contains(rec.Look.ProfileId),
                    $"seed {seed} {site.Key} reckoner {rec.SlotKey} ({rec.Gender}, {rec.Wealth}) must use professional scholar look, got {rec.Look.ProfileId}");
                Check.That(rec.Look.EnsembleId is null || !forbiddenGentryEnsembles.Contains(rec.Look.EnsembleId),
                    $"seed {seed} {site.Key} reckoner {rec.SlotKey} must not draw aristocratic parlor ensemble, got {rec.Look.EnsembleId}");
            }
        }
    }

    Check.That(checkedProceduralReckoners >= 120, $"expected >= 120 procedural reckoners verified across 40 seeds (checked {checkedProceduralReckoners})");

    IReadOnlyList<ResolvedNotable> resolvedNotables = WorldNotables.ResolveAll(TestWorldSeed, [port], people);
    ResolvedNotable miriamNotable = resolvedNotables.Single(n => n.Spec.Id == "port-lee-almanac-clerk");
    Check.Equal("wy-townswoman", miriamNotable.Notable.Look.ArchetypeId, "Miriam Delacroix resolves on practical wy-townswoman archetype");
    Check.Equal("parlor-spencer", miriamNotable.Notable.Look.EnsembleId, "Miriam Delacroix resolves to parlor-spencer ensemble");
});

Check.Section("Held NB3-painted sand3d GLBs admit cleanly via OpenAnimatedMeshFromContent", () =>
{
    string[] heldGlbs =
    [
        "held/cavalry_sabre_1840.glb",
        "held/naval_cutlass_1841.glb",
        "held/officer_spadroon.glb",
        "held/socket_bayonet.glb",
        "held/sword_bayonet.glb",
        "held/bowie_knife.glb",
        "held/sailors_dirk.glb",
        "held/camp_hatchet.glb",
        "held/felling_axe.glb",
        "held/woodsman_billhook.glb",
        "held/miners_pickaxe.glb",
        "held/geologists_rock_pick.glb",
        "held/blacksmith_hammer.glb",
        "held/carpenters_handsaw.glb",
        "held/alpenstock.glb",
        "held/iron_crowbar.glb",
        "held/trench_mattock.glb",
        "held/trench_spade.glb",
        "held/wood_maul.glb",
        "held/harbour_gaff.glb",
        "held/flintlock_pistol.glb",
        "held/percussion_pistol.glb",
        "held/percussion_rifle.glb",
        "held/kentucky_rifle.glb",
        "held/flintlock_musket.glb",
        "held/rifled_musket.glb",
        "held/military_rifle.glb",
        "held/brass_blunderbuss.glb",
        "held/cavalry_carbine.glb",
        "held/double_barrel_fowler.glb",
        "held/percussion_revolver.glb",
        "held/dragoon_revolver.glb",
        "held/dragoon_shoulder_stock.glb",
        "held/pepperbox_revolver.glb",
        "held/pocket_derringer.glb",
        "held/coach_gun.glb",
        "held/breech_carbine.glb",
        "held/dueling_pistol.glb",
        "held/revolving_rifle.glb",
        "held/boar_spear.glb",
        "held/bullseye_lantern.glb",
        "held/pitch_torch.glb",
        "held/brass_spyglass.glb",
        "held/pocket_compass.glb",
        "held/brass_oil_flask.glb",
        "held/powder_horn.glb",
        "held/powder_flask.glb",
        "held/cap_pouch.glb",
        "held/bullet_mold.glb",
        "held/cartridge_box.glb",
        "held/tin_canteen.glb",
        "held/tinderbox.glb",
        "held/pocket_watch.glb",
        "held/map_case.glb",
        "held/fishing_creel.glb",
        "held/apothecary_bottle.glb",
        "held/medical_roll.glb",
        "held/tin_coffee_pot.glb",
        "held/ration_pack.glb",
        "held/straight_razor.glb",
    ];
    using EngineTestHost host = EngineTestHost.Create(new EngineTestHostOptions { Content = files });
    host.Call(engine =>
    {
        ulong firearmTestObj = 0x9_9100UL;
        using ContentReference sockRef = engine.Content.OpenReference(new("held/socket_bayonet.glb"));
        using RenderResource sockSrc = engine.Animation.OpenAnimatedMeshFromContent(new(sockRef));
        using Appearance sockLook = engine.Animation.CreateAnimatedMeshAppearance(new(sockSrc));
        using ContentReference swordRef = engine.Content.OpenReference(new("held/sword_bayonet.glb"));
        using RenderResource swordSrc = engine.Animation.OpenAnimatedMeshFromContent(new(swordRef));
        using Appearance swordLook = engine.Animation.CreateAnimatedMeshAppearance(new(swordSrc));
        using ContentReference stockRef = engine.Content.OpenReference(new("held/dragoon_shoulder_stock.glb"));
        using RenderResource stockSrc = engine.Animation.OpenAnimatedMeshFromContent(new(stockRef));
        using Appearance stockLook = engine.Animation.CreateAnimatedMeshAppearance(new(stockSrc));

        foreach (string path in heldGlbs)
        {
            using ContentReference reference = engine.Content.OpenReference(new(path));
            using RenderResource source = engine.Animation.OpenAnimatedMeshFromContent(new(reference));
            using Appearance look = engine.Animation.CreateAnimatedMeshAppearance(new(source));
            Check.That(true, $"loaded held GLB '{path}' cleanly");
            if (path is "held/flintlock_pistol.glb" or "held/percussion_pistol.glb" or "held/percussion_rifle.glb"
                or "held/kentucky_rifle.glb" or "held/flintlock_musket.glb" or "held/rifled_musket.glb"
                or "held/military_rifle.glb" or "held/brass_blunderbuss.glb" or "held/cavalry_carbine.glb"
                or "held/double_barrel_fowler.glb" or "held/percussion_revolver.glb" or "held/dragoon_revolver.glb"
                or "held/pepperbox_revolver.glb" or "held/pocket_derringer.glb" or "held/coach_gun.glb"
                or "held/breech_carbine.glb" or "held/dueling_pistol.glb" or "held/revolving_rifle.glb")
            {
                ulong testObjId = ++firearmTestObj;
                AppearanceFact gunFact = new(testObjId, false, 0UL, new Transform(Vector3.Zero, Quaternion.Identity, Vector3.One), look, true, RenderLayer.Viewmodel);
                engine.Graphics.PublishSnapshot(new([gunFact]));
                using AnimationInstance inst = engine.Animation.CreateInstance(new AnimationInstanceRequest(look, testObjId));
                string[] clips = path switch
                {
                    "held/double_barrel_fowler.glb" or "held/coach_gun.glb" => ["idle", "cock", "fire", "fire_left", "reload_ram"],
                    "held/brass_blunderbuss.glb" => ["idle", "cock", "fire", "reload_ram", "bayonet_deploy"],
                    _ => ["idle", "cock", "fire", "reload_ram"],
                };
                foreach (string clip in clips)
                {
                    engine.Animation.SetPlayback(new AnimationPlaybackRequest(inst, AnimationPlaybackKind.Play, clip, AnimationLoopMode.Once, 1f, 1f, true, 0f, false, 0f));
                    Check.That(true, $"rigged firearm '{path}' admitted clip '{clip}'");
                }
                if (path is "held/flintlock_musket.glb" or "held/rifled_musket.glb" or "held/military_rifle.glb")
                {
                    ulong bayObjId = testObjId + 0x100UL;
                    Appearance bayLook = path == "held/military_rifle.glb" ? swordLook : sockLook;
                    AppearanceFact bayFact = new(bayObjId, true, testObjId, new Transform(Vector3.Zero, Quaternion.Identity, Vector3.One), bayLook, true, RenderLayer.Viewmodel);
                    engine.Graphics.PublishChanges(new(new[] { gunFact, bayFact }, ReadOnlyMemory<ulong>.Empty, new[] { new MeshJointAttachment(bayObjId, "bone_bayonet") }));
                    Check.That(true, $"attached bayonet cleanly to bone_bayonet on '{path}'");
                }
                if (path == "held/dragoon_revolver.glb")
                {
                    ulong stockObjId = testObjId + 0x200UL;
                    AppearanceFact stockFact = new(stockObjId, true, testObjId, new Transform(Vector3.Zero, Quaternion.Identity, Vector3.One), stockLook, true, RenderLayer.Viewmodel);
                    engine.Graphics.PublishChanges(new(new[] { gunFact, stockFact }, ReadOnlyMemory<ulong>.Empty, new[] { new MeshJointAttachment(stockObjId, "bone_stock") }));
                    Check.That(true, "attached dragoon_shoulder_stock cleanly to bone_stock on dragoon_revolver.glb");
                }
            }
        }

        // Verify unified NPC hand-joint prop attachment via PeoplePresence.BeforeAppearanceSnapshot + PublishSnapshot.
        Settlement village = Seated("Cedar Run", SettlementKind.Village, -90_000, 75_000, farmed: true);
        TownSite site = TownSite.For(village, towns, Flat)!;
        TownRoster roster = TownPopulation.Resolve(TestWorldSeed, site, towns, "valley:Cedar Run", culture, people);
        TownAnchor dummyAnchor = new("test", TownAnchorKind.WorkPost, (0d, 0d, 0d), 0f, 0, 0, "work", null, false);
        ActiveTownPersonSnapshot[] active =
        [
            .. roster.People
                .Where(p => PersonHeldProps.AssignFor(p) is not null)
                .Take(3)
                .Select((p, idx) => new ActiveTownPersonSnapshot(
                    p,
                    TownPersonState.Anchored,
                    new Vector3(idx * 2f, 0f, 0f),
                    0f,
                    0f,
                    "work",
                    "test",
                    dummyAnchor,
                    dummyAnchor)),
        ];
        Check.That(active.Length > 0, "at least one active town resident receives a role-appropriate held prop");
        using PeoplePresence presence = new(engine, p => p, archetypes: people.Archetypes, animations: people.Animations, includeGarments: true, deferredBodies: false);
        presence.Sync(site.Key, active, Vector3.Zero);
        presence.BeforeAppearanceSnapshot(drawn: true);
        AppearanceFact[] facts = presence.Facts(visible: true);
        int bodies = facts.Count(f => !f.HasParentObject);
        int props = facts.Count(f => f.HasParentObject);
        Check.Equal(active.Length, bodies, "emits one parent body AppearanceFact per active resident");
        Check.Equal(active.Length, props, "emits one joint-attached child prop AppearanceFact per equipped resident");
        Check.That(facts.Where(f => f.HasParentObject).All(f =>
            f.ObjectId >= ProductIds.PeopleHeldPropBase && f.ObjectId < ProductIds.PeopleHeldPropBase + (ulong)ProductIds.PeopleHeldPropLimit),
            "child prop ObjectIds stay inside ProductIds.PeopleHeldPropBase range");
        engine.Graphics.PublishSnapshot(facts);
        presence.AfterAppearanceSnapshot(drawn: true);
    });
});

Check.Section("Anchored townspeople ignore player approach, snap-face only on talk, and turn back smoothly (#12804)", () =>
{
    static float AngleDiff(float a, float b)
    {
        float d = (b - a + MathF.PI) % (MathF.PI * 2f);
        if (d < 0f) d += MathF.PI * 2f;
        return MathF.Abs(d - MathF.PI);
    }

    static float YawToward(Vector3 from, Vector3 to)
    {
        float raw = MathF.Atan2(to.X - from.X, to.Z - from.Z);
        float twoPi = MathF.PI * 2f;
        float wrapped = raw % twoPi;
        return wrapped < 0f ? wrapped + twoPi : wrapped;
    }

    Settlement village = Seated("Cedar Run", SettlementKind.Village, -90_000, 75_000, farmed: true);
    TownSite site = TownSite.For(village, towns, Flat)!;
    TownRoster roster = TownPopulation.Resolve(TestWorldSeed, site, towns, "valley:Cedar Run", culture, people);
    Vector3 origin = new((float)site.Frame.X, 0f, (float)site.Frame.Z);
    Vector3 arrival = new((float)site.Arrival.X, (float)PadHeight, (float)site.Arrival.Z);

    using EngineTestHost host = EngineTestHost.Create(new EngineTestHostOptions { Content = files });
    host.Call(engine =>
    {
        SpatialSession session = engine.Spatial.CreateSession(new SpatialSessionConfig(1.0, 16, VoxelSurfaceMode.GreedyCubes));
        UploadTownCollision(engine, session, site, towns, content, origin);

        TownPeopleNavigation nav = new(engine, session, w => w - origin, l => l + origin, Flat);
        TownActors actors = new();
        TownPeopleSim sim = new(towns, people, nav, Flat, actors.Folk);

        WorldTime midday = new(Day: 1, DayFraction: 10.0 / 24.0);
        sim.Update(site, _ => roster, midday, EnvironmentChannels.Clear, arrival, collisionRevision: 1, deltaSeconds: 0.1, enforceRange: false);

        ActiveTownPersonSnapshot target = sim.VisiblePeople().First(p => p.State == TownPersonState.Anchored && p.TargetAnchor.Kind != TownAnchorKind.Counter);
        float anchorYaw = target.TargetAnchor.YawRadians;
        Check.That(nav.IsFacingClear(target.WorldPos, anchorYaw), $"initial anchor yaw for {target.Person.FullName} at {target.TargetAnchor.Id} must be clear");

        // 1. Walk past and circle completely around the anchored resident at 1.5 m (inside old 3.5 m greet radius).
        //    Their yaw must stay within their small idle-glance band (±0.45 rad) of TargetAnchor.YawRadians and never track the player.
        const float CircleRadius = 1.5f;
        const float MaxIdleGlanceRad = 0.46f;
        WorldTime clock = midday;
        for (int stepAngle = 0; stepAngle < 8; stepAngle++)
        {
            float theta = stepAngle * (MathF.PI / 4f);
            Vector3 nearPlayer = target.WorldPos + new Vector3(MathF.Sin(theta) * CircleRadius, 0f, MathF.Cos(theta) * CircleRadius);
            for (int tick = 0; tick < 8; tick++)
            {
                clock = WorldClock.Advance(clock, 0.25);
                sim.Update(site, _ => roster, clock, EnvironmentChannels.Clear, nearPlayer, collisionRevision: 1, deltaSeconds: 0.25, enforceRange: false);
                ActiveTownPersonSnapshot now = sim.VisiblePeople().First(p => p.Person.Id == target.Person.Id);
                Check.That(now.State == TownPersonState.Anchored, "resident remains anchored while player walks around them");
                Check.That(AngleDiff(now.YawRadians, now.TargetAnchor.YawRadians) <= MaxIdleGlanceRad,
                    $"circling player at angle {stepAngle * 45}deg must not turn anchored resident (diff={AngleDiff(now.YawRadians, now.TargetAnchor.YawRadians):F3} rad)");
            }
        }

        // 2. Stand directly behind the resident (opposite their anchor facing) and begin talking WITHOUT advancing simulation
        //    (simulating the conversation holding/pausing the world). They must snap to face the player immediately,
        //    and PeoplePresence must publish the snapped facing on that same frame.
        ActiveTownPersonSnapshot beforeTalk = sim.VisiblePeople().First(p => p.Person.Id == target.Person.Id);
        float behindYaw = beforeTalk.TargetAnchor.YawRadians + MathF.PI;
        Vector3 behindPlayer = beforeTalk.WorldPos + new Vector3(MathF.Sin(behindYaw) * 2.0f, 0f, MathF.Cos(behindYaw) * 2.0f);
        float expectedTalkYaw = YawToward(beforeTalk.WorldPos, behindPlayer);
        Check.That(AngleDiff(beforeTalk.YawRadians, expectedTalkYaw) > 2.0f, "player stands behind resident before talk starts");

        Check.That(sim.BeginTalk(target.Person.Id, behindPlayer), "BeginTalk succeeds for active anchored resident");
        ActiveTownPersonSnapshot snapped = sim.VisiblePeople().First(p => p.Person.Id == target.Person.Id);
        Check.That(AngleDiff(snapped.YawRadians, expectedTalkYaw) < 0.01f,
            $"BeginTalk must snap resident to face player immediately while world is held (got {snapped.YawRadians:F3}, expected {expectedTalkYaw:F3})");

        using (PeoplePresence presence = new(engine, w => w - origin, archetypes: people.Archetypes, animations: people.Animations, includeGarments: false, deferredBodies: false))
        {
            presence.Sync(site.Key, sim.VisiblePeople(), behindPlayer);
            AppearanceFact[] facts = presence.Facts(visible: true);
            Quaternion expectedRot = Quaternion.CreateFromAxisAngle(Vector3.UnitY, expectedTalkYaw);
            Check.That(facts.Any(f => !f.HasParentObject && MathF.Abs(Quaternion.Dot(f.Transform.Rotation, expectedRot)) > 0.999f),
                "PeoplePresence publishes the snapped facing immediately without waiting for simulation ticks");
        }

        // While talking, simulation steps keep them facing the player cleanly.
        clock = WorldClock.Advance(clock, 0.25);
        sim.Update(site, _ => roster, clock, EnvironmentChannels.Clear, behindPlayer, collisionRevision: 1, deltaSeconds: 0.25, enforceRange: false);
        ActiveTownPersonSnapshot whileTalking = sim.VisiblePeople().First(p => p.Person.Id == target.Person.Id);
        Check.That(AngleDiff(whileTalking.YawRadians, expectedTalkYaw) < 0.01f, "resident keeps facing player during conversation");

        // 3. End conversation with player STILL standing right behind them (2.0 m): must NOT snap back immediately,
        //    and must turn smoothly back toward TargetAnchor.YawRadians at the usual anchored turning speed.
        sim.EndTalk();
        ActiveTownPersonSnapshot rightAfterEnd = sim.VisiblePeople().First(p => p.Person.Id == target.Person.Id);
        Check.That(AngleDiff(rightAfterEnd.YawRadians, expectedTalkYaw) < 0.01f, "EndTalk must not snap resident back abruptly");

        float prevDiffToAnchor = AngleDiff(rightAfterEnd.YawRadians, rightAfterEnd.TargetAnchor.YawRadians);
        clock = WorldClock.Advance(clock, 0.25);
        sim.Update(site, _ => roster, clock, EnvironmentChannels.Clear, behindPlayer, collisionRevision: 1, deltaSeconds: 0.25, enforceRange: false);
        ActiveTownPersonSnapshot oneStepAfterEnd = sim.VisiblePeople().First(p => p.Person.Id == target.Person.Id);
        float diffAfterOneStep = AngleDiff(oneStepAfterEnd.YawRadians, oneStepAfterEnd.TargetAnchor.YawRadians);
        float stepTurned = prevDiffToAnchor - diffAfterOneStep;
        Check.That(stepTurned > 0.2f && stepTurned <= (4.5f * 0.5f * 0.25f) + 0.01f,
            $"one step after EndTalk turns smoothly at usual speed (turned {stepTurned:F3} rad, remaining {diffAfterOneStep:F3} rad)");
        Check.That(diffAfterOneStep > 1.0f, "resident is still mid-turn after a single 0.25s step");

        for (int tick = 0; tick < 12; tick++)
        {
            clock = WorldClock.Advance(clock, 0.25);
            sim.Update(site, _ => roster, clock, EnvironmentChannels.Clear, behindPlayer, collisionRevision: 1, deltaSeconds: 0.25, enforceRange: false);
        }

        ActiveTownPersonSnapshot settledBack = sim.VisiblePeople().First(p => p.Person.Id == target.Person.Id);
        Check.That(AngleDiff(settledBack.YawRadians, settledBack.TargetAnchor.YawRadians) <= MaxIdleGlanceRad,
            $"resident converges smoothly back to anchor direction even with player still 2m away (diff={AngleDiff(settledBack.YawRadians, settledBack.TargetAnchor.YawRadians):F3} rad)");
    });
});

Check.Section("Standing anchors avoid close walls and corners and stay clear across real towns (#12804)", () =>
{
    static float AngleDiff(float a, float b)
    {
        float d = (b - a + MathF.PI) % (MathF.PI * 2f);
        if (d < 0f) d += MathF.PI * 2f;
        return MathF.Abs(d - MathF.PI);
    }

    // 1. Direct wall & corner tests on synthetic collision solids + TownPeopleSim wall-in-front check.
    Settlement village = Seated("Cedar Run", SettlementKind.Village, -90_000, 75_000, farmed: true);
    TownSite villageSite = TownSite.For(village, towns, Flat)!;
    TownRoster villageRoster = TownPopulation.Resolve(TestWorldSeed, villageSite, towns, "valley:Cedar Run", culture, people);
    Vector3 villageOrigin = new((float)villageSite.Frame.X, 0f, (float)villageSite.Frame.Z);
    Vector3 villageArrival = new((float)villageSite.Arrival.X, (float)PadHeight, (float)villageSite.Arrival.Z);

    using EngineTestHost host = EngineTestHost.Create(new EngineTestHostOptions { Content = files });
    host.Call(engine =>
    {
        // Pick an open test spot at the arrival point and verify open/wall/corner cases with ResolveOpenFacing.
        SpatialSession openSession = engine.Spatial.CreateSession(new SpatialSessionConfig(1.0, 16, VoxelSurfaceMode.GreedyCubes));
        UploadTownCollision(engine, openSession, villageSite, towns, content, villageOrigin);
        TownPeopleNavigation openNav = new(engine, openSession, w => w - villageOrigin, l => l + villageOrigin, Flat);
        TownAnchorSet villageAnchors = TownAnchors.Build(villageSite, towns);
        openNav.EnsurePublished(villageAnchors, villageArrival, collisionRevision: 1);

        // Open space keeps intended yaw unchanged.
        float openPreferred = 0.7f;
        if (openNav.IsFacingClear(villageArrival, openPreferred))
        {
            float kept = openNav.ResolveOpenFacing(villageArrival, openPreferred);
            Check.That(AngleDiff(kept, openPreferred) < 1e-4f, "open space preserves preferred anchor yaw unchanged");
        }

        // Solid wall 1.0 m directly in front of villageArrival along preferred yaw -> turned away from wall to open side.
        float wallYaw = 0f; // +Z
        Vector3 wallCenter = villageArrival + new Vector3(0f, 1.5f, 1.0f);
        TownSolid frontWall = new(TownCollision.Box, (wallCenter.X, wallCenter.Y, wallCenter.Z), Quaternion.Identity, new Vector3(5f, 3f, 0.4f));
        SpatialSession wallSession = engine.Spatial.CreateSession(new SpatialSessionConfig(1.0, 16, VoxelSurfaceMode.GreedyCubes));
        UploadTownCollision(engine, wallSession, villageSite, towns, content, villageOrigin, [frontWall]);
        TownPeopleNavigation wallNav = new(engine, wallSession, w => w - villageOrigin, l => l + villageOrigin, Flat);
        wallNav.EnsurePublished(villageAnchors, villageArrival, collisionRevision: 2);

        Check.That(!wallNav.IsFacingClear(villageArrival, wallYaw), "wall 1.0 m ahead blocks preferred yaw");
        float awayFromWall = wallNav.ResolveOpenFacing(villageArrival, wallYaw);
        Check.That(AngleDiff(awayFromWall, wallYaw) > 0.5f, "blocked yaw turns away from wall");
        Check.That(wallNav.IsFacingClear(villageArrival, awayFromWall), "resolved facing turns cleanly to open side");

        // Inside 90-degree corner (+Z and +X walls 1.0 m away) with preferred yaw pointing into the corner (45 deg):
        // must turn cleanly to the open side away from both walls.
        Vector3 wallZCenter = villageArrival + new Vector3(0f, 1.5f, 1.0f);
        Vector3 wallXCenter = villageArrival + new Vector3(1.0f, 1.5f, 0f);
        TownSolid[] cornerWalls =
        [
            new(TownCollision.Box, (wallZCenter.X, wallZCenter.Y, wallZCenter.Z), Quaternion.Identity, new Vector3(5f, 3f, 0.4f)),
            new(TownCollision.Box, (wallXCenter.X, wallXCenter.Y, wallXCenter.Z), Quaternion.Identity, new Vector3(0.4f, 3f, 5f)),
        ];
        SpatialSession cornerSession = engine.Spatial.CreateSession(new SpatialSessionConfig(1.0, 16, VoxelSurfaceMode.GreedyCubes));
        UploadTownCollision(engine, cornerSession, villageSite, towns, content, villageOrigin, cornerWalls);
        TownPeopleNavigation cornerNav = new(engine, cornerSession, w => w - villageOrigin, l => l + villageOrigin, Flat);
        cornerNav.EnsurePublished(villageAnchors, villageArrival, collisionRevision: 3);

        float intoCornerYaw = MathF.PI / 4f; // (+X, +Z) directly into the inside corner
        Check.That(!cornerNav.IsFacingClear(villageArrival, intoCornerYaw), "inside corner blocks corner-facing yaw");
        float outOfCorner = cornerNav.ResolveOpenFacing(villageArrival, intoCornerYaw);
        Check.That(cornerNav.IsFacingClear(villageArrival, outOfCorner), "resolved corner facing points out into open space");

        // TownPeopleSim end-to-end: place a solid wall 1.0 m in front of a resident's standing spot along their original anchor yaw,
        // and verify TownPeopleSim turns their TargetAnchor.YawRadians and YawRadians away from the wall.
        TownActors baseActors = new();
        TownPeopleSim baseSim = new(towns, people, openNav, Flat, baseActors.Folk);
        WorldTime midday = new(Day: 1, DayFraction: 10.0 / 24.0);
        baseSim.Update(villageSite, _ => villageRoster, midday, EnvironmentChannels.Clear, villageArrival, collisionRevision: 1, deltaSeconds: 0.1, enforceRange: false);
        ActiveTownPersonSnapshot probe = baseSim.VisiblePeople().First(p => p.State == TownPersonState.Anchored && p.TargetAnchor.Kind != TownAnchorKind.Counter);
        Vector3 probeForward = new(MathF.Sin(probe.TargetAnchor.YawRadians), 0f, MathF.Cos(probe.TargetAnchor.YawRadians));
        Vector3 blockingWallPos = probe.WorldPos + (probeForward * 1.0f) + new Vector3(0f, 1.5f, 0f);
        Quaternion blockingWallTurn = Quaternion.CreateFromAxisAngle(Vector3.UnitY, probe.TargetAnchor.YawRadians);
        TownSolid residentWall = new(TownCollision.Box, (blockingWallPos.X, blockingWallPos.Y, blockingWallPos.Z), blockingWallTurn, new Vector3(4f, 3f, 0.4f));

        SpatialSession simWallSession = engine.Spatial.CreateSession(new SpatialSessionConfig(1.0, 16, VoxelSurfaceMode.GreedyCubes));
        UploadTownCollision(engine, simWallSession, villageSite, towns, content, villageOrigin, [residentWall]);
        TownPeopleNavigation simWallNav = new(engine, simWallSession, w => w - villageOrigin, l => l + villageOrigin, Flat);
        TownActors simWallActors = new();
        TownPeopleSim simWall = new(towns, people, simWallNav, Flat, simWallActors.Folk);
        simWall.Update(villageSite, _ => villageRoster, midday, EnvironmentChannels.Clear, villageArrival, collisionRevision: 4, deltaSeconds: 0.1, enforceRange: false);
        ActiveTownPersonSnapshot turned = simWall.VisiblePeople().First(p => p.Person.Id == probe.Person.Id);
        Check.That(simWallNav.IsFacingClear(turned.WorldPos, turned.TargetAnchor.YawRadians),
            $"TownPeopleSim must turn {turned.Person.FullName}'s TargetAnchor.YawRadians away from a wall placed 1m ahead");
        Check.That(AngleDiff(turned.YawRadians, turned.TargetAnchor.YawRadians) < 0.01f,
            "placed resident initially faces their open TargetAnchor.YawRadians");

        // 2. Audit real towns across all 6 settlement kinds at midday and evening: zero anchored non-counter
        //    townspeople may stand facing a close wall or corner.
        Settlement[] auditSettlements =
        [
            Seated("Port Lee", SettlementKind.Port, -183_800, 133_400, capital: true, farmed: false),
            Seated("Stonebridge", SettlementKind.Town, -122_780, 110_810, farmed: true),
            Seated("Cedar Run", SettlementKind.Village, -90_000, 75_000, farmed: true),
            Seated("Clover Hill", SettlementKind.Hamlet, -75_000, 62_000, farmed: true),
            Seated("Long Acre", SettlementKind.Farmstead, -72_000, 60_000, farmed: true),
            Seated("Cairn Post", SettlementKind.TradingPost, 45_000, -15_000, farmed: false, inland: true),
        ];

        int totalChecked = 0;
        int totalTurnedFromWall = 0;
        foreach (Settlement settlement in auditSettlements)
        {
            TownSite townSite = TownSite.For(settlement, towns, Flat)!;
            TownRoster townRoster = TownPopulation.Resolve(TestWorldSeed, townSite, towns, $"valley:{settlement.Name}", culture, people);
            TownAnchorSet rawAnchors = TownAnchors.Build(townSite, towns);
            Dictionary<string, float> rawYawById = rawAnchors.All.GroupBy(a => a.Id, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First().YawRadians, StringComparer.Ordinal);
            Vector3 origin = new((float)townSite.Frame.X, 0f, (float)townSite.Frame.Z);
            Vector3 arrival = new((float)townSite.Arrival.X, (float)PadHeight, (float)townSite.Arrival.Z);

            SpatialSession townSession = engine.Spatial.CreateSession(new SpatialSessionConfig(1.0, 16, VoxelSurfaceMode.GreedyCubes));
            UploadTownCollision(engine, townSession, townSite, towns, content, origin);
            TownPeopleNavigation townNav = new(engine, townSession, w => w - origin, l => l + origin, Flat);
            TownActors townActors = new();
            TownPeopleSim townSim = new(towns, people, townNav, Flat, townActors.Folk);

            foreach (double hour in new[] { 10.0, 17.0 })
            {
                WorldTime t = new(Day: 2, DayFraction: hour / 24.0);
                townSim.Update(townSite, _ => townRoster, t, EnvironmentChannels.Clear, arrival, collisionRevision: 1, deltaSeconds: 0.1, enforceRange: false);
                foreach (ActiveTownPersonSnapshot snap in townSim.VisiblePeople())
                {
                    if (snap.State != TownPersonState.Anchored || snap.TargetAnchor.Kind == TownAnchorKind.Counter) continue;
                    totalChecked++;
                    if (rawYawById.TryGetValue(snap.TargetAnchor.Id, out float rawYaw) && AngleDiff(rawYaw, snap.TargetAnchor.YawRadians) > 0.01f)
                        totalTurnedFromWall++;
                    Check.That(townNav.IsFacingClear(snap.WorldPos, snap.TargetAnchor.YawRadians),
                        $"{settlement.Name}@{hour:F0}h: {snap.Person.FullName} at {snap.TargetAnchor.Id} ({snap.TargetAnchor.Kind}) must not face a close wall/corner (center={townNav.RayClearance(snap.WorldPos, snap.TargetAnchor.YawRadians):F2}m)");
                }
            }
        }

        Check.That(totalChecked >= 60, $"expected to audit at least 60 anchored townspeople across all 6 settlement kinds (audited {totalChecked})");
        Check.That(totalTurnedFromWall > 0, "real-town audit confirms wall/corner-facing anchors were caught and turned to the open side");
    });
});

Check.Section("TownPeopleNavigation decouples water updates, keeps town box stable, caches column supports, and staggers route plans (#12696)", () =>
{
    Settlement village = Seated("Cedar Run", SettlementKind.Village, -90_000, 75_000, farmed: true);
    TownSite villageSite = TownSite.For(village, towns, Flat)!;
    TownAnchorSet villageAnchors = TownAnchors.Build(villageSite, towns);
    Vector3 villageOrigin = new((float)villageSite.Frame.X, 0f, (float)villageSite.Frame.Z);
    Vector3 villageArrival = new((float)villageSite.Arrival.X, (float)PadHeight, (float)villageSite.Arrival.Z);

    using EngineTestHost host = EngineTestHost.Create(new EngineTestHostOptions { Content = files });
    host.Call(engine =>
    {
        SpatialSession session = engine.Spatial.CreateSession(new SpatialSessionConfig(1.0, 16, VoxelSurfaceMode.GreedyCubes));
        UploadTownCollision(engine, session, villageSite, towns, content, villageOrigin);

        // 1. WaterRevision decoupling & incremental water scan:
        //    - Bumping waterRevision with no closed-cell change does NOT rebuild collision nav, re-pick hub,
        //      re-explain cached columns, or re-apply traversal overlays.
        //    - Raising water over a street strip closes those cells via ReplaceNavigationTraversal without rebuilding collision nav.
        bool floodStrip = false;
        double floodCenterX = villageArrival.X + 4.0;
        double floodCenterZ = villageArrival.Z;
        TownPeopleNavigation waterNav = new(
            engine,
            session,
            w => w - villageOrigin,
            l => l + villageOrigin,
            Flat,
            waterAt: (wx, wz) =>
            {
                if (floodStrip && Math.Abs(wx - floodCenterX) <= 2.5 && Math.Abs(wz - floodCenterZ) <= 2.5)
                    return (PadHeight + 1.2, 1.2, false);
                return null;
            },
            incrementalWater: true);

        Check.That(waterNav.EnsurePublished(villageAnchors, villageArrival, collisionRevision: 1, waterRevision: 1),
            "initial publish installs collision grid cleanly");
        Check.That(!waterNav.Published && waterNav.WaterScanPending,
            "incremental water mode keeps Published false until the initial water scan finishes (#12696 R12696-1)");
        int initialSlices = 0;
        while ((waterNav.WaterScanPending || !waterNav.Published) && initialSlices < 400)
        {
            waterNav.EnsurePublished(villageAnchors, villageArrival, collisionRevision: 1, waterRevision: 1);
            initialSlices++;
        }

        Check.That(!waterNav.WaterScanPending && waterNav.Published, "incremental water scan finishes cleanly and publishes nav");
        Check.That(initialSlices > 0, $"incremental water scan runs across multiple budgeted slices (took {initialSlices} slices)");
        Check.Equal(0, waterNav.ClosedWaterCells, "dry town closes zero water cells");

        // Warm anchor cache and measure baseline counters.
        TownAnchor sampleAnchor = villageAnchors.ByKind(TownAnchorKind.StreetStroll).First();
        Vector3 cachedAnchorPos = waterNav.ResolveWalkableAnchor(sampleAnchor);
        int replacesBefore = waterNav.CollisionReplaces;
        int hubsBefore = waterNav.HubPicks;
        int traversalBefore = waterNav.TraversalApplies;

        // WaterRevision bump with unchanged closed set: 0 collision replaces, 0 hub picks, 0 traversal applies.
        Check.That(!waterNav.EnsurePublished(villageAnchors, villageArrival, collisionRevision: 1, waterRevision: 2),
            "waterRevision bump does not trigger solid collision nav rebuild");
        int drySlices = 0;
        while (waterNav.WaterScanPending && drySlices < 200)
        {
            waterNav.EnsurePublished(villageAnchors, villageArrival, collisionRevision: 1, waterRevision: 2);
            drySlices++;
        }

        Check.That(!waterNav.WaterScanPending, "second water scan completes");
        Check.Equal(replacesBefore, waterNav.CollisionReplaces, "water-only refresh never calls ReplaceCollisionNavigation");
        Check.Equal(hubsBefore, waterNav.HubPicks, "water-only refresh keeps street hub");
        Check.Equal(traversalBefore, waterNav.TraversalApplies, "unchanged closed water set skips ReplaceNavigationTraversal");
        Check.Equal(cachedAnchorPos, waterNav.ResolveWalkableAnchor(sampleAnchor), "water-only refresh preserves cached anchors");

        // Now flood a strip and bump waterRevision -> closes flooded cells without solid collision rebuild.
        floodStrip = true;
        waterNav.EnsurePublished(villageAnchors, villageArrival, collisionRevision: 1, waterRevision: 3);
        int floodSlices = 0;
        while (waterNav.WaterScanPending && floodSlices < 200)
        {
            waterNav.EnsurePublished(villageAnchors, villageArrival, collisionRevision: 1, waterRevision: 3);
            floodSlices++;
        }

        Check.That(!waterNav.WaterScanPending, "flooded water scan completes");
        Check.Equal(replacesBefore, waterNav.CollisionReplaces, "flooding water still does not rebuild solid collision nav");
        Check.That(waterNav.ClosedWaterCells > 0, $"flooded strip closes walkable water cells (closed={waterNav.ClosedWaterCells})");
        Check.Equal(traversalBefore + 1, waterNav.TraversalApplies, "changed water set calls ReplaceNavigationTraversal once");

        // A third bump with the exact same flooded strip reuses cached column supports and skips ReplaceNavigationTraversal.
        int explainsAfterFlood = waterNav.ColumnExplains;
        int traversalAfterFlood = waterNav.TraversalApplies;
        waterNav.EnsurePublished(villageAnchors, villageArrival, collisionRevision: 1, waterRevision: 4);
        for (int s = 0; s < 200 && waterNav.WaterScanPending; s++)
            waterNav.EnsurePublished(villageAnchors, villageArrival, collisionRevision: 1, waterRevision: 4);
        Check.Equal(explainsAfterFlood, waterNav.ColumnExplains, "subsequent water refresh reuses cached wet-column supports");
        Check.Equal(traversalAfterFlood, waterNav.TraversalApplies, "unchanged flooded set skips redundant ReplaceNavigationTraversal");

        // 2. Vertical focusWorld.Y shifts and in-town horizontal moves must NOT re-derive the town's navigation box.
        long revBeforeMove = waterNav.PublishRevision;
        Check.That(!waterNav.EnsurePublished(villageAnchors, villageArrival + new Vector3(0f, 3.5f, 0f), collisionRevision: 1, waterRevision: 4),
            "shifting focusWorld.Y does not trigger town nav box rebuild");
        Check.That(!waterNav.EnsurePublished(villageAnchors, villageArrival + new Vector3(30f, -2.0f, 20f), collisionRevision: 1, waterRevision: 4),
            "walking >24m inside a whole-town nav box does not trigger nav rebuild");
        Check.Equal(revBeforeMove, waterNav.PublishRevision, "PublishRevision stays unchanged across in-town focus moves");
        Check.Equal(replacesBefore, waterNav.CollisionReplaces, "CollisionReplaces stays unchanged across in-town focus moves");

        // 3. Expanding-ring support lookup + column cache avoids 169-column sweeps.
        TownAnchor strollAnchor = villageAnchors.ByKind(TownAnchorKind.StreetStroll).Last();
        Vector3 strollRaw = new((float)strollAnchor.WorldPos.X, (float)PadHeight, (float)strollAnchor.WorldPos.Z);
        int explainsBeforeLookup = waterNav.ColumnExplains;
        Vector3? snappedStroll = waterNav.NearestSupport(strollRaw, ringCells: 6);
        int explainsUsed = waterNav.ColumnExplains - explainsBeforeLookup;
        Check.That(snappedStroll is not null, "NearestSupport finds street-connected support");
        Check.That(explainsUsed <= 9, $"expanding-ring lookup on walkable street checks at most ring 0-1 (<=9 columns, used {explainsUsed})");
        int explainsBeforeRepeat = waterNav.ColumnExplains;
        Check.Equal(snappedStroll, waterNav.NearestSupport(strollRaw, ringCells: 6), "repeated NearestSupport returns identical spot");
        Check.Equal(explainsBeforeRepeat, waterNav.ColumnExplains, "repeated NearestSupport hits column cache with 0 ExplainCollisionNavigationColumn calls");

        // 4. Staggered schedule transitions on Port Lee (43 people): bounded per-update route budget prevents simultaneous bursts
        //    while every resident still finishes their route with 0 stuck recoveries.
        Settlement port = Seated("Port Lee", SettlementKind.Port, -183_800, 133_400, capital: true, farmed: false);
        TownSite portSite = TownSite.For(port, towns, Flat)!;
        TownRoster portRoster = TownPopulation.Resolve(TestWorldSeed, portSite, towns, "valley:Port Lee", culture, people);
        Vector3 portOrigin = new((float)portSite.Frame.X, 0f, (float)portSite.Frame.Z);
        Vector3 portArrival = new((float)portSite.Arrival.X, (float)PadHeight, (float)portSite.Arrival.Z);

        SpatialSession portSession = engine.Spatial.CreateSession(new SpatialSessionConfig(1.0, 16, VoxelSurfaceMode.GreedyCubes));
        UploadTownCollision(engine, portSession, portSite, towns, content, portOrigin);
        TownPeopleNavigation portNav = new(engine, portSession, w => w - portOrigin, l => l + portOrigin, Flat);
        TownActors portActors = new();
        TownPeopleSim portSim = new(towns, people, portNav, Flat, portActors.Folk);

        // Reconcile at 16:59 clear, then cross 17:00 where many residents switch errands at once.
        WorldTime beforeFive = new(Day: 1, DayFraction: (16 * 60 + 59) / 1440.0);
        portSim.Update(portSite, _ => portRoster, beforeFive, EnvironmentChannels.Clear, portArrival, collisionRevision: 1, deltaSeconds: 0.1, enforceRange: false);
        int dispatchedBefore = portSim.RoutesDispatched;

        WorldTime atFive = new(Day: 1, DayFraction: (17 * 60) / 1440.0);
        portSim.Update(portSite, _ => portRoster, atFive, EnvironmentChannels.Clear, portArrival, collisionRevision: 1, deltaSeconds: 0.25, enforceRange: false);
        int dispatchedInFirstTick = portSim.RoutesDispatched - dispatchedBefore;
        Check.That(dispatchedInFirstTick <= TownPeopleSim.DefaultMaxRoutePlansPerUpdate,
            $"single update dispatches at most {TownPeopleSim.DefaultMaxRoutePlansPerUpdate} routes (dispatched {dispatchedInFirstTick})");

        // Drain staggered schedule and walk everyone to their destinations.
        WorldTime clock = atFive;
        for (int tick = 0; tick < 240; tick++)
        {
            clock = WorldClock.Advance(clock, 0.25);
            portSim.Update(portSite, _ => portRoster, clock, EnvironmentChannels.Clear, portArrival, collisionRevision: 1, deltaSeconds: 0.25, enforceRange: false);
        }

        Check.Equal(0, portSim.PendingScheduleCount, "staggered schedule drains cleanly over subsequent updates");
        Check.That(portSim.RoutesDispatched > TownPeopleSim.DefaultMaxRoutePlansPerUpdate,
            $"multiple Port Lee residents dispatched routes across staggered updates (total={portSim.RoutesDispatched})");
        Check.Equal(0, portSim.StuckRecoveries, "staggered Port Lee transitions complete with 0 stuck recoveries");

        // 6. Initially flooded street strip during pending incremental scan (initial publish AND after solid rebuild) (#12696 R12696-1):
        //    No placement, snap, or route may cross the flooded strip before the scan closes it.
        SpatialSession stripSession = engine.Spatial.CreateSession(new SpatialSessionConfig(1.0, 16, VoxelSurfaceMode.GreedyCubes));
        UploadTownCollision(engine, stripSession, villageSite, towns, content, villageOrigin);
        TownRoster villageRoster = TownPopulation.Resolve(TestWorldSeed, villageSite, towns, "valley:Cedar Run", culture, people);
        Vector3 drySouth = villageArrival;
        Vector3 dryNorth = new(villageArrival.X, (float)PadHeight, villageArrival.Z - 14f);
        double stripCenterX = villageArrival.X;
        double stripCenterZ = villageArrival.Z - 7.0;
        bool InInitialStrip(double wx, double wz) => Math.Abs(wx - stripCenterX) <= 4.5 && Math.Abs(wz - stripCenterZ) <= 2.0;
        TownPeopleNavigation stripNav = new(
            engine,
            stripSession,
            w => w - villageOrigin,
            l => l + villageOrigin,
            Flat,
            waterAt: (wx, wz) => InInitialStrip(wx, wz) ? (PadHeight + 1.2, 1.2, false) : null,
            incrementalWater: true);
        TownActors stripActors = new();
        TownPeopleSim stripSim = new(towns, people, stripNav, Flat, stripActors.Folk, maxRoutePlansPerUpdate: 1);

        WorldTime stripTime = new(Day: 1, DayFraction: 10.0 / 24.0);
        stripSim.Update(villageSite, _ => villageRoster, stripTime, EnvironmentChannels.Clear, villageArrival, collisionRevision: 1, deltaSeconds: 0.1, enforceRange: false, waterRevision: 1);
        Check.That(stripNav.WaterScanPending && !stripNav.Published,
            "initial publish with flooded strip keeps Published false during pending incremental scan (#12696 R12696-1)");
        Check.That(stripNav.PlanRoute(drySouth, dryNorth).Outcome != NavigationPathOutcome.Reached,
            "PlanRoute refuses to route across an unclosed initially flooded strip during pending scan");
        Check.Equal(0, stripSim.RoutesDispatched, "sim dispatches zero routes while initial water scan is pending");
        Check.That(stripSim.VisiblePeople().All(p => !stripNav.IsWaterClosedAt(p.WorldPos)),
            "no visible resident spawns standing inside the initially flooded strip during pending scan");

        for (int s = 0; s < 400 && !stripNav.Published; s++)
            stripNav.EnsurePublished(villageAnchors, villageArrival, collisionRevision: 1, waterRevision: 1);
        Check.That(stripNav.Published && stripNav.ClosedWaterCells > 0,
            $"initial flooded strip scan completes and closes water cells (closed={stripNav.ClosedWaterCells})");
        TownNavRoute dryDetour = stripNav.PlanRoute(drySouth, dryNorth);
        Check.Equal(NavigationPathOutcome.Reached, dryDetour.Outcome, "dry route detours cleanly around the initially flooded strip");
        Check.That(dryDetour.Waypoints.All(wp => !stripNav.IsWaterClosedAt(wp)),
            "detour around initially flooded strip places zero waypoints in water");

        // Trigger a solid collision rebuild (add a solid post so ProjectionHash changes) and verify the strip stays water-safe during the post-rebuild scan.
        {
            List<StaticMeshAsset> assets = [];
            List<Vector3> verts = [];
            List<Triangle> tris = [];
            List<StaticMeshInstance> insts = [];
            TownCollision rebuildCol = new(content);
            double groundHalf = Math.Max(48.0, villageSite.Settlement.Ground.ReachMetres + 32.0);
            rebuildCol.Add(
                [
                    new TownSolid(TownCollision.Box, (villageSite.Frame.X, PadHeight - 1.0, villageSite.Frame.Z), Quaternion.Identity, new Vector3((float)(groundHalf * 2.0), 2f, (float)(groundHalf * 2.0))),
                    new TownSolid(TownCollision.Box, (villageArrival.X + 18.0, PadHeight + 1.5, villageArrival.Z - 2.0), Quaternion.Identity, new Vector3(2f, 3f, 2f)),
                ],
                assets, verts, tris, insts);
            for (int i = 0; i < insts.Count; i++)
                insts[i] = insts[i] with { Transform = insts[i].Transform with { Translation = insts[i].Transform.Translation - villageOrigin } };
            engine.Spatial.ReplaceCollision(new CollisionReplaceRequest(stripSession, assets.ToArray(), verts.ToArray(), tris.ToArray(), insts.ToArray()));
        }

        stripNav.EnsurePublished(villageAnchors, villageArrival, collisionRevision: 2, waterRevision: 1);
        Check.That(stripNav.WaterScanPending && !stripNav.Published,
            "solid rebuild resets Published to false until the post-rebuild water scan closes the flooded strip (#12696 R12696-1)");
        Check.That(stripNav.PlanRoute(drySouth, dryNorth).Outcome != NavigationPathOutcome.Reached,
            "PlanRoute refuses to cross the flooded strip while post-rebuild water scan is pending");
        for (int s = 0; s < 400 && !stripNav.Published; s++)
            stripNav.EnsurePublished(villageAnchors, villageArrival, collisionRevision: 2, waterRevision: 1);
        Check.That(stripNav.Published && stripNav.ClosedWaterCells > 0,
            $"post-rebuild water scan completes and closes strip again (closed={stripNav.ClosedWaterCells})");
        TownNavRoute postRebuildRoute = stripNav.PlanRoute(drySouth, dryNorth);
        Check.Equal(NavigationPathOutcome.Reached, postRebuildRoute.Outcome, "post-rebuild dry route still reaches cleanly");
        Check.That(postRebuildRoute.Waypoints.All(wp => !stripNav.IsWaterClosedAt(wp)),
            "post-rebuild route places zero waypoints in water");

        // 7. Invalidated walkers hold safely in place when replan budget is exhausted, while unaffected walkers keep moving (#12696 R12696-2).
        SpatialSession holdSession = engine.Spatial.CreateSession(new SpatialSessionConfig(1.0, 16, VoxelSurfaceMode.GreedyCubes));
        UploadTownCollision(engine, holdSession, portSite, towns, content, portOrigin);
        (double MinX, double MaxX, double MinZ, double MaxZ)? dynamicFlood = null;
        TownPeopleNavigation holdNav = new(
            engine,
            holdSession,
            w => w - portOrigin,
            l => l + portOrigin,
            Flat,
            waterAt: (wx, wz) => dynamicFlood is { } f && wx >= f.MinX && wx <= f.MaxX && wz >= f.MinZ && wz <= f.MaxZ
                ? (PadHeight + 1.2, 1.2, false)
                : null,
            incrementalWater: true);
        TownActors holdActors = new();
        TownPeopleSim holdSim = new(towns, people, holdNav, Flat, holdActors.Folk, maxRoutePlansPerUpdate: 1);

        WorldTime holdClock = new(Day: 1, DayFraction: (16 * 60 + 59) / 1440.0);
        holdSim.Update(portSite, _ => portRoster, holdClock, EnvironmentChannels.Clear, portArrival, collisionRevision: 1, deltaSeconds: 0.1, enforceRange: false, waterRevision: 1);
        int initialHoldSlices = 0;
        for (int s = 0; s < 500 && !holdNav.Published; s++)
        {
            holdSim.Update(portSite, _ => portRoster, holdClock, EnvironmentChannels.Clear, portArrival, collisionRevision: 1, deltaSeconds: 0.01, enforceRange: false, waterRevision: 1);
            if (holdNav.WaterScanPending) initialHoldSlices++;
        }
        Check.That(holdNav.Published, "Port Lee nav publishes cleanly for walker hold check");

        // Cross 17:00 so multiple residents start walking at full stride on distinct routes (staggered at maxRoutePlansPerUpdate=1).
        holdClock = new(Day: 1, DayFraction: (17 * 60) / 1440.0);
        for (int s = 0; s < 160; s++)
        {
            holdClock = WorldClock.Advance(holdClock, 0.05);
            holdSim.Update(portSite, _ => portRoster, holdClock, EnvironmentChannels.Clear, portArrival, collisionRevision: 1, deltaSeconds: 0.05, enforceRange: false, waterRevision: 1);
            if (holdSim.WalkingCount >= 4 && holdSim.AllPeople().Count(p => p.State == TownPersonState.Walking && p.Stride >= 0.8f) >= 4)
                break;
        }

        IReadOnlyList<ActiveWalkRouteSnapshot> routes = holdSim.ActiveWalkRoutes();
        ActiveWalkRouteSnapshot? affectedRoute = null;
        ActiveWalkRouteSnapshot? unaffectedRoute = null;
        foreach (ActiveWalkRouteSnapshot cand in routes)
        {
            ActiveTownPersonSnapshot candSnap = holdSim.AllPeople().First(p => p.Person.Id == cand.Person.Id);
            if (candSnap.Stride < 0.8f || cand.RemainingWaypoints.Length < 6) continue;
            long candX = (long)Math.Floor(cand.WorldPos.X), candZ = (long)Math.Floor(cand.WorldPos.Z);
            // Pick a waypoint just ahead of cand so cand sits strictly outside it when the flood lands.
            Vector3? floodCell = null;
            for (int w = 0; w < Math.Min(4, cand.RemainingWaypoints.Length - 2); w++)
            {
                Vector3 wp = cand.RemainingWaypoints[w];
                long wx = (long)Math.Floor(wp.X), wz = (long)Math.Floor(wp.Z);
                if (wx == candX && wz == candZ) continue;
                float dist = Vector2.Distance(new(cand.WorldPos.X, cand.WorldPos.Z), new(wp.X, wp.Z));
                if (dist >= 1.2f && dist <= 3.5f)
                {
                    floodCell = wp;
                    break;
                }
            }

            if (floodCell is not Vector3 fc) continue;
            long fx = (long)Math.Floor(fc.X), fz = (long)Math.Floor(fc.Z);
            ActiveWalkRouteSnapshot? dryPeer = routes.Cast<ActiveWalkRouteSnapshot?>().FirstOrDefault(other =>
                other is { } o
                && o.Person.Id != cand.Person.Id
                && o.RemainingWaypoints.Length >= 5
                && holdSim.AllPeople().First(p => p.Person.Id == o.Person.Id).Stride >= 0.8f
                && Vector2.Distance(new(o.WorldPos.X, o.WorldPos.Z), new(fc.X, fc.Z)) > 3f
                && o.RemainingWaypoints.All(owp => Math.Abs(Math.Floor(owp.X) - fx) > 1 || Math.Abs(Math.Floor(owp.Z) - fz) > 1));
            if (dryPeer is { } peer)
            {
                affectedRoute = cand;
                unaffectedRoute = peer;
                dynamicFlood = (fx, fx, fz, fz);
                break;
            }
        }

        Check.That(affectedRoute is not null && unaffectedRoute is not null && dynamicFlood is not null,
            $"found an active walker with a dry peer to verify flood-hold under exhausted budget (walking={holdSim.WalkingCount}, routes={routes.Count})");
        PersonId affectedId = affectedRoute!.Value.Person.Id;
        PersonId unaffectedId = unaffectedRoute!.Value.Person.Id;

        // Advance the incremental water scan up to just before its final slice with dt=0 (holding walker positions),
        // then step with dt=0.05 so the flood-apply update (where replan budgets are 0) runs real movement for unaffected walkers.
        int travBeforeHold = holdNav.TraversalApplies;
        int preSlices = Math.Max(0, initialHoldSlices - 3);
        for (int pre = 0; pre < preSlices; pre++)
        {
            holdSim.Update(portSite, _ => portRoster, holdClock, EnvironmentChannels.Clear, portArrival, collisionRevision: 1, deltaSeconds: 0.0, enforceRange: false, waterRevision: 2);
            if (!holdNav.WaterScanPending) break;
        }

        Check.Equal(travBeforeHold, holdNav.TraversalApplies, "water scan is still pending right before the final movement slices");

        bool observedFloodApplyTick = false;
        Vector3 affectedPosBefore = default, unaffectedPosBefore = default;
        for (int s = 0; s < 100; s++)
        {
            ActiveTownPersonSnapshot affSnap = holdSim.AllPeople().First(p => p.Person.Id == affectedId);
            ActiveTownPersonSnapshot drySnap = holdSim.AllPeople().First(p => p.Person.Id == unaffectedId);
            affectedPosBefore = affSnap.WorldPos;
            unaffectedPosBefore = drySnap.WorldPos;

            double stepDt = 0.05;
            holdClock = WorldClock.Advance(holdClock, stepDt);
            holdSim.Update(portSite, _ => portRoster, holdClock, EnvironmentChannels.Clear, portArrival, collisionRevision: 1, deltaSeconds: stepDt, enforceRange: false, waterRevision: 2);
            if (holdNav.TraversalApplies > travBeforeHold)
            {
                observedFloodApplyTick = true;
                break;
            }
        }

        Check.That(observedFloodApplyTick, "incremental flood scan applied ReplaceNavigationTraversal on a live movement update");
        ActiveTownPersonSnapshot affectedAtFlood = holdSim.AllPeople().First(p => p.Person.Id == affectedId);
        ActiveTownPersonSnapshot unaffectedAtFlood = holdSim.AllPeople().First(p => p.Person.Id == unaffectedId);
        float affectedMovedAtFlood = Vector2.Distance(new(affectedAtFlood.WorldPos.X, affectedAtFlood.WorldPos.Z), new(affectedPosBefore.X, affectedPosBefore.Z));
        float unaffectedMovedAtFlood = Vector2.Distance(new(unaffectedAtFlood.WorldPos.X, unaffectedAtFlood.WorldPos.Z), new(unaffectedPosBefore.X, unaffectedPosBefore.Z));
        Check.That(affectedAtFlood.State == TownPersonState.Walking && affectedMovedAtFlood < 1e-4f && !holdNav.IsWaterClosedAt(affectedAtFlood.WorldPos),
            $"affected walker holds dry in place on exhausted-budget flood update (state={affectedAtFlood.State}, moved={affectedMovedAtFlood:F4})");
        Check.That(unaffectedAtFlood.State == TownPersonState.Walking && unaffectedMovedAtFlood > 0.01f,
            $"unaffected walker continues moving normally on the flood update (state={unaffectedAtFlood.State}, moved={unaffectedMovedAtFlood:F4})");

        // On subsequent updates once budget returns, the affected walker replans a dry detour and resumes walking without entering the flood cell.
        Vector3 affectedPosAfterHold = affectedAtFlood.WorldPos;
        bool everEnteredFlood = false;
        for (int s = 0; s < 40; s++)
        {
            holdClock = WorldClock.Advance(holdClock, 0.1);
            holdSim.Update(portSite, _ => portRoster, holdClock, EnvironmentChannels.Clear, portArrival, collisionRevision: 1, deltaSeconds: 0.1, enforceRange: false, waterRevision: 2);
            ActiveTownPersonSnapshot now = holdSim.AllPeople().First(p => p.Person.Id == affectedId);
            if (holdNav.IsWaterClosedAt(now.WorldPos)) everEnteredFlood = true;
        }

        ActiveTownPersonSnapshot affectedResumed = holdSim.AllPeople().First(p => p.Person.Id == affectedId);
        float affectedResumedDist = Vector2.Distance(new(affectedResumed.WorldPos.X, affectedResumed.WorldPos.Z), new(affectedPosAfterHold.X, affectedPosAfterHold.Z));
        Check.That(!everEnteredFlood, "affected walker never enters the flooded cell during or after replanning");
        Check.That(affectedResumedDist > 0.5f, $"affected walker resumes moving cleanly after replanning (moved={affectedResumedDist:F2}m)");
    });

    // 5. Deferred navigation publication installs cleanly across Engine update turns without hanging or self-cancelling.
    TownPeopleNavigation? deferredNav = null;
    host.Call(engine =>
    {
        SpatialSession deferredSession = engine.Spatial.CreateSession(new SpatialSessionConfig(1.0, 16, VoxelSurfaceMode.GreedyCubes));
        UploadTownCollision(engine, deferredSession, villageSite, towns, content, villageOrigin);
        deferredNav = new TownPeopleNavigation(engine, deferredSession, w => w - villageOrigin, l => l + villageOrigin, Flat, gridId: TownPeopleNavigation.TownPeopleGridId + 1, deferredPublish: true);
        deferredNav.EnsurePublished(villageAnchors, villageArrival, collisionRevision: 1);
    });
    for (int poll = 0; poll < 200 && !deferredNav!.Published; poll++)
    {
        Thread.Sleep(5);
        host.Call(_ => deferredNav!.EnsurePublished(villageAnchors, villageArrival, collisionRevision: 1));
    }

    Check.That(deferredNav!.Published && deferredNav.LastWalkableCells > 100,
        $"deferred navigation build installs cleanly (published={deferredNav.Published}, walkable={deferredNav.LastWalkableCells})");

    long revAfterFirstDeferred = deferredNav.PublishRevision;
    host.Call(_ => deferredNav.EnsurePublished(villageAnchors, villageArrival, collisionRevision: 2));
    for (int poll = 0; poll < 200 && deferredNav.PublishRevision == revAfterFirstDeferred; poll++)
    {
        Thread.Sleep(5);
        host.Call(_ => deferredNav.EnsurePublished(villageAnchors, villageArrival, collisionRevision: 2));
    }

    Check.Equal(revAfterFirstDeferred + 1, deferredNav.PublishRevision,
        "second deferred collision revision installs cleanly without self-cancelling");
});

Check.Section("shared Noticing routes town violence, gunshots, and witness knowledge through WorldBarriers (#13112)", () =>
{
    Settlement village = Seated("Cedar Run", SettlementKind.Village, 0, 0, farmed: true);
    TownSite site = TownSite.For(village, towns, Flat)!;
    TownRoster roster = TownPopulation.Resolve(TestWorldSeed, site, towns, "valley:Cedar Run", culture, people);
    Vector3 origin = new((float)site.Frame.X, 0f, (float)site.Frame.Z);
    Vector3 arrival = new((float)site.Arrival.X, (float)PadHeight, (float)site.Arrival.Z);

    using EngineTestHost host = EngineTestHost.Create(new EngineTestHostOptions { Content = files });
    host.Call(engine =>
    {
        SpatialSession session = engine.Spatial.CreateSession(new SpatialSessionConfig(1.0, 16, VoxelSurfaceMode.GreedyCubes));
        UploadTownCollision(engine, session, site, towns, content, origin);
        TownActors actors = new();
        TownPeopleNavigation nav = new(engine, session, w => w - origin, l => l + origin, Flat);
        WorldBarriers barriers = new(engine.Spatial, () => session, () => session);
        double clockSeconds = 11.25 * (WorldClock.DaySeconds / 24d);
        TownPeopleSim sim = null!;
        WanderingNoticingModule noticing = new(
            barriers: barriers,
            clockSeconds: () => clockSeconds,
            isOverworld: () => true,
            isNight: () => false,
            weatherAir: () => default,
            worldToLocal: w => w - origin,
            localToWorld: l => l + origin)
        {
            ReadPlayer = () => new NoticingPlayerSnapshot("land", arrival - origin, arrival, 1.5f, false, 1f, false, false, false),
            GatherPeople = list => sim.GatherNoticingEntries(list, w => w - origin),
            OnPersonFrightened = (shortHex, _, _) => sim.FrightenFromNoticing(shortHex),
        };
        sim = new TownPeopleSim(towns, people, nav, Flat, actors.Folk)
        {
            Noticing = noticing,
            WorldToLocal = w => w - origin,
        };
        noticing.Start();

        WorldTime midday = new(6, 11.25 / 24d);
        EnvironmentChannels clear = new(0, 0.1, 0.1, 0.1, 0, 0);
        sim.Update(site, _ => roster, midday, clear, arrival, 0.1, 1);
        sim.Update(site, _ => roster, midday, clear, arrival, 0.1, 2);

        Townsperson[] outdoors = [.. actors.Townspeople().Where(IsOut)];
        Check.That(outdoors.Length >= 2, $"village has outdoors residents at midday ({outdoors.Length})");
        Townsperson struck = outdoors[0];
        sim.Struck(struck, landed: true);
        sim.Update(site, _ => roster, midday, clear, arrival, 0.2, 3);
        Check.That(IsAfraid(struck), "struck resident takes fright via shared Noticing");
        string inspectLine = noticing.InspectPersonLines(struck.Person.Id);
        Check.That(inspectLine.Contains("struck", StringComparison.OrdinalIgnoreCase),
            $"InspectPersonLines reports witness memory after town blow: {inspectLine}");

        // Gunshot near the town frightens outdoor residents who hear it and leaves a shot trace.
        long shotId = noticing.ReportGunshot(struck.WorldPos - origin, struck.WorldPos, 10f, "flintlock-musket");
        Check.That(shotId > 0 && noticing.ReadoutTraces().Contains(WanderingNoticingIds.TraceShot, StringComparison.Ordinal),
            "gunshot in town leaves a shot trace in shared Traces");
        noticing.Dispose();
    });
});

Check.Section("WanderingPeopleDays drives Reasons, SetOut errands, inn seating, shop attendance, and Reasons.Explain (#13114)", () =>
{
    Settlement village = Seated("Alder Crossing", SettlementKind.Village, -92_000, 77_000, farmed: true);
    TownSite site = TownSite.For(village, towns, Flat)!;
    TownRoster roster = TownPopulation.Resolve(TestWorldSeed, site, towns, "valley:Alder Crossing", culture, people);
    Vector3 origin = new((float)site.Frame.X, 0f, (float)site.Frame.Z);
    Vector3 arrival = new((float)site.Arrival.X, (float)PadHeight, (float)site.Arrival.Z);

    using EngineTestHost host = EngineTestHost.Create();
    host.Call(engine =>
    {
        SpatialSession session = engine.Spatial.CreateSession(new SpatialSessionConfig(1.0, 16, VoxelSurfaceMode.GreedyCubes));
        UploadTownCollision(engine, session, site, towns, content, origin);

        TownPeopleNavigation nav = new(engine, session, w => w - origin, l => l + origin, Flat);
        TownActors actors = new();
        TownPeopleSim sim = new(towns, people, nav, Flat, actors.Folk);

        // 1. Midday clear: live Reasons & Towns evaluate active town, counter shopkeeper is attending work!
        WorldTime midday = new(Day: 2, DayFraction: 11.0 / 24.0);
        sim.Update(site, _ => roster, midday, EnvironmentChannels.Clear, arrival, collisionRevision: 1, deltaSeconds: 0.1, enforceRange: false);
        Check.That(sim.Days is not null, "TownPeopleSim owns live WanderingPeopleDays when town is active (#13114)");
        Townsperson keeper = actors.Townspeople().FirstOrDefault(p =>
            p.State == TownPersonState.Anchored && string.Equals(p.Activity, "work", StringComparison.Ordinal))
            ?? actors.Townspeople().First(IsOut);

        RustyWorlds.Days.Being? middayBeing = sim.BeingOf(keeper.Person.Id);
        Check.That(middayBeing is not null && middayBeing.Reason == WanderingPeopleDays.ReasonUsualDay,
            $"midday worker governed by shared Reasons 'their day' (got {middayBeing?.Reason ?? "null"}, #13114)");
        Check.That(sim.IsKeeperAttending(keeper.Person.Id),
            "on-duty daytime worker is attending their post (#13114)");

        // 2. Night (02:00): shopkeeper sleeps indoors behind HomeSeat; IsKeeperAttending returns false!
        WorldTime night = new(Day: 2, DayFraction: 2.0 / 24.0);
        sim.Update(site, _ => roster, night, EnvironmentChannels.Clear, arrival, collisionRevision: 1, deltaSeconds: 0.1, enforceRange: false);
        RustyWorlds.Days.Being? nightBeing = sim.BeingOf(keeper.Person.Id);
        Check.That(nightBeing is not null && nightBeing.Stay.Does == "sleep" && nightBeing.Seat is { } nightSeat && nightSeat.For == WanderingPeopleDays.HomeSeat,
            $"at 02:00 resident sleeps with RustyWorlds.Towns HomeSeat (reason={nightBeing?.Reason}, does={nightBeing?.Stay.Does}, seat={nightBeing?.Seat}, #13114)");
        Check.That(!sim.IsKeeperAttending(keeper.Person.Id),
            "sleeping shopkeeper does NOT attend counter at 02:00 (#13114)");

        // 3. Return to midday clear and start a live SetOut errand -> preempts 'their day', walks via Engine nav, exposes Reasons.Explain, and auto-settles on expiry!
        sim.Update(site, _ => roster, midday, EnvironmentChannels.Clear, arrival, collisionRevision: 1, deltaSeconds: 0.1, enforceRange: false);
        TownAnchor errandSpot = sim.ActiveAnchors!.ByKind(TownAnchorKind.MarketSpot).FirstOrDefault()
            ?? sim.ActiveAnchors.ByKind(TownAnchorKind.StreetStroll).FirstOrDefault()
            ?? sim.ActiveAnchors.FallbackArrival;
        // Pick an anchor distinctly away from keeper's work spot if available so a real route dispatches.
        TownAnchor distinctSpot = sim.ActiveAnchors.All
            .Where(a => a.Kind is TownAnchorKind.MarketSpot or TownAnchorKind.StreetStroll or TownAnchorKind.Quay or TownAnchorKind.Shrine)
            .OrderByDescending(a => Math.Pow(a.WorldPos.X - keeper.WorldPos.X, 2) + Math.Pow(a.WorldPos.Z - keeper.WorldPos.Z, 2))
            .FirstOrDefault() ?? errandSpot;

        int routesBeforeErrand = sim.RoutesDispatched;
        Check.That(sim.BeginErrand(keeper.Person.Id, "fetch-help", "fetch-help", distinctSpot, indoors: false, durationSeconds: 20d),
            "BeginErrand registers live SetOut errand (#13114)");
        WorldTime errandTick = new(Day: 2, DayFraction: midday.DayFraction + (1.0 / WorldClock.DaySeconds));
        sim.Update(site, _ => roster, errandTick, EnvironmentChannels.Clear, arrival, collisionRevision: 1, deltaSeconds: 0.2, enforceRange: false);

        RustyWorlds.Days.Being? errandBeing = sim.BeingOf(keeper.Person.Id);
        Check.That(errandBeing is not null && errandBeing.Reason == WanderingPeopleDays.ReasonErrand && errandBeing.Stay.Does == "fetch-help",
            $"active SetOut errand preempts usual day (reason={errandBeing?.Reason}, does={errandBeing?.Stay.Does}, #13114)");
        Check.That(!sim.IsKeeperAttending(keeper.Person.Id),
            "keeper away on a SetOut errand is not attending their counter (#13114)");
        Check.That(sim.RoutesDispatched > routesBeforeErrand || Vector2.Distance(new(keeper.WorldPos.X, keeper.WorldPos.Z), new((float)distinctSpot.WorldPos.X, (float)distinctSpot.WorldPos.Z)) <= 1.5f,
            $"SetOut errand dispatches live TownPeopleNavigation walk (routes {routesBeforeErrand} -> {sim.RoutesDispatched}, #13114)");

        // Reasons.Explain via RustyWorlds.Developing.Inspector reports BOTH governing errand AND underlying 'their day'!
        string explainErrand = sim.ExplainPerson(keeper.Person.Id);
        Check.That(explainErrand.Contains("fetch-help", StringComparison.OrdinalIgnoreCase)
            && explainErrand.Contains(WanderingPeopleDays.ReasonErrand, StringComparison.OrdinalIgnoreCase)
            && explainErrand.Contains(WanderingPeopleDays.ReasonUsualDay, StringComparison.OrdinalIgnoreCase),
            $"Reasons.Explain reports governing SetOut errand and fallback usual day (#13114):\n{explainErrand}");

        string daysSummary = sim.DaysSummary();
        Check.That(daysSummary.Contains("Active errands (SetOut): 1", StringComparison.Ordinal)
            && daysSummary.Contains("fetch-help", StringComparison.Ordinal),
            $"DaysSummary reports active SetOut errand and Reasons counts (#13114):\n{daysSummary}");

        // Advance past the 20 s errand duration -> SetOut.SettleAt expires errand cleanly and returns resident to 'their day'!
        WorldTime afterErrand = new(Day: 2, DayFraction: midday.DayFraction + (25.0 / WorldClock.DaySeconds));
        sim.Update(site, _ => roster, afterErrand, EnvironmentChannels.Clear, arrival, collisionRevision: 1, deltaSeconds: 0.2, enforceRange: false);
        RustyWorlds.Days.Being? afterErrandBeing = sim.BeingOf(keeper.Person.Id);
        Check.That(afterErrandBeing is not null && afterErrandBeing.Reason == WanderingPeopleDays.ReasonUsualDay,
            $"expired SetOut errand settles back to 'their day' automatically (got {afterErrandBeing?.Reason}, #13114)");
        Check.Equal(0, sim.Days!.ReadErrands().Count, "no expired errands remain in SetOut.Read() (#13114)");

        // 4. Fright promotes 'afraid' above 'their day' and appears in Reasons.Explain; going down ends all active errands!
        sim.Struck(keeper, landed: true);
        WorldTime afterBlow = new(Day: 2, DayFraction: afterErrand.DayFraction + (1.0 / WorldClock.DaySeconds));
        sim.Update(site, _ => roster, afterBlow, EnvironmentChannels.Clear, arrival, collisionRevision: 1, deltaSeconds: 0.2, enforceRange: false);
        RustyWorlds.Days.Being? afraidBeing = sim.BeingOf(keeper.Person.Id);
        Check.That(afraidBeing is not null && afraidBeing.Reason == WanderingPeopleDays.ReasonAfraid,
            $"struck resident governed by 'afraid' in Reasons (got {afraidBeing?.Reason}, #13114)");
        string explainAfraid = sim.ExplainPerson(keeper.Person.Id);
        Check.That(explainAfraid.Contains(WanderingPeopleDays.ReasonAfraid, StringComparison.OrdinalIgnoreCase)
            && explainAfraid.Contains(WanderingPeopleDays.ReasonUsualDay, StringComparison.OrdinalIgnoreCase),
            $"Reasons.Explain reports both 'afraid' and underlying 'their day' (#13114):\n{explainAfraid}");

        // Start a fresh errand and then down the resident -> FateChanged clears SetOut errands and promotes 'what became of them'.
        Check.That(sim.BeginErrand(keeper.Person.Id, "deliver-note", "deliver-note", distinctSpot, indoors: false, durationSeconds: 30d),
            "BeginErrand succeeds before knockdown (#13114)");
        Check.Equal(1, sim.Days.ReadErrands().Count, "1 errand active before knockdown (#13114)");
        actors.Harm.Hurt(keeper.Who, RustyWorlds.Actors.Blow.Everything("test"));
        WorldTime afterDown = new(Day: 2, DayFraction: afterBlow.DayFraction + (1.0 / WorldClock.DaySeconds));
        sim.Update(site, _ => roster, afterDown, EnvironmentChannels.Clear, arrival, collisionRevision: 1, deltaSeconds: 0.2, enforceRange: false);
        Check.Equal(0, sim.Days.ReadErrands().Count, "going down clears all active SetOut errands for that resident (#13114)");
        RustyWorlds.Days.Being? downBeing = sim.BeingOf(keeper.Person.Id);
        Check.That(downBeing is not null && downBeing.Reason == WanderingPeopleDays.ReasonWhatBecame,
            $"downed resident governed by Reason.WhatBecame ('what became of them', got {downBeing?.Reason}, #13114)");
    });
});

Check.Section("live shop attendance gates counter presence and keeper interaction across morning-yard, walk, arrival, and sleep (#13114 R13114-1)", () =>
{
    Settlement port = Seated("Port Lee", SettlementKind.Port, -183_800, 133_400, capital: true, farmed: false);
    TownSite site = TownSite.For(port, towns, Flat)!;
    TownRoster roster = TownPopulation.Resolve(TestWorldSeed, site, towns, "valley:Port Lee", culture, people);
    PersonRecord provRecord = WorldNotables.ResolveServiceKeeper(roster, "provisioner")!;
    Check.That(provRecord.Work?.Service == "provisioner", $"Port Lee staffs provisioner ({provRecord.FullName}, #13114 R13114-1)");

    Vector3 origin = new((float)site.Frame.X, 0f, (float)site.Frame.Z);
    Vector3 arrival = new((float)site.Arrival.X, (float)PadHeight, (float)site.Arrival.Z);

    using EngineTestHost host = EngineTestHost.Create(new EngineTestHostOptions { Content = files });
    host.Call(engine =>
    {
        SpatialSession session = engine.Spatial.CreateSession(new SpatialSessionConfig(1.0, 16, VoxelSurfaceMode.GreedyCubes));
        UploadTownCollision(engine, session, site, towns, content, origin);

        WorldFrame frame = new();
        frame.Commit((long)origin.X, (long)origin.Y, (long)origin.Z);
        TownPresence presence = new(engine, towns, frame, Flat);
        presence.Follow([site], site.Frame.X + 1, site.Frame.Z);

        TownPeopleNavigation nav = new(engine, session, w => w - origin, l => l + origin, Flat);
        TownActors actors = new();
        TownPeopleSim sim = new(towns, people, nav, Flat, actors.Folk, maxRoutePlansPerUpdate: 1);

        bool IsServiceAttended(TownSite s, string service) =>
            WorldNotables.ResolveServiceKeeper(
                roster,
                service,
                p => actors.Folk.IsDown(p) || !sim.IsKeeperAttending(p.Id)) is not null;

        TownUiFacts latest = default;
        TownModule town = new(engine, towns, facts => latest = facts)
        {
            ConditionsNow = s => new(false, false, s.Port),
            KeeperName = (s, svc) => (WorldNotables.ResolveServiceKeeper(roster, svc, p => actors.Folk.IsDown(p) || !sim.IsKeeperAttending(p.Id))
                ?? WorldNotables.ResolveServiceKeeper(roster, svc))?.FullName,
            IsServiceAttended = IsServiceAttended,
        };
        town.Stand(presence, frame);

        PlacedService provPlace = presence.Services.First(s => s.Service == "provisioner");
        Vector3 provDoor = frame.ToLocal(provPlace.Entrance.X, provPlace.Entrance.Y, provPlace.Entrance.Z);
        Vector3 provMid = frame.ToLocal((provPlace.Min.X + provPlace.Max.X) / 2, provPlace.Entrance.Y, (provPlace.Min.Z + provPlace.Max.Z) / 2);
        Vector3 outward = Vector3.Normalize((provDoor - provMid) with { Y = 0 });
        Vector3 provFace = frame.ToLocal(provPlace.Keeper!.Value.X, provPlace.Keeper.Value.Y, provPlace.Keeper.Value.Z) + new Vector3(0f, 1.5f, 0f);
        Vector3 eye = provFace + (outward * 2f) + new Vector3(0f, 0.1f, 0f);
        Vector3 look = Vector3.Normalize(provFace - eye);

        // Compute the provisioner's exact morning-yard -> work start minute (450 + jitter).
        TownAnchorSet anchors = TownAnchors.Build(site, towns, 0);
        int jitter = PeopleSchedulePolicy.EvaluateComponents(
            TestWorldSeed, provRecord, anchors, people, new WorldTime(2, 7.0 / 24.0), EnvironmentChannels.Clear, PeopleShelterElapsed.Settled).UsualDay.JitterMinutes;
        int workStartMinute = 450 + jitter;
        int morningMinute = workStartMinute - 4;

        WorldTime t = new(Day: 2, DayFraction: morningMinute / 1440.0);
        sim.Update(site, _ => roster, t, EnvironmentChannels.Clear, arrival, collisionRevision: 1, deltaSeconds: 0.1, enforceRange: false);
        Townsperson provLive = actors.Townspeople().Single(p => p.Person.Id == provRecord.Id);

        Check.That(provLive.State == TownPersonState.Anchored && provLive.Activity != "work",
            $"provisioner starts in morning-yard before shift (state={provLive.State}, act={provLive.Activity}, #13114 R13114-1)");
        Check.That(!sim.IsKeeperAttending(provRecord.Id),
            "provisioner is NOT attending during morning-yard (#13114 R13114-1)");

        // Queue a distant errand on an earlier resident so maxRoutePlansPerUpdate=1 consumes tick 1's route budget
        // ahead of provLive, reliably exposing the normal awaiting-dispatch frame when Reasons already says 'work'.
        Townsperson? earlierResident = actors.Townspeople().FirstOrDefault(p => p.Person.Id != provRecord.Id && p.State == TownPersonState.Anchored);
        Check.That(earlierResident is not null, "found an earlier resident to share the transition minute");
        TownAnchor farSpot = sim.ActiveAnchors!.All
            .Where(a => a.Kind is TownAnchorKind.MarketSpot or TownAnchorKind.StreetStroll or TownAnchorKind.Quay)
            .OrderByDescending(a => Math.Pow(a.WorldPos.X - earlierResident!.WorldPos.X, 2) + Math.Pow(a.WorldPos.Z - earlierResident.WorldPos.Z, 2))
            .First();

        // Advance minute-by-minute in normal steps into workStartMinute.
        for (int m = morningMinute + 1; m < workStartMinute; m++)
        {
            t = new WorldTime(Day: 2, DayFraction: m / 1440.0);
            sim.Update(site, _ => roster, t, EnvironmentChannels.Clear, arrival, collisionRevision: 1, deltaSeconds: 0.05, enforceRange: false);
        }

        // Start errand on earlierResident right at the work-start transition so it dispatches ahead of provLive.
        sim.BeginErrand(earlierResident!.Person.Id, "morning-check", "morning-check", farSpot, indoors: false, durationSeconds: 60d);
        t = new WorldTime(Day: 2, DayFraction: workStartMinute / 1440.0);
        sim.Update(site, _ => roster, t, EnvironmentChannels.Clear, arrival, collisionRevision: 1, deltaSeconds: 0.05, enforceRange: false);

        // 1. BEFORE DISPATCH: Reasons already says 'work', yet keeper is still at morning-yard awaiting dispatch!
        Check.Equal("work", sim.BeingOf(provRecord.Id)?.Stay.Does,
            "Reasons already reports 'work' on transition minute (#13114 R13114-1)");
        Check.That(provLive.State == TownPersonState.Anchored && provLive.Activity != "work",
            $"provisioner is still awaiting dispatch at yard (state={provLive.State}, act={provLive.Activity}, anchor={provLive.TargetAnchor.Id}, #13114 R13114-1)");
        Check.That(!sim.IsKeeperAttending(provRecord.Id) && !IsServiceAttended(site, "provisioner"),
            "IsKeeperAttending is false while awaiting dispatch even though Reasons says work (#13114 R13114-1)");
        presence.LeaveCounters(svc => !IsServiceAttended(site, svc));
        Check.That(!presence.Solids.Any(s => s.Keeper == "provisioner"),
            "counter has no solid keeper box before dispatch (#13114 R13114-1)");
        town.Aim(eye, look);
        Check.That(town.Focused == "" && latest.Prompt == "" && !town.Talk() && !town.Select("provisioner"),
            "keeper interaction refused before dispatch (#13114 R13114-1)");

        // 2. DURING THE WALK TO WORK: drain queue in normal ticks until provisioner enters Walking!
        for (int step = 0; step < roster.People.Count + 10 && provLive.State != TownPersonState.Walking; step++)
        {
            t = WorldClock.Advance(t, 0.05);
            sim.Update(site, _ => roster, t, EnvironmentChannels.Clear, arrival, collisionRevision: 1, deltaSeconds: 0.05, enforceRange: false);
        }
        Check.That(provLive.State == TownPersonState.Walking && provLive.Activity == "work" && provLive.TargetAnchor.Kind == TownAnchorKind.Counter,
            $"provisioner dispatched and is Walking to Counter (state={provLive.State}, act={provLive.Activity}, target={provLive.TargetAnchor.Id}/{provLive.TargetAnchor.Kind}, #13114 R13114-1)");
        Check.That(!sim.IsKeeperAttending(provRecord.Id) && !IsServiceAttended(site, "provisioner"),
            "IsKeeperAttending is false while Walking to workpost (#13114 R13114-1)");
        presence.LeaveCounters(svc => !IsServiceAttended(site, svc));
        Check.That(!presence.Solids.Any(s => s.Keeper == "provisioner"),
            "counter still has no solid keeper box while Walking to workpost (#13114 R13114-1)");
        town.Aim(eye, look);
        Check.That(town.Focused == "" && latest.Prompt == "" && !town.Talk() && !town.Select("provisioner"),
            "keeper interaction refused while Walking to workpost (#13114 R13114-1)");

        // 3. AFTER ARRIVAL AT WORKPOST: step until anchored at Counter!
        int revBeforeArrival = sim.AttendanceRevision;
        for (int step = 0; step < 600 && provLive.State != TownPersonState.Anchored; step++)
        {
            t = WorldClock.Advance(t, 0.2);
            sim.Update(site, _ => roster, t, EnvironmentChannels.Clear, arrival, collisionRevision: 1, deltaSeconds: 0.2, enforceRange: false);
        }
        Check.That(provLive.State == TownPersonState.Anchored && provLive.Activity == "work" && provLive.TargetAnchor.Kind == TownAnchorKind.Counter,
            $"provisioner arrived at Counter (state={provLive.State}, act={provLive.Activity}, target={provLive.TargetAnchor.Id}, #13114 R13114-1)");
        Check.That(sim.AttendanceRevision > revBeforeArrival,
            $"AttendanceRevision bumped upon workpost arrival ({revBeforeArrival} -> {sim.AttendanceRevision}, #13114 R13114-1)");
        Check.That(sim.IsKeeperAttending(provRecord.Id) && IsServiceAttended(site, "provisioner"),
            "IsKeeperAttending is true after arrival at Counter (#13114 R13114-1)");
        presence.LeaveCounters(svc => !IsServiceAttended(site, svc));
        Check.That(presence.Solids.Any(s => s.Keeper == "provisioner"),
            "LeaveCounters restores counter solid after keeper arrives (#13114 R13114-1)");
        town.Aim(eye, look);
        Check.Equal("provisioner", town.Focused, "provisioner focuses after arrival (#13114 R13114-1)");
        Check.That(latest.Prompt.Contains(provRecord.FullName, StringComparison.Ordinal),
            $"prompt names live arriving keeper ({latest.Prompt}, #13114 R13114-1)");
        InteractionTarget provDayTarget = town.ReadInteraction().Candidates.ToArray().Single(c => c.Target.Id == provPlace.Id).Target;
        Check.That(town.Talk() && town.Open && town.Selected?.Service == "provisioner",
            "keeper conversation opens after arrival (#13114 R13114-1)");
        town.Back();

        // 4. WHILE ASLEEP AT NIGHT (02:00): off-stage indoors, counter unkept, conversation & stale target refused!
        int revBeforeNight = sim.AttendanceRevision;
        WorldTime night = new(Day: 3, DayFraction: 2.0 / 24.0);
        sim.Update(site, _ => roster, night, EnvironmentChannels.Clear, arrival, collisionRevision: 1, deltaSeconds: 0.1, enforceRange: false);
        Check.That(provLive.State == TownPersonState.IndoorsOffStage && sim.BeingOf(provRecord.Id)?.Stay.Does == "sleep",
            $"provisioner is asleep indoors at 02:00 (state={provLive.State}, does={sim.BeingOf(provRecord.Id)?.Stay.Does}, #13114 R13114-1)");
        Check.That(sim.AttendanceRevision > revBeforeNight,
            $"AttendanceRevision bumped when keeper went to sleep ({revBeforeNight} -> {sim.AttendanceRevision}, #13114 R13114-1)");
        Check.That(!sim.IsKeeperAttending(provRecord.Id) && !IsServiceAttended(site, "provisioner"),
            "sleeping provisioner is NOT attending (#13114 R13114-1)");
        presence.LeaveCounters(svc => !IsServiceAttended(site, svc));
        Check.That(!presence.Solids.Any(s => s.Keeper == "provisioner"),
            "LeaveCounters removes counter solid while keeper sleeps (#13114 R13114-1)");
        town.Aim(eye, look);
        Check.That(town.Focused == "" && latest.Prompt == ""
            && !town.ReadInteraction().Candidates.ToArray().Any(c => c.Target.Id == provPlace.Id)
            && !town.Talk() && !town.Select("provisioner")
            && !town.UseInteraction(provDayTarget).Performed,
            "sleeping keeper offers no named conversation and refuses ReadInteraction/UseInteraction/Select (#13114 R13114-1)");

        town.Dispose();
        presence.Dispose();
    });
});

Check.Section("Weather & seasonal clothing modulation: fitted adults/children/notables, hysteresis, portrait parity, debug overrides, and live poncho runtime (#11712)", () =>
{
    // 1. Continuous-channel resolution & hysteresis (never a weather enum; aligned with PeopleWeatherShelterClock & SimulationTimeControl presets).
    Check.Equal(ClothingWeatherTier.Fair, PeopleWeatherClothing.Resolve(EnvironmentChannels.Clear), "clear -> Fair");
    Check.Equal(ClothingWeatherTier.Rain, PeopleWeatherClothing.Resolve(SimulationTimeControl.LightRainChannels), "light-rain -> Rain");
    Check.Equal(ClothingWeatherTier.Rain, PeopleWeatherClothing.Resolve(SimulationTimeControl.HeavyRainChannels), "heavy-rain -> Rain");
    Check.Equal(ClothingWeatherTier.Rain, PeopleWeatherClothing.Resolve(SimulationTimeControl.StormChannels), "temperate storm (Cold=0.45) stays Rain");
    Check.Equal(ClothingWeatherTier.Cold, PeopleWeatherClothing.Resolve(SimulationTimeControl.ColdChannels), "cold override (Cold=0.85) -> Cold");
    Check.Equal(ClothingWeatherTier.Cold, PeopleWeatherClothing.Resolve(WeatherKinds.Snowstorm.Channels), "snowstorm (Cold=1.0, Precip=0.9) prioritizes Cold over Rain");

    // Rain hysteresis around [0.12, 0.20]: no flicker when precipitation oscillates inside the band.
    ClothingWeatherTier rTier = ClothingWeatherTier.Fair;
    rTier = PeopleWeatherClothing.Resolve(new EnvironmentChannels(Precipitation: 0.19, 0, 0, 0, 0, 0), rTier);
    Check.Equal(ClothingWeatherTier.Fair, rTier, "0.19 below engage stays Fair");
    rTier = PeopleWeatherClothing.Resolve(new EnvironmentChannels(Precipitation: 0.20, 0, 0, 0, 0, 0), rTier);
    Check.Equal(ClothingWeatherTier.Rain, rTier, "0.20 engages Rain");
    rTier = PeopleWeatherClothing.Resolve(new EnvironmentChannels(Precipitation: 0.15, 0, 0, 0, 0, 0), rTier);
    Check.Equal(ClothingWeatherTier.Rain, rTier, "0.15 inside band holds Rain");
    rTier = PeopleWeatherClothing.Resolve(new EnvironmentChannels(Precipitation: 0.12, 0, 0, 0, 0, 0), rTier);
    Check.Equal(ClothingWeatherTier.Rain, rTier, "0.12 at release boundary holds Rain");
    rTier = PeopleWeatherClothing.Resolve(new EnvironmentChannels(Precipitation: 0.11, 0, 0, 0, 0, 0), rTier);
    Check.Equal(ClothingWeatherTier.Fair, rTier, "0.11 releases Rain back to Fair");
    rTier = PeopleWeatherClothing.Resolve(new EnvironmentChannels(Precipitation: 0.18, 0, 0, 0, 0, 0), rTier);
    Check.Equal(ClothingWeatherTier.Fair, rTier, "0.18 after release stays Fair without flicker");

    // Cold hysteresis around [0.46, 0.55] and direct Cold -> Storm transition.
    ClothingWeatherTier cTier = ClothingWeatherTier.Fair;
    cTier = PeopleWeatherClothing.Resolve(new EnvironmentChannels(0, 0, 0, Cold: 0.54, 0, 0), cTier);
    Check.Equal(ClothingWeatherTier.Fair, cTier, "Cold 0.54 below engage stays Fair");
    cTier = PeopleWeatherClothing.Resolve(new EnvironmentChannels(0, 0, 0, Cold: 0.55, 0, 0), cTier);
    Check.Equal(ClothingWeatherTier.Cold, cTier, "Cold 0.55 engages Cold");
    cTier = PeopleWeatherClothing.Resolve(new EnvironmentChannels(0, 0, 0, Cold: 0.46, 0, 0), cTier);
    Check.Equal(ClothingWeatherTier.Cold, cTier, "Cold 0.46 inside band holds Cold");
    cTier = PeopleWeatherClothing.Resolve(SimulationTimeControl.StormChannels, cTier);
    Check.Equal(ClothingWeatherTier.Rain, cTier, "Cold -> Storm (Cold=0.45, Precip=0.90) shifts cleanly to Rain");
    cTier = PeopleWeatherClothing.Resolve(new EnvironmentChannels(0, 0, 0, Cold: 0.50, 0, 0), ClothingWeatherTier.Fair);
    Check.Equal(ClothingWeatherTier.Fair, cTier, "Cold 0.50 after release stays Fair without flicker");

    // Seasonal freezing air feeds Cold smoothly without touching warm days or null diagnostic bypasses.
    Check.Equal(0d, PeopleWeatherClothing.SeasonalColdFromAir(Seasons.Freezing + 0.08), "warm seasonal air adds zero cold");
    Check.That(PeopleWeatherClothing.SeasonalColdFromAir(Seasons.Freezing) >= PeopleWeatherClothing.ColdEngageThreshold,
        "freezing air (Seasons.Freezing) crosses ColdEngageThreshold");
    Check.Equal(EnvironmentChannels.Clear, PeopleWeatherClothing.WithSeasonalCold(EnvironmentChannels.Clear, null),
        "null air preserves diagnostic channel override verbatim");
    Check.Equal(ClothingWeatherTier.Cold,
        PeopleWeatherClothing.Resolve(PeopleWeatherClothing.WithSeasonalCold(EnvironmentChannels.Clear, Seasons.Freezing)),
        "clear freezing winter air triggers winter clothing");

    // 2. Full combinatorial fitted asset & identity integrity across ALL adult faces/hairs/beards/profiles, ALL 22 children, and ALL 6 notables.
    FittedFrame[] frames = FittedFrame.Read(content.ReadText(FittedWardrobe.Catalog), content.ReadText(FittedWardrobe.Bodies));
    Lazy<FittedFrame[]> wardrobeFrames = new(() => frames);

    void VerifyStagedLook(FittedLook look, string label)
    {
        Check.That(files.ContainsKey(FittedWardrobe.Root + look.Face.Town), $"{label}: missing town head {look.Face.Town}");
        Check.That(files.ContainsKey(FittedWardrobe.Root + look.Face.Portrait), $"{label}: missing portrait head {look.Face.Portrait}");
        Check.That(files.ContainsKey(FittedWardrobe.Root + look.Cut.Mesh), $"{label}: missing cut mesh {look.Cut.Mesh}");
        if (look.Cut.Fabric is string fab)
            Check.That(files.ContainsKey(FittedWardrobe.Root + fab), $"{label}: missing fabric {fab}");
        Check.That(files.ContainsKey(FittedWardrobe.Root + look.HairMesh), $"{label}: missing hair {look.HairMesh}");
        if (look.BeardMesh is string beard)
            Check.That(files.ContainsKey(FittedWardrobe.Root + beard), $"{label}: missing beard {beard}");
        if (look.FacePaint(true) is string fpPortrait)
            Check.That(files.ContainsKey(FittedWardrobe.Root + fpPortrait), $"{label}: missing portrait face paint {fpPortrait}");
        if (look.FacePaint(false) is string fpTown)
            Check.That(files.ContainsKey(FittedWardrobe.Root + fpTown), $"{label}: missing town face paint {fpTown}");
        if (look.EyePaint is string eye)
            Check.That(files.ContainsKey(FittedWardrobe.Root + eye), $"{label}: missing eye paint {eye}");
        string[] gear = [.. look.Accessories()];
        Check.That((ulong)gear.Length + 4 <= FittedFigure.Slots, $"{label}: accessories fit inside FittedFigure.Slots");
        foreach (string piece in gear)
            Check.That(files.ContainsKey(FittedWardrobe.Root + piece), $"{label}: missing gear {piece}");
    }

    Settlement portLee = Seated("Port Lee", SettlementKind.Port, -183_801, 133_434, capital: true);
    TownSite portSite = TownSite.For(portLee, towns, Flat)!;
    TownRoster portRoster = TownPopulation.Resolve(TestWorldSeed, portSite, towns, "valley:Port Lee", culture, people);
    PersonRecord sampleAdult = portRoster.People.First(p => p.AgeBand != PersonAgeBand.Child);

    int adultCombinations = 0;
    foreach (FittedFrame frame in frames)
    {
        string[] profilesForGender = [.. people.Looks.Profiles.Values.Where(p => p.Genders.Contains(frame.Gender)).Select(p => p.Id)];
        FittedCut baseCut = frame.Outfits[0];
        foreach (FittedFace face in frame.Faces)
        foreach (string hair in face.Hair)
        foreach (string beard in face.Beards)
        {
            FittedLook baseLook = frame.Resolve(TestWorldSeed, $"{face.Id}+{hair}+{beard}", baseCut.Id, baseCut.Dyes[0].Id)! with
            {
                EyeColour = sampleAdult.Look.EyeColour,
            };
            foreach (string profileId in profilesForGender)
            {
                for (ulong s = 0; s < 4; s++)
                {
                    PersonRecord person = sampleAdult with
                    {
                        Origin = PersonOriginKind.TownSlot,
                        Gender = frame.Gender,
                        RecipeSeed = TestWorldSeed ^ ((ulong)adultCombinations * 0x9E3779B97F4A7C15UL) ^ s,
                        Look = sampleAdult.Look with { ProfileId = profileId },
                    };
                    foreach (ClothingWeatherTier tier in new[] { ClothingWeatherTier.Rain, ClothingWeatherTier.Cold })
                    {
                        FittedLook mod = PeopleWeatherClothing.ModulateFitted(frames, person, baseLook, tier);
                        Check.That(mod.Face == baseLook.Face && mod.Body == baseLook.Body && mod.Hair == baseLook.Hair
                            && mod.Beard == baseLook.Beard && mod.EyeColour == baseLook.EyeColour
                            && mod.ExposedScalp == baseLook.ExposedScalp,
                            $"identity preserved for {frame.Id}/{face.Id}+{hair}+{beard} {profileId} {tier}");
                        Check.That(mod.Cut != baseLook.Cut,
                            $"everyday base cut {baseLook.Cut.Id} shifts to weather cut for {profileId} {tier} (got {mod.Cut.Id})");
                        VerifyStagedLook(mod, $"{frame.Id}/{face.Id}+{hair}+{beard}/{profileId}/{tier}");
                        adultCombinations++;
                    }
                }
            }
        }
    }
    Check.That(adultCombinations > 1000, $"expected extensive adult weather combinations verified (got {adultCombinations})");

    // Verify all 22 children across all 3 bands and every hairstyle.
    int childChecks = 0;
    PersonRecord sampleChild = portRoster.People.First(p => p.AgeBand == PersonAgeBand.Child);
    foreach (FittedFrame frame in frames)
    foreach (ChildFit childFit in frame.Children)
    foreach (string hair in childFit.Face.Hair)
    {
        ChildBand band = ChildBand.All.Single(b => b.Id == childFit.Face.Age);
        PersonRecord childRec = sampleChild with
        {
            Gender = frame.Gender,
            Look = sampleChild.Look with { Childhood = band },
        };
        FittedLook everyday = new(childFit.Face.Id, childFit.Face, childFit.Cuts[0], childFit.Cuts[0].Dyes[0],
            null, hair, "none", HatFit.Standard, new(band.Id, band.HeightCm, 1f), childRec.Look.EyeColour);
        FittedLook rain = PeopleWeatherClothing.ModulateFitted(frames, childRec, everyday, ClothingWeatherTier.Rain);
        Check.Equal(everyday, rain, $"child {childFit.Face.Id} keeps everyday fit in warm rain");
        FittedLook winter = PeopleWeatherClothing.ModulateFitted(frames, childRec, everyday, ClothingWeatherTier.Cold);
        Check.That(winter.Face == everyday.Face && winter.Body == everyday.Body && winter.Hair == everyday.Hair
            && winter.EyeColour == everyday.EyeColour && winter.Headwear == HatFit.Blocked
            && winter.Cut.Mesh == $"{childFit.Face.Id}-winter.glb"
            && winter.Kit?.Hat is not null && winter.Kit?.Neck is not null,
            $"child {childFit.Face.Id} ({hair}) bundles up cleanly in Cold");
        VerifyStagedLook(winter, $"child/{childFit.Face.Id}+{hair}/Cold");
        childChecks++;
    }
    Check.Equal(44, childChecks, "all 22 staged children x 2 hairstyles verified for winter modulation");

    // Verify all 6 world notables in Fair, Rain, and Cold.
    IReadOnlyList<ResolvedNotable> resolvedNotables = WorldNotables.ResolveAll(TestWorldSeed, RecordedWorld().Item1, people);
    Check.Equal(6, resolvedNotables.Count, "all 6 world notables resolved");
    foreach (ResolvedNotable entry in resolvedNotables)
    {
        WorldNotable n = entry.Notable;
        PersonRecord person = sampleAdult with
        {
            Id = n.Id,
            Origin = PersonOriginKind.Notable,
            Gender = n.Gender,
            AgeBand = n.AgeBand,
            RecipeSeed = n.RecipeSeed,
            Look = n.Look,
        };
        FittedLook fairLook = FittedFrame.ForResident(frames, person)!;
        VerifyStagedLook(fairLook, $"notable/{n.NotableId}/Fair");
        foreach (ClothingWeatherTier tier in new[] { ClothingWeatherTier.Rain, ClothingWeatherTier.Cold })
        {
            FittedLook mod = PeopleWeatherClothing.ModulateFitted(frames, person, fairLook, tier);
            Check.That(mod.Face == fairLook.Face && mod.Body == fairLook.Body && mod.Hair == fairLook.Hair
                && mod.Beard == fairLook.Beard && mod.EyeColour == fairLook.EyeColour,
                $"notable {n.NotableId} keeps signature identity in {tier}");
            Check.That(mod.Cut.Id != fairLook.Cut.Id,
                $"notable {n.NotableId} shifts coat in {tier} ({fairLook.Cut.Id} -> {mod.Cut.Id})");
            Check.Equal(fairLook.Kit?.Glasses, mod.Kit?.Glasses,
                $"notable {n.NotableId} preserves signature glasses in {tier}");
            VerifyStagedLook(mod, $"notable/{n.NotableId}/{tier}");
        }
    }

    // 3. Parahuman/1 recipe weather modulation across all 12 archetypes (Rain & Cold: 0 collisions, valid textures/wardrobe, identity preserved).
    ParahumanArchetypeCatalog archetypes = people.Archetypes!;
    int rainPonchos = 0;
    int coldWinterCloaks = 0;
    foreach (ParahumanArchetype arch in archetypes.All.Values.OrderBy(a => a.Id, StringComparer.Ordinal))
    {
        for (ulong s = 1; s <= 40; s++)
        {
            PersonLookSpec synth = new(
                ProfileId: $"wx-{arch.Id}", ArchetypeId: arch.Id, SkinMode: "amiga-pixel", IrisPx: 9,
                HeightMetres: arch.Gender == PersonGender.Male ? 1.78 : 1.64,
                AgeParam: 0.42, MuscleParam: 0.45, FatParam: 0.25,
                SkinTone: "#ddb496", HairColour: "#3b2a1e", EyeColour: "#4d6a7a",
                PaletteId: "slate-blue", AccentColour: "#4c6278",
                GarmentSlots: new Dictionary<string, string>(), WardrobeTags: []);
            ulong seed = (s * 2654435761UL) ^ (ulong)arch.Id.GetHashCode(StringComparison.Ordinal);

            using System.Text.Json.JsonDocument fairDoc = System.Text.Json.JsonDocument.Parse(
                PersonRecipeBuilder.BuildUtf8(synth, arch.Gender, seed, archetypes, includeGarments: true, weather: EnvironmentChannels.Clear));
            string fairFace = fairDoc.RootElement.GetProperty("faceLayers").GetProperty("eyes").GetString()!;
            string? fairHair = fairDoc.RootElement.GetProperty("wardrobe").TryGetProperty("hair", out var fh) ? fh.GetString() : null;
            string? fairBeard = fairDoc.RootElement.GetProperty("wardrobe").TryGetProperty("beard", out var fb) ? fb.GetString() : null;

            foreach ((EnvironmentChannels ch, string tag) in new[]
            {
                (SimulationTimeControl.HeavyRainChannels, "rain"),
                (SimulationTimeControl.ColdChannels, "cold"),
            })
            {
                byte[] bytes = PersonRecipeBuilder.BuildUtf8(synth, arch.Gender, seed, archetypes, includeGarments: true, weather: ch);
                using System.Text.Json.JsonDocument doc = System.Text.Json.JsonDocument.Parse(bytes);
                System.Text.Json.JsonElement root = doc.RootElement;
                System.Text.Json.JsonElement prm = root.GetProperty("params");
                string top = prm.GetProperty("outfit.top").GetString()!;
                string bottom = prm.GetProperty("outfit.bottom").GetString()!;
                string cloak = prm.GetProperty("outfit.cloak").GetString()!;
                string belt = prm.GetProperty("outfit.belt").GetString()!;
                System.Text.Json.JsonElement wd = root.GetProperty("wardrobe");
                bool hasRigidBelt = wd.TryGetProperty("belt", out _);

                Check.Equal(fairFace, root.GetProperty("faceLayers").GetProperty("eyes").GetString()!, $"{arch.Id} {tag} keeps face");
                Check.Equal(fairHair, wd.TryGetProperty("hair", out var h) ? h.GetString() : null, $"{arch.Id} {tag} keeps hair");
                Check.Equal(fairBeard, wd.TryGetProperty("beard", out var b) ? b.GetString() : null, $"{arch.Id} {tag} keeps beard");
                Check.That(cloak != "none", $"{arch.Id} {tag} seed {s} wears outer rain/winter cloak");
                Check.That(!(top == "robe" && (bottom == "long-skirt" || cloak is "coat" or "waistcoat")), $"{arch.Id} {tag} robe collision");
                Check.That(!(cloak == "apron" && (belt != "none" || hasRigidBelt)), $"{arch.Id} {tag} apron belt collision");
                Check.That(!(top == "robe" && arch.Gender == PersonGender.Female && hasRigidBelt), $"{arch.Id} {tag} female robe belt");

                if (root.TryGetProperty("garmentTextures", out System.Text.Json.JsonElement gt))
                {
                    bool hasTints = root.TryGetProperty("garmentTints", out System.Text.Json.JsonElement tints);
                    foreach (System.Text.Json.JsonProperty slot in gt.EnumerateObject())
                    {
                        string texId = slot.Value.GetString()!;
                        Check.That(archetypes.KnownGarments.Contains(texId), $"unknown weather garment texture '{texId}'");
                        if (archetypes.IsGarmentTintable(texId))
                            Check.That(hasTints && tints.TryGetProperty(slot.Name, out _), $"missing garmentTints.{slot.Name} for '{texId}'");
                    }
                }
                foreach (System.Text.Json.JsonProperty wSlot in wd.EnumerateObject())
                    Check.That(archetypes.KnownWardrobe.Contains(wSlot.Value.GetString()!), $"unknown weather wardrobe piece '{wSlot.Value.GetString()}'");

                if (tag == "rain" && cloak == "poncho") rainPonchos++;
                if (tag == "cold" && cloak is "coat" or "long" or "poncho" or "waistcoat" or "short") coldWinterCloaks++;
            }
        }
    }
    Check.That(rainPonchos > 50, $"expected generous live poncho/shawl rainwear in Rain (got {rainPonchos})");
    Check.That(coldWinterCloaks == 480, $"expected every resident in Cold to wear winter outerwear (got {coldWinterCloaks}/480)");

    // 4. Live EngineTestHost verification:
    //    (a) live ICharactersService.CreateBody for all 9 wy-poncho-* textures (Low + Medium LOD),
    //    (b) live FittedResidents town & trail weather modulation, hysteresis, portrait parity, and debug-override preservation,
    //    (c) live PeoplePresence fallback parahuman/1 weather modulation & portrait parity.
    Vector3 origin = new((float)portSite.Frame.X, 0f, (float)portSite.Frame.Z);
    Vector3 arrival = new((float)portSite.Arrival.X, (float)PadHeight, (float)portSite.Arrival.Z);

    using EngineTestHost host = EngineTestHost.Create(new EngineTestHostOptions { Content = files });
    host.Call(engine =>
    {
        // (a) Verify pinned Engine runtime supports outfit.cloak = "poncho" across all 9 overlay poncho/shawl/serape textures!
        using ContentReference clipsRef = engine.Content.OpenReference(new(people.Animations.ClipPackPath));
        using RenderResource clipPack = engine.Animation.OpenAnimationClipPackFromContent(new(clipsRef));
        CharacterBundleHandle bundle = engine.Characters.OpenBundle(new CharacterBundleRequest(PeoplePresence.BaseBundlePath));
        try
        {
            engine.Characters.ExtendBundle(new CharacterBundleOverlayRequest(bundle, PeoplePresence.OverlayBundlePath));
            (string Texture, string Gender, bool Tintable)[] allPonchos =
            [
                ("wy-poncho-indigo-blanket", "male", false),
                ("wy-poncho-moss-wool-wrap", "female", false),
                ("wy-poncho-oilskin-cape", "male", false),
                ("wy-poncho-oilskin-tintable", "male", true),
                ("wy-poncho-paisley-shawl", "female", false),
                ("wy-poncho-plaid-shawl", "female", false),
                ("wy-poncho-serape", "male", false),
                ("wy-poncho-serape-tintable", "male", true),
                ("wy-poncho-shawl-tintable", "female", true),
            ];
            for (int i = 0; i < allPonchos.Length; i++)
            {
                (string tex, string gender, bool tintable) = allPonchos[i];
                CharacterLod lod = i < 2 ? CharacterLod.Medium : CharacterLod.Low;
                string tintsJson = tintable ? ",\"garmentTints\":{\"cloak\":\"#4c6278\"}" : "";
                string top = gender == "female" ? "robe" : "shirt";
                string bottom = gender == "female" ? "none" : "trousers";
                string belt = gender == "female" ? "none" : "cinched";
                string recipeJson =
                    $"{{\"schema\":\"parahuman/1\",\"preset\":\"mpfb-wayfarer\",\"gender\":\"{gender}\",\"quality\":\"low\",\"clothQuality\":\"medium\",\"surfaceMode\":\"styled\",\"pose\":\"portrait\",\"mittenHands\":false,\"seed\":{100 + i}," +
                    "\"wardrobe\":{}," +
                    $"\"params\":{{\"body.archetype\":\"neutral\",\"body.gender\":{(gender == "male" ? 1 : 0)},\"body.age\":0.42,\"body.muscle\":0.45,\"body.weight\":0.45,\"body.height\":1.72,\"body.proportions\":0.48,\"body.chestShape\":0.2,\"frame.headSize\":1.06," +
                    $"\"outfit.top\":\"{top}\",\"outfit.neckline\":\"crew\",\"outfit.neckDepth\":0,\"outfit.neckWidth\":0,\"outfit.hemLength\":-0.06,\"outfit.sleeveLength\":1.04,\"outfit.bottom\":\"{bottom}\",\"outfit.armor\":\"none\",\"outfit.belt\":\"{belt}\",\"outfit.cloak\":\"poncho\",\"outfit.shoes\":\"boots\"," +
                    "\"outfit.topColor\":\"#d6ccb8\",\"outfit.bottomColor\":\"#3b3e46\",\"outfit.cloakColor\":\"#4c6278\",\"outfit.shoeColor\":\"#32241b\",\"outfit.accentColor\":\"#4c6278\",\"outfit.fit\":0.6,\"outfit.fullness\":0.52," +
                    "\"style.skinTone\":\"#ddb496\",\"style.eyeColor\":\"#4d6a7a\",\"style.hairStyle\":\"crop\",\"style.hairColor\":\"#3b2a1e\",\"style.facialHair\":\"none\"}," +
                    $"\"garmentTextures\":{{\"cloak\":\"{tex}\"}}{tintsJson}," +
                    "\"faceLayers\":{\"skinMode\":\"amiga-pixel\",\"irises\":\"amiga-crisp\",\"nearest\":true,\"irisPx\":9,\"browColor\":\"#3b2a1e\",\"eyeColor\":\"#4d6a7a\"}}";
                CharacterBody ponchoBody = engine.Characters.CreateBody(new CharacterBodyRequest(
                    bundle, Encoding.UTF8.GetBytes(recipeJson), lod, clipPack, 256U, Nearest: true, Deferred: false, SoftSlots: "", SolvedSlots: ""));
                Check.That(ponchoBody.Ready && ponchoBody.Height > 1.0f,
                    $"live CreateBody supports outfit.cloak='poncho' with {tex} at {lod} (#11712)");
                ponchoBody.Mesh.Dispose();
            }
        }
        finally
        {
            engine.Characters.CloseBundle(bundle);
        }

        // (b) Live FittedResidents + PeoplePortraitView + Trail Travellers + Debug Override preservation.
        SpatialSession session = engine.Spatial.CreateSession(new SpatialSessionConfig(1.0, 16, VoxelSurfaceMode.GreedyCubes));
        UploadTownCollision(engine, session, portSite, towns, content, origin);
        TownPeopleNavigation nav = new(engine, session, w => w - origin, l => l + origin, Flat);
        TownPeopleSim sim = new(towns, people, nav, Flat, new TownActors().Folk);
        sim.Update(portSite, _ => portRoster, new WorldTime(1, 10.0 / 24.0), EnvironmentChannels.Clear, arrival, 1, 0.1, enforceRange: false);

        using PeoplePresence presence = new(engine, w => w - origin, people.Archetypes, people.Animations, deferredBodies: false);
        using PeoplePortraitView portrait = new(engine);
        Camera mainCamera = engine.CameraView.CreateCamera(new CameraDescriptor(
            default, CameraBasisMode.Derived, default,
            new CameraProjection(CameraProjectionKind.Perspective, 60f, 0d, 0.1f, 200f), CameraViewports.Full));
        try
        {
            PersonRecord adultMan = portRoster.People.First(p => p.Origin == PersonOriginKind.TownSlot && p.AgeBand != PersonAgeBand.Child && p.Gender == PersonGender.Male);
            PersonRecord adultWoman = portRoster.People.First(p => p.Origin == PersonOriginKind.TownSlot && p.AgeBand != PersonAgeBand.Child && p.Gender == PersonGender.Female);
            PersonRecord[] localChildren = [.. portRoster.People.Where(p => p.AgeBand == PersonAgeBand.Child)];
            Check.That(localChildren.Length >= 2, "Port Lee has multiple children for weather modulation test");

            // Fair weather cast
            presence.Fittings.Cast(portRoster, wardrobeFrames, weather: EnvironmentChannels.Clear);
            FittedLook fairMan = presence.FittedFor(adultMan.Id)!;
            FittedLook fairWoman = presence.FittedFor(adultWoman.Id)!;
            FittedLook fairChild0 = presence.FittedFor(localChildren[0].Id)!;
            Check.Equal(ClothingWeatherTier.Fair, presence.Fittings.WeatherTierFor(adultMan.Id), "clear starts in Fair tier");

            // Light rain -> adults shift to rainwear, children stay everyday, portrait tracks live rain outfit!
            presence.Fittings.Cast(portRoster, wardrobeFrames, weather: SimulationTimeControl.LightRainChannels);
            FittedLook rainMan = presence.FittedFor(adultMan.Id)!;
            FittedLook rainWoman = presence.FittedFor(adultWoman.Id)!;
            Check.Equal(ClothingWeatherTier.Rain, presence.Fittings.WeatherTierFor(adultMan.Id), "light-rain engages Rain tier");
            Check.That(rainMan.Face == fairMan.Face && rainMan.Body == fairMan.Body && rainMan.Hair == fairMan.Hair && rainMan.Beard == fairMan.Beard,
                "male resident preserves identity in Rain");
            Check.That(rainWoman.Face == fairWoman.Face && rainWoman.Body == fairWoman.Body && rainWoman.Hair == fairWoman.Hair,
                "female resident preserves identity in Rain");
            Check.Equal(fairChild0, presence.FittedFor(localChildren[0].Id)!, "child stays in everyday clothes in warm light rain");

            portrait.Show(presence, adultMan, isTalking: true, mainCamera);
            Check.Equal($"fitted:{rainMan.Key}:talk", portrait.Readout, "3D portrait follows live rain outfit");
            engine.Graphics.PublishSnapshot(portrait.Facts());
            portrait.AfterAppearanceSnapshot(presence, 0.1);

            // Hysteresis hold: precipitation dips to 0.15 -> stays in Rain (zero flicker)!
            presence.Fittings.Cast(portRoster, wardrobeFrames, weather: new EnvironmentChannels(Precipitation: 0.15, 0, 0, 0, 0, 0));
            Check.Equal(ClothingWeatherTier.Rain, presence.Fittings.WeatherTierFor(adultMan.Id), "0.15 precip holds Rain via hysteresis");
            Check.Equal(rainMan, presence.FittedFor(adultMan.Id)!, "no outfit flicker inside hysteresis band");

            // Cold -> adults shift to winter coats/caps/scarves, ALL children bundle up, portrait follows both!
            presence.Fittings.Cast(portRoster, wardrobeFrames, weather: SimulationTimeControl.ColdChannels);
            FittedLook coldMan = presence.FittedFor(adultMan.Id)!;
            FittedLook coldChild0 = presence.FittedFor(localChildren[0].Id)!;
            Check.Equal(ClothingWeatherTier.Cold, presence.Fittings.WeatherTierFor(adultMan.Id), "Cold override engages Cold tier");
            Check.That(coldMan.Face == fairMan.Face && coldMan.Body == fairMan.Body && coldMan.Cut != rainMan.Cut,
                "male resident shifts from rainwear into winter gear in Cold");
            Check.That(localChildren.All(c => presence.FittedFor(c.Id)!.Headwear == HatFit.Blocked && presence.FittedFor(c.Id)!.Cut.Mesh.EndsWith("-winter.glb", StringComparison.Ordinal)),
                "all 3 child age bands bundle up automatically in Cold");

            portrait.Show(presence, adultMan, isTalking: true, mainCamera);
            Check.Equal($"fitted:{coldMan.Key}:talk", portrait.Readout, "adult portrait updates immediately from Rain to Cold");
            engine.Graphics.PublishSnapshot(portrait.Facts());
            portrait.AfterAppearanceSnapshot(presence, 0.1);

            portrait.Show(presence, localChildren[0], isTalking: true, mainCamera);
            Check.Equal($"fitted:{coldChild0.Key}:talk", portrait.Readout, "child portrait updates immediately to bundled winter look");
            engine.Graphics.PublishSnapshot(portrait.Facts());
            portrait.AfterAppearanceSnapshot(presence, 0.1);

            // Clear -> returns cleanly to exact original everyday looks
            presence.Fittings.Cast(portRoster, wardrobeFrames, weather: EnvironmentChannels.Clear);
            Check.Equal(fairMan, presence.FittedFor(adultMan.Id)!, "Clear restores exact male everyday look");
            Check.Equal(fairWoman, presence.FittedFor(adultWoman.Id)!, "Clear restores exact female everyday look");
            Check.Equal(fairChild0, presence.FittedFor(localChildren[0].Id)!, "Clear restores exact child everyday look");

            // Debug overrides survive live weather transitions:
            // (1) Explicit manual recipe on adultMan, (2) craft.people.fit winter preview on child0
            FittedLook manualLook = frames.Single(f => f.Id == "m_med_nrw").Resolve(adultMan.RecipeSeed, "victor", "forge", "work")!;
            presence.Fittings.SetManual(adultMan.Id, manualLook);
            Check.Equal(1, presence.Fittings.PreviewWinter(frames, localChildren[0].Id), "manual winter preview on child0");
            FittedLook previewChild0 = presence.FittedFor(localChildren[0].Id)!;

            foreach (EnvironmentChannels wx in new[] { SimulationTimeControl.HeavyRainChannels, SimulationTimeControl.ColdChannels, EnvironmentChannels.Clear })
            {
                presence.Fittings.Cast(portRoster, wardrobeFrames, weather: wx);
                Check.Equal(manualLook, presence.FittedFor(adultMan.Id)!, $"manual adult override survives {wx}");
                Check.Equal(previewChild0, presence.FittedFor(localChildren[0].Id)!, $"manual child winter preview survives {wx}");
            }
            Check.Equal(fairWoman, presence.FittedFor(adultWoman.Id)!, "non-overridden residents still follow Clear");

            // craft.people.fit off (Disable) survives weather changes
            presence.Fittings.Disable();
            presence.Fittings.Cast(portRoster, wardrobeFrames, weather: SimulationTimeControl.ColdChannels);
            Check.Equal(0, presence.Fittings.Assigned.Count, "Disable() survives live Cold weather updates");

            // craft.people.fit seed town (reset: true) re-enables automatic weather modulation immediately
            presence.Fittings.Cast(portRoster, wardrobeFrames, reset: true, weather: SimulationTimeControl.ColdChannels);
            Check.Equal(coldMan, presence.FittedFor(adultMan.Id)!, "reset: true restores weather-modulated casting");

            // Trail traveller live-position weather modulation & town-gate handover
            ResolvedNotable luc = resolvedNotables.First(n => n.Spec.Id == "explorer-luc-bouchard");
            PersonRecord lucOnRoad = WorldNotables.OnTrail(luc.Notable, luc.CircuitLegs[0], people);
            ActiveTownPersonSnapshot lucSnapA = sim.VisiblePeople()[0] with { Person = lucOnRoad, WorldPos = new Vector3(0f, 0f, 0f), State = TownPersonState.Walking };
            ActiveTownPersonSnapshot lucSnapB = lucSnapA with { WorldPos = new Vector3(200f, 0f, 0f) };
            ActiveTownPersonSnapshot lucSnapC = lucSnapA with { WorldPos = new Vector3(400f, 0f, 0f) };
            EnvironmentChannels TrailWx(Vector3 pos) => pos.X >= 350f
                ? SimulationTimeControl.ColdChannels
                : pos.X >= 150f ? SimulationTimeControl.HeavyRainChannels : EnvironmentChannels.Clear;

            presence.Fittings.Cast(null, wardrobeFrames, travellers: [lucSnapA], travellerWeather: TrailWx);
            FittedLook lucFair = presence.FittedFor(luc.Notable.Id)!;
            Check.Equal("surveyor", lucFair.Cut.Id, "Luc Bouchard wears surveyor in fair weather on trail");

            presence.Fittings.Cast(null, wardrobeFrames, travellers: [lucSnapB], travellerWeather: TrailWx);
            FittedLook lucRain = presence.FittedFor(luc.Notable.Id)!;
            Check.Equal("duster", lucRain.Cut.Id, "Luc Bouchard shifts to duster when walking into rain zone on trail");
            Check.Equal(lucFair.Face, lucRain.Face, "Luc keeps private head on trail");

            presence.Fittings.Cast(null, wardrobeFrames, travellers: [lucSnapC], travellerWeather: TrailWx);
            FittedLook lucCold = presence.FittedFor(luc.Notable.Id)!;
            Check.Equal("capote", lucCold.Cut.Id, "Luc Bouchard shifts to capote when walking into cold zone on trail");

            // R11712-1: approaching town activates portRoster while Luc is STILL on the trail in the Cold hysteresis band (0.50 > 0.46) -> must keep capote!
            EnvironmentChannels holdCold = new(0, 0, 0, Cold: 0.50, 0, 0);
            presence.Fittings.Cast(null, wardrobeFrames, travellers: [lucSnapC], travellerWeather: _ => holdCold);
            Check.Equal(lucCold, presence.FittedFor(luc.Notable.Id)!,
                "Luc Bouchard holds Cold capote on trail at 0.50 before town activation");
            presence.Fittings.Cast(portRoster, wardrobeFrames, travellers: [lucSnapC], weather: holdCold, travellerWeather: _ => holdCold);
            Check.Equal(ClothingWeatherTier.Cold, presence.Fittings.WeatherTierFor(luc.Notable.Id),
                "R11712-1: activating town roster while Luc stays in travellers preserves Cold hysteresis tier at 0.50");
            Check.Equal(lucCold, presence.FittedFor(luc.Notable.Id)!,
                "R11712-1: Luc keeps capote when town roster activates while still on trail at Cold 0.50");

            // Town-gate handover into a cold town keeps cold look seamlessly (and carries hysteresis into 0.50 cold band!)
            TownRoster withLuc = portRoster with { People = [.. portRoster.People, lucOnRoad] };
            presence.Fittings.Cast(withLuc, wardrobeFrames, weather: holdCold);
            Check.Equal(lucCold, presence.FittedFor(luc.Notable.Id)!,
                "trail-to-town handover preserves Cold hysteresis tier across the town gate");

            // R11712-1: Rain hysteresis (0.16 > 0.12) likewise stays engaged for a visible trail traveller across town roster changes!
            EnvironmentChannels holdRain = new(Precipitation: 0.16, 0, 0, 0, 0, 0);
            presence.Fittings.Cast(null, wardrobeFrames, reset: true, travellers: [lucSnapB], travellerWeather: TrailWx);
            Check.Equal(ClothingWeatherTier.Rain, presence.Fittings.WeatherTierFor(luc.Notable.Id),
                "R11712-1: Luc engages Rain tier on trail");
            presence.Fittings.Cast(null, wardrobeFrames, travellers: [lucSnapB], travellerWeather: _ => holdRain);
            Check.Equal(lucRain, presence.FittedFor(luc.Notable.Id)!,
                "R11712-1: Luc holds Rain duster on trail at Precipitation 0.16");
            presence.Fittings.Cast(portRoster, wardrobeFrames, travellers: [lucSnapB], weather: holdRain, travellerWeather: _ => holdRain);
            Check.Equal(ClothingWeatherTier.Rain, presence.Fittings.WeatherTierFor(luc.Notable.Id),
                "R11712-1: activating town roster while Luc stays in travellers preserves Rain hysteresis tier at 0.16");
            Check.Equal(lucRain, presence.FittedFor(luc.Notable.Id)!,
                "R11712-1: Luc keeps duster when town roster activates while still on trail at Precipitation 0.16");
            // Explicit reset: true re-evaluates freshly from Fair (0.16 < 0.20 engage -> Fair surveyor)
            presence.Fittings.Cast(portRoster, wardrobeFrames, reset: true, travellers: [lucSnapB], weather: holdRain, travellerWeather: _ => holdRain);
            Check.Equal(ClothingWeatherTier.Fair, presence.Fittings.WeatherTierFor(luc.Notable.Id),
                "R11712-1: explicit reset: true re-evaluates trail traveller freshly from Fair");

            // (c) Live PeoplePresence fallback parahuman/1 weather modulation & portrait parity (when fitted wardrobe is off)
            presence.Fittings.Disable();
            List<ActiveTownPersonSnapshot> fallbackSample = [.. sim.VisiblePeople().Take(2)];
            bool sample0ChangesFairToCold = !PersonRecipeBuilder.BuildUtf8(fallbackSample[0].Person, people.Archetypes, true, ClothingWeatherTier.Fair)
                .AsSpan()
                .SequenceEqual(PersonRecipeBuilder.BuildUtf8(fallbackSample[0].Person, people.Archetypes, true, ClothingWeatherTier.Cold));
            presence.Sync(portSite.Key, fallbackSample, arrival, weather: EnvironmentChannels.Clear);
            Check.Equal(ClothingWeatherTier.Fair, presence.FallbackWeatherTierFor(fallbackSample[0].Person.Id), "fallback starts Fair");
            AppearanceFact[] fbFair = presence.Facts(visible: true);
            Check.Equal(fallbackSample.Count, fbFair.Length, "fallback builds bodies in Fair");
            ulong fairObjId0 = fbFair[0].ObjectId;
            engine.Graphics.PublishSnapshot(fbFair);
            presence.AfterAppearanceSnapshot(drawn: true);

            // Shift to Cold -> fallback updates tier cleanly (renting fresh ObjectId when recipe changes; keeping existing mesh when identical!)
            presence.Sync(portSite.Key, fallbackSample, arrival, weather: SimulationTimeControl.ColdChannels);
            Check.Equal(ClothingWeatherTier.Cold, presence.FallbackWeatherTierFor(fallbackSample[0].Person.Id), "fallback shifts to Cold");
            Check.Equal(0, presence.FailedBodyCount, "fallback Cold rebuild has zero failures");
            AppearanceFact[] fbCold = presence.Facts(visible: true);
            Check.Equal(fallbackSample.Count, fbCold.Length, "fallback emits ready bodies in Cold");
            if (sample0ChangesFairToCold)
                Check.That(fbCold[0].ObjectId != fairObjId0, "rebuilt weather body rents distinct ObjectId before retiring old mesh");
            engine.Graphics.PublishSnapshot(fbCold);
            presence.AfterAppearanceSnapshot(drawn: true);

            // Fallback 3D portrait follows live weather tier seamlessly
            portrait.Show(presence, fallbackSample[0].Person, isTalking: true, mainCamera);
            Check.Equal("parahuman:talk", portrait.Readout, "fallback portrait active in Cold");
            engine.Graphics.PublishSnapshot(portrait.Facts());
            portrait.AfterAppearanceSnapshot(presence, 0.1);

            // Hysteresis holds Cold at 0.50 on fallback path
            presence.Sync(portSite.Key, fallbackSample, arrival, weather: new EnvironmentChannels(0, 0, 0, Cold: 0.50, 0, 0));
            Check.Equal(ClothingWeatherTier.Cold, presence.FallbackWeatherTierFor(fallbackSample[0].Person.Id), "fallback holds Cold via hysteresis");

            // Drop to Rain -> fallback shifts to Rain and portrait rebuilds cleanly
            presence.Sync(portSite.Key, fallbackSample, arrival, weather: SimulationTimeControl.HeavyRainChannels);
            Check.Equal(ClothingWeatherTier.Rain, presence.FallbackWeatherTierFor(fallbackSample[0].Person.Id), "fallback shifts from Cold to Rain");
            Check.Equal(0, presence.FailedBodyCount, "fallback Rain rebuild has zero failures");
            engine.Graphics.PublishSnapshot(presence.Facts(visible: true));
            presence.AfterAppearanceSnapshot(drawn: true);

            portrait.Show(presence, fallbackSample[0].Person, isTalking: false, mainCamera);
            Check.Equal("parahuman:rest", portrait.Readout, "fallback portrait rebuilds cleanly for Rain");
            engine.Graphics.PublishSnapshot(portrait.Facts());
            portrait.AfterAppearanceSnapshot(presence, 0.1);

            // Full round-trip back to Clear after retirement flush
            presence.Sync(portSite.Key, fallbackSample, arrival, weather: EnvironmentChannels.Clear);
            Check.Equal(ClothingWeatherTier.Fair, presence.FallbackWeatherTierFor(fallbackSample[0].Person.Id), "fallback returns cleanly to Fair");
            Check.Equal(0, presence.FailedBodyCount, "fallback Clear round-trip has zero failures");
            engine.Graphics.PublishSnapshot(presence.Facts(visible: true));
            presence.AfterAppearanceSnapshot(drawn: true);

            portrait.Hide(mainCamera);
            presence.ReleaseTown();
            engine.Graphics.PublishSnapshot(ReadOnlySpan<AppearanceFact>.Empty);
            presence.AfterAppearanceSnapshot(drawn: false);
            portrait.AfterAppearanceSnapshot(presence);
        }
        finally
        {
            mainCamera.Dispose();
        }
    });
});

Check.Section("Living-world Days & Settling routines: OpeningHours/DayOverrides, WeatherShelter retention & leave-linger, SocialVisits, Settling AtWork/Exchange, and TownRoutines save/reload (#13422)", () =>
{
    Settlement port = Seated("Port Lee", SettlementKind.Port, -183_800, 133_400, capital: true, farmed: false);
    TownSite site = TownSite.For(port, towns, Flat)!;
    TownRoster roster = TownPopulation.Resolve(TestWorldSeed, site, towns, "valley:Port Lee", culture, people);
    PersonRecord provRecord = WorldNotables.ResolveServiceKeeper(roster, "provisioner")!;
    Vector3 origin = new((float)site.Frame.X, 0f, (float)site.Frame.Z);
    Vector3 arrival = new((float)site.Arrival.X, (float)PadHeight, (float)site.Arrival.Z);

    using EngineTestHost host = EngineTestHost.Create(new EngineTestHostOptions { Content = files });
    host.Call(engine =>
    {
        SpatialSession session = engine.Spatial.CreateSession(new SpatialSessionConfig(1.0, 16, VoxelSurfaceMode.GreedyCubes));
        UploadTownCollision(engine, session, site, towns, content, origin);

        TownPeopleNavigation nav = new(engine, session, w => w - origin, l => l + origin, Flat);
        TownActors actors = new();
        TownPeopleSim sim = new(towns, people, nav, Flat, actors.Folk);

        // 1. Midday clear: shopkeeper anchored at counter settles into RustyWorlds.Settling.AtWork (Settles.In, WorkMove > 0),
        //    pauses cleanly during BeginTalk (kept: true -> WorkPaused == true), and resumes after EndTalk!
        WorldTime midday = new(Day: 3, DayFraction: 11.0 / 24.0);
        sim.Update(site, _ => roster, midday, EnvironmentChannels.Clear, arrival, collisionRevision: 1, deltaSeconds: 0.1, enforceRange: false);
        Townsperson provLive = actors.Townspeople().Single(p => p.Person.Id == provRecord.Id);
        Check.That(sim.IsKeeperAttending(provRecord.Id), "provisioner is attending counter at 11:00 clear (#13422)");

        WorldTime t = midday;
        for (int s = 0; s < 10; s++)
        {
            t = WorldClock.Advance(t, 0.2);
            sim.Update(site, _ => roster, t, EnvironmentChannels.Clear, arrival, collisionRevision: 1, deltaSeconds: 0.2, enforceRange: false);
        }
        ActiveTownPersonSnapshot workSnap = sim.AllPeople().Single(p => p.Person.Id == provRecord.Id);
        Check.That(workSnap.SettlingStage == Settles.In && workSnap.WorkMove != SettlingWorkMoves.None && !workSnap.WorkPaused,
            $"anchored counter keeper runs AtWork repertoire (stage={workSnap.SettlingStage}, move={workSnap.WorkMove}, paused={workSnap.WorkPaused}, #13422)");

        // Speak to keeper -> AtWork reaches safe stop point and sets WorkPaused = true.
        Check.That(sim.BeginTalk(provRecord.Id, provLive.WorldPos + new Vector3(0f, 0f, 2f)), "BeginTalk succeeds for counter keeper (#13422)");
        for (int s = 0; s < 25; s++)
        {
            t = WorldClock.Advance(t, 0.2);
            sim.Update(site, _ => roster, t, EnvironmentChannels.Clear, provLive.WorldPos + new Vector3(0f, 0f, 2f), collisionRevision: 1, deltaSeconds: 0.2, enforceRange: false);
        }
        ActiveTownPersonSnapshot pausedSnap = sim.AllPeople().Single(p => p.Person.Id == provRecord.Id);
        Check.That(pausedSnap.SettlingStage == Settles.In && pausedSnap.WorkPaused,
            $"AtWork pauses cleanly while talking to player (stage={pausedSnap.SettlingStage}, paused={pausedSnap.WorkPaused}, #13422)");

        // EndTalk -> after Work.Rests (1.5s), keeper resumes work repertoire automatically!
        sim.EndTalk();
        for (int s = 0; s < 15; s++)
        {
            t = WorldClock.Advance(t, 0.2);
            sim.Update(site, _ => roster, t, EnvironmentChannels.Clear, arrival, collisionRevision: 1, deltaSeconds: 0.2, enforceRange: false);
        }
        ActiveTownPersonSnapshot resumedSnap = sim.AllPeople().Single(p => p.Person.Id == provRecord.Id);
        Check.That(resumedSnap.SettlingStage == Settles.In && !resumedSnap.WorkPaused && resumedSnap.WorkMove != SettlingWorkMoves.None,
            $"AtWork resumes after EndTalk + Rests delay (stage={resumedSnap.SettlingStage}, paused={resumedSnap.WorkPaused}, move={resumedSnap.WorkMove}, #13422)");

        // 2. DayOverride holiday closing provisioner takes keeper off-duty cleanly; removing restores attendance!
        sim.AddDayOverride(new DayOverride(
            "harvest-day",
            hoursFor: (svc, _, day) => day == 3 && svc == TownOpeningHours.ProvisionerService
                ? new HoursOverride(OpeningHours.Closed(WorldClock.DaySeconds), "Closed for Harvest Day.")
                : null));
        WorldTime holidayTime = new(Day: 3, DayFraction: 13.0 / 24.0);
        sim.Update(site, _ => roster, holidayTime, EnvironmentChannels.Clear, arrival, collisionRevision: 1, deltaSeconds: 0.1, enforceRange: false);
        Check.Equal("Closed for Harvest Day.", sim.Days!.DescribeServiceClosed(TownOpeningHours.ProvisionerService, holidayTime.Seconds),
            "WanderingPeopleDays surfaces DayOverride closure message (#13422)");
        Check.That(!sim.IsKeeperAttending(provRecord.Id),
            "provisioner is NOT attending counter when Harvest Day override closes the shop (#13422)");
        Check.Equal("off-duty", sim.BeingOf(provRecord.Id)?.Stay.Does,
            "provisioner transitions to off-duty under holiday closure (#13422)");
        Check.That(sim.RemoveDayOverride("harvest-day"), "RemoveDayOverride removes harvest-day (#13422)");

        // 3. SocialVisits evening gathering (19:30): governed by ReasonSocialVisit, respects curfew override & extended shop hours!
        WorldTime evening = new(Day: 3, DayFraction: 19.5 / 24.0);
        actors.Roster.Step(evening.Seconds);
        sim.Update(site, _ => roster, evening, EnvironmentChannels.Clear, arrival, collisionRevision: 1, deltaSeconds: 0.1, enforceRange: false);
        List<Townsperson> visitors = [.. actors.Townspeople().Where(p =>
            string.Equals(sim.BeingOf(p.Person.Id)?.Reason, WanderingPeopleDays.ReasonSocialVisit, StringComparison.Ordinal))];
        Check.That(visitors.Count > 0, $"at 19:30 SocialVisits governs evening inn visitors (count={visitors.Count}, #13422)");
        string visitorExplain = sim.ExplainPerson(visitors[0].Person.Id);
        Check.That(visitorExplain.Contains(WanderingPeopleDays.ReasonSocialVisit, StringComparison.OrdinalIgnoreCase)
            && visitorExplain.Contains(WanderingPeopleDays.ReasonUsualDay, StringComparison.OrdinalIgnoreCase),
            $"Reasons.Explain lists '{WanderingPeopleDays.ReasonSocialVisit}' above '{WanderingPeopleDays.ReasonUsualDay}' (#13422):\n{visitorExplain}");

        // Curfew DayOverride closing "inn" halts SocialVisits immediately!
        sim.AddDayOverride(new DayOverride(
            "evening-curfew",
            hoursFor: (svc, _, _) => svc == TownOpeningHours.InnService
                ? new HoursOverride(OpeningHours.Closed(WorldClock.DaySeconds), "Closed under curfew.")
                : null));
        WorldTime curfewEvening = new(Day: 3, DayFraction: 19.75 / 24.0);
        sim.Update(site, _ => roster, curfewEvening, EnvironmentChannels.Clear, arrival, collisionRevision: 1, deltaSeconds: 0.1, enforceRange: false);
        int curfewVisitors = actors.Townspeople().Count(p =>
            string.Equals(sim.BeingOf(p.Person.Id)?.Reason, WanderingPeopleDays.ReasonSocialVisit, StringComparison.Ordinal));
        Check.Equal(0, curfewVisitors, "curfew closing inn halts all SocialVisits (#13422)");
        sim.RemoveDayOverride("evening-curfew");

        // Extended shop hours override at 19:30 keeps provisioner on duty (SocialVisits.IsOffDuty == false)!
        sim.AddDayOverride(new DayOverride(
            "night-market",
            hoursFor: (svc, _, day) => day == 3 && svc == TownOpeningHours.ProvisionerService
                ? new HoursOverride(TownOpeningHours.FromMinutes(450, 1260))
                : null));
        WorldTime extendedEvening = new(Day: 3, DayFraction: 19.9 / 24.0);
        sim.Update(site, _ => roster, extendedEvening, EnvironmentChannels.Clear, arrival, collisionRevision: 1, deltaSeconds: 0.1, enforceRange: false);
        Check.That(sim.IsKeeperAttending(provRecord.Id) && sim.BeingOf(provRecord.Id)?.Stay.Does == "work",
            $"extended shop OpeningHours override keeps provisioner on duty at 19:54 instead of visiting inn (does={sim.BeingOf(provRecord.Id)?.Stay.Does}, #13422)");
        sim.RemoveDayOverride("night-market");

        // 4. WeatherShelter active-spell retention, post-rain leave jitter, and TownRoutines save/reload continuity!
        WorldTime stormStart = new(Day: 4, DayFraction: 10.0 / 24.0);
        EnvironmentChannels storm = new(Precipitation: 0.80, Cloud: 0.95, Wind: 0.55, Cold: 0.40, Murk: 0.25, Arcane: 0);
        sim.Update(site, _ => roster, stormStart, storm, arrival, collisionRevision: 1, deltaSeconds: 0.1, enforceRange: false);
        WeatherShelterState activeShelterState = sim.Days!.WeatherShelter.Read();
        Check.That(activeShelterState.Sheltering.Count > 0,
            $"storm admits residents into RustyWorlds.Days.WeatherShelter (sheltering={activeShelterState.Sheltering.Count}, #13422)");

        // Start a live errand too so TownRoutinesSnapshot persists BOTH WeatherShelterState AND SetOut errands!
        TownAnchor errandTarget = sim.ActiveAnchors!.ByKind(TownAnchorKind.MarketSpot).FirstOrDefault() ?? sim.ActiveAnchors.FallbackArrival;
        Townsperson runner = actors.Townspeople().First(p => p.Person.Id != provRecord.Id);
        Check.That(sim.BeginErrand(runner.Person.Id, "storm-check", "storm-check", errandTarget, indoors: false, durationSeconds: 120d),
            "BeginErrand registers errand before save (#13422)");

        TownRoutinesSnapshot saved = sim.ReadRoutinesSnapshot();
        SaveIdentity saveId = new(1, TestWorldSeed);
        TownRoutinesCodec codec = new(saveId);
        TownRoutinesSnapshot roundTripped = codec.Decode(codec.Encode(saved));
        Check.That(roundTripped.TownKey == site.Key
            && roundTripped.WeatherShelter.Sheltering.SequenceEqual(activeShelterState.Sheltering)
            && roundTripped.Errands.Count == 1
            && roundTripped.Errands[0].What == "storm-check",
            "TownRoutinesCodec round-trips WeatherShelterState and active SetOut errands cleanly (#13422)");

        // Reload into a fresh TownPeopleSim mid-storm: restored residents stay retained in WeatherShelter and errand survives!
        TownActors reloadedActors = new();
        TownPeopleNavigation reloadedNav = new(engine, session, w => w - origin, l => l + origin, Flat);
        TownPeopleSim reloadedSim = new(towns, people, reloadedNav, Flat, reloadedActors.Folk);
        reloadedSim.RestoreRoutinesSnapshot(roundTripped, stormStart.Seconds);
        reloadedSim.Update(site, _ => roster, stormStart, storm, arrival, collisionRevision: 1, deltaSeconds: 0.1, enforceRange: false);
        Check.That(reloadedSim.Days!.WeatherShelter.Read().Sheltering.Count == activeShelterState.Sheltering.Count,
            "reloaded TownPeopleSim restores WeatherShelter retention count cleanly (#13422)");
        Check.Equal(1, reloadedSim.Days.ReadErrands().Count, "reloaded TownPeopleSim restores active SetOut errand (#13422)");

        // Rain clears live on sim -> WeatherShelter MaxLeaveJitter keeps at least one resident lingering briefly before clearing!
        WorldTime rainCleared = WorldClock.Advance(stormStart, 0.5);
        sim.Update(site, _ => roster, rainCleared, EnvironmentChannels.Clear, arrival, collisionRevision: 1, deltaSeconds: 0.25, enforceRange: false);
        int lingeringRightAfterRain = sim.Days!.WeatherShelter.Read().Sheltering.Count;
        Check.That(lingeringRightAfterRain > 0,
            $"WeatherShelter post-rain leave jitter retains residents right after rain stops (lingering={lingeringRightAfterRain}, #13422)");

        // Advance past MaxLeaveJitter (3 in-game minutes = 2.5s real) -> WeatherShelter clears completely!
        WorldTime afterLeaveJitter = WorldClock.Advance(rainCleared, WanderingPeopleDays.WeatherLeaveLingerSeconds + 1.0);
        sim.Update(site, _ => roster, afterLeaveJitter, EnvironmentChannels.Clear, arrival, collisionRevision: 1, deltaSeconds: 0.25, enforceRange: false);
        Check.Equal(0, sim.Days.WeatherShelter.Read().Sheltering.Count,
            "WeatherShelter clears all lingering residents once MaxLeaveJitter expires (#13422)");

        // 5. Outdoor social Exchange: two nearby anchored sociable residents take symmetric Speaking/Listening turns!
        Townsperson[] sociable = [.. actors.Townspeople().Where(p =>
            p.State == TownPersonState.Anchored && WanderingSettling.IsSociableActivity(p.Activity))];
        if (sociable.Length >= 2)
        {
            // Place two sociable residents 1.8m apart and step across a few seconds to verify symmetric Exchange turns.
            sociable[1].WorldPos = sociable[0].WorldPos + new Vector3(1.8f, 0f, 0f);
            bool sawSymmetricExchange = false;
            WorldTime exT = afterLeaveJitter;
            for (int step = 0; step < 30 && !sawSymmetricExchange; step++)
            {
                exT = WorldClock.Advance(exT, 0.5);
                sim.Update(site, _ => roster, exT, EnvironmentChannels.Clear, arrival, collisionRevision: 1, deltaSeconds: 0.25, enforceRange: false);
                ActiveTownPersonSnapshot a = sim.AllPeople().Single(p => p.Person.Id == sociable[0].Person.Id);
                ActiveTownPersonSnapshot b = sim.AllPeople().Single(p => p.Person.Id == sociable[1].Person.Id);
                if (a.SocialPartnerId == b.Person.Id && b.SocialPartnerId == a.Person.Id
                    && ((a.SocialTurn == SocialExchangeTurn.Speaking && b.SocialTurn == SocialExchangeTurn.Listening)
                        || (a.SocialTurn == SocialExchangeTurn.Listening && b.SocialTurn == SocialExchangeTurn.Speaking)))
                {
                    sawSymmetricExchange = true;
                }
            }
            Check.That(sawSymmetricExchange, "RustyWorlds.Settling.Exchange produces symmetric Speaking/Listening turns between nearby sociable residents (#13422)");
        }

        TownAnchorSet sharedAnchors = sim.ActiveAnchors!;
        reloadedSim.Release();
        sim.Release();

        // 6. R13422-2: Save/reload during a live rain onset delay (1 game minute after clear->heavy rain)
        //    must NOT send waiting residents into shelter early; shelter membership and per-resident entry minutes
        //    must match uninterrupted play across the entire onset window!
        {
            using SpatialSession unintSession = engine.Spatial.CreateSession(new SpatialSessionConfig(1.0, 16, VoxelSurfaceMode.GreedyCubes));
            UploadTownCollision(engine, unintSession, site, towns, content, origin);
            TownActors unintActors = new();
            TownPeopleNavigation unintNav = new(engine, unintSession, w => w - origin, l => l + origin, Flat);
            TownPeopleSim unintSim = new(towns, people, unintNav, Flat, unintActors.Folk);

            WorldTime OnsetMinute(int minuteOffset) => new(Day: 4, DayFraction: (10 * 60 + minuteOffset) / 1440.0);
            unintSim.Update(site, _ => roster, OnsetMinute(0), EnvironmentChannels.Clear, arrival, collisionRevision: 1, deltaSeconds: 0.1, enforceRange: false);
            unintSim.Update(site, _ => roster, OnsetMinute(1), storm, arrival, collisionRevision: 1, deltaSeconds: 0.1, enforceRange: false);
            unintSim.Update(site, _ => roster, OnsetMinute(2), storm, arrival, collisionRevision: 1, deltaSeconds: 0.1, enforceRange: false);

            ActorId[] unintAtSave = [.. unintSim.Days!.WeatherShelter.Read().Sheltering];
            Check.Equal(0, unintAtSave.Length,
                $"1 minute after rain onset, residents are still waiting out their 3-10m shelter delay (sheltering={unintAtSave.Length}, #13422 R13422-2)");

            TownRoutinesSnapshot onsetSaved = unintSim.ReadRoutinesSnapshot();
            Check.That(!onsetSaved.IsEmpty && onsetSaved.WeatherClock is not null,
                "ReadRoutinesSnapshot persists active per-channel weather onset timing during rain onset delay (#13422 R13422-2)");
            TownRoutinesSnapshot onsetRoundTripped = codec.Decode(codec.Encode(onsetSaved));
            Check.That(TownRoutinesSnapshot.ContentEquals(onsetSaved, onsetRoundTripped),
                "TownRoutinesCodec round-trips WeatherShelterClockState faithfully (#13422 R13422-2)");

            using SpatialSession reloadSession = engine.Spatial.CreateSession(new SpatialSessionConfig(1.0, 16, VoxelSurfaceMode.GreedyCubes));
            UploadTownCollision(engine, reloadSession, site, towns, content, origin);
            TownActors reloadOnsetActors = new();
            TownPeopleNavigation reloadOnsetNav = new(engine, reloadSession, w => w - origin, l => l + origin, Flat);
            TownPeopleSim reloadOnsetSim = new(towns, people, reloadOnsetNav, Flat, reloadOnsetActors.Folk);
            reloadOnsetSim.RestoreRoutinesSnapshot(onsetRoundTripped, OnsetMinute(2).Seconds);
            reloadOnsetSim.Update(site, _ => roster, OnsetMinute(2), storm, arrival, collisionRevision: 1, deltaSeconds: 0.1, enforceRange: false);

            ActorId[] reloadAtSave = [.. reloadOnsetSim.Days!.WeatherShelter.Read().Sheltering];
            Check.That(reloadAtSave.SequenceEqual(unintAtSave),
                $"reloading 1 minute into rain onset does NOT shelter residents early (reloaded={reloadAtSave.Length}, uninterrupted={unintAtSave.Length}, #13422 R13422-2)");

            Dictionary<ActorId, int> unintEntryMinute = [];
            Dictionary<ActorId, int> reloadEntryMinute = [];
            Dictionary<ActorId, int> midReloadEntryMinute = [];
            using SpatialSession midSession = engine.Spatial.CreateSession(new SpatialSessionConfig(1.0, 16, VoxelSurfaceMode.GreedyCubes));
            UploadTownCollision(engine, midSession, site, towns, content, origin);
            TownPeopleSim? midReloadSim = null;

            for (int m = 3; m <= 15; m++)
            {
                WorldTime stepTime = OnsetMinute(m);
                unintSim.Update(site, _ => roster, stepTime, storm, arrival, collisionRevision: 1, deltaSeconds: 0.1, enforceRange: false);
                reloadOnsetSim.Update(site, _ => roster, stepTime, storm, arrival, collisionRevision: 1, deltaSeconds: 0.1, enforceRange: false);

                ActorId[] unintNow = [.. unintSim.Days.WeatherShelter.Read().Sheltering];
                ActorId[] reloadNow = [.. reloadOnsetSim.Days.WeatherShelter.Read().Sheltering];
                Check.That(reloadNow.SequenceEqual(unintNow),
                    $"minute +{m - 1} after onset: reloaded shelter membership ({reloadNow.Length}) matches uninterrupted ({unintNow.Length}) (#13422 R13422-2)");

                foreach (ActorId who in unintNow) unintEntryMinute.TryAdd(who, m);
                foreach (ActorId who in reloadNow) reloadEntryMinute.TryAdd(who, m);

                // Mid-onset reload at m=6 (+5m into rain, when shorter delays have sheltered and longer delays still wait)!
                if (m == 6)
                {
                    TownRoutinesSnapshot midSaved = codec.Decode(codec.Encode(unintSim.ReadRoutinesSnapshot()));
                    TownActors midActors = new();
                    TownPeopleNavigation midNav = new(engine, midSession, w => w - origin, l => l + origin, Flat);
                    midReloadSim = new TownPeopleSim(towns, people, midNav, Flat, midActors.Folk);
                    midReloadSim.RestoreRoutinesSnapshot(midSaved, stepTime.Seconds);
                    midReloadSim.Update(site, _ => roster, stepTime, storm, arrival, collisionRevision: 1, deltaSeconds: 0.1, enforceRange: false);
                    ActorId[] midNow = [.. midReloadSim.Days!.WeatherShelter.Read().Sheltering];
                    Check.That(midNow.SequenceEqual(unintNow),
                        $"mid-onset reload at +5m preserves exact partial shelter membership ({midNow.Length} vs {unintNow.Length}, #13422 R13422-2)");
                    foreach (ActorId who in midNow) midReloadEntryMinute.TryAdd(who, m);
                }
                else if (midReloadSim is not null)
                {
                    midReloadSim.Update(site, _ => roster, stepTime, storm, arrival, collisionRevision: 1, deltaSeconds: 0.1, enforceRange: false);
                    ActorId[] midNow = [.. midReloadSim.Days!.WeatherShelter.Read().Sheltering];
                    Check.That(midNow.SequenceEqual(unintNow),
                        $"minute +{m - 1} after onset: mid-onset reloaded shelter membership ({midNow.Length}) matches uninterrupted ({unintNow.Length}) (#13422 R13422-2)");
                    foreach (ActorId who in midNow) midReloadEntryMinute.TryAdd(who, m);
                }
            }

            Check.That(unintEntryMinute.Count > 0 && unintEntryMinute.Values.Distinct().Count() >= 2,
                $"uninterrupted rain onset staggers residents across multiple entry minutes (count={unintEntryMinute.Count}, distinct={unintEntryMinute.Values.Distinct().Count()}, #13422 R13422-2)");
            Check.That(unintEntryMinute.Count == reloadEntryMinute.Count
                && unintEntryMinute.All(kv => reloadEntryMinute.TryGetValue(kv.Key, out int rm) && rm == kv.Value),
                "every resident's shelter entry minute after save/reload during live onset matches uninterrupted play identically (#13422 R13422-2)");
            Check.That(midReloadEntryMinute.Count == unintEntryMinute.Count
                && unintEntryMinute.Where(kv => kv.Value > 6).All(kv => midReloadEntryMinute.TryGetValue(kv.Key, out int rm) && rm == kv.Value),
                "every waiting resident's shelter entry minute after mid-onset reload (+5m) matches uninterrupted play identically (#13422 R13422-2)");

            midReloadSim?.Release();
            reloadOnsetSim.Release();
            unintSim.Release();
        }

        // 6b. R13422-3: A continuously strengthening weather front across >128 rising samples (both rapid sub-minute
        //     steps and multi-hour slow rises, including sub-threshold increases) keeps the onset stack bounded for
        //     TownRoutinesCodec while preserving exact shelter entry timing across reload!
        {
            static WorldTime TimeAtSeconds(double seconds)
            {
                long day = (long)Math.Floor(seconds / WorldClock.DaySeconds);
                double frac = (seconds - (day * WorldClock.DaySeconds)) / WorldClock.DaySeconds;
                return new WorldTime(day, frac);
            }
            const double gameMinuteSeconds = WorldClock.DaySeconds / 1440.0;

            // (a) Reviewer repro: 150 rising precipitation samples i/160.0 at 1/30 s intervals (5+ game minutes)
            //     starting from clear weather at 11:00 — previously hit 129+ points and threw on Encode.
            WorldTime frontBase = new(Day: 5, DayFraction: 11.0 / 24.0);
            PeopleWeatherShelterClock rapidClock = new();
            rapidClock.Observe(EnvironmentChannels.Clear, frontBase);
            for (int i = 1; i <= 150; i++)
            {
                WorldTime sampleTime = TimeAtSeconds(frontBase.Seconds + (i / 30.0));
                rapidClock.Observe(EnvironmentChannels.Clear with { Precipitation = i / 160.0, Cold = 0.1, Wind = i / 320.0 }, sampleTime);
            }
            WeatherShelterClockState? rapidState = rapidClock.ReadState();
            Check.That(rapidState is not null
                && rapidState.Precipitation.Count <= PeopleWeatherShelterClock.MaxOnsetWindowMinutes + 1
                && rapidState.Wind.Count <= PeopleWeatherShelterClock.MaxOnsetWindowMinutes + 1,
                $"150 rapid rising front samples stay bounded (precip={rapidState?.Precipitation.Count}, wind={rapidState?.Wind.Count}, #13422 R13422-3)");
            TownRoutinesSnapshot rapidSnap = new("town:Port Lee", new WeatherShelterState(rapidState!.SpellSinceSeconds, []), null, [], rapidState);
            TownRoutinesSnapshot rapidDecoded = codec.Decode(codec.Encode(rapidSnap));
            Check.That(TownRoutinesSnapshot.ContentEquals(rapidSnap, rapidDecoded),
                "TownRoutinesCodec round-trips >128 rapid rising front samples cleanly without throwing (#13422 R13422-3)");

            // (b) Live sim comparison: strengthen precipitation across 150 steps at 1/30 s, save/reload, then compare
            //     minute-by-minute shelter membership & entry minutes against uninterrupted play!
            using SpatialSession frontUnintSession = engine.Spatial.CreateSession(new SpatialSessionConfig(1.0, 16, VoxelSurfaceMode.GreedyCubes));
            using SpatialSession frontReloadSession = engine.Spatial.CreateSession(new SpatialSessionConfig(1.0, 16, VoxelSurfaceMode.GreedyCubes));
            UploadTownCollision(engine, frontUnintSession, site, towns, content, origin);
            UploadTownCollision(engine, frontReloadSession, site, towns, content, origin);
            TownActors frontUnintActors = new();
            TownActors frontReloadActors = new();
            TownPeopleNavigation frontUnintNav = new(engine, frontUnintSession, w => w - origin, l => l + origin, Flat);
            TownPeopleNavigation frontReloadNav = new(engine, frontReloadSession, w => w - origin, l => l + origin, Flat);
            TownPeopleSim frontUnintSim = new(towns, people, frontUnintNav, Flat, frontUnintActors.Folk);
            TownPeopleSim frontReloadSim = new(towns, people, frontReloadNav, Flat, frontReloadActors.Folk);

            frontUnintSim.Update(site, _ => roster, frontBase, EnvironmentChannels.Clear, arrival, collisionRevision: 1, deltaSeconds: 0.1, enforceRange: false);
            WorldTime frontAtSave = frontBase;
            EnvironmentChannels frontWeatherAtSave = EnvironmentChannels.Clear;
            for (int i = 1; i <= 150; i++)
            {
                frontAtSave = TimeAtSeconds(frontBase.Seconds + (i / 30.0));
                frontWeatherAtSave = EnvironmentChannels.Clear with { Precipitation = i / 160.0, Cold = 0.1, Wind = i / 320.0 };
                frontUnintSim.Update(site, _ => roster, frontAtSave, frontWeatherAtSave, arrival, collisionRevision: 1, deltaSeconds: 1.0 / 30.0, enforceRange: false);
            }
            TownRoutinesSnapshot frontSaved = frontUnintSim.ReadRoutinesSnapshot();
            Check.That(frontSaved.WeatherClock is not null && frontSaved.WeatherClock.Precipitation.Count <= 16,
                $"live sim 150-sample rising front compresses into compact minute-level stack (count={frontSaved.WeatherClock?.Precipitation.Count}, #13422 R13422-3)");
            TownRoutinesSnapshot frontRt = codec.Decode(codec.Encode(frontSaved));
            frontReloadSim.RestoreRoutinesSnapshot(frontRt, frontAtSave.Seconds);
            frontReloadSim.Update(site, _ => roster, frontAtSave, frontWeatherAtSave, arrival, collisionRevision: 1, deltaSeconds: 0.1, enforceRange: false);

            Dictionary<ActorId, int> frontUnintEntries = [];
            Dictionary<ActorId, int> frontReloadEntries = [];
            for (int m = 0; m <= 14; m++)
            {
                WorldTime stepTime = TimeAtSeconds(frontAtSave.Seconds + (m * gameMinuteSeconds));
                if (m > 0)
                {
                    frontUnintSim.Update(site, _ => roster, stepTime, frontWeatherAtSave, arrival, collisionRevision: 1, deltaSeconds: 0.1, enforceRange: false);
                    frontReloadSim.Update(site, _ => roster, stepTime, frontWeatherAtSave, arrival, collisionRevision: 1, deltaSeconds: 0.1, enforceRange: false);
                }
                ActorId[] unintNow = [.. frontUnintSim.Days!.WeatherShelter.Read().Sheltering];
                ActorId[] reloadNow = [.. frontReloadSim.Days!.WeatherShelter.Read().Sheltering];
                Check.That(reloadNow.SequenceEqual(unintNow),
                    $"rising-front minute +{m}: reloaded shelter membership ({reloadNow.Length}) matches uninterrupted ({unintNow.Length}) (#13422 R13422-3)");
                foreach (ActorId who in unintNow) frontUnintEntries.TryAdd(who, m);
                foreach (ActorId who in reloadNow) frontReloadEntries.TryAdd(who, m);
            }
            Check.That(frontUnintEntries.Count > 0 && frontUnintEntries.Count == frontReloadEntries.Count
                && frontUnintEntries.All(kv => frontReloadEntries.TryGetValue(kv.Key, out int rm) && rm == kv.Value),
                $"rising-front (>128 samples) reload preserves exact shelter entry minute for all {frontUnintEntries.Count} sheltering residents (#13422 R13422-3)");

            frontReloadSim.Release();
            frontUnintSim.Release();

            // (c) Multi-hour slow rising front across 200 distinct game minutes (1 rising sample/minute) + sub-threshold
            //     150-sample gradual rise: stack collapses history >= MaxOnsetWindowMinutes to SettledSentinel while
            //     keeping exact recent-threshold crossing minutes.
            PeopleWeatherShelterClock slowClock = new();
            WorldTime slowBase = new(Day: 6, DayFraction: 6.0 / 24.0);
            slowClock.Observe(EnvironmentChannels.Clear, slowBase);
            for (int m = 1; m <= 200; m++)
            {
                WorldTime slowTime = TimeAtSeconds(slowBase.Seconds + (m * gameMinuteSeconds));
                slowClock.Observe(EnvironmentChannels.Clear with { Precipitation = m * 0.003, Cold = 0.1, Wind = 0.1 }, slowTime);
            }
            WeatherShelterClockState? slowState = slowClock.ReadState();
            Check.That(slowState is not null && slowState.Precipitation.Count <= PeopleWeatherShelterClock.MaxOnsetWindowMinutes + 1,
                $"200-minute slow rising front stays capped at <= {PeopleWeatherShelterClock.MaxOnsetWindowMinutes + 1} points (actual={slowState?.Precipitation.Count}, #13422 R13422-3)");
            TownRoutinesSnapshot slowSnap = new("town:Port Lee", new WeatherShelterState(slowState!.SpellSinceSeconds, []), null, [], slowState);
            Check.That(TownRoutinesSnapshot.ContentEquals(slowSnap, codec.Decode(codec.Encode(slowSnap))),
                "TownRoutinesCodec round-trips 200-minute slow rising front cleanly (#13422 R13422-3)");
            PeopleShelterElapsed slowElapsed = slowClock.Observe(
                EnvironmentChannels.Clear with { Precipitation = 0.60, Cold = 0.1, Wind = 0.1 },
                TimeAtSeconds(slowBase.Seconds + (200 * gameMinuteSeconds)));
            // Light rain (0.20) crossed at m=67 (133m ago >= 60m -> settled int.MaxValue); severe rain (0.50) crossed at m=167 (33m ago -> exact 33m)!
            Check.That(slowElapsed.RainElapsedMinutes == int.MaxValue && slowElapsed.SevereElapsedMinutes == 33,
                $"200-minute slow rise settles old light rain ({slowElapsed.RainElapsedMinutes}) while keeping exact recent severe crossing ({slowElapsed.SevereElapsedMinutes} == 33, #13422 R13422-3)");

            PeopleWeatherShelterClock subThreshClock = new();
            subThreshClock.Observe(EnvironmentChannels.Clear, slowBase);
            for (int i = 1; i <= 150; i++)
            {
                WorldTime subTime = TimeAtSeconds(slowBase.Seconds + (i / 30.0));
                subThreshClock.Observe(EnvironmentChannels.Clear with { Precipitation = i * 0.001, Cold = 0.1, Wind = 0.0 }, subTime);
            }
            WeatherShelterClockState? subState = subThreshClock.ReadState();
            Check.That(subState is not null && subState.Precipitation.Count <= 16,
                $"150 sub-threshold rising samples stay compact (count={subState?.Precipitation.Count}, #13422 R13422-3)");
            TownRoutinesSnapshot subSnap = new("town:Port Lee", new WeatherShelterState(null, []), null, [], subState);
            Check.That(TownRoutinesSnapshot.ContentEquals(subSnap, codec.Decode(codec.Encode(subSnap))),
                "TownRoutinesCodec encodes sub-threshold rising front without throwing (#13422 R13422-3)");
        }

        // 7. R13422-1: With positive shift jitter past 18:00, a shopkeeper can remain physically anchored at their counter
        //    (preserving physical presence for TakingWitnesses) while OpeningHours reports the service closed!
        {
            PersonRecord? positiveJitterKeeper = null;
            int keeperJitter = 0;
            for (ulong seedOffset = 0; seedOffset < 64 && positiveJitterKeeper is null; seedOffset++)
            {
                TownRoster candidateRoster = seedOffset == 0
                    ? roster
                    : TownPopulation.Resolve(TestWorldSeed + seedOffset, site, towns, "valley:Port Lee", culture, people);
                foreach (PersonRecord person in candidateRoster.People)
                {
                    if (person.Work?.Service is not string svc || svc == TownOpeningHours.InnService) continue;
                    ScheduledActivity eval = PeopleSchedulePolicy.Evaluate(
                        candidateRoster.WorldSeed, person, sharedAnchors, people, new WorldTime(Day: 2, DayFraction: 12.0 / 24.0), EnvironmentChannels.Clear, PeopleShelterElapsed.Settled);
                    if (eval.JitterMinutes >= 5)
                    {
                        positiveJitterKeeper = person;
                        keeperJitter = eval.JitterMinutes;

                        using SpatialSession jitterSession = engine.Spatial.CreateSession(new SpatialSessionConfig(1.0, 16, VoxelSurfaceMode.GreedyCubes));
                        UploadTownCollision(engine, jitterSession, site, towns, content, origin);
                        TownActors jitterActors = new();
                        TownPeopleNavigation jitterNav = new(engine, jitterSession, w => w - origin, l => l + origin, Flat);
                        TownPeopleSim jitterSim = new(towns, people, jitterNav, Flat, jitterActors.Folk);
                        WorldTime afterClose = new(Day: 2, DayFraction: (18 * 60 + Math.Min(5, keeperJitter - 1)) / 1440.0);
                        jitterSim.Update(site, _ => candidateRoster, afterClose, EnvironmentChannels.Clear, arrival, collisionRevision: 1, deltaSeconds: 0.1, enforceRange: false);

                        Check.That(jitterSim.IsKeeperAttending(person.Id),
                            $"keeper with +{keeperJitter}m jitter remains physically at counter at 18:0{Math.Min(5, keeperJitter - 1)} for physical witness accuracy (#13422 R13422-1)");
                        Check.Equal("Closed — opens at 07:30.", jitterSim.Days!.DescribeServiceClosed(svc, afterClose.Seconds),
                            $"OpeningHours reports {svc} closed at 18:0{Math.Min(5, keeperJitter - 1)} despite keeper's +{keeperJitter}m shift jitter (#13422 R13422-1)");

                        jitterSim.Release();
                        break;
                    }
                }
            }
            Check.That(positiveJitterKeeper is not null, "located shopkeeper with positive schedule jitter for post-18:00 overlap verification (#13422 R13422-1)");
        }
    });
});

Check.Section("MotionBank manifest, Ue5HumanoidRig + RigTwist.Resolve, and MotionBankHandFrame across fitted adult/child & legacy Mixamo rigs (#13421)", () =>
{
    MotionBankManifest manifest = MotionBankManifest.Parse(content.ReadText(FittedWardrobe.MotionBankPath));
    Check.Equal("wandering-fitted-civilians", manifest.BankId, "bank.runtime.json declares expected bankId");
    Check.Equal("ue5-core-82", manifest.Rig, "bank.runtime.json targets canonical ue5-core-82 rig");
    Check.That(manifest.Frames.ContainsKey("m_med_nrw") && manifest.Frames.ContainsKey("f_med_nrw"),
        "bank.runtime.json declares adult fitted frames");
    Check.That(manifest.Frames.Count >= 24,
        $"bank.runtime.json declares adult + all child fitted frames (got {manifest.Frames.Count})");
    foreach (string requiredActivity in new[] { "stand", "walk", "stroll", "hurry", "converse", "greet", "work", "carry", "shelter", "flinch", "fall" })
        Check.That(manifest.Activities.ContainsKey(requiredActivity), $"bank.runtime.json declares activity '{requiredActivity}'");

    FittedFrame[] frames = FittedFrame.Read(content.ReadText(FittedWardrobe.Catalog), content.ReadText(FittedWardrobe.Bodies));
    FittedFrame maleFrame = frames.Single(f => f.Id == "m_med_nrw");
    FittedFrame femaleFrame = frames.Single(f => f.Id == "f_med_nrw");
    FittedLook maleLook = maleFrame.Resolve(42UL, "abel", "butcher", maleFrame.Outfits.First(o => o.Id == "butcher").Dyes[0].Id, "seed")
        ?? throw new InvalidOperationException("Failed to resolve male fitted look.");
    FittedLook femaleLook = femaleFrame.Resolve(84UL, "aera", femaleFrame.Outfits[0].Id, femaleFrame.Outfits[0].Dyes[0].Id, "seed")
        ?? throw new InvalidOperationException("Failed to resolve female fitted look.");

    Settlement village = Seated("Cedar Run", SettlementKind.Village, -90_000, 75_000, farmed: true);
    TownSite site = TownSite.For(village, towns, Flat)!;
    TownRoster roster = TownPopulation.Resolve(TestWorldSeed, site, towns, "valley:Cedar Run", culture, people);
    PersonRecord adultMale = roster.People.First(p => p.Gender == PersonGender.Male && p.AgeBand != PersonAgeBand.Child);
    PersonRecord childPerson = roster.People.First(p => p.AgeBand == PersonAgeBand.Child);
    FittedLook childLook = FittedFrame.ForResident(frames, childPerson)
        ?? throw new InvalidOperationException("Failed to resolve child fitted look.");

    using EngineTestHost host = EngineTestHost.Create(new EngineTestHostOptions { Content = files });
    host.Call(engine =>
    {
        using FittedWardrobe wardrobe = new(engine);
        using FittedFigure maleFig = wardrobe.Dress(maleLook, portrait: false, ProductIds.FittedResidentBase, adultMale);
        using FittedFigure femaleFig = wardrobe.Dress(femaleLook, portrait: false, ProductIds.FittedResidentBase + FittedFigure.Slots, adultMale);
        using FittedFigure childFig = wardrobe.Dress(childLook, portrait: false, ProductIds.FittedResidentBase + FittedFigure.Slots * 2UL, childPerson);

        Check.That(wardrobe.MotionBankLoaded && wardrobe.Bank is not null, "FittedWardrobe opens MotionBank cleanly");
        foreach ((string label, FittedFigure fig) in new[] { ("male", maleFig), ("female", femaleFig), ("child", childFig) })
        {
            Check.That(fig.Level.IsMultiPart && fig.Level.Parts.Count >= 3,
                $"{label} fitted figure composes multi-part MotionBank assembly (parts={fig.Level.Parts.Count})");
            Check.Equal(16, fig.Twists.Count,
                $"{label} ue5-core-82 rig resolves all 16 canonical Ue5HumanoidRig twists via RigTwist.Resolve");
            int follow = CivilianRigTwists.CountByKind(fig.Twists.ToArray(), JointTwistKind.Follow);
            int counter = CivilianRigTwists.CountByKind(fig.Twists.ToArray(), JointTwistKind.Counter);
            Check.Equal(8, follow, $"{label} rig has 8 Follow twists (forearm/calf)");
            Check.Equal(8, counter, $"{label} rig has 8 Counter twists (upperarm/thigh)");
            foreach (JointTwist tw in fig.Twists)
            {
                bool expectedRange = tw.Kind == JointTwistKind.Follow
                    ? float.IsFinite(tw.Share) && tw.Share > 0f && tw.Share <= 1f
                    : float.IsFinite(tw.Share) && tw.Share < 0f && tw.Share >= -1f;
                Check.That(expectedRange,
                    $"{label} {tw.Kind} twist share finite in expected signed range (got {tw.Share})");
            }

            Check.That(fig.MotionProfile is not null && fig.Footwork is not null,
                $"{label} fitted figure caches PlantedLegs + Steps + Footsteps");

            Check.That(fig.Level.Rig.RightArm is { HandFrame: { } rightFrame } && fig.Level.Rig.LeftArm is { HandFrame: { } leftFrame },
                $"{label} fitted rig derives MotionBankHandFrame from rest pose on both hands");
            MotionBankHandFrame rf = fig.Level.Rig.RightArm!.Value.HandFrame!.Value;
            MotionBankHandFrame lf = fig.Level.Rig.LeftArm!.Value.HandFrame!.Value;
            Check.That(rf.IsRight && !lf.IsRight, $"{label} hand frame handedness matches right/left");
            Check.That(MathF.Abs(rf.ThumbSide.Length() - 1f) < 1e-4f
                && MathF.Abs(rf.Fingers.Length() - 1f) < 1e-4f
                && MathF.Abs(rf.Palm.Length() - 1f) < 1e-4f,
                $"{label} right MotionBankHandFrame axes are unit length");
            Check.That(MathF.Abs(Vector3.Dot(rf.ThumbSide, rf.Fingers)) < 1e-4f
                && MathF.Abs(Vector3.Dot(rf.ThumbSide, rf.Palm)) < 1e-4f
                && MathF.Abs(Vector3.Dot(rf.Fingers, rf.Palm)) < 1e-4f,
                $"{label} right MotionBankHandFrame axes are mutually orthogonal");
            Check.That(Vector3.Dot(Vector3.Cross(rf.ThumbSide, rf.Fingers), rf.Palm) > 0.999f,
                $"{label} right MotionBankHandFrame satisfies Cross(ThumbSide, Fingers) == Palm");
            Check.That(Vector3.Dot(Vector3.Cross(lf.Fingers, lf.ThumbSide), lf.Palm) > 0.999f,
                $"{label} left MotionBankHandFrame satisfies Cross(Fingers, ThumbSide) == Palm");

            foreach (HeldPropGripKind grip in new[] { HeldPropGripKind.RightTool, HeldPropGripKind.RightStaff, HeldPropGripKind.LeftUtility })
            {
                MotionBankHandFrame frame = grip == HeldPropGripKind.LeftUtility ? lf : rf;
                Transform tf = PersonHeldProps.TransformForGrip(grip, frame);
                Check.That(float.IsFinite(tf.Translation.X) && float.IsFinite(tf.Translation.Y) && float.IsFinite(tf.Translation.Z)
                    && float.IsFinite(tf.Rotation.X) && float.IsFinite(tf.Rotation.Y) && float.IsFinite(tf.Rotation.Z) && float.IsFinite(tf.Rotation.W)
                    && MathF.Abs(tf.Rotation.Length() - 1f) < 1e-4f,
                    $"{label} ue5-core-82 {grip} TransformForGrip produces finite unit-quaternion Transform");
            }
        }

        // Verify PersonHeldProps.AssignForRig resolves hand_r/hand_l on ue5-core-82 and mixamorig:* on legacy rigs with 0 allocations.
        PersonRecord workerWithProp = roster.People.First(p => PersonHeldProps.SelectSpec(p) is not null);
        PersonHeldPropBinding? ue5Binding = PersonHeldProps.AssignForRig(workerWithProp, maleFig.Level.Rig);
        PersonHeldPropBinding? mixamoBinding = PersonHeldProps.AssignForRig(workerWithProp, rig: null);
        Check.That(ue5Binding is { } ub && (ub.JointName == PersonHeldProps.Ue5RightHandJoint || ub.JointName == PersonHeldProps.Ue5LeftHandJoint),
            $"ue5-core-82 held prop binds to canonical hand_r/hand_l (got {ue5Binding?.JointName})");
        Check.That(mixamoBinding is { } mb && (mb.JointName == PersonHeldProps.RightHandJoint || mb.JointName == PersonHeldProps.LeftHandJoint),
            $"legacy Mixamo-22 held prop binds to mixamorig hand joint (got {mixamoBinding?.JointName})");

        MotionBankHandFrame cachedRf = maleFig.Level.Rig.RightArm!.Value.HandFrame!.Value;
        PersonHeldPropSpec propSpec = PersonHeldProps.SelectSpec(workerWithProp)!.Value;
        _ = PersonHeldProps.ResolveBinding(propSpec, maleFig.Level.Rig);
        long allocBefore = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; i++)
        {
            _ = PersonHeldProps.TransformForGrip(HeldPropGripKind.RightTool, cachedRf);
            _ = PersonHeldProps.ResolveBinding(propSpec, maleFig.Level.Rig);
        }
        long allocAfter = GC.GetAllocatedBytesForCurrentThread();
        Check.Equal(0L, allocAfter - allocBefore,
            $"MotionBankHandFrame held prop transform derivation allocates 0 bytes (allocated {allocAfter - allocBefore})");
    });
});

Check.Section("Civilian MotionBank multi-part blending, PlantedLegs grounding, Footwork.Footsteps cadence, and zero NaN/explosions across routine states (#13421)", () =>
{
    Settlement village = Seated("Cedar Run", SettlementKind.Village, -90_000, 75_000, farmed: true);
    TownSite site = TownSite.For(village, towns, Flat)!;
    TownRoster roster = TownPopulation.Resolve(TestWorldSeed, site, towns, "valley:Cedar Run", culture, people);
    Vector3 origin = new((float)site.Frame.X, 0f, (float)site.Frame.Z);
    FittedFrame[] frames = FittedFrame.Read(content.ReadText(FittedWardrobe.Catalog), content.ReadText(FittedWardrobe.Bodies));
    Lazy<FittedFrame[]> lazyFrames = new(() => frames);

    PersonRecord resident = roster.People.First(p => p.AgeBand != PersonAgeBand.Child && PersonHeldProps.SelectSpec(p) is not null);
    TownAnchor anchor = new("test-anchor", TownAnchorKind.WorkPost, (origin.X, PadHeight, origin.Z), 0f, 0, 0, "workpost", null, false);

    using EngineTestHost host = EngineTestHost.Create(new EngineTestHostOptions { Content = files });
    List<Footfall> emittedFootfalls = [];
    SurfaceTag activeSurface = CivilianSurfaceTags.Stone;
    PeoplePresence? presence = null;
    Vector3 pos = new(origin.X, (float)PadHeight, origin.Z);
    float yaw = 0f;
    Vector3 playerWorld = pos + new Vector3(0.4f, 0f, 3.0f);

    try
    {
        host.Call(engine =>
        {
            presence = new PeoplePresence(
                engine,
                w => w - origin,
                people.Archetypes,
                people.Animations,
                deferredBodies: false,
                includeGarments: true,
                surfaceAt: (_, _) => activeSurface,
                onFootfall: (_, f) => emittedFootfalls.Add(f));
            presence.Fittings.Cast(roster, lazyFrames, reset: true);
            Check.That(presence.Fittings.Assigned.ContainsKey(resident.Id), "resident cast into fitted wardrobe");
        });

        void StepFrame(ActiveTownPersonSnapshot snap, double dt, bool hangProps = true)
        {
            host.Call(engine =>
            {
                presence!.Sync(site.Key, [snap], playerWorld);
                if (hangProps) presence.BeforeAppearanceSnapshot(drawn: true);
                AppearanceFact[] facts = presence.Facts(visible: true);
                engine.Graphics.PublishSnapshot(facts);
                presence.AfterAppearanceSnapshot(drawn: true, deltaSeconds: dt);
            });
        }

        void AssertFinitePoses(string stageLabel)
        {
            // Next host.Call evaluates the previously submitted SetLayers + SetPose + PlantedLegs IK + RigTwist solver.
            host.Call(engine =>
            {
                FittedFigure? fig = presence!.Fittings.FigureFor(resident.Id);
                Check.That(fig is not null, $"{stageLabel}: fitted figure present");
                Check.That(float.IsFinite(fig!.LastLowerMetres) && fig.LastLowerMetres >= -0.05f && fig.LastLowerMetres <= 0.35f,
                    $"{stageLabel}: PlantedLegs.Lower stays finite and bounded (got {fig.LastLowerMetres:F4})");
                ReadOnlySpan<AnimationInstance> insts = fig.Instances;
                Check.That(insts.Length == fig.Level.Parts.Count && insts.Length >= 3,
                    $"{stageLabel}: every multi-part instance exists (got {insts.Length}/{fig.Level.Parts.Count})");
                for (int p = 0; p < insts.Length; p++)
                {
                    AnimationJointPoseResult poseRes = engine.Animation.ReadJointPose(insts[p]);
                    ReadOnlySpan<JointPose> joints = poseRes.Joints.Span;
                    Check.That(joints.Length > 0, $"{stageLabel} part[{p}] returned non-empty joint pose");
                    for (int j = 0; j < joints.Length; j++)
                    {
                        Transform m = joints[j].Model;
                        Transform w = joints[j].World;
                        bool finite = float.IsFinite(m.Translation.X) && float.IsFinite(m.Translation.Y) && float.IsFinite(m.Translation.Z)
                            && float.IsFinite(m.Rotation.X) && float.IsFinite(m.Rotation.Y) && float.IsFinite(m.Rotation.Z) && float.IsFinite(m.Rotation.W)
                            && float.IsFinite(w.Translation.X) && float.IsFinite(w.Translation.Y) && float.IsFinite(w.Translation.Z);
                        Check.That(finite, $"{stageLabel} part[{p}] joint[{j}] pose must be finite");
                        Check.That(m.Translation.Length() < 4.0f,
                            $"{stageLabel} part[{p}] joint[{j}] model translation stayed within rig bounds (len={m.Translation.Length():F3})");
                    }
                }
            });
        }

        // 1. Walking across stone surface: advances PlantedLegs + Steps + Footwork.Footsteps with held prop attached.
        const double Dt = 1d / 30d;
        for (int i = 0; i < 60; i++)
        {
            pos += new Vector3(0f, 0f, (float)(1.3 * Dt));
            ActiveTownPersonSnapshot walkSnap = new(resident, TownPersonState.Walking, pos, yaw, 1.3f, "walk", "commute", anchor, anchor);
            StepFrame(walkSnap, Dt);
        }

        FittedFigure? fig = presence!.Fittings.FigureFor(resident.Id);
        Check.That(fig is not null, "fitted resident figure is active");
        Check.That(fig!.HeldProp is not null, "fitted resident carries held prop resolved via MotionBankHandFrame");
        Check.That(emittedFootfalls.Count >= 2, $"walking 2.6m emits multiple grounded footfalls (got {emittedFootfalls.Count})");
        Check.That(emittedFootfalls.All(f => f.Surface.Name == "stone" && f.Loudness > 0f && f.Carries > 0f),
            "stone walk footfalls carry stone SurfaceTag and positive loudness/carries");
        Check.That(emittedFootfalls.Any(f => f.Side == FootstepSide.Left) && emittedFootfalls.Any(f => f.Side == FootstepSide.Right),
            "grounded walking alternates left and right footfalls");
        float stoneLoudness = emittedFootfalls[^1].Loudness;
        AssertFinitePoses("walking-stone");

        // 2. Switch underfoot surface to snow and continue walking: surface-aware loudness drops cleanly.
        int beforeSnow = emittedFootfalls.Count;
        activeSurface = CivilianSurfaceTags.Snow;
        for (int i = 0; i < 45; i++)
        {
            pos += new Vector3(0f, 0f, (float)(1.3 * Dt));
            ActiveTownPersonSnapshot walkSnap = new(resident, TownPersonState.Walking, pos, yaw, 1.3f, "walk", "commute", anchor, anchor);
            StepFrame(walkSnap, Dt);
        }
        Check.That(emittedFootfalls.Count > beforeSnow, "walking on snow emits new footfalls");
        Footfall snowStep = emittedFootfalls[^1];
        Check.Equal("snow", snowStep.Surface.Name, "Footwork.Footsteps tracks live surface change to snow");
        Check.That(snowStep.Loudness < stoneLoudness,
            $"snow footfall loudness ({snowStep.Loudness:F3}) is quieter than stone ({stoneLoudness:F3})");

        // 3. Stop and settle: 0.1.139-dev brisk trailing-foot recovery returns resident cleanly to IsPlanted == true.
        for (int i = 0; i < 36; i++)
        {
            ActiveTownPersonSnapshot stopSnap = new(resident, TownPersonState.Anchored, pos, yaw, 0f, "default", "arrived", anchor, anchor);
            StepFrame(stopSnap, Dt);
        }
        Check.That(fig.Footwork!.IsPlanted, "brisk trailing-foot recovery settles stopped resident cleanly onto planted feet");

        // 4. World origin rebase via MoveOrigin emits zero phantom footfalls.
        int countBeforeRebase = emittedFootfalls.Count;
        presence.MoveOrigin(new Vector3(-64f, 0f, -64f));
        origin += new Vector3(64f, 0f, 64f);
        ActiveTownPersonSnapshot afterRebaseSnap = new(resident, TownPersonState.Anchored, pos, yaw, 0f, "default", "arrived", anchor, anchor);
        StepFrame(afterRebaseSnap, Dt);
        Check.Equal(countBeforeRebase, emittedFootfalls.Count, "MoveOrigin rebase emits zero phantom footfalls");

        // 5. Cycle through all civilian routine states (carrying, working, sheltering, conversing, greeting, flinching, fallen) with zero NaN/rig explosions.
        (string Label, ActiveTownPersonSnapshot Snap, CivilianMotionTestOverride? Override, string? ExpectedLayer)[] routineStates =
        [
            ("carrying", new(resident, TownPersonState.Anchored, pos, yaw, 0f, "default", "carry", anchor, anchor), new(CivilianMotionState.Carrying), "carry"),
            ("working", new(resident, TownPersonState.Anchored, pos, yaw, 0f, "work", "workpost", anchor, anchor), new(CivilianMotionState.Working), "work"),
            ("sheltering", new(resident, TownPersonState.Anchored, pos, yaw, 0f, "shelter", "rain-shelter", anchor, anchor), new(CivilianMotionState.Sheltering), "shelter"),
            ("conversing", new(resident, TownPersonState.Anchored, pos, yaw, 0f, "talk", "converse", anchor, anchor), new(CivilianMotionState.Conversing), "converse"),
            ("greeting", new(resident, TownPersonState.Anchored, pos, yaw, 0f, "default", "greet", anchor, anchor), new(CivilianMotionState.Greeting), "greet"),
            ("flinching", new(resident, TownPersonState.Anchored, pos, yaw, 0f, "work", "hit", anchor, anchor) { Flinch = 0.6f }, null, "flinch"),
            ("fallen", new(resident, TownPersonState.Down, pos, yaw, 0f, "default", "down", anchor, anchor) { Fallen = 0.85f }, null, null),
        ];

        foreach ((string label, ActiveTownPersonSnapshot stateSnap, CivilianMotionTestOverride? ov, string? expectedLayer) in routineStates)
        {
            presence.SetMotionTestOverride(resident.Id, ov);
            for (int tick = 0; tick < 6; tick++)
                StepFrame(stateSnap, Dt);

            Check.That(presence.TryGetDebugState(resident.Id, out PersonPresenceDebugState dbg) && dbg.Ready && dbg.MotionBankBacked && dbg.TwistCount == 16,
                $"{label}: debug state reports ready MotionBank body with 16 twists ({dbg.DescribeClip()})");
            if (expectedLayer is not null)
                Check.Equal(expectedLayer, dbg.ActiveLayer, $"{label}: multi-part upper-body/overlay layer '{expectedLayer}' is active");
            AssertFinitePoses(label);
        }

        // Recover from fallen back to standing idle cleanly.
        presence.SetMotionTestOverride(resident.Id, null);
        for (int tick = 0; tick < 6; tick++)
            StepFrame(new(resident, TownPersonState.Anchored, pos, yaw, 0f, "default", "recovered", anchor, anchor), Dt);
        Check.That(fig.Footwork!.IsPlanted, "resident recovers from fallen back to grounded planted stance");
        AssertFinitePoses("recovered");

        // 6. R13421-3: craft.people.anim walking on a settled stationary resident drives Walk weight, advancing phase, and moving legs until cleared.
        for (int tick = 0; tick < 18; tick++)
            StepFrame(new(resident, TownPersonState.Anchored, pos, yaw, 0f, "default", "settled", anchor, anchor), Dt);
        Check.That(fig.Footwork!.IsPlanted && fig.Footwork.Walks < 0.05f,
            $"resident is settled before walking override (planted={fig.Footwork.IsPlanted}, walks={fig.Footwork.Walks:F3})");

        presence.SetMotionTestOverride(resident.Id, new CivilianMotionTestOverride(State: CivilianMotionState.Walking));
        Vector3 footEarly = Vector3.Zero;
        Vector3 footLater = Vector3.Zero;
        float walkPhaseEarly = 0f;
        float walkPhaseLater = 0f;
        uint footLeftIdx = 0;
        Check.That(fig.Level.TryJoint("foot_l", out footLeftIdx), "fitted rig resolves foot_l joint index");

        for (int tick = 0; tick < 12; tick++)
        {
            StepFrame(new(resident, TownPersonState.Anchored, pos, yaw, 0f, "default", "settled", anchor, anchor), Dt);
            if (tick == 2)
            {
                walkPhaseEarly = fig.ActiveWalkPhase;
                host.Call(engine => footEarly = engine.Animation.ReadJointPose(fig.Instances[0]).Joints.Span[(int)footLeftIdx].Model.Translation);
            }
            else if (tick == 10)
            {
                walkPhaseLater = fig.ActiveWalkPhase;
                host.Call(engine => footLater = engine.Animation.ReadJointPose(fig.Instances[0]).Joints.Span[(int)footLeftIdx].Model.Translation);
            }
        }
        Check.That(presence.TryGetDebugState(resident.Id, out PersonPresenceDebugState walkOvDbg) && walkOvDbg.Clip == "Walk",
            $"walking override on settled resident reports Clip=Walk (got {walkOvDbg.Clip})");
        Check.That(fig.ActiveWalkWeight > 0.9f,
            $"walking override on settled resident drives full Walk weight independently of live movement (got {fig.ActiveWalkWeight:F3})");
        Check.That(MathF.Abs(walkPhaseLater - walkPhaseEarly) > 0.05f,
            $"walking override advances walk phase across ticks ({walkPhaseEarly:F3} -> {walkPhaseLater:F3})");
        Check.That(Vector3.Distance(footEarly, footLater) > 0.05f,
            $"walking override moves evaluated foot_l pose on stationary resident (delta={Vector3.Distance(footEarly, footLater):F4}m)");

        // Clear walking override: returns cleanly to Standing-Idle and planted stance.
        presence.SetMotionTestOverride(resident.Id, null);
        for (int tick = 0; tick < 4; tick++)
            StepFrame(new(resident, TownPersonState.Anchored, pos, yaw, 0f, "default", "settled", anchor, anchor), Dt);
        Check.That(presence.TryGetDebugState(resident.Id, out PersonPresenceDebugState clearedIdleDbg)
            && clearedIdleDbg.Clip == "Standing-Idle" && fig.ActiveWalkWeight < 0.05f && fig.Footwork.IsPlanted,
            $"clearing walking override returns stationary resident to Standing-Idle & planted stance (clip={clearedIdleDbg.Clip}, w={fig.ActiveWalkWeight:F3})");

        // 7. R13421-3: craft.people.anim idle on an actively moving walker suppresses Walk until cleared.
        for (int tick = 0; tick < 24; tick++)
        {
            pos += new Vector3(0f, 0f, (float)(1.3 * Dt));
            StepFrame(new(resident, TownPersonState.Walking, pos, yaw, 1.3f, "walk", "commute", anchor, anchor), Dt);
        }
        Check.That(presence.TryGetDebugState(resident.Id, out PersonPresenceDebugState liveWalkDbg) && fig.ActiveWalkWeight > 0.5f && liveWalkDbg.Clip == "Walk",
            $"walker is actively walking before idle override (clip={liveWalkDbg.Clip}, w={fig.ActiveWalkWeight:F3})");

        presence.SetMotionTestOverride(resident.Id, new CivilianMotionTestOverride(State: CivilianMotionState.Idle));
        for (int tick = 0; tick < 8; tick++)
        {
            pos += new Vector3(0f, 0f, (float)(1.3 * Dt));
            StepFrame(new(resident, TownPersonState.Walking, pos, yaw, 1.3f, "walk", "commute", anchor, anchor), Dt);
        }
        Check.That(presence.TryGetDebugState(resident.Id, out PersonPresenceDebugState idleOvDbg)
            && idleOvDbg.Clip == "Standing-Idle" && idleOvDbg.ActiveLayer is null && fig.ActiveWalkWeight == 0f,
            $"idle override on moving walker suppresses Walk & upper layers (clip={idleOvDbg.Clip}, layer={idleOvDbg.ActiveLayer}, w={fig.ActiveWalkWeight:F3})");

        // Clear idle override while still walking: resumes live Walk + carry layer immediately.
        presence.SetMotionTestOverride(resident.Id, null);
        for (int tick = 0; tick < 8; tick++)
        {
            pos += new Vector3(0f, 0f, (float)(1.3 * Dt));
            StepFrame(new(resident, TownPersonState.Walking, pos, yaw, 1.3f, "walk", "commute", anchor, anchor), Dt);
        }
        Check.That(presence.TryGetDebugState(resident.Id, out PersonPresenceDebugState resumedWalkDbg)
            && resumedWalkDbg.Clip == "Walk" && resumedWalkDbg.ActiveLayer == "carry" && fig.ActiveWalkWeight > 0.25f,
            $"clearing idle override on moving prop holder resumes Walk+carry (clip={resumedWalkDbg.Clip}, layer={resumedWalkDbg.ActiveLayer}, w={fig.ActiveWalkWeight:F3})");
    }
    finally
    {
        if (presence is not null)
        {
            host.Call(engine =>
            {
                presence.ReleaseTown();
                engine.Graphics.PublishSnapshot(ReadOnlySpan<AppearanceFact>.Empty);
                presence.AfterAppearanceSnapshot(drawn: false);
                presence.Dispose();
            });
        }
    }
});

Check.Section("Fitted multipart blending, distinct carry/work/shelter/greet/converse poses, and PlantedLegs foot IK grounding fail if bypassed (#13421 R13421-1, R13421-4)", () =>
{
    FittedFrame[] frames = FittedFrame.Read(content.ReadText(FittedWardrobe.Catalog), content.ReadText(FittedWardrobe.Bodies));
    FittedFrame maleFrame = frames.Single(f => f.Id == "m_med_nrw");
    FittedLook maleLook = maleFrame.Resolve(42UL, "abel", "butcher", maleFrame.Outfits.First(o => o.Id == "butcher").Dyes[0].Id, "seed")
        ?? throw new InvalidOperationException("Failed to resolve male fitted look.");

    Settlement village = Seated("Cedar Run", SettlementKind.Village, -90_000, 75_000, farmed: true);
    TownSite site = TownSite.For(village, towns, Flat)!;
    TownRoster roster = TownPopulation.Resolve(TestWorldSeed, site, towns, "valley:Cedar Run", culture, people);
    PersonRecord rightPropPerson = roster.People.First(p => PersonHeldProps.SelectSpec(p) is { Grip: HeldPropGripKind.RightTool or HeldPropGripKind.RightStaff });
    PersonRecord leftPropPerson = roster.People.First(p => PersonHeldProps.SelectSpec(p) is { Grip: HeldPropGripKind.LeftUtility });
    PersonRecord childPerson = roster.People.First(p => p.AgeBand == PersonAgeBand.Child);
    FittedLook childLook = FittedFrame.ForResident(frames, childPerson)
        ?? throw new InvalidOperationException("Failed to resolve child fitted look.");

    TownAnchor anchor = new("pose-anchor", TownAnchorKind.WorkPost, (0d, 0d, 0d), 0f, 0, 0, "workpost", null, false);
    const double Dt = 1d / 30d;
    string[] armJointNames = ["upperarm_r", "lowerarm_r", "hand_r", "upperarm_l", "lowerarm_l", "hand_l"];
    string[] legJointNames = ["thigh_l", "calf_l", "foot_l", "thigh_r", "calf_r", "foot_r"];

    using EngineTestHost host = EngineTestHost.Create(new EngineTestHostOptions { Content = files });
    FittedWardrobe? wardrobe = null;
    FittedFigure? baseFig = null;
    FittedFigure? converseFig = null;
    FittedFigure? carryRightFig = null;
    FittedFigure? carryLeftFig = null;
    FittedFigure? noIkFig = null;
    FittedFigure? childFig = null;
    FittedFigure? routineFig = null;

    static Dictionary<string, JointPose> SamplePart(IEngineContext eng, FittedFigure f, int partIdx)
    {
        AnimationJointPoseResult pose = eng.Animation.ReadJointPose(f.Instances[partIdx]);
        ReadOnlySpan<AnimationJointInfo> info = f.Level.Parts[partIdx].Joints.Span;
        ReadOnlySpan<JointPose> joints = pose.Joints.Span;
        Dictionary<string, JointPose> map = new(info.Length, StringComparer.Ordinal);
        for (int i = 0; i < info.Length && i < joints.Length; i++)
            map[info[i].Id] = joints[i];
        return map;
    }

    static float MaxModelDelta(Dictionary<string, JointPose> a, Dictionary<string, JointPose> b, string[] names)
    {
        float max = 0f;
        foreach (string name in names)
        {
            if (a.TryGetValue(name, out JointPose pa) && b.TryGetValue(name, out JointPose pb))
                max = MathF.Max(max, Vector3.Distance(pa.Model.Translation, pb.Model.Translation));
        }
        return max;
    }

    try
    {
        uint walkClipIdx = 0u;
        uint idleClipIdx = 0u;
        float restBallY = 0f;

        host.Call(engine =>
        {
            wardrobe = new FittedWardrobe(engine);
            baseFig = wardrobe.Dress(maleLook, portrait: false, ProductIds.FittedResidentBase + 100UL, person: null);
            converseFig = wardrobe.Dress(maleLook, portrait: false, ProductIds.FittedResidentBase + 120UL, person: null);
            carryRightFig = wardrobe.Dress(maleLook, portrait: false, ProductIds.FittedResidentBase + 140UL, person: rightPropPerson);
            carryLeftFig = wardrobe.Dress(maleLook, portrait: false, ProductIds.FittedResidentBase + 160UL, person: leftPropPerson);
            noIkFig = wardrobe.Dress(maleLook, portrait: false, ProductIds.FittedResidentBase + 180UL, person: null);
            childFig = wardrobe.Dress(childLook, portrait: false, ProductIds.FittedResidentBase + 200UL, person: childPerson);
            routineFig = wardrobe.Dress(maleLook, portrait: false, ProductIds.FittedResidentBase + 220UL, person: rightPropPerson);

            walkClipIdx = baseFig.Level.TryGetClip("Walk", out MotionBankLoadedClip wc) ? wc.ClipIndex : 0u;
            idleClipIdx = baseFig.Level.TryGetClip("Standing-Idle", out MotionBankLoadedClip ic) ? ic.ClipIndex : 0u;

            JointPose[] restPoses = new JointPose[baseFig.Level.Joints.Length];
            _ = engine.Animation.SampleModelJointPose(
                AnimationModelPoseSampleRequest.OfClip(baseFig.Level.Mesh, "Standing-Idle", 0f, new Transform(Vector3.Zero, Quaternion.Identity, Vector3.One), true),
                restPoses);
            uint ballLJoint = baseFig.Level.TryJoint("ball_l", out uint bl) ? bl : 0u;
            uint ballRJoint = baseFig.Level.TryJoint("ball_r", out uint br) ? br : 0u;
            restBallY = 0.5f * (restPoses[ballLJoint].Model.Translation.Y + restPoses[ballRJoint].Model.Translation.Y) * maleLook.Body.Scale;
        });

        // --- A. Walk baseFig, converseFig, carryRightFig, carryLeftFig, and noIkFig identically along +Z ---
        Vector3 walkPos = Vector3.Zero;
        float walkYaw = 0f;
        Quaternion walkRot = Quaternion.Identity;
        Vector3 scale = new(maleLook.Body.Scale);

        FittedFigure[] allWalkFigs = [baseFig!, converseFig!, carryRightFig!, carryLeftFig!, noIkFig!];
        float maxIkAnkleErr = 0f;
        float maxNoIkAnkleErr = 0f;
        float maxIkVsNoIkFootDiff = 0f;
        float maxBallGroundYErr = 0f;
        float maxFlatStanceSkate = 0f;
        float maxRootAdvanceDuringFlatStance = 0f;
        int stanceSamples = 0;
        int flatStanceSamples = 0;
        Vector3? prevFlatFootWorld = null;
        Vector3? prevFlatRootWorld = null;
        int prevFlatSide = -1;
        Foot? pendingStanceFoot = null;
        Vector3 pendingAnkleTargetWorld = Vector3.Zero;
        Vector3 pendingRootWorld = Vector3.Zero;
        int pendingStanceSide = -1;
        TwoBoneIk[] probeIk = new TwoBoneIk[PlantedLegs.Chains];
        JointOverride[] probeTurns = new JointOverride[PlantedLegs.Turns];

        for (int step = 0; step < 54; step++)
        {
            walkPos += new Vector3(0f, 0f, (float)(1.3 * Dt));
            Transform tf = new(walkPos, walkRot, scale);
            ActiveTownPersonSnapshot plainWalk = new(rightPropPerson, TownPersonState.Walking, walkPos, walkYaw, 1.3f, "walk", "commute", anchor, anchor);
            ActiveTownPersonSnapshot leftWalk = new(leftPropPerson, TownPersonState.Walking, walkPos, walkYaw, 1.3f, "walk", "commute", anchor, anchor);

            host.Call(engine =>
            {
                // First evaluate the previous tick's submitted poses!
                if (pendingStanceFoot is Foot prevFoot && pendingStanceSide >= 0)
                {
                    string footName = pendingStanceSide == 0 ? "foot_l" : "foot_r";
                    string ballName = pendingStanceSide == 0 ? "ball_l" : "ball_r";
                    Dictionary<string, JointPose> ikHead = SamplePart(engine, baseFig!, 0);
                    Dictionary<string, JointPose> noIkHead = SamplePart(engine, noIkFig!, 0);

                    Vector3 ikAnkleWorld = ikHead[footName].World.Translation;
                    Vector3 noIkAnkleWorld = noIkHead[footName].World.Translation;
                    Vector3 ikBallWorld = ikHead[ballName].World.Translation;

                    float ikErr = Vector3.Distance(ikAnkleWorld, pendingAnkleTargetWorld);
                    float noIkErr = Vector3.Distance(noIkAnkleWorld, pendingAnkleTargetWorld);

                    maxIkAnkleErr = MathF.Max(maxIkAnkleErr, ikErr);
                    maxNoIkAnkleErr = MathF.Max(maxNoIkAnkleErr, noIkErr);
                    maxIkVsNoIkFootDiff = MathF.Max(maxIkVsNoIkFootDiff, Vector3.Distance(ikAnkleWorld, noIkAnkleWorld));
                    stanceSamples++;

                    if (MathF.Abs(prevFoot.Roll) <= 0.02f)
                    {
                        flatStanceSamples++;
                        maxBallGroundYErr = MathF.Max(maxBallGroundYErr, MathF.Abs(ikBallWorld.Y - (prevFoot.Sole.At.Y + restBallY)));
                        if (prevFlatSide == pendingStanceSide && prevFlatFootWorld is Vector3 prevF && prevFlatRootWorld is Vector3 prevR)
                        {
                            float skate = Vector2.Distance(new(ikAnkleWorld.X, ikAnkleWorld.Z), new(prevF.X, prevF.Z));
                            float rootAdv = Vector2.Distance(new(pendingRootWorld.X, pendingRootWorld.Z), new(prevR.X, prevR.Z));
                            maxFlatStanceSkate = MathF.Max(maxFlatStanceSkate, skate);
                            maxRootAdvanceDuringFlatStance = MathF.Max(maxRootAdvanceDuringFlatStance, rootAdv);
                        }
                        prevFlatSide = pendingStanceSide;
                        prevFlatFootWorld = ikAnkleWorld;
                        prevFlatRootWorld = pendingRootWorld;
                    }
                    else if (prevFlatSide == pendingStanceSide)
                    {
                        prevFlatSide = -1;
                        prevFlatFootWorld = null;
                        prevFlatRootWorld = null;
                    }
                }

                for (int f = 0; f < allWalkFigs.Length; f++)
                    allWalkFigs[f].UpdateGroundPlacement(tf, walkYaw, (float)Dt, fallen: false, strideSpeed: 1.3f);

                List<AppearanceFact> facts = [];
                for (int f = 0; f < allWalkFigs.Length; f++)
                    facts.AddRange(allWalkFigs[f].Facts(tf));
                engine.Graphics.PublishSnapshot(facts.ToArray());

                baseFig!.Animate(Dt, walking: true, talking: false, fallen: null, flinch: 0f, snapshot: plainWalk);
                converseFig!.Animate(Dt, walking: true, talking: true, fallen: null, flinch: 0f, snapshot: plainWalk);
                carryRightFig!.Animate(Dt, walking: true, talking: false, fallen: null, flinch: 0f, snapshot: plainWalk);
                carryLeftFig!.Animate(Dt, walking: true, talking: false, fallen: null, flinch: 0f, snapshot: leftWalk);

                // Drive noIkFig with identical SetLayers & placement, but ZERO TwoBoneIk chains and ZERO JointOverrides!
                noIkFig!.Animate(Dt, walking: true, talking: false, fallen: null, flinch: 0f, snapshot: plainWalk);
                AnimationClipLayer[] rawLayers =
                [
                    new AnimationClipLayer(idleClipIdx, 0f, Normalized: true, Weight: 1f, Additive: false, ReferenceTime: 0f, JointWeightsStart: 0U, JointWeightsLen: 0U),
                    new AnimationClipLayer(walkClipIdx, noIkFig.ActiveWalkPhase, Normalized: true, Weight: noIkFig.ActiveWalkWeight, Additive: false, ReferenceTime: 0f, JointWeightsStart: 0U, JointWeightsLen: 0U),
                ];
                noIkFig.Level.SetLayers(engine.Animation, noIkFig.Instances, rawLayers, ReadOnlyMemory<AnimationJointWeight>.Empty, wardrobe!.Scratch);
                noIkFig.Level.SetPose(engine.Animation, noIkFig.Instances, ReadOnlyMemory<TwoBoneIk>.Empty, ReadOnlyMemory<JointOverride>.Empty, noIkFig.Twists.ToArray(), wardrobe.Scratch);

                pendingStanceFoot = null;
                pendingStanceSide = -1;
                if (step >= 20)
                {
                    Steps st = baseFig.Footwork!.Steps;
                    Transform placed = baseFig.GroundedPlacement;
                    OfFeet<Vector3> hips = HipsInClip.Mix(
                        baseFig.MotionProfile!.StandHips.At(0f),
                        baseFig.MotionProfile.WalkHips.At(st.Phase),
                        st.Walks);
                    _ = baseFig.MotionProfile.Legs.Pose(st, placed, hips, weight: 1f, probeIk, probeTurns, out int probeCount);

                    for (int side = 0; side < 2 && side < probeCount; side++)
                    {
                        Foot foot = st.Of(side);
                        if (foot.Down && foot.Lift <= 0.005f)
                        {
                            TwoBoneIk chain = probeIk[side];
                            Vector3 targetWorld = chain.Space == PoseSpace.World
                                ? chain.Target
                                : placed.Translation + Vector3.Transform(chain.Target * placed.Scale, placed.Rotation);
                            pendingStanceFoot = foot;
                            pendingStanceSide = side;
                            pendingAnkleTargetWorld = targetWorld;
                            pendingRootWorld = placed.Translation;
                            break;
                        }
                    }
                }
            });
        }

        // Verify R13421-4 PlantedLegs foot IK grounding through stance (fails if IK chains are omitted!).
        Check.That(stanceSamples >= 10 && flatStanceSamples >= 4,
            $"captured planted-foot stance samples (total={stanceSamples}, flat={flatStanceSamples})");
        Check.That(maxIkAnkleErr < 0.025f,
            $"PlantedLegs IK pins planted ankle tightly to its exact IK ground target (max err={maxIkAnkleErr:F4}m)");
        Check.That(maxBallGroundYErr < 0.03f,
            $"PlantedLegs IK keeps planted ball on ground plane through stance (max Y err={maxBallGroundYErr:F4}m)");
        Check.That(maxFlatStanceSkate < 0.015f && maxRootAdvanceDuringFlatStance > 0.03f,
            $"PlantedLegs IK pins planted foot in XZ during flat stance (skate={maxFlatStanceSkate:F4}m vs rootAdvance={maxRootAdvanceDuringFlatStance:F4}m)");
        Check.That(maxNoIkAnkleErr > maxIkAnkleErr + 0.04f && maxIkVsNoIkFootDiff > 0.04f,
            $"zero-IK control deviates significantly from ground target vs PlantedLegs (ikErr={maxIkAnkleErr:F4}m, noIkErr={maxNoIkAnkleErr:F4}m, diff={maxIkVsNoIkFootDiff:F4}m)");

        // Verify R13421-4 Multipart SetLayers upper-body blending vs matched base-only Walk across parts (fails if SetLayers upper layer is omitted!).
        Dictionary<string, JointPose> baseP0 = [], baseP1 = [], convP0 = [], convP1 = [];
        Dictionary<string, JointPose> carryRP0 = [], carryRP1 = [], carryLP0 = [], carryLP1 = [];
        host.Call(engine =>
        {
            baseP0 = SamplePart(engine, baseFig!, 0);
            baseP1 = SamplePart(engine, baseFig!, 1);
            convP0 = SamplePart(engine, converseFig!, 0);
            convP1 = SamplePart(engine, converseFig!, 1);
            carryRP0 = SamplePart(engine, carryRightFig!, 0);
            carryRP1 = SamplePart(engine, carryRightFig!, 1);
            carryLP0 = SamplePart(engine, carryLeftFig!, 0);
            carryLP1 = SamplePart(engine, carryLeftFig!, 1);
        });

        float convArmDeltaP0 = MaxModelDelta(baseP0, convP0, armJointNames);
        float convArmDeltaP1 = MaxModelDelta(baseP1, convP1, armJointNames);
        float convLegDeltaP0 = MaxModelDelta(baseP0, convP0, legJointNames);
        float convPartSync = Vector3.Distance(convP0["hand_r"].Model.Translation, convP1["hand_r"].Model.Translation);

        Check.That(convArmDeltaP0 > 0.03f && convArmDeltaP1 > 0.03f,
            $"SetLayers upper-body converse blend moves arms across BOTH part[0] ({convArmDeltaP0:F4}m) and part[1] ({convArmDeltaP1:F4}m) vs base-only Walk");
        Check.That(convLegDeltaP0 < 0.005f,
            $"SetLayers upper-body converse blend leaves lower-body Walk locomotion intact (legDelta={convLegDeltaP0:F4}m)");
        Check.That(convPartSync < 0.005f,
            $"multipart converse arm pose stays locked in sync across head and outfit parts (diff={convPartSync:F5}m)");

        // Verify R13421-1 Carry layered over locomotion for BOTH right-handed and left-handed prop holders across parts!
        Check.Equal("Walk", carryRightFig!.Motion.Clip, "walking right-prop carrier plays Walk locomotion");
        Check.Equal("carry", carryRightFig.Motion.ActiveLayer, "walking right-prop carrier activates carry layer");
        Check.Equal("Walk", carryLeftFig!.Motion.Clip, "walking left-prop carrier plays Walk locomotion");
        Check.Equal("carry", carryLeftFig.Motion.ActiveLayer, "walking left-prop carrier activates carry layer");

        float carryRHandP0 = Vector3.Distance(baseP0["hand_r"].Model.Translation, carryRP0["hand_r"].Model.Translation);
        float carryRHandP1 = Vector3.Distance(baseP1["hand_r"].Model.Translation, carryRP1["hand_r"].Model.Translation);
        float carryRLegDelta = MaxModelDelta(baseP0, carryRP0, legJointNames);
        float carryRPartSync = Vector3.Distance(carryRP0["hand_r"].Model.Translation, carryRP1["hand_r"].Model.Translation);
        Check.That(carryRHandP0 > 0.08f && carryRHandP1 > 0.08f,
            $"walking right-prop carry moves hand_r across BOTH part[0] ({carryRHandP0:F4}m) and part[1] ({carryRHandP1:F4}m) vs plain Walk");
        Check.That(carryRLegDelta < 0.005f && carryRPartSync < 0.005f,
            $"walking right-prop carry preserves legs ({carryRLegDelta:F4}m) and part sync ({carryRPartSync:F5}m)");

        float carryLHandP0 = Vector3.Distance(baseP0["hand_l"].Model.Translation, carryLP0["hand_l"].Model.Translation);
        float carryLHandP1 = Vector3.Distance(baseP1["hand_l"].Model.Translation, carryLP1["hand_l"].Model.Translation);
        Check.That(carryLHandP0 > 0.08f && carryLHandP1 > 0.08f,
            $"walking left-prop carry moves hand_l across BOTH part[0] ({carryLHandP0:F4}m) and part[1] ({carryLHandP1:F4}m) vs plain Walk");

        // --- B. Pairwise distinctness of stationary routine states (idle, carry, work, converse, greet, shelter) + work motion progression ---
        Dictionary<string, (Dictionary<string, JointPose> P0, Dictionary<string, JointPose> P1)> EvalState(
            FittedFigure fig,
            CivilianMotionState st,
            int ticks = 8)
        {
            Transform idleTf = new(Vector3.Zero, Quaternion.Identity, new Vector3(fig.Look.Body.Scale));
            ActiveTownPersonSnapshot snap = new(rightPropPerson, TownPersonState.Anchored, Vector3.Zero, 0f, 0f, "default", "routine", anchor, anchor);
            CivilianMotionTestOverride ov = new(State: st);
            Dictionary<string, (Dictionary<string, JointPose> P0, Dictionary<string, JointPose> P1)> snaps = [];
            for (int t = 0; t < ticks; t++)
            {
                host.Call(engine =>
                {
                    fig.UpdateGroundPlacement(idleTf, 0f, (float)Dt, fallen: false, strideSpeed: 0f);
                    engine.Graphics.PublishSnapshot(fig.Facts(idleTf));
                    fig.Animate(Dt, walking: false, talking: false, fallen: null, flinch: 0f, snapshot: snap, testOverride: ov);
                });
                if (t == 2)
                {
                    host.Call(engine => snaps["early"] = (SamplePart(engine, fig, 0), SamplePart(engine, fig, 1)));
                }
                if (t == ticks - 1)
                {
                    host.Call(engine => snaps["late"] = (SamplePart(engine, fig, 0), SamplePart(engine, fig, 1)));
                }
            }
            return snaps;
        }

        var idlePose = EvalState(routineFig!, CivilianMotionState.Idle)["late"];
        var carryPose = EvalState(routineFig!, CivilianMotionState.Carrying)["late"];
        var workRun = EvalState(routineFig!, CivilianMotionState.Working, ticks: 12);
        var workPose = workRun["late"];
        var conversePose = EvalState(routineFig!, CivilianMotionState.Conversing)["late"];
        var greetPose = EvalState(routineFig!, CivilianMotionState.Greeting)["late"];
        var shelterPose = EvalState(routineFig!, CivilianMotionState.Sheltering)["late"];

        void AssertDistinct(
            string labelA,
            (Dictionary<string, JointPose> P0, Dictionary<string, JointPose> P1) a,
            string labelB,
            (Dictionary<string, JointPose> P0, Dictionary<string, JointPose> P1) b,
            float minDelta = 0.05f)
        {
            float d0 = MaxModelDelta(a.P0, b.P0, armJointNames);
            float d1 = MaxModelDelta(a.P1, b.P1, armJointNames);
            Check.That(d0 > minDelta && d1 > minDelta,
                $"{labelA} vs {labelB} produce distinct arm poses across part[0] ({d0:F4}m) and part[1] ({d1:F4}m)");
        }

        AssertDistinct("carry", carryPose, "idle", idlePose, 0.08f);
        AssertDistinct("work", workPose, "idle", idlePose, 0.08f);
        AssertDistinct("work", workPose, "converse", conversePose, 0.05f);
        AssertDistinct("work", workPose, "carry", carryPose, 0.05f);
        AssertDistinct("carry", carryPose, "converse", conversePose, 0.05f);
        AssertDistinct("greet", greetPose, "converse", conversePose, 0.08f);
        AssertDistinct("shelter", shelterPose, "idle", idlePose, 0.05f);
        AssertDistinct("shelter", shelterPose, "carry", carryPose, 0.05f);
        AssertDistinct("shelter", shelterPose, "work", workPose, 0.05f);

        float workMotionProgress = MaxModelDelta(workRun["early"].P0, workRun["late"].P0, armJointNames);
        Check.That(workMotionProgress > 0.04f,
            $"work pose advances rhythmic arm motion across ticks (delta={workMotionProgress:F4}m)");

        // Verify child frame shoulder-relative IK scaling across routine states with zero NaN/overextension.
        var childIdle = EvalState(childFig!, CivilianMotionState.Idle)["late"];
        var childWork = EvalState(childFig!, CivilianMotionState.Working)["late"];
        var childShelter = EvalState(childFig!, CivilianMotionState.Sheltering)["late"];
        AssertDistinct("child-work", childWork, "child-idle", childIdle, 0.05f);
        AssertDistinct("child-shelter", childShelter, "child-idle", childIdle, 0.04f);
    }
    finally
    {
        host.Call(engine =>
        {
            engine.Graphics.PublishSnapshot(ReadOnlySpan<AppearanceFact>.Empty);
            routineFig?.Dispose();
            childFig?.Dispose();
            noIkFig?.Dispose();
            carryLeftFig?.Dispose();
            carryRightFig?.Dispose();
            converseFig?.Dispose();
            baseFig?.Dispose();
            wardrobe?.Dispose();
        });
    }
});

Check.Section("MotionSequence clip chaining, priority Flinch / Stagger->Fall HoldEnd interrupts, and CombatTiming drive real ue5-core-82 poses (#13441)", () =>
{
    FittedFrame[] frames = FittedFrame.Read(content.ReadText(FittedWardrobe.Catalog), content.ReadText(FittedWardrobe.Bodies));
    FittedFrame maleFrame = frames.Single(f => f.Id == "m_med_nrw");
    FittedLook maleLook = maleFrame.Resolve(42UL, "abel", "butcher", maleFrame.Outfits.First(o => o.Id == "butcher").Dyes[0].Id, "seed")
        ?? throw new InvalidOperationException("Failed to resolve male fitted look.");

    Settlement village = Seated("Cedar Run", SettlementKind.Village, -90_000, 75_000, farmed: true);
    TownSite site = TownSite.For(village, towns, Flat)!;
    TownRoster roster = TownPopulation.Resolve(TestWorldSeed, site, towns, "valley:Cedar Run", culture, people);
    PersonRecord resident = roster.People.First(p => p.AgeBand != PersonAgeBand.Child && PersonHeldProps.SelectSpec(p) is { Grip: HeldPropGripKind.RightTool or HeldPropGripKind.RightStaff });
    TownAnchor anchor = new("seq-anchor", TownAnchorKind.WorkPost, (0d, 0d, 0d), 0f, 0, 0, "workpost", null, false);
    const double Dt = 1d / 30d;
    string[] upperJointNames = ["pelvis", "spine_02", "head", "upperarm_r", "hand_r", "upperarm_l", "hand_l"];

    static Dictionary<string, JointPose> SamplePart(IEngineContext eng, FittedFigure f, int partIdx)
    {
        AnimationJointPoseResult pose = eng.Animation.ReadJointPose(f.Instances[partIdx]);
        ReadOnlySpan<AnimationJointInfo> info = f.Level.Parts[partIdx].Joints.Span;
        ReadOnlySpan<JointPose> joints = pose.Joints.Span;
        Dictionary<string, JointPose> map = new(info.Length, StringComparer.Ordinal);
        for (int i = 0; i < info.Length && i < joints.Length; i++)
            map[info[i].Id] = joints[i];
        return map;
    }

    static float MaxDelta(Dictionary<string, JointPose> a, Dictionary<string, JointPose> b, string[] names)
    {
        float max = 0f;
        foreach (string name in names)
        {
            if (a.TryGetValue(name, out JointPose pa) && b.TryGetValue(name, out JointPose pb))
                max = MathF.Max(max, Vector3.Distance(pa.Model.Translation, pb.Model.Translation));
        }
        return max;
    }

    using EngineTestHost host = EngineTestHost.Create(new EngineTestHostOptions { Content = files });
    FittedWardrobe? wardrobe = null;
    FittedFigure? controlFig = null;
    FittedFigure? reactFig = null;

    try
    {
        host.Call(engine =>
        {
            wardrobe = new FittedWardrobe(engine);
            controlFig = wardrobe.Dress(maleLook, portrait: false, ProductIds.FittedResidentBase + 300UL, person: resident);
            reactFig = wardrobe.Dress(maleLook, portrait: false, ProductIds.FittedResidentBase + 320UL, person: resident);
            Check.That(controlFig.MotionProfile is not null && controlFig.MotionProfile.StaggerFallChain.Length == 2,
                "FittedFrameMotionProfile caches 2-step Stagger -> Fall HoldEnd ClipStep chain");
            Check.That(controlFig.MotionProfile!.StaggerFallChain[1].HoldEnd,
                "Stagger -> Fall chain final step sets HoldEnd = true");
            Check.That(controlFig.Sequence.HasSequence && !controlFig.Sequence.IsInterrupted,
                "FittedFigure initializes reusable MotionSequence on base chain");
        });

        Transform originTf = new(Vector3.Zero, Quaternion.Identity, new Vector3(maleLook.Body.Scale));
        ActiveTownPersonSnapshot idleSnap = new(resident, TownPersonState.Anchored, Vector3.Zero, 0f, 0f, "default", "idle", anchor, anchor);

        void StepBoth(ActiveTownPersonSnapshot reactSnap, CivilianMotionTestOverride? reactOverride = null)
        {
            host.Call(engine =>
            {
                controlFig!.UpdateGroundPlacement(originTf, 0f, (float)Dt, fallen: false, strideSpeed: 0f);
                reactFig!.UpdateGroundPlacement(originTf, 0f, (float)Dt, fallen: reactSnap.State is TownPersonState.Down or TownPersonState.Rising, strideSpeed: 0f);
                List<AppearanceFact> facts = [.. controlFig.Facts(originTf), .. reactFig.Facts(originTf)];
                engine.Graphics.PublishSnapshot(facts.ToArray());
                controlFig.Animate(Dt, walking: false, talking: false, fallen: null, flinch: 0f, snapshot: idleSnap);
                reactFig.Animate(Dt, walking: false, talking: false, fallen: reactSnap.State == TownPersonState.Down ? reactSnap.Fallen : null, flinch: reactSnap.Flinch, snapshot: reactSnap, testOverride: reactOverride);
            });
        }

        // Warm up both figures in Standing-Idle.
        for (int i = 0; i < 6; i++)
            StepBoth(idleSnap);

        // 1. Priority Flinch interrupt (resumeBase: true) drives real evaluated joint recoil across BOTH parts, then resumes Standing-Idle.
        reactFig!.NotifyHit(new Vector3(1f, 0f, 0f), wentDown: false);
        Check.That(reactFig.Sequence.IsInterrupted, "NotifyHit(wentDown: false) immediately interrupts MotionSequence");

        float peakFlinchDeltaP0 = 0f;
        float peakFlinchDeltaP1 = 0f;
        bool sawFlinchClip = false;
        bool resumedBase = false;
        for (int tick = 0; tick < 90; tick++)
        {
            StepBoth(idleSnap);
            if (reactFig.Sequence.IsInterrupted && reactFig.LastMotionFrame.Clip == "flinch")
                sawFlinchClip = true;

            host.Call(engine =>
            {
                Dictionary<string, JointPose> c0 = SamplePart(engine, controlFig!, 0);
                Dictionary<string, JointPose> c1 = SamplePart(engine, controlFig!, 1);
                Dictionary<string, JointPose> r0 = SamplePart(engine, reactFig!, 0);
                Dictionary<string, JointPose> r1 = SamplePart(engine, reactFig!, 1);
                peakFlinchDeltaP0 = MathF.Max(peakFlinchDeltaP0, MaxDelta(c0, r0, upperJointNames));
                peakFlinchDeltaP1 = MathF.Max(peakFlinchDeltaP1, MaxDelta(c1, r1, upperJointNames));
            });

            if (sawFlinchClip && !reactFig.Sequence.IsInterrupted && reactFig.LastMotionFrame.Clip == "Standing-Idle")
            {
                resumedBase = true;
                break;
            }
        }

        Check.That(sawFlinchClip, "MotionSequence Flinch interrupt played flinch clip");
        Check.That(peakFlinchDeltaP0 > 0.03f && peakFlinchDeltaP1 > 0.03f,
            $"MotionSequence Flinch interrupt visibly moves evaluated skeleton poses across BOTH part[0] ({peakFlinchDeltaP0:F4}m) and part[1] ({peakFlinchDeltaP1:F4}m) vs standing control");
        Check.That(resumedBase, "MotionSequence Flinch interrupt automatically resumed base Standing-Idle chain on completion");

        // 2. Priority Stagger -> Fall 2-step clip chain with HoldEnd = true (fails if chaining or HoldEnd is bypassed!).
        reactFig.NotifyHit(new Vector3(0f, 0f, -1f), wentDown: true);
        ActiveTownPersonSnapshot downSnap = new(resident, TownPersonState.Down, Vector3.Zero, 0f, 0f, "down", "hurt", anchor, anchor) { Fallen = 0f };
        bool sawStep0Flinch = false;
        bool sawStep1Fall = false;
        bool reachedHoldEnd = false;

        for (int tick = 0; tick < 180; tick++)
        {
            StepBoth(downSnap);
            if (reactFig.Sequence.IsInterrupted && reactFig.Sequence.StepIndex == 0 && reactFig.LastMotionFrame.Clip == "flinch")
                sawStep0Flinch = true;
            if (reactFig.Sequence.IsInterrupted && reactFig.Sequence.StepIndex == 1 && reactFig.LastMotionFrame.Clip == "fall")
                sawStep1Fall = true;
            if (sawStep1Fall && reactFig.Sequence.IsCompleted && reactFig.LastMotionFrame.HoldEnd && reactFig.LastMotionFrame.NormalizedTime >= 0.999f)
            {
                reachedHoldEnd = true;
                break;
            }
        }

        Check.That(sawStep0Flinch, "Stagger -> Fall chain starts at step 0 (flinch stagger)");
        Check.That(sawStep1Fall, "Stagger -> Fall chain transitions automatically to step 1 (fall)");
        Check.That(reachedHoldEnd, "Stagger -> Fall chain completes and holds final pose (HoldEnd = true, NormalizedTime = 1)");

        // Step 10 additional ticks to prove HoldEnd keeps holding NormalizedTime == 1 and lowered fallen head/pelvis pose across both parts.
        for (int extra = 0; extra < 10; extra++)
            StepBoth(downSnap);
        Check.That(reactFig.Sequence.IsInterrupted && reactFig.Sequence.IsCompleted && reactFig.LastMotionFrame.HoldEnd && reactFig.LastMotionFrame.NormalizedTime >= 0.999f,
            "HoldEnd continues holding final fall pose across subsequent frames");

        float standHeadY = 0f, fallenHeadYP0 = 0f, fallenHeadYP1 = 0f;
        host.Call(engine =>
        {
            Dictionary<string, JointPose> c0 = SamplePart(engine, controlFig!, 0);
            Dictionary<string, JointPose> r0 = SamplePart(engine, reactFig!, 0);
            Dictionary<string, JointPose> r1 = SamplePart(engine, reactFig!, 1);
            standHeadY = c0["head"].Model.Translation.Y;
            fallenHeadYP0 = r0["head"].Model.Translation.Y;
            fallenHeadYP1 = r1["head"].Model.Translation.Y;
        });
        Check.That(fallenHeadYP0 < standHeadY - 0.45f && fallenHeadYP1 < standHeadY - 0.45f,
            $"Stagger -> Fall HoldEnd visibly drops evaluated head height on BOTH part[0] ({fallenHeadYP0:F3}m) and part[1] ({fallenHeadYP1:F3}m) vs standing ({standHeadY:F3}m)");

        // Recover back to standing clears HoldEnd interrupt cleanly.
        for (int tick = 0; tick < 6; tick++)
            StepBoth(idleSnap);
        Check.That(!reactFig.Sequence.IsInterrupted && reactFig.Motion.Clip == "Standing-Idle",
            "Recovering to Anchored clears Stagger -> Fall HoldEnd interrupt cleanly");

        // 3. CombatTiming 3-phase strike progression & combo alternation via craft.people.anim combat.
        CivilianMotionTestOverride combatOv = new(State: CivilianMotionState.CombatStrike);
        bool sawWindUp = false, sawActive = false, sawRecovery = false;
        Vector3 windUpHand = Vector3.Zero, activeHand = Vector3.Zero;
        for (int tick = 0; tick < 40; tick++)
        {
            StepBoth(idleSnap, combatOv);
            StrikePhase phase = reactFig.ActiveStrikeSample.Phase;
            if (phase == StrikePhase.WindUp && !sawWindUp && reactFig.ActiveStrikeSample.PhaseProgress > 0.5f)
            {
                sawWindUp = true;
                host.Call(engine => windUpHand = SamplePart(engine, reactFig!, 0)["hand_r"].Model.Translation);
            }
            else if (phase == StrikePhase.Active && !sawActive && reactFig.ActiveStrikeSample.PhaseProgress > 0.5f)
            {
                sawActive = true;
                host.Call(engine => activeHand = SamplePart(engine, reactFig!, 0)["hand_r"].Model.Translation);
            }
            else if (phase == StrikePhase.Recovery)
            {
                sawRecovery = true;
            }
        }
        Check.That(sawWindUp && sawActive && sawRecovery && reactFig.CombatSwingCount >= 1,
            $"CombatTiming cycles WindUp -> Active -> Recovery and advances combo count (swings={reactFig.CombatSwingCount})");
        Check.That(Vector3.Distance(windUpHand, activeHand) > 0.15f,
            $"CombatTiming strike visibly swings evaluated hand_r between WindUp and Active (delta={Vector3.Distance(windUpHand, activeHand):F3}m)");

        // 4. Zero-allocation steady-state proof for MotionSequence.Step & CivilianCombatStrikePolicy.Sample.
        MotionSequence allocSeq = new();
        allocSeq.Start(controlFig!.MotionProfile!.StandChain, loopChain: true);
        _ = allocSeq.Step(1f / 60f);
        _ = CivilianCombatStrikePolicy.Sample(0.15f, 1u, out _);
        long allocBefore = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 120; i++)
        {
            _ = allocSeq.Step(1f / 60f);
            _ = CivilianCombatStrikePolicy.Sample((i % 30) * 0.025f, (uint)i, out _);
        }
        long allocAfter = GC.GetAllocatedBytesForCurrentThread();
        Check.Equal(0L, allocAfter - allocBefore,
            $"MotionSequence.Step + CombatTiming steady state allocates 0 bytes (got {allocAfter - allocBefore})");
    }
    finally
    {
        host.Call(engine =>
        {
            engine.Graphics.PublishSnapshot(ReadOnlySpan<AppearanceFact>.Empty);
            reactFig?.Dispose();
            controlFig?.Dispose();
            wardrobe?.Dispose();
        });
    }
});

Check.Section("HeldProp + PropGrip + PropAttachment stance grip blending, joint attachment, and grounded prop drop/pickup (#13441)", () =>
{
    Settlement village = Seated("Cedar Run", SettlementKind.Village, -90_000, 75_000, farmed: true);
    TownSite site = TownSite.For(village, towns, Flat)!;
    TownRoster roster = TownPopulation.Resolve(TestWorldSeed, site, towns, "valley:Cedar Run", culture, people);
    Vector3 origin = new((float)site.Frame.X, 0f, (float)site.Frame.Z);
    FittedFrame[] frames = FittedFrame.Read(content.ReadText(FittedWardrobe.Catalog), content.ReadText(FittedWardrobe.Bodies));
    Lazy<FittedFrame[]> lazyFrames = new(() => frames);

    PersonRecord worker = roster.People.First(p => p.AgeBand != PersonAgeBand.Child && PersonHeldProps.SelectSpec(p) is { Grip: HeldPropGripKind.RightTool });
    TownAnchor anchor = new("prop-anchor", TownAnchorKind.WorkPost, (origin.X, PadHeight, origin.Z), 0f, 0, 0, "workpost", null, false);
    Vector3 pos = new(origin.X, (float)PadHeight, origin.Z);
    Vector3 playerWorld = pos + new Vector3(0.5f, 0f, 3.0f);
    const double Dt = 1d / 30d;

    using EngineTestHost host = EngineTestHost.Create(new EngineTestHostOptions { Content = files });
    PeoplePresence? presence = null;

    try
    {
        host.Call(engine =>
        {
            presence = new PeoplePresence(engine, w => w - origin, people.Archetypes, people.Animations, deferredBodies: false);
            presence.Fittings.Cast(roster, lazyFrames, reset: true);
        });

        AppearanceFact[] StepAndCollectFacts(ActiveTownPersonSnapshot snap)
        {
            AppearanceFact[] published = [];
            host.Call(engine =>
            {
                presence!.Sync(site.Key, [snap], playerWorld);
                presence.BeforeAppearanceSnapshot(drawn: true);
                published = presence.Facts(visible: true);
                engine.Graphics.PublishSnapshot(published);
                presence.AfterAppearanceSnapshot(drawn: true, deltaSeconds: Dt);
            });
            return published;
        }

        // 1. Spawn in Carry stance: HeldProp attaches to hand_r via PropAttachment (HasParentObject == true).
        ActiveTownPersonSnapshot carrySnap = new(worker, TownPersonState.Anchored, pos, 0f, 0f, "default", "carry", anchor, anchor);
        AppearanceFact[] carryFacts = StepAndCollectFacts(carrySnap);
        carryFacts = StepAndCollectFacts(carrySnap);

        FittedFigure fig = presence!.Fittings.FigureFor(worker.Id)
            ?? throw new InvalidOperationException("Expected fitted figure for worker.");
        HeldProp propCtrl = fig.HeldPropController
            ?? throw new InvalidOperationException("Expected HeldProp controller on worker with held prop.");
        PersonHeldPropBinding binding = fig.HeldProp!.Value;

        Check.That(propCtrl.IsHeld && !propCtrl.IsDropped, "HeldProp initializes attached in Carry stance");
        Check.Equal(PersonHeldProps.Ue5RightHandJoint, propCtrl.CurrentGrip.Joint, "HeldProp binds to canonical ue5-core-82 hand_r");
        Check.That(MathF.Abs(Quaternion.Dot(binding.CarryGrip.Rotation, binding.WorkGrip.Rotation)) < 0.96f
            && MathF.Abs(Quaternion.Dot(binding.CarryGrip.Rotation, binding.ReadyGrip.Rotation)) < 0.96f
            && MathF.Abs(Quaternion.Dot(binding.WorkGrip.Rotation, binding.ReadyGrip.Rotation)) < 0.96f,
            "Carry, Work, and Ready PropGrips derived via PropGrip.FromHandFrame have distinct orientations");

        AppearanceFact attachedFact = carryFacts.Single(f => f.HasParentObject && f.ParentObjectId == fig.PrimaryObjectId);
        Check.That(Vector3.Distance(attachedFact.Transform.Translation, binding.CarryGrip.Offset) < 1e-4f,
            "Published PropAttachment AppearanceFact uses CarryGrip local offset");

        // 2. Switch to Working stance: HeldProp blends smoothly from CarryGrip to WorkGrip with 0 allocations!
        presence.SetMotionTestOverride(worker.Id, new CivilianMotionTestOverride(State: CivilianMotionState.Working));
        _ = StepAndCollectFacts(carrySnap); // Starts 0.14s blend (1/30s elapsed -> ~24% blended)
        Check.Equal(HeldPropStance.Work, fig.ActivePropStance, "Working state selects HeldPropStance.Work");
        Check.That(propCtrl.IsBlending, "HeldProp enters smooth multi-stance grip blend on stance transition");
        Quaternion midRot = propCtrl.CurrentGrip.Rotation;
        float dotFromCarry = MathF.Abs(Quaternion.Dot(midRot, binding.CarryGrip.Rotation));
        float dotToWork = MathF.Abs(Quaternion.Dot(midRot, binding.WorkGrip.Rotation));
        Check.That(dotFromCarry < 0.999f && dotToWork < 0.999f,
            $"Mid-blend HeldProp quaternion is smoothly intermediate between Carry and Work (dotCarry={dotFromCarry:F4}, dotWork={dotToWork:F4})");

        // Advance remaining blend ticks until settled onto WorkGrip.
        AppearanceFact[] workFacts = [];
        for (int t = 0; t < 8; t++)
            workFacts = StepAndCollectFacts(carrySnap);
        Check.That(!propCtrl.IsBlending, "HeldProp settles cleanly onto WorkGrip after blend duration");
        Check.That(MathF.Abs(Quaternion.Dot(propCtrl.CurrentGrip.Rotation, binding.WorkGrip.Rotation)) > 0.999f,
            "Settled HeldProp matches WorkGrip orientation");
        AppearanceFact workAttachedFact = workFacts.Single(f => f.HasParentObject && f.ParentObjectId == fig.PrimaryObjectId);
        Check.That(Vector3.Distance(workAttachedFact.Transform.Translation, binding.WorkGrip.Offset) < 1e-4f,
            "Published PropAttachment AppearanceFact updates to blended WorkGrip transform");

        // Zero-allocation proof for HeldProp stance switching & stepping.
        HeldProp allocProp = new(binding.CarryGrip);
        allocProp.SwitchGrip(binding.WorkGrip, 0.14f);
        allocProp.Step(1f / 60f);
        long allocBefore = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 120; i++)
        {
            if (i % 20 == 0)
                allocProp.SwitchGrip((i / 20) % 2 == 0 ? binding.WorkGrip : binding.CarryGrip, 0.14f);
            allocProp.Step(1f / 60f);
            _ = allocProp.CurrentGrip.LocalTransform;
        }
        long allocAfter = GC.GetAllocatedBytesForCurrentThread();
        Check.Equal(0L, allocAfter - allocBefore,
            $"HeldProp multi-stance SwitchGrip + Step allocates 0 bytes (got {allocAfter - allocBefore})");

        // 3. Knockdown (StaggerFall) drops the prop cleanly onto the ground via DropFromJointPose!
        presence.SetMotionTestOverride(worker.Id, new CivilianMotionTestOverride(State: CivilianMotionState.StaggerFall));
        AppearanceFact[] droppedFacts = StepAndCollectFacts(carrySnap);
        droppedFacts = StepAndCollectFacts(carrySnap);

        Check.That(propCtrl.IsDropped && !propCtrl.IsHeld, "Knockdown drops HeldProp onto the ground");
        float expectedGroundY = (float)PadHeight + 0.03f;
        Transform droppedTf = propCtrl.DroppedTransform;
        Check.That(MathF.Abs(droppedTf.Translation.Y - expectedGroundY) < 0.01f,
            $"Dropped prop rests cleanly at groundY + clearance (got Y={droppedTf.Translation.Y:F3}, expected {expectedGroundY:F3})");
        Check.That(Vector2.Distance(new(droppedTf.Translation.X, droppedTf.Translation.Z), Vector2.Zero) < 1.5f,
            $"Dropped prop lands beside the fallen resident (local XZ=({droppedTf.Translation.X:F2}, {droppedTf.Translation.Z:F2}))");
        Check.That(droppedFacts.All(f => !f.HasParentObject),
            "Dropped prop emits detached world-space AppearanceFact (HasParentObject == false)");
        Check.That(droppedFacts.Any(f => !f.HasParentObject && Vector3.Distance(f.Transform.Translation, droppedTf.Translation) < 1e-4f),
            "Published snapshot contains the grounded dropped prop AppearanceFact");

        // 3b. R13441-1: Crossing a 1024 m world-origin rebase threshold while the prop is dropped shifts the detached
        //     prop AppearanceFact by the exact same MoveOrigin delta so it stays right beside the downed resident until pickup!
        Vector3 rebaseDelta = new(-1024f, 0f, -1024f);
        origin -= rebaseDelta;
        presence.MoveOrigin(rebaseDelta);
        AppearanceFact[] rebasedDroppedFacts = StepAndCollectFacts(carrySnap);
        Vector3 expectedShiftedDrop = droppedTf.Translation + rebaseDelta;
        Vector3 expectedShiftedFigure = pos - origin;
        Check.That(rebasedDroppedFacts.Any(f => !f.HasParentObject && Vector3.Distance(f.Transform.Translation, expectedShiftedDrop) < 1e-3f),
            $"MoveOrigin({rebaseDelta}) shifts dropped prop AppearanceFact to {expectedShiftedDrop} alongside the downed resident (#13441 R13441-1)");
        Check.That(Vector2.Distance(new(expectedShiftedDrop.X, expectedShiftedDrop.Z), new(expectedShiftedFigure.X, expectedShiftedFigure.Z)) < 1.5f,
            "Rebased dropped prop remains within 1.5 m of the rebased downed resident (never stranded ~1 km away, #13441 R13441-1)");
        // Restore origin cleanly before pickup check.
        origin += rebaseDelta;
        presence.MoveOrigin(-rebaseDelta);

        // 4. Clearing override picks the prop back up onto hand_r via HeldProp.Pickup + MeshJointAttachment!
        presence.SetMotionTestOverride(worker.Id, null);
        AppearanceFact[] pickedUpFacts = StepAndCollectFacts(carrySnap);
        pickedUpFacts = StepAndCollectFacts(carrySnap);
        Check.That(propCtrl.IsHeld && !propCtrl.IsDropped, "Clearing knockdown picks HeldProp back up cleanly");
        Check.That(pickedUpFacts.Any(f => f.HasParentObject && f.ParentObjectId == fig.PrimaryObjectId),
            "Re-picked-up prop resumes parented PropAttachment in published snapshot");

        // 5. Real TownBlows -> PeoplePresence.NotifyBlow integration triggers Flinch & Stagger->Fall + prop drop without killing.
        presence.NotifyBlow(worker.Id, new Vector3(1f, 0f, 0f), wentDown: false);
        _ = StepAndCollectFacts(carrySnap);
        Check.That(fig.Sequence.IsInterrupted && fig.LastMotionFrame.Clip == "flinch" && propCtrl.IsHeld,
            "PeoplePresence.NotifyBlow(wentDown: false) triggers Flinch interrupt while keeping prop held");
        presence.NotifyBlow(worker.Id, new Vector3(1f, 0f, 0f), wentDown: true);
        _ = StepAndCollectFacts(new(worker, TownPersonState.Down, pos, 0f, 0f, "down", "hurt", anchor, anchor) { Fallen = 0f });
        Check.That(fig.Sequence.IsInterrupted && propCtrl.IsDropped && fig.ActiveRagdoll is null,
            "PeoplePresence.NotifyBlow(wentDown: true) triggers Stagger->Fall and drops prop without spawning a lethal ragdoll");
    }
    finally
    {
        if (presence is not null)
        {
            host.Call(engine =>
            {
                presence.ReleaseTown();
                engine.Graphics.PublishSnapshot(ReadOnlySpan<AppearanceFact>.Empty);
                presence.AfterAppearanceSnapshot(drawn: false);
                presence.Dispose();
            });
        }
    }
});

Check.Section("HumanoidRagdoll 11-bone ue5-core-82 dynamics, directional hit impulse, active drive/blend, multi-part sync, and zero-NaN pose readout (#13441)", () =>
{
    Settlement village = Seated("Cedar Run", SettlementKind.Village, -90_000, 75_000, farmed: true);
    TownSite site = TownSite.For(village, towns, Flat)!;
    TownRoster roster = TownPopulation.Resolve(TestWorldSeed, site, towns, "valley:Cedar Run", culture, people);
    Vector3 origin = new((float)site.Frame.X, 0f, (float)site.Frame.Z);
    FittedFrame[] frames = FittedFrame.Read(content.ReadText(FittedWardrobe.Catalog), content.ReadText(FittedWardrobe.Bodies));
    Lazy<FittedFrame[]> lazyFrames = new(() => frames);

    PersonRecord adultMale = roster.People.First(p => p.Gender == PersonGender.Male && p.AgeBand != PersonAgeBand.Child && PersonHeldProps.SelectSpec(p) is not null);
    PersonRecord adultFemale = roster.People.First(p => p.Gender == PersonGender.Female && p.AgeBand != PersonAgeBand.Child);
    PersonRecord childPerson = roster.People.First(p => p.AgeBand == PersonAgeBand.Child);
    TownAnchor anchor = new("ragdoll-anchor", TownAnchorKind.WorkPost, (origin.X, 0d, origin.Z), 0f, 0, 0, "workpost", null, false);
    Vector3 pos = new(origin.X, 0f, origin.Z);
    Vector3 playerWorld = pos + new Vector3(0f, 0f, 4f);

    using EngineTestHost host = EngineTestHost.Create(new EngineTestHostOptions { Content = files });
    SpatialSession? session = null;
    PeoplePresence? presence = null;

    static bool IsFiniteVec(Vector3 v) => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);
    static bool IsFiniteQuat(Quaternion q) => float.IsFinite(q.X) && float.IsFinite(q.Y) && float.IsFinite(q.Z) && float.IsFinite(q.W);

    try
    {
        // Build solid ground floor slab (y in [-1, 0]) in SpatialSession and open PeoplePresence wired to it.
        host.Call(engine =>
        {
            session = engine.Spatial.CreateSession(new SpatialSessionConfig(1.0, 16, VoxelSurfaceMode.GreedyCubes));
            Vector3 min = new(-30f, -1f, -30f), max = new(30f, 0f, 30f);
            Vector3[] floorVerts =
            [
                new(min.X, min.Y, min.Z), new(max.X, min.Y, min.Z), new(max.X, max.Y, min.Z), new(min.X, max.Y, min.Z),
                new(min.X, min.Y, max.Z), new(max.X, min.Y, max.Z), new(max.X, max.Y, max.Z), new(min.X, max.Y, max.Z),
            ];
            Triangle[] floorTris =
            [
                new(0, 2, 1), new(0, 3, 2), new(4, 5, 6), new(4, 6, 7),
                new(0, 1, 5), new(0, 5, 4), new(3, 7, 6), new(3, 6, 2),
                new(0, 4, 7), new(0, 7, 3), new(1, 2, 6), new(1, 6, 5),
            ];
            engine.Spatial.ReplaceCollision(new CollisionReplaceRequest(
                session,
                new StaticMeshAsset[] { new(1, 0, (uint)floorVerts.Length, 0, (uint)floorTris.Length) },
                floorVerts,
                floorTris,
                new StaticMeshInstance[] { new(2, 1, new Transform(Vector3.Zero, Quaternion.Identity, Vector3.One)) }));

            presence = new PeoplePresence(
                engine,
                w => w - origin,
                people.Archetypes,
                people.Animations,
                deferredBodies: false,
                session: () => session);
            presence.Fittings.Cast(roster, lazyFrames, reset: true);
        });

        // 1. Verify HumanoidRagdollRig resolves all 11 bones and 10 links across adult male, adult female, and child fitted frames.
        host.Call(_ =>
        {
            FittedLook fLook = FittedFrame.ForResident(frames, adultFemale)!;
            FittedLook cLook = FittedFrame.ForResident(frames, childPerson)!;
            using FittedFigure fFig = presence!.Wardrobe.Dress(fLook, portrait: false, ProductIds.FittedResidentBase + 400UL, adultFemale);
            using FittedFigure cFig = presence.Wardrobe.Dress(cLook, portrait: false, ProductIds.FittedResidentBase + 420UL, childPerson);
            HumanoidRagdollRig? fRig = presence.Wardrobe.GetOrResolveRagdollRig(fFig);
            HumanoidRagdollRig? cRig = presence.Wardrobe.GetOrResolveRagdollRig(cFig);
            Check.That(fRig is { BoneCount: 11, LinkCount: 10 }, "adult female ue5-core-82 resolves canonical 11-bone / 10-link HumanoidRagdollRig");
            Check.That(cRig is { BoneCount: 11, LinkCount: 10 }, "child ue5-core-82 resolves canonical 11-bone / 10-link HumanoidRagdollRig");
        });

        // 2. Publish standing fitted adult male resident so Engine realizes initial pose (no DynamicsWorld created yet!).
        ActiveTownPersonSnapshot standSnap = new(adultMale, TownPersonState.Anchored, pos, 0f, 0f, "default", "stand", anchor, anchor);
        const double Dt = 1d / 60d;
        for (int i = 0; i < 3; i++)
        {
            host.Call(engine =>
            {
                presence!.Sync(site.Key, [standSnap], playerWorld);
                presence.BeforeAppearanceSnapshot(drawn: true);
                engine.Graphics.PublishSnapshot(presence.Facts(visible: true));
                presence.AfterAppearanceSnapshot(drawn: true, deltaSeconds: Dt);
            });
        }

        Check.That(presence!.Ragdolls.ActiveCount == 0 && !presence.Ragdolls.HasWorld,
            "CivilianRagdollWorld stays lazy with no DynamicsWorld while no ragdolls are active");

        // 3. Trigger ragdoll mode with directional +X chest hit impulse (craft.people.anim ragdoll).
        presence.SetMotionTestOverride(adultMale.Id, new CivilianMotionTestOverride(
            State: CivilianMotionState.Ragdoll,
            ActiveRagdollDrive: false,
            RagdollBlend: 1f,
            RagdollImpulse: new Vector3(135f, 18f, -25f)));

        host.Call(engine =>
        {
            presence.Sync(site.Key, [standSnap], playerWorld);
            presence.BeforeAppearanceSnapshot(drawn: true);
            engine.Graphics.PublishSnapshot(presence.Facts(visible: true));
            presence.AfterAppearanceSnapshot(drawn: true, deltaSeconds: Dt);
        });

        FittedFigure fig = presence.Fittings.FigureFor(adultMale.Id)
            ?? throw new InvalidOperationException("Expected fitted figure for ragdoll resident.");
        HumanoidRagdoll ragdoll = fig.ActiveRagdoll
            ?? throw new InvalidOperationException("Expected active HumanoidRagdoll after Ragdoll override.");
        Check.Equal(11, ragdoll.Rig.BoneCount, "Spawned HumanoidRagdoll has 11 canonical ue5-core-82 bones");
        Check.Equal(10, ragdoll.Rig.LinkCount, "Spawned HumanoidRagdoll has 10 constrained links");
        Check.Equal(1, presence.Ragdolls.ActiveCount, "CivilianRagdollWorld tracks active ragdoll");
        Check.That(fig.HeldPropController is { IsDropped: true }, "Spawning HumanoidRagdoll drops resident's HeldProp onto the ground");

        Vector3 initialPelvis = ragdoll.RootPosition;
        Check.That(IsFiniteVec(initialPelvis) && initialPelvis.Y >= 0.65f && initialPelvis.Y <= 1.30f,
            $"Initial ragdoll pelvis starts at standing height (got {initialPelvis})");

        // 4. Step 60 Hz physics up to 600 steps (10s) until settled, verifying zero NaNs, ground collision, directional knockback, and multi-part outfit sync.
        bool sawActiveMotion = false;
        int restedAt = -1;
        for (int step = 0; step < 600; step++)
        {
            host.Call(engine =>
            {
                presence.Sync(site.Key, [standSnap], playerWorld);
                presence.BeforeAppearanceSnapshot(drawn: true);
                engine.Graphics.PublishSnapshot(presence.Facts(visible: true));
                presence.AfterAppearanceSnapshot(drawn: true, deltaSeconds: Dt);
            });

            ReadOnlySpan<Transform> bones = ragdoll.Bones;
            Check.Equal(11, bones.Length, "Ragdoll pose readout returns all 11 bones");
            for (int b = 0; b < bones.Length; b++)
            {
                Check.That(IsFiniteVec(bones[b].Translation) && IsFiniteQuat(bones[b].Rotation) && bones[b].Translation.Length() < 40f,
                    $"Step {step} bone[{b}] transform stays finite and bounded (pos={bones[b].Translation})");
            }

            if (step < 30 && !ragdoll.IsResting) sawActiveMotion = true;
            if (step >= 30 && ragdoll.IsResting)
            {
                restedAt = step;
                break;
            }
        }

        Vector3 finalPelvis = ragdoll.RootPosition;
        Check.That(sawActiveMotion, "HumanoidRagdoll reports active motion (!IsResting) during fall/knockback");
        Check.That(ragdoll.IsResting && restedAt >= 0,
            $"HumanoidRagdoll settles onto ground floor slab within 600 steps (restedAt={restedAt}, finalPelvis={finalPelvis})");
        Check.That(finalPelvis.Y < initialPelvis.Y - 0.30f && finalPelvis.Y > -0.15f,
            $"HumanoidRagdoll collapses onto ground without falling through floor (initialY={initialPelvis.Y:F3}, finalY={finalPelvis.Y:F3})");
        Check.That(finalPelvis.X > initialPelvis.X + 0.20f,
            $"Directional +X chest hit impulse knocks ragdoll in +X (initialX={initialPelvis.X:F3}, finalX={finalPelvis.X:F3})");

        // Verify multi-part slave sync: part[1] (outfit) pelvis/head moved down in lockstep with part[0] (head) with zero NaNs!
        host.Call(engine =>
        {
            ReadOnlySpan<JointPose> p0 = engine.Animation.ReadJointPose(fig.Instances[0]).Joints.Span;
            ReadOnlySpan<JointPose> p1 = engine.Animation.ReadJointPose(fig.Instances[1]).Joints.Span;
            bool hasPelv0 = fig.Level.Parts[0].TryJoint("pelvis", out uint pelv0);
            bool hasPelv1 = fig.Level.Parts[1].TryJoint("pelvis", out uint pelv1);
            Check.That(hasPelv0 && hasPelv1,
                "Both head and outfit parts expose pelvis joint");
            Vector3 p0Pos = p0[(int)pelv0].World.Translation;
            Vector3 p1Pos = p1[(int)pelv1].World.Translation;
            Check.That(IsFiniteVec(p0Pos) && IsFiniteVec(p1Pos) && Vector3.Distance(p0Pos, p1Pos) < 0.05f,
                $"Multi-part outfit syncs to ragdolled primary skeleton (p0={p0Pos}, p1={p1Pos}, diff={Vector3.Distance(p0Pos, p1Pos):F4}m)");
        });

        // 5. Verify active drive + partial blend hooks (craft.people.anim ragdoll-active) and zero-alloc ReadPose!
        presence.SetMotionTestOverride(adultMale.Id, new CivilianMotionTestOverride(
            State: CivilianMotionState.Ragdoll,
            ActiveRagdollDrive: true,
            RagdollBlend: 0.70f));
        host.Call(engine =>
        {
            for (int step = 0; step < 3; step++)
            {
                presence.Sync(site.Key, [standSnap], playerWorld);
                presence.BeforeAppearanceSnapshot(drawn: true);
                engine.Graphics.PublishSnapshot(presence.Facts(visible: true));
                presence.AfterAppearanceSnapshot(drawn: true, deltaSeconds: Dt);
            }

            Check.That(MathF.Abs(ragdoll.Blend - 0.70f) < 1e-3f, $"Active ragdoll blend updated cleanly to 0.70 (got {ragdoll.Blend:F3})");
            Check.That(presence.TryGetDebugState(adultMale.Id, out PersonPresenceDebugState dbg) && dbg.RagdollActive && dbg.ActiveLayer == "ragdoll-drive",
                $"Debug state reports active driven ragdoll ({dbg.DescribeClip()})");

            // R13441-2: At 0.70 active ragdoll blend after displacement, SyncSlavePartsToRagdoll must copy the primary's
            // already-blended world pose at full weight (1.0) so pelvis & upper-body outfit joints match the primary
            // skeleton instead of double-blending back toward the standing clip!
            ReadOnlySpan<JointPose> p0 = engine.Animation.ReadJointPose(fig.Instances[0]).Joints.Span;
            ReadOnlySpan<JointPose> p1 = engine.Animation.ReadJointPose(fig.Instances[1]).Joints.Span;
            string[] checkJoints = ["pelvis", "spine_03", "head", "upperarm_r"];
            foreach (string jName in checkJoints)
            {
                bool has0 = fig.Level.Parts[0].TryJoint(jName, out uint j0);
                bool has1 = fig.Level.Parts[1].TryJoint(jName, out uint j1);
                if (!has0 || !has1) continue;
                Vector3 pos0 = p0[(int)j0].World.Translation;
                Vector3 pos1 = p1[(int)j1].World.Translation;
                float diff = Vector3.Distance(pos0, pos1);
                Check.That(IsFiniteVec(pos0) && IsFiniteVec(pos1) && diff < 0.02f,
                    $"0.70 active ragdoll copies already-blended primary joint '{jName}' onto outfit at full weight without double-blending (p0={pos0}, p1={pos1}, diff={diff:F4}m, #13441 R13441-2)");
            }

            // Zero-alloc steady-state ReadPose verification.
            for (int w = 0; w < 8; w++) ragdoll.ReadPose(engine.Dynamics);
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int r = 0; r < 120; r++)
            {
                ragdoll.ReadPose(engine.Dynamics);
                Vector3 rp = ragdoll.RootPosition;
                Transform cp = ragdoll.PoseOf(RagdollRegion.Chest);
                if (!IsFiniteVec(rp) || !IsFiniteVec(cp.Translation))
                    throw new InvalidOperationException("Non-finite ragdoll pose readout.");
            }
            long after = GC.GetAllocatedBytesForCurrentThread();
            Check.Equal(0L, after - before, $"HumanoidRagdoll.ReadPose allocates 0 bytes steady-state (got {after - before})");
        });

        // 6. Clearing ragdoll override disposes ragdoll, closes lazy DynamicsWorld, picks prop back up, and restores standing clip!
        presence.SetMotionTestOverride(adultMale.Id, null);
        for (int i = 0; i < 4; i++)
        {
            host.Call(engine =>
            {
                presence.Sync(site.Key, [standSnap], playerWorld);
                presence.BeforeAppearanceSnapshot(drawn: true);
                engine.Graphics.PublishSnapshot(presence.Facts(visible: true));
                presence.AfterAppearanceSnapshot(drawn: true, deltaSeconds: Dt);
            });
        }
        Check.That(fig.ActiveRagdoll is null && presence.Ragdolls.ActiveCount == 0 && !presence.Ragdolls.HasWorld,
            "Clearing ragdoll override disposes HumanoidRagdoll and closes lazy DynamicsWorld");
        Check.That(fig.HeldPropController is { IsHeld: true },
            "Clearing ragdoll override picks dropped HeldProp back up cleanly");
        Check.That(presence.TryGetDebugState(adultMale.Id, out PersonPresenceDebugState restoredDbg) && !restoredDbg.RagdollActive && restoredDbg.Clip == "Standing-Idle",
            $"Clearing ragdoll override restores normal Standing-Idle animation ({restoredDbg.DescribeClip()})");
    }
    finally
    {
        host.Call(engine =>
        {
            if (presence is not null)
            {
                presence.ReleaseTown();
                engine.Graphics.PublishSnapshot(ReadOnlySpan<AppearanceFact>.Empty);
                presence.AfterAppearanceSnapshot(drawn: false);
                presence.Dispose();
            }
            session?.Dispose();
        });
    }
});

Check.Section("WardrobeValidator + WardrobeAssetLayout validate Wandering fitted wardrobe, custom hooks, and detect bad/missing assets (#13442)", () =>
{
    FittedFrame[] frames = FittedFrame.Read(content.ReadText(FittedWardrobe.Catalog), content.ReadText(FittedWardrobe.Bodies));
    WardrobeCatalog catalog = people.BuildWardrobeCatalog(frames);
    WardrobeAssetLayout layout = WanderingResidents.BuildAssetLayout(frames, people);

    // 1. Clean catalog + real Wandering settlements validate with zero errors against staged content/game/people/ files.
    Settlement[] settlements =
    [
        Seated("Port Lee", SettlementKind.Port, -183_800, 133_400, capital: true, farmed: false),
        Seated("Stonebridge", SettlementKind.Town, -122_780, 110_810, farmed: true),
        Seated("Cedar Run", SettlementKind.Village, -90_000, 75_000, farmed: true),
        Seated("Clover Hill", SettlementKind.Hamlet, -75_000, 62_000, farmed: true),
        Seated("Long Acre", SettlementKind.Farmstead, -72_000, 60_000, farmed: true),
        Seated("Cairn Post", SettlementKind.TradingPost, 45_000, -15_000, farmed: false, inland: true),
    ];

    List<PlacePeopleSpec> places = [];
    foreach (Settlement settlement in settlements)
    {
        TownSite site = TownSite.For(settlement, towns, Flat)!;
        TownRoster roster = TownPopulation.Resolve(TestWorldSeed, site, towns, $"valley:{settlement.Name}", culture, people);
        places.Add(WanderingResidents.BuildPlaceSpec(roster, people, pinResolvedResidents: true));
    }

    ValidationReport clean = people.ValidateWardrobe(frames, files.ContainsKey, places);
    Check.That(clean.IsValid && !clean.Errors.Any(),
        $"Clean Wandering wardrobe + settlements must validate with 0 errors (got: {string.Join("; ", clean.Errors.Take(5).Select(e => $"{e.Scope}: {e.Message}"))})");
    Check.Equal(50, catalog.Faces.Count, "all 50 adult town faces registered in WardrobeCatalog");
    Check.Equal(57, catalog.Cuts.Count, "all 57 adult outfits registered in WardrobeCatalog");
    Check.That(catalog.Ancestries is { Count: 4 }, "all 4 regional face-pool ancestries registered in WardrobeCatalog");
    Check.That(catalog.TraitGroups is not null
        && catalog.TraitGroups.ContainsKey(WanderingResidents.TraitTradition)
        && catalog.TraitGroups.ContainsKey(WanderingResidents.TraitParahumanPalette)
        && catalog.TraitGroups.ContainsKey(WanderingResidents.TraitParahumanArchetype)
        && catalog.TraitGroups.ContainsKey(WanderingResidents.TraitEyewear),
        "Parahuman and Leeward March TraitGroupSpecs registered in WardrobeCatalog");

    // 2. Missing core asset (cut mesh) is caught cleanly by WardrobeValidator.
    ValidationReport missingCut = WanderingResidents.ValidateAll(
        frames, people, [], path => !string.Equals(path, FittedWardrobe.Root + "tartan.glb", StringComparison.Ordinal) && files.ContainsKey(path), catalog, layout);
    Check.That(!missingCut.IsValid && missingCut.Errors.Any(e => e.Scope == "cut:tartan" && e.Message.Contains("tartan.glb", StringComparison.Ordinal)),
        "WardrobeValidator catches missing core cut mesh tartan.glb");

    // 3. Missing custom-hook assets (child winter mesh, face beard, scalp paint, bonnet, motion bank) are caught by ValidateCustomAssets.
    string[] customProbes =
    [
        FittedWardrobe.MotionBankPath,
        FittedWardrobe.Root + "child-6-8-trey-winter.glb",
        FittedWardrobe.Root + "groom/walter-full.glb",
        FittedWardrobe.Root + "groom/lorenzo-scalp-town.png",
        FittedWardrobe.Root + "gear/vivian-poke-bonnet-low-bun.glb",
    ];
    foreach (string probe in customProbes)
    {
        ValidationReport missingCustom = WanderingResidents.ValidateAll(
            frames, people, [], path => !string.Equals(path, probe, StringComparison.Ordinal) && files.ContainsKey(path), catalog, layout);
        Check.That(!missingCustom.IsValid && missingCustom.Errors.Any(e => e.Message.Contains(probe, StringComparison.Ordinal)),
            $"ValidateCustomAssets hook catches missing custom asset '{probe}'");
    }

    // 4. Broken resident pins (duplicate ID, cross-frame cut/beard, invalid height, unknown trait value) are caught.
    PlacePeopleSpec brokenPlace = new(
        Place: "broken-hamlet",
        Seed: 77UL,
        People: "english",
        Named:
        [
            new PlaceResidentSpec("dup-1", "keeper", Frame: WanderingResidents.FrameFemale, Cut: "tartan", Beard: "full"),
            new PlaceResidentSpec("dup-1", "keeper", Frame: WanderingResidents.FrameMale, HeightCm: 118,
                Traits: new Dictionary<string, string>(StringComparer.Ordinal) { [WanderingResidents.TraitEyewear] = "monocle" }),
        ]);
    ValidationReport brokenReport = WanderingResidents.ValidateAll(frames, people, [brokenPlace], files.ContainsKey, catalog, layout);
    Check.That(!brokenReport.IsValid
        && brokenReport.Errors.Any(e => e.Message.Contains("Duplicate resident id 'dup-1'", StringComparison.Ordinal))
        && brokenReport.Errors.Any(e => e.Message.Contains("Cut 'tartan'", StringComparison.Ordinal))
        && brokenReport.Errors.Any(e => e.Message.Contains("cannot wear beard 'full'", StringComparison.Ordinal)),
        "WardrobeValidator catches duplicate IDs and cross-frame cut/beard pins");

    PlacePeopleSpec badTraitPlace = new(
        Place: "bad-trait-hamlet",
        Seed: 78UL,
        People: "english",
        Named:
        [
            new PlaceResidentSpec("bad-1", "keeper", Frame: WanderingResidents.FrameMale, HeightCm: 118,
                Traits: new Dictionary<string, string>(StringComparer.Ordinal) { [WanderingResidents.TraitEyewear] = "monocle" }),
        ]);
    ValidationReport badTraitReport = WanderingResidents.ValidateAll(frames, people, [badTraitPlace], files.ContainsKey, catalog, layout);
    Check.That(!badTraitReport.IsValid
        && badTraitReport.Errors.Any(e => e.Message.Contains("Height 118 cm", StringComparison.Ordinal))
        && badTraitReport.Errors.Any(e => e.Message.Contains("Unknown trait 'eyewear' value 'monocle'", StringComparison.Ordinal)),
        "WardrobeValidator catches out-of-bounds height and unknown Parahuman/eyewear trait values");
});

Check.Section("PlacePeopleGenerator + KeyedDraw deterministic resident assembly, Parahuman traits/ancestries, kept saves, and RedressForTrade (#13442)", () =>
{
    FittedFrame[] frames = FittedFrame.Read(content.ReadText(FittedWardrobe.Catalog), content.ReadText(FittedWardrobe.Bodies));
    WardrobeCatalog catalog = people.BuildWardrobeCatalog(frames);

    TownSite portSite = TownSite.For(Seated("Port Lee", SettlementKind.Port, -183_800, 133_400, capital: true, farmed: false), towns, Flat)!;
    TownRoster portRoster = TownPopulation.Resolve(TestWorldSeed, portSite, towns, "valley:Port Lee", culture, people);
    PlacePeopleSpec portSpec = WanderingResidents.BuildPlaceSpec(portRoster, people, pinResolvedResidents: true);

    IReadOnlyList<DrawnPerson> first = WanderingResidents.GeneratePlace(catalog, portSpec);
    IReadOnlyList<DrawnPerson> second = WanderingResidents.GeneratePlace(catalog, portSpec);
    Check.That(first.Count > 10 && first.SequenceEqual(second), "PlacePeopleGenerator is strictly deterministic across Port Lee");
    Check.Equal(first.Count, first.Select(p => p.Id).Distinct(StringComparer.Ordinal).Count(), "generated resident IDs are unique");
    Check.Equal(first.Count, first.Select(p => p.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count(), "generated resident names are unique");

    Dictionary<string, FittedFace> adultFaces = frames.SelectMany(f => f.Faces).ToDictionary(f => f.Id, StringComparer.Ordinal);
    foreach (DrawnPerson p in first)
    {
        if (p.Frame == WanderingResidents.FrameFemale)
            Check.Equal("none", p.Beard, $"female resident {p.Id} suppresses beards");
        Check.Equal(adultFaces[p.Face].TownPool, p.Trait(WanderingResidents.TraitFacePool),
            $"AncestrySpec FaceTraits maps {p.Face} to its exact TownPool");
        Check.That(p.HasTrait(WanderingResidents.TraitParahumanArchetype) && p.HasTrait(WanderingResidents.TraitParahumanPalette),
            $"resident {p.Id} carries Parahuman archetype and palette traits");
    }

    // TraitGroupSpec WeightAdjuster & TradeAffinities: older residents and reckoners wear eyewear more often, and Parahuman archetypes match frame gender.
    PlacePeopleSpec youngCrowd = new("eyewear-probe", 901UL, "english",
        Named: [.. Enumerable.Range(0, 80).Select(i => new PlaceResidentSpec($"p-{i}", "labourer", Age: "young"))]);
    PlacePeopleSpec olderReckoners = new("eyewear-probe", 901UL, "english",
        Named: [.. Enumerable.Range(0, 80).Select(i => new PlaceResidentSpec($"p-{i}", "reckoner", Age: "older"))]);
    IReadOnlyList<DrawnPerson> youngDrawn = WanderingResidents.GeneratePlace(catalog, youngCrowd);
    IReadOnlyList<DrawnPerson> olderDrawn = WanderingResidents.GeneratePlace(catalog, olderReckoners);
    int youngGlasses = youngDrawn.Count(p => p.HasTrait(WanderingResidents.TraitEyewear));
    int olderGlasses = olderDrawn.Count(p => p.HasTrait(WanderingResidents.TraitEyewear));
    Check.That(olderGlasses > youngGlasses,
        $"Older reckoners wear fitted eyewear strictly more often via WeightAdjuster + TraitAffinities ({olderGlasses} vs {youngGlasses})");
    foreach (DrawnPerson p in youngDrawn.Concat(olderDrawn))
    {
        string? arch = p.Trait(WanderingResidents.TraitParahumanArchetype);
        Check.That(arch is not null && people.Archetypes!.TryGet(arch, out ParahumanArchetype resolvedArch)
            && (resolvedArch.Gender == PersonGender.Female) == (p.Frame == WanderingResidents.FrameFemale),
            $"Parahuman archetype trait '{arch}' matches frame '{p.Frame}' gender via WeightAdjuster");
    }

    // Insertion stability: prepending a new named resident leaves every existing resident's non-name attributes untouched.
    PlacePeopleSpec expanded = portSpec with
    {
        Named = [new PlaceResidentSpec("inserted-keeper", "keeper", Frame: WanderingResidents.FrameMale), .. portSpec.Named!],
    };
    Dictionary<string, DrawnPerson> afterInsert = WanderingResidents.GeneratePlace(catalog, expanded).ToDictionary(p => p.Id, StringComparer.Ordinal);
    foreach (DrawnPerson before in first)
        Check.Equal(before with { Name = afterInsert[before.Id].Name }, afterInsert[before.Id],
            $"inserting a new resident never mutates existing resident '{before.Id}'");

    // keptById preserves saved looks verbatim even when the place spec & seed change underneath.
    DrawnPerson saved = first[0] with { Name = "Saved Resident", Cut = first[0].Frame == WanderingResidents.FrameMale ? "greatcoat" : "pelisse" };
    IReadOnlyList<DrawnPerson> restored = WanderingResidents.GeneratePlace(
        catalog,
        portSpec with { Seed = portSpec.Seed + 500UL },
        new Dictionary<string, DrawnPerson>(StringComparer.Ordinal) { [saved.Id] = saved });
    Check.Equal(saved, restored.Single(p => p.Id == saved.Id), "keptById preserves saved resident verbatim");

    // RedressForTrade changes trade/wardrobe while preserving identity, body, ancestry, and custom traits.
    DrawnPerson original = first.First(p => p.Trade != "reckoner");
    DrawnPerson redressed = WanderingResidents.Redress(catalog, portSpec, original, newTradeKey: "reckoner");
    Check.That(redressed.Id == original.Id && redressed.Name == original.Name && redressed.Frame == original.Frame
        && redressed.Face == original.Face && redressed.Hair == original.Hair && redressed.Build == original.Build
        && redressed.HeightCm == original.HeightCm && redressed.Beard == original.Beard
        && redressed.Ancestry == original.Ancestry && redressed.Traits.Count == original.Traits.Count
        && redressed.Trade == "reckoner",
        "RedressForTrade preserves identity, body, ancestry, and custom traits while switching trade");
});

Check.Section("PieceAssemblyPlanner LOD hysteresis, FitPieces hook, far-first preloads, and live FittedResidents LOD transitions (#13442)", () =>
{
    FittedFrame[] frames = FittedFrame.Read(content.ReadText(FittedWardrobe.Catalog), content.ReadText(FittedWardrobe.Bodies));
    WardrobeCatalog catalog = people.BuildWardrobeCatalog(frames);
    WardrobeAssetLayout layout = WanderingResidents.BuildAssetLayout(frames, people);
    PersonLodTuning tuning = WanderingResidents.DefaultLodTuning;

    // 1. ChooseLod hysteresis band [19m, 22m] and culling past CullMetres with 0 steady-state allocations.
    Check.Equal(PersonLod.Near, WanderingResidents.ChooseLod(null, 15f * 15f, tuning), "initial close spawn selects Near");
    Check.Equal(PersonLod.Near, WanderingResidents.ChooseLod(PersonLod.Near, 21f * 21f, tuning), "staying Near inside [19m, 22m] band");
    Check.Equal(PersonLod.Far, WanderingResidents.ChooseLod(PersonLod.Near, 22.5f * 22.5f, tuning), "crossing 22m enters Far");
    Check.Equal(PersonLod.Far, WanderingResidents.ChooseLod(PersonLod.Far, 20f * 20f, tuning), "staying Far inside [19m, 22m] band");
    Check.Equal(PersonLod.Near, WanderingResidents.ChooseLod(PersonLod.Far, 18.5f * 18.5f, tuning), "crossing back under 19m restores Near");
    Check.That(WanderingResidents.ChooseLod(PersonLod.Far, 230f * 230f, tuning) is null, "beyond DefaultLodTuning.CullMetres culls cleanly");
    Check.That(WanderingResidents.ChooseLod(PersonLod.Far, 120f * 120f, new PersonLodTuning(22f, 19f, 115f, 2)) is null, "custom 115m CullMetres culls at 120m");

    PersonLod? allocLod = null;
    for (int i = 0; i < 64; i++) allocLod = PieceAssemblyPlanner.ChooseLod(allocLod, (i % 40) * (i % 40), tuning);
    long allocBefore = GC.GetAllocatedBytesForCurrentThread();
    for (int i = 0; i < 10_000; i++)
    {
        float d = i % 240;
        allocLod = PieceAssemblyPlanner.ChooseLod(allocLod, d * d, tuning);
    }
    Check.Equal(0L, GC.GetAllocatedBytesForCurrentThread() - allocBefore, "PieceAssemblyPlanner.ChooseLod allocates 0 bytes steady-state");

    // 2. Plan & FitPieces: Head at 0, Coat at 1; Far drops Beard, covered Hair, and Near-only spectacles while retaining hatless Hair.
    PlacePeopleSpec probePlace = new("lod-probe", 42UL, "english");
    DrawnPerson hattedBearded = PlacePeopleGenerator.DrawOne(catalog, probePlace, new PlaceResidentSpec(
        Id: "hat-beard", Trade: "provisioner", Frame: WanderingResidents.FrameMale, Face: "walter",
        Hair: "short", Cut: "greatcoat", Hat: WanderingResidents.HatKey(WanderingResidents.FrameMale, "bowler-felt"),
        Beard: "full", Traits: new Dictionary<string, string>(StringComparer.Ordinal) { [WanderingResidents.TraitEyewear] = "round-spectacles" }));

    PersonAssemblyPlan nearPlan = PieceAssemblyPlanner.Plan(catalog, layout, hattedBearded, PersonLod.Near);
    PersonAssemblyPlan farPlan = PieceAssemblyPlanner.Plan(catalog, layout, hattedBearded, PersonLod.Far);
    Check.That(nearPlan.Pieces[0].Slot == PersonPieceSlot.Head && nearPlan.Pieces[1].Slot == PersonPieceSlot.Coat,
        "FitPieces keeps Head at [0] and Coat at [1] for FittedFigure compatibility");
    Check.That(nearPlan.Pieces.Any(p => p.Slot == PersonPieceSlot.Hair)
        && nearPlan.Pieces.Any(p => p.Slot == PersonPieceSlot.Beard)
        && nearPlan.Pieces.Any(p => p.Slot == PersonPieceSlot.Hat)
        && nearPlan.Pieces.Any(p => p.Slot == PersonPieceSlot.Ornament),
        "Near plan includes Hair, Beard, Hat, and Eyewear ornament");
    Check.That(farPlan.Pieces.Any(p => p.Slot == PersonPieceSlot.Head)
        && farPlan.Pieces.Any(p => p.Slot == PersonPieceSlot.Coat)
        && farPlan.Pieces.Any(p => p.Slot == PersonPieceSlot.Hat)
        && !farPlan.Pieces.Any(p => p.Slot == PersonPieceSlot.Hair)
        && !farPlan.Pieces.Any(p => p.Slot == PersonPieceSlot.Beard)
        && !farPlan.Pieces.Any(p => p.Slot == PersonPieceSlot.Ornament),
        "Far plan drops Beard, covered Hair, and Near-only Eyewear while preserving Head, Coat, and Hat");

    DrawnPerson hatlessBearded = hattedBearded with { Id = "bare-beard", Hat = "none" };
    PersonAssemblyPlan farHatless = PieceAssemblyPlanner.Plan(catalog, layout, hatlessBearded, PersonLod.Far);
    Check.That(farHatless.Pieces.Any(p => p.Slot == PersonPieceSlot.Hair)
        && !farHatless.Pieces.Any(p => p.Slot == PersonPieceSlot.Beard),
        "Hatless Far plan keeps Hair (never turns bald) while dropping Beard");

    // 3. CollectPreloadMeshes returns deduplicated far-first meshes that all exist in staged content.
    string[] preload = WanderingResidents.CollectPreloadMeshes(catalog, layout, [hattedBearded, hatlessBearded]);
    Check.Equal(preload.Length, preload.Distinct(StringComparer.Ordinal).Count(), "preload mesh paths are deduplicated");
    Check.That(preload.All(files.ContainsKey), "every preload mesh path exists in staged content");
    int coatIdx = Array.IndexOf(preload, layout.CutModel(hattedBearded.Cut));
    int beardIdx = Array.IndexOf(preload, $"{FittedWardrobe.Root}groom/walter-full.glb");
    Check.That(coatIdx >= 0 && beardIdx > coatIdx, "far-visible coat preloads strictly before near-only beard");

    // 4. Live FittedResidents + FittedWardrobe Engine test: Near -> hysteresis -> Far -> hysteresis -> Near -> Culled (no parahuman fallback!).
    Settlement village = Seated("Cedar Run", SettlementKind.Village, -90_000, 75_000, farmed: true);
    TownSite site = TownSite.For(village, towns, Flat)!;
    TownRoster roster = TownPopulation.Resolve(TestWorldSeed, site, towns, "valley:Cedar Run", culture, people);
    Vector3 origin = new((float)site.Frame.X, 0f, (float)site.Frame.Z);
    PersonRecord subject = roster.People.First(p => p.Gender == PersonGender.Male && p.AgeBand != PersonAgeBand.Child);
    FittedFrame maleFrame = frames.Single(f => f.Id == WanderingResidents.FrameMale);
    FittedLook detailedLook = maleFrame.Resolve(TestWorldSeed, "walter+short+full", "greatcoat", "bottle", "road")! with { EyeColour = subject.Look.EyeColour };
    TownAnchor anchor = new("lod-anchor", TownAnchorKind.WorkPost, (origin.X, PadHeight, origin.Z), 0f, 0, 0, "workpost", null, false);
    Vector3 pos = new(origin.X, (float)PadHeight, origin.Z);
    ActiveTownPersonSnapshot snap = new(subject, TownPersonState.Anchored, pos, 0f, 0f, "default", "stand", anchor, anchor);

    using EngineTestHost host = EngineTestHost.Create(new EngineTestHostOptions { Content = files });
    PeoplePresence? presence = null;
    try
    {
        host.Call(engine =>
        {
            presence = new PeoplePresence(engine, w => w - origin, people.Archetypes, people.Animations, deferredBodies: false, peopleCatalog: people);
            presence.Fittings.Cast(roster, new Lazy<FittedFrame[]>(() => frames), reset: true);
            presence.Fittings.SetManual(subject.Id, detailedLook);
        });

        Check.That(presence!.Wardrobe.PlanCatalog is not null && presence.Wardrobe.PlanLayout is not null,
            "PeoplePresence with peopleCatalog auto-configures PieceAssemblyPlanner on FittedWardrobe");

        void StepAtDistance(float metres)
        {
            Vector3 playerWorld = pos + new Vector3(0f, 0f, metres);
            host.Call(engine =>
            {
                presence.Sync(site.Key, [snap], playerWorld);
                presence.BeforeAppearanceSnapshot(drawn: true);
                engine.Graphics.PublishSnapshot(presence.Facts(visible: true));
                presence.AfterAppearanceSnapshot(drawn: true, deltaSeconds: 1d / 30d);
            });
        }

        StepAtDistance(10f);
        Check.Equal(PersonLod.Near, presence.Fittings.LodFor(subject.Id), "10m places fitted resident at Near LOD");
        int nearParts = presence.Fittings.FigureFor(subject.Id)!.PartCount;
        Check.That(nearParts >= 5, $"Near LOD draws full kit (head, coat, hair, beard, hat, glasses, carry; got {nearParts})");
        Check.Equal((1, 0), (presence.Fittings.NearCount, presence.Fittings.FarCount), "Near/Far counters track Near wearer");

        StepAtDistance(21f);
        Check.Equal(PersonLod.Near, presence.Fittings.LodFor(subject.Id), "21m stays Near inside hysteresis band");

        StepAtDistance(24f);
        Check.Equal(PersonLod.Far, presence.Fittings.LodFor(subject.Id), "24m transitions cleanly to Far LOD");
        int farParts = presence.Fittings.FigureFor(subject.Id)!.PartCount;
        Check.That(farParts < nearParts && farParts >= 3, $"Far LOD drops near-only pieces (near={nearParts}, far={farParts})");
        Check.Equal((0, 1), (presence.Fittings.NearCount, presence.Fittings.FarCount), "Near/Far counters track Far wearer");
        PersonRenderStats farStats = presence.Fittings.ReadStats();
        Check.Equal((1, 0, 1, farParts), (farStats.ActiveWearers, farStats.NearWearers, farStats.FarWearers, farStats.DrawnParts),
            "ReadStats reports live PersonRenderStats accurately");

        StepAtDistance(20f);
        Check.Equal(PersonLod.Far, presence.Fittings.LodFor(subject.Id), "20m stays Far inside hysteresis band");

        StepAtDistance(18f);
        Check.Equal(PersonLod.Near, presence.Fittings.LodFor(subject.Id), "18m transitions back to Near LOD");
        Check.Equal(nearParts, presence.Fittings.FigureFor(subject.Id)!.PartCount, "returning to Near restores full piece count");

        StepAtDistance(230f);
        Check.Equal(0, presence.Fittings.Count, "230m culls fitted resident cleanly past CullMetres");
        Check.That(!presence.ResourcesReady && presence.ActiveBodyCount == 0,
            "culled fitted resident does not fall back to rusty-parahuman bundle");
    }
    finally
    {
        if (presence is not null)
        {
            host.Call(engine =>
            {
                presence.ReleaseTown();
                engine.Graphics.PublishSnapshot(ReadOnlySpan<AppearanceFact>.Empty);
                presence.AfterAppearanceSnapshot(drawn: false);
                presence.Dispose();
            });
        }
    }
});

Check.Section("WorkplaceMatcher binds Wandering settlement workers to TownWorkplaces and WanderingPeopleDays buildings (#13442)", () =>
{
    FittedFrame[] frames = FittedFrame.Read(content.ReadText(FittedWardrobe.Catalog), content.ReadText(FittedWardrobe.Bodies));
    WardrobeCatalog catalog = people.BuildWardrobeCatalog(frames);

    // 1. Real Port Lee, Stonebridge (river town with mill), Cedar Run (village), and Cairn Post (trading post).
    Settlement[] settlements =
    [
        Seated("Port Lee", SettlementKind.Port, -183_800, 133_400, capital: true, farmed: false),
        Seated("Stonebridge", SettlementKind.Town, -122_780, 110_810, farmed: true),
        Seated("Cedar Run", SettlementKind.Village, -90_000, 75_000, farmed: true),
        Seated("Cairn Post", SettlementKind.TradingPost, 45_000, -15_000, farmed: false, inland: true),
    ];

    foreach (Settlement settlement in settlements)
    {
        TownSite site = TownSite.For(settlement, towns, Flat)!;
        TownRoster roster = TownPopulation.Resolve(TestWorldSeed, site, towns, $"valley:{settlement.Name}", culture, people);
        WorkplaceReport report = TownPopulation.MatchWorkplaces(roster, site.Plan, towns, people, catalog);
        Check.That(report.Assigned.Count > 0, $"{settlement.Name} matches workers to settlement buildings via WorkplaceMatcher");

        // Non-workplace trades (homemaker, townsfolk, traveller) are skipped cleanly.
        Check.That(report.Assigned.All(a => a.Trade is not ("homemaker" or "townsfolk" or "traveller")),
            $"{settlement.Name} skips non-workplace trades cleanly");
        Check.That(report.Unplaced.All(u => u.Trade is not ("homemaker" or "townsfolk" or "traveller")),
            $"{settlement.Name} never flags non-workplace trades as unplaced");

        // Verify WanderingPeopleDays exposes live town buildings with workplace rooms alongside InnSeat/HomeSeat.
        TownAnchorSet anchors = TownAnchors.Build(site, towns);
        WanderingPeopleDays days = new(TestWorldSeed, anchors, people);
        PlacePeopleSpec spec = WanderingResidents.BuildPlaceSpec(roster, people, pinResolvedResidents: true);
        IReadOnlyList<DrawnPerson> drawn = WanderingResidents.GeneratePlace(catalog, spec);
        WorkplaceReport liveReport = days.MatchWorkplaces(drawn, catalog);
        Check.That(liveReport.Assigned.Count > 0, $"{settlement.Name} WanderingPeopleDays.MatchWorkplaces binds workers to live Buildings");
    }

    // 2. Explicit capacity, HomeKind preference, shift sharing, and Unplaced worker reporting.
    PlacePeopleSpec workSpec = new(
        Place: "work-check",
        Seed: 19UL,
        People: "english",
        Named:
        [
            new PlaceResidentSpec("inn-1", "innkeeper", Name: "Mara Alder", HomeKind: "service.inn"),
            new PlaceResidentSpec("inn-2", "tavern-hand", Name: "Hollis Barrow"),
            new PlaceResidentSpec("prov-1", "provisioner", Name: "Caleb Dunn", HomeKind: "shop.provisioner"),
            new PlaceResidentSpec("prov-2", "provisioner", Name: "Hannah Fletcher", HomeKind: "shop.trading-house"),
            new PlaceResidentSpec("mill-1", "millwright", Name: "Bram Garrett"),
            new PlaceResidentSpec("home-1", "homemaker", Name: "Clara Harlow"),
        ]);
    IReadOnlyList<DrawnPerson> workers = WanderingResidents.GeneratePlace(catalog, workSpec);

    WorldsBuilding[] townBuildings =
    [
        new WorldsBuilding(1, "0,0/inn", "service.inn", [new WorldsRoomFor(TownWorkplaces.InnWork, 1)]),
        new WorldsBuilding(2, "0,1/trading", "shop.trading-house", TownWorkplaces.RoomsForContainer("shop.trading-house")),
        new WorldsBuilding(3, "1,0/provisioner", "shop.provisioner", TownWorkplaces.RoomsForContainer("shop.provisioner")),
    ];

    WorkplaceReport matched = TownWorkplaces.Match(workers, catalog, townBuildings);
    Check.That(!matched.AllPlaced, "missing mill building reports millwright as explicitly unplaced");
    Check.Equal(4, matched.Assigned.Count, "4 workers placed across inn, provisioner, and trading-house");
    Check.Equal(1, matched.Unplaced.Count, "only millwright is unplaced (homemaker skipped cleanly)");
    Check.Equal("mill-1", matched.Unplaced[0].PersonId, "millwright reported explicitly in Unplaced");
    Check.That(matched.Assigned.Single(a => a.PersonId == "prov-1").BuildingNumber == 3
        && matched.Assigned.Single(a => a.PersonId == "prov-2").BuildingNumber == 2,
        "HomeKind preference places each provisioner at their own shop/trading-house");
    Check.That(!matched.Assigned.Single(a => a.PersonId == "inn-1").SharedSlot
        && matched.Assigned.Single(a => a.PersonId == "inn-2").SharedSlot,
        "inn fills free capacity first then shares shift slot cleanly when full");
});

Check.Section("PlacePeopleGenerator drives live FittedResidents ancestry, eyewear traits, PieceAssemblyPlanner, and PersonRecipeBuilder (#13442 R13442-1)", () =>
{
    FittedFrame[] frames = FittedFrame.Read(content.ReadText(FittedWardrobe.Catalog), content.ReadText(FittedWardrobe.Bodies));
    WardrobeCatalog baseCatalog = people.BuildWardrobeCatalog(frames);
    WardrobeAssetLayout layout = WanderingResidents.BuildAssetLayout(frames, people);

    Settlement port = Seated("Port Lee", SettlementKind.Port, -183_800, 133_400, capital: true, farmed: false);
    TownSite portSite = TownSite.For(port, towns, Flat)!;
    TownRoster portRoster = TownPopulation.Resolve(TestWorldSeed, portSite, towns, "valley:Port Lee", culture, people);
    Vector3 origin = new((float)portSite.Frame.X, 0f, (float)portSite.Frame.Z);
    Vector3 arrival = new((float)portSite.Arrival.X, (float)PadHeight, (float)portSite.Arrival.Z);

    // Include visiting notables alongside local town adults and children to prove special cases stay intact.
    IReadOnlyList<ResolvedNotable> notables = WorldNotables.ResolveAll(TestWorldSeed, [port], people);
    PersonRecord firstAdult = portRoster.People.First(p => p.AgeBand != PersonAgeBand.Child);
    PersonRecord[] notableVisitors = [.. notables.Take(2).Select(n => firstAdult with
    {
        Id = n.Notable.Id,
        Origin = PersonOriginKind.Notable,
        GivenName = n.Notable.GivenName,
        Surname = n.Notable.Surname,
        Gender = n.Notable.Gender,
        AgeBand = n.Notable.AgeBand,
        RoleId = n.Notable.RoleId,
        ScheduleId = n.Notable.ScheduleId,
        Shading = n.Notable.Shading,
        TraditionId = n.Notable.TraditionId,
        RecipeSeed = n.Notable.RecipeSeed,
        Look = n.Notable.Look,
    })];
    TownRoster activeRoster = portRoster with { People = [.. portRoster.People, .. notableVisitors] };

    // 1. Live production PeoplePresence + FittedResidents path (with peopleCatalog wired as in CraftSurviveProduct).
    using EngineTestHost host = EngineTestHost.Create(new EngineTestHostOptions { Content = files });
    PeoplePresence? presence = null;
    try
    {
        host.Call(engine =>
        {
            presence = new PeoplePresence(engine, w => w - origin, people.Archetypes, people.Animations, deferredBodies: false, peopleCatalog: people);
            presence.Fittings.Cast(activeRoster, new Lazy<FittedFrame[]>(() => frames), reset: true);
        });

        PlacePeopleSpec expectedSpec = WanderingResidents.BuildPlaceSpec(activeRoster, people, pinResolvedResidents: true);
        Dictionary<string, DrawnPerson> expectedByHex = WanderingResidents.GeneratePlace(baseCatalog, expectedSpec)
            .ToDictionary(d => d.Id, StringComparer.Ordinal);

        PersonRecord[] localAdults = [.. activeRoster.People.Where(p => p.AgeBand != PersonAgeBand.Child && p.Origin == PersonOriginKind.TownSlot)];
        PersonRecord[] localChildren = [.. activeRoster.People.Where(p => p.AgeBand == PersonAgeBand.Child)];
        PersonRecord[] visitingNotables = [.. activeRoster.People.Where(p => p.Origin == PersonOriginKind.Notable)];
        Check.That(localAdults.Length > 10 && localChildren.Length > 0 && visitingNotables.Length > 0,
            $"Port Lee active roster exercises local adults ({localAdults.Length}), children ({localChildren.Length}), and notables ({visitingNotables.Length})");

        foreach (PersonRecord adult in localAdults)
        {
            FittedLook liveLook = presence!.FittedFor(adult.Id)!;
            DrawnPerson? liveDrawn = presence.Fittings.DrawnFor(adult.Id);
            DrawnPerson rawDrawn = expectedByHex[adult.Id.ShortHex];

            Check.That(liveLook.Drawn is not null && liveDrawn == liveLook.Drawn,
                $"live adult {adult.FullName} carries synchronized DrawnPerson from PlacePeopleGenerator");
            Check.Equal(adult.Id.ShortHex, liveDrawn!.Id, "live DrawnPerson preserves Wandering deterministic PersonId");
            Check.Equal(adult.RoleId, liveDrawn.Trade, "live DrawnPerson preserves Wandering trade");
            Check.Equal(rawDrawn.Ancestry, liveDrawn.Ancestry, "live adult preserves PlacePeopleGenerator ancestry draw");
            Check.Equal(rawDrawn.Ancestry, liveLook.Face.TownPool, "live adult's fitted face comes from PlacePeopleGenerator's drawn ancestry pool");
            Check.Equal(rawDrawn.Trait(WanderingResidents.TraitEyewear), liveLook.Kit?.Glasses,
                "live adult's fitted spectacles match PlacePeopleGenerator's eyewear trait draw");
        }

        // Children and visiting notables retain their dedicated special-case casting untouched.
        foreach (PersonRecord child in localChildren)
        {
            FittedLook childLook = presence!.FittedFor(child.Id)!;
            Check.That(childLook.Drawn is null && presence.Fittings.DrawnFor(child.Id) is null
                && childLook.Face.Age == child.Look.Childhood!.Id && childLook.Kit is null,
                $"child {child.FullName} stays on ChildFit without PlacePeopleGenerator override");
        }
        foreach (PersonRecord notable in visitingNotables)
        {
            FittedLook notableLook = presence!.FittedFor(notable.Id)!;
            Check.That(notableLook.Drawn is null && presence.Fittings.DrawnFor(notable.Id) is null
                && notableLook.Face.TownPool is null,
                $"notable {notable.FullName} stays on private SignatureFit");
        }

        // 2. Causal proof: changing PlacePeopleGenerator's AncestryWeights directly shifts live CastSettlement faces.
        WardrobeCatalog WithForcedAncestry(string forcedPool)
        {
            IReadOnlyDictionary<string, double> one = new Dictionary<string, double>(StringComparer.Ordinal) { [forcedPool] = 1000.0 };
            Dictionary<string, IReadOnlyDictionary<string, double>> weights = new(StringComparer.Ordinal) { ["default"] = one };
            foreach (string shading in people.Cultures.Shadings.Keys) weights[shading] = one;
            return baseCatalog with { AncestryWeights = weights };
        }

        Dictionary<PersonId, FittedLook> heartlandCast = WanderingResidents.CastSettlement(
            frames, portRoster, people, WithForcedAncestry("heartland"), out _);
        Dictionary<PersonId, FittedLook> iberianCast = WanderingResidents.CastSettlement(
            frames, portRoster, people, WithForcedAncestry("iberian"), out _);
        Check.That(localAdults.All(a => heartlandCast[a.Id].Face.TownPool == "heartland" && heartlandCast[a.Id].Drawn!.Ancestry == "heartland"),
            "forcing PlacePeopleGenerator ancestry to 'heartland' puts all live adult residents in the heartland face pool");
        Check.That(localAdults.All(a => iberianCast[a.Id].Face.TownPool == "iberian" && iberianCast[a.Id].Drawn!.Ancestry == "iberian"),
            "forcing PlacePeopleGenerator ancestry to 'iberian' puts all live adult residents in the iberian face pool");

        // 3. Causal proof: changing PlacePeopleGenerator's eyewear TraitGroupSpec directly changes live FittedLook, PieceAssemblyPlanner, and PersonRecipeBuilder.
        WardrobeCatalog WithForcedEyewear(string? forcedEyewear)
        {
            TraitGroupSpec orig = baseCatalog.TraitGroups![WanderingResidents.TraitEyewear];
            Dictionary<string, double> w = new(StringComparer.Ordinal)
            {
                [orig.NoneKey] = forcedEyewear is null ? 1000.0 : 0.0,
                ["round-spectacles"] = forcedEyewear == "round-spectacles" ? 1000.0 : 0.0,
                ["pince-nez-spectacles"] = forcedEyewear == "pince-nez-spectacles" ? 1000.0 : 0.0,
            };
            TraitGroupSpec updated = orig with
            {
                WeightsByOrigin = new Dictionary<string, IReadOnlyDictionary<string, double>>(StringComparer.Ordinal) { ["default"] = w },
                WeightAdjuster = null,
            };
            Dictionary<string, TraitGroupSpec> groups = new(baseCatalog.TraitGroups, StringComparer.Ordinal)
            {
                [WanderingResidents.TraitEyewear] = updated,
            };
            return baseCatalog with { TraitGroups = groups };
        }

        WardrobeCatalog forcedGlassesCatalog = WithForcedEyewear("pince-nez-spectacles");
        WardrobeCatalog forcedPlainCatalog = WithForcedEyewear(null);
        Dictionary<PersonId, FittedLook> glassesCast = WanderingResidents.CastSettlement(frames, portRoster, people, forcedGlassesCatalog, out _);
        Dictionary<PersonId, FittedLook> plainCast = WanderingResidents.CastSettlement(frames, portRoster, people, forcedPlainCatalog, out _);

        PersonRecord sampleAdult = localAdults[0];
        FittedLook withGlasses = glassesCast[sampleAdult.Id];
        FittedLook withoutGlasses = plainCast[sampleAdult.Id];
        Check.That(localAdults.All(a => glassesCast[a.Id].Kit?.Glasses == "pince-nez-spectacles"),
            "forcing PlacePeopleGenerator eyewear trait puts pince-nez-spectacles on all live adult residents");
        Check.That(localAdults.All(a => plainCast[a.Id].Kit?.Glasses is null),
            "forcing PlacePeopleGenerator eyewear trait to plain removes spectacles from all live adult residents");

        PersonAssemblyPlan nearGlassesPlan = WanderingResidents.PlanFittedLook(withGlasses, false, PersonLod.Near, forcedGlassesCatalog, layout);
        PersonAssemblyPlan farGlassesPlan = WanderingResidents.PlanFittedLook(withGlasses, false, PersonLod.Far, forcedGlassesCatalog, layout);
        PersonAssemblyPlan nearPlainPlan = WanderingResidents.PlanFittedLook(withoutGlasses, false, PersonLod.Near, forcedPlainCatalog, layout);
        string expectedGlassesMesh = $"{FittedWardrobe.Root}gear/{withGlasses.Face.Id}-pince-nez-spectacles.glb";
        Check.That(nearGlassesPlan.Pieces.Any(p => p.Slot == PersonPieceSlot.Ornament && p.MeshPath == expectedGlassesMesh),
            "PlanFittedLook consumes live DrawnPerson eyewear trait into Near assembly pieces");
        Check.That(!farGlassesPlan.Pieces.Any(p => p.MeshPath == expectedGlassesMesh),
            "Far LOD drops Near-only spectacles ornament cleanly");
        Check.That(!nearPlainPlan.Pieces.Any(p => p.MeshPath.Contains("spectacles", StringComparison.Ordinal)),
            "unmarked DrawnPerson emits no spectacles ornament in PlanFittedLook");

        string recipeWithGlasses = Encoding.UTF8.GetString(PersonRecipeBuilder.BuildUtf8(
            sampleAdult, people.Archetypes, includeGarments: true, ClothingWeatherTier.Fair, withGlasses.Drawn));
        string recipeWithoutGlasses = Encoding.UTF8.GetString(PersonRecipeBuilder.BuildUtf8(
            sampleAdult, people.Archetypes, includeGarments: true, ClothingWeatherTier.Fair, withoutGlasses.Drawn));
        Check.That(recipeWithGlasses.Contains("\"eyewear\":\"pince-nez-spectacles\"", StringComparison.Ordinal),
            "PersonRecipeBuilder honors DrawnPerson eyewear trait in generated parahuman/1 recipe");
        Check.That(!recipeWithoutGlasses.Contains("\"eyewear\":", StringComparison.Ordinal),
            "PersonRecipeBuilder omits eyewear when DrawnPerson eyewear trait is absent");

        // 4. Live Engine placement, ResetResident, and weather modulation preserve PlacePeopleGenerator's DrawnPerson & eyewear.
        PersonRecord liveSubject = localAdults.FirstOrDefault(a => presence!.FittedFor(a.Id)!.Kit?.Glasses is not null) ?? sampleAdult;
        FittedLook liveBefore = presence!.FittedFor(liveSubject.Id)!;
        FittedLook rainLook = PeopleWeatherClothing.ModulateFitted(frames, liveSubject, liveBefore, ClothingWeatherTier.Rain);
        FittedLook coldLook = PeopleWeatherClothing.ModulateFitted(frames, liveSubject, liveBefore, ClothingWeatherTier.Cold);
        Check.That(rainLook.Drawn is not null && coldLook.Drawn is not null
            && rainLook.Kit?.Glasses == liveBefore.Kit?.Glasses && coldLook.Kit?.Glasses == liveBefore.Kit?.Glasses,
            "Rain and Cold weather modulation preserve live DrawnPerson and eyewear trait");

        presence.Fittings.SetManual(liveSubject.Id, withGlasses);
        TownAnchor anchor = new("r13442-1-anchor", TownAnchorKind.WorkPost, (origin.X, PadHeight, origin.Z), 0f, 0, 0, "workpost", null, false);
        Vector3 pos = new(origin.X, (float)PadHeight, origin.Z);
        ActiveTownPersonSnapshot snap = new(liveSubject, TownPersonState.Anchored, pos, 0f, 0f, "default", "stand", anchor, anchor);
        host.Call(engine =>
        {
            presence.Sync(portSite.Key, [snap], pos + new Vector3(0f, 0f, 10f));
            presence.BeforeAppearanceSnapshot(drawn: true);
            engine.Graphics.PublishSnapshot(presence.Facts(visible: true));
            presence.AfterAppearanceSnapshot(drawn: true, deltaSeconds: 1d / 30d);
        });
        FittedFigure liveFig = presence.Fittings.FigureFor(liveSubject.Id)!;
        Check.That(liveFig.AssemblyPlan.Pieces.Any(p => p.MeshPath == $"{FittedWardrobe.Root}gear/{withGlasses.Face.Id}-pince-nez-spectacles.glb"),
            "live FittedFigure assembly plan renders PlacePeopleGenerator-drawn eyewear mesh");

        FittedLook resetLook = presence.Fittings.ResetResident(liveSubject, activeRoster, frames)!;
        Check.Equal(liveBefore, resetLook, "ResetResident restores the exact PlacePeopleGenerator-driven settlement look");
    }
    finally
    {
        if (presence is not null)
        {
            host.Call(engine =>
            {
                presence.ReleaseTown();
                engine.Graphics.PublishSnapshot(ReadOnlySpan<AppearanceFact>.Empty);
                presence.AfterAppearanceSnapshot(drawn: false);
                presence.Dispose();
            });
        }
    }
});

Check.Section("WorkplaceMatcher determines live TownPopulation.Resolve work anchors, post occupants, and scheduled anchors (#13442 R13442-2)", () =>
{
    // 1. Live Port Lee: live-in keepers keep their exact home building, while multi-quay dockhands are load-balanced by WorkplaceMatcher
    //    and both PeopleSchedulePolicy and WanderingPeopleDays send them to the matched building anchors.
    Settlement port = Seated("Port Lee", SettlementKind.Port, -183_800, 133_400, capital: true, farmed: false);
    TownSite portSite = TownSite.For(port, towns, Flat)!;
    TownRoster portRoster = TownPopulation.Resolve(TestWorldSeed, portSite, towns, "valley:Port Lee", culture, people);
    TownAnchorSet portAnchors = TownAnchors.Build(portSite, towns);

    // Every filled WorkPostRecord matches its assignee's live person.Work 1-to-1.
    foreach (WorkPostRecord post in portRoster.WorkPosts.Where(p => p.AssigneeId is not null))
    {
        PersonRecord holder = portRoster.Find(post.AssigneeId!.Value)!;
        Check.Equal(post.Anchor, holder.Work, $"WorkPostRecord {post.Id} matches holder {holder.FullName}'s live person.Work");
    }

    // Live-in rule preserved: innkeeper lives in and works at the exact same service.inn building.
    PersonRecord innKeeper = WorldNotables.ResolveServiceKeeper(portRoster, "inn")!;
    Check.That(innKeeper.Work is not null
        && innKeeper.Work.Column == innKeeper.Home.Column
        && innKeeper.Work.Row == innKeeper.Home.Row
        && innKeeper.Work.Slot == innKeeper.Home.Slot,
        "live-in innkeeper rule stays pinned to their exact home building");

    // Multi-quay load balancing: Port Lee has >= 2 quay cells; WorkplaceMatcher spreads dockhands across quays rather than packing one.
    var quayPosts = portRoster.WorkPosts.Where(p => p.Anchor.ContainerKey == "block.quay").ToArray();
    var quayGroups = quayPosts.GroupBy(p => TownAnchorSet.BaseBuildingKey(p.Anchor)).ToArray();
    Check.That(quayGroups.Length >= 2, $"Port Lee has multiple quay workplaces ({quayGroups.Length})");
    foreach (var qg in quayGroups)
        Check.That(qg.Any(p => p.AssigneeId is not null), $"quay {qg.Key} receives matched dockhand occupancy");

    // 2. Competing-building preference test where scan order disagrees with WorkplaceMatcher.PreferredBuildingKinds:
    //    Place lower-priority market-square (stall.butcher + stall.goods) at (0,0) BEFORE higher-priority village-market
    //    (shop.butcher + shop.goods) at (1,0), and village-yard (block.yard) at (0,0) BEFORE civic-hall (workshop) at (1,0).
    //    Constrain housing so there are strictly fewer adults than open posts — proving WorkplaceMatcher (not scan order!)
    //    decides which building gets the butcher, dry-goods-keeper, and carpenter, AND that live schedules walk them there.
    string constrainedSettlementsJson = content.ReadText(PeopleCatalog.SettlementsFile)
        .Replace("\"house.cottage\": {\n      \"housing\": {\n        \"kind\": \"family\",\n        \"minHousehold\": 1,\n        \"maxHousehold\": 4,",
            "\"house.cottage\": {\n      \"housing\": {\n        \"kind\": \"family\",\n        \"minHousehold\": 1,\n        \"maxHousehold\": 1,")
        .Replace("\"shop.butcher\": {\n      \"housing\": {\n        \"kind\": \"live-in\",\n        \"minHousehold\": 0,\n        \"maxHousehold\": 2,",
            "\"shop.butcher\": {\n      \"housing\": {\n        \"kind\": \"none\",\n        \"minHousehold\": 0,\n        \"maxHousehold\": 0,")
        .Replace("\"shop.goods\": {\n      \"housing\": {\n        \"kind\": \"live-in\",\n        \"minHousehold\": 0,\n        \"maxHousehold\": 2,",
            "\"shop.goods\": {\n      \"housing\": {\n        \"kind\": \"none\",\n        \"minHousehold\": 0,\n        \"maxHousehold\": 0,")
        .Replace("\"roles\": [\"butcher\", \"keeper\"],", "\"roles\": [\"butcher\"],")
        .Replace("\"roles\": [\"dry-goods-keeper\", \"keeper\"],", "\"roles\": [\"dry-goods-keeper\"],")
        .Replace("\"roles\": [\"carpenter\", \"labourer\"],", "\"roles\": [\"carpenter\"],")
        .Replace("\"workshop\": {\n      \"housing\": {\n        \"kind\": \"live-in\",\n        \"minHousehold\": 1,\n        \"maxHousehold\": 2,",
            "\"workshop\": {\n      \"housing\": {\n        \"kind\": \"none\",\n        \"minHousehold\": 0,\n        \"maxHousehold\": 0,")
        .Replace("\"chapel\": {\n      \"housing\": {\n        \"kind\": \"live-in\",\n        \"minHousehold\": 0,\n        \"maxHousehold\": 1,",
            "\"chapel\": {\n      \"housing\": {\n        \"kind\": \"none\",\n        \"minHousehold\": 0,\n        \"maxHousehold\": 0,");
    PeopleCatalog scarcePeople = PeopleCatalog.Read(
        constrainedSettlementsJson,
        content.ReadText(PeopleCatalog.RolesFile),
        content.ReadText(PeopleCatalog.CulturesFile),
        content.ReadText(PeopleCatalog.LooksFile),
        content.ReadText(PeopleCatalog.SchedulesFile),
        culture);

    // 2a. Butcher/goods preference on a 2x2 Village grid: stall.butcher + stall.goods at (0,0) vs shop.butcher + shop.goods at (1,0)
    //     with 2 single-adult houses-lot cells at (0,1) and (1,1) -> WorkplaceMatcher picks shop.butcher & shop.goods at (1,0)!
    Settlement marketTown = Seated("Preference Market", SettlementKind.Village, -81_000, 52_000, farmed: false);
    TownPlan marketPlan = TownPlanner.FromCells(marketTown, towns, "test-pref-market", 2, 2,
        [
            new PlanCell("market-square", 0, false),
            new PlanCell("village-market", 0, false),
            new PlanCell("houses-lot", 0, false),
            new PlanCell("houses-lot", 0, false),
        ],
        BlockSide.South)!;
    TownSite marketSite = TownSite.For(marketTown, towns, Flat)! with { Plan = marketPlan };
    TownRoster marketRoster = TownPopulation.Resolve(TestWorldSeed, marketSite, towns, "valley:Preference Market", culture, scarcePeople);
    TownAnchorSet marketAnchors = TownAnchors.Build(marketSite, towns);

    PersonRecord? matchedButcher = marketRoster.People.FirstOrDefault(p => p.RoleId == "butcher");
    PersonRecord? matchedGoods = marketRoster.People.FirstOrDefault(p => p.RoleId == "dry-goods-keeper");
    Check.That(matchedButcher is not null && matchedButcher.Work is not null && matchedGoods is not null && matchedGoods.Work is not null,
        "scarce preference settlement resolves both butcher and dry-goods-keeper with matched workplaces");
    Check.Equal("shop.butcher", matchedButcher!.Work!.ContainerKey,
        "WorkplaceMatcher assigns butcher to higher-priority shop.butcher at (1,0) rather than earlier stall.butcher at (0,0)");
    Check.Equal("shop.goods", matchedGoods!.Work!.ContainerKey,
        "WorkplaceMatcher assigns dry-goods-keeper to higher-priority shop.goods at (1,0) rather than earlier stall.goods at (0,0)");
    Check.That(marketRoster.WorkPosts.Single(p => p.Anchor.ContainerKey == "shop.butcher").AssigneeId == matchedButcher.Id
        && marketRoster.WorkPosts.Single(p => p.Anchor.ContainerKey == "stall.butcher").AssigneeId is null
        && marketRoster.WorkPosts.Single(p => p.Anchor.ContainerKey == "shop.goods").AssigneeId == matchedGoods.Id
        && marketRoster.WorkPosts.Single(p => p.Anchor.ContainerKey == "stall.goods").AssigneeId is null,
        "WorkPostRecord occupancy records matched shop.butcher & shop.goods and leaves lower-priority stalls unfilled");

    // Verify both PeopleSchedulePolicy and WanderingPeopleDays schedule the matched workers onto (1,0) shops at 10:00!
    WorldTime workHour = new(Day: 2, DayFraction: 10d / 24d);
    IReadOnlyList<ScheduledActivity> policyActs = PeopleSchedulePolicy.EvaluateTown(
        marketRoster, marketAnchors, scarcePeople, workHour, EnvironmentChannels.Clear, PeopleShelterElapsed.Settled);
    ScheduledActivity[] daysActs = WanderingPeopleDays.EvaluateAnalyticalTown(
        marketRoster, marketAnchors, scarcePeople, workHour, EnvironmentChannels.Clear, PeopleShelterElapsed.Settled);

    ScheduledActivity butcherPolicyAct = policyActs.Single(a => a.PersonId == matchedButcher.Id);
    ScheduledActivity butcherDaysAct = daysActs.Single(a => a.PersonId == matchedButcher.Id);
    ScheduledActivity goodsDaysAct = daysActs.Single(a => a.PersonId == matchedGoods.Id);
    Check.That(butcherPolicyAct.Anchor.Column == matchedButcher.Work.Column && butcherPolicyAct.Anchor.Row == matchedButcher.Work.Row
        && butcherPolicyAct.Anchor.Column == 0 && butcherPolicyAct.Anchor.Row == 1
        && butcherPolicyAct.Anchor.Slot == "butcher" && butcherPolicyAct.Anchor.ContainerKey == "shop.butcher",
        $"PeopleSchedulePolicy sends butcher to WorkplaceMatcher's shop.butcher anchor (got {butcherPolicyAct.Anchor.Id})");
    Check.That(butcherDaysAct.Anchor.Column == matchedButcher.Work.Column && butcherDaysAct.Anchor.Row == matchedButcher.Work.Row
        && butcherDaysAct.Anchor.Column == 0 && butcherDaysAct.Anchor.Row == 1
        && butcherDaysAct.Anchor.Slot == "butcher" && butcherDaysAct.Anchor.ContainerKey == "shop.butcher",
        $"WanderingPeopleDays sends butcher to WorkplaceMatcher's shop.butcher anchor (got {butcherDaysAct.Anchor.Id})");
    Check.That(goodsDaysAct.Anchor.Column == matchedGoods.Work.Column && goodsDaysAct.Anchor.Row == matchedGoods.Work.Row
        && goodsDaysAct.Anchor.Column == 0 && goodsDaysAct.Anchor.Row == 1
        && goodsDaysAct.Anchor.Slot == "goods" && goodsDaysAct.Anchor.ContainerKey == "shop.goods",
        $"WanderingPeopleDays sends dry-goods-keeper to WorkplaceMatcher's shop.goods anchor (got {goodsDaysAct.Anchor.Id})");

    // 2b. Carpenter preference: block.yard (0,0) vs workshop (1,0) -> WorkplaceMatcher picks workshop!
    Settlement craftTown = Seated("Preference Craft", SettlementKind.Village, -82_000, 53_000, farmed: false);
    TownPlan craftPlan = TownPlanner.FromCells(craftTown, towns, "test-pref-craft", 2, 1,
        [new PlanCell("village-yard", 0, false), new PlanCell("civic-hall", 0, false)],
        BlockSide.South)!;
    TownSite craftSite = TownSite.For(craftTown, towns, Flat)! with { Plan = craftPlan };
    TownRoster craftRoster = TownPopulation.Resolve(TestWorldSeed, craftSite, towns, "valley:Preference Craft", culture, scarcePeople);
    TownAnchorSet craftAnchors = TownAnchors.Build(craftSite, towns);

    PersonRecord? matchedCraftWorker = craftRoster.People.FirstOrDefault(p => p.RoleId == "carpenter" && p.Work is not null);
    Check.That(matchedCraftWorker is not null, "scarce craft settlement resolves a carpenter with a matched workplace");
    Check.Equal("workshop", matchedCraftWorker!.Work!.ContainerKey,
        "WorkplaceMatcher assigns carpenter to higher-priority workshop at (1,0) rather than earlier block.yard at (0,0)");
    Check.Equal(1, matchedCraftWorker.Work.Column, "matched carpenter works in col 1 (civic-hall workshop)");
    Check.That(craftRoster.WorkPosts.Any(p => p.Anchor.ContainerKey == "workshop" && p.AssigneeId == matchedCraftWorker.Id),
        "WorkPostRecord records the matched carpenter in workshop");

    ScheduledActivity craftDaysAct = WanderingPeopleDays.EvaluateAnalyticalTown(
        craftRoster, craftAnchors, scarcePeople, workHour, EnvironmentChannels.Clear, PeopleShelterElapsed.Settled)
        .Single(a => a.PersonId == matchedCraftWorker.Id);
    Check.That(craftDaysAct.Anchor.Column == 1 && craftDaysAct.Anchor.Slot == "workshop" && craftDaysAct.Anchor.ContainerKey == "workshop",
        $"WanderingPeopleDays schedules carpenter onto WorkplaceMatcher's workshop anchor (got {craftDaysAct.Anchor.Id})");
});

return Check.Finish("People");

/// <summary>Minimal <see cref="IProductModule"/> running real <see cref="SurvivalRules.Advance"/> and <see cref="ProductSaveSlot{CarriedItems}"/> autosaves every 300 steps (#11666, #12510).</summary>
sealed class SurvivalSimTestModule(ProductSaveSlot<CarriedItems> slot, Func<Difficulty> difficulty) : IProductModule
{
    private const long SaveIntervalSteps = 300;
    private long lastSaveStep = long.MinValue;

    public SurvivalState State { get; private set; } = SurvivalState.Fresh;
    public int UpdateCount { get; private set; }
    public double TotalElapsedSeconds { get; private set; }

    public void Start() { }
    public void Restart() => State = SurvivalState.Fresh;

    public void Update(ProductStep step)
    {
        UpdateCount++;
        TotalElapsedSeconds += step.ElapsedSeconds;
        SurvivalStep next = SurvivalRules.Advance(
            State,
            new SurvivalFacts(Health: 100, MaximumHealth: 100, HeadSubmerged: false, Sprinting: false, Hurt: false, Weather: WeatherExposure.None),
            difficulty(),
            step.ElapsedSeconds);
        State = next.State;
        if (lastSaveStep == long.MinValue)
            lastSaveStep = step.Step - 100;
        else if (step.Step - lastSaveStep >= SaveIntervalSteps)
        {
            slot.Save(new CarriedItems([], [], [], State));
            lastSaveStep = step.Step;
        }
    }

    public void Dispose() => slot.Save(new CarriedItems([], [], [], State));
}

/// <summary>Minimal <see cref="IProductModule"/> exercising <see cref="SaveManifest.WaterStage"/> 6-game-hour periodic autosaves (#11666).</summary>
sealed class RiverAutosaveTestModule(ProductSaveSlot<RiverStageState> slot, Func<double> clockHours) : IProductModule
{
    private const double SaveEveryHours = 6d;
    private double lastSavedHours = double.NaN;

    public void Start() { }
    public void Restart() { }

    public void Update(ProductStep step)
    {
        double now = clockHours();
        if (double.IsNaN(lastSavedHours) || now - lastSavedHours >= SaveEveryHours)
        {
            slot.Save(new RiverStageState(now, [1.0], [0.0], [0.0], [0.0]));
            lastSavedHours = now;
        }
    }

    public void Dispose() => slot.Save(new RiverStageState(clockHours(), [1.0], [0.0], [0.0], [0.0]));
}
