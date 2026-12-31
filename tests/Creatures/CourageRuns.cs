using System.Globalization;
using System.Numerics;
using CraftSurvive.Game.Modules.Actors;
using CraftSurvive.Game.Modules.Combat;
using CraftSurvive.Game.Modules.Creatures;
using CraftSurvive.Game.Modules.Debugging;
using CraftSurvive.Game.Modules.Terrain;
using CraftSurvive.Game.Modules.Things;
using CraftSurvive.Game.Modules.Wildlife;
using CraftSurvive.Game.Modules.World;
using Rusty.Engine.Debugging;
using RustyWorlds.Actors;
using RustyWorlds.Between;
using RustyWorlds.Developing;
using RustyWorlds.Walking;

namespace CraftSurvive.Game.Tests;

/// <summary>
/// Focused verification for adopting <see cref="RustyWorlds.Actors.Courage"/> on living wildlife and cave predators
/// (#13266, <c>wiki/wandering-years/combat-and-delving.md</c>):
/// sight-gated pack loss, wavering duration &amp; hesitation, breaking &amp; fleeing, cornered <see cref="Courage.Stands"/>,
/// single rally after safe rest, Prime construct/fixture/tender/fog-horror steadfastness, overworld grazing herd
/// near-miss defense, <see cref="IExplains"/> / debug readouts, <see cref="Yields"/> plumbing, and live save/reload parity.
/// </summary>
internal static class CourageRuns
{
    internal static readonly (string Name, Action<Grounds> Play)[] All =
    [
        ("C-sight-pack-loss", SightGatedPackLoss),
        ("C-waver-break-flee", WaveringDurationHesitationAndFlee),
        ("C-cornered-stands", CorneredStandsAndFightsOn),
        ("C-rally-once", RallyOnceAfterSafeRest),
        ("C-steadfast", SteadfastNonLivingKinds),
        ("C-near-miss", OverworldHerdNearMissDefense),
        ("C-near-miss-barriers", OverworldHerdNearMissRequiresReachablePath),
        ("C-explain-debug-yields", ExplainDebugAndYieldsPlumbing),
    ];

    /// <summary>
    /// Packmate falling behind the stone hall wall (z=60) MUST NOT trigger <see cref="Courage.Sees"/> and MUST NOT drop
    /// wall-safe friend bonus; packmates falling in clear line-of-sight DO trigger <see cref="Courage.Sees"/> after
    /// individual reaction delay and drive the surviving packmate to waver and break.
    /// </summary>
    private static void SightGatedPackLoss(Grounds hall)
    {
        using Arena arena = new(hall, "C-sight-pack-loss");
        arena.Jump(48, 86);
        arena.Unseen(120);

        // Place a 4-hound pack on the south side of the wall (z=66), then shift one packmate across the solid wall (z=52, x=20).
        arena.Place("draft-hound", 20, 66, count: 4, start: "hunt");
        IReadOnlyList<CreatureModule.SeenCreature> pack = arena.Seen;
        Check.Equal(4, pack.Count, "4 draft-hounds spawned as one pack");

        // Pick non-leader observer and keep leader + another mate in sight on the south side; move one non-leader behind the wall.
        CreatureModule.SeenCreature leader = pack.Single(c => arena.Creatures.SeenMind(c.Number).Side == 0);
        List<CreatureModule.SeenCreature> flankers = [.. pack.Where(c => c.Number != leader.Number)];
        CreatureModule.SeenCreature observer = flankers[0];
        CreatureModule.SeenCreature behindWall = flankers[1];
        CreatureModule.SeenCreature inSightMate = flankers[2];

        arena.Shift(observer, 20f, 66f);
        arena.Shift(leader, 23f, 66f);
        arena.Shift(inSightMate, 26f, 66f);
        arena.Shift(behindWall, 20f, 52f); // solid stone wall at z=60 blocks line-of-sight at x=20 (doorway is at x=47..48)
        arena.Stand(0.5);

        CreatureModule.SeenCourageState beforeHiddenKill = arena.Creatures.SeenCourage(observer.Number);
        Check.That(beforeHiddenKill.HasCourage && beforeHiddenKill.Heart == Heart.Steady,
            $"observer starts steady with courage ({beforeHiddenKill})");

        // Kill packmate behind the wall — observer MUST NOT know!
        arena.Hurt(behindWall, behindWall.Health);
        arena.Stand(2.0);
        CreatureModule.SeenCourageState afterHiddenKill = arena.Creatures.SeenCourage(observer.Number);
        Check.Equal(0, afterHiddenKill.SeenFell, "packmate dying behind solid wall must NOT increment Seen(Loss.Fell)");
        Check.Equal(0, afterHiddenKill.ComingCount, "packmate dying behind solid wall must NOT queue pending Loss.Fell");
        Check.Equal(Heart.Steady, afterHiddenKill.Heart, "observer stays Steady when a mate dies unseen behind a wall");

        // Now kill the pack leader in clear line-of-sight beside the observer -> reaction-delayed Seeing triggers Loss.Fell + Loss.Leader!
        arena.Shift(observer, 20f, 66f);
        arena.Shift(leader, 23f, 66f);
        arena.Shift(inSightMate, 26f, 66f);
        arena.Hurt(leader, leader.Health);
        arena.Advance(1);

        CreatureModule.SeenCourageState rightAfterVisibleKill = arena.Creatures.SeenCourage(observer.Number);
        Check.That(rightAfterVisibleKill.ComingCount > 0 || rightAfterVisibleKill.SeenFell > 0,
            $"visible leader fall immediately registers as pending or seen loss ({rightAfterVisibleKill})");

        Check.That(arena.Stand(2.0, until: () =>
        {
            CreatureModule.SeenCourageState st = arena.Creatures.SeenCourage(observer.Number);
            return st.SeenFell >= 1 && st.SeenLeader >= 1;
        }), "observer registers both Loss.Fell and Loss.Leader after reaction delay");

        CreatureModule.SeenCourageState afterLeaderLoss = arena.Creatures.SeenCourage(observer.Number);
        Check.That(afterLeaderLoss.Heart is Heart.Wavering or Heart.Broken,
            $"seeing pack leader fall shakes observer's heart ({afterLeaderLoss})");

        // Also kill the second visible packmate in clear sight + put player in sight nearby so observer is not safe -> observer breaks and flees!
        arena.Jump(20f, 70f);
        arena.Unseen(0);
        arena.Hurt(inSightMate, inSightMate.Health);
        Check.That(arena.Stand(3.0, until: () =>
        {
            CreatureModule.SeenCourageState st = arena.Creatures.SeenCourage(observer.Number);
            return st.SeenFell >= 2 && st.Heart == Heart.Broken;
        }), $"seeing two packmates + leader fall breaks survivor ({arena.Creatures.SeenCourage(observer.Number)})");

        CreatureModule.SeenMindState brokenMind = arena.Creatures.SeenMind(observer.Number);
        Check.Equal(CreatureAct.Flee, brokenMind.ChosenAct, "broken survivor chooses CreatureAct.Flee");
        Check.Equal("Fleeing", arena.Seen.Single(c => c.Number == observer.Number).Does, "broken survivor enters Fleeing behavior state");
    }

    /// <summary>
    /// Sudden massive courage drop holds <see cref="Heart.Wavering"/> for at least <see cref="CourageValues.WaversFor"/>
    /// before breaking; wavering applies strike penalty &amp; cooldown hang-back hesitation; breaking selects
    /// <see cref="CreatureAct.Flee"/> and propagates sight-gated <see cref="Loss.Ran"/> to watching packmates.
    /// </summary>
    private static void WaveringDurationHesitationAndFlee(Grounds hall)
    {
        // 1. Unit check on CreatureChoices wavering/broken scoring.
        CreatureChoice strike = CreatureChoices.All.Single(c => c.Act == CreatureAct.Strike);
        CreatureChoice stepBack = CreatureChoices.All.Single(c => c.Act == CreatureAct.StepBack);
        CreatureChoice flee = CreatureChoices.All.Single(c => c.Act == CreatureAct.Flee);
        CreatureChoice rest = CreatureChoices.All.Single(c => c.Act == CreatureAct.Rest);

        CreatureMoment steadyEngaged = new(
            Resting: false, Rests: true, WasCalm: false, Passive: false,
            QuarrySensed: true, InWakeRange: true, ClearLine: true, CanBeHit: true,
            InReach: true, CooledDown: true, HasPressureTurn: true, MeleeWaiting: false,
            Staggered: false, Biting: false, OffFloor: false, HasDedicatedDisplay: false,
            DisplayActive: false, Threatened: true, SearchingActive: false, HasErrand: false,
            IsTender: false, IsRooted: false, FixtureActive: false, IsFogFoe: false,
            CrawlerCanBite: true, CrawlerCanDrop: false, HasPackFlank: false, HasRingPlace: false,
            Agile: true, IsConstruct: false, GuardRoundAvailable: true,
            Distance: 2.0f, Reach: 2.6f, BackOffCount: 0, Seen: default,
            Heart: Heart.Steady, SafeToRest: false);

        Worth steadyStrike = strike.Weighs(in steadyEngaged);
        Worth waveringStrike = strike.Weighs(steadyEngaged with { Heart = Heart.Wavering });
        Check.That(waveringStrike.IsPossible && waveringStrike.Number < steadyStrike.Number,
            $"wavering reduces strike worth ({waveringStrike.Number} < {steadyStrike.Number})");

        Worth waveringCoolBack = stepBack.Weighs(steadyEngaged with { Heart = Heart.Wavering, CooledDown = false });
        Check.That(waveringCoolBack.IsPossible && waveringCoolBack.Number >= 60f,
            $"wavering beast hangs back via StepBack while cooling down ({waveringCoolBack})");

        Worth brokenFlee = flee.Weighs(steadyEngaged with { Heart = Heart.Broken, SafeToRest = false });
        Worth brokenStrike = strike.Weighs(steadyEngaged with { Heart = Heart.Broken, SafeToRest = false });
        Worth brokenSafeRest = rest.Weighs(steadyEngaged with { Heart = Heart.Broken, SafeToRest = true });
        Check.That(brokenFlee.IsPossible && brokenFlee.Number > 100f && !brokenStrike.IsPossible && brokenSafeRest.IsPossible,
            $"broken heart flees when unsafe, refuses strikes, and rests calmly when safe ({brokenFlee}, {brokenStrike}, {brokenSafeRest})");

        // 2. Live Arena: verify WaversFor minimum hold before breaking, fleeing displacement away from threat, and sight-gated Loss.Ran.
        using Arena arena = new(hall, "C-waver-break-flee");
        arena.Jump(40, 44);
        arena.Place("draft-hound", 40, 38, count: 2, start: "hunt");
        // Use the pack leader (Side == 0, no Flank override) as runner so wavering StepBack wins cleanly while cooling down.
        int runnerId = arena.Seen.Single(c => arena.Creatures.SeenMind(c.Number).Side == 0).Number;
        int watcherId = arena.Seen.Single(c => c.Number != runnerId).Number;
        arena.Shift(arena.Seen.Single(c => c.Number == runnerId), 40f, 38f);
        arena.Shift(arena.Seen.Single(c => c.Number == watcherId), 44f, 38f);
        // Let initial threat display finish and wait until runner is pursuing freely (not mid-bite).
        Check.That(arena.Stand(3.0, until: () =>
        {
            CreatureModule.SeenMindState st = arena.Creatures.SeenMind(runnerId);
            return st.ChosenAct == CreatureAct.Pursue && st.BiteSeconds <= 0d;
        }), "runner finishes initial threat display before courage shock");
        arena.Shift(arena.Seen.Single(c => c.Number == runnerId), 40f, 42.2f);
        arena.Shift(arena.Seen.Single(c => c.Number == watcherId), 44f, 38f);

        // Apply sudden massive courage drop (wounds + normal combat fear cap: 52 + 6 - 25 - 22 = 11 < 20).
        arena.Hurt(arena.Seen.Single(c => c.Number == runnerId), 20);
        Check.That(arena.Creatures.RecordCreatureFear(runnerId, CreatureFeelings.AnyThreat, "sudden terror", 22f, 30d),
            "RecordCreatureFear succeeds on living draft-hound");
        arena.Creatures.PutAttackOnCooldown(runnerId);
        arena.Advance(2);

        CreatureModule.SeenCourageState rightAfterShock = arena.Creatures.SeenCourage(runnerId);
        Check.Equal(Heart.Wavering, rightAfterShock.Heart,
            $"sudden massive shock enters Wavering first instead of jumping straight to Broken ({rightAfterShock})");

        // Confirm runner holds Wavering across WaversFor (0.8s) and hesitates with StepBack while cooling down close to player.
        bool sawWaveringHoldAtHalfSecond = false;
        bool sawWaveringStepBack = false;
        for (int tick = 0; tick < 36; tick++) // 0.60s (< 0.80s WaversFor)
        {
            arena.Advance(1);
            CreatureModule.SeenCourageState cst = arena.Creatures.SeenCourage(runnerId);
            CreatureModule.SeenMindState mst = arena.Creatures.SeenMind(runnerId);
            if (tick == 28) sawWaveringHoldAtHalfSecond = cst.Heart == Heart.Wavering;
            if (cst.Heart == Heart.Wavering && mst.ChosenAct == CreatureAct.StepBack) sawWaveringStepBack = true;
        }
        Check.That(sawWaveringHoldAtHalfSecond, "WaversFor (0.8s) holds Wavering at ~0.5s before breaking");
        Check.That(sawWaveringStepBack, "wavering beast hesitates with StepBack while cooling down close to player");

        // Continue stepping past WaversFor -> runner breaks and flees AWAY from player, and watching packmate sees Loss.Ran!
        float distAtBreak = 0f;
        Check.That(arena.Stand(1.5, until: () =>
        {
            CreatureModule.SeenCourageState st = arena.Creatures.SeenCourage(runnerId);
            if (st.Heart == Heart.Broken)
            {
                distAtBreak = Vector2.Distance(arena.Creatures.SeenMind(runnerId).Position, arena.PlayerAt);
                return true;
            }
            return false;
        }), "runner transitions Wavering -> Broken after WaversFor expires");

        arena.Stand(1.5);
        float distAfterFlee = Vector2.Distance(arena.Creatures.SeenMind(runnerId).Position, arena.PlayerAt);
        Check.That(distAfterFlee > distAtBreak + 2.5f,
            $"broken beast actively flees away from player ({distAtBreak:F1}m -> {distAfterFlee:F1}m)");

        CreatureModule.SeenCourageState watcherAfter = arena.Creatures.SeenCourage(watcherId);
        Check.That(watcherAfter.SeenRan >= 1,
            $"watching packmate sees Loss.Ran when companion breaks and flees ({watcherAfter})");
    }

    /// <summary>
    /// A broken beast pinned in a tight corner with the player blocking escape calls <see cref="Courage.Stands"/>
    /// (<see cref="Courage.FightsOn"/> == true, <see cref="Heart.Steady"/>), stops fleeing, and fights back instead of freezing.
    /// </summary>
    private static void CorneredStandsAndFightsOn(Grounds hall)
    {
        using Arena arena = new(hall, "C-cornered-stands");
        // Tight stone interior corner at (1.5, 1.5) bounded by x=0 and z=0 walls; player blocks the diagonal exit at (3.2, 3.2).
        arena.Jump(3.2f, 3.2f);
        arena.Place("seep-rat", 1.5f, 1.5f, count: 1, start: "hunt");
        int ratId = arena.Seen.Single().Number;
        arena.Shift(arena.Seen.Single(), 1.5f, 1.5f);

        // Break the rat's courage via wounds + fear so it tries to flee while pinned in the corner (48 - 13 - 22 = 13 < 20).
        arena.Hurt(arena.Seen.Single(), 5);
        Check.That(arena.Creatures.RecordCreatureFear(ratId, CreatureFeelings.AnyThreat, "cornered terror", 22f, 40d),
            "RecordCreatureFear succeeds on seep-rat");

        bool stoodAndFought = false;
        for (int tick = 0; tick < 60 * 5; tick++)
        {
            arena.Advance(1);
            CreatureModule.SeenCourageState st = arena.Creatures.SeenCourage(ratId);
            if (st.FightsOn)
            {
                stoodAndFought = true;
                break;
            }
        }

        CreatureModule.SeenCourageState finalCourage = arena.Creatures.SeenCourage(ratId);
        CreatureModule.SeenMindState finalMind = arena.Creatures.SeenMind(ratId);
        Check.That(stoodAndFought && finalCourage.Broke == 1 && finalCourage.FightsOn && finalCourage.Heart == Heart.Steady,
            $"cornered broken seep-rat calls Courage.Stands() and fights on (courage={finalCourage})");
        Check.That(finalMind.ChosenAct != CreatureAct.Flee,
            $"cornered fighter stops fleeing and re-engages (act={finalMind.ChosenAct})");

        // Once FightsOn is true, even more fear/wounds must NEVER waver or break it again.
        arena.Hurt(arena.Seen.Single(), 5);
        arena.Creatures.RecordCreatureFear(ratId, CreatureFeelings.AnyThreat, "more terror", 60f, 40d);
        arena.Stand(1.5);
        CreatureModule.SeenCourageState afterMoreShock = arena.Creatures.SeenCourage(ratId);
        Check.That(afterMoreShock.FightsOn && afterMoreShock.Heart == Heart.Steady,
            $"cornered FightsOn creature stays Steady despite further wounds and fear ({afterMoreShock})");
    }

    /// <summary>
    /// A living predator with <see cref="CourageValues.Returns"/> == 1 rallies ONCE after resting safely for
    /// <see cref="CourageValues.Rests"/> once its heart recovers above <c>Wavers + Clearly</c>, and does NOT rally
    /// a second time once <c>Broke &gt; Returns</c>.
    /// </summary>
    private static void RallyOnceAfterSafeRest(Grounds hall)
    {
        using Arena arena = new(hall, "C-rally-once");
        arena.Jump(40, 44);
        arena.Place("draft-hound", 40, 38, count: 1, start: "hunt");
        int houndId = arena.Seen.Single().Number;
        arena.Stand(0.4);

        // First break: short-fading herd-defense shock (4s fade) breaks the uninjured hound and then fades cleanly for rally.
        Check.That(arena.Creatures.RecordCreatureFear(houndId, CreatureFeelings.HerdDefenseThreat, "startle #1", 45f, 4.0d),
            "first fear shock applied");
        Check.That(arena.Stand(2.5, until: () => arena.Creatures.SeenCourage(houndId).Heart == Heart.Broken),
            "hound breaks on first fear shock");
        Check.Equal(1, arena.Creatures.SeenCourage(houndId).Broke, "first break increments Broke to 1");

        // Hide the player and jump behind the wall so the hound is completely safe while fear fades and Safe >= Rests (6s).
        arena.Jump(20, 80);
        arena.Unseen(120);
        Check.That(arena.Stand(12.0, until: () =>
        {
            CreatureModule.SeenCourageState st = arena.Creatures.SeenCourage(houndId);
            return st.Heart == Heart.Steady && st.Broke == 1;
        }), $"hound rallies once after safe rest when Returns=1 ({arena.Creatures.SeenCourage(houndId)})");

        // Second break: apply shock again -> Broke becomes 2 (> Returns == 1).
        arena.Jump(arena.Seen.Single().At.X, Math.Min(arena.Seen.Single().At.Z + 6f, 58f));
        arena.Unseen(0);
        Check.That(arena.Creatures.RecordCreatureFear(houndId, CreatureFeelings.HerdDefenseThreat, "startle #2", 45f, 4.0d),
            "second fear shock applied");
        Check.That(arena.Stand(2.5, until: () => arena.Creatures.SeenCourage(houndId).Heart == Heart.Broken),
            "hound breaks a second time");
        Check.Equal(2, arena.Creatures.SeenCourage(houndId).Broke, "second break increments Broke to 2");

        // Rest safely well past Rests (6s) + fear fade (4s): must NOT rally a second time!
        arena.Jump(20, 80);
        arena.Unseen(120);
        arena.Stand(12.0);
        CreatureModule.SeenCourageState afterSecondRest = arena.Creatures.SeenCourage(houndId);
        Check.That(afterSecondRest.Heart == Heart.Broken && afterSecondRest.Broke == 2,
            $"after breaking twice (> Returns=1), hound stays Broken and does not rally again ({afterSecondRest})");
        Check.That(arena.Creatures.SeenMind(houndId).ChosenAct is CreatureAct.Rest or CreatureAct.Idle,
            $"broken hound in safety rests calmly instead of spinning ({arena.Creatures.SeenMind(houndId).ChosenAct})");
    }

    /// <summary>
    /// Prime ruin constructs, tenders, rooted fixtures, and fog horrors are steadfast (<see cref="CreatureMind.HasCourage"/> == false)
    /// and never waver, break, or flee under critical wounds, blasts, or herd-defense calls.
    /// </summary>
    private static void SteadfastNonLivingKinds(Grounds hall)
    {
        using Arena arena = new(hall, "C-steadfast");
        arena.Mist = true;
        arena.Jump(40, 50);

        // 1. Catalog-wide partition check across all 35 hunting kinds: 15 living hunters get courage, 20 steadfast get null.
        WildlifeCatalog catalog = arena.Wildlife.SeenCatalog;
        int livingWithCourage = 0;
        int steadfastCount = 0;
        foreach (WildlifeKind kind in catalog.Kinds.Where(k => k.Hunt is not null))
        {
            bool isRuinConstruct = arena.Wildlife.IsRuinConstruct(kind);
            CreatureCourageProfile? profile = CreatureCourageProfile.For(kind, isRuinConstruct);
            bool expectedSteadfast = isRuinConstruct || kind.Hunt!.Fixture is not null || kind.Hunt.Tends || kind.Hunt.Fog is not null;
            if (expectedSteadfast)
            {
                Check.That(profile is null, $"steadfast kind '{kind.Id}' must have null CreatureCourageProfile");
                steadfastCount++;
            }
            else
            {
                Check.That(profile is not null, $"living hunter '{kind.Id}' must have non-null CreatureCourageProfile");
                float fadedHerdPenalty = MathF.Round(profile!.HerdDefensePenalty * (float)(1d - (profile.Values.WaversFor / CreatureModule.HerdDefenseFearSeconds)));
                float worstHerdWorth = profile.Starts + profile.MaxFriendBonus - fadedHerdPenalty;
                Check.That(worstHerdWorth < profile.Values.Breaks,
                    $"living hunter '{kind.Id}' must break from a herd strike even at MaxFriendBonus after WaversFor fade ({profile.Starts}+{profile.MaxFriendBonus}-{fadedHerdPenalty}={worstHerdWorth} < {profile.Values.Breaks})");
                Check.That(profile.Starts - profile.MaxFearPenalty >= profile.Values.Breaks,
                    $"normal combat fear cap alone must not break healthy '{kind.Id}' ({profile.Starts}-{profile.MaxFearPenalty} >= {profile.Values.Breaks})");
                livingWithCourage++;
            }
        }
        Check.Equal(15, livingWithCourage, "all 15 living hunting kinds (3 overworld + 12 cave) carry Courage profiles");
        Check.Equal(20, steadfastCount, "all 20 steadfast kinds (9 ruin fighters + 4 tenders + 4 fixtures + 3 fog horrors) remain steadfast");

        // 2. Live Arena check: collector (construct), mender (tender), niche-unfolder (fixture), needle-mouth (fog horror).
        arena.Place("collector", 36, 40, start: "hunt");
        arena.Place("mender", 40, 40, start: "hunt");
        arena.Place("niche-unfolder", 44, 40, start: "hunt");
        arena.Place("needle-mouth", 40, 36, start: "hunt");
        arena.Stand(0.4);

        foreach (CreatureModule.SeenCreature one in arena.Seen)
        {
            CreatureModule.SeenCourageState before = arena.Creatures.SeenCourage(one.Number);
            Check.That(!before.HasCourage && before.Heart == Heart.Steady, $"{one.Kind} starts steadfast ({before})");
            Check.That(!arena.Creatures.RecordCreatureFear(one.Number, CreatureFeelings.AnyThreat, "shock", 80f, 30d),
                $"{one.Kind} refuses RecordCreatureFear");
            Check.That(!arena.Creatures.ApplyHerdDefenseStrike(one.Number, arena.Player.WorldFeetPosition, "mammoth"),
                $"{one.Kind} refuses ApplyHerdDefenseStrike");
            if (one.Health > 2) arena.Hurt(one, one.Health - 1);
        }

        arena.Creatures.NotifyBlastThreat(arena.SpaceAt(40, 40), radiusMetres: 20f);
        arena.Stand(2.5);

        foreach (CreatureModule.SeenCreature one in arena.Seen)
        {
            CreatureModule.SeenCourageState after = arena.Creatures.SeenCourage(one.Number);
            Check.That(!after.HasCourage && after.Heart == Heart.Steady && one.Does != "Fleeing",
                $"{one.Kind} stays steadfast even at 1 HP after blast threat ({after}, does={one.Does})");
        }
    }

    /// <summary>
    /// Overworld grazing herd near-miss defense (<c>wiki/wandering-years/combat-and-delving.md</c>, #13266 R13266-1):
    /// an encroaching healthy <c>drift-runner</c> in its normal authored pack (3–5 runners, with healthy packmates
    /// within 12 m supplying the full friend bonus) is intercepted and struck by a defending <c>ground-sloth</c> herd,
    /// spiking its herd-defense shock so it wavers, breaks off, and actively flees well away from the herd while zero
    /// grazers die or take damage.
    /// </summary>
    private static void OverworldHerdNearMissDefense(Grounds hall)
    {
        VerifyOverworldPackNearMiss(hall, "C-near-miss-pack3", packSize: 3);
        VerifyOverworldPackNearMiss(hall, "C-near-miss-pack5", packSize: 5);
    }

    private static void VerifyOverworldPackNearMiss(Grounds hall, string runName, int packSize)
    {
        Vector2 baseSpot = new(16, 16);
        Vector2 herdSpot = baseSpot + new Vector2(12, 0);
        Vector2 predSpot = herdSpot + new Vector2(2.5f, 0);
        HerdRecord predHome = new($"drift-runner@{runName}#0", "drift-runner", predSpot, packSize);

        using Arena arena = new(hall, runName);
        arena.Outside(baseSpot, loaded: [baseSpot, herdSpot, predSpot, predSpot + new Vector2(8, 0)]);
        arena.Unseen(120);

        string spawnOut = "";
        arena.Call(_ => spawnOut = arena.Wildlife.Spawn("ground-sloth", east: 12, south: 0, size: 3));
        Check.That(arena.Wildlife.SeenAnimals().Count > 0, $"ground-sloth herd spawned in overworld ({spawnOut})");
        int initialGrazers = arena.Wildlife.SeenAnimals().Count;
        int initialGrazerHealthSum = arena.Wildlife.SeenAnimals().Sum(a => a.Health);

        arena.Admit(predHome, alive: packSize);
        IReadOnlyList<CreatureModule.SeenCreature> pack = arena.OfHome(predHome);
        Check.Equal(packSize, pack.Count, $"{packSize} healthy drift-runners admitted as one authored pack");

        // Place the striker right beside the defender and keep every healthy packmate strictly within 12 m (PackBesideMetres)
        // so the full packmate Courage bonus (+12 for 3-pack, +20 for 5-pack) is active throughout the encounter.
        CreatureModule.SeenCreature striker = pack[0];
        Vector2 defenderSpot = new(arena.Wildlife.SeenAnimals().First(a => !a.Young).At.X, arena.Wildlife.SeenAnimals().First(a => !a.Young).At.Z);
        Vector2 strikerStart = defenderSpot + new Vector2(2.5f, 0f);
        arena.Creatures.ShiftOnGround(striker, strikerStart);
        for (int i = 1; i < pack.Count; i++)
        {
            float lateral = ((i % 2 == 0) ? 1f : -1f) * (2.0f + ((i - 1) / 2) * 1.5f);
            Vector2 matePos = strikerStart + new Vector2(6.5f, lateral);
            arena.Creatures.ShiftOnGround(pack[i], matePos);
        }

        int matesWithin12Before = pack.Skip(1)
            .Count(m => Vector2.Distance(arena.Creatures.SeenMind(striker.Number).Position, arena.Creatures.SeenMind(m.Number).Position) <= 12f);
        Check.Equal(packSize - 1, matesWithin12Before,
            $"all {packSize - 1} healthy packmates start within 12 m of struck drift-runner");
        Check.That(pack.All(r => r.Health == 30), "entire drift-runner pack starts at full health (30 HP)");

        float startDistFromHerd = Vector2.Distance(arena.Creatures.SeenMind(striker.Number).Position, defenderSpot);

        // Step up to 6s: defending ground-sloth strikes the healthy runner -> Wavering -> Broken even with nearby packmates!
        bool brokeAndFled = false;
        bool sawFearReason = false;
        float distAtBreak = startDistFromHerd;
        int matesWithin12AtBreak = 0;
        for (int tick = 0; tick < 60 * 6; tick++)
        {
            arena.Advance(1);
            CreatureModule.SeenCourageState cst = arena.Creatures.SeenCourage(striker.Number);
            if (cst.FearTowardPlayer > 10f) sawFearReason = true;
            if (cst.Heart == Heart.Broken)
            {
                brokeAndFled = true;
                Vector2 breakPos = arena.Creatures.SeenMind(striker.Number).Position;
                distAtBreak = Vector2.Distance(breakPos, defenderSpot);
                matesWithin12AtBreak = pack.Skip(1)
                    .Count(m => Vector2.Distance(breakPos, arena.Creatures.SeenMind(m.Number).Position) <= 12f);
                break;
            }
        }

        Check.That(sawFearReason && brokeAndFled,
            $"defending ground-sloth breaks healthy drift-runner in {packSize}-runner pack (fear={sawFearReason}, courage={arena.Creatures.SeenCourage(striker.Number)})");
        Check.That(matesWithin12AtBreak >= 2,
            $"at least 2 healthy packmates remained within 12 m when runner broke (matesWithin12AtBreak={matesWithin12AtBreak})");

        string courageReadout = arena.Creatures.CourageReadout(striker.Number.ToString(CultureInfo.InvariantCulture));
        Check.That(courageReadout.Contains("struck by defending ground-sloth", StringComparison.Ordinal)
            && courageReadout.Contains("struck by a defending herd", StringComparison.Ordinal)
            && courageReadout.Contains("packmates beside it", StringComparison.Ordinal)
            && courageReadout.Contains("heart=Broken", StringComparison.Ordinal),
            $"courage readout confirms active packmate bonus, herd-defense shock, and Broken heart ({courageReadout})");

        // Let the broken runner flee for 2s and verify sustained flight well beyond initial knockback while grazers stay unscathed.
        arena.Advance(60 * 2);
        float endDistFromHerd = Vector2.Distance(arena.Creatures.SeenMind(striker.Number).Position, defenderSpot);
        Check.That(endDistFromHerd > distAtBreak + 3.0f && endDistFromHerd > startDistFromHerd + 5.0f,
            $"broken drift-runner in {packSize}-pack actively flees well away from herd (start={startDistFromHerd:F1}m, break={distAtBreak:F1}m, end={endDistFromHerd:F1}m)");
        Check.Equal(0, arena.Fallen, "no grazing animal dies in an overworld near-miss defense");
        Check.Equal(initialGrazers, arena.Wildlife.SeenAnimals().Count, "all grazing herd members remain alive");
        Check.Equal(initialGrazerHealthSum, arena.Wildlife.SeenAnimals().Sum(a => a.Health), "grazing herd members take zero damage");
    }

    /// <summary>
    /// R13266-2 (#6124): Herd defenders MUST require a physically reachable strike (matching vertical height and clear
    /// unobstructed body path across solid voxel walls, shut <see cref="WorldBarriers"/> doors, and terrain) before
    /// turning or applying bite cancellation, knockback, and fear. Once the obstacle or height gap is removed, the
    /// exact same 3 m open encounter immediately triggers and drives the predator off.
    /// </summary>
    private static void OverworldHerdNearMissRequiresReachablePath(Grounds hall)
    {
        // 1. Unit check on vertical reach bounds (level, gentle slope, small defender cap, and 3 m cliff gap both ways).
        Check.That(WildlifeModule.IsNearMissVerticallyReachable(20f, 2.2f, 20f, 2.8f), "level ground sloth vs runner is reachable");
        Check.That(WildlifeModule.IsNearMissVerticallyReachable(20f, 2.2f, 21.5f, 2.8f), "gentle 1.5 m slope sloth vs runner is reachable");
        Check.That(!WildlifeModule.IsNearMissVerticallyReachable(20f, 2.2f, 23.0f, 2.8f), "3 m ledge above sloth blocks strike");
        Check.That(!WildlifeModule.IsNearMissVerticallyReachable(23.0f, 2.2f, 20.0f, 2.8f), "3 m ledge below sloth blocks strike");
        Check.That(!WildlifeModule.IsNearMissVerticallyReachable(20f, 0.5f, 21.5f, 2.8f), "1.5 m height gap exceeds small goat body reach");
        Check.That(!WildlifeModule.IsNearMissVerticallyReachable(20f, 4.6f, 23.0f, 4.8f), "3 m height gap blocks even towering animals");

        // 2. Live overworld Arena: player stands 28 m west of defender (> ground-sloth NoticeMetres=25) so defender stays Calm on its own.
        Vector2 baseSpot = new(0, 0);
        Vector2 defenderSpot = new(28f, 0f);
        Vector2 predSpot = new(31f, 0f); // exact 3.0 m horizontal separation
        HerdRecord predHome = new("drift-runner@barriers#0", "drift-runner", predSpot, 1);

        List<VoxelAddress> wallCells = [];
        List<VoxelAddress> platformCells = [];
        using Arena arena = new(hall, "C-near-miss-barriers");
        arena.Outside(baseSpot, loaded: [baseSpot, defenderSpot, predSpot, new Vector2(34f, 0f)]);
        arena.Unseen(120);

        ToggleBarrierDoors testDoors = new();
        WorldBarriers barriers = null!;
        arena.Call(engine => barriers = new WorldBarriers(
            engine.Spatial,
            () => hall.Terrain.Session,
            () => hall.Terrain.Session,
            doors: testDoors));
        arena.Wildlife.ExtraWallColliders = barriers.ShutCollidersFor;
        arena.Creatures.ExtraSightColliders = barriers.ShutCollidersFor;

        try
        {
            // Build a solid stone voxel wall along x=29 between defender (x=28) and predator (x=31) before spawning animals.
            long wallBaseY = hall.Terrain.Recipe.SurfaceAt(29, 0);
            for (long z = -4; z <= 4; z++)
                for (long y = wallBaseY - 1; y <= wallBaseY + 6; y++)
                    wallCells.Add(new VoxelAddress(29, y, z));
            TerrainWorldEditResult wallPlaced = hall.Call(_ => hall.Terrain.TryEditCells(wallCells, TerrainEditKind.Set, TerrainConstants.StoneMaterial));
            Check.That(wallPlaced is TerrainWorldEditApplied or TerrainWorldEditNoChanges, $"solid stone wall placed at x=29 ({wallPlaced})");

            // Spawn one awake adult ground-sloth at (28, 0) and face it West (away from the predator to the East).
            string spawnOut = "";
            arena.Call(_ => spawnOut = arena.Wildlife.Spawn("ground-sloth", east: 28, south: 0, size: 1));
            WildlifeModule.SeenAnimal sloth = arena.Wildlife.SeenAnimals().Single();
            Check.That(!sloth.Young, $"defender is an awake adult ground-sloth ({spawnOut})");
            float facingWestYaw = WildlifeRules.Yaw(new Vector2(-1f, 0f));
            arena.Wildlife.SetYaw(sloth.Name, facingWestYaw);

            arena.Admit(predHome, alive: 1);
            CreatureModule.SeenCreature predator = arena.OfHome(predHome).Single();
            arena.Creatures.ShiftOnGround(predator, predSpot);

            // --- Case A: Solid stone voxel wall 3 m apart blocks strike completely ---
            arena.Creatures.PrimeBiteWindup(predator.Number);
            Vector2 predBeforeWall = arena.Creatures.SeenMind(predator.Number).Position;
            arena.Advance(1);

            float yawWallTick1 = arena.Wildlife.SeenYaw(sloth.Name);
            Check.That(MathF.Abs(yawWallTick1 - facingWestYaw) < 0.05f,
                $"solid wall prevents defender from snapping yaw toward predator on tick 1 (before={facingWestYaw:F2}, after={yawWallTick1:F2})");
            Check.That(arena.Creatures.SeenMind(predator.Number).BiteSeconds > 0d && arena.Creatures.SeenMind(predator.Number).HasPendingBlow,
                "solid wall prevents herd defender from cancelling predator bite windup on tick 1");
            arena.Advance(60 * 2 - 1);

            float yawAfterWall = arena.Wildlife.SeenYaw(sloth.Name);
            WildlifeModule.SeenAnimal slothAfterWall = arena.Wildlife.SeenAnimals().Single(a => a.Name == sloth.Name);
            CreatureModule.SeenCourageState courageAfterWall = arena.Creatures.SeenCourage(predator.Number);
            Vector2 predAfterWall = arena.Creatures.SeenMind(predator.Number).Position;
            Check.That(Vector2.Dot(WildlifeRules.Facing(yawAfterWall), Vector2.UnitX) < 0.5f,
                $"solid wall keeps defender from turning east toward predator (yaw={yawAfterWall:F2})");
            Check.Equal("Calm", slothAfterWall.Does, $"solid wall keeps defender Calm (does={slothAfterWall.Does})");
            Check.That(Vector2.Distance(predBeforeWall, predAfterWall) < 0.25f,
                $"solid wall prevents knockback across wall ({predBeforeWall} -> {predAfterWall})");
            Check.That(courageAfterWall.Heart == Heart.Steady && courageAfterWall.FearTowardPlayer == 0f && !courageAfterWall.FleeFrom.HasValue,
                $"solid wall prevents herd-defense fear and keeps predator Steady ({courageAfterWall})");

            // Clear the stone voxel wall before testing shut door & height gap.
            hall.Call(_ => hall.Terrain.TryEditCells(wallCells, TerrainEditKind.Clear, TerrainConstants.EmptyMaterial));
            wallCells.Clear();

            // --- Case B: Shut WorldBarriers swinging door 3 m apart blocks strike completely ---
            Vector3 doorCenterLocal = hall.Frame.ToLocal(new Vector3(29.5f, slothAfterWall.At.Y, 0f));
            testDoors.Set(new Door(
                0x9132UL,
                doorCenterLocal + new Vector3(-0.25f, -2f, -6f),
                doorCenterLocal + new Vector3(0.25f, 6f, 6f),
                Shut: true));
            arena.Wildlife.SetYaw(sloth.Name, facingWestYaw);
            arena.Creatures.ShiftOnGround(predator, predSpot);
            arena.Creatures.PrimeBiteWindup(predator.Number);
            Vector2 predBeforeDoor = arena.Creatures.SeenMind(predator.Number).Position;
            arena.Advance(1);

            float yawDoorTick1 = arena.Wildlife.SeenYaw(sloth.Name);
            Check.That(MathF.Abs(yawDoorTick1 - facingWestYaw) < 0.05f,
                $"shut door prevents defender from snapping yaw toward predator on tick 1 (before={facingWestYaw:F2}, after={yawDoorTick1:F2})");
            Check.That(arena.Creatures.SeenMind(predator.Number).BiteSeconds > 0d && arena.Creatures.SeenMind(predator.Number).HasPendingBlow,
                "shut WorldBarriers door prevents herd defender from cancelling predator bite windup on tick 1");
            arena.Advance(60);

            float yawAfterDoor = arena.Wildlife.SeenYaw(sloth.Name);
            WildlifeModule.SeenAnimal slothAfterDoor = arena.Wildlife.SeenAnimals().Single(a => a.Name == sloth.Name);
            CreatureModule.SeenCourageState courageAfterDoor = arena.Creatures.SeenCourage(predator.Number);
            Vector2 predAfterDoor = arena.Creatures.SeenMind(predator.Number).Position;
            Check.That(Vector2.Dot(WildlifeRules.Facing(yawAfterDoor), Vector2.UnitX) < 0.5f,
                $"shut door keeps defender from turning east toward predator (yaw={yawAfterDoor:F2})");
            Check.Equal("Calm", slothAfterDoor.Does, $"shut door keeps defender Calm (does={slothAfterDoor.Does})");
            Check.That(Vector2.Distance(predBeforeDoor, predAfterDoor) < 0.25f,
                $"shut door prevents knockback ({predBeforeDoor} -> {predAfterDoor})");
            Check.That(courageAfterDoor.Heart == Heart.Steady && courageAfterDoor.FearTowardPlayer == 0f && !courageAfterDoor.FleeFrom.HasValue,
                $"shut door prevents herd-defense fear and keeps predator Steady ({courageAfterDoor})");

            testDoors.OpenAll();

            // --- Case C: Vertical height gap (4 m raised stone platform 3.2 m away with clear diagonal air) blocks strike ---
            long platBaseY = hall.Terrain.Recipe.SurfaceAt(31, 0);
            for (long x = 31; x <= 32; x++)
                for (long z = -1; z <= 1; z++)
                    for (long y = platBaseY; y <= platBaseY + 3; y++)
                        platformCells.Add(new VoxelAddress(x, y, z));
            TerrainWorldEditResult platPlaced = hall.Call(_ => hall.Terrain.TryEditCells(platformCells, TerrainEditKind.Set, TerrainConstants.StoneMaterial));
            Check.That(platPlaced is TerrainWorldEditApplied or TerrainWorldEditNoChanges, $"4 m platform placed at x=31..32 ({platPlaced})");

            arena.Wildlife.SetYaw(sloth.Name, facingWestYaw);
            arena.Creatures.ShiftOnGround(predator, new Vector2(31.2f, 0f));
            arena.Creatures.PrimeBiteWindup(predator.Number);
            CreatureModule.SeenCreature elevatedBefore = arena.Seen.Single(c => c.Number == predator.Number);
            WildlifeModule.SeenAnimal slothBeforeHeight = arena.Wildlife.SeenAnimals().Single(a => a.Name == sloth.Name);
            Check.That(elevatedBefore.At.Y - slothBeforeHeight.At.Y >= 3.0f,
                $"predator stands on 4 m elevated ledge above defender (predY={elevatedBefore.At.Y:F1}, defY={slothBeforeHeight.At.Y:F1})");

            arena.Advance(1);
            float yawHeightTick1 = arena.Wildlife.SeenYaw(sloth.Name);
            Check.That(MathF.Abs(yawHeightTick1 - facingWestYaw) < 0.05f,
                $"height gap prevents defender from snapping yaw toward elevated predator on tick 1 (before={facingWestYaw:F2}, after={yawHeightTick1:F2})");
            Check.That(arena.Creatures.SeenMind(predator.Number).BiteSeconds > 0d && arena.Creatures.SeenMind(predator.Number).HasPendingBlow,
                "4 m vertical height gap prevents herd defender from cancelling predator bite windup on tick 1");
            arena.Advance(60);

            float yawAfterHeight = arena.Wildlife.SeenYaw(sloth.Name);
            WildlifeModule.SeenAnimal slothAfterHeight = arena.Wildlife.SeenAnimals().Single(a => a.Name == sloth.Name);
            CreatureModule.SeenCourageState courageAfterHeight = arena.Creatures.SeenCourage(predator.Number);
            Vector2 predAfterHeight = arena.Creatures.SeenMind(predator.Number).Position;
            Check.That(Vector2.Dot(WildlifeRules.Facing(yawAfterHeight), Vector2.UnitX) < 0.5f,
                $"height gap keeps defender from turning east toward elevated predator (yaw={yawAfterHeight:F2})");
            Check.Equal("Calm", slothAfterHeight.Does, $"height gap keeps defender Calm (does={slothAfterHeight.Does})");
            Check.That(Vector2.Distance(new Vector2(elevatedBefore.At.X, elevatedBefore.At.Z), predAfterHeight) < 0.25f,
                $"height gap prevents knockback ({elevatedBefore.At} -> {predAfterHeight})");
            Check.That(courageAfterHeight.Heart == Heart.Steady && courageAfterHeight.FearTowardPlayer == 0f && !courageAfterHeight.FleeFrom.HasValue,
                $"height gap prevents herd-defense fear and keeps predator Steady ({courageAfterHeight})");

            // Clear the platform so both animals stand on open level ground 3 m apart.
            hall.Call(_ => hall.Terrain.TryEditCells(platformCells, TerrainEditKind.Clear, TerrainConstants.EmptyMaterial));
            platformCells.Clear();

            // --- Case D: Exact same 3 m open encounter WITHOUT wall/door/height gap immediately strikes and drives predator off ---
            arena.Wildlife.SetYaw(sloth.Name, facingWestYaw);
            arena.Creatures.ShiftOnGround(predator, predSpot);
            arena.Creatures.PrimeBiteWindup(predator.Number);
            WildlifeModule.SeenAnimal slothBeforeOpen = arena.Wildlife.SeenAnimals().Single(a => a.Name == sloth.Name);
            Vector2 slothPosBeforeOpen = new(slothBeforeOpen.At.X, slothBeforeOpen.At.Z);
            Vector2 predBeforeOpen = arena.Creatures.SeenMind(predator.Number).Position;
            arena.Advance(1);

            float yawAfterOpen = arena.Wildlife.SeenYaw(sloth.Name);
            float expectedTowardPredYaw = WildlifeRules.Yaw(predBeforeOpen - slothPosBeforeOpen);
            WildlifeModule.SeenAnimal slothAfterOpen = arena.Wildlife.SeenAnimals().Single(a => a.Name == sloth.Name);
            CreatureModule.SeenMindState mindAfterOpenTick1 = arena.Creatures.SeenMind(predator.Number);
            CreatureModule.SeenCourageState courageAfterOpenTick1 = arena.Creatures.SeenCourage(predator.Number);
            Check.That(MathF.Abs(yawAfterOpen - expectedTowardPredYaw) < 0.15f,
                $"open encounter turns defender toward predator (yaw={yawAfterOpen:F2}, expected={expectedTowardPredYaw:F2})");
            Check.That(slothAfterOpen.Does is "Respond" or "Look",
                $"open encounter alerts defending adult out of Calm (does={slothAfterOpen.Does})");
            Check.That(mindAfterOpenTick1.BiteSeconds <= 0d && !mindAfterOpenTick1.HasPendingBlow,
                $"open encounter immediately cancels predator bite windup (bite={mindAfterOpenTick1.BiteSeconds:F2})");
            Check.That(mindAfterOpenTick1.Position.X > predBeforeOpen.X + 0.5f,
                $"open encounter knocks predator back east away from defender ({predBeforeOpen.X:F2} -> {mindAfterOpenTick1.Position.X:F2})");
            Check.That(courageAfterOpenTick1.FearTowardPlayer > 40f && courageAfterOpenTick1.FleeFrom.HasValue,
                $"open encounter spikes herd-defense shock and sets FleeFrom ({courageAfterOpenTick1})");

            // Continue stepping: predator breaks and flees cleanly away from defender.
            Check.That(arena.Stand(4.0, until: () => arena.Creatures.SeenCourage(predator.Number).Heart == Heart.Broken),
                $"open encounter breaks predator courage ({arena.Creatures.SeenCourage(predator.Number)})");
            arena.Advance(60 * 2);
            float endDist = Vector2.Distance(arena.Creatures.SeenMind(predator.Number).Position, slothPosBeforeOpen);
            Check.That(endDist > 8.0f, $"open encounter drives predator well away from defender (endDist={endDist:F1}m)");
        }
        finally
        {
            if (wallCells.Count > 0)
                hall.Call(_ => hall.Terrain.TryEditCells(wallCells, TerrainEditKind.Clear, TerrainConstants.EmptyMaterial));
            if (platformCells.Count > 0)
                hall.Call(_ => hall.Terrain.TryEditCells(platformCells, TerrainEditKind.Clear, TerrainConstants.EmptyMaterial));
            arena.Wildlife.ExtraWallColliders = null;
            arena.Creatures.ExtraSightColliders = null;
        }
    }

    private sealed class ToggleBarrierDoors : IDoors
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

    /// <summary>
    /// Verifies <see cref="IExplains"/> (<c>craft.creature.explain</c>, <c>people.inspect</c>), debug commands
    /// (<c>craft.creature.inspect</c>, <c>craft.creature.courage</c>, <c>craft.creatures.readout</c>), and
    /// <see cref="GameActors.Yields"/> / <see cref="WanderingFighting"/> plumbing.
    /// </summary>
    private static void ExplainDebugAndYieldsPlumbing(Grounds hall)
    {
        using Arena arena = new(hall, "C-explain-debug-yields");
        arena.Jump(40, 50);
        arena.Place("collector", 36, 40, start: "hunt");
        arena.Place("draft-hound", 42, 40, start: "hunt");
        arena.Stand(0.4);

        CreatureModule.SeenCreature collector = arena.Seen.Single(c => c.Kind == "collector");
        CreatureModule.SeenCreature hound = arena.Seen.Single(c => c.Kind == "draft-hound");
        CreatureDebugModule creatureDebug = new(() => arena.Creatures);
        InspectDebugModule inspectDebug = new(() => arena.Creatures.CreateInspector(), () => arena.Creatures.Minds);

        // 1. Steadfast construct reports steadfast across readout, inspect, courage, and explain.
        string readout = arena.Creatures.Readout();
        Check.That(readout.Contains("heart=Steadfast", StringComparison.Ordinal)
            && readout.Contains("heart=Steady", StringComparison.Ordinal),
            $"craft.creatures.readout reports heart=Steadfast for construct and heart=Steady for living hound ({readout})");

        string collectorCourage = creatureDebug.Courage(collector.Number.ToString(CultureInfo.InvariantCulture));
        Check.That(collectorCourage.Contains("steadfast", StringComparison.Ordinal),
            $"craft.creature.courage reports steadfast for construct ({collectorCourage})");

        // 2. Shake and wound the living hound so Worth carries both wounds and fear reasons, and heart becomes Wavering/Broken.
        arena.Hurt(hound, 12);
        arena.Creatures.RecordCreatureFear(hound.Number, CreatureFeelings.AnyThreat, "gunshot crack", 14f, 25d);
        arena.Stand(0.4);

        creatureDebug.Select(hound.Number.ToString(CultureInfo.InvariantCulture));
        string houndInspect = creatureDebug.Inspect();
        string houndCourage = creatureDebug.Courage("selected");
        string houndExplain = creatureDebug.Explain("selected");
        DebugCommandResult peopleInspect = inspectDebug.Inspect($"draft-hound#{hound.Number}");

        Check.That(houndInspect.Contains("heart: Wavering", StringComparison.Ordinal)
            && houndInspect.Contains("its wounds", StringComparison.Ordinal),
            $"craft.creature.inspect surfaces live Wavering heart and Worth reasons ({houndInspect})");
        Check.That(houndCourage.Contains("heart=Wavering", StringComparison.Ordinal)
            && houndCourage.Contains("its wounds", StringComparison.Ordinal)
            && houndCourage.Contains("fear from before", StringComparison.Ordinal)
            && houndCourage.Contains("gunshot crack", StringComparison.Ordinal),
            $"craft.creature.courage surfaces Worth breakdown and Feelings fear ({houndCourage})");
        Check.That(houndExplain.Contains("wavering", StringComparison.OrdinalIgnoreCase)
            && houndExplain.Contains("its wounds", StringComparison.Ordinal)
            && houndExplain.Contains("gunshot crack", StringComparison.Ordinal),
            $"craft.creature.explain includes Courage and Feelings IExplains output ({houndExplain})");
        Check.That(peopleInspect.Succeeded
            && peopleInspect.Message.Contains("wavering", StringComparison.OrdinalIgnoreCase)
            && peopleInspect.Message.Contains("its wounds", StringComparison.Ordinal),
            $"people.inspect exposes Courage heart and Worth reasons via Inspector ({peopleInspect.Message})");

        // 3. GameActors.Yields is present and wires cleanly into WanderingFighting.
        Check.That(arena.Actors.Yields is not null, "GameActors exposes shared Yields instance");
        WanderingFighting fighting = new(
            ledger: arena.Actors.Ledger,
            getRoster: () => arena.Actors.Roster,
            getHarm: () => arena.Actors.Harm,
            yields: arena.Actors.Yields);
        Check.That(fighting.Yields == arena.Actors.Yields,
            "WanderingFighting wires GameActors.Yields onto RustyWorlds Strikes.Yields");
    }

    /// <summary>
    /// Live save/reload parity: save a persistent living pack predator mid-fight with <see cref="Heart.Broken"/>,
    /// <c>Broke &gt; 0</c>, observed <see cref="Loss.Fell"/>, active <see cref="CreatureFeelings"/> fear, and
    /// <c>FleeFrom</c>, reload in a fresh <see cref="Arena"/> over the same <see cref="ProductStore"/>, and verify
    /// exact restored <see cref="CourageState"/> and post-reload fleeing/rally behavior.
    /// </summary>
    internal static void LiveSaveReloadParity(Grounds savedGrounds)
    {
        Vector2 home = new(20, 20);
        HerdRecord packHome = new("draft-hound@courage-save#0", "draft-hound", home, 3);
        ActorId survivorWho;
        CreatureModule.SeenCourageState savedBefore;

        using (Arena arena = new(savedGrounds, "C-save-before"))
        {
            arena.Outside(home + new Vector2(8f, 0f), loaded: [home]);
            arena.Admit(packHome, alive: 3);
            IReadOnlyList<CreatureModule.SeenCreature> pack = arena.OfHome(packHome);
            Check.Equal(3, pack.Count, "3 persistent draft-hounds admitted");

            CreatureModule.SeenCreature survivor = pack[0];
            CreatureModule.SeenCreature victim = pack[1];
            survivorWho = arena.Creatures.SeenMind(survivor.Number).Who;

            // Kill packmate in clear sight, wound survivor, and apply fading fear so survivor observes Loss.Fell, breaks, and flees (52 + 6 - 14 - 10 - 22 = 12 < 20).
            arena.Shift(survivor, home.X, home.Y);
            arena.Shift(victim, home.X + 2.5f, home.Y);
            arena.Hurt(victim, victim.Health);
            arena.Hurt(survivor, 8);
            arena.Creatures.RecordCreatureFear(survivor.Number, CreatureFeelings.AnyThreat, "reloaded terror", 22f, 20d);

            Check.That(arena.Stand(3.0, until: () =>
            {
                CreatureModule.SeenCourageState st = arena.Creatures.SeenCourage(survivor.Number);
                return st.Heart == Heart.Broken && st.SeenFell >= 1 && st.Broke == 1;
            }), $"survivor observes packmate fall and breaks before save ({arena.Creatures.SeenCourage(survivor.Number)})");

            savedBefore = arena.Creatures.SeenCourage(survivor.Number);
            Check.That(savedBefore.FleeFrom.HasValue && savedBefore.FearTowardPlayer > 5f,
                $"pre-save state carries FleeFrom and active Feelings fear ({savedBefore})");

            int savesBefore = arena.ActorSaves;
            Check.That(arena.Actors.Save(), "saving broken creature with CourageState succeeds");
            Check.Equal(savesBefore + 1, arena.ActorSaves, "dirty CourageState writes to ActorLedger");

            CourageSave? onDisk = arena.Actors.Ledger.KeptOf(survivorWho)?.Mind?.Courage;
            Check.That(onDisk is not null && onDisk.Heart == CourageSave.HeartBroken && onDisk.Broke == 1 && onDisk.Seen[0] >= 1 && onDisk.FearCauses is { Length: > 0 },
                $"ActorLedger holds persisted CourageSave with Broken heart, Broke=1, Seen[Fell]>=1, and FearCauses ({onDisk})");
        }

        // Reload in a brand-new Arena over the exact same ProductStore.
        using (Arena reloaded = new(savedGrounds, "C-save-after"))
        {
            reloaded.Outside(home + new Vector2(8f, 0f), loaded: [home]);
            reloaded.Admit(packHome, alive: 2);
            CreatureModule.SeenCreature? restored = reloaded.OfHome(packHome)
                .Cast<CreatureModule.SeenCreature?>()
                .FirstOrDefault(c => reloaded.Creatures.SeenMind(c!.Value.Number).Who == survivorWho);
            Check.That(restored is not null, "broken survivor actor restored with matching ActorId after reload");

            CreatureModule.SeenCourageState after = reloaded.Creatures.SeenCourage(restored!.Value.Number);
            Check.Equal(savedBefore.Heart, after.Heart, "reloaded Heart matches pre-save Heart.Broken");
            Check.Equal(savedBefore.Broke, after.Broke, "reloaded Broke count matches pre-save Broke=1");
            Check.Equal(savedBefore.FightsOn, after.FightsOn, "reloaded FightsOn matches pre-save");
            Check.Equal(savedBefore.SeenFell, after.SeenFell, "reloaded Seen(Loss.Fell) matches pre-save");
            Check.Equal(savedBefore.SeenLeader, after.SeenLeader, "reloaded Seen(Loss.Leader) matches pre-save");
            Check.That(after.FleeFrom.HasValue, "reloaded FleeFrom origin preserved");
            Check.That(after.FearTowardPlayer > 5f, $"reloaded Feelings fear cause preserved ({after.FearTowardPlayer:F1})");

            // Advance 5 ticks near player -> must immediately continue fleeing (not resetting to Steady or Attacking).
            reloaded.Advance(5);
            CreatureModule.SeenMindState mindAfter = reloaded.Creatures.SeenMind(restored.Value.Number);
            Check.Equal(CreatureAct.Flee, mindAfter.ChosenAct, "reloaded broken survivor continues fleeing immediately");
            string readout = reloaded.Creatures.CourageReadout(restored.Value.Number.ToString(CultureInfo.InvariantCulture));
            Check.That(readout.Contains("reloaded terror", StringComparison.Ordinal),
                $"reloaded courage readout preserves saved fear cause text ({readout})");
        }
    }
}
