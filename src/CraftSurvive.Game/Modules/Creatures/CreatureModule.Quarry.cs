using System.Globalization;
using System.Numerics;
using CraftSurvive.Game.Modules.Combat;
using CraftSurvive.Game.Modules.Feedback;
using CraftSurvive.Game.Modules.Rpg;
using CraftSurvive.Game.Modules.Terrain;
using CraftSurvive.Game.Modules.Wildlife;
using Rusty.Engine;
using RustyWorlds.Actors;

namespace CraftSurvive.Game.Modules.Creatures;

/// <summary>
/// Whom a creature is after (#12610): the player, or one its side fights. Cave life and ruin life fight wherever they meet,
/// to the death, by the very rules they hunt the player by: a creature hunts, displays, bites and loses sight of a foe as it
/// does of the player. One at rest is left alone, and wakes when a foe that is up comes as near as it would wake to the player.
/// </summary>
internal sealed partial class CreatureModule
{
    /// <summary>A creature looks about for its foes this often, not all of them in the same update.</summary>
    private const long LookEverySteps = 15;

    /// <summary>One look tries for a clear line to this many foes at most, the likeliest first.</summary>
    private const int LinesALook = 3;

    /// <summary>A creature that couldn't get at a foe pays none of them any mind for this long: time for both to lie down again.</summary>
    private const long NoWaySteps = 900;

    /// <summary>So many looks in a row a creature stands by a foe that it can't bite, above or below it, before it lets it be.</summary>
    private const int VainLooks = 8;

    /// <summary>What a creature goes by this update: where its quarry is, whether it knows of it, has a clear line to it and could hurt it, and how far it sees now.</summary>
    private readonly record struct Quarry(Vector3 At, bool Sensed, bool Clear, bool CanBeHit, double SightScale);

    /// <summary>The foes one creature could go for, filled anew for each that looks.</summary>
    private readonly List<(Creature Foe, double Metres)> noticed = [];

    /// <summary>Those who act this update: one of them may die of another's bite meanwhile.</summary>
    private readonly List<Creature> acting = [];

    /// <summary>
    /// Before they move: whom each creature with a side is after now. Creatures fight only in the player's space, about as far
    /// from them as ways are worked out, and not in a room where nobody hunts.
    /// </summary>
    /// <param name="alerted">Who knows of the player.</param>
    private void SeekFoes(HashSet<int> alerted, CreatureSpace? here)
    {
        bool fighting = here is not null && !IsSpacePassive(here);
        foreach (Creature creature in about)
        {
            if (!creature.TakesSides || !creature.Awake) continue;
            bool calm = creature.Behavior.State is CreatureState.Resting or CreatureState.Idle;
            if (calm)
            {
                (creature.HurtBy, creature.Chose) = (null, QuarryChoice.Nobody);
                creature.Mind?.ResetQuarry();
            }

            // It bites to the end whom it began to bite.
            if (step >= creature.LooksAt && creature.Hunter.Blow is null)
            {
                creature.LooksAt = step + LookEverySteps;
                bool looks = fighting && creature.Space == here && creature.Mind?.Heart != Heart.Broken && InReachOfWays(creature) && ForcedState(creature) is null && !Frozen(creature) && creature.Errand is null or { Why: GuardErrand };
                (Creature? foe, bool clear) = looks ? Prefer(creature, alerted.Contains(creature.Id)) : default;
                if (!looks) creature.Mind?.ResetQuarry();
                TurnTo(creature, foe);
                // One that has only just noticed the player hasn't chosen them over a foe yet: its next look does.
                creature.Chose = foe is not null ? QuarryChoice.Foe : !calm && alerted.Contains(creature.Id) ? QuarryChoice.Player : QuarryChoice.Nobody;
                creature.FoeClear = clear;
                creature.VainLooks = foe is null || MetresTo(creature, foe) > creature.Kind.ReachMetres || Bites(creature, foe) ? 0 : creature.VainLooks + 1;
                if (creature.VainLooks >= VainLooks) LetBe(creature);
            }

            // Where it last saw it is where it will search.
            if (creature.Foe is Creature seen && creature.FoeClear) creature.LastSeen = Feet(seen);
        }
    }

    /// <summary>Whom a creature goes for: scored via <see cref="CreatureMind.QuarryChooser"/> (whoever hurt it last, else nearer with <see cref="ChooserValues.Clearly"/> hysteresis, #13246).</summary>
    private (Creature? Foe, bool Clear) Prefer(Creature creature, bool sensesPlayer)
    {
        (Creature? foe, bool clear) = Notice(creature);
        float elapsedQuarry = (float)Math.Max(0d, (step - creature.LastQuarryLookStep) / HunterRules.StepsPerSecond);
        creature.LastQuarryLookStep = step;

        if (creature.Mind is CreatureMind mind && mind.QuarryChooser is not null)
        {
            // Another foe than the one it is after, now gone or out of sight, is a new choice.
            if (creature.Chose == QuarryChoice.Foe && creature.Foe != foe) mind.ResetQuarry();
            bool knowsPlayer = sensesPlayer;
            float playerDist = knowsPlayer ? (float)CreatureSimulation.PlanarDistance(creature.Position, player.WorldPosition) : float.PositiveInfinity;
            bool knowsFoe = foe is not null;
            float foeDist = foe is not null ? (float)MetresTo(creature, foe) : float.PositiveInfinity;
            QuarryMoment moment = new(
                KnowsPlayer: knowsPlayer,
                PlayerDistance: playerDist,
                PlayerHurtIt: knowsPlayer && creature.HurtBy == actors.Player,
                KnowsFoe: knowsFoe,
                FoeDistance: foeDist,
                FoeHurtIt: foe is not null && foe.Who == creature.HurtBy);
            bool freshBecauseCalm = creature.Behavior.State is CreatureState.Resting or CreatureState.Idle;
            QuarryAct chosen = mind.StepQuarry(elapsedQuarry, in moment, forceFresh: freshBecauseCalm);
            return chosen == QuarryAct.Foe && foe is not null ? (foe, clear) : default;
        }

        if (foe is null) return default;
        double? playerMetres = sensesPlayer ? CreatureSimulation.PlanarDistance(creature.Position, player.WorldPosition) : null;
        QuarryChoice after = creature.Chose == QuarryChoice.Foe && creature.Foe != foe ? QuarryChoice.Nobody : creature.Chose;
        return QuarryRules.PrefersFoe(MetresTo(creature, foe), foe.Who == creature.HurtBy, playerMetres, creature.HurtBy == actors.Player, after) ? (foe, clear) : default;
    }

    /// <summary>
    /// The foe a creature would go for: one it sees that hurt it last, the one it is after, or the nearest it sees; else one
    /// that another of its pack sees, for a pack hunts as one. A bite needs its own clear line.
    /// </summary>
    private (Creature? Foe, bool Clear) Notice(Creature creature)
    {
        noticed.Clear();
        double sight = Math.Min(QuarryRules.NoticeMetres, creature.Kind.Tuning.SightRange * SightScale(creature));
        bool resting = creature.Behavior.State == CreatureState.Resting;
        foreach (Creature other in about)
        {
            if (!other.TakesSides || !other.Awake || other.Space != creature.Space || other.Behavior.State == CreatureState.Resting || !InReachOfWays(other)) continue;
            double metres = MetresTo(creature, other);
            if (metres > (resting ? Math.Min(sight, WakesWithin(creature, other)) : sight) || actors.Sides.Of(creature.Who, other.Who) != Attitude.Hostile) continue;
            noticed.Add((other, other.Who == creature.HurtBy ? double.NegativeInfinity : other == creature.Foe ? metres - QuarryRules.KeepMetres : metres));
        }

        noticed.Sort(static (one, other) => one.Metres.CompareTo(other.Metres));
        for (int i = 0; i < noticed.Count && i < LinesALook; i++)
        {
            if (HasClearLine(creature, noticed[i].Foe)) return (noticed[i].Foe, true);
        }

        return (creature.Hunter.Kind.Hunt!.Pack is WildlifePack pack ? Called(creature, pack) : null, false);
    }

    /// <summary>The foe that another of a creature's pack sees, if the call carries as far as that from where it stands.</summary>
    private Creature? Called(Creature creature, WildlifePack pack)
    {
        foreach (Creature mate in about)
        {
            if (mate != creature && mate.Foe is Creature foe && mate.FoeClear && mate.Hunter.Record.Key == creature.Hunter.Record.Key && MetresTo(creature, foe) <= pack.AlarmMetres) return foe;
        }

        return null;
    }

    private bool InReachOfWays(Creature creature) => CreatureSimulation.PlanarDistance(creature.Position, player.WorldPosition) <= CreatureNavigation.ReachMetres;

    /// <summary>How near a foe may come to a creature at rest before it wakes: as near as the player may, by its home's draft too (#10878).</summary>
    private static double WakesWithin(Creature creature, Creature foe) =>
        creature.Kind.Tuning.WakeRange * HunterRules.WakeShare(creature.Position, foe.Position, creature.Hunter.Record.Upwind, creature.Hunter.Kind.Hunt!.Rest?.DownwindShare);

    /// <summary>A creature goes for another from now on, or for the player again.</summary>
    private void TurnTo(Creature creature, Creature? foe)
    {
        if (creature.Foe == foe) return;
        Hunter hunter = creature.Hunter;
        creature.Foe = foe;
        creature.FoeClear = false;
        // A bite begun at the one before is lost, and so are the ways there.
        hunter.Blow = null;
        creature.Mind?.ClearSight();
        creature.Mind?.ResetBackOff();
        (creature.Path, creature.RoutedFrom, creature.StuckSteps, creature.BackoffSteps, creature.BackoffUntil) = (null, null, 0, 0, 0);
        (hunter.FlankBlocked, hunter.RingBlocked) = (false, false);
        // It warns the player before it turns on them, as at the start of any hunt.
        if (foe is null)
        {
            hunter.Threatened = false;
            return;
        }

        // A brood leaves its bearer's side for a foe, and one of a pack gets up when another calls it.
        creature.Errand = null;
        if (creature.Behavior.State == CreatureState.Resting && hunter.Kind.Hunt!.Pack is not null) creature.Behavior = creature.Behavior with { State = CreatureState.Alert };
        creature.LastSeen = Feet(foe);
        lastEvent = $"{creature.Kind.Name} {creature.Id} goes for {foe.Kind.Name} {foe.Id}";
    }

    /// <summary>Nobody is after one that is gone, or needs to search for it: each looks about anew from where it stands.</summary>
    private void LoseFoe(Creature gone)
    {
        foreach (Creature creature in about)
        {
            if (creature.Foe != gone) continue;
            TurnTo(creature, null);
            creature.Mind?.ResetQuarry();
            creature.LooksAt = step;
            creature.LastSeen = Feet(creature);
        }
    }

    /// <summary>What a creature goes by this update.</summary>
    private Quarry QuarryOf(Creature creature, Vector3 playerWorld, bool playerCanBeHit, HashSet<int> seeing, HashSet<int> alerted)
    {
        if (creature.Foe is Creature foe)
        {
            // One called by its pack comes from as far as the call carries, as for the player.
            double scale = SightScale(creature);
            if (creature.Hunter.Kind.Hunt!.Pack is WildlifePack pack) scale = Math.Max(scale, pack.AlarmMetres / creature.Kind.Tuning.SightRange);
            return new Quarry(NearSide(creature, foe), Sensed: true, creature.FoeClear, Bites(creature, foe), scale);
        }

        // A fog foe hunts what it hears, but bites only along a clear line (R10985-1): never through a wall.
        bool clear = FogRules.ClearToBite(creature.Hunter.Floats, fogClear.Contains(creature.Id));
        return new Quarry(playerWorld, alerted.Contains(creature.Id), seeing.Contains(creature.Id) && clear, playerCanBeHit && clear, SightScale(creature, alerted));
    }

    /// <summary>Whether a foe's body is where a bite could find it. A wall runner measures that itself, along the walls.</summary>
    private bool Bites(Creature creature, Creature foe) => creature.FoeClear
        && (creature.Crawler is not null || QuarryRules.Level(StandingAt(creature), HeightOf(creature), ChestOf(foe).Lowest, HeightOf(foe)));

    /// <summary>Where a creature's quarry stands: the player's feet, or the near side of a foe, at the height it stands at.</summary>
    private Vector3 QuarryFeet(Creature creature) => creature.Foe is Creature foe ? NearSide(creature, foe) : player.WorldFeetPosition;

    /// <summary>How high its quarry's body is.</summary>
    private static float QuarryHeight(Creature creature) => creature.Foe is Creature foe ? HeightOf(foe) : CrawlRules.PlayerHeightMetres;

    private static float HeightOf(Creature creature) => MathF.Max(LeastHeightMetres, (float)creature.Hunter.Kind.Body.HeightMetres);

    private double MetresTo(Creature creature, Creature other) => CreatureSimulation.PlanarDistance(creature.Position, NearSide(creature, other));

    /// <summary>The place in a foe's body that a creature goes for and measures its reach to.</summary>
    private Vector3 NearSide(Creature creature, Creature foe)
    {
        WildlifeMember body = foe.Hunter.Member;
        WildlifeBody size = foe.Hunter.Kind.Body;
        Vector2 at = QuarryRules.NearSide(creature.Position, body.Position, WildlifeRules.Facing(body.Yaw), (float)size.LengthMetres * body.Size, (float)size.WidthMetres * body.Size);
        return new Vector3(at.X, StandingAt(foe), at.Y);
    }

    /// <summary>How far a foe's body reaches from its middle toward one side of it.</summary>
    private static float ExtentOf(Creature foe, Vector2 toward)
    {
        WildlifeMember body = foe.Hunter.Member;
        WildlifeBody size = foe.Hunter.Kind.Body;
        return QuarryRules.Extent(WildlifeRules.Facing(body.Yaw), toward, (float)size.LengthMetres * body.Size, (float)size.WidthMetres * body.Size);
    }

    /// <summary>A creature finds no way to a foe: unless it can bite it from where it stands, it lets it be.</summary>
    private void GiveUp(Creature creature, Creature foe)
    {
        if (MetresTo(creature, foe) > creature.Kind.ReachMetres || !Bites(creature, foe)) LetBe(creature);
    }

    /// <summary>A creature can't get at a foe, and lets them all be for a while, but for one that bites it.</summary>
    private void LetBe(Creature creature)
    {
        TurnTo(creature, null);
        creature.Mind?.ResetQuarry();
        (creature.VainLooks, creature.LooksAt) = (0, step + NoWaySteps);
    }

    /// <summary>Whether nothing of the world stands between a creature's eye and a foe's body, and no whole seal (#10961) or hiding smoke (#12436).</summary>
    private bool HasClearLine(Creature creature, Creature foe)
    {
        CreatureSpace space = SpaceOf(creature);
        Vector3 eye = CrawlerEye(creature) ?? space.ToLocal(creature.Position.X, StandingAt(creature) + EyeHeightMetres, creature.Position.Y);
        Vector3 target = space.ToLocal(ChestOf(foe).Chest);
        if (!IsOpen(space, eye, target)) return false;
        if (seals.Count > 0 && SealedOff(creature, Feet(foe))) return false;
        if (!creature.Hunter.Floats && !Rooted(creature) && SmokeBlocksSight is not null && SmokeBlocksSight(space.Session, space == walking, eye, target)) return false;
        return true;
    }

    /// <summary>
    /// Whether nothing of the world stands between a creature and the player's middle, or their eyes, and no whole seal (#12708)
    /// or dense smoke below <c>PowderSmokeRules.SightHiddenBelow</c> on geometry-clear rays for sighted hunters (#12436, #13112 R13112-5).
    /// Rooted puzzle fixtures (niche-unfolder, vault-filter, folding-bower) and blind fog foes strike by nearness/hearing rather than sight.
    /// </summary>
    private bool HasClearLineToPlayer(Creature creature)
    {
        CreatureSpace space = SpaceOf(creature);
        Vector3 from = CrawlerEye(creature) ?? space.ToLocal(creature.Position.X, StandingAt(creature) + EyeHeightMetres, creature.Position.Y);
        if (seals.Count > 0 && SealedOff(creature, player.WorldFeetPosition)) return false;

        Vector3 midLocal = space.ToLocal(player.WorldPosition);
        Vector3 eyeLocal = space.ToLocal(player.WorldEyePosition);
        bool midOpen = IsOpen(space, from, midLocal);
        bool eyeOpen = IsOpen(space, from, eyeLocal);
        if (!midOpen && !eyeOpen) return false;

        if (!creature.Hunter.Floats && !Rooted(creature) && SmokeBlocksSight is not null)
        {
            bool isOverworld = space == walking;
            bool midClear = midOpen && !SmokeBlocksSight(space.Session, isOverworld, from, midLocal);
            bool eyeClear = eyeOpen && !SmokeBlocksSight(space.Session, isOverworld, from, eyeLocal);
            return midClear || eyeClear;
        }

        return true;
    }

    /// <summary>Extra dynamic sight-blocking colliders (such as shut swinging doors from <c>WorldBarriers</c>, #13108).</summary>
    internal Func<SpatialSession, ReadOnlyMemory<SpatialEntityCollider>>? ExtraSightColliders { get; set; }

    /// <summary>Whether nothing of the world (or any shut door) stands between two points of a space, both in its own metres.</summary>
    private bool IsOpen(CreatureSpace space, Vector3 from, Vector3 to)
    {
        Vector3 way = to - from;
        float metres = way.Length();
        ReadOnlyMemory<SpatialEntityCollider> doors = ExtraSightColliders?.Invoke(space.Session) ?? ReadOnlyMemory<SpatialEntityCollider>.Empty;
        return metres < LeastLineMetres || !engine.Spatial.CastRay(new SpatialRaycastRequest(space.Session, from, way / metres, metres,
            new SpatialQueryFilter(TerrainConstants.CollisionGroupAll, TerrainConstants.CollisionMaskAll),
            ReadOnlyMemory<SpatialEntityCollider>.Empty, ReadOnlyMemory<ulong>.Empty, doors)).Present;
    }

    /// <summary>Nothing stands between two this near one another.</summary>
    private const float LeastLineMetres = 0.05f;

    /// <summary>A creature's bite closes on a foe: routes through shared <see cref="WanderingFighting"/> HitSteps when attached (#13109). Nobody is paid for what it kills.</summary>
    private void ResolveBite(Creature striker, Creature foe, CreatureStrike strike)
    {
        Vector3 foeChest = ChestOf(foe).Chest;
        Vector3 at = SpaceOf(foe).ToLocal(foeChest);
        string whom = $"{striker.Kind.Name} {striker.Id}", whose = $"{foe.Kind.Name} {foe.Id}";

        if (Fighting is WanderingFighting fighting)
        {
            Vector3 strikerPos = Feet(striker);
            CreatureBiteResolution res = fighting.ResolveCreatureBite(new CreatureBiteRequest(
                StrikerId: striker.Id,
                StrikerName: whom,
                DefenderId: foe.Id,
                DefenderName: whose,
                Attack: strike.Attack,
                DefenderDefence: foe.Kind.Defence,
                Roll: RollOf(strike),
                StrikerWorld: strikerPos,
                DefenderWorld: foeChest,
                Aim: foeChest - strikerPos,
                PushMetres: CreatureBitePushMetres,
                Heavy: false,
                DefenderReels: WanderingFighting.DefaultCreatureReels,
                ApplyHarm: damage =>
                {
                    foe.HurtBy = striker.Who;
                    return actors.Harm.Hurt(foe.Who, new Blow(damage, BiteBlow, striker.Who)).Died;
                },
                DefenderActorId: foe.Who));
            if (!res.Landed)
            {
                cues.RaiseAt(Cue.FightMiss, at);
                lastEvent = $"{whom} missed {whose}";
                return;
            }
            cues.RaiseAt(res.Died ? Cue.FightKill : Cue.FightBite, at);
            lastEvent = res.Died ? $"{whom} killed {whose}" : string.Create(CultureInfo.InvariantCulture, $"{whom} bit {whose} for {res.Damage} ({foe.HealthLeft}/{foe.MostHealth})");
            if (!res.Died)
            {
                if (res.DefenderReaction == HitDoes.Stagger)
                {
                    // Critical / heavy creature-on-creature stagger cancels any pending bite on the defender (#13109 R13109-2).
                    HunterRules.CancelBite(foe.Hunter);
                    foe.Hunter.HurtSeconds = Math.Max(foe.Hunter.HurtSeconds, WanderingFighting.DefaultCreatureReels.Staggers);
                    TellMind(foe, new News(NewsKind.BrokeOff, striker.Who, Why: "staggered"));
                }
                Struck(foe, strikerPos, flinches: foe.Hunter.BiteSeconds <= 0);
            }
            return;
        }

        AttackOutcome outcome = CombatRules.Resolve(RollOf(strike), strike.Attack, foe.Kind.Defence);
        if (!outcome.Hit)
        {
            cues.RaiseAt(Cue.FightMiss, at);
            lastEvent = $"{whom} missed {whose}";
            return;
        }

        foe.HurtBy = striker.Who;
        bool died = actors.Harm.Hurt(foe.Who, new Blow(outcome.Damage, BiteBlow, striker.Who)).Died;
        cues.RaiseAt(died ? Cue.FightKill : Cue.FightBite, at);
        lastEvent = died ? $"{whom} killed {whose}" : string.Create(CultureInfo.InvariantCulture, $"{whom} bit {whose} for {outcome.Damage} ({foe.HealthLeft}/{foe.MostHealth})");
        // A flinch would hide a bite of its own.
        if (!died) Struck(foe, Feet(striker), flinches: foe.Hunter.BiteSeconds <= 0);
    }

    /// <summary>What a creature's bite is called, as a blow.</summary>
    private const string BiteBlow = "bite";

    /// <summary>Whom a creature is after, for the readout: nothing for one that isn't after a foe.</summary>
    private static string FoeReadout(Creature creature) => creature.Foe is Creature foe ? $" foe={foe.Id}{(creature.FoeClear ? "" : "?")}" : "";
}
