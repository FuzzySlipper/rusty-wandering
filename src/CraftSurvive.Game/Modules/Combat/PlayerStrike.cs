using System.Globalization;
using System.Numerics;
using CraftSurvive.Game.Modules.Actors;
using CraftSurvive.Game.Modules.Player;
using CraftSurvive.Game.Modules.Rpg;
using Rusty.Engine.Entities;
using Rusty.Engine.Interaction;
using RustyWorlds.Actors;

namespace CraftSurvive.Game.Modules.Combat;

/// <summary>
/// Per-actor combat target metadata attached alongside <see cref="Strikable"/> on creatures, wildlife, and townsfolk
/// so live <see cref="Strikes"/> melee swings resolve Wandering's attack roll, bystander rules, cues, stagger-cancel,
/// and knockback once through <see cref="Harm.Hurt"/> (#13109 R13109-1).
/// </summary>
internal sealed class RosterCombatTarget
{
    internal required string Name { get; init; }
    internal required DefenceProfile Defence { get; init; }
    internal required ReelValues Reels { get; init; }
    internal bool IsBystander { get; init; }
    internal int? CreatureId { get; init; }
    internal Action<ActorId>? BeforeHarm { get; init; }
    internal required Func<WeaponDefinition, Vector3, int, bool, bool, HitDoes, Vector3, string> AfterHarm { get; init; }
    internal required Func<string> OnMissed { get; init; }
}

/// <summary>Non-roster world breakable (e.g. mender doorway seal or shut bower membrane) exposed to <see cref="Strikes"/> (#13109).</summary>
internal readonly record struct RosterBreakable(ulong Id, Vector3 Low, Vector3 High, Func<StrikeTaken> Hit);

/// <summary>Optional extension implemented by world breakable owners (such as <c>CreatureModule</c>) to expose breakables to live <see cref="Strikes"/>.</summary>
internal interface IRosterBreakables
{
    void CollectBreakables(Vector3 playerFeet, List<RosterBreakable> into);
    bool IsShutBowerHolding(ActorId who, Vector3 playerFeet);
}

/// <summary>What one swing or shot came to so far: how many it struck, killed or cut through, and missed, and that in words.</summary>
internal readonly record struct StrikeResult(int Hits, int Kills, int Missed, string Summary)
{
    internal static StrikeResult Nobody { get; } = new(0, 0, 0, "");
}

/// <summary>
/// The player's one blow (#12607): implements <see cref="ILiveMeleeSink"/> so live roster melee runs
/// through <see cref="Strikes"/> (<c>#13109 R13109-1</c>), while preserving swept target gathering for
/// <c>#12145</c> physical ballistics and headless/debug strike paths.
/// </summary>
internal sealed class PlayerStrike(PlayerController player, ulong seed, GameActors actors, IStrikable things) : ILiveMeleeSink
{
    private readonly List<StrikeTarget> targets = [];
    private readonly List<RosterBreakable> breakableScratch = [];
    private readonly Dictionary<ulong, Func<StrikeTaken>> liveBreakables = [];
    private long rolls;

    /// <summary>Shared Rusty Worlds fighting road (<see cref="WanderingFighting"/>) wired by <see cref="CombatModule"/> (#13109).</summary>
    internal WanderingFighting? Fighting { get; set; }

    /// <summary>Callback invoked when live <see cref="Strikes"/> resolves a melee hit, miss, or breakable cut (#13109).</summary>
    internal Action<StrikeResult>? OnLiveStrikeResult { get; set; }

    /// <summary>Optional hook appending non-actor blast/powder targets to swept ballistic gathering (#13111).</summary>
    internal Action<StrikeReach, List<StrikeTarget>>? GatherExtraTargets { get; set; }

    // --- ILiveMeleeSink (backing WanderingFighting's live RustyWorlds.Actors.Strikes) ---

    bool ILiveMeleeSink.ShouldSpare(ActorId striker, ActorId met, WeaponDefinition weapon, Vector3 aim, int struckSoFar)
    {
        if (striker == met) return true;
        if (things is IRosterBreakables breakables && breakables.IsShutBowerHolding(met, player.WorldFeetPosition)) return true;
        if (!actors.Roster.TryGet(met, out Actor? actor)) return true;

        // Honor every actor's Strikable eligibility gate (submerged wildlife, out-of-space creatures, off-aim bystanders, #13109 R13109-4).
        Vector3 dir = aim.LengthSquared() > 1e-6f ? Vector3.Normalize(aim) : -Vector3.UnitZ;
        StrikeReach reach = new(player.WorldEyePosition, dir, player.WorldFeetPosition);
        if (!actor.TryGet(out Strikable? strikable) || strikable.Find(reach) is null)
            return true;

        if (actor.TryGet(out RosterCombatTarget? target) && target.IsBystander && struckSoFar > 0)
            return true;

        return false;
    }

    LiveBlowPlan ILiveMeleeSink.PlanBlow(ActorId striker, ActorId met, WeaponDefinition weapon, Vector3 aim)
    {
        if (player.Vitals.IsDown || !actors.Roster.TryGet(met, out Actor? actor) || !actor.TryGet(out RosterCombatTarget? target))
        {
            return new LiveBlowPlan(
                Allowed: false,
                Hit: false,
                Critical: false,
                Damage: 0,
                MissReason: "not-target",
                MissSummary: string.Empty,
                TargetReels: WanderingFighting.DefaultCreatureReels);
        }

        // Defense-in-depth eligibility check matching ShouldSpare (R13109-4).
        Vector3 dir = aim.LengthSquared() > 1e-6f ? Vector3.Normalize(aim) : -Vector3.UnitZ;
        StrikeReach reach = new(player.WorldEyePosition, dir, player.WorldFeetPosition);
        if (!actor.TryGet(out Strikable? strikable) || strikable.Find(reach) is null)
        {
            return new LiveBlowPlan(
                Allowed: false,
                Hit: false,
                Critical: false,
                Damage: 0,
                MissReason: "ineligible",
                MissSummary: string.Empty,
                TargetReels: target.Reels);
        }

        AttackProfile attack = weapon.AttackFor(player.Sheet.Attributes, player.Sheet.Unarmed);
        int roll = KeyedDraws.AttackRoll(seed, string.Create(CultureInfo.InvariantCulture, $"player:swing:{++rolls}"));
        AttackOutcome rolled = CombatRules.Resolve(roll, attack, target.Defence);
        if (!rolled.Hit)
        {
            return new LiveBlowPlan(
                Allowed: true,
                Hit: false,
                Critical: false,
                Damage: 0,
                MissReason: "missed",
                MissSummary: target.OnMissed(),
                TargetReels: target.Reels);
        }

        target.BeforeHarm?.Invoke(striker);
        return new LiveBlowPlan(
            Allowed: true,
            Hit: true,
            Critical: rolled.Critical,
            Damage: rolled.Damage,
            MissReason: string.Empty,
            MissSummary: string.Empty,
            TargetReels: target.Reels);
    }

    ReelValues ILiveMeleeSink.ReelsFor(ActorId met, Actor actor) =>
        actor.TryGet(out RosterCombatTarget? target) ? target.Reels : WanderingFighting.DefaultCreatureReels;

    void ILiveMeleeSink.OnActorStruck(
        ActorId striker,
        ActorId met,
        WeaponDefinition weapon,
        Vector3 aim,
        in LiveBlowPlan plan,
        in Impact<BlowAt> impact)
    {
        if (!actors.Roster.TryGet(met, out Actor? actor) || !actor.TryGet(out RosterCombatTarget? target))
            return;
        int damage = Math.Max(1, (int)Math.Round(impact.Lost));
        string summary = target.AfterHarm(weapon, aim, damage, plan.Critical, impact.Fells, impact.Does, impact.Moves);
        OnLiveStrikeResult?.Invoke(new StrikeResult(
            Hits: 1,
            Kills: impact.Fells ? 1 : 0,
            Missed: 0,
            Summary: summary));
    }

    void ILiveMeleeSink.OnActorMissed(
        ActorId striker,
        ActorId met,
        WeaponDefinition weapon,
        Vector3 aim,
        in LiveBlowPlan plan)
    {
        OnLiveStrikeResult?.Invoke(new StrikeResult(
            Hits: 0,
            Kills: 0,
            Missed: 1,
            Summary: plan.MissSummary));
    }

    void ILiveMeleeSink.CollectBreakables(string place, Vector3 near, float radius, List<Breakable> into)
    {
        breakableScratch.Clear();
        liveBreakables.Clear();
        if (things is not IRosterBreakables breakables) return;
        string playerPlace = actors.PlayerSpace is Modules.Creatures.CreatureSpace space ? actors.PlaceOf(space) : GameActors.Land;
        if (!string.Equals(place, playerPlace, StringComparison.Ordinal)) return;
        breakables.CollectBreakables(player.WorldFeetPosition, breakableScratch);
        for (int i = 0; i < breakableScratch.Count; i++)
        {
            RosterBreakable item = breakableScratch[i];
            liveBreakables[item.Id] = item.Hit;
            into.Add(new Breakable(item.Id, item.Low, item.High));
        }
    }

    void ILiveMeleeSink.OnBreakableStruck(ActorId striker, WeaponDefinition weapon, Breakable thing)
    {
        (ulong thingId, _, _) = thing;
        if (!liveBreakables.TryGetValue(thingId, out Func<StrikeTaken>? hit) || hit is null)
            return;
        StrikeTaken taken = hit();
        OnLiveStrikeResult?.Invoke(new StrikeResult(
            Hits: taken.Landed ? 1 : 0,
            Kills: taken.Ended ? 1 : 0,
            Missed: taken.Landed ? 0 : 1,
            Summary: taken.Words));
    }

    /// <summary>
    /// Finds an awake non-bower roster actor currently seizing/holding the player (<see cref="StrikeTarget.Holds"/>),
    /// returning its <see cref="ActorId"/>, planar aim vector toward it, and distance from the player so live
    /// <see cref="Strikes"/> melee swings target the captor first regardless of facing or weapon reach (#13109 R13109-5).
    /// Shut bowers are excluded because their enclosing membrane is resolved via <see cref="IRosterBreakables"/>.
    /// </summary>
    internal bool TryFindHoldingActor(out ActorId holderId, out Vector3 towardHolder, out float holderDistance)
    {
        Vector3 forward = player.AimForward;
        Vector3 dir = forward.LengthSquared() > 1e-6f ? Vector3.Normalize(forward) : -Vector3.UnitZ;
        Vector3 playerFeet = player.WorldFeetPosition;
        StrikeReach reach = new(player.WorldEyePosition, dir, playerFeet);
        IRosterBreakables? breakables = things as IRosterBreakables;

        foreach (ActorId who in actors.Roster.Awake)
        {
            if (who == actors.Player) continue;
            if (breakables is not null && breakables.IsShutBowerHolding(who, playerFeet)) continue;
            if (!actors.Roster.TryGet(who, out Actor? actor)
                || !actor.TryGet(out Strikable? one)
                || one.Find(reach) is not { Holds: true } held)
            {
                continue;
            }

            holderId = who;
            Vector3 holderAt = actors.Roster.StandingOf(who).Middle;
            holderDistance = Vector3.Distance(playerFeet, holderAt);
            Vector3 planar = new(holderAt.X - playerFeet.X, 0f, holderAt.Z - playerFeet.Z);
            if (planar.LengthSquared() > 1e-6f)
            {
                towardHolder = Vector3.Normalize(planar);
            }
            else
            {
                Vector3 toPoint = held.Point - player.WorldEyePosition;
                towardHolder = toPoint.LengthSquared() > 1e-6f ? Vector3.Normalize(toPoint) : dir;
            }
            return true;
        }

        holderId = default;
        towardHolder = default;
        holderDistance = 0f;
        return false;
    }

    /// <summary>
    /// Collects awake non-bystander foes in the player's space as fresh Engine <see cref="InteractionCandidate"/>s
    /// for controller <see cref="PlayerAimAssist"/> (#12728).
    /// </summary>
    internal void CollectFoeAimCandidates(
        Vector3 eye,
        Vector3 forward,
        Func<Vector3, Vector3, bool> wallBetween,
        List<InteractionCandidate> into)
    {
        const float FoePriority = 2f;
        const float TouchingMetres = 0.4f;
        Vector3 dir = forward.LengthSquared() > 1e-6f ? Vector3.Normalize(forward) : -Vector3.UnitZ;
        StrikeReach reach = new(eye, dir, player.WorldFeetPosition);
        foreach (ActorId who in actors.Roster.Awake)
        {
            if (!actors.Roster.TryGet(who, out Actor? actor)
                || !actor.TryGet(out Strikable? one)
                || one.Find(reach) is not StrikeTarget target
                || target.Bystander)
            {
                continue;
            }

            float dist = Vector3.Distance(eye, target.Point);
            if (dist > PlayerAimAssist.FoeReleaseDistanceMetres) continue;
            bool occluded = dist > TouchingMetres && wallBetween(eye, target.Point);
            into.Add(new InteractionCandidate(
                new InteractionTarget(unchecked((ulong)who.GetHashCode()), 1UL),
                who.ToString(),
                target.Point,
                PlayerAimAssist.FoeMaxDistanceMetres,
                occluded ? InteractionVisibility.Occluded : InteractionVisibility.Visible,
                InteractionAvailability.Available,
                Priority: FoePriority,
                Route: InteractionRoute.Unknown));
        }
    }

    /// <summary>Strikes whoever the weapon finds now, but for those this swing has struck already.</summary>
    /// <param name="struck">Those struck by this swing, to which it adds.</param>
    /// <param name="wallBetween">Whether a wall stands between two points.</param>
    /// <param name="aimed">False to strike whoever is nearest, whichever way the player looks.</param>
    internal StrikeResult Swing(WeaponDefinition weapon, HashSet<object> struck, Func<Vector3, Vector3, bool> wallBetween, bool aimed = true)
    {
        ArgumentNullException.ThrowIfNull(weapon);
        ArgumentNullException.ThrowIfNull(struck);
        if (player.Vitals.IsDown) return StrikeResult.Nobody with { Summary = "the player is down" };
        Vector3 aim = aimed ? player.ResolveShotAim(player.AimForward) : player.AimForward;
        StrikeReach reach = new(player.WorldEyePosition, aim.LengthSquared() > 1e-6f ? Vector3.Normalize(aim) : -Vector3.UnitZ, player.WorldFeetPosition);
        targets.Clear();
        foreach (ActorId who in actors.Roster.Awake)
        {
            if (actors.Roster.TryGet(who, out Actor? actor) && actor.TryGet(out Strikable? one) && one.Find(reach) is StrikeTarget target) targets.Add(target);
        }

        things.InReach(reach, targets);
        AttackProfile attack = weapon.AttackFor(player.Sheet.Attributes, player.Sheet.Unarmed);
        int hits = 0, kills = 0, missed = 0;
        List<string> words = [];
        foreach (StrikeTarget target in StrikeRules.Choose(targets, reach, weapon, wallBetween, aimed))
        {
            if (struck.Count >= weapon.MaxTargetsPerSwing) break;
            if (target.Bystander && struck.Count > 0) continue;
            if (!struck.Add(target.What)) continue;
            // Each blow has its own scope, so two in one step do not share an outcome.
            int roll = target.CanMiss ? KeyedDraws.AttackRoll(seed, string.Create(CultureInfo.InvariantCulture, $"player:swing:{++rolls}")) : CombatRules.MaximumRoll;
            StrikeTaken taken = target.Take(new PlayerBlow(roll, attack, weapon, reach.Aim, FromWorld: reach.Eye, IsShot: WeaponCatalog.IsFirearm(weapon.Id), Fighting: Fighting));
            words.Add(taken.Words);
            if (taken.Landed) hits++;
            else missed++;
            if (taken.Ended) kills++;
        }

        targets.Clear();
        return new StrikeResult(hits, kills, missed, string.Join("; ", words));
    }

    /// <summary>Gathers all awake <see cref="Strikable"/> actors and <see cref="IStrikable"/> world targets for swept ballistic hit detection (#12145).</summary>
    internal void GatherTargets(in StrikeReach reach, List<StrikeTarget> into)
    {
        ArgumentNullException.ThrowIfNull(into);
        foreach (ActorId who in actors.Roster.Awake)
        {
            if (actors.Roster.TryGet(who, out Actor? actor)
                && actor.TryGet(out Strikable? one)
                && one.Find(reach) is StrikeTarget target)
            {
                into.Add(target);
            }
        }

        things.InReach(reach, into);
        GatherExtraTargets?.Invoke(reach, into);
    }

    /// <summary>Applies one physical musket ball or pellet impact to <paramref name="target"/> using Wandering's shared attack roll &amp; damage rules (#12145).</summary>
    internal StrikeResult ApplyBallisticHit(StrikeTarget target, WeaponDefinition weapon, Vector3 direction, float damageScale)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(weapon);

        AttackProfile baseAttack = weapon.AttackFor(player.Sheet.Attributes, player.Sheet.Unarmed);
        int scaledPower = Math.Max(1, (int)MathF.Round(baseAttack.Power * Math.Clamp(damageScale, 0.15f, 2.0f)));
        AttackProfile scaledAttack = baseAttack with { Power = scaledPower };

        int roll = target.CanMiss
            ? KeyedDraws.AttackRoll(seed, string.Create(CultureInfo.InvariantCulture, $"player:shot:{++rolls}"))
            : CombatRules.MaximumRoll;
        StrikeTaken taken = target.Take(new PlayerBlow(roll, scaledAttack, weapon, direction, FromWorld: player.WorldEyePosition, IsShot: true, Fighting: Fighting));
        return new StrikeResult(
            Hits: taken.Landed ? 1 : 0,
            Kills: taken.Ended ? 1 : 0,
            Missed: taken.Landed ? 0 : 1,
            Summary: taken.Words);
    }
}
