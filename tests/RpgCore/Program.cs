using System.Numerics;
using CraftSurvive.Game.Modules.Combat;
using CraftSurvive.Game.Modules.Creatures;
using CraftSurvive.Game.Modules.Player;
using CraftSurvive.Game.Modules.Rpg;
using CraftSurvive.Game.Modules.World;
using CraftSurvive.Game.Tests;

// The adventurer's rules, checked without a host: damage and armour, whether a blow lands, what a kill gives, a creature's
// states and steps, and the player's defeat and return.

// --- damage and armour arithmetic -------------------------------------------------
Check.That(ArmourRules.Reduce(100, DamageType.Cutting, new ArmourProfile(0)) == 100,
    "no armour must pass the whole blow");
Check.That(ArmourRules.Reduce(100, DamageType.Cutting, new ArmourProfile(10)) == 80,
    "ten points of cutting armour at two percent each must leave eighty");
Check.That(ArmourRules.Reduce(100, DamageType.Blunt, new ArmourProfile(10)) == 90,
    "blunt must find the gaps and use half the armour");
Check.That(ArmourRules.Reduce(100, DamageType.Piercing, new ArmourProfile(10)) == 85,
    "piercing must use three quarters of the armour");
Check.That(ArmourRules.Reduce(100, DamageType.Frost, new ArmourProfile(10)) == 90,
    "frost must be slowed by half the armour");
Check.That(ArmourRules.Reduce(100, DamageType.Fire, new ArmourProfile(40)) == 100,
    "fire must ignore armour entirely");
Check.That(ArmourRules.Reduce(100, DamageType.Cutting, new ArmourProfile(100)) == 25,
    "armour must never remove more than three quarters of a blow");
Check.That(ArmourRules.Reduce(1, DamageType.Cutting, new ArmourProfile(100)) == ArmourRules.MinimumDamage,
    "a landed blow must always do at least one point");
Check.That(ArmourRules.Reduce(0, DamageType.Cutting, new ArmourProfile(10)) == 0,
    "nothing incoming must stay nothing");

// --- attack resolution -------------------------------------------------------------
CharacterAttributes starting = CharacterAttributes.Starting;
AttackProfile unarmed = AttackProfile.Unarmed(starting);
DefenceProfile bare = new(Evasion: 60, Armour: ArmourProfile.None);
int exactHitRoll = bare.Evasion - unarmed.Accuracy;
Check.That(!CombatRules.Resolve(1, unarmed, bare).Hit, "the lowest roll must miss a starting evasion");
Check.That(CombatRules.Resolve(exactHitRoll, unarmed, bare).Hit, "meeting the evasion exactly must hit");
Check.That(!CombatRules.Resolve(exactHitRoll - 1, unarmed, bare).Hit, "one under the evasion must miss");
Check.That(unarmed.Accuracy < bare.Evasion,
    "an unarmed attack must not outclass a starting evasion, or the roll would not matter");
AttackOutcome ordinary = CombatRules.Resolve(50, unarmed, bare);
Check.That(ordinary.Hit && !ordinary.Critical, "a middling roll must land without being critical");
Check.That(ordinary.RawDamage == unarmed.Power + 5, "raw damage must be power plus one point per full ten of the roll");
AttackOutcome critical = CombatRules.Resolve(CombatRules.CriticalRoll, unarmed, bare);
Check.That(critical.Critical && critical.RawDamage == (unarmed.Power + (CombatRules.CriticalRoll / CombatRules.RollDamageDivisor)) * 2,
    "a critical blow must double the raw damage");
Check.That(CombatRules.Resolve(100, unarmed, new DefenceProfile(60, new ArmourProfile(10))).Damage
    == ArmourRules.Reduce(CombatRules.Resolve(100, unarmed, bare).RawDamage, unarmed.Type, new ArmourProfile(10)),
    "armour must apply to the raw damage the roll produced");
Check.Throws<ArgumentOutOfRangeException>(() => CombatRules.Resolve(0, unarmed, bare), "a roll of zero must be refused");

// --- derived statistics and progression --------------------------------------------
DerivedStatistics level1 = CharacterRules.Derive(starting, 1);
Check.That(level1.MaximumHealth == 30 && level1.MaximumStamina == 35,
    $"starting health and stamina are wrong: {level1}");
Check.That(level1.Evasion == 60 && level1.MeleePower == 12 && level1.CarryCapacity == 45,
    $"starting evasion, melee power or carry capacity is wrong: {level1}");
Check.That(CharacterRules.Derive(starting, 3).MaximumHealth == level1.MaximumHealth + (2 * CharacterRules.HealthPerLevel),
    "each level must add its health");

Check.That(ProgressionRules.ExperienceForLevel(1) == 0 && ProgressionRules.ExperienceForLevel(2) == 100
    && ProgressionRules.ExperienceForLevel(3) == 300 && ProgressionRules.ExperienceForLevel(4) == 600,
    "level thresholds are wrong");
Check.That(ProgressionRules.LevelFor(0) == 1 && ProgressionRules.LevelFor(99) == 1, "level one must start at zero experience");
Check.That(ProgressionRules.LevelFor(100) == 2 && ProgressionRules.LevelFor(299) == 2, "the second level threshold is wrong");
Check.That(ProgressionRules.LevelFor(300) == 3, "the third level threshold is wrong");

ProgressionOutcome combatAward = ProgressionRules.Award(0, 1, new ExperienceAward(ExperienceSource.Combat, 100));
Check.That(combatAward.Advanced && combatAward.Level == 2 && combatAward.Experience == 100,
    "a combat award of exactly one threshold must advance the character");
ProgressionOutcome discounted = ProgressionRules.Award(0, 1, new ExperienceAward(ExperienceSource.Enchanting, 1000));
Check.That(!discounted.Advanced && discounted.Experience == 0 && discounted.Level == 1,
    "experience from a source this product does not award must be refused");
Check.That(!ProgressionRules.AwardsExperience(ExperienceSource.Enchanting),
    "enchanting must not be an awarding source");
ProgressionOutcome empty = ProgressionRules.Award(50, 1, new ExperienceAward(ExperienceSource.Discovery, 0));
Check.That(!empty.Advanced && empty.Experience == 50, "an empty award must change nothing");

// --- loot determinism ---------------------------------------------------------------
LootTable table = new(
    Id: "wolf",
    MinimumRolls: 1,
    MaximumRolls: 2,
    Entries:
    [
        new LootEntry("pelt", 1, 2, 2),
        new LootEntry("fang", 1, 1, 5),
        new LootEntry("relic", 1, 1, 50),
    ]);

// The product's one keyed draw: the same seed and scope always give the same number.
static LootRules.Draw SeededDraw(ulong seed) => KeyedDraws.For(seed);
// Pinned values rather than a call compared with itself: a change to the keyed draw or the loot
// roll moves these, and a draw that were not a pure function of seed and scope could not hold them.
Check.Equal(86L, KeyedDraws.Draw(7, "a", 1, 100), "the keyed draw for seed 7, scope \"a\" is pinned");
Check.That(Enumerable.Range(0, 200).Select(i => KeyedDraws.Draw(7, $"roll:{i}", 1, 6)).Distinct().Count() == 6,
    "a keyed draw must reach every value in its range");
Check.That(Enumerable.Range(0, 200).All(i => KeyedDraws.Draw(7, $"roll:{i}", 1, 6) is >= 1 and <= 6), "a keyed draw must stay in its range");

LootDrop[] first = LootRules.Roll(table, "encounter:6", SeededDraw(1234));
Check.That(first.SequenceEqual([new LootDrop("pelt", 1), new LootDrop("pelt", 2), new LootDrop("fang", 1)]),
    $"the loot roll for encounter:6 is pinned, rolled {string.Join(";", first.Select(drop => $"{drop.ItemId}x{drop.Quantity}"))}");

// The scope is part of the key: across many encounters, the rolls must not all come out alike.
int distinctRolls = Enumerable.Range(0, 32)
    .Select(i => string.Join(";", LootRules.Roll(table, $"encounter:{i}", SeededDraw(1234)).Select(drop => $"{drop.ItemId}x{drop.Quantity}")))
    .Distinct()
    .Count();
Check.That(distinctRolls > 1, "different encounter scopes must not all roll the same drops");
foreach (LootDrop drop in first)
{
    LootEntry entry = table.Entries.Single(candidate => candidate.ItemId == drop.ItemId);
    Check.That(drop.Quantity >= entry.Minimum && drop.Quantity <= entry.Maximum,
        $"{drop.ItemId} dropped {drop.Quantity}, outside {entry.Minimum}..{entry.Maximum}");
}

// Rarity arithmetic, without depending on luck: a one-in-one entry always drops and
// an entry rarer than the scale can never drop.
LootTable edges = new("edges", 1, 1, [new LootEntry("always", 1, 1, 1), new LootEntry("never", 1, 1, LootRules.RarityScale * 2)]);
LootDrop[] edgeDrops = LootRules.Roll(edges, "edges", SeededDraw(7));
Check.That(edgeDrops.Any(drop => drop.ItemId == "always"), "a one-in-one entry must always drop");
Check.That(!edgeDrops.Any(drop => drop.ItemId == "never"), "an entry rarer than the rarity scale must never drop");

// --- creature behaviour: the state machine over sensed facts ------------------------
BehaviorTuning hostile = BehaviorTuning.Hostile;
BehaviorTuning neutral = BehaviorTuning.Neutral;
CreatureBehaviorState spawned = CreatureBehaviorState.Spawned;

CreatureBehaviorState unaware = CreatureBehaviorRules.Step(
    hostile, spawned, new PerceptionFacts(PlayerVisible: false, DistanceToPlayer: 1.0, OwnHealth: 10), tick: 0);
Check.That(unaware.State == CreatureState.Idle, "a creature that cannot see the player must stay idle");

CreatureBehaviorState distant = CreatureBehaviorRules.Step(
    hostile, spawned, new PerceptionFacts(true, DistanceToPlayer: hostile.SightRange + 1, OwnHealth: 10), tick: 0);
Check.That(distant.State == CreatureState.Idle, "a creature must not notice the player beyond its sight range");

CreatureBehaviorState alerted = CreatureBehaviorRules.Step(
    hostile, spawned, new PerceptionFacts(true, DistanceToPlayer: hostile.SightRange - 1, OwnHealth: 10), tick: 0);
Check.That(alerted.State == CreatureState.Alert, "first sight within range must raise the alarm, not start a chase");

CreatureBehaviorState pursuing = CreatureBehaviorRules.Step(
    hostile, alerted, new PerceptionFacts(true, DistanceToPlayer: 10.0, OwnHealth: 10), tick: 1);
Check.That(pursuing.State == CreatureState.Pursuing, "an alerted creature must close on the player");

CreatureBehaviorState striking = CreatureBehaviorRules.Step(
    hostile, pursuing, new PerceptionFacts(true, DistanceToPlayer: hostile.AttackRange, OwnHealth: 10), tick: 2);
Check.That(striking.State == CreatureState.Attacking, "a creature in reach must attack");
Check.That(striking.CanAttack(tick: 2, hostile), "a creature that has not struck yet must be able to strike");
CreatureBehaviorState afterStrike = striking.AfterAttack(tick: 2);
Check.That(!afterStrike.CanAttack(tick: 2 + hostile.AttackCooldownTicks - 1, hostile),
    "the attack cooldown must hold the creature back");
Check.That(afterStrike.CanAttack(tick: 2 + hostile.AttackCooldownTicks, hostile),
    "the attack cooldown must expire on its tick");

CreatureBehaviorState backedOff = CreatureBehaviorRules.Step(
    hostile, striking, new PerceptionFacts(true, DistanceToPlayer: 10.0, OwnHealth: 10), tick: 3);
Check.That(backedOff.State == CreatureState.Pursuing, "a player who backs off must be chased again");

CreatureBehaviorState lost = CreatureBehaviorRules.Step(
    hostile, pursuing, new PerceptionFacts(false, DistanceToPlayer: 1.0, OwnHealth: 10), tick: 4);
Check.That(lost.State == CreatureState.Idle, "losing sight must return the creature to idle");

CreatureBehaviorState wounded = CreatureBehaviorRules.Step(
    hostile, striking, new PerceptionFacts(true, DistanceToPlayer: 1.0, OwnHealth: CreatureBehaviorRules.DeathHealth), tick: 5);
Check.That(wounded.State == CreatureState.Dead, "a creature at zero health must die");
CreatureBehaviorState remainsDead = CreatureBehaviorRules.Step(
    hostile, wounded, new PerceptionFacts(true, DistanceToPlayer: 0.5, OwnHealth: 5), tick: 6);
Check.That(remainsDead.State == CreatureState.Dead, "death must be terminal, even if health is restored");

CreatureBehaviorState calm = CreatureBehaviorRules.Step(
    neutral, spawned, new PerceptionFacts(true, DistanceToPlayer: 0.5, OwnHealth: 10), tick: 0);
Check.That(calm.State == CreatureState.Alert, "a neutral creature must notice the player");
Check.That(!calm.CanAttack(tick: 0, neutral), "a neutral creature must never attack, even in reach");
CreatureBehaviorState stillCalm = CreatureBehaviorRules.Step(
    neutral, calm, new PerceptionFacts(true, DistanceToPlayer: 0.5, OwnHealth: 10), tick: 10);
Check.That(stillCalm.State == CreatureState.Alert, "a neutral creature must not start pursuing");


// --- resting and searching (#10876): a kind's own wake distance and search, as data --------
BehaviorTuning ambusher = BehaviorTuning.Hostile with { WakeRange = 8, SearchTicks = 120 };
CreatureBehaviorState lying = CreatureBehaviorState.SpawnedFor(ambusher);
Check.That(lying.State == CreatureState.Resting, "a kind that rests starts at rest where it lives");
Check.That(CreatureBehaviorState.SpawnedFor(hostile).State == CreatureState.Idle, "a kind that does not rest starts idle, as before");
CreatureBehaviorState unwoken = CreatureBehaviorRules.Step(ambusher, lying, new PerceptionFacts(true, DistanceToPlayer: 20, OwnHealth: 10), tick: 0);
Check.That(unwoken.State == CreatureState.Resting, "a resting creature holds still for a player it sees beyond its wake distance");
CreatureBehaviorState stillLying = CreatureBehaviorRules.Step(ambusher, lying, new PerceptionFacts(false, DistanceToPlayer: 2, OwnHealth: 10), tick: 0);
Check.That(stillLying.State == CreatureState.Resting, "and for one it cannot see, however near");
CreatureBehaviorState woken = CreatureBehaviorRules.Step(ambusher, lying, new PerceptionFacts(true, DistanceToPlayer: 7, OwnHealth: 10), tick: 1);
Check.That(woken.State == CreatureState.Alert, "a player seen within its wake distance wakes it to the alarm");
CreatureBehaviorState chasing = CreatureBehaviorRules.Step(ambusher, woken, new PerceptionFacts(true, DistanceToPlayer: 7, OwnHealth: 10), tick: 2);
Check.That(chasing.State == CreatureState.Pursuing, "woken, it hunts as any hostile does");
CreatureBehaviorState searching = CreatureBehaviorRules.Step(ambusher, chasing, new PerceptionFacts(false, DistanceToPlayer: 7, OwnHealth: 10), tick: 10);
Check.That(searching.State == CreatureState.Searching && searching.SearchUntilTick == 130, "a hunter that searches looks for a player it lost, for its search's ticks");
CreatureBehaviorState stillSearching = CreatureBehaviorRules.Step(ambusher, searching, new PerceptionFacts(false, DistanceToPlayer: 7, OwnHealth: 10), tick: 129);
Check.That(stillSearching.State == CreatureState.Searching, "it keeps searching until its search is over");
CreatureBehaviorState refound = CreatureBehaviorRules.Step(ambusher, searching, new PerceptionFacts(true, DistanceToPlayer: 12, OwnHealth: 10), tick: 50);
Check.That(refound.State == CreatureState.Pursuing, "a search that finds the player takes up the hunt again, beyond its wake distance");
CreatureBehaviorState givenUp = CreatureBehaviorRules.Step(ambusher, searching, new PerceptionFacts(false, DistanceToPlayer: 7, OwnHealth: 10), tick: 130);
Check.That(givenUp.State == CreatureState.Resting, "a search that ends goes back to rest");
CreatureBehaviorState overworldLost = CreatureBehaviorRules.Step(hostile, pursuing, new PerceptionFacts(false, DistanceToPlayer: 7, OwnHealth: 10), tick: 10);
Check.That(overworldLost.State == CreatureState.Idle, "a kind without a search still gives up at once, as before");
Check.That(CreatureBehaviorRules.Step(ambusher, lying, new PerceptionFacts(true, DistanceToPlayer: 1, OwnHealth: CreatureBehaviorRules.DeathHealth), tick: 3).State == CreatureState.Dead,
    "a resting creature dies like any other");

// --- one encounter end to end, in policy: fight, die, loot, respawn, advance --------
// The fight uses the same creature kind and character sheet the live module loads, so a changed
// stat changes this check too.
CreatureKind hostileKind = CreatureKinds.Hostile;
CharacterSheet sheet = CharacterSheet.Starting;
CombatantState wolf2 = CombatantState.Fresh(hostileKind.MaximumHealth, hostileKind.Defence);
AttackProfile swing = sheet.Unarmed;
const long respawnDelay = 900;

int strikes = 0;
while (!wolf2.IsDown && strikes < 40)
{
    (wolf2, _) = EncounterResolutionRules.Strike(roll: 50, swing, wolf2, tick: strikes);
    strikes++;
}

Check.That(wolf2.IsDown, $"the encounter never resolved: {strikes} strikes left {wolf2.Health} health");
Check.That(strikes > 1, "an ordinary blow must not end a fight in one strike");
Check.That(EncounterResolutionRules.Strike(roll: 100, swing, CombatantState.Fresh(hostileKind.MaximumHealth, hostileKind.Defence), tick: 0).Target.IsDown,
    "a critical blow against a weak creature may end it outright");
Check.That(wolf2.Health == 0, "a downed creature must be at zero health");

(CombatantState _, AttackOutcome afterDown) = EncounterResolutionRules.Strike(roll: 100, swing, wolf2, tick: 50);
Check.That(!afterDown.Hit && afterDown.Result == AttackResult.TargetDown,
    "a downed creature must not be struck again, so it cannot be farmed");

long downTick = wolf2.DownAtTick;
Check.That(downTick >= 0 && downTick < respawnDelay, "a downed creature must record when it fell");
Check.That(EncounterResolutionRules.Respawn(downTick + respawnDelay - 1, wolf2, respawnDelay).IsDown,
    "a creature must stay down until its delay elapses");
CombatantState back = EncounterResolutionRules.Respawn(downTick + respawnDelay, wolf2, respawnDelay);
Check.That(!back.IsDown && back.Health == back.MaximumHealth, "a respawned creature must return at full health");

EncounterReward reward = EncounterResolutionRules.Reward(
    hostileKind.ExperienceAward,
    hostileKind.Loot,
    scope: "creature:1",
    SeededDraw(99));
Check.That(reward.Experience.Source == ExperienceSource.Combat && reward.Experience.Amount == hostileKind.ExperienceAward,
    "a defeat must be worth a combat award");
ProgressionOutcome advanced = ProgressionRules.Award(0, 1, reward.Experience);
Check.That(advanced.Advanced && advanced.Level == 2,
    "defeating one creature worth a threshold must advance the character");
foreach (LootDrop drop in reward.Drops)
{
    Check.That(hostileKind.Loot.Entries.Any(entry => entry.ItemId == drop.ItemId), $"loot {drop.ItemId} is not on the creature's table");
}
Check.Throws<ArgumentOutOfRangeException>(() => EncounterResolutionRules.Reward(experience: 0, table, "wolf:2", SeededDraw(1)),
    "a defeat worth nothing must be refused");


// A creature's claw against the starting character, through the same rules the live module uses:
// it misses a low roll, lands a middling one, doubles on a critical, and the player's own evasion
// is what it is measured against.
DefenceProfile player = sheet.Defence;
Check.That(player.Evasion == sheet.Derived.Evasion && player.Armour == ArmourProfile.None,
    "the player's defence is their derived evasion and no armour");
Check.That(sheet.Derived.MaximumHealth == CharacterRules.Derive(CharacterAttributes.Starting, 1).MaximumHealth,
    "the live player's health comes from the character rules");
AttackOutcome clawMiss = CombatRules.Resolve(1, hostileKind.Attack, player);
Check.That(!clawMiss.Hit, $"a roll of 1 must miss a starting character, total {clawMiss.Total} vs {clawMiss.Defence}");
int firstLandingRoll = Enumerable.Range(CombatRules.MinimumRoll, CombatRules.MaximumRoll).First(roll => CombatRules.Resolve(roll, hostileKind.Attack, player).Hit);
Check.That(firstLandingRoll == player.Evasion - hostileKind.Attack.Accuracy,
    $"a claw must first land at roll {player.Evasion - hostileKind.Attack.Accuracy}, landed at {firstLandingRoll}");
AttackOutcome clawHit = CombatRules.Resolve(60, hostileKind.Attack, player);
Check.That(clawHit.Hit && clawHit.Damage == hostileKind.Attack.Power + (60 / CombatRules.RollDamageDivisor),
    $"an unarmoured player takes the claw's full raw damage, took {clawHit.Damage}");
AttackOutcome clawCritical = CombatRules.Resolve(CombatRules.CriticalRoll, hostileKind.Attack, player);
Check.That(clawCritical.Critical && clawCritical.Damage == 2 * (hostileKind.Attack.Power + (CombatRules.CriticalRoll / CombatRules.RollDamageDivisor)),
    "a critical claw doubles its raw damage");
PlayerDefeatState clawed = PlayerDefeatRules.Strike(PlayerDefeatState.Full(sheet.Derived.MaximumHealth), clawHit.Damage, tick: 1);
Check.That(clawed.Health == sheet.Derived.MaximumHealth - clawHit.Damage, "a landed claw comes off the player's health");
Check.That(hostileKind.ReachMetres == hostileKind.Tuning.AttackRange && hostileKind.HaltDistanceMetres < hostileKind.ReachMetres,
    "a creature strikes at the range its behaviour attacks at, and halts inside it");

// Death is the other half of "win or die": lethal damage, a delay, then respawn.
PlayerDefeatState alivePlayer = PlayerDefeatState.Full(40);
Check.That(PlayerDefeatRules.Outcome(alivePlayer, 0) == PlayerDefeatOutcome.Alive, "a healthy player is alive");
PlayerDefeatState hurtPlayer = PlayerDefeatRules.Strike(alivePlayer, 15, tick: 10);
Check.That(hurtPlayer.Health == 25 && hurtPlayer.Defeats == 0, "damage that does not kill must not count a defeat");
PlayerDefeatState deadPlayer = PlayerDefeatRules.Strike(hurtPlayer, 999, tick: 100);
Check.That(deadPlayer.Health == 0 && deadPlayer.Defeats == 1, "lethal damage must zero health and count one defeat");
Check.That(PlayerDefeatRules.Outcome(deadPlayer, 100) == PlayerDefeatOutcome.Defeated, "a fresh defeat is not respawnable");
Check.That(!PlayerDefeatRules.CanRespawn(deadPlayer, 299), "respawn must wait out its delay");
Check.That(PlayerDefeatRules.CanRespawn(deadPlayer, 300), "respawn must be available once the delay has passed");
Check.That(PlayerDefeatRules.Outcome(deadPlayer, 300) == PlayerDefeatOutcome.RespawnReady, "a matured defeat reports respawn ready");
PlayerDefeatState risenPlayer = PlayerDefeatRules.Respawn(deadPlayer);
Check.That(risenPlayer.Health == 20, "respawn must restore half of maximum health");
Check.That(risenPlayer.Defeats == 1, "respawning must not erase the defeat count");
Check.That(PlayerDefeatRules.Outcome(risenPlayer, 300) == PlayerDefeatOutcome.Alive, "a respawned player is alive again");

Check.That(PlayerDefeatRules.Strike(deadPlayer, 4, tick: 150) == deadPlayer,
    "a defeated player must absorb further damage without counting another defeat");
Check.That(PlayerDefeatRules.Strike(deadPlayer, 4, tick: 150).RespawnTick == deadPlayer.RespawnTick,
    "further damage must not move a defeated player's respawn schedule");
PlayerDefeatState stillRisen = PlayerDefeatRules.Respawn(PlayerDefeatRules.Strike(deadPlayer, 4, tick: 299));
Check.That(stillRisen.Health == 20 && stillRisen.Defeats == 1,
    "a defeated player must still respawn on schedule at half health with one defeat counted");

Check.That(PlayerDefeatRules.IsInvulnerable(PlayerDefeatRules.GraceUntil(100), 150),
    "a respawned player must be safe inside the grace window");
Check.That(!PlayerDefeatRules.IsInvulnerable(PlayerDefeatRules.GraceUntil(100), 200),
    "grace must expire on schedule");
Check.That(PlayerDefeatRules.GraceUntil(100) == 200, "grace must last the configured number of ticks");

// --- a creature's step ---------------------------------------------------------------
// Engine step time: two steps admitted in one update move a creature twice as far as one, and a
// cooldown counts steps, not updates.
const double FixedDelta = 1.0 / 60.0;
Vector3 playerAt = new(40, 0, 0);
Creature oneStep = new(1, CreatureKinds.Hostile, Vector2.Zero) { Behavior = CreatureBehaviorState.Spawned with { State = CreatureState.Pursuing } };
Creature twoSteps = new(2, CreatureKinds.Hostile, Vector2.Zero) { Behavior = CreatureBehaviorState.Spawned with { State = CreatureState.Pursuing } };
CreatureSimulation.Step(oneStep, new CreatureSense(true), playerAt, playerCanBeHit: true, new ProductStep(1, 1, FixedDelta), sightScale: 1, waypoint: new Vector2(playerAt.X, playerAt.Z));
CreatureSimulation.Step(twoSteps, new CreatureSense(true), playerAt, playerCanBeHit: true, new ProductStep(2, 2, FixedDelta), sightScale: 1, waypoint: new Vector2(playerAt.X, playerAt.Z));
double expectedOne = CreatureKinds.Hostile.PursueSpeedMetresPerSecond * FixedDelta;
Check.That(Math.Abs(oneStep.Position.X - expectedOne) < 1e-5 && Math.Abs(twoSteps.Position.X - (2 * expectedOne)) < 1e-5,
    $"one step must move {expectedOne:F4} m and two steps twice that, moved {oneStep.Position.X:F4} and {twoSteps.Position.X:F4}");

// A pursuer with a route walks to its waypoint, not at the player, and stops at the waypoint
// rather than passing it.
Creature router = new(7, CreatureKinds.Hostile, Vector2.Zero) { Behavior = CreatureBehaviorState.Spawned with { State = CreatureState.Pursuing } };
CreatureSimulation.Step(router, new CreatureSense(true), playerAt, playerCanBeHit: true, new ProductStep(1, 1, FixedDelta), sightScale: 1, waypoint: new Vector2(0, 5));
Check.That(Math.Abs(router.Position.X) < 1e-5 && Math.Abs(router.Position.Y - expectedOne) < 1e-5,
    $"a routed pursuer must walk toward its waypoint, moved to {router.Position}");
Creature nearWaypoint = new(8, CreatureKinds.Hostile, Vector2.Zero) { Behavior = CreatureBehaviorState.Spawned with { State = CreatureState.Pursuing } };
CreatureSimulation.Step(nearWaypoint, new CreatureSense(true), playerAt, playerCanBeHit: true, new ProductStep(60, 60, FixedDelta), sightScale: 1, waypoint: new Vector2(0, 0.25f));
Check.That(Vector2.Distance(nearWaypoint.Position, new Vector2(0, 0.25f)) < 1e-5,
    $"a pursuer must stop at its waypoint rather than overshoot it, reached {nearWaypoint.Position}");

// A test aid's forced state (#10926) holds a creature whatever the rules decide, and once released the rules take it back.
Creature held = new(9, CreatureKinds.Hostile, Vector2.Zero) { Behavior = CreatureBehaviorState.Spawned with { State = CreatureState.Pursuing } };
CreatureSimulation.Step(held, new CreatureSense(true), playerAt, playerCanBeHit: true, new ProductStep(1, 1, FixedDelta), sightScale: 1, waypoint: new Vector2(playerAt.X, playerAt.Z), forced: CreatureState.Idle);
Check.That(held.Behavior.State == CreatureState.Idle && held.Position == Vector2.Zero, "a creature held idle stays idle and does not move, though it sees the player");
CreatureSimulation.Step(held, new CreatureSense(true), playerAt, playerCanBeHit: true, new ProductStep(2, 1, FixedDelta), sightScale: 1, waypoint: new Vector2(playerAt.X, playerAt.Z));
Check.That(held.Behavior.State is CreatureState.Alert or CreatureState.Pursuing, $"released, the rules take it back: seeing the player it is {held.Behavior.State}, not held idle");

// The rules hold in any space (#10876): a creature and player deep in a cave under the world decide and move just as
// the same pair on the surface, and a searcher walks to where it last saw the player at half its hunting pace.
static (CreatureState State, Vector2 Position, bool Struck) AtHeight(float height)
{
    Creature c = new(20, CreatureKinds.Hostile, new Vector2(3, 0)) { Feet = height, Behavior = CreatureBehaviorState.Spawned with { State = CreatureState.Pursuing } };
    CreatureStrike? struck = null;
    for (long tick = 1; tick <= 120; tick++)
    {
        struck ??= CreatureSimulation.Step(c, new CreatureSense(true), new Vector3(0, height + 1.6f, 0), playerCanBeHit: true, new ProductStep(tick, 1, 1.0 / 60.0), sightScale: 1, waypoint: Vector2.Zero);
    }

    return (c.Behavior.State, c.Position, struck is not null);
}
Check.Equal(AtHeight(64f), AtHeight(-48f), "a creature hunts and strikes the same deep in a cave as on the surface");
Check.That(AtHeight(-48f).Struck, "and it does strike there");
Creature searcher = new(21, CreatureKinds.Hostile, Vector2.Zero) { Behavior = new CreatureBehaviorState(CreatureState.Searching, -1, SearchUntilTick: 600) };
CreatureSimulation.Step(searcher, new CreatureSense(false), playerAt, playerCanBeHit: true, new ProductStep(1, 1, FixedDelta), sightScale: 1, waypoint: new Vector2(0, 5));
Check.That(Math.Abs(searcher.Position.Y - (expectedOne * CreatureSimulation.SearchPaceShare)) < 1e-5,
    $"a searcher walks toward where it last saw the player at half pace, moved to {searcher.Position}");

// --- whom the player's blow finds (#12607) ---------------------------------------------------------
// The player stands at the origin on a floor at 40 m, their eye 1.6 m up, and looks along -Z.
StrikeReach ahead = new(new Vector3(0, 41.6f, 0), -Vector3.UnitZ, new Vector3(0, 40, 0));
WeaponDefinition blade = WeaponCatalog.Blade, musket = WeaponCatalog.Find(WeaponCatalog.FlintlockMusketId)!;
static StrikeTarget Standing(string who, float x, float z, float feet = 40, float height = 1.6f) =>
    new(who, new Vector3(x, feet + (height * 0.52f), z), feet, _ => new StrikeTaken(true, false, who)) { Radius = 0.45f };
string Found(WeaponDefinition weapon, StrikeTarget[] about, Func<Vector3, Vector3, bool>? wall = null, bool aimed = true) =>
    string.Join(' ', StrikeRules.Choose(about, ahead, weapon, wall, aimed).Select(target => target.What));

StrikeTarget near = Standing("near", 0.3f, -1.5f), far = Standing("far", -0.3f, -2.6f), beside = Standing("beside", 2, 0), behind = Standing("behind", 0, 1.7f), beyond = Standing("beyond", 0, -6);
Check.Equal("near far", Found(blade, [far, beyond, beside, near, behind]), "a blade finds those before the player within its reach, the nearest first");
Check.Equal("near behind beside far", Found(blade, [far, beyond, beside, near, behind], aimed: false), "a blow at whoever is nearest asks not which way the player looks");
Check.Equal("near", Found(blade, [far, near], (_, to) => to.Z < -2), "nobody is struck through a wall");
// The floors of a cave or ruin lie closer than a weapon is long (R10876-2, R10877-2).
Check.Equal("far", Found(blade, [Standing("below", 0, -1, feet: 37.5f), far]), "one on the floor below is not struck, and takes no blow from one on the player's own");
Check.Equal("ledge", Found(blade, [Standing("ledge", 0, -2, feet: 42)]), "one on a ledge a step above is reached");
Check.Equal("", Found(blade, [Standing("sloth", 0, -0.5f, feet: 40 + 5 - 1.43f)], aimed: false), "nor is one that hangs overhead, until it comes down");
Check.Equal("beyond", Found(musket, [Standing("below", 0, -6, feet: 36), beyond, near]), "a shot goes where it is aimed");
ahead = ahead with { Aim = Vector3.Normalize(new Vector3(0, 1, -1)) };
Check.Equal("roosting", Found(musket, [Standing("roosting", 0, -8, feet: 48.8f), Standing("under", 0, -8)]), "and finds one high overhead, not the one below it");
ahead = ahead with { Aim = -Vector3.UnitZ };
// Whoever holds the player, or stands all round them, is struck before anyone, wherever they look.
Check.Equal("holder near far", Found(blade, [near, far, Standing("holder", 0, 1) with { Holds = true }], (_, _) => false), "whoever holds the player is struck first");
// A long body is reached at whichever part is near: an animal facing east, 9 m from nose to tail, its middle 5 m off.
StrikeBox mammoth = new(new Vector3(4.6f, 40, -1.5f), MathF.PI / 2, new Vector3(1.6f, 3, 9));
Vector3 flank = mammoth.Met(ahead.Eye, ahead.Aim);
Check.That(Math.Abs(flank.Z + 0.7f) < 1e-4 && Math.Abs(flank.X - 0.1f) < 1e-4 && Math.Abs(flank.Y - 41.6f) < 1e-4, $"the aim passing it by, a long animal is met at its nearest, was {flank}");
flank = (mammoth with { Feet = new Vector3(3, 40, -1.5f) }).Met(ahead.Eye, ahead.Aim);
Check.That(Vector3.Distance(flank, new Vector3(0, 41.6f, -0.7f)) < 1e-4, $"and else where the aim meets its flank, was {flank}");
Check.That(mammoth.Crossed(ahead.Eye, Vector3.UnitZ, 100) is null && mammoth.Crossed(ahead.Eye, Vector3.UnitX, 100) is null, "a line that passes it by doesn't meet it");
// A seal across a doorway takes the blow meant for whoever is behind it, once.
StrikeBox leaf = new(new Vector3(0, 40, -1), 0, new Vector3(3, 3, 0.3f));
StrikeTarget seal = new("seal", leaf.Met(ahead.Eye, ahead.Aim), 40, _ => new StrikeTaken(true, false, "seal")) { CanMiss = false, Bars = leaf };
Check.Equal("seal", Found(blade, [near, far, seal]), "a seal stops the blow at those behind it, and takes one for them all");
Check.Equal("close seal", Found(blade, [far, seal, Standing("close", 0.2f, -0.6f)]), "one before it is struck first");
Check.Equal("seal", Found(musket, [beyond, seal]), "a shot is one blow to it too");
Check.Equal("beyond", Found(musket, [beyond, seal with { Bars = leaf with { Feet = new Vector3(4, 40, -1) } , Point = new Vector3(4, 41.6f, -1) }]), "one off the line stops nothing");

// The same rules in any space (#10876, Do 1): the walking session's open ground and a separate space's cave, each its own
// ground provider with its own coordinates, wake, ground and hunt a creature alike; a space that is not live sleeps its own.
FakeGround open = new(floor: 64f, underRock: false);
FakeGround cave = new(floor: -2040f, underRock: true);
foreach (FakeGround space in new[] { open, cave })
{
    Check.That(CreatureSpaceRules.Awake(space, new Vector3(3, space.Floor, 0)), $"a creature on loaded floor in a live space is awake ({space})");
    space.Live = false;
    Check.That(!CreatureSpaceRules.Awake(space, new Vector3(3, space.Floor, 0)), $"and asleep while its space is not live ({space})");
    space.Live = true;
    space.Resident = false;
    Check.That(!CreatureSpaceRules.Awake(space, new Vector3(3, space.Floor, 0)), $"and dormant on unloaded floor ({space})");
    space.Resident = true;
    space.Floor -= 1f;
    Check.Equal((float?)space.Floor, CreatureSpaceRules.Followed(space, new Vector3(3, space.Floor + 1f, 0), 1.05), $"a creature drops to a floor that falls away under it ({space})");
    space.Floor += 1f;
}

open.Floor += 0.5f;
Check.Equal((float?)64.5f, CreatureSpaceRules.Followed(open, new Vector3(3, 64f, 0), 1.05), "on open ground it steps up onto a floor raised under it, as before (#9734)");
cave.Floor += 0.5f;
Check.That(CreatureSpaceRules.Followed(cave, new Vector3(3, -2040f, 0), 1.05) is null, "under rock a surface above its feet is a ceiling: it does not rise onto it");
open.Floor -= 0.5f;
cave.Floor -= 0.5f;

static (CreatureState State, Vector2 Position, bool Struck, int Steps) HuntIn(FakeGround space)
{
    Creature c = new(40, CreatureKinds.Hostile, new Vector2(3, 0), space) { Feet = space.Floor, Behavior = CreatureBehaviorState.Spawned with { State = CreatureState.Pursuing } };
    CreatureStrike? struck = null;
    int steps = 0;
    for (long tick = 1; tick <= 120; tick++)
    {
        // As the module does: only an awake creature, in a live space on loaded floor, senses and steps.
        if (!CreatureSpaceRules.Awake(c.Space, new Vector3(c.Position.X, c.Feet!.Value, c.Position.Y))) continue;
        steps++;
        struck ??= CreatureSimulation.Step(c, new CreatureSense(true), new Vector3(0, space.Floor + 1.6f, 0), playerCanBeHit: true, new ProductStep(tick, 1, 1.0 / 60.0), sightScale: 1, waypoint: Vector2.Zero);
    }

    return (c.Behavior.State, c.Position, struck is not null, steps);
}
Check.Equal(HuntIn(open), HuntIn(cave), "a creature hunts, closes and strikes the same in a separate space as on the walking session's ground");
Check.That(HuntIn(cave).Struck && HuntIn(cave).Steps == 120, "and does strike there, every step simulated");
cave.Live = false;
Check.That(HuntIn(cave).Steps == 0, "a space that is not live simulates none of its creatures");
cave.Live = true;

// Only a routed waypoint moves a pursuer: with no route - outside the published grid, a refused
// start, or no way through - it waits where it is instead of walking at the player.
Creature unrouted = new(9, CreatureKinds.Hostile, new Vector2(3, 4)) { Behavior = CreatureBehaviorState.Spawned with { State = CreatureState.Pursuing } };
CreatureSimulation.Step(unrouted, new CreatureSense(true), playerAt, playerCanBeHit: true, new ProductStep(60, 60, FixedDelta), 1,
    CreatureSimulation.WaypointOrWait(unrouted.Position, routed: null));
Check.That(unrouted.Position == new Vector2(3, 4), $"a pursuer without a route must wait, moved to {unrouted.Position}");
Check.Equal(new Vector2(7, 8), CreatureSimulation.WaypointOrWait(new Vector2(3, 4), new Vector2(7, 8)), "a routed waypoint is followed");

// A body is stepped every update (#9737), asked for no metres when the creature is not walking, so a
// creature that has halted, lost the player or has no route still falls when its floor goes.
(double Travel, Vector2 Position) Stepped(CreatureState state, Vector2 from, Vector3 player, Vector2 waypoint)
{
    double asked = -1;
    Creature body = new(10, CreatureKinds.Hostile, from) { Behavior = CreatureBehaviorState.Spawned with { State = state } };
    CreatureSimulation.Step(body, new CreatureSense(state != CreatureState.Idle), player, playerCanBeHit: false, new ProductStep(1, 1, FixedDelta), sightScale: 1, waypoint,
        (_, _, travel, _) => { asked = travel; return from + new Vector2(0, 0.5f); });
    return (asked, body.Position);
}

double halt = CreatureKinds.Hostile.HaltDistanceMetres;
Vector2 bodyAt = new(3, 4);
var bodyWalking = Stepped(CreatureState.Pursuing, bodyAt, new Vector3(bodyAt.X + 10, 0, bodyAt.Y), new Vector2(bodyAt.X + 1, bodyAt.Y));
Check.That(Math.Abs(bodyWalking.Travel - expectedOne) < 1e-5, $"a pursuer's body is asked for a step's walk, was asked {bodyWalking.Travel:F4}");
var bodyHalted = Stepped(CreatureState.Pursuing, bodyAt, new Vector3(bodyAt.X + (float)halt - 0.5f, 0, bodyAt.Y), new Vector2(bodyAt.X + 1, bodyAt.Y));
Check.That(bodyHalted.Travel == 0 && bodyHalted.Position == bodyAt + new Vector2(0, 0.5f), $"a halted pursuer's body is stepped with no walk and stands where the step leaves it, was asked {bodyHalted.Travel} and stands at {bodyHalted.Position}");
var bodyWaiting = Stepped(CreatureState.Pursuing, bodyAt, new Vector3(bodyAt.X + 10, 0, bodyAt.Y), CreatureSimulation.WaypointOrWait(bodyAt, routed: null));
Check.That(bodyWaiting.Travel == 0, $"a body waiting for a route is stepped with no walk, was asked {bodyWaiting.Travel}");
var bodyIdle = Stepped(CreatureState.Idle, bodyAt, new Vector3(bodyAt.X + 1000, 0, bodyAt.Y), new Vector2(bodyAt.X + 1, bodyAt.Y));
Check.That(bodyIdle.Travel == 0, $"a body that has given up the chase is stepped with no walk, was asked {bodyIdle.Travel}");

bool steppedWithoutTime = false;
CreatureSimulation.Step(new Creature(11, CreatureKinds.Hostile, bodyAt) { Behavior = CreatureBehaviorState.Spawned with { State = CreatureState.Pursuing } },
    new CreatureSense(true), new Vector3(bodyAt.X + 10, 0, bodyAt.Y), playerCanBeHit: false, new ProductStep(1, 0, FixedDelta), sightScale: 1, new Vector2(bodyAt.X + 1, bodyAt.Y),
    (_, _, _, _) => { steppedWithoutTime = true; return bodyAt; });
Check.That(!steppedWithoutTime, "an update with no steps admitted has no time to step a body through: the Engine refuses a step of no seconds");

// A blocked pursuer is stuck on its way to the player as on its path (#9737), wherever the player
// steps meanwhile; one at its halt has stopped on purpose.
const float Progress = 0.01f;
Vector2 blockedAt = new(0, 0), playerNear = new(2.5f, 0), playerAside = new(2, 1.4f);
Check.That(CreatureSimulation.NotClosing(blockedAt, blockedAt, playerNear, 2.5, halt, Progress), "a pursuer that has not moved outside its halt is not closing");
Check.That(CreatureSimulation.NotClosing(blockedAt, blockedAt, playerAside, playerAside.Length(), halt, Progress), "nor is it closing when the player has stepped nearer it meanwhile");
Check.That(!CreatureSimulation.NotClosing(new Vector2(-0.05f, 0), blockedAt, playerNear, 2.5, halt, Progress), "one that came nearer is closing, on its path or the player");
Check.That(!CreatureSimulation.NotClosing(new Vector2(0, -0.05f), blockedAt, new Vector2(0, 2.6f), 2.6, halt, Progress), "and stays so though the player backs away as fast as it walks");
Check.That(!CreatureSimulation.NotClosing(blockedAt, blockedAt, playerNear, halt, halt, Progress), "one standing at its halt is not stuck");
Check.That(!CreatureSimulation.NotClosing(null, blockedAt, playerNear, 2.5, halt, Progress), "one with a fresh path or just set walking has had no step to close in");

Creature striker = new(3, CreatureKinds.Hostile, new Vector2(38, 0));
Vector3 closePlayer = new(40, 0, 0);
Check.That(CreatureSimulation.Step(striker, new CreatureSense(true), closePlayer, true, new ProductStep(100, 1, FixedDelta), sightScale: 1, waypoint: new Vector2(closePlayer.X, closePlayer.Z)) is CreatureStrike,
    "a hostile creature within reach must strike");
long cooldown = CreatureKinds.Hostile.Tuning.AttackCooldownTicks;
Check.That(CreatureSimulation.Step(striker, new CreatureSense(true), closePlayer, true, new ProductStep(100 + cooldown - 1, 2, FixedDelta), sightScale: 1, waypoint: new Vector2(closePlayer.X, closePlayer.Z)) is null,
    "the cooldown must hold one step short, whatever the steps per update");
Check.That(CreatureSimulation.Step(striker, new CreatureSense(true), closePlayer, true, new ProductStep(100 + cooldown + 1, 2, FixedDelta), sightScale: 1, waypoint: new Vector2(closePlayer.X, closePlayer.Z)) is CreatureStrike,
    "the cooldown must release once its steps have passed, even when an update covers two");
Creature patientStriker = new(4, CreatureKinds.Hostile, new Vector2(38, 0));
Check.That(CreatureSimulation.Step(new Creature(98, CreatureKinds.Hostile, new Vector2(closePlayer.X + 1f, closePlayer.Z)) { Behavior = striker.Behavior },
    new CreatureSense(false), closePlayer, true, new ProductStep(100 + (2 * cooldown) + 2, 2, FixedDelta), sightScale: 1,
    waypoint: new Vector2(closePlayer.X, closePlayer.Z)) is null,
    "a creature within reach that cannot see the player (a wall between them) does not strike");
Check.That(CreatureSimulation.Step(patientStriker, new CreatureSense(true), closePlayer, playerCanBeHit: false, new ProductStep(10, 1, FixedDelta), sightScale: 1, waypoint: new Vector2(closePlayer.X, closePlayer.Z)) is null
    && patientStriker.Behavior.CanAttack(11, CreatureKinds.Hostile.Tuning),
    "a player who cannot be hit draws no blow and costs no cooldown");

// Sight range is decided once, on planar distance: two players at the same planar distance but
// at different heights draw the same decision, and the Engine's query radius never rejects a
// target the planar rule would see.
const double HeightSpan = 40;
foreach (double planar in new[] { CreatureKinds.Hostile.Tuning.SightRange - 0.5, CreatureKinds.Hostile.Tuning.SightRange + 0.5 })
{
    Creature low = new(5, CreatureKinds.Hostile, Vector2.Zero);
    Creature high = new(6, CreatureKinds.Hostile, Vector2.Zero);
    CreatureSimulation.Step(low, new CreatureSense(true), new Vector3((float)planar, 0, 0), true, new ProductStep(1, 1, FixedDelta), sightScale: 1, waypoint: new Vector2((float)planar, 0));
    CreatureSimulation.Step(high, new CreatureSense(true), new Vector3((float)planar, (float)HeightSpan, 0), true, new ProductStep(1, 1, FixedDelta), sightScale: 1, waypoint: new Vector2((float)planar, 0));
    Check.That(low.Behavior.State == high.Behavior.State,
        $"at {planar} m planar, height must not change the sight decision: {low.Behavior.State} vs {high.Behavior.State}");
}

double radius = CreatureSimulation.EngineSightRadius(CreatureKinds.Hostile.Tuning.SightRange, HeightSpan);
Check.That(Math.Sqrt(Math.Pow(CreatureKinds.Hostile.Tuning.SightRange, 2) + Math.Pow(HeightSpan, 2)) <= radius + 1e-9,
    "the Engine's query radius must reach a target at the edge of planar sight at the greatest height difference");

// The player's vitals own respawn and grace.
PlayerVitals vitals = new(40);
vitals.TakeHit(999, 100);
Check.That(vitals.IsDown && !vitals.TryRespawn(100 + PlayerDefeatRules.RespawnDelayTicks - 1), "a defeated player waits out the delay");
Check.That(vitals.TryRespawn(100 + PlayerDefeatRules.RespawnDelayTicks) && !vitals.IsDown, "the respawn must be granted on schedule");
long risen = 100 + PlayerDefeatRules.RespawnDelayTicks;
Check.That(vitals.TakeHit(5, risen + 1).Health == vitals.State.MaximumHealth / 2, "a risen player must be untouchable in grace");

return Check.Finish("RpgCore");

/// <summary>A space's ground for the rule checks (#10876): one flat floor at a height, loaded or not, live or not, open or under rock.</summary>
internal sealed class FakeGround(float floor, bool underRock) : ICreatureGround
{
    internal float Floor { get; set; } = floor;

    public bool Live { get; set; } = true;

    internal bool Resident { get; set; } = true;

    public bool IsResident(Vector3 world) => Resident;

    public float? FloorBelow(double x, double z, double feet, double climb) => Resident && Floor <= feet + climb ? Floor : null;

    public bool UnderRock(Vector3 feet) => underRock;

    public override string ToString() => underRock ? "a separate space's cave" : "the walking session's open ground";
}
