using System.Numerics;
using CraftSurvive.Game.Modules.Combat;
using CraftSurvive.Game.Modules.Creatures;
using CraftSurvive.Game.Modules.Wildlife;

namespace CraftSurvive.Game.Tests;

/// <summary>
/// Run L: cave life and ruin life fight where they meet (#12610). The fights are written down like every other run; what the
/// rules promise about them is checked besides.
/// </summary>
internal static class FoeRuns
{
    private const string Collector = "collector", Rats = "seep-rat";

    /// <summary>Set down so, a creature is up and looks for the player for some seconds. Otherwise it lies down, and no foe goes for it.</summary>
    private const string Up = "hunt";

    /// <summary>A fight is over within this long, or the two would stand and look at each other for ever.</summary>
    private const double FightSeconds = 180;

    /// <summary>Every kind that fights, in one of these: who of the ruin against whom of the caves, how many of each, and what it always came to.</summary>
    internal static readonly (string Ruin, int Ruined, string Cave, int Caved, string Always)[] Fights =
    [
        // #13246 R13246-1 & #13266: living cave predators adopt RustyWorlds Courage (waver on wounds & visible pack
        // losses while steadfast Prime ruin constructs fight on without wavering); all 12 fights finish cleanly.
        (Collector, 1, Rats, 5, "38EFE36D7C8FF065"),
        ("reaper", 1, "draft-hound", 3, "03167E2E7816E9CD"),
        ("stilt-pack", 5, "mouldback", 1, "5702A20ED2E56B56"),
        ("skitterer", 1, "root-adder", 1, "0362967E3379364C"),
        ("wall-runner", 1, "stalk-bill", 1, "F3715B09D5BE76FB"),
        ("carrier", 1, "hummock", 2, "9509C892BF9E58BF"),
        ("threshold-lurker", 1, "drop-sloth", 1, "FCA1E215EED6EF77"),
        ("shard-dweller", 1, "salt-monitor", 1, "D94CC402AD311312"),
        ("brood-skitterer", 6, "plume-neck", 1, "33FE425CCB6A797E"),
        (Collector, 1, "glass-courser", 2, "9CA4CA892AAA922F"),
        ("skitterer", 1, "drowner", 1, "0D3145DD2A75100F"),
        ("stilt-pack", 5, "ribbon-stalker", 1, "863E7C88884D3693"),
    ];

    internal static readonly (string Name, Action<Arena> Play)[] Rules =
    [
        ("L-sides", WhoTakesSides),
        ("L-choice", Choice),
        ("L-at-rest", AtRest),
        ("L-woken", Woken),
        ("L-nearer", Nearer),
        ("L-first-sight", FirstSight),
        ("L-after-player", AfterPlayer),
        ("L-hurt-last", HurtLast),
        ("L-tenders", Tenders),
        ("L-wall", Wall),
        ("L-above-ground", AboveGround),
        ("L-no-way", NoWay),
        ("L-ledge", Ledge),
    ];

    /// <summary>The player is behind the wall and sees nothing of it: two kinds stand up some way apart, and one side dies.</summary>
    internal static void Fight(Grounds grounds, string ruin, int ruined, string cave, int caved, string always)
    {
        using Arena arena = new(grounds, $"L-{ruin}-{cave}");
        Hide(arena);
        arena.Place(ruin, 14, 42, ruined, Up);
        arena.Place(cave, 26, 48, caved, Up);
        arena.AwaitWallWays();
        int Left(string kind) => arena.Seen.Count(one => one.Kind == kind);
        bool over = arena.Stand(FightSeconds, until: () => Left(ruin) == 0 || Left(cave) == 0);
        arena.Note($"over after {arena.Step} steps with {Left(ruin)} {ruin} and {Left(cave)} {cave} left");
        Check.That(over, $"{ruin} and {cave} fight until one side is dead: {Health(arena)}");
        Check.That(arena.Fallen > 0, "the dead lie where they fell");
        arena.Stand(20);
        Check.That(arena.Seen.All(one => one.Foe is null && one.Does is "Resting" or "Idle"), $"whoever is left comes to rest: {string.Join(", ", arena.Seen.Select(one => $"{one.Kind} {one.Does}"))}");
        Check.Equal((0L, 0), (arena.Player.Progress.Experience, arena.Player.Vitals.State.Defeats), "the player has nothing of it");
        arena.End(always);
    }

    /// <summary>The player is on the other side of the wall, near enough for a fight, and no creature sees them.</summary>
    private static void Hide(Arena arena)
    {
        arena.Jump(20, 66);
        arena.Unseen(10 * FightSeconds);
    }

    internal static void Rule(Grounds grounds, string name)
    {
        using Arena arena = new(grounds, name);
        Rules.Single(rule => rule.Name == name).Play(arena);
    }

    private static string Health(Arena arena) => string.Join(", ", arena.Seen.Select(one => $"{one.Kind} {one.Does} {one.Health} at {one.At.X:F1},{one.At.Z:F1}{(one.Foe is int foe ? $" after {foe}" : "")}"));

    private static bool Fighting(Arena arena) => arena.Seen.Any(one => one.Foe is not null);

    private static bool Unhurt(Arena arena, IReadOnlyList<CreatureModule.SeenCreature> before) =>
        before.All(was => arena.Seen.Any(one => one.Number == was.Number && one.Health == was.Health));

    /// <summary>What lives in caves and what bites in ruins take sides, and nothing else that hunts.</summary>
    private static void WhoTakesSides(Arena arena)
    {
        WildlifeCatalog catalog = arena.Wildlife.SeenCatalog;
        string Of(string side) => string.Join(' ', catalog.Kinds.Where(kind => WildlifeSides.Of(catalog, kind) == side).Select(kind => kind.Id).Order());
        Check.Equal("draft-hound drop-sloth drowner glass-courser hummock mouldback plume-neck ribbon-stalker root-adder salt-monitor seep-rat stalk-bill", Of(WildlifeSides.Cave), "cave life");
        Check.Equal("brood-skitterer carrier collector reaper shard-dweller skitterer stilt-pack threshold-lurker wall-runner", Of(WildlifeSides.Ruin), "ruin life that bites");
    }

    /// <summary>The bare rules of whom to go for, how near to come and what a bite reaches.</summary>
    private static void Choice(Arena arena)
    {
        Check.That(QuarryRules.PrefersFoe(9, foeHurtIt: false, playerMetres: null, playerHurtIt: false, after: QuarryChoice.Nobody), "a foe, when it knows nothing of the player");
        Check.That(QuarryRules.PrefersFoe(9, foeHurtIt: true, playerMetres: 2, playerHurtIt: false, after: QuarryChoice.Nobody), "the foe that bit it, though the player is nearer");
        Check.That(!QuarryRules.PrefersFoe(2, foeHurtIt: false, playerMetres: 9, playerHurtIt: true, after: QuarryChoice.Foe), "the player who struck it, though a foe is nearer");
        Check.That(QuarryRules.PrefersFoe(5, foeHurtIt: false, playerMetres: 9, playerHurtIt: false, after: QuarryChoice.Nobody), "else the nearer one");
        Check.That(QuarryRules.PrefersFoe(8.9, foeHurtIt: false, playerMetres: 9, playerHurtIt: false, after: QuarryChoice.Nobody), "by however little, when it is after neither yet");
        Check.That(!QuarryRules.PrefersFoe(9, foeHurtIt: false, playerMetres: 8.9, playerHurtIt: false, after: QuarryChoice.Nobody), "and the player as well");
        Check.That(!QuarryRules.PrefersFoe(8, foeHurtIt: false, playerMetres: 9, playerHurtIt: false, after: QuarryChoice.Player), "one that is after the player doesn't leave them for a metre's sake");
        Check.That(QuarryRules.PrefersFoe(9, foeHurtIt: false, playerMetres: 8, playerHurtIt: false, after: QuarryChoice.Foe), "nor a foe for the player");

        // A body three metres long and one wide at the origin, looking along x: one comes nearer its middle at its flank.
        Vector2 At(float x, float y) => QuarryRules.NearSide(new Vector2(x, y), Vector2.Zero, Vector2.UnitX, 3, 1);
        Check.That(Vector2.Distance(new Vector2(1.2f, 0), At(10, 0)) < 0.01f && Vector2.Distance(new Vector2(0, 0.2f), At(0, 10)) < 0.01f, $"its near side: {At(10, 0)} and {At(0, 10)}");
        Check.Equal(new Vector2(0.5f, 0), At(0.5f, 0), "one that stands in it is there");

        Check.That(QuarryRules.Level(0, 1, 0, 1) && QuarryRules.Level(0, 1, 1.4f, 1), "a bite reaches a body beside it, and one a little higher");
        Check.That(!QuarryRules.Level(0, 1, 3, 1) && !QuarryRules.Level(3, 1, 0, 1), "and none on the ceiling, or on the floor under its ledge");
    }

    /// <summary>Two at rest side by side leave each other be.</summary>
    private static void AtRest(Arena arena)
    {
        Hide(arena);
        arena.Place(Collector, 20, 44, start: "rest");
        arena.Place(Rats, 23, 46, 4, "rest");
        arena.Stand(20);
        Check.That(!Fighting(arena) && arena.Seen.All(one => one.Does == "Resting"), $"nobody at rest is bothered: {Health(arena)}");
    }

    /// <summary>One at rest wakes to a foe that is up as near as it would to the player, and its pack with it; further off it sleeps on.</summary>
    private static void Woken(Arena arena)
    {
        Hide(arena);
        arena.Place(Rats, 20, 40, 4, "rest");
        arena.Place(Collector, 20, 51, start: Up);
        arena.Stand(8);
        Check.That(!Fighting(arena) && arena.Seen.All(one => one.Kind == Collector || one.Does == "Resting"), $"eleven metres off nobody wakes: {Health(arena)}");
        arena.Place("skitterer", 20, 45, start: Up);
        Check.That(arena.Stand(3, until: () => arena.Seen.Count(one => one.Kind == Rats && one.Foe is not null) == 4), $"one that comes near wakes them all: {Health(arena)}");
    }

    /// <summary>With the player and a foe both there it goes for the nearer one.</summary>
    private static void Nearer(Arena arena)
    {
        arena.Jump(40, 54);
        arena.Place(Collector, 40, 40, start: Up);
        arena.Place("mouldback", 40, 30, start: Up);
        arena.Stand(1);
        Check.That(One(arena, Collector).Foe == One(arena, "mouldback").Number, $"the foe is nearer: {Health(arena)}");
        arena.Jump(43, 40);
        arena.Stand(1.5);
        Check.That(One(arena, Collector).Foe is null, $"now the player is: {Health(arena)}");
    }

    /// <summary>One that sees the player and a foe for the first time goes for the nearer one, though it be by a metre.</summary>
    private static void FirstSight(Arena arena)
    {
        arena.Jump(40, 50);
        arena.Place(Collector, 40, 40, start: Up);
        arena.Place("mouldback", 40, 30.5f, start: Up);
        arena.Stand(0.5, until: () => One(arena, Collector).Foe is not null);
        Check.That(One(arena, Collector).Foe == One(arena, "mouldback").Number, $"the foe is a little nearer: {Health(arena)}");
    }

    /// <summary>One that was after the player when a foe came keeps to them, unless the foe is nearer by a good deal.</summary>
    private static void AfterPlayer(Arena arena)
    {
        arena.Jump(40, 50);
        arena.Place(Collector, 40, 40, start: Up);
        arena.Stand(0.5);
        arena.Place("mouldback", 40, 30.5f, start: Up);
        arena.Stand(0.5);
        Check.That(One(arena, Collector).Foe is null, $"it was after the player when the foe came: {Health(arena)}");
    }

    /// <summary>It turns on whoever hurt it last.</summary>
    private static void HurtLast(Arena arena)
    {
        arena.Weapon(WeaponCatalog.FlintlockPistolId);
        arena.Jump(40, 52);
        arena.Place("reaper", 40, 40, start: Up);
        arena.Place("hummock", 44, 38, start: Up);
        arena.Stand(6, until: () => One(arena, "hummock").Health < Whole(arena, "hummock"));
        Check.That(One(arena, "reaper").Foe is not null, $"the two fight: {Health(arena)}");
        int whole = One(arena, "reaper").Health;
        for (int shots = 0; shots < 12 && One(arena, "reaper").Foe is not null; shots++) arena.Strike("reaper", until: () => One(arena, "reaper").Foe is null);
        Check.That(One(arena, "reaper").Health < whole && One(arena, "reaper").Foe is null, $"shot, it goes for the player: {Health(arena)}");
        Check.That(arena.Stand(20, until: () => One(arena, "reaper").Foe is not null), $"bitten again, it turns back to the hummock: {Health(arena)}");
    }

    /// <summary>Those that tend a ruin, and its fixtures, are nobody's foes.</summary>
    private static void Tenders(Arena arena)
    {
        string[] kinds = ["mender", "chime-grazer", "channel-sifter", "brood-bearer", "niche-unfolder", "vault-filter", "folding-bower", "brood-vessel"];
        Hide(arena);
        for (int i = 0; i < kinds.Length; i++) arena.Place(kinds[i], 6 + (i * 4), 45, start: Up);
        arena.Place("mouldback", 14, 41, start: Up);
        arena.Place(Rats, 26, 41, 4, Up);
        IReadOnlyList<CreatureModule.SeenCreature> before = arena.Seen;
        arena.Stand(20);
        Check.That(!Fighting(arena) && Unhurt(arena, before), $"cave life leaves them alone, and they it: {Health(arena)}");
    }

    /// <summary>A wall between two hides them from one another.</summary>
    private static void Wall(Arena arena)
    {
        Hide(arena);
        arena.Place(Collector, 20, 57, start: Up);
        arena.Place("mouldback", 20, 64, start: Up);
        arena.Stand(10);
        Check.That(!Fighting(arena), $"nobody sees through a wall: {Health(arena)}");
    }

    /// <summary>What hunts above ground has no foes, among its own or below.</summary>
    private static void AboveGround(Arena arena)
    {
        Hide(arena);
        arena.Place("axe-beak", 14, 40, start: Up);
        arena.Place("gaunt", 20, 40, start: Up);
        arena.Place(Collector, 14, 46, start: Up);
        arena.Stand(10);
        Check.That(!Fighting(arena), $"nobody fights: {Health(arena)}");
    }

    /// <summary>Too far from the player for ways to be worked out nobody fights, and all lie down again.</summary>
    private static void NoWay(Arena arena)
    {
        arena.Jump(60, 40);
        arena.Unseen(FightSeconds);
        arena.Place(Collector, 20, 20, start: Up);
        arena.Place("mouldback", 32, 20, start: Up);
        IReadOnlyList<CreatureModule.SeenCreature> before = arena.Seen;
        arena.Stand(20);
        Check.That(!Fighting(arena) && Unhurt(arena, before) && arena.Seen.All(one => one.Does == "Resting"), $"nobody fights so far from the player: {Health(arena)}");
    }

    /// <summary>One stands right over the other on a ledge: neither can bite, so they let each other be, and both lie down again.</summary>
    private static void Ledge(Arena arena)
    {
        arena.Jump(70, 78);
        arena.Unseen(FightSeconds);
        arena.Place(Collector, Grounds.LedgeX + 1, Grounds.LedgeZ + 3, start: Up, up: Grounds.LedgeMetres);
        arena.Place("root-adder", Grounds.LedgeX - 1.5f, Grounds.LedgeZ + 3, start: Up);
        IReadOnlyList<CreatureModule.SeenCreature> before = arena.Seen;
        arena.Stand(1);
        Check.That(Fighting(arena), $"they see each other: {Health(arena)}");
        arena.Stand(25, until: () => arena.Seen.All(one => one.Does == "Resting"));
        Check.That(!Fighting(arena) && Unhurt(arena, before) && arena.Seen.All(one => one.Does == "Resting"), $"and lie down: {Health(arena)}");
    }

    private static CreatureModule.SeenCreature One(Arena arena, string kind) => arena.Seen.Single(one => one.Kind == kind);

    private static int Whole(Arena arena, string kind) => arena.Wildlife.SeenKind(kind).MaximumHealth;

    /// <summary>On the land, where kills are paid for: what one animal kills pays nobody, and a last blow of the player's pays them.</summary>
    internal static void Paid(Grounds grounds)
    {
        Vector2 home = new(24, 24), beside = new(30, 24);
        HerdRecord ruin = new($"{Collector}@test#0", Collector, home, 1), cave = new($"{Rats}@test#0", Rats, beside, 4);
        using Arena arena = new(grounds, "L-paid");
        arena.Outside(new Vector2(-110, -110), loaded: [home, beside]);
        arena.Admit(ruin, alive: 1);
        arena.Admit(cave, alive: 4);
        arena.PutBeside(home, 7);
        arena.Unseen(FightSeconds);
        arena.Advance();
        arena.Rouse();
        for (int i = 0; i < 60 * 90 && arena.OfHome(cave).Count == 4 && arena.OfHome(ruin).Count == 1; i++) arena.Advance();
        Check.That(arena.OfHome(cave).Count < 4 || arena.OfHome(ruin).Count < 1, $"they meet on the land and one dies: {Health(arena)}; {arena.Creatures.Readout()}");
        Check.Equal(0L, arena.Player.Progress.Experience, "nobody is paid for what an animal killed");
        CreatureModule.SeenCreature last = arena.Seen[0];
        arena.Hurt(last, last.Health);
        Check.That(arena.Player.Progress.Experience > 0, "the last blow is the player's, and so is the reward");
    }
}
