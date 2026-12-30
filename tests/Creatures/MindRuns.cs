using System.Numerics;
using CraftSurvive.Game.Modules.Actors;
using CraftSurvive.Game.Modules.Creatures;
using CraftSurvive.Game.Modules.Debugging;
using CraftSurvive.Game.Modules.Wildlife;
using CraftSurvive.Game.Modules.World;
using Rusty.Engine.Debugging;
using Rusty.Engine.Entities;
using RustyWorlds.Actors;
using RustyWorlds.Developing;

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

    private static string ExtractToken(string text, string prefix)
    {
        int start = text.IndexOf(prefix, StringComparison.Ordinal);
        if (start < 0) return string.Empty;
        int end = text.IndexOfAny([' ', '|', ']'], start + prefix.Length);
        return end < 0 ? text[start..] : text[start..end];
    }
}
