using System.Numerics;
using CraftSurvive.Game.Modules.Combat;
using CraftSurvive.Game.Modules.Creatures;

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
}
