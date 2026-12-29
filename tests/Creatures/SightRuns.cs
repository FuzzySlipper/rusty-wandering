using System.Numerics;
using CraftSurvive.Game.Modules.Combat;
using CraftSurvive.Game.Modules.Creatures;
using CraftSurvive.Game.Modules.Noticing;
using CraftSurvive.Game.Modules.People;
using CraftSurvive.Game.Modules.Things;
using CraftSurvive.Game.Modules.Wildlife;
using CraftSurvive.Game.Modules.World;
using Rusty.Engine;
using RustyWorlds.Actors;
using RustyWorlds.Between;
using RustyWorlds.Developing;
using RustyWorlds.Noticing;
using RustyWorlds.Playing;
using RustyWorlds.Walking;

namespace CraftSurvive.Game.Tests;

/// <summary>What stands between hides the player from a hunter, and stops its bite (#12708). Every place is in the hall, with its wall and the one doorway in it.</summary>
internal static class SightRuns
{
    private const string Up = "hunt", AtRest = "rest", Hears = "needle-mouth", Collector = "collector";

    /// <summary>Along the wall, far from its doorway; and how near to it each side stands to be in reach of the other.</summary>
    private const float AlongWall = 20, NearSide = 59.3f, FarSide = 61.4f;

    /// <summary>In the doorway, in view of the whole hall.</summary>
    private const float DoorwayX = 48, DoorwayZ = 58;

    internal static readonly (string Name, Action<Arena> Play)[] Rules =
    [
        ("S-asleep", Asleep),
        ("S-up", Awake),
        ("S-pack", Pack),
        ("S-lost", arena => Lost(arena, Collector, "Resting")),
        ("S-lost-axe-beak", arena => Lost(arena, "axe-beak", "Idle")),
        ("S-lost-gaunt", arena => Lost(arena, "gaunt", "Idle")),
        ("S-eyes", Eyes),
        ("S-smoke-cover", SmokeCover),
        ("S-bite", arena => Bite(arena, "reaper")),
        ("S-bite-hears", arena => Bite(arena, Hears)),
        ("S-bite-foe", BiteFoe),
        ("S-drop", arena => Drop(arena, kind: null)),
        ("S-drop-foe", arena => Drop(arena, kind: "hummock")),
        ("S-seizes", arena => Reaches(arena, "niche-unfolder")),
        ("S-stings", arena => Reaches(arena, "vault-filter")),
        ("S-shuts", arena => Reaches(arena, "folding-bower")),
        ("S-hears", Heard),
        ("S-noticing", SharedNoticing),
    ];

    internal static void Rule(Grounds grounds, string name)
    {
        using Arena arena = new(grounds, name);
        Rules.Single(rule => rule.Name == name).Play(arena);
    }

    private static CreatureModule.SeenCreature Only(Arena arena) => arena.Seen.Single();

    private static string How(Arena arena) => string.Join(", ", arena.Seen.Select(one => $"{one.Kind} {one.Does} {one.Health} at {one.At.X:F1},{one.At.Z:F1}")) + $"; the player at {arena.PlayerAt.X:F1},{arena.PlayerAt.Y:F1} with {arena.Player.Vitals.State.Health}";

    /// <summary>One lies at rest near the wall: the player on its other side doesn't wake it, and does as near as that on its own.</summary>
    private static void Asleep(Arena arena)
    {
        arena.Jump(AlongWall, 63);
        arena.Place(Collector, AlongWall, 57, start: AtRest);
        arena.Stand(5);
        Check.That(Only(arena).Does == "Resting", $"it sleeps on behind the wall: {How(arena)}");
        arena.Jump(AlongWall, 51);
        arena.Stand(1);
        Check.That(Only(arena).Does != "Resting", $"it wakes to the player before it: {How(arena)}");
    }

    /// <summary>One that is up knows nothing of the player behind the wall, and hunts them once they step into the doorway.</summary>
    private static void Awake(Arena arena)
    {
        arena.Jump(DoorwayX - 10, 66);
        arena.Place("axe-beak", DoorwayX, 40);
        arena.Stand(5);
        Check.That(Only(arena).Does == "Idle", $"it knows nothing of the player: {How(arena)}");
        arena.Walk(DoorwayX, 64);
        arena.Walk(DoorwayX, DoorwayZ, until: () => Only(arena).Does != "Idle");
        Check.That(Only(arena).Does != "Idle", $"it sees them in the doorway: {How(arena)}");
    }

    /// <summary>A pack isn't called by one that only has the player behind a wall.</summary>
    private static void Pack(Arena arena)
    {
        arena.Jump(AlongWall, 63);
        arena.Place("seep-rat", AlongWall, 57, 4, AtRest);
        arena.Stand(5);
        Check.That(arena.Seen.All(one => one.Does == "Resting"), $"none of them stirs: {How(arena)}");
        arena.Jump(AlongWall, 52);
        arena.Stand(1);
        Check.That(arena.Seen.All(one => one.Does != "Resting"), $"and all come once one sees the player: {How(arena)}");
    }

    /// <summary>A hunter that loses the player behind the wall looks for them where it saw them last, and gives up.</summary>
    /// <param name="calm">What it does then: lie down, or stand about above ground.</param>
    private static void Lost(Arena arena, string kind, string calm)
    {
        arena.Jump(AlongWall, 48);
        arena.Place(kind, AlongWall, 40, start: Up);
        arena.Stand(1);
        Check.That(Only(arena).Does is "Alert" or "Pursuing" or "Attacking", $"it hunts: {How(arena)}");
        arena.Jump(AlongWall, 63);
        arena.Advance(2);
        Check.That(Only(arena).Does == "Searching", $"it has lost them: {How(arena)}");
        float nearest = float.MaxValue;
        bool gaveUp = arena.Stand(12, until: () =>
        {
            CreatureModule.SeenCreature it = Only(arena);
            nearest = MathF.Min(nearest, Vector2.Distance(new Vector2(it.At.X, it.At.Z), new Vector2(AlongWall, 48)));
            return it.Does == calm;
        });
        Check.That(nearest < 1.5f, $"it went where it saw them last: {nearest:F1} m from there; {How(arena)}");
        Check.That(gaveUp, $"it gave up: {How(arena)}");
        arena.Stand(5);
        Check.That(Only(arena).Does == calm, $"and stays so, with the player on the other side of the wall: {How(arena)}");
    }

    /// <summary>Those of an ambush know that somebody is there: they come and look, though they don't see the player (#12746), and then give up.</summary>
    /// <param name="pasture">A world whose ground at home isn't too steep to walk.</param>
    internal static void Ambush(Grounds pasture)
    {
        const int Of = 2;
        const float Loaded = 40, Near = 4;
        using Arena arena = new(pasture, "S-ambush");
        arena.Outside(Vector2.Zero, loaded: [new(-Loaded, 0), new(Loaded, 0), new(0, -Loaded), new(0, Loaded)]);
        arena.StandOn(new Vector2(0.5f, 0.5f));
        arena.Unseen(600);
        arena.Ambush(Of);
        Check.That(arena.Stand(10, until: () => arena.Seen.Count == Of), $"they are set down: {How(arena)}");
        Dictionary<string, float> nearest = [];
        bool gaveUp = arena.Stand(30, until: () =>
        {
            foreach (CreatureModule.SeenCreature one in arena.Seen)
                nearest[one.Name] = MathF.Min(nearest.GetValueOrDefault(one.Name, float.MaxValue), Vector2.Distance(new Vector2(one.At.X, one.At.Z), arena.PlayerAt));
            return arena.Seen.All(one => one.Does == "Idle");
        });
        Check.That(nearest.Values.All(metres => metres < Near), $"both came to look: {string.Join(" and ", nearest.Values.Select(metres => $"{metres:F1} m"))} at the nearest; {How(arena)}");
        Check.That(gaveUp, $"and gave up: {How(arena)}");
    }

    /// <summary>One sees a player whose eyes look over an edge, though it hides the rest of them, and none who stands further back.</summary>
    private static void Eyes(Arena arena)
    {
        // The hall stands a metre along in its session, and the ledge with it.
        const float Edge = Grounds.LedgeX + 1, Beside = Grounds.LedgeZ + 3;
        arena.Unseen(1);
        arena.Place("gaunt", Edge - 4, Beside);
        arena.Jump(Edge + 5.5f, Beside, Grounds.LedgeMetres);
        arena.Stand(2);
        Check.That(Only(arena).Does == "Idle", $"the ledge hides the player: {How(arena)}");
        arena.Jump(Edge + 3, Beside, Grounds.LedgeMetres);
        arena.Stand(0.5);
        Check.That(Only(arena).Does != "Idle", $"their eyes are over it: {How(arena)}");
    }

    /// <summary>
    /// Behind a low ledge with only the eyes exposed, a smoke plume hiding the eyes ray MUST hide the player even
    /// when the ledge-blocked middle ray reads 1.0 transmittance; clearing the eyes ray restores sight, and blind
    /// fog foes still hear the player through smoke (R12436-2).
    /// </summary>
    private static void SmokeCover(Arena arena)
    {
        const float Edge = Grounds.LedgeX + 1, Beside = Grounds.LedgeZ + 3;
        float middleTransmittance = 1f;
        float eyesTransmittance = 0.05f;
        SightLineMask observedMask = SightLineMask.None;
        bool filterInvokedForFogFoe = false;

        arena.Creatures.FilterSeeingBySmoke = (_, _, observers, _, _, seeing) =>
        {
            foreach ((int id, Vector3 _, SightLineMask clearLines) in observers)
            {
                if (arena.Seen.Any(c => c.Kind == Hears && c.Name.EndsWith($"#{id}", StringComparison.Ordinal)))
                {
                    filterInvokedForFogFoe = true;
                }

                observedMask |= clearLines;
                if (!PowderSmokeRules.SeesThroughSmoke(clearLines, middleTransmittance, eyesTransmittance))
                {
                    seeing.Remove(id);
                }
            }
        };

        try
        {
            arena.Unseen(1);
            arena.Place("gaunt", Edge - 4, Beside);
            arena.Jump(Edge + 3, Beside, Grounds.LedgeMetres);
            arena.Stand(2);
            Check.Equal(SightLineMask.Eyes, observedMask, $"only the eyes ray clears the low ledge (got {observedMask})");
            Check.That(Only(arena).Does == "Idle", $"eyes-only smoke hides a player behind a low ledge even with middle transmittance=1.0: {How(arena)}");

            // Once smoke over the eyes clears, the gaunt sees the player over the ledge even if middle transmittance is 0.
            middleTransmittance = 0f;
            eyesTransmittance = 0.90f;
            arena.Stand(0.5);
            Check.That(Only(arena).Does != "Idle", $"clearing the eyes smoke restores sight over the ledge: {How(arena)}");

            // Blind fog foe hearing stays intact even when smoke blocks every sightline.
            arena.Clear();
            middleTransmittance = 0f;
            eyesTransmittance = 0f;
            arena.Mist = true;
            arena.Jump(DoorwayX - 6, 66);
            arena.Place(Hears, DoorwayX - 6, 54, start: AtRest);
            arena.Walk(DoorwayX - 14, 66, run: true);
            Check.That(Only(arena).Does != "Resting", $"fog foe still hears a running player through opaque smoke: {How(arena)}");
            Check.That(!filterInvokedForFogFoe, "smoke sight filter leaves blind fog foes untouched");
        }
        finally
        {
            arena.Creatures.FilterSeeingBySmoke = null;
        }
    }

    /// <summary>No bite reaches a player on the other side of the wall, near as they are.</summary>
    private static void Bite(Arena arena, string kind)
    {
        bool Hurt() => arena.Player.Vitals.State.Health < arena.Player.Vitals.MaximumHealth;
        arena.Mist = true;
        arena.Jump(AlongWall, FarSide);
        arena.Place(kind, AlongWall, NearSide, start: Up);
        arena.Rouse();
        Check.That(!arena.Stand(6, until: Hurt), $"no {kind} bites through the wall: {How(arena)}");
        // On its own side it does, though they run about, which one that hears them needs.
        arena.Jump(AlongWall, NearSide - 2);
        for (int i = 0; i < 10 && !Hurt(); i++) arena.Walk(AlongWall + (i % 2 == 0 ? 6 : 0), NearSide - 4, run: true, until: Hurt);
        Check.That(Hurt(), $"it does on its own side: {How(arena)}");
    }

    /// <summary>A bite begun at another creature is lost when the wall comes between before the jaws close.</summary>
    private static void BiteFoe(Arena arena)
    {
        arena.Jump(40, 40);
        arena.Unseen(600);
        arena.Place("reaper", AlongWall, NearSide, start: Up);
        arena.Place("hummock", AlongWall, NearSide - 3, start: Up);
        CreatureModule.SeenCreature Of(string kind) => arena.Seen.Single(one => one.Kind == kind);
        for (int bites = 0; bites < 6; bites++)
        {
            Check.That(arena.Stand(20, until: () => Of("reaper").Shows == "Bite"), $"it bites: {How(arena)}");
            int health = Of("hummock").Health;
            arena.Shift(Of("hummock"), AlongWall, FarSide + 0.4f);
            arena.Stand(0.6);
            Check.Equal(health, Of("hummock").Health, $"bite {bites + 1} doesn't reach through the wall");
            arena.Shift(Of("hummock"), AlongWall, NearSide - 2.5f);
        }
    }

    /// <summary>
    /// A wall runner that drops from the ceiling hits nobody who has got behind the wall while it fell, and somebody as near to
    /// it in the open (R12708-1).
    /// </summary>
    /// <param name="kind">The kind it drops onto; null for the player.</param>
    private static void Drop(Arena arena, string? kind)
    {
        const string Runner = "wall-runner";
        const float Lands = 59.5f, Under = 58.6f, Apart = 1.9f, JustOver = 1.5f;
        foreach ((float to, bool hits, string where) in new[] { (Lands + Apart, false, "behind the wall"), (Lands - Apart, true, "in the open") })
        {
            CreatureModule.SeenCreature Of(string which) => arena.Seen.Single(one => one.Kind == which);
            void Put(float z)
            {
                if (kind is null) arena.Jump(AlongWall, z);
                else arena.Shift(Of(kind), AlongWall, z);
            }

            arena.Jump(40, 40);
            if (kind is not null)
            {
                arena.Unseen(600);
                arena.Place(kind, AlongWall, Under, start: Up);
            }

            arena.Place(Runner, AlongWall, Lands, start: AtRest);
            // It takes hold of the ceiling before anyone is near.
            arena.Advance();
            if (kind is null)
            {
                // The hall's ceiling is higher than one at rest looks down.
                arena.Jump(AlongWall, Under);
                arena.Rouse();
            }

            // The moment before it lands, so that it has no time to think again.
            bool Landing() => arena.Creatures.SeenDrop(Of(Runner)) is { Falling: true } drop && drop.Height < arena.Player.WorldFeetPosition.Y + JustOver;
            Check.That(arena.Stand(20, until: Landing), $"it drops: {How(arena)}");
            Put(to);
            arena.Stand(5, until: () => !arena.Creatures.SeenDrop(Of(Runner)).Falling);
            (_, _, long begun, long hit) = arena.Creatures.SeenDrop(Of(Runner));
            Check.Equal((1L, hits ? 1L : 0L), (begun, hit), $"it lands on nobody but the one it can reach, {where}: {How(arena)}");
            arena.Clear();
        }
    }

    /// <summary>What is rooted reaches nobody through the wall, and somebody as near to it on its own side.</summary>
    private static void Reaches(Arena arena, string kind)
    {
        const float Rooted = 59.95f, Apart = 1.45f;
        string Acts() => $"{Only(arena).Does} {arena.Player.Hazards.SeizedBy} {arena.Player.Vitals.State.Health}";
        arena.Jump(AlongWall, Rooted + Apart);
        arena.Place(kind, AlongWall, Rooted);
        string still = Acts();
        Check.That(!arena.Stand(6, until: () => Acts() != still), $"the {kind} does nothing to a player behind the wall: {How(arena)}");
        arena.Jump(AlongWall, Rooted - Apart);
        Check.That(arena.Stand(6, until: () => arena.Player.Vitals.State.Health < arena.Player.Vitals.MaximumHealth || arena.Player.Hazards.SeizedBy is not null), $"it does on its own side: {How(arena)}");
    }

    /// <summary>What hunts by hearing comes for a player it can't see.</summary>
    private static void Heard(Arena arena)
    {
        arena.Mist = true;
        arena.Jump(DoorwayX - 6, 66);
        arena.Place(Hears, DoorwayX - 6, 54, start: AtRest);
        arena.Walk(DoorwayX - 14, 66, run: true);
        Check.That(Only(arena).Does != "Resting", $"it heard them run behind the wall: {How(arena)}");
        bool through = false;
        for (int i = 0; i < 6 && !through; i++)
        {
            arena.Walk(DoorwayX - (i % 2 == 0 ? 6 : 14), 66, run: true);
            through = Only(arena).At.Z > 61;
        }

        Check.That(through, $"and came through the doorway: {How(arena)}");
    }

    /// <summary>
    /// End-to-end shared <see cref="WanderingNoticingModule"/> verification (#13112, R13112-1..R13112-4):
    /// shut swinging door occlusion via <see cref="WorldBarriers"/>, shared sight modifier (rain) driving actual
    /// hunter acquisition &amp; loss-of-sight search, shared hearing driving gunshot search and resting draft-hound
    /// downwind reduction, zero-chance puzzle creatures vs quarter-chance townsfolk/wildlife, cave ecology minding
    /// vs non-predatory wildlife, smoke-obscured vs clear-air town blow &amp; theft witnesses, trace mend/prune
    /// (#13123), codec round-trip, and overlay registration.
    /// </summary>
    private static void SharedNoticing(Arena arena)
    {
        double clock = 1000.0;
        WeatherAir air = default;
        float smokeTransmittance = 1f;
        Func<Vector3, Vector3, float>? customSmokeVisibility = null;
        List<NoticingPersonEntry> peopleEntries = [];
        List<NoticingWildlifeEntry> wildlifeEntries = [];
        List<(string ShortHex, RustyWorlds.Noticing.How How, bool Saw)> frightened = [];

        ToggleDoors hallDoors = new();
        WorldBarriers barriers = null!;
        arena.Call(engine => barriers = new WorldBarriers(
            engine.Spatial,
            () => arena.Player.Session,
            () => arena.Player.Session,
            doors: hallDoors));

        WanderingNoticingModule noticing = new(
            barriers: barriers,
            clockSeconds: () => clock,
            isOverworld: () => true,
            isNight: () => false,
            weatherAir: () => air,
            worldToLocal: w => w,
            localToWorld: l => l,
            smokeVisibility: (from, to) => customSmokeVisibility is not null ? customSmokeVisibility(from, to) : smokeTransmittance,
            smokeHidesTarget: PowderSmokeRules.HidesTarget,
            doorSealedBetween: arena.Creatures.IsDoorSealedBetween,
            sideAttitude: (a, b) => arena.Actors.Sides.Of(a, b))
        {
            ReadPlayer = () => new NoticingPlayerSnapshot(
                Place: "hall",
                LocalFeet: arena.Player.WorldFeetPosition,
                WorldFeet: arena.Player.WorldFeetPosition,
                SpeedMetresPerSecond: 3.5f,
                Crouched: false,
                Light: 1f,
                SporeMarked: false,
                InMist: false,
                Hidden: arena.Player.Vitals.IsDown || arena.Creatures.IsPlayerUnseen),
            GatherCreatures = arena.Creatures.GatherNoticingEntries,
            GatherWildlife = list => list.AddRange(wildlifeEntries),
            GatherPeople = list => list.AddRange(peopleEntries),
            OnCreatureSuspicious = arena.Creatures.SuspectFromNoticing,
            OnCreatureAlerted = arena.Creatures.AlertFromNoticing,
            OnPersonFrightened = (hex, how, saw) => frightened.Add((hex, how, saw)),
        };

        void StepNoticing(double seconds)
        {
            const double dt = 1d / Arena.StepsPerSecond;
            int ticks = Math.Max(1, (int)Math.Ceiling(seconds / dt));
            for (int i = 0; i < ticks; i++)
            {
                clock += dt;
                arena.Call(_ => noticing.Update(new ProductStep(arena.Step + i + 1, 1, dt)));
            }
        }

        try
        {
            // 1. Shut swinging door in shared WorldBarriers blocks shared Noticing & CreatureModule sight (#13108, #13112 R13112-1).
            Vector3 doorPos = arena.SpaceAt(DoorwayX, 60.5f);
            hallDoors.Set(
                new Door(
                    0x9001UL,
                    doorPos + new Vector3(-2.0f, 0f, -0.35f),
                    doorPos + new Vector3(2.0f, 3.5f, 0.35f),
                    Shut: true));
            arena.Creatures.ExtraSightColliders = barriers.ShutCollidersFor;
            arena.Creatures.Noticing = noticing;
            arena.BeforeCreatures = step =>
            {
                clock += step.ElapsedSeconds;
                noticing.Update(step);
            };
            arena.Call(_ => noticing.Start());

            arena.Jump(DoorwayX, 64);
            arena.Place("axe-beak", DoorwayX, 52);
            arena.Stand(2);
            Check.Equal("Idle", Only(arena).Does, $"shut swinging door blocks creature sight through doorway: {How(arena)}");

            // Opening the door drives shared Noticing through suspicion -> Knows -> active hunting.
            hallDoors.OpenAll();
            arena.Stand(1.5, until: () => Only(arena).Does is "Alert" or "Pursuing" or "Attacking");
            Check.That(Only(arena).Does is "Alert" or "Pursuing" or "Attacking",
                $"opening the door drives shared Noticing hunter acquisition: {How(arena)}");

            // Jumping behind the stone wall immediately triggers loss-of-sight search (R13112-1).
            arena.Jump(AlongWall, 64);
            arena.Advance(2);
            Check.Equal("Searching", Only(arena).Does, $"losing sight behind wall transitions to Searching: {How(arena)}");

            // 2. R13112-1: Shared sight modifier (heavy WeatherAir rain) actually prevents hunter acquisition at open 15 m range,
            //    and clearing the rain at the exact same range restores acquisition through shared Noticing!
            arena.Clear();
            air = new WeatherAir { Rain = 16f };
            arena.Jump(DoorwayX, 55);
            arena.Place("axe-beak", DoorwayX, 40);
            arena.Stand(3.0);
            Check.Equal("Idle", Only(arena).Does, $"heavy rain blocks open-sight hunter acquisition via shared Noticing (R13112-1): {How(arena)}");
            string axeId = WanderingNoticingIds.CreatureId(Only(arena).Number);
            string rainWhy = "";
            arena.Call(_ => rainWhy = noticing.ExplainWhy(axeId, WanderingNoticingIds.PlayerId));
            Check.That(rainWhy.Contains("rain", StringComparison.OrdinalIgnoreCase), $"ExplainWhy names WeatherHides rain influence: {rainWhy}");

            smokeTransmittance = 0.08f;
            string smokeRainWhy = "";
            arena.Call(_ => smokeRainWhy = noticing.ExplainWhy(axeId, WanderingNoticingIds.PlayerId));
            Check.That(smokeRainWhy.Contains(WanderingNoticingIds.InfluenceSmoke, StringComparison.Ordinal),
                $"ExplainWhy names smoke influence: {smokeRainWhy}");
            smokeTransmittance = 1f;

            // Clearing the rain at the exact same 15 m sightline lets shared Noticing acquire and hunt.
            air = default;
            string clearWhy = "";
            arena.Call(_ => clearWhy = noticing.ExplainWhy(axeId, WanderingNoticingIds.PlayerId));
            Check.That(!string.Equals(clearWhy, rainWhy, StringComparison.Ordinal), "clearing rain changes ExplainWhy output");
            arena.Stand(2.5, until: () => Only(arena).Does is "Alert" or "Pursuing" or "Attacking");
            Check.That(Only(arena).Does is "Alert" or "Pursuing" or "Attacking",
                $"clearing rain restores open-sight hunter acquisition via shared Noticing (R13112-1): {How(arena)}");

            // 2b. R13112-5: Dense smoke below PowderSmokeRules.SightHiddenBelow (0.18) acts as cover on geometry-clear rays
            //     when shared Noticing is bound — including behind the low ledge (eyes-only 0.05 smoke with middle=1.0),
            //     raising dense smoke (0.08) AFTER acquisition to break sight, and clearing smoke again to re-acquire!
            Check.Equal(PowderSmokeRules.SightHiddenBelow, WanderingNoticingIds.SmokeSightHiddenBelow,
                "shared Noticing smoke threshold stays aligned with PowderSmokeRules.SightHiddenBelow (0.18)");
            const float LedgeEdge = Grounds.LedgeX + 1, LedgeBeside = Grounds.LedgeZ + 3;
            float ledgeMidVis = 1.0f;
            float ledgeEyesVis = 0.05f;
            customSmokeVisibility = (_, to) =>
            {
                float eyeThresholdY = arena.Player.WorldFeetPosition.Y + (WanderingNoticingIds.PlayerStandingHeightMetres * 0.7f);
                return to.Y >= eyeThresholdY ? ledgeEyesVis : ledgeMidVis;
            };
            arena.Creatures.SmokeBlocksSight = (_, _, from, to) => PowderSmokeRules.HidesTarget(customSmokeVisibility(from, to));
            try
            {
                arena.Clear();
                arena.Unseen(1);
                arena.Place("gaunt", LedgeEdge - 4, LedgeBeside);
                arena.Jump(LedgeEdge + 3, LedgeBeside, Grounds.LedgeMetres);
                arena.Stand(2.5);
                Check.Equal("Idle", Only(arena).Does,
                    $"eyes-only 0.05 smoke (< 0.18) hides player behind low ledge with Noticing bound even when middle=1.0 (R13112-5): {How(arena)}");

                // Clearing eyes smoke restores acquisition over the ledge even when middle transmittance is 0.
                ledgeMidVis = 0f;
                ledgeEyesVis = 0.90f;
                arena.Stand(2.0, until: () => Only(arena).Does is "Alert" or "Pursuing" or "Attacking");
                Check.That(Only(arena).Does is "Alert" or "Pursuing" or "Attacking",
                    $"clearing eyes smoke over the ledge acquires through shared Noticing (R13112-5): {How(arena)}");

                // Raising a dense smoke bank (0.08 < 0.18, well above 0.01) AFTER acquisition breaks sight -> Searching!
                ledgeMidVis = 1.0f;
                ledgeEyesVis = 0.08f;
                arena.Stand(0.35);
                Check.Equal("Searching", Only(arena).Does,
                    $"raising dense 0.08 smoke after acquisition breaks shared Noticing sight into Searching (R13112-5): {How(arena)}");
                Check.That(!noticing.TryReadCreaturePlayerAwareness(Only(arena).Number, out _, out bool seeingAfterSmoke, out _) || !seeingAfterSmoke,
                    "WanderingNoticingModule.Sees drops Brought to 0 under 0.08 smoke (< 0.18) rather than keeping seeingNow true (R13112-5)");

                // Clearing the dense smoke again restores acquisition!
                ledgeMidVis = 0f;
                ledgeEyesVis = 0.90f;
                arena.Stand(2.0, until: () => Only(arena).Does is "Alert" or "Pursuing" or "Attacking");
                Check.That(Only(arena).Does is "Alert" or "Pursuing" or "Attacking",
                    $"clearing dense smoke again restores shared Noticing acquisition (R13112-5): {How(arena)}");

                // Blind fog foe still hears a running player through opaque smoke with Noticing bound.
                arena.Clear();
                ledgeMidVis = 0f;
                ledgeEyesVis = 0f;
                arena.Mist = true;
                arena.Jump(DoorwayX - 6, 66);
                arena.Place(Hears, DoorwayX - 6, 54, start: AtRest);
                arena.Walk(DoorwayX - 14, 66, run: true);
                Check.That(Only(arena).Does != "Resting",
                    $"blind fog foe still hears running player through opaque smoke with Noticing bound (R13112-5): {How(arena)}");
                arena.Mist = false;
            }
            finally
            {
                customSmokeVisibility = null;
                arena.Creatures.SmokeBlocksSight = null;
            }

            // 3a. Above-ground gunshot hearing alerts an unseen hunter behind the wall via shared Noticing.Sounds & Dawn.
            arena.Clear();
            arena.Jump(DoorwayX - 8, 66);
            arena.Place("axe-beak", DoorwayX - 8, 52);
            arena.Stand(1);
            Check.Equal("Idle", Only(arena).Does, "axe-beak behind wall starts idle");
            Vector3 shotWorld = arena.Player.WorldEyePosition;
            long shotId = 0;
            arena.Call(_ => shotId = noticing.ReportGunshot(shotWorld, shotWorld, powderGrams: 12f, weaponId: WeaponCatalog.FlintlockMusketId));
            Check.That(shotId > 0, "gunshot reports a valid happening id");
            Check.Equal("Searching", Only(arena).Does, $"unseen axe-beak hears gunshot via shared Noticing and searches toward it: {How(arena)}");
            arena.Stand(0.6); // allow Dawn (0.5s Warns) to commit shared Knowledge
            string creatureHolder = WanderingNoticingIds.CreatureId(Only(arena).Number);
            Check.That(noticing.TellKnowledge(creatureHolder).Contains("gunshot", StringComparison.OrdinalIgnoreCase),
                $"creature records heard gunshot in shared Knowledge via Dawn: {noticing.TellKnowledge(creatureHolder)}");

            // 3b. R13112-2: Resting draft-hound downwind of a sound gets directional Hears reduction and does NOT search,
            //     while the exact same sound at the exact same 10 m distance UPWIND wakes it into Searching!
            arena.Clear();
            arena.Jump(AlongWall, 80); // behind stone wall so sight cannot wake the hound
            arena.Place("draft-hound", 30, 40, start: AtRest, upwind: -Vector2.UnitY); // upwind = -Z, downwind = +Z
            arena.Stand(0.5);
            Check.Equal("Resting", Only(arena).Does, $"draft-hound starts resting: {How(arena)}");
            string houndHolder = WanderingNoticingIds.CreatureId(Only(arena).Number);

            // carry=40m: resting upwind effective = 40*0.45*1.0 = 18m; resting downwind effective = 40*0.45*0.3 = 5.4m.
            // At 10m downwind (between 5.4m and 18m), shared Hears rejects it -> hound stays Resting!
            Vector3 downwindSpot = arena.SpaceAt(30, 50) + (Vector3.UnitY * 0.5f);
            arena.Call(_ => noticing.EmitTestSound(downwindSpot, downwindSpot, carryMetres: 40f, label: "downwind-step"));
            arena.Stand(0.6);
            Check.Equal("Resting", Only(arena).Does,
                $"resting draft-hound downwind of a 40m sound at 10m stays Resting (R13112-2): {How(arena)}");
            Check.That(!noticing.TellKnowledge(houndHolder).Contains("downwind-step", StringComparison.OrdinalIgnoreCase),
                $"downwind sound writes no heard knowledge (R13112-2): {noticing.TellKnowledge(houndHolder)}");

            // Same 40m sound at 10m UPWIND is well inside 18m -> shared Sounds wakes the hound to Searching & records Knowledge!
            Vector3 upwindSpot = arena.SpaceAt(30, 30) + (Vector3.UnitY * 0.5f);
            arena.Call(_ => noticing.EmitTestSound(upwindSpot, upwindSpot, carryMetres: 40f, label: "upwind-step"));
            arena.Stand(0.6);
            Check.Equal("Searching", Only(arena).Does,
                $"resting draft-hound upwind of the same 40m sound at 10m wakes and searches (R13112-2): {How(arena)}");
            Check.That(noticing.TellKnowledge(houndHolder).Contains("upwind-step", StringComparison.OrdinalIgnoreCase),
                $"upwind sound commits heard knowledge through shared Noticing (R13112-2): {noticing.TellKnowledge(houndHolder)}");

            // 4. Puzzle creatures keep zero chance (Patch decision #1), while wildlife/townsfolk keep 0.25 chance.
            arena.Clear();
            arena.Jump(40, 80);
            arena.Place("draft-hound", 20, 40);
            arena.Place("needle-mouth", 26, 40);
            arena.Place("channel-sifter", 32, 40);
            arena.Place("mender", 38, 40);
            arena.Stand(0.1);
            foreach (CreatureModule.SeenCreature puzzle in arena.Seen)
            {
                Taking t = noticing.By(WanderingNoticingIds.CreatureId(puzzle.Number));
                Check.Equal(0f, t.Chance, $"puzzle creature '{puzzle.Kind}' keeps zero chance (Patch decision #1)");
            }

            // 5. Cave ecology minds freely while grazing wildlife never targets other wildlife.
            arena.Clear();
            arena.Place("collector", 20, 40, start: Up);
            arena.Place("seep-rat", 24, 40, start: Up);
            wildlifeEntries.Add(new NoticingWildlifeEntry("deer#0", 0, "giant-deer", new ActorId(9001), arena.SpaceAt(60, 40), arena.SpaceAt(60, 40), Vector3.UnitZ, new BodySize(0.5f, 1.5f), 50f, 20f, false));
            wildlifeEntries.Add(new NoticingWildlifeEntry("deer#1", 1, "giant-deer", new ActorId(9002), arena.SpaceAt(64, 40), arena.SpaceAt(64, 40), Vector3.UnitZ, new BodySize(0.5f, 1.5f), 50f, 20f, false));
            arena.Stand(0.1);
            int collectorNum = arena.Seen.Single(c => c.Kind == "collector").Number;
            int ratNum = arena.Seen.Single(c => c.Kind == "seep-rat").Number;
            Watcher collectorWatcher = new(WanderingNoticingIds.CreatureId(collectorNum), new Gaze(arena.SpaceAt(20, 40) + Vector3.UnitY, Vector3.UnitX));
            Subject ratSubject = new(new Thing(WanderingNoticingIds.CreatureId(ratNum), ThingKind.Someone, arena.SpaceAt(24, 40), new BodySize(0.4f, 0.8f)));
            Check.That(noticing.Minds(in collectorWatcher, in ratSubject), "hostile cave-vs-ruin creatures mind each other freely");

            Watcher deerWatcher = new(WanderingNoticingIds.WildlifeId("deer#0", 0), new Gaze(arena.SpaceAt(60, 40) + Vector3.UnitY, Vector3.UnitX));
            Subject otherDeer = new(new Thing(WanderingNoticingIds.WildlifeId("deer#1", 1), ThingKind.Someone, arena.SpaceAt(64, 40), new BodySize(0.5f, 1.5f)));
            Check.That(!noticing.Minds(in deerWatcher, in otherDeer), "grazing wildlife never minds other grazing wildlife");
            Check.Equal(0.25f, noticing.By(deerWatcher.Id).Chance, "wildlife uses 0.25 chance");

            // 6. R13112-4: Smoke-obscured outdoor witness 10 m away with clear geometry hears a blow without learning the attacker by sight,
            //    and does not witness a shop theft through opaque smoke; in clear air, an outdoor eyewitness identifies the attacker by sight!
            arena.Clear();
            arena.Jump(AlongWall + 1.2f, 50); // player stands right beside victim/counter
            PersonId victimId = new(0x1111_0001UL);
            PersonId smokeWitnessId = new(0x1111_0002UL);
            PersonId hiddenId = new(0x1111_0003UL);
            Vector3 victimPos = arena.SpaceAt(AlongWall, 50);
            Vector3 witnessPos = arena.SpaceAt(AlongWall + 10, 50);
            Vector3 hiddenPos = arena.SpaceAt(AlongWall, 88); // behind the stone wall AND beyond earshot
            peopleEntries.Add(new NoticingPersonEntry(victimId, "Margot", new ActorId(9101), victimPos, victimPos, Vector3.UnitZ, new BodySize(0.35f, 1.7f), false, false, false, false));
            peopleEntries.Add(new NoticingPersonEntry(smokeWitnessId, "Henri", new ActorId(9102), witnessPos, witnessPos, -Vector3.UnitX, new BodySize(0.35f, 1.7f), false, false, true, false));
            peopleEntries.Add(new NoticingPersonEntry(hiddenId, "Claire", new ActorId(9103), hiddenPos, hiddenPos, -Vector3.UnitZ, new BodySize(0.35f, 1.7f), false, false, false, false));
            string henriHolder = WanderingNoticingIds.PersonHolderId(smokeWitnessId);
            Check.Equal(0.25f, noticing.By(henriHolder).Chance, "townsperson uses 0.25 chance");

            // 6a. Opaque smoke (transmittance = 0) at 10 m clear geometry: Henri hears the blow, does NOT see who struck!
            smokeTransmittance = 0f;
            frightened.Clear();
            long smokeBlowId = 0;
            arena.Call(_ => smokeBlowId = noticing.ReportTownBlow(victimId, "Margot", victimPos, victimPos, landed: true));
            StepNoticing(0.6); // let Dawn commit Knowledge
            Check.That(frightened.Any(f => f.ShortHex == victimId.ShortHex), "victim takes fright in smoke");
            Check.That(frightened.Any(f => f.ShortHex == smokeWitnessId.ShortHex && f.How == RustyWorlds.Noticing.How.Heard && !f.Saw),
                "smoke-obscured witness 10m away takes fright by hearing only (R13112-4)");
            Check.That(!frightened.Any(f => f.ShortHex == smokeWitnessId.ShortHex && f.Saw),
                "smoke-obscured witness never reports seeing the blow (R13112-4)");
            IReadOnlyList<Learned> henriKnown = noticing.Knowledge.Of(henriHolder, clock);
            Check.That(henriKnown.Any(l => l.Account.Happening == smokeBlowId && l.How == RustyWorlds.Noticing.How.Heard && l.Account.By is null),
                $"smoke-obscured witness learns blow by hearing with unknown attacker (R13112-4): {noticing.TellKnowledge(henriHolder)}");
            Check.That(!henriKnown.Any(l => l.Account.Happening == smokeBlowId && (l.How == RustyWorlds.Noticing.How.Saw || l.Account.By is not null)),
                $"smoke-obscured witness never learns attacker identity by sight (R13112-4): {noticing.TellKnowledge(henriHolder)}");

            // Shop theft through opaque smoke also writes no How.Saw eyewitness knowledge.
            arena.Call(_ => noticing.ReportShopTheft("town:Port Lee/smoke-stall", "Smoke Stall", victimPos, victimPos, "Ration", 1));
            StepNoticing(0.6);
            Check.That(!noticing.Knowledge.Of(henriHolder, clock).Any(l => string.Equals(l.Account.What, WanderingNoticingIds.AccountStolen, StringComparison.Ordinal)),
                $"smoke-obscured witness does not see shop theft through opaque smoke (R13112-4): {noticing.TellKnowledge(henriHolder)}");
            noticing.MendShopTraces("town:Port Lee/smoke-stall");

            // 6b. Clear air (transmittance = 1) at 10 m clear geometry: eyewitness sees who struck and witnesses shop theft!
            smokeTransmittance = 1f;
            PersonId clearWitnessId = new(0x1111_0004UL);
            peopleEntries.Add(new NoticingPersonEntry(clearWitnessId, "Luc", new ActorId(9104), witnessPos, witnessPos, -Vector3.UnitX, new BodySize(0.35f, 1.7f), false, false, true, false));
            string lucHolder = WanderingNoticingIds.PersonHolderId(clearWitnessId);
            frightened.Clear();
            long blowId = 0;
            arena.Call(_ => blowId = noticing.ReportTownBlow(victimId, "Margot", victimPos, victimPos, landed: true));
            StepNoticing(0.6);
            Check.That(frightened.Any(f => f.ShortHex == victimId.ShortHex), "victim takes fright in clear air");
            Check.That(frightened.Any(f => f.ShortHex == clearWitnessId.ShortHex && f.How == RustyWorlds.Noticing.How.Saw && f.Saw),
                "unobstructed clear-air eyewitness sees blow");
            Check.That(!frightened.Any(f => f.ShortHex == hiddenId.ShortHex), "resident far behind stone wall is neither frightened nor told");
            Check.That(noticing.Knowledge.Of(lucHolder, clock).Any(l => l.Account.Happening == blowId
                    && l.How == RustyWorlds.Noticing.How.Saw
                    && string.Equals(l.Account.By, WanderingNoticingIds.PlayerId, StringComparison.Ordinal)),
                $"clear-air eyewitness identifies player by sight: {noticing.TellKnowledge(lucHolder)}");
            string followed = noticing.FollowHappening(blowId);
            Check.That(followed.Contains("Luc", StringComparison.Ordinal) && !followed.Contains("Claire", StringComparison.Ordinal),
                $"FollowHappening names clear-air eyewitness and excludes wall-occluded resident: {followed}");

            // 7. Shop theft in clear air leaves missing-goods trace, notifies unobstructed eyewitness via Shows, mends on restock, and prunes expired traces before save (#13123).
            arena.Call(_ => noticing.ReportShopTheft("town:Port Lee/provisioner", "Provisioner", victimPos, victimPos, "Ration", 2));
            StepNoticing(0.6);
            Check.That(noticing.ReadoutTraces().Contains(WanderingNoticingIds.TraceMissingGoods, StringComparison.Ordinal),
                "shop theft leaves a missing-goods trace");
            Check.That(noticing.TellKnowledge(lucHolder).Contains("counter", StringComparison.OrdinalIgnoreCase),
                $"unobstructed clear-air eyewitness records shop theft in Knowledge: {noticing.TellKnowledge(lucHolder)}");
            noticing.MendShopTraces("town:Port Lee/provisioner");
            Check.That(!noticing.ReadoutTraces().Contains(WanderingNoticingIds.TraceMissingGoods, StringComparison.Ordinal),
                "MendShopTraces clears mended missing-goods trace");

            // Leave an older trace, advance past MaxTraceLifetimeSeconds (half a game day, while 1-day witness memories still persist),
            // and prove CaptureSaveData prunes it via Traces.Forget (#13123).
            noticing.ReportSporeCloud(99, victimPos);
            clock += WanderingNoticingIds.MaxTraceLifetimeSeconds + 10.0;
            NoticingSaveData prunedSave = noticing.CaptureSaveData();
            Check.Equal(0, prunedSave.Traces.Each.Count, "CaptureSaveData calls Traces.Forget(now - MaxTraceLifetimeSeconds) before saving (#13123)");

            // Fresh trace + knowledge survive binary codec round-trip cleanly, while ephemeral creature:* noticers
            // are excluded and future-Looked persistent noticers are clamped on restore so reloads never freeze looks.
            noticing.ReportSporeCloud(100, victimPos);
            NoticingSaveData captured = noticing.CaptureSaveData();
            Check.That(captured.Noticers.All(n => !WanderingNoticingIds.TryParseCreatureId(n.Who, out _)),
                "CaptureSaveData excludes ephemeral per-session creature:* noticers");
            NoticingSaveData roundTripped = new NoticingStateCodec(new SaveIdentity(1, 0x13112UL)).Decode(
                new NoticingStateCodec(new SaveIdentity(1, 0x13112UL)).Encode(captured));
            Check.Equal(1, roundTripped.Traces.Each.Count, "fresh trace survives NoticingStateCodec round-trip");
            Check.That(roundTripped.Knowledge.Holders.Count > 0, "witness knowledge survives NoticingStateCodec round-trip");

            NoticingSaveData futureSkewed = roundTripped with
            {
                Noticers = [new Noticer(lucHolder, (long)Math.Ceiling((clock + 30.0) * RustyWorlds.Noticing.Noticing.Often), [], [])],
            };
            noticing.RestoreSaveData(futureSkewed);
            IReadOnlyList<Noticer> afterRestore = noticing.Live.Read();
            Check.That(afterRestore.All(n => n.Looked <= (long)Math.Floor(clock * RustyWorlds.Noticing.Noticing.Often)),
                "RestoreSaveData clamps any future-skewed Looked tick so reloaded watchers resume looking immediately");

            // 8. NoticingOverlay registers and draws cleanly under shared Overlays.
            IOverlay overlay = noticing.CreateOverlay();
            Check.Equal("noticing", overlay.Name, "WanderingNoticingModule overlay uses name 'noticing'");
            List<OverlaySetRequest> published = [];
            Overlays host = new(published.Add, _ => { });
            host.Are([overlay]);
            host.Switch("noticing", true);
            host.Draw("hall", victimPos, steps: 1, fromWithin: true);
            Check.Equal(1, published.Count, "NoticingOverlay publishes overlay items cleanly when switched on");
        }
        finally
        {
            arena.BeforeCreatures = null;
            arena.Creatures.ExtraSightColliders = null;
            arena.Creatures.SmokeBlocksSight = null;
            arena.Creatures.Noticing = null;
            noticing.Dispose();
        }
    }

    /// <summary>
    /// R13112-3: Live <see cref="WildlifeModule"/> grazing herd with shared <see cref="WanderingNoticingModule"/>
    /// behind solid cover vs clear sight at the exact same range within <c>ActMetres</c>.
    /// A stationary hidden player behind solid cover keeps the calm herd Calm, while clearing the cover at the
    /// exact same range drives Look -&gt; Warn -&gt; Respond on its normal timers.
    /// </summary>
    internal static void WildlifeCover(Grounds pasture)
    {
        using Pasture field = new(pasture, "S-wildlife-cover");
        ToggleDoors coverWall = new();
        WorldBarriers barriers = null!;
        field.Call(engine => barriers = new WorldBarriers(
            engine.Spatial,
            () => field.Player.Session,
            () => field.Player.Session,
            doors: coverWall));

        WeatherAir clearAir = default;
        WanderingNoticingModule noticing = new(
            barriers: barriers,
            clockSeconds: () => field.ClockSeconds,
            isOverworld: () => true,
            isNight: () => false,
            weatherAir: () => clearAir,
            worldToLocal: field.ToLocal,
            localToWorld: field.ToWorld)
        {
            ReadPlayer = () => new NoticingPlayerSnapshot(
                Place: WanderingNoticingIds.LandPlace,
                LocalFeet: field.ToLocal(field.Player.WorldFeetPosition),
                WorldFeet: field.Player.WorldFeetPosition,
                SpeedMetresPerSecond: 0f,
                Crouched: false,
                Light: 1f,
                SporeMarked: false,
                InMist: false,
                Hidden: field.Player.Vitals.IsDown),
            GatherWildlife = field.Wildlife.GatherNoticingEntries,
            OnWildlifeStartled = field.Wildlife.StartleFromNoticing,
        };

        try
        {
            // Erect a solid wall 2 m east of the stationary player before spawning the giant-deer herd 18 m east
            // (well inside giant-deer's 25 m ActMetres and 50 m NoticeMetres, while keeping every member clear on the far side).
            Vector3 playerLocal = field.ToLocal(field.Player.WorldFeetPosition);
            coverWall.Set(
                new Door(
                    0x9002UL,
                    playerLocal + new Vector3(1.5f, -6f, -60f),
                    playerLocal + new Vector3(2.5f, 14f, 60f),
                    Shut: true));

            field.Wildlife.Noticing = noticing;
            field.BeforeWildlife = step => noticing.Update(step);
            field.Call(_ => noticing.Start());

            field.Place("giant-deer", 18);
            Check.That(field.Seen.Count > 0, "giant-deer herd spawns within ActMetres");

            // Behind solid cover for 8s (well past LookSeconds=3 + WarnSeconds=2): every calm member stays Calm!
            field.Stand(8);
            Check.That(field.Seen.All(a => a.At.X > field.Player.WorldFeetPosition.X + 3f),
                "every deer remained on the far side of the solid cover wall");
            Check.That(field.Seen.All(a => a.Does == "Calm"),
                $"stationary player hidden behind solid cover keeps grazing herd Calm (R13112-3): {string.Join(", ", field.Seen.Select(a => $"{a.Name}={a.Does}"))}");

            // Remove the cover at the exact same range (player never moves): shared Noticing detects them and
            // drives Look -> Warn -> Respond on normal timers!
            coverWall.OpenAll();
            bool sawLook = false, sawWarn = false, sawRespond = false;
            field.Stand(12, until: () =>
            {
                if (field.Seen.Any(a => a.Does == "Look")) sawLook = true;
                if (field.Seen.Any(a => a.Does == "Warn")) sawWarn = true;
                if (field.Seen.Any(a => a.Does == "Respond")) sawRespond = true;
                return sawRespond;
            });
            Check.That(sawLook || sawWarn || sawRespond, "clear sight at same range wakes grazing herd into Look");
            Check.That(sawRespond,
                $"clear sight at the exact same range progresses grazing herd through Look/Warn to Respond (R13112-3): sawLook={sawLook} sawWarn={sawWarn} sawRespond={sawRespond} states=[{string.Join(", ", field.Seen.Select(a => $"{a.Name}={a.Does}"))}]");
        }
        finally
        {
            field.BeforeWildlife = null;
            field.Wildlife.Noticing = null;
            noticing.Dispose();
        }
    }

    private sealed class ToggleDoors : IDoors
    {
        private readonly List<Door> doors = [];
        public ulong Revision { get; private set; } = 1;
        public IReadOnlyList<Door> All => doors;

        internal void Set(params Door[] items)
        {
            doors.Clear();
            doors.AddRange(items);
            Revision++;
        }

        internal void OpenAll()
        {
            for (int i = 0; i < doors.Count; i++)
                doors[i] = doors[i] with { Shut = false };
            Revision++;
        }
    }
}
