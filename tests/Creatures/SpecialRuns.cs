using System.Numerics;
using CraftSurvive.Game.Modules.Combat;

namespace CraftSurvive.Game.Tests;

/// <summary>
/// Run F: the kinds that do something of their own to the player or the ruin, each until it is done, cut short by a blow,
/// slept through and ended by a death.
/// </summary>
internal static class SpecialRuns
{
    private const double TenMinutes = 600;

    /// <summary>Every run by name, with what it always came to (#13109: shared HitSteps knockback/stagger/powder burn).</summary>
    internal static readonly (string Name, Action<Arena> Play, string Always)[] All =
    [
        ("F-carrier-drinks", CarrierDrinks, "64760DC39EB8946F"),
        ("F-carrier-struck", CarrierStruck, "A73662DBA6BE5401"),
        ("F-carrier-loses-sight", CarrierLosesSight, "FBB4F1C8A42DE6DB"),
        ("F-carrier-asleep", CarrierAsleep, "C25961D1CADB64B2"),
        ("F-sifter-marks", SifterMarks, "1C64040AC5B20A8B"),
        ("F-sifter-struck", SifterStruck, "B287DBF290CE7ACD"),
        // #13182 (Rusty Worlds v0.1.105-dev #12954): closer split brood-skitterer takes MeleeCircle slot from farther unarrived holder at step 260.
        ("F-bearer-splits", BearerSplits, "375C8812201130BE"),
        ("F-bearer-struck", BearerStruck, "83F90BC318BA4DBB"),
        ("F-mender-seals", MenderSeals, "4DB9618566B126EA"),
        ("F-mender-struck", MenderStruck, "A187477C8062A226"),
        ("F-mender-asleep", MenderAsleep, "78388DD56B2D6068"),
        ("F-seal-cut-fresh", SealCutFresh, "41B5D6A998E09717"),
        ("F-seal-cut-hard", SealCutHard, "014EAFD730990DD7"),
        ("F-chime-rings", ChimeRings, "7DA0CD75527932CC"),
        ("F-chime-struck", ChimeStruck, "5E373CF983A5AFB6"),
        ("F-unfolder-holds", UnfolderHolds, "94AD67024AEF44EF"),
        ("F-unfolder-killed", UnfolderKilled, "07F9A9DB2177E8B1"),
        ("F-filter-stings", FilterStings, "BA1A22F1EF8D65C2"),
        ("F-bower-shuts", BowerShuts, "514F396ED6F6AE3B"),
        ("F-bower-asleep", BowerAsleep, "DBA7A11CF1BB2878"),
        // #13182 (Rusty Worlds v0.1.105-dev #12954): closer hatched brood-skitterer takes MeleeCircle slot from farther unarrived holder at step 4457.
        ("F-vessel-hatches", VesselHatches, "73E91B6748A8AB5B"),
        ("F-vessel-struck", VesselStruck, "01071BBD79D3DE6C"),
    ];

    internal static void Run(Grounds grounds, string name)
    {
        (_, Action<Arena> play, string always) = All.Single(run => run.Name == name);
        using Arena arena = new(grounds, name);
        play(arena);
        arena.End(always);
    }

    private static bool Lantern(Arena arena, string phase) => arena.Lantern.Phase.ToString() == phase;

    /// <summary>A carrier wakes to a player with a lit lantern, who then stands some way off.</summary>
    private static void MeetCarrier(Arena arena)
    {
        arena.Lantern.Carried = true;
        arena.Place("carrier", 48, 25);
        arena.Jump(48, 45);
        arena.Walk(48, 27, until: () => arena.Nearest()?.Does != "Resting");
    }

    private static void CarrierDrinks(Arena arena)
    {
        MeetCarrier(arena);
        arena.Stand(20, until: () => Lantern(arena, "Out"));
        arena.Note("the lantern is out");
        arena.Stand(40, until: () => Lantern(arena, "Guttering"));
        arena.Note("it drinks again");
        arena.Stand(10, until: () => Lantern(arena, "Out"));
        arena.Note("the player kills it while the lantern is out");
        arena.Fight(6, until: () => arena.Seen.Count == 0);
        arena.Stand(2);
    }

    private static void CarrierStruck(Arena arena)
    {
        MeetCarrier(arena);
        arena.Stand(20, until: () => Lantern(arena, "Guttering"));
        arena.Note("the player strikes it as it drinks");
        arena.Fight(6, until: () => !Lantern(arena, "Guttering"));
        arena.Stand(12);
    }

    private static void CarrierLosesSight(Arena arena)
    {
        MeetCarrier(arena);
        arena.Stand(20, until: () => Lantern(arena, "Guttering"));
        arena.Stand(1);
        arena.Note("the player is gone behind the wall");
        arena.Jump(12, 90);
        arena.Stand(16);
        arena.Note("the player comes back");
        arena.Jump(48, 45);
        arena.Stand(12);
    }

    private static void CarrierAsleep(Arena arena)
    {
        MeetCarrier(arena);
        arena.Stand(20, until: () => Lantern(arena, "Guttering"));
        arena.Stand(1);
        arena.Sleep(TenMinutes);
        arena.Stand(12);
    }

    private static void SifterMarks(Arena arena)
    {
        arena.Place("collector", 20, 12);
        arena.Place("reaper", 80, 8);
        arena.Place("seep-rat", 60, 14);
        arena.Place("channel-sifter", 48, 40);
        arena.Jump(48, 52);
        arena.Walk(48, 42, until: () => arena.Creatures.SeenAround().Any(thing => thing is { What: "clouds", Now: not "0" }));
        arena.Note("its spores hang in the air");
        arena.Walk(arena.Nearest("channel-sifter")!.Value.At.X, arena.Nearest("channel-sifter")!.Value.At.Z, seconds: 3, until: () => arena.Player.Hazards.Spores.Marked);
        arena.Stand(50);
        arena.Note("the mark is over");
        arena.Jump(12, 90);
        arena.Stand(20);
    }

    private static void SifterStruck(Arena arena)
    {
        arena.Weapon(WeaponCatalog.DirkId);
        arena.Place("channel-sifter", 48, 30);
        arena.Jump(48, 34);
        arena.Note("the player stabs it once, and lets it go");
        Wound(arena, "channel-sifter");
        arena.Stand(25);
    }

    /// <summary>One blow that lands on a creature and doesn't kill it.</summary>
    private static void Wound(Arena arena, string kind)
    {
        int whole = arena.Nearest(kind)!.Value.Health;
        arena.Fight(10, until: () => arena.Nearest(kind)?.Health < whole, kind);
    }

    private static void BearerSplits(Arena arena)
    {
        arena.Place("brood-bearer", 48, 25);
        arena.Jump(48, 45);
        arena.Walk(48, 27, until: () => arena.Nearest()?.Does != "Resting");
        arena.Note("the player stands");
        arena.Stand(14);
        arena.Note("the player goes further than the brood guards");
        arena.Walk(48, 56, run: true, seconds: 12);
        arena.Stand(10);
        arena.Note("the player comes back");
        arena.Walk(48, 36, seconds: 12);
        arena.Stand(6);
        arena.Note("the player kills the bearer");
        arena.Fight(25, until: () => arena.Nearest("brood-bearer") is null, kind: "brood-bearer");
        arena.Stand(8);
    }

    private static void BearerStruck(Arena arena)
    {
        arena.Weapon(WeaponCatalog.FlintlockPistolId);
        arena.Place("brood-bearer", 48, 25);
        arena.Jump(48, 37);
        arena.Stand(1);
        arena.Note("the player shoots it as it rests");
        arena.Strike("brood-bearer");
        arena.Stand(6);
        arena.Jump(12, 90);
        arena.Note("its pods grow again while everyone sleeps");
        arena.Sleep(1250);
        arena.Stand(2);
    }

    /// <summary>A mender wakes to a player beside the doorway and goes to seal it.</summary>
    private static void MeetMender(Arena arena)
    {
        arena.Place("mender", 44, 48);
        arena.Jump(52, 57);
        arena.Walk(46, 52, until: () => arena.Nearest()?.Does != "Resting");
        arena.Walk(56, 57, seconds: 8);
    }

    private static string Seals(Arena arena) => arena.Creatures.SeenAround().Single(thing => thing.What == "seals").Now;

    private static void MenderSeals(Arena arena)
    {
        MeetMender(arena);
        arena.Stand(40, until: () => Seals(arena) == "whole");
        arena.Note("the doorway is sealed; the player walks at it");
        arena.Walk(48, 58.5f, seconds: 5);
        arena.Walk(48, 64, seconds: 3);
        arena.Note("from the far side, unseen");
        arena.Jump(48, 64);
        arena.Stand(10);
        arena.Jump(56, 50);
        arena.Stand(70);
    }

    private static void MenderStruck(Arena arena)
    {
        MeetMender(arena);
        arena.Stand(40, until: () => Seals(arena).Length > 0);
        arena.Note("the player strikes it as it seals");
        arena.Fight(8, until: () => Seals(arena).Length == 0);
        arena.Stand(20);
    }

    private static void MenderAsleep(Arena arena)
    {
        MeetMender(arena);
        arena.Stand(40, until: () => Seals(arena).Length > 0);
        arena.Stand(1);
        arena.Sleep(TenMinutes);
        arena.Stand(20);
    }

    private static void SealCutFresh(Arena arena) => CutSeal(arena, old: false);

    private static void SealCutHard(Arena arena) => CutSeal(arena, old: true);

    /// <summary>The player cuts through a seal, blow by blow, from beside the doorway; its mender is dead by then.</summary>
    private static void CutSeal(Arena arena, bool old)
    {
        MeetMender(arena);
        arena.Stand(40, until: () => Seals(arena) == "whole");
        arena.Fight(20, until: () => arena.Seen.Count == 0);
        if (old) arena.Stand(70);
        arena.Jump(48, 57.8f);
        arena.Look(48, 60);
        for (int blows = 1; blows <= 12 && Seals(arena).Length > 0; blows++)
        {
            arena.Strike();
            arena.Note($"blow {blows}");
        }

        arena.Walk(48, 64, seconds: 4);
    }

    private static void MeetGrazer(Arena arena)
    {
        arena.Place("collector", 48, 12);
        arena.Place("reaper", 80, 20);
        arena.Place("mender", 30, 30);
        arena.Place("chime-grazer", 48, 42);
        arena.Jump(48, 56);
        arena.Walk(48, 44, until: () => arena.Nearest("chime-grazer")?.Does != "Resting");
    }

    private static void ChimeRings(Arena arena)
    {
        MeetGrazer(arena);
        arena.Note("the player hides and lets it ring");
        arena.Stand(2.5);
        arena.Jump(12, 90);
        arena.Stand(30);
        arena.Note("the player comes back before it can ring again");
        arena.Jump(48, 56);
        arena.Stand(10);
    }

    private static void ChimeStruck(Arena arena)
    {
        arena.Weapon(WeaponCatalog.DirkId);
        MeetGrazer(arena);
        arena.Note("the player stabs it as it rings");
        Wound(arena, "chime-grazer");
        arena.Stand(15);
    }

    private static bool Held(Arena arena) => arena.Player.Hazards.SeizedBy is not null;

    /// <summary>The player walks up to the recess and waits to be seized.</summary>
    private static void BeSeized(Arena arena)
    {
        arena.Walk(48, 32, seconds: 10, until: () => Held(arena));
        arena.Stand(30, until: () => Held(arena));
    }

    /// <summary>The player walks beneath the filter and waits for its sting.</summary>
    private static void BeStung(Arena arena)
    {
        arena.Walk(48, 30.6f, seconds: 10, until: () => arena.Player.Hazards.Numb);
        arena.Stand(30, until: () => arena.Player.Hazards.Numb);
    }

    private static void UnfolderHolds(Arena arena)
    {
        arena.Place("niche-unfolder", 48, 30);
        arena.Jump(48, 36);
        BeSeized(arena);
        arena.Note("it holds the player until it lets go");
        arena.Stand(6, until: () => !Held(arena));
        BeSeized(arena);
        arena.Note("the player runs against it");
        arena.Walk(48, 45, run: true, seconds: 5);
        arena.Stand(20);
        BeSeized(arena);
        arena.Note("the player strikes it");
        arena.Strike();
        arena.Stand(3);
        arena.Jump(48, 50);
        arena.Sleep(TenMinutes);
        arena.Stand(1);
        BeSeized(arena);
        arena.Note("everyone sleeps while it holds the player");
        arena.Sleep(TenMinutes);
        arena.Stand(4);
    }

    private static void UnfolderKilled(Arena arena)
    {
        arena.Place("niche-unfolder", 48, 30);
        arena.Jump(48, 36);
        BeSeized(arena);
        arena.Note("the player kills it from its hold");
        arena.Fight(30, until: () => arena.Seen.Count == 0);
        arena.Stand(3);
    }

    private static void FilterStings(Arena arena)
    {
        arena.Place("vault-filter", 48, 30);
        arena.Jump(48, 36);
        BeStung(arena);
        arena.Note("numb, the player tries to run");
        arena.Walk(48, 45, run: true, seconds: 5);
        arena.Stand(14);
        arena.Note("everyone sleeps, and the player walks under it again");
        arena.Sleep(TenMinutes);
        BeStung(arena);
        arena.Jump(48, 33);
        arena.Note("the player shoots it until it is dead");
        arena.Weapon(Arena.Gun);
        arena.Fight(30, until: () => arena.Seen.Count == 0);
        arena.Stand(12);
    }

    private static string Walls(Arena arena) => arena.Creatures.SeenAround().Single(thing => thing.What == "walls").Now;

    private static void BowerShuts(Arena arena)
    {
        arena.Place("folding-bower", 48, 30);
        arena.Jump(48, 36);
        arena.Walk(48, 31, seconds: 5);
        arena.Stand(4, until: () => Walls(arena) == "1");
        arena.Note("shut in, the player tries to walk out");
        arena.Walk(48, 40, seconds: 4);
        arena.Stand(4);
        arena.Note("the player strikes the bower until it opens");
        arena.Fight(12, until: () => Walls(arena) == "0");
        arena.Walk(48, 40, seconds: 5);
        arena.Stand(36);
        arena.Walk(48, 31, seconds: 5);
        arena.Stand(4, until: () => Walls(arena) == "1");
        arena.Note("the player kills it from inside");
        arena.Fight(40, until: () => arena.Seen.Count == 0);
        arena.Stand(2);
    }

    private static void BowerAsleep(Arena arena)
    {
        arena.Place("folding-bower", 48, 30);
        arena.Jump(48, 36);
        arena.Walk(48, 31, seconds: 5);
        arena.Stand(4, until: () => Walls(arena) == "1");
        arena.Jump(48, 50);
        arena.Note("the player is out, and everyone sleeps a moment");
        arena.Sleep(10);
        arena.Stand(2);
        arena.Note("and ten minutes");
        arena.Sleep(TenMinutes);
        arena.Stand(2);
    }

    private static void VesselHatches(Arena arena)
    {
        arena.Place("brood-vessel", 48, 30);
        arena.Jump(48, 45);
        arena.Walk(48, 40, until: () => arena.Seen.Count > 1);
        arena.Stand(90);
        arena.Note("the player goes, and everyone sleeps an hour and more");
        arena.Jump(12, 90);
        arena.Stand(8);
        arena.Sleep(4000);
        arena.Stand(2);
        arena.Jump(48, 41);
        arena.Stand(25);
    }

    private static void VesselStruck(Arena arena)
    {
        arena.Place("brood-vessel", 48, 30);
        arena.Jump(48, 45);
        arena.Walk(48, 40, until: () => arena.Seen.Count > 1);
        arena.Note("the player strikes the vessels until it is dead");
        arena.Fight(60, until: () => arena.Nearest("brood-vessel") is null, kind: "brood-vessel");
        arena.Stand(6);
    }
}
