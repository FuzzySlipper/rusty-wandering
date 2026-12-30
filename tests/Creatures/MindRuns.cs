using System.Numerics;
using CraftSurvive.Game.Modules.Actors;
using CraftSurvive.Game.Modules.Combat;
using CraftSurvive.Game.Modules.Creatures;
using CraftSurvive.Game.Modules.Debugging;
using CraftSurvive.Game.Modules.Wildlife;
using CraftSurvive.Game.Modules.World;
using Rusty.Engine.Debugging;
using Rusty.Engine.Entities;
using RustyWorlds.Actors;
using RustyWorlds.Developing;
using RustyWorlds.Walking;

namespace CraftSurvive.Game.Tests;

/// <summary>
/// Focused checks for RustyWorlds <see cref="Chooser{T}"/>, <see cref="ChoosingMind{T}"/>, saved per-actor
/// <see cref="Dice"/>, reaction delay (<see cref="CreatureSight"/> and <see cref="Chooser{T}.Sees"/>), quarry
/// hysteresis, surface vs cave ecology, and Developer Tools <see cref="Inspector"/> / <c>Explain</c> (#13246).
/// </summary>
internal static class MindRuns
{
    internal static readonly (string Name, Action<Grounds> Play)[] All =
    [
        ("M-scoring", ScoringAndHysteresis),
        ("M-reaction", ReactionDelayAndFeints),
        ("M-dice-save", DiceDeterminismAndSaveRoundTrip),
        ("M-quarry-ecology", QuarryAndWildlifeEcology),
        ("M-explain-live", LiveCreatureExplainAndDeveloperTools),
        ("M-tactical-waypoints", TacticalWaypointsAndStepBackMeleeTurns),
    ];

    internal static void WildlifeExplain(Grounds pasture)
    {
        using Pasture field = new(pasture, "M-wildlife-explain");
        field.Place("ground-sloth", 40);
        field.Stand(1);
        WildlifeModule.SeenAnimal sloth = field.Seen.First(a => !a.Young);
        HerdPick pick = field.Wildlife.HerdMembers().First(h => h.Pick.Name == sloth.Name).Pick;

        string calmInspect = field.Wildlife.InspectMember(pick);
        Check.That(calmInspect.Contains("mind: choice=calm", StringComparison.Ordinal)
            && calmInspect.Contains("dice=0x", StringComparison.Ordinal),
            $"calm grazing animal reports WildlifeMind choice and dice in InspectMember ({calmInspect})");

        ActorId? slothActor = field.Wildlife.ActorIdOf(pick);
        Check.That(slothActor is ActorId, "awake grazing animal resolves to its live ActorId");
        Inspector inspector = new(
            field.Actors.Roster,
            field.Actors.Ledger,
            id => id == field.Actors.Player ? "player" : field.Actors.Ledger.OriginOf(id).Name,
            static s => $"{s:0.0}s",
            () => field.Actors.Player,
            [field.Wildlife]);
        string calmExplain = inspector.Of(slothActor!.Value).ToString();
        Check.That(calmExplain.Contains("calm", StringComparison.Ordinal)
            && calmExplain.Contains("follows herd", StringComparison.Ordinal),
            $"Inspector explains calm grazing animal ({calmExplain})");

        // Wound the ground-sloth past its break threshold while standing beside it -> breaks from stand ground to flee.
        field.Put(Pasture.Flat(sloth.At) + new Vector2(1.5f, 0));
        field.Wound(sloth, 0.7);
        field.Stand(1.5);
        string hurtInspect = field.Wildlife.InspectMember(pick);
        string hurtExplain = inspector.Of(slothActor.Value).ToString();
        Check.That(hurtInspect.Contains("mind: choice=flee", StringComparison.Ordinal),
            $"wounded ground-sloth WildlifeMind breaks to flee ({hurtInspect})");
        Check.That(hurtExplain.Contains("badly hurt and breaks to flee", StringComparison.Ordinal),
            $"Inspector explains wounded ground-sloth breaking to flee ({hurtExplain})");
    }

    internal static void HerdDiceSaveReload(Grounds savedPasture)
    {
        const string Herd = "hipparion@-1,-1#0";
        using Pasture field = new(savedPasture, "M-herd-save");
        Check.That(HerdRuns.Find(field, Herd, field.HomeOf(Herd)), "hipparion herd wakes for MindSave reload test");
        WildlifeModule.SeenAnimal target = field.Seen.First(one => one.Herd == Herd && !one.Young);
        field.Put(Pasture.Flat(target.At) + new Vector2(1.5f, 0));
        field.Wound(target, 0.35);
        field.Stand(1.0);

        HerdPick pickBefore = field.Wildlife.HerdMembers().First(h => h.Pick.Name == target.Name).Pick;
        string inspectBefore = field.Wildlife.InspectMember(pickBefore);
        Check.That(inspectBefore.Contains("mind: choice=flee", StringComparison.Ordinal),
            $"fleeing hipparion records non-default mind choice before reload ({inspectBefore})");

        field.Reload();
        Check.That(HerdRuns.Find(field, Herd, field.HomeOf(Herd)), "hipparion herd wakes again after reload");
        HerdPick pickAfter = field.Wildlife.HerdMembers().First(h => h.Pick.Name == target.Name).Pick;
        string inspectAfter = field.Wildlife.InspectMember(pickAfter);
        Check.That(ExtractToken(inspectBefore, "dice=") == ExtractToken(inspectAfter, "dice="),
            $"per-actor Dice state survives full Pasture save/reload ({inspectBefore} vs {inspectAfter})");
    }

    private static void ScoringAndHysteresis(Grounds _)
    {
        static CreatureMoment BaseEngaged() => new(
            Resting: false,
            Rests: false,
            WasCalm: false,
            Passive: false,
            QuarrySensed: true,
            InWakeRange: true,
            ClearLine: true,
            CanBeHit: true,
            InReach: true,
            CooledDown: true,
            HasPressureTurn: true,
            MeleeWaiting: false,
            Staggered: false,
            Biting: false,
            OffFloor: false,
            HasDedicatedDisplay: false,
            DisplayActive: false,
            Threatened: true,
            SearchingActive: false,
            HasErrand: false,
            IsTender: false,
            IsRooted: false,
            FixtureActive: false,
            IsFogFoe: false,
            CrawlerCanBite: true,
            CrawlerCanDrop: false,
            HasPackFlank: false,
            HasRingPlace: false,
            Agile: true,
            IsConstruct: false,
            GuardRoundAvailable: true,
            Distance: 2.0f,
            Reach: 2.5f,
            BackOffCount: 0,
            Seen: default);

        // 1. Worth.Cannot impossibilities report clear human-readable reasons.
        CreatureChoice strike = CreatureChoices.All.Single(c => c.Act == CreatureAct.Strike);
        CreatureChoice stepBack = CreatureChoices.All.Single(c => c.Act == CreatureAct.StepBack);
        CreatureChoice flank = CreatureChoices.All.Single(c => c.Act == CreatureAct.Flank);

        CreatureMoment tooFar = BaseEngaged() with { InReach = false, Distance = 6.0f };
        Check.That(!strike.Weighs(in tooFar).IsPossible && strike.Weighs(in tooFar).WhyNot == "too far",
            "strike out of reach returns Worth.Cannot('too far')");

        CreatureMoment cooling = BaseEngaged() with { CooledDown = false };
        Check.That(!strike.Weighs(in cooling).IsPossible && strike.Weighs(in cooling).WhyNot == "cooling down",
            "strike on cooldown returns Worth.Cannot('cooling down')");

        CreatureMoment waiting = BaseEngaged() with { MeleeWaiting = true };
        Check.That(!strike.Weighs(in waiting).IsPossible && strike.Weighs(in waiting).WhyNot == "waiting for its turn",
            "strike waiting outside melee circle returns Worth.Cannot('waiting for its turn')");

        CreatureMoment noLine = BaseEngaged() with { ClearLine = false };
        Check.That(!strike.Weighs(in noLine).IsPossible && strike.Weighs(in noLine).WhyNot == "no clear line",
            "strike without clear line returns Worth.Cannot('no clear line')");

        CreatureMoment tender = BaseEngaged() with { IsTender = true };
        Check.That(!strike.Weighs(in tender).IsPossible && strike.Weighs(in tender).WhyNot == "tenders do not strike",
            "tenders cannot strike");

        CreatureMoment constructWindup = BaseEngaged() with { IsConstruct = true, Seen = new QuarryBody(false, QuarryArm.WindingUp, QuarryFeet.Still, false) };
        Check.That(!stepBack.Weighs(in constructWindup).IsPossible && stepBack.Weighs(in constructWindup).WhyNot == "ruin remnant never yields ground",
            "ruin remnants never yield ground via step back");

        CreatureMoment heavyWindup = BaseEngaged() with { Agile = false, Seen = new QuarryBody(false, QuarryArm.WindingUp, QuarryFeet.Still, false) };
        Check.That(!stepBack.Weighs(in heavyWindup).IsPossible && stepBack.Weighs(in heavyWindup).WhyNot == "too heavy to dart back",
            "heavy beasts do not dart back");

        // 2. Multi-share Worth.Of().And() reflects quarry body state (open/away boost strike; guarding boosts flank).
        CreatureMoment still = BaseEngaged();
        CreatureMoment open = BaseEngaged() with { Seen = new QuarryBody(false, QuarryArm.Open, QuarryFeet.Still, TurnedAway: true) };
        CreatureMoment guarded = BaseEngaged() with { Seen = new QuarryBody(Guarding: true, QuarryArm.Still, QuarryFeet.Still, false) };
        Worth stillStrike = strike.Weighs(in still);
        Worth openStrike = strike.Weighs(in open);
        Worth guardedStrike = strike.Weighs(in guarded);
        Check.That(openStrike.Number > stillStrike.Number && guardedStrike.Number < stillStrike.Number,
            $"strike worth rewards open/turned-away quarry and penalizes guard (open={openStrike.Number}, still={stillStrike.Number}, guarded={guardedStrike.Number})");
        Check.That(flank.Weighs(in guarded).IsPossible && flank.Weighs(in guarded).Number > 0f,
            "flank becomes possible when quarry holds a guard");

        // 3. Commitment hysteresis (AtLeast + Clearly = 1.25f) holds Flank across periodic looks until AtLeast expires or Happens()/Ends() fires.
        ChooserValues det = new() { Nearly = 1f, Clearly = 1.25f, Every = 0.2f, Answers = 0.2f };
        Chooser<CreatureMoment> chooser = new(CreatureChoices.All, det, new Dice(0x11223344u));
        CreatureMoment flankingMoment = BaseEngaged() with { InReach = false, Distance = 5.0f, HasPackFlank = true };
        chooser.Look(in flankingMoment);
        Check.Equal(CreatureChoices.FlankName, chooser.Chosen?.Name, "initial look picks pack flank (68 vs pursue 60)");

        // Slightly better strike (75 vs 68 -> 1.10x < 1.25x Clearly AND For < 0.55s AtLeast) does NOT break Flank on a routine look!
        CreatureMoment mildStrike = BaseEngaged() with { HasPackFlank = true };
        chooser.Step(0.25f, mildStrike, static m => m);
        Check.Equal(CreatureChoices.FlankName, chooser.Chosen?.Name,
            "routine look respects Flank AtLeast (0.55s) and Clearly (1.25x) hysteresis instead of oscillating");

        // Even past AtLeast (0.60s total), 75 vs 68 is still < 1.25x (85), so routine look keeps Flank!
        chooser.Step(0.35f, mildStrike, static m => m);
        Check.Equal(CreatureChoices.FlankName, chooser.Chosen?.Name,
            "even after AtLeast, Clearly (1.25x) holds Flank over a marginally higher option (75 <= 68*1.25)");

        // Calling Happens() (e.g. creature struck or quarry suddenly opened) overrides commitment immediately!
        chooser.Happens();
        chooser.Step(0.01f, mildStrike, static m => m);
        Check.Equal(CreatureChoices.StrikeName, chooser.Chosen?.Name,
            "Happens() overrides commitment hysteresis immediately on next step");
    }

    private static void ReactionDelayAndFeints(Grounds _)
    {
        // 1. CreatureSight ignores sub-Answers feints and reacts once held >= Answers.
        CreatureSight sight = new();
        const float Answers = 0.25f;
        QuarryBody windup = new(Guarding: false, QuarryArm.WindingUp, QuarryFeet.Still, TurnedAway: false);

        Check.That(!sight.Looks(in windup, seconds: 0.10f, answersSeconds: Answers), "0.10s windup is not seen yet (< 0.25s Answers)");
        Check.Equal(QuarryArm.Still, sight.Seen.Arm, "body memory stays Still during sub-Answers delay");

        // Dropping back to Still before Answers resets pending change -> brief feint never fooled the creature.
        QuarryBody quiet = default;
        Check.That(!sight.Looks(in quiet, seconds: 0.10f, answersSeconds: Answers), "brief feint returning to Still produces no change");
        Check.Equal(QuarryArm.Still, sight.Seen.Arm, "brief feint never registered");

        // Holding windup >= Answers triggers sight change cleanly.
        Check.That(!sight.Looks(in windup, seconds: 0.15f, answersSeconds: Answers), "0.15s held is still below 0.25s");
        Check.That(sight.Looks(in windup, seconds: 0.11f, answersSeconds: Answers), "0.26s held crosses 0.25s Answers and notifies mind");
        Check.Equal(QuarryArm.WindingUp, sight.Seen.Arm, "creature now perceives quarry windup");

        // 2. Feint adaptation: after 2 step-backs, creature refuses to be baited again until ResetBackOff().
        CreatureMindProfile agileProfile = new(
            new ChooserValues { Nearly = 1f, Clearly = 1.25f, Every = 0.33f, Answers = Answers },
            new ChooserValues { Nearly = 1f, Clearly = 1.25f, Every = 0.24f, Answers = 0f },
            Agile: true,
            IsConstruct: false);
        CreatureMind mind = new(0x55667788u, agileProfile, takesSides: false);
        CreatureChoice stepBack = CreatureChoices.All.Single(c => c.Act == CreatureAct.StepBack);

        CreatureMoment windupMoment = new(
            Resting: false, Rests: false, WasCalm: false, Passive: false,
            QuarrySensed: true, InWakeRange: true, ClearLine: true, CanBeHit: true,
            InReach: true, CooledDown: false, HasPressureTurn: true, MeleeWaiting: false,
            Staggered: false, Biting: false, OffFloor: false, HasDedicatedDisplay: false,
            DisplayActive: false, Threatened: true, SearchingActive: false, HasErrand: false,
            IsTender: false, IsRooted: false, FixtureActive: false, IsFogFoe: false,
            CrawlerCanBite: true, CrawlerCanDrop: false, HasPackFlank: false, HasRingPlace: false,
            Agile: true, IsConstruct: false, GuardRoundAvailable: true,
            Distance: 2.0f, Reach: 2.5f, BackOffCount: 0, Seen: windup);

        Worth firstBack = stepBack.Weighs(in windupMoment);
        mind.NoteBackedOff();
        Worth secondBack = stepBack.Weighs(windupMoment with { BackOffCount = mind.BackOffCount });
        mind.NoteBackedOff();
        Worth thirdBack = stepBack.Weighs(windupMoment with { BackOffCount = mind.BackOffCount });
        Check.That(firstBack.IsPossible && secondBack.IsPossible && secondBack.Number < firstBack.Number,
            $"repeated feints diminish step-back worth ({firstBack.Number} -> {secondBack.Number})");
        Check.That(!thirdBack.IsPossible && thirdBack.WhyNot == "was already baited back; presses in",
            "after two feints, step-back becomes impossible so the creature presses in");
        mind.ResetBackOff();
        Check.Equal(0, mind.BackOffCount, "ResetBackOff restores fresh backoff counter");

        // 3. NewsKind.AboutToGoOff schedules a reaction-delayed Sees() look (at Answers seconds), while Hurt/BrokeOff trigger immediately (0s).
        mind.Chooser.Look(in windupMoment);
        Check.That(mind.Chooser.Until > Answers + 0.05f, $"baseline next look is Every ({mind.Chooser.Until:0.00}s > {Answers:0.00}s)");
        mind.NotifyNews(new News(NewsKind.AboutToGoOff) { Where = Vector3.Zero });
        Check.That(MathF.Abs(mind.Chooser.Until - Answers) < 0.01f && mind.Chooser.State.Sees.Count == 1,
            $"AboutToGoOff delays look by Answers ({mind.Chooser.Until:0.00}s, sees={mind.Chooser.State.Sees.Count})");
        mind.NotifyNews(new News(NewsKind.Hurt));
        Check.That(mind.Chooser.Until <= 0.001f, $"Hurt triggers immediate look (Until={mind.Chooser.Until:0.00}s)");
    }

    private static void DiceDeterminismAndSaveRoundTrip(Grounds _)
    {
        // 1. Consecutive herd member numbers derive distinct non-zero seeds with separated first throws.
        uint[] seeds = [.. Enumerable.Range(0, 6).Select(n => CreatureMind.DiceSeedFor(0xABCD_1234UL, ActorOrigin.Born("draft-hound@cave:1#0", (ulong)n)))];
        Check.That(seeds.All(s => s != 0u) && seeds.Distinct().Count() == seeds.Length,
            "consecutive herd members receive distinct non-zero Dice seeds");
        float[] firstThrows = [.. seeds.Select(s => new Dice(s).Next())];
        Check.That(firstThrows.Distinct().Count() == firstThrows.Length,
            "consecutive herd members produce distinct first Dice throws");

        // 2. CaptureMindSave -> ActorLedgerCodec encode/decode -> RestoreMindSave reproduces bit-identical Dice & Chooser trajectories.
        CreatureMindProfile packProfile = new(
            new ChooserValues { Nearly = 0.82f, Clearly = 1.25f, Every = 0.30f, Answers = 0.25f },
            new ChooserValues { Nearly = 1f, Clearly = 1.25f, Every = 0.24f, Answers = 0f },
            Agile: true,
            IsConstruct: false);

        CreatureMind untouched = new(seeds[0], packProfile, takesSides: true);
        Check.That(untouched.CaptureMindSave() is null, "untouched calm creature returns null MindSave to keep ActorLedger sparse");

        CreatureMind live = new(seeds[0], packProfile, takesSides: true);
        CreatureMoment closeMoment = new(
            Resting: false, Rests: false, WasCalm: false, Passive: false,
            QuarrySensed: true, InWakeRange: true, ClearLine: true, CanBeHit: true,
            InReach: false, CooledDown: true, HasPressureTurn: true, MeleeWaiting: false,
            Staggered: false, Biting: false, OffFloor: false, HasDedicatedDisplay: false,
            DisplayActive: false, Threatened: true, SearchingActive: false, HasErrand: false,
            IsTender: false, IsRooted: false, FixtureActive: false, IsFogFoe: false,
            CrawlerCanBite: true, CrawlerCanDrop: false, HasPackFlank: true, HasRingPlace: false,
            Agile: true, IsConstruct: false, GuardRoundAvailable: true,
            Distance: 6.0f, Reach: 2.5f, BackOffCount: 0, Seen: default);

        // Advance several steps + queue a delayed Sees + step quarry chooser so every MindSave field is populated.
        live.Chooser.Step(0.35f, closeMoment, static m => m);
        live.NotifyNews(new News(NewsKind.AboutToGoOff) { Where = Vector3.UnitX });
        live.Chooser.Step(0.08f, closeMoment, static m => m);
        live.StepQuarry(0.30f, new QuarryMoment(KnowsPlayer: true, PlayerDistance: 9f, PlayerHurtIt: false, KnowsFoe: true, FoeDistance: 5f, FoeHurtIt: false));

        MindSave? captured = live.CaptureMindSave();
        Check.That(captured is not null && captured.DiceState != 0u && captured.SeesSeconds.Length == 1 && captured.QuarryChosen == QuarryChoices.FightRivalName,
            $"captured MindSave carries Dice, tactical state, pending Sees, and quarry choice ({captured})");

        SaveIdentity id = new(1, 0x13246UL);
        ActorLedgerCodec codec = new(id);
        LedgerState<ActorChanges, string> ledgerState = new(1,
        [
            new LedgerEntry<ActorChanges, string>(new ActorId(10UL), ActorOrigin.Born("draft-hound@cave:1#0", 0))
            {
                Kept = new ActorChanges(Health: 25, Mind: captured),
            },
        ]);
        LedgerState<ActorChanges, string> decoded = codec.Decode(codec.Encode(ledgerState));
        MindSave restoredSave = decoded.Entries[0].Kept!.Mind!;
        Check.Equal(captured, restoredSave, "MindSave round-trips bit-identically through ActorLedgerCodec");

        CreatureMind restored = new(0x9999u, packProfile, takesSides: true);
        restored.RestoreMindSave(restoredSave);
        Check.Equal(live.Dice.State, restored.Dice.State, "restored Dice state matches live Dice state exactly");

        // Next 20 close-choice evaluations must produce identical choices and identical final Dice state!
        for (int i = 0; i < 20; i++)
        {
            live.Chooser.Ends();
            restored.Chooser.Ends();
            live.Chooser.Step(0.31f, closeMoment, static m => m);
            restored.Chooser.Step(0.31f, closeMoment, static m => m);
            Check.Equal(live.ChosenAct, restored.ChosenAct, $"post-reload step {i}: chosen act matches live mind identically");
            Check.Equal(live.Dice.State, restored.Dice.State, $"post-reload step {i}: Dice state stays locked in step");
        }
    }

    private static void QuarryAndWildlifeEcology(Grounds _)
    {
        // 1. Cave-vs-ruin quarry chooser hysteresis + HurtBy immediate pivot.
        ChooserValues quarryValues = new() { Nearly = 1f, Clearly = 1.25f, Every = 0.24f, Answers = 0f };
        Chooser<QuarryMoment> quarry = new(QuarryChoices.All, quarryValues, new Dice(0x2468ACE0u));

        // First sight: player alone at 10 m -> chooses hunt player.
        QuarryMoment onlyPlayer = new(KnowsPlayer: true, PlayerDistance: 10f, PlayerHurtIt: false, KnowsFoe: false, FoeDistance: float.PositiveInfinity, FoeHurtIt: false);
        quarry.Step(0.25f, onlyPlayer, static m => m);
        Check.Equal(QuarryChoices.HuntPlayerName, quarry.Chosen?.Name, "picks player when only player is sensed");

        // Rival appears slightly nearer (9 m vs 10 m): ratio 1.077 < 1.25 Clearly -> stays on player!
        QuarryMoment slightlyNearerFoe = onlyPlayer with { KnowsFoe = true, FoeDistance = 9f };
        quarry.Step(0.25f, slightlyNearerFoe, static m => m);
        Check.Equal(QuarryChoices.HuntPlayerName, quarry.Chosen?.Name, "Clearly (1.25x) keeps player over a rival only 1 m nearer");

        // Rival closes to 4 m (much nearer: ratio 1.75 >= 1.25) -> switches to fight rival!
        QuarryMoment closeFoe = onlyPlayer with { KnowsFoe = true, FoeDistance = 4f };
        quarry.Step(0.25f, closeFoe, static m => m);
        Check.Equal(QuarryChoices.FightRivalName, quarry.Chosen?.Name, "switches to rival once clearly nearer");

        // Player shoots it from 12 m -> HurtBy (+80) + Happens() pivots immediately back to player!
        QuarryMoment shotByPlayer = new(KnowsPlayer: true, PlayerDistance: 12f, PlayerHurtIt: true, KnowsFoe: true, FoeDistance: 3f, FoeHurtIt: false);
        quarry.Happens();
        quarry.Step(0.05f, shotByPlayer, static m => m);
        Check.Equal(QuarryChoices.HuntPlayerName, quarry.Chosen?.Name, "HurtBy + Happens() pivots immediately onto whoever struck last");

        // 2. Surface wildlife WildlifeMind: distinct stances + young sheltering + hurt break.
        WildlifeMind wildlife = new(0xCAFE1234u);
        wildlife.Update(new WildlifeMoment(Wariness.Respond, WildlifeActivity.Graze, PressedResponse.Stand, PressedResponse.Stand,
            Young: true, HurtBreak: false, HasWater: false, ToWater: false, Struck: false, PlayerDistance: 4f, NoticeMetres: 25f, ActMetres: 10f), Vector3.Zero, 0.1f);
        Check.Equal(WildlifeAct.Shelter, wildlife.ChosenAct, "pressed young of a standing kind chooses Shelter behind adult");

        wildlife.Update(new WildlifeMoment(Wariness.Respond, WildlifeActivity.Graze, PressedResponse.Stand, PressedResponse.Flee,
            Young: false, HurtBreak: true, HasWater: false, ToWater: false, Struck: true, PlayerDistance: 4f, NoticeMetres: 25f, ActMetres: 10f), Vector3.Zero, 0.1f);
        Check.Equal(WildlifeAct.Flee, wildlife.ChosenAct, "badly hurt standing adult breaks to Flee");
        Check.That((wildlife.Chooser.Why() ?? "").Contains("badly hurt and breaks to flee", StringComparison.Ordinal),
            $"WildlifeMind explains hurt break reason ({wildlife.Chooser.Why()})");
    }

    private static void LiveCreatureExplainAndDeveloperTools(Grounds hall)
    {
        using Arena arena = new(hall, "M-explain-live");
        arena.Jump(40, 52);
        arena.Place("collector", 40, 40, start: "hunt");
        arena.Place("seep-rat", 40, 34, start: "hunt");
        arena.Stand(1.5);

        CreatureModule.SeenCreature collector = arena.Seen.Single(c => c.Kind == "collector");
        CreatureDebugModule creatureDebug = new(() => arena.Creatures);

        // 1. craft.creature.select + craft.creature.inspect + craft.creature.explain
        string sel = creatureDebug.Select(collector.Number.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Check.That(sel.StartsWith("selected ", StringComparison.Ordinal), $"select collector succeeded ({sel})");
        string inspect = creatureDebug.Inspect();
        Check.That(inspect.Contains("mind: choice=", StringComparison.Ordinal)
            && inspect.Contains("quarry: choice=", StringComparison.Ordinal)
            && inspect.Contains("sight: ", StringComparison.Ordinal)
            && inspect.Contains("dice=0x", StringComparison.Ordinal),
            $"craft.creature.inspect includes mind, quarry, sight, and dice ({inspect})");

        string explain = creatureDebug.Explain("selected");
        Check.That(explain.Contains($"collector#{collector.Number}", StringComparison.Ordinal)
            && explain.Contains("why   ", StringComparison.Ordinal)
            && explain.Contains("quarry [", StringComparison.Ordinal),
            $"craft.creature.explain reports live ChoosingMind and quarry reasons ({explain})");

        // 2. Observer follow -> Minds.Follow -> FollowedExplainReadout + DeveloperCreatureRows + DeveloperMindsSummary
        ObserverFollowTarget? followTarget = arena.Creatures.FindFollowTarget($"creature:{collector.Number}");
        Check.That(followTarget is not null && followTarget.Value.Id == $"creature:{collector.Number}",
            "FindFollowTarget resolves awake creature by creature:<id>");
        arena.Stand(0.5);
        string followedExplain = arena.Creatures.FollowedExplainReadout();
        Check.That(followedExplain.Contains($"collector#{collector.Number}", StringComparison.Ordinal)
            && followedExplain.Contains("why   ", StringComparison.Ordinal)
            && followedExplain.Contains("because ", StringComparison.Ordinal),
            $"FollowedExplainReadout explains followed creature live ({followedExplain})");

        IReadOnlyList<DeveloperCreatureRow> rows = arena.Creatures.DeveloperCreatureRows($"creature:{collector.Number}");
        Check.That(rows.Any(r => r.Id == collector.Number && r.Followed && r.ChoiceSummary.Length > 0),
            "DeveloperCreatureRows marks followed creature and includes live ChoiceSummary");
        string summary = arena.Creatures.DeveloperMindsSummary();
        Check.That(summary.Contains("Awake creatures:", StringComparison.Ordinal)
            && summary.Contains($"#{collector.Number} collector", StringComparison.Ordinal),
            $"DeveloperMindsSummary reports awake creatures and current choices ({summary})");

        // 3. Shared RustyWorlds InspectDebugModule (people.list, people.inspect, people.data, people.follow)
        InspectDebugModule inspectDebug = new(() => arena.Creatures.CreateInspector(), () => arena.Creatures.Minds);
        DebugCommandResult listRes = inspectDebug.List();
        Check.That(listRes.Succeeded && listRes.Message.Contains($"collector#{collector.Number}", StringComparison.Ordinal),
            $"people.list includes collector ({listRes.Message})");
        DebugCommandResult followRes = inspectDebug.Follow($"collector#{collector.Number}");
        Check.That(followRes.Succeeded, $"people.follow succeeds ({followRes.Message})");
        arena.Stand(0.25);
        DebugCommandResult inspectRes = inspectDebug.Inspect($"collector#{collector.Number}");
        Check.That(inspectRes.Succeeded && inspectRes.Message.Contains("why   ", StringComparison.Ordinal),
            $"people.inspect explains collector decisions ({inspectRes.Message})");
        DebugCommandResult dataRes = inspectDebug.Data($"collector#{collector.Number}");
        Check.That(dataRes.Succeeded && dataRes.Message.Contains($"collector#{collector.Number}", StringComparison.Ordinal),
            "people.data returns structured JSON for collector");
        Check.That(inspectDebug.Follow("off").Succeeded, "people.follow off stops following cleanly");

        // 4. NotifyBlastThreat delivers reaction-delayed AboutToGoOff without crashing.
        arena.Creatures.NotifyBlastThreat(collector.At + Vector3.UnitX, radiusMetres: 8f);
        arena.Stand(0.3);
        Check.That(arena.Seen.Count > 0, "NotifyBlastThreat integrates cleanly into live Arena stepping");
    }

    /// <summary>
    /// Regression coverage for R13246-1:
    /// (1) Actual displacement moves AWAY from the quarry on the exact update an approaching hunter enters StepBack,
    ///     both outside and inside halt distance.
    /// (2) A Wait turn from MeleeCircle is recorded before choosing (never skipped by StepBack) and honored on the
    ///     exact update the hunter exits StepBack (no strike bypassing meleeWaiting, Wait waypoint applied).
    /// (3) Flanks and Rings only set movement when the scored choice is Flank, never overriding Pursue/Strike.
    /// </summary>
    private static void TacticalWaypointsAndStepBackMeleeTurns(Grounds hall)
    {
        // --- Part 1: Entry to StepBack displaces AWAY from quarry on the exact transition update (outside & inside halt) ---
        foreach (bool insideHalt in new[] { false, true })
        {
            using Arena arena = new(hall, insideHalt ? "M-stepback-entry-inside" : "M-stepback-entry-approach");
            arena.Weapon(WeaponCatalog.WoodMaulId); // WindupSeconds=0.34s (> PackAnswersSeconds=0.25s)
            arena.Jump(40, 44);
            arena.Place("draft-hound", 40, 38, start: "hunt");
            CreatureModule.SeenCreature hound = arena.Seen.Single();
            // Let threat display finish so the hound is actively pursuing toward the player.
            Check.That(arena.Stand(4.0, until: () => arena.Creatures.SeenMind(hound.Number).ChosenAct == CreatureAct.Pursue),
                $"draft-hound finishes display and enters Pursue (insideHalt={insideHalt})");

            CreatureModule.SeenMindState ready = arena.Creatures.SeenMind(hound.Number);
            float startDist = insideHalt ? (float)(ready.HaltDistance * 0.80d) : (float)(ready.ReachDistance * 1.15d);
            arena.Shift(hound, arena.PlayerAt.X, arena.PlayerAt.Y - startDist);
            arena.Creatures.PutAttackOnCooldown(hound.Number);
            arena.Advance(1);

            CreatureModule.SeenMindState beforeAttack = arena.Creatures.SeenMind(hound.Number);
            Check.Equal(CreatureAct.Pursue, beforeAttack.ChosenAct, $"hound starts windup in Pursue (insideHalt={insideHalt})");
            if (!insideHalt)
            {
                Check.That(beforeAttack.Waypoint is Vector2 wpBefore
                    && Vector2.Distance(wpBefore, arena.PlayerAt) < Vector2.Distance(beforeAttack.Position, arena.PlayerAt),
                    "approaching hound waypoint points toward player before windup");
            }

            // Trigger real heavy maul swing slightly off-axis (> 40 deg arc, still facing forward so TurnedAway stays false)
            // so the swing winds up without killing the hound; check actual displacement on the exact entry update.
            arena.Look(arena.PlayerAt.X + 8f, arena.PlayerAt.Y - 6f);
            arena.PressAttack();
            bool enteredStepBack = false;
            for (int tick = 0; tick < 60; tick++)
            {
                CreatureModule.SeenMindState prev = arena.Creatures.SeenMind(hound.Number);
                Vector2 playerBefore = arena.PlayerAt;
                float prevDist = Vector2.Distance(prev.Position, playerBefore);
                arena.Advance(1);
                CreatureModule.SeenMindState now = arena.Creatures.SeenMind(hound.Number);
                float nowDist = Vector2.Distance(now.Position, arena.PlayerAt);
                if (prev.ChosenAct != CreatureAct.StepBack && now.ChosenAct == CreatureAct.StepBack)
                {
                    enteredStepBack = true;
                    if (insideHalt)
                    {
                        Check.That(prevDist <= prev.HaltDistance + 0.05d,
                            $"hound was inside halt distance on entry to StepBack (prevDist={prevDist:F2}, halt={prev.HaltDistance:F2})");
                    }
                    Check.That(nowDist > prevDist + 0.02f,
                        $"actual displacement on exact StepBack entry update moves AWAY from quarry (insideHalt={insideHalt}, prevDist={prevDist:F3} -> nowDist={nowDist:F3})");
                    Check.That(now.Waypoint is Vector2 wpNow && Vector2.Distance(wpNow, arena.PlayerAt) > prevDist,
                        $"StepBack waypoint points away from quarry on entry update (insideHalt={insideHalt})");
                    break;
                }
            }

            Check.That(enteredStepBack, $"approaching draft-hound entered StepBack on WoodMaul windup (insideHalt={insideHalt})");
        }

        // --- Part 2: Wait turn from MeleeCircle is recorded during StepBack and honored on exact exit update ---
        {
            using Arena arena = new(hall, "M-stepback-exit-wait");
            arena.Weapon(WeaponCatalog.WoodMaulId);
            arena.Jump(40, 44);
            // Place 4 draft-hounds: 3 close holders fill all 3 MeleeCircle slots; #4 stands just outside them within reach.
            arena.Place("draft-hound", 41.4f, 44.0f, start: "hunt");
            arena.Place("draft-hound", 38.6f, 44.0f, start: "hunt");
            arena.Place("draft-hound", 40.0f, 45.4f, start: "hunt");
            arena.Place("draft-hound", 40.0f, 41.8f, start: "hunt");

            int[] ids = [.. arena.Seen.Select(s => s.Number)];
            int waiterId = ids[3];
            // Wait until threat displays finish, the 3 close hounds occupy all 3 slots, and hunter #4 holds MeleeTurnKind.Wait.
            // Keep the 3 close slot holders on attack cooldown so their bites do not flinch or push the player before the windup test.
            Check.That(arena.Stand(4.0, until: () =>
            {
                for (int h = 0; h < 3; h++) arena.Creatures.PutAttackOnCooldown(ids[h]);
                CreatureModule.SeenMindState st = arena.Creatures.SeenMind(waiterId);
                return st.ChosenAct == CreatureAct.HoldRing
                    && st.MeleeWaiting
                    && st.MeleeTurn is { Kind: MeleeTurnKind.Wait }
                    && arena.Creatures.Fighting?.PlayerDoing.Is == DoingIs.Free;
            }), "4th hound finishes display and receives MeleeCircle Wait turn while 3 close hounds hold all slots");

            // Shift #4 within strike reach while keeping the 3 holders closer so #4 remains the Wait-ring claimant,
            // put #4 on cooldown so StepBack (62) ties HoldRing (62) on windup, and pick a deterministic Dice draw that enters StepBack.
            arena.Shift(arena.Seen.Single(s => s.Number == waiterId), arena.PlayerAt.X, arena.PlayerAt.Y - 2.0f);
            arena.Creatures.PutAttackOnCooldown(waiterId);
            CreatureMind waiterMind = arena.Creatures.LiveMindOf(waiterId)!;

            // Choose a Dice state whose first Next() draw selects StepBack (listed after HoldRing in CreatureChoices.All, so >= 0.5).
            uint stepBackDice = FindDiceSeed(static v => v > 0.75f);

            // Swing south-west (clear of all 4 hounds) so WoodMaul winds up without killing any hound.
            // Keep #4 within reach (1.8m south, still farther than the 3 close slot holders at 1.4m) while Sight builds.
            arena.Look(arena.PlayerAt.X - 6f, arena.PlayerAt.Y - 6f);
            arena.PressAttack();
            bool sawStepBackWithWait = false;
            for (int tick = 0; tick < 60; tick++)
            {
                for (int h = 0; h < 3; h++) arena.Creatures.PutAttackOnCooldown(ids[h]);
                arena.Shift(arena.Seen.Single(s => s.Number == waiterId), arena.PlayerAt.X, arena.PlayerAt.Y - 1.8f);
                arena.Creatures.PutAttackOnCooldown(waiterId);
                waiterMind.Dice.State = stepBackDice;
                arena.Advance(1);
                CreatureModule.SeenMindState st = arena.Creatures.SeenMind(waiterId);
                if (st.ChosenAct == CreatureAct.StepBack)
                {
                    Check.That(st.MeleeWaiting && st.MeleeTurn is { Kind: MeleeTurnKind.Wait },
                        "Wait turn is STILL recorded in meleeWaiting while hunter is in StepBack");
                    sawStepBackWithWait = true;
                    break;
                }
            }
            Check.That(sawStepBackWithWait,
                $"waiter hunter entered StepBack while holding a Wait turn (act={arena.Creatures.SeenMind(waiterId).ChosenAct}, sight={waiterMind.Sight.Describe()}, why={waiterMind.Chooser.Why()})");

            // Now clear cooldown on #4 and keep #4 inside strike reach (still farther than the 3 close slot holders)
            // so Strike (75+) WOULD win immediately on exit if meleeWaiting were skipped!
            arena.Creatures.ClearAttackCooldown(waiterId);

            bool exitedStepBackHonoringWait = false;
            for (int tick = 0; tick < 120; tick++)
            {
                for (int h = 0; h < 3; h++) arena.Creatures.PutAttackOnCooldown(ids[h]);
                CreatureModule.SeenMindState prev = arena.Creatures.SeenMind(waiterId);
                // Keep #4 inside reach on each tick while still in StepBack so exit tests strike suppression inside reach.
                if (prev.ChosenAct == CreatureAct.StepBack)
                    arena.Shift(arena.Seen.Single(s => s.Number == waiterId), arena.PlayerAt.X, arena.PlayerAt.Y - 1.85f);
                arena.Advance(1);
                CreatureModule.SeenMindState now = arena.Creatures.SeenMind(waiterId);
                if (prev.ChosenAct == CreatureAct.StepBack && now.ChosenAct != CreatureAct.StepBack)
                {
                    exitedStepBackHonoringWait = true;
                    Check.That(now.MeleeWaiting && now.MeleeTurn is { Kind: MeleeTurnKind.Wait },
                        "Wait turn remains recorded on exact update leaving StepBack");
                    Check.That(now.ChosenAct != CreatureAct.Strike && now.ChosenAct == CreatureAct.HoldRing,
                        $"exiting StepBack under Wait turn chooses HoldRing instead of Strike (was {now.ChosenAct})");
                    Check.That(now.BiteSeconds <= 0d && !now.HasPendingBlow,
                        "exiting StepBack under Wait turn launches no strike bypassing meleeWaiting");
                    Vector2 expectedWait = new(now.MeleeTurn!.Value.Point.X, now.MeleeTurn.Value.Point.Z);
                    Check.That(now.Waypoint is Vector2 wpExit && Vector2.Distance(wpExit, expectedWait) < 0.05f,
                        $"exit waypoint resolves immediately to MeleeCircle Wait point (wp={now.Waypoint}, wait={expectedWait})");
                    break;
                }
            }
            Check.That(exitedStepBackHonoringWait,
                $"hunter exited StepBack and honored MeleeCircle Wait turn without striking (act={arena.Creatures.SeenMind(waiterId).ChosenAct}, why={waiterMind.Chooser.Why()})");
        }

        // --- Part 3: Flanks and Rings only govern movement when the scored choice is Flank ---
        {
            using Arena arena = new(hall, "M-flank-ring-choice-gating");
            arena.Jump(40, 44);
            arena.Place("draft-hound", 40, 26, count: 3, start: "hunt");
            int flankerId = arena.Seen.First(s => arena.Creatures.SeenMind(s.Number).Side != 0).Number;

            // Wait for threat displays to finish so the pack is actively hunting at medium range (> CloseMetres -> HasPackFlank).
            Check.That(arena.Stand(4.0, until: () =>
            {
                CreatureModule.SeenMindState st = arena.Creatures.SeenMind(flankerId);
                return st.ChosenAct is CreatureAct.Flank or CreatureAct.Pursue;
            }), "pack flanker finishes display and begins hunting");

            // Keep flanker well outside CloseMetres (14m away) so HunterRules.Flank is non-null.
            arena.Shift(arena.Seen.Single(s => s.Number == flankerId), 40.0f, arena.PlayerAt.Y - 14.0f);
            CreatureMind flankerMind = arena.Creatures.LiveMindOf(flankerId)!;

            // Draw values: Flank (68) comes BEFORE Pursue (60) in CreatureChoices.All (total 128).
            // Next() < 68/128 (~0.53) picks Flank; Next() > 68/128 picks Pursue.
            uint drawFlankSeed = FindDiceSeed(static v => v < 0.20f);
            uint drawPursueSeed = FindDiceSeed(static v => v > 0.80f);

            // 3a. Scored choice = Flank -> waypoint MUST match HunterRules.Flank on that exact update.
            flankerMind.Dice.State = drawFlankSeed;
            flankerMind.Chooser.Ends();
            arena.Advance(1);
            CreatureModule.SeenMindState packFlankState = arena.Creatures.SeenMind(flankerId);
            Vector2? expectedPackFlank = HunterRules.Flank(packFlankState.Position, arena.PlayerAt, packFlankState.Side, packFlankState.Pack!);
            Check.Equal(CreatureAct.Flank, packFlankState.ChosenAct, "flanker chooses Flank on low draw");
            Check.That(expectedPackFlank is Vector2 pf && packFlankState.Waypoint is Vector2 wpPf && Vector2.Distance(wpPf, pf) < 0.35f,
                $"when Flank is chosen, waypoint executes HunterRules.Flank (wp={packFlankState.Waypoint}, expected={expectedPackFlank})");

            // 3b. Scored choice = Pursue while HasPackFlank is STILL true -> Flanks() must NOT override movement!
            arena.Shift(arena.Seen.Single(s => s.Number == flankerId), 40.0f, arena.PlayerAt.Y - 14.0f);
            flankerMind.Dice.State = drawPursueSeed;
            flankerMind.Chooser.Ends();
            arena.Advance(1);
            CreatureModule.SeenMindState packPursueState = arena.Creatures.SeenMind(flankerId);
            Vector2? ignoredPackFlank = HunterRules.Flank(packPursueState.Position, arena.PlayerAt, packPursueState.Side, packPursueState.Pack!);
            Check.Equal(CreatureAct.Pursue, packPursueState.ChosenAct, "flanker chooses Pursue on high draw while HasPackFlank is true");
            Check.That(ignoredPackFlank is Vector2 ipf && packPursueState.Waypoint is Vector2 wpPp && Vector2.Distance(wpPp, ipf) > 0.5f,
                $"when Pursue is chosen, Flanks() does not override waypoint (wp={packPursueState.Waypoint}, ignoredFlank={ignoredPackFlank})");

            // 3c & 3d. Inside CloseMetres (HasRingPlace is true, HasPackFlank is false): Rings() only runs for Flank, NOT Pursue!
            int leaderId = arena.Seen.Single(s => arena.Creatures.SeenMind(s.Number).Side == 0).Number;
            // Put leader and flanker at 5m south (inside CloseMetres, outside ReachMetres), third hound far out of the way.
            arena.Shift(arena.Seen.Single(s => s.Number == leaderId), 40.0f, arena.PlayerAt.Y - 4.5f);
            arena.Shift(arena.Seen.Single(s => s.Number == flankerId), 40.0f, arena.PlayerAt.Y - 5.0f);
            int thirdId = arena.Seen.Single(s => s.Number != leaderId && s.Number != flankerId).Number;
            arena.Shift(arena.Seen.Single(s => s.Number == thirdId), 20.0f, 20.0f);

            flankerMind.Dice.State = drawFlankSeed;
            flankerMind.Chooser.Ends();
            arena.Advance(1);
            CreatureModule.SeenMindState ringFlankState = arena.Creatures.SeenMind(flankerId);
            Vector2? expectedRing = arena.Creatures.ExpectedRingWaypoint(flankerId, arena.PlayerAt);
            Check.Equal(CreatureAct.Flank, ringFlankState.ChosenAct, "close pack member chooses Flank for Ring placement on low draw");
            Check.That(expectedRing is Vector2 er && ringFlankState.Waypoint is Vector2 wpRf && Vector2.Distance(wpRf, er) < 0.25f,
                $"when Flank is chosen inside CloseMetres, waypoint executes HunterRules.Ring (wp={ringFlankState.Waypoint}, ring={expectedRing})");

            arena.Shift(arena.Seen.Single(s => s.Number == leaderId), 40.0f, arena.PlayerAt.Y - 4.5f);
            arena.Shift(arena.Seen.Single(s => s.Number == flankerId), 40.0f, arena.PlayerAt.Y - 5.0f);
            flankerMind.Dice.State = drawPursueSeed;
            flankerMind.Chooser.Ends();
            arena.Advance(1);
            CreatureModule.SeenMindState ringPursueState = arena.Creatures.SeenMind(flankerId);
            Vector2? ignoredRing = arena.Creatures.ExpectedRingWaypoint(flankerId, arena.PlayerAt);
            Check.Equal(CreatureAct.Pursue, ringPursueState.ChosenAct, "close pack member chooses Pursue on high draw while HasRingPlace is true");
            Check.That(ignoredRing is Vector2 ir && ringPursueState.Waypoint is Vector2 wpRp && Vector2.Distance(wpRp, ir) > 0.25f,
                $"when Pursue is chosen inside CloseMetres, Rings() does not override waypoint (wp={ringPursueState.Waypoint}, ignoredRing={ignoredRing})");
        }
    }

    /// <summary>
    /// Regression coverage for R13246-2 (wildlife):
    /// Save while a herd is wary with untouched dice and NO health changes, let it calm down without damage,
    /// save a second time (both same-session and post-reload), and verify GameActors.Save does NOT skip the
    /// write and removes the stale wary choice from disk.
    /// </summary>
    internal static void HerdCalmClearsSavedMind(Grounds savedPasture)
    {
        const string Herd = "hipparion@-1,-1#0";
        using Pasture field = new(savedPasture, "M-herd-calm-dirty");
        Check.That(HerdRuns.Find(field, Herd, field.HomeOf(Herd)), "hipparion herd wakes for calm-dirty test");

        // Approach without damaging anyone until the herd becomes wary (Look/Warn/Flee) with untouched dice.
        WildlifeModule.SeenAnimal target = field.Seen.First(one => one.Herd == Herd && !one.Young);
        int fullHealth = target.Health;
        field.Put(Pasture.Flat(target.At) + new Vector2(12f, 0f));
        field.Stand(2.5, until: () =>
        {
            HerdPick pick = field.Wildlife.HerdMembers().First(h => h.Pick.Name == target.Name).Pick;
            return !field.Wildlife.InspectMember(pick).Contains("mind: choice=calm", StringComparison.Ordinal);
        });

        HerdPick waryPick = field.Wildlife.HerdMembers().First(h => h.Pick.Name == target.Name).Pick;
        ActorId targetActor = field.Wildlife.ActorIdOf(waryPick)!.Value;
        string waryInspect = field.Wildlife.InspectMember(waryPick);
        Check.That(!waryInspect.Contains("mind: choice=calm", StringComparison.Ordinal),
            $"undamaged hipparion becomes wary before Save #1 ({waryInspect})");
        Check.Equal(fullHealth, field.Seen.Single(a => a.Name == target.Name).Health,
            "no health damage occurred before Save #1");

        // Save #1 writes the wary mind to disk.
        int savesBeforeFirst = field.Saves;
        Check.That(field.Actors.Save(), "Save #1 succeeds");
        Check.Equal(savesBeforeFirst + 1, field.Saves, "Save #1 writes wary mind to disk without any damage");
        Check.That(field.Actors.Ledger.Read().Entries.Any(e => e.Id == targetActor && e.Kept?.Mind is { Chosen: not "calm" }),
            "ledger holds non-default wary MindSave after Save #1");

        // Step outside NoticeMetres (60m) but inside SleepMetres so the herd stays awake and calms down without damage.
        Vector2 calmSpot = Pasture.Flat(field.Seen.First(one => one.Herd == Herd).At) + new Vector2(85f, 0f);
        field.Put(calmSpot);
        field.Stand(60.0, until: () =>
            field.Seen.Where(a => a.Herd == Herd).All(a => a.Does == "Calm")
            && field.Wildlife.HerdMembers().Where(h => h.Pick.Name.StartsWith($"{Herd}/", StringComparison.Ordinal))
                .All(h => field.Wildlife.InspectMember(h.Pick).Contains("mind: choice=calm", StringComparison.Ordinal)));

        Check.That(field.Seen.Any(a => a.Name == target.Name && a.Does == "Calm" && a.Health == fullHealth),
            "hipparion calmed down while still awake with full health");

        // Save #2 MUST NOT skip the write even though dice never rolled and health never changed!
        int savesBeforeSecond = field.Saves;
        Check.That(field.Actors.Save(), "Save #2 succeeds");
        Check.Equal(savesBeforeSecond + 1, field.Saves,
            "Save #2 marks ledger dirty and writes removal of saved wary mind when herd returns to Calm");

        // Reload and verify the stale wary choice is GONE from disk.
        field.Reload();
        Check.That(!field.Actors.Ledger.Knows(targetActor) || field.Actors.Ledger.KeptOf(targetActor)?.Mind is null,
            "reloaded ledger has no stale wary MindSave left on disk after second save");

        // Also verify the post-reload calming path: Save wary -> Reload #1 -> calm down -> Save #2 -> Reload #2.
        Check.That(HerdRuns.Find(field, Herd, field.HomeOf(Herd)), "hipparion herd wakes for post-reload calm test");
        target = field.Seen.First(one => one.Herd == Herd && !one.Young);
        field.Put(Pasture.Flat(target.At) + new Vector2(12f, 0f));
        field.Stand(2.5, until: () =>
        {
            HerdPick pick = field.Wildlife.HerdMembers().First(h => h.Pick.Name == target.Name).Pick;
            return !field.Wildlife.InspectMember(pick).Contains("mind: choice=calm", StringComparison.Ordinal);
        });
        targetActor = field.Wildlife.ActorIdOf(field.Wildlife.HerdMembers().First(h => h.Pick.Name == target.Name).Pick)!.Value;
        Check.That(field.Actors.Save(), "post-reload test Save #1 writes wary choice");
        field.Reload();
        Check.That(field.Actors.Ledger.Knows(targetActor) && field.Actors.Ledger.KeptOf(targetActor)?.Mind is not null,
            "Reload #1 restores saved wary MindSave from disk");
        Check.Equal(0, field.Saves, "freshly reloaded session starts clean (0 saves)");

        // Wake herd at a calm distance without hurting anyone, let it calm down, then save again.
        Check.That(HerdRuns.Find(field, Herd, field.HomeOf(Herd)), "herd wakes after Reload #1");
        Vector2 postReloadCalmSpot = Pasture.Flat(field.Seen.First(one => one.Herd == Herd).At) + new Vector2(85f, 0f);
        field.Put(postReloadCalmSpot);
        field.Stand(60.0, until: () =>
            field.Seen.Where(a => a.Herd == Herd).All(a => a.Does == "Calm")
            && field.Wildlife.HerdMembers().Where(h => h.Pick.Name.StartsWith($"{Herd}/", StringComparison.Ordinal))
                .All(h => field.Wildlife.InspectMember(h.Pick).Contains("mind: choice=calm", StringComparison.Ordinal)));

        int savesBeforePostReloadClear = field.Saves;
        Check.That(field.Actors.Save(), "post-reload Save #2 succeeds");
        Check.Equal(savesBeforePostReloadClear + 1, field.Saves,
            "post-reload Save #2 writes removal of restored wary state once herd calms without damage");
        field.Reload();
        Check.That(!field.Actors.Ledger.Knows(targetActor) || field.Actors.Ledger.KeptOf(targetActor)?.Mind is null,
            "Reload #2 confirms stale wary state is gone from disk");
    }

    /// <summary>
    /// Regression coverage for R13246-2 (creatures):
    /// (1) A triggered look that rolls Dice while keeping the SAME tactic (Flank -> Flank) marks GameActors dirty
    ///     so a second save writes the updated DiceState to disk with zero health changes.
    /// (2) A persistent creature whose saved non-default mind returns to Rest/Idle with untouched Dice marks
    ///     GameActors dirty so a second save removes the stale MindSave from disk with zero health changes.
    /// </summary>
    internal static void CreatureMindDirtySaves(Grounds savedGrounds)
    {
        Vector2 home = new(24, 24), far = new(-110, -110);

        // --- Part 1: Same-tactic Dice re-roll marks ledger dirty and persists on Save #2 without health changes ---
        HerdRecord packHome = new("draft-hound@mind-reroll#0", "draft-hound", home, 2);
        ActorId flankerWho;
        uint diceAfterSameTacticRoll;
        using (Arena arena = new(savedGrounds, "M-creature-reroll-save"))
        {
            arena.Outside(far, loaded: [home]);
            arena.Admit(packHome, alive: 2);
            CreatureModule.SeenCreature flanker = arena.OfHome(packHome).Single(c => arena.Creatures.SeenMind(c.Number).Side != 0);
            int fullHealth = flanker.Health;
            flankerWho = arena.Creatures.SeenMind(flanker.Number).Who;

            // Wake the resting pack from within WakeRange, then step back to ~14m so HasPackFlank (> CloseMetres) is active!
            arena.PutBeside(home, 5f);
            arena.Rouse();
            arena.PutBeside(home, 14f);
            for (int i = 0; i < 60 * 5 && arena.Creatures.SeenMind(flanker.Number).ChosenAct is not (CreatureAct.Flank or CreatureAct.Pursue); i++)
                arena.Advance(1);

            // Keep distance > CloseMetres so HasPackFlank stays active for both Save #1 and the same-tactic re-roll.
            arena.PutBeside(arena.Creatures.SeenMind(flanker.Number).Position, 14f);
            CreatureMind mind = arena.Creatures.LiveMindOf(flanker.Number)!;
            // Ensure it is on Flank right now, then Save #1 to clear GameActors.changed.
            uint firstFlankSeed = FindDiceSeed(static v => v < 0.20f);
            mind.Dice.State = firstFlankSeed;
            mind.Chooser.Ends();
            arena.Advance(1);

            CreatureModule.SeenMindState afterSave1Ready = arena.Creatures.SeenMind(flanker.Number);
            Check.Equal(CreatureAct.Flank, afterSave1Ready.ChosenAct, "persistent pack hound is on Flank before Save #1");
            Check.Equal(fullHealth, arena.OfHome(packHome).Single(c => c.Number == flanker.Number).Health,
                "no creature health damage before Save #1");

            int savesBefore1 = arena.ActorSaves;
            Check.That(arena.Actors.Save(), "creature Save #1 succeeds");
            Check.Equal(savesBefore1 + 1, arena.ActorSaves, "Save #1 persists initial Flank mind and Dice");

            // Find a Dice state on Flank whose VERY NEXT triggered look rolls Dice AND draws the SAME tactic (Flank)!
            // Flank (68) vs Pursue (60): draw < 68/128 (~0.53) picks Flank again.
            while (new Dice(mind.Dice.State).Next() >= 0.45f)
            {
                arena.PutBeside(arena.Creatures.SeenMind(flanker.Number).Position, 14f);
                mind.Chooser.Happens();
                arena.Advance(1);
                if (arena.Creatures.SeenMind(flanker.Number).ChosenAct != CreatureAct.Flank)
                {
                    mind.Dice.State = firstFlankSeed;
                    mind.Chooser.Ends();
                    arena.Advance(1);
                }
            }
            // Re-save to guarantee GameActors.changed == false right before the same-tactic re-roll!
            Check.That(arena.Actors.Save(), "clean baseline save succeeds before same-tactic re-roll");
            int savesBeforeSameTacticRoll = arena.ActorSaves;
            CreatureModule.SeenMindState preRoll = arena.Creatures.SeenMind(flanker.Number);
            Check.Equal(CreatureAct.Flank, preRoll.ChosenAct, "pre-roll state is Flank");
            uint preRollDice = preRoll.DiceState;

            // Keep distance > CloseMetres, then trigger a fresh look via Happens() inside Minds.Step -> Choose rolls Dice
            // BEFORE CarryMindWish runs, drawing the SAME tactic (Flank -> Flank) with ZERO health changes!
            arena.PutBeside(preRoll.Position, 14f);
            mind.Chooser.Happens();
            arena.Advance(1);

            CreatureModule.SeenMindState postRoll = arena.Creatures.SeenMind(flanker.Number);
            Check.Equal(CreatureAct.Flank, postRoll.ChosenAct, "triggered look kept the exact same Flank tactic");
            Check.That(postRoll.DiceState != preRollDice,
                $"triggered look rolled Dice while keeping Flank (0x{preRollDice:X8} -> 0x{postRoll.DiceState:X8})");
            Check.Equal(fullHealth, arena.OfHome(packHome).Single(c => c.Number == flanker.Number).Health,
                "no creature health damage occurred during same-tactic re-roll");

            diceAfterSameTacticRoll = postRoll.DiceState;
            Check.That(arena.Actors.Save(), "creature Save #2 succeeds after same-tactic re-roll");
            Check.Equal(savesBeforeSameTacticRoll + 1, arena.ActorSaves,
                "Save #2 writes updated DiceState even when the roll kept the same Flank tactic");
        }

        // Reload in a brand-new Arena over the same ProductStore and confirm updated DiceState is on disk.
        using (Arena reloaded = new(savedGrounds, "M-creature-reroll-reload"))
        {
            MindSave? onDisk = reloaded.Actors.Ledger.KeptOf(flankerWho)?.Mind;
            Check.That(onDisk is not null && onDisk.DiceState == diceAfterSameTacticRoll,
                $"reloaded ledger persisted post-roll DiceState 0x{diceAfterSameTacticRoll:X8} (was {onDisk})");
        }

        // --- Part 2: Creature saved with non-default mind and untouched Dice calms to Rest/Idle -> Save #2 clears disk ---
        Vector2 soloHome = new(-24, 24);
        HerdRecord soloRecord = new("draft-hound@mind-calm#0", "draft-hound", soloHome, 1);
        ActorId soloWho;
        using (Arena arena = new(savedGrounds, "M-creature-calm-save"))
        {
            arena.Outside(far, loaded: [soloHome]);
            arena.Admit(soloRecord, alive: 1);
            CreatureModule.SeenCreature solo = arena.OfHome(soloRecord).Single();
            int fullHealth = solo.Health;
            soloWho = arena.Creatures.SeenMind(solo.Number).Who;

            // Stand 10m away so the solo hound wakes and pursues/displays with untouched Dice (only 1 choice wins -> no roll!).
            arena.PutBeside(soloHome, 10f);
            for (int i = 0; i < 60 * 3 && !arena.Creatures.SeenMind(solo.Number).HasNonDefaultState; i++)
                arena.Advance(1);

            CreatureModule.SeenMindState engaged = arena.Creatures.SeenMind(solo.Number);
            Check.That(engaged.HasNonDefaultState && engaged.DiceState == engaged.InitialDiceSeed,
                $"solo hound has non-default choice with untouched dice before Save #1 (act={engaged.ChosenAct}, dice=0x{engaged.DiceState:X8})");
            Check.Equal(fullHealth, arena.OfHome(soloRecord).Single().Health, "solo hound took no damage");

            int savesBefore1 = arena.ActorSaves;
            Check.That(arena.Actors.Save(), "solo creature Save #1 succeeds");
            Check.Equal(savesBefore1 + 1, arena.ActorSaves, "Save #1 writes non-default mind to disk");
            Check.That(arena.Actors.Ledger.Read().Entries.Any(e => e.Id == soloWho && e.Kept?.Mind is not null),
                "ledger holds non-default MindSave for solo hound after Save #1");

            // Hide player until solo hound finishes searching and calms back to Rest/Idle with untouched Dice and zero damage.
            arena.Unseen(120);
            for (int i = 0; i < 60 * 25 && arena.Creatures.SeenMind(solo.Number).HasNonDefaultState; i++)
                arena.Advance(1);

            CreatureModule.SeenMindState calmed = arena.Creatures.SeenMind(solo.Number);
            Check.That(!calmed.HasNonDefaultState && calmed.DiceState == calmed.InitialDiceSeed,
                $"solo hound returned to default state with untouched dice (act={calmed.ChosenAct}, dice=0x{calmed.DiceState:X8})");
            Check.Equal(fullHealth, arena.OfHome(soloRecord).Single().Health, "solo hound still took no damage");

            int savesBefore2 = arena.ActorSaves;
            Check.That(arena.Actors.Save(), "solo creature Save #2 succeeds");
            Check.Equal(savesBefore2 + 1, arena.ActorSaves,
                "Save #2 marks ledger dirty and writes removal of saved non-default mind when solo creature returns to Rest/Idle");
        }

        // Reload and verify the stale non-default mind is GONE from disk.
        using (Arena reloaded = new(savedGrounds, "M-creature-calm-reload"))
        {
            Check.That(!reloaded.Actors.Ledger.Knows(soloWho) || reloaded.Actors.Ledger.KeptOf(soloWho)?.Mind is null,
                "reloaded ledger has no stale MindSave left on disk after solo creature returned to Rest/Idle");
        }
    }

    private static uint FindDiceSeed(Func<float, bool> match)
    {
        for (uint seed = 1u; seed < 10_000u; seed++)
        {
            if (match(new Dice(seed).Next())) return seed;
        }
        throw new InvalidOperationException("No Dice seed matched predicate.");
    }

    private static string ExtractToken(string text, string prefix)
    {
        int start = text.IndexOf(prefix, StringComparison.Ordinal);
        if (start < 0) return string.Empty;
        int end = text.IndexOfAny([' ', '|', ']'], start + prefix.Length);
        return end < 0 ? text[start..] : text[start..end];
    }
}
