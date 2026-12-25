using System.Numerics;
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
        ("S-lost", Lost),
        ("S-eyes", Eyes),
        ("S-bite", arena => Bite(arena, "reaper")),
        ("S-bite-hears", arena => Bite(arena, Hears)),
        ("S-bite-foe", BiteFoe),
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

    /// <summary>A hunter that loses the player behind the wall looks for them where it saw them last, gives up, and lies down.</summary>
    private static void Lost(Arena arena)
    {
        arena.Jump(AlongWall, 48);
        arena.Place(Collector, AlongWall, 40, start: Up);
        arena.Stand(1);
        Check.That(Only(arena).Does is "Alert" or "Pursuing" or "Attacking", $"it hunts: {How(arena)}");
        arena.Jump(AlongWall, 63);
        arena.Advance(2);
        Check.That(Only(arena).Does == "Searching", $"it has lost them: {How(arena)}");
        float nearest = float.MaxValue;
        bool resting = arena.Stand(12, until: () =>
        {
            CreatureModule.SeenCreature it = Only(arena);
            nearest = MathF.Min(nearest, Vector2.Distance(new Vector2(it.At.X, it.At.Z), new Vector2(AlongWall, 48)));
            return it.Does == "Resting";
        });
        Check.That(nearest < 1.5f, $"it went where it saw them last: {nearest:F1} m from there; {How(arena)}");
        Check.That(resting, $"it gave up: {How(arena)}");
        arena.Stand(5);
        Check.That(Only(arena).Does == "Resting", $"and stays so, with the player on the other side of the wall: {How(arena)}");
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
