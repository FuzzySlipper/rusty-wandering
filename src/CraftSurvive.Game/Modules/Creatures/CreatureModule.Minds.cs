using System.Globalization;
using System.Numerics;
using System.Text;
using CraftSurvive.Game.Modules.Actors;
using CraftSurvive.Game.Modules.Combat;
using CraftSurvive.Game.Modules.Debugging;
using CraftSurvive.Game.Modules.Feedback;
using CraftSurvive.Game.Modules.Player;
using CraftSurvive.Game.Modules.Rpg;
using CraftSurvive.Game.Modules.Terrain;
using CraftSurvive.Game.Modules.Wildlife;
using CraftSurvive.Game.Modules.World;
using Rusty.Engine;
using Rusty.Engine.Entities;
using RustyWorlds.Actors;
using RustyWorlds.Developing;
using RustyWorlds.Walking;

namespace CraftSurvive.Game.Modules.Creatures;

/// <summary>
/// RustyWorlds <see cref="Chooser{T}"/>, <see cref="ChoosingMind{T}"/>, <see cref="Minds"/>, and Developer Tools
/// <see cref="Inspector"/> / <see cref="IExplains"/> integration for hunting creatures (#13246).
/// </summary>
internal sealed partial class CreatureModule : IExplains
{
    private const float StepBackDistanceMetres = 2.0f;
    private const float GuardRoundDistanceMetres = 2.2f;
    private const float FlankRingHaltToleranceMetres = 0.05f;
    private const double GuardRoundRangeMultiplier = 2.5d;
    private const double WaveringCooldownFactor = 1.5d;
    private const double WaveringStepBackPaceShare = 0.45d;
    private const float SmallSwarmerThreatWeight = 0.5f;
    private const float PackBesideMetres = 12.0f;
    private const float PackLossSpreadSeconds = 0.35f;
    private const float OutnumberedRangeMetres = 16.0f;
    private const float SafeFleeDistanceMetres = 20.0f;
    private const float SafeCoverDistanceMetres = 8.0f;
    private const float HerdSafeDistanceMetres = 16.0f;
    private const float CorneredThreatDistanceMetres = 5.0f;
    private const float CorneredStuckThreatMetres = 7.0f;
    private const float CorneredRoomMetres = 1.6f;
    private const float CorneredProgressMetres = 0.02f;
    private const double CorneredStuckSeconds = 1.2d;
    private const int CorneredFanHalfSteps = 3;
    private const int FleeSteerBearings = 16;
    private const float FleeProbeHeightMetres = 0.85f;
    private const float FleeProbeMetres = 3.5f;
    private const float FleeFloorCheckMetres = 1.8f;
    private const float FleeDropCheckMetres = 2.0f;
    private const float FleeWaypointLeadMetres = 4.0f;
    private const float NearMissAlarmMetres = 14.0f;
    private const float NearMissStrikeMetres = 5.0f;
    private const float HerdDefenseKnockbackMetres = 2.4f;
    private const double HerdDefenseCooldownSeconds = 3.5d;
    internal const double HerdDefenseFearSeconds = 22.0d;
    private const float BlastStartleFear = 14.0f;
    private const double BlastStartleFearSeconds = 25.0d;
    private const float GunshotStartleFear = 10.0f;
    private const double GunshotStartleFearSeconds = 20.0d;
    private const float FinalEscapeFear = 10.0f;
    private const double FinalEscapeFearSeconds = 300.0d;
    private const double PackLossRetentionSeconds = 180.0d;
    private const int MaxDeveloperCreatureRows = 24;
    private const int MaxMindsSummaryRows = 8;

    private readonly Dictionary<string, CreatureMindProfile> mindProfiles = [];
    private readonly Dictionary<int, Quarry> stepQuarries = [];
    private readonly List<PackLossEvent> packLosses = [];
    private readonly Dictionary<int, double> herdDefenseCooldowns = [];
    private readonly CreatureFeelings feelings = new();
    private Minds? minds;
    private int? followedCreatureId;
    private Vector3 lastPlayerWorldFeet;
    private Vector2 estimatedPlayerVelocity;
    private bool hasLastPlayerFeet;

    /// <summary>Shared RustyWorlds <see cref="Minds"/> runner driving all creature <see cref="ChoosingMind{T}"/>s (#13246).</summary>
    internal Minds? Minds => started && actors.Started ? EnsureMinds() : null;

    /// <summary>Notifies awake creatures within <paramref name="radiusMetres"/> of a burning fuse or impending blast via <see cref="NewsKind.AboutToGoOff"/> (#13246, #13266).</summary>
    internal void NotifyBlastThreat(Vector3 worldPos, float radiusMetres)
    {
        if (!started || radiusMetres <= 0f) return;
        float radiusSq = radiusMetres * radiusMetres;
        double now = actors.Started ? actors.Roster.Now : 0d;
        foreach (Creature creature in about)
        {
            if (!creature.Awake || creature.HealthLeft <= 0 || creature.Mind is null) continue;
            Vector3 feet = Feet(creature);
            if (Vector3.DistanceSquared(feet, worldPos) > radiusSq) continue;
            if (creature.Mind.HasCourage)
                feelings.RecordFear(ActorNameForInspector(creature.Who), CreatureFeelings.AnyThreat, "startled by a blast", BlastStartleFear, BlastStartleFearSeconds, now);
            TellMind(creature, new News(NewsKind.AboutToGoOff) { Where = worldPos });
        }
    }

    /// <summary>Records a fading <see cref="Feelings"/> fear reason on a living creature and triggers an immediate heart look (#13266).</summary>
    internal bool RecordCreatureFear(int creatureId, string toward, string what, float fear, double fadesSeconds)
    {
        if (!started || !actors.Started || !TryGet(creatureId, out Creature? creature) || creature.Mind is not { HasCourage: true } mind)
            return false;
        feelings.RecordFear(ActorNameForInspector(creature.Who), toward, what, fear, fadesSeconds, actors.Roster.Now);
        mind.ForceHeartLook();
        if (!creature.Hunter.Record.Passing && mind.ConsumePersistenceChange())
            actors.Changed();
        return true;
    }

    /// <summary>
    /// Applies an overworld grazing herd's near-miss defensive strike against an encroaching living predator
    /// (<c>wiki/wandering-years/combat-and-delving.md</c>, #13266): cancels any bite windup, pushes the predator back,
    /// records fading <see cref="Feelings"/> fear, and shakes its <see cref="Courage"/> so it wavers, breaks off, and flees.
    /// Steadfast kinds (Prime ruin constructs, fixtures, tenders, fog horrors) are unaffected.
    /// </summary>
    internal bool ApplyHerdDefenseStrike(
        int predatorId,
        Vector3 defenderFeet,
        string defenderKindId,
        ActorId? defenderWho = null,
        float knockbackMetres = HerdDefenseKnockbackMetres)
    {
        if (!started || !actors.Started || !TryGet(predatorId, out Creature? predator))
            return false;
        if (!predator.Awake || predator.HealthLeft <= 0 || Frozen(predator))
            return false;
        if (predator.Mind is not { HasCourage: true, Profile.Courage: CreatureCourageProfile courageProfile } mind)
            return false;

        Hunter hunter = predator.Hunter;
        HunterRules.CancelBite(hunter);
        hunter.ThreatSeconds = 0d;
        hunter.HurtSeconds = Math.Max(ClipSeconds(hunter, WildlifeClipRole.Hurt), LeastHurtSeconds);
        (Vector3 chest, _) = ChestOf(predator);
        cues.RaiseAt(Cue.Strike, SpaceOf(predator).ToLocal(chest));

        Vector2 defenderGround = new(defenderFeet.X, defenderFeet.Z);
        Vector2 away = predator.Position - defenderGround;
        if (knockbackMetres > LeastPushMetres && !Rooted(predator) && !OffFloor(predator))
        {
            Vector2 dir = away.LengthSquared() > 1e-6f ? Vector2.Normalize(away) : WildlifeRules.Facing(hunter.Member.Yaw + MathF.PI);
            predator.Position = MoveBody(predator, predator.Position + (dir * knockbackMetres), knockbackMetres, PushSeconds, forcedPush: true);
        }

        string defenderLabel = string.IsNullOrWhiteSpace(defenderKindId) ? "herd defender" : defenderKindId;
        feelings.RecordFear(
            ActorNameForInspector(predator.Who),
            CreatureFeelings.HerdDefenseThreat,
            $"struck by defending {defenderLabel}",
            courageProfile.HerdDefensePenalty,
            HerdDefenseFearSeconds,
            actors.Roster.Now);
        mind.FleeFrom = defenderGround;
        mind.ResetFleeProgress();
        TellMind(predator, new News(NewsKind.Hurt, defenderWho));
        lastEvent = $"{defenderLabel} struck {predator.Kind.Name} {predator.Id} and shook its courage";
        return true;
    }

    private void TendOverworldNearMisses(CreatureSpace? here, double elapsedSeconds)
    {
        if (here != walking || Wildlife is null || IsSpacePassive(walking)) return;
        foreach (int id in herdDefenseCooldowns.Keys.ToArray())
        {
            double left = herdDefenseCooldowns[id] - elapsedSeconds;
            if (left > 0d) herdDefenseCooldowns[id] = left;
            else herdDefenseCooldowns.Remove(id);
        }

        ReadOnlyMemory<SpatialEntityCollider> extraDoorColliders = ExtraSightColliders?.Invoke(walking.Session)
            ?? ReadOnlyMemory<SpatialEntityCollider>.Empty;
        foreach (Creature predator in about)
        {
            if (!predator.Awake || predator.HealthLeft <= 0 || Frozen(predator)) continue;
            if (predator.Space != walking || predator.Hunter.Kind.Cave is not null) continue;
            if (predator.Mind is not { HasCourage: true } mind || mind.Heart == Heart.Broken) continue;
            if (herdDefenseCooldowns.ContainsKey(predator.Id)) continue;

            Vector3 predatorFeet = Feet(predator);
            float predatorHeight = HeightOf(predator);
            Func<Vector3, bool>? isSealedOff = seals.Count > 0
                ? point => SealedOff(predator, point)
                : null;
            if (Wildlife.TryInterceptPredatorNearMiss(
                predatorFeet,
                predatorHeight,
                NearMissAlarmMetres,
                NearMissStrikeMetres,
                out Vector3 defenderFeet,
                out string defenderKindId,
                out ActorId defenderWho,
                extraColliders: extraDoorColliders,
                isSealedOff: isSealedOff))
            {
                if (ApplyHerdDefenseStrike(predator.Id, defenderFeet, defenderKindId, defenderWho))
                    herdDefenseCooldowns[predator.Id] = HerdDefenseCooldownSeconds;
            }
        }
    }

    private void TellMind(Creature creature, in News news)
    {
        if (creature.Mind is not CreatureMind mind) return;
        mind.NotifyNews(in news);
        if (!creature.Hunter.Record.Passing && mind.ConsumePersistenceChange())
            actors.Changed();
    }

    private Minds EnsureMinds() => minds ??= new Minds(actors.Ledger, actors.Roster, new MindRulesAdapter(this));

    private CreatureMindProfile MindProfileFor(WildlifeKind kind)
    {
        if (mindProfiles.TryGetValue(kind.Id, out CreatureMindProfile? cached)) return cached;
        bool isConstruct = Wildlife?.IsRuinConstruct(kind) == true;
        return mindProfiles[kind.Id] = CreatureMindProfile.For(kind, isConstruct);
    }

    private void AttachMind(Creature creature, Actor actor, ActorOrigin origin)
    {
        CreatureMindProfile profile = MindProfileFor(creature.Hunter.Kind);
        uint seed = CreatureMind.DiceSeedFor(Seed, origin);
        CreatureMind mind = new(seed, profile, creature.TakesSides);
        string holderName = $"{creature.Kind.Name}#{creature.Id}";
        mind.BindFeelings(feelings, () => holderName, () => actors.Started ? actors.Roster.Now : 0d);
        if (actor.TryGet(out MindSave? saved))
            mind.RestoreMindSave(saved);
        creature.Mind = mind;
        creature.ChosenAct = mind.ChosenAct;
        creature.LastQuarryLookStep = step;
        actor.Add<IMind>(mind.ChoosingMind);
        actor.Add<IMindPersistence>(mind);
    }

    private void PrunePackLosses(double nowSeconds)
    {
        for (int i = packLosses.Count - 1; i >= 0; i--)
        {
            PackLossEvent ev = packLosses[i];
            if (nowSeconds - ev.AtSeconds > PackLossRetentionSeconds
                || !about.Exists(c => c.Hunter.Record.Key == ev.PackKey))
            {
                packLosses.RemoveAt(i);
            }
        }
    }

    private bool HasClearLineToPoint(Creature observer, Vector3 targetWorldFeet, Vector3 targetWorldChest, double? maxRangeOverride = null)
    {
        if (!observer.Awake || observer.HealthLeft <= 0 || Frozen(observer)) return false;
        double planar = CreatureSimulation.PlanarDistance(observer.Position, targetWorldFeet);
        double sightRange = maxRangeOverride ?? (observer.Kind.Tuning.SightRange * SightScale(observer));
        if (planar > sightRange) return false;
        if (observer.Behavior.State == CreatureState.Resting
            && planar > observer.Kind.Tuning.WakeRange * SightScale(observer))
            return false;

        CreatureSpace space = SpaceOf(observer);
        Vector3 eye = CrawlerEye(observer) ?? space.ToLocal(observer.Position.X, StandingAt(observer) + EyeHeightMetres, observer.Position.Y);
        Vector3 target = space.ToLocal(targetWorldChest);
        if (!IsOpen(space, eye, target)) return false;
        if (seals.Count > 0 && SealedOff(observer, targetWorldFeet)) return false;
        if (!observer.Hunter.Floats && !Rooted(observer) && SmokeBlocksSight is not null && SmokeBlocksSight(space.Session, space == walking, eye, target))
            return false;
        return true;
    }

    /// <summary>
    /// Records a packmate fall or flight and notifies ONLY awake packmates with an unobstructed line of sight
    /// (never omniscient behind walls, doors, seals, or opaque smoke, #13266).
    /// </summary>
    private void NotifyPackLoss(Creature lost, Loss kind)
    {
        if (lost.Mind is not { HasCourage: true }) return;
        string packKey = lost.Hunter.Record.Key;
        bool wasLeader = lost.Hunter.Side == 0
            && (lost.Hunter.Record.Founding > 1 || about.Exists(other => other != lost && other.Hunter.Record.Key == packKey));
        double now = actors.Started ? actors.Roster.Now : 0d;
        Vector3 lostFeet = Feet(lost);
        Vector3 lostChest = ChestOf(lost).Chest;

        // Replace any prior Ran record for the same actor when it subsequently falls, preserving wall-safe tracking.
        for (int i = packLosses.Count - 1; i >= 0; i--)
        {
            if (packLosses[i].Who == lost.Who)
                packLosses.RemoveAt(i);
        }

        PackLossEvent ev = new(lost.Who, packKey, lost.Space, lostFeet, lostChest, kind, wasLeader, now);
        packLosses.Add(ev);

        foreach (Creature observer in about)
        {
            if (observer == lost || observer.Space != lost.Space || observer.Hunter.Record.Key != packKey) continue;
            if (observer.Mind is not { HasCourage: true } mind || mind.KnowsOrSeesLost(lost.Who)) continue;
            if (!HasClearLineToPoint(observer, lostFeet, lostChest)) continue;

            float delay = mind.Profile.Values.Answers + (PackLossSpreadSeconds * mind.Dice.Next());
            if (mind.SeePackLoss(lost.Who, kind, wasLeader, delay) && !observer.Hunter.Record.Passing && mind.ConsumePersistenceChange())
                actors.Changed();
        }
    }

    /// <summary>
    /// Periodic sight-gated scan for packmates that fell or fled out of sight earlier (now visible) or rallied back into view
    /// (mirrors <c>Crossroads.Ring.Fighter.LooksRound</c>, #13266).
    /// </summary>
    private void LooksRoundForPackLosses(Creature observer)
    {
        if (observer.Mind is not { HasCourage: true } mind) return;
        string packKey = observer.Hunter.Record.Key;

        // Check packmates currently back in the fight: if one previously fled and rallied into view, count on it again.
        foreach (Creature mate in about)
        {
            if (mate == observer || !mate.Awake || mate.Space != observer.Space || mate.Hunter.Record.Key != packKey) continue;
            if (mate.Mind is { Heart: Heart.Broken }) continue;
            if (mind.KnowsLost(mate.Who) && HasClearLineToPoint(observer, Feet(mate), ChestOf(mate).Chest))
                mind.ClearLostKnown(mate.Who);
        }

        // Check recorded losses in this pack that observer hasn't noticed yet.
        foreach (PackLossEvent ev in packLosses)
        {
            if (ev.PackKey != packKey || ev.Who == observer.Who || ev.Space != observer.Space) continue;
            if (mind.KnowsOrSeesLost(ev.Who)) continue;
            Vector3 checkFeet = ev.WorldFeet;
            Vector3 checkChest = ev.WorldChest;
            if (ev.Kind == Loss.Ran && about.Find(c => c.Who == ev.Who) is Creature runningMate)
            {
                checkFeet = Feet(runningMate);
                checkChest = ChestOf(runningMate).Chest;
            }
            if (!HasClearLineToPoint(observer, checkFeet, checkChest)) continue;

            float delay = mind.Profile.Values.Answers + (PackLossSpreadSeconds * mind.Dice.Next());
            mind.SeePackLoss(ev.Who, ev.Kind, ev.WasLeader, delay);
        }
    }

    private Worth ComputeHeartWorth(
        Creature creature,
        CreatureMind mind,
        in Quarry quarry,
        CreatureSpace? here,
        bool passive,
        bool playerCanBeHit,
        HashSet<int> seeing,
        double nowSeconds)
    {
        CreatureCourageProfile cp = mind.Profile.Courage!;
        Courage courage = mind.Courage!;
        string packKey = creature.Hunter.Record.Key;

        // Wall-safe ally count: counts nearby living packmates AND packmates lost behind walls not yet known lost.
        int friends = 0;
        foreach (Creature mate in about)
        {
            if (mate == creature || !mate.Awake || mate.Space != creature.Space || mate.Hunter.Record.Key != packKey) continue;
            if (mind.KnowsLost(mate.Who)) continue;
            if (Vector2.Distance(creature.Position, mate.Position) <= PackBesideMetres) friends++;
        }
        foreach (PackLossEvent ev in packLosses)
        {
            if (ev.PackKey != packKey || ev.Who == creature.Who || ev.Space != creature.Space) continue;
            if (ev.Kind == Loss.Ran && about.Exists(c => c.Who == ev.Who)) continue;
            if (mind.KnowsLost(ev.Who)) continue;
            if (CreatureSimulation.PlanarDistance(creature.Position, ev.WorldFeet) <= PackBesideMetres) friends++;
        }

        // Sight-gated hostile threat count near this creature for outnumbering penalty.
        // Tiny swarmers count half-weight against larger predators so a healthy beast does not waver on sight of insects/drones.
        float threatWeight = 0f;
        if (!passive && creature.Space == here && !IsPlayerUnseen && !player.Vitals.IsDown
            && (seeing.Contains(creature.Id) || (quarry.Sensed && creature.Foe is null && CreatureSimulation.PlanarDistance(creature.Position, player.WorldPosition) <= OutnumberedRangeMetres)))
        {
            threatWeight += 1f;
        }
        if (creature.TakesSides)
        {
            bool largerThanSmall = creature.Hunter.Kind.Body.SizeClass != WildlifeSizeClass.Small;
            foreach (Creature other in about)
            {
                if (other == creature || !other.Awake || other.Space != creature.Space || other.Behavior.State == CreatureState.Resting) continue;
                if (actors.Sides.Of(creature.Who, other.Who) != Attitude.Hostile) continue;
                if (Vector2.Distance(creature.Position, other.Position) <= OutnumberedRangeMetres && HasClearLine(creature, other))
                    threatWeight += largerThanSmall && other.Hunter.Kind.Body.SizeClass == WildlifeSizeClass.Small ? SmallSwarmerThreatWeight : 1f;
            }
        }
        float extraThreats = MathF.Max(0f, MathF.Floor(threatWeight) - (1f + friends));
        float outnumberedPenalty = extraThreats > 0f ? MathF.Min(cp.MaxOutnumberedPenalty, extraThreats * cp.OutnumberedPenalty) : 0f;

        float missingShare = creature.MostHealth > 0
            ? Math.Clamp((creature.MostHealth - creature.HealthLeft) / (float)creature.MostHealth, 0f, 1f)
            : 0f;
        float woundsPenalty = MathF.Round(cp.WoundsPenalty * missingShare);

        int fell = courage.Of(Loss.Fell);
        int ran = courage.Of(Loss.Ran);
        int leaderLost = courage.Of(Loss.Leader);
        float packLossPenalty = (cp.LossFellPenalty * fell) + (cp.LossRanPenalty * ran);
        float leaderPenalty = cp.LossLeaderPenalty * leaderLost;

        string holder = ActorNameForInspector(creature.Who);
        string quarryKey = creature.Foe is Creature foe ? foe.Kind.Name : CreatureFeelings.PlayerThreat;
        float generalFear = feelings.GeneralFearToward(holder, quarryKey, nowSeconds);
        float fearPenalty = generalFear > 0f ? MathF.Round(MathF.Min(cp.MaxFearPenalty, generalFear)) : 0f;
        float herdFear = feelings.HerdDefenseFear(holder, nowSeconds);
        float herdDefensePenalty = herdFear > 0f ? MathF.Round(MathF.Min(cp.HerdDefensePenalty, herdFear)) : 0f;

        float friendBonus = friends > 0 ? MathF.Min(cp.MaxFriendBonus, cp.FriendBonus * friends) : 0f;

        return Worth.Of(cp.Starts, creature.Kind.Name)
            .And(woundsPenalty > 0f ? -woundsPenalty : 0f, "its wounds")
            .And(packLossPenalty > 0f ? -packLossPenalty : 0f, "packmates it saw fall or flee")
            .And(leaderPenalty > 0f ? -leaderPenalty : 0f, "its pack leader is lost")
            .And(outnumberedPenalty > 0f ? -outnumberedPenalty : 0f, "outnumbered")
            .And(fearPenalty > 0f ? -fearPenalty : 0f, "fear from before")
            .And(herdDefensePenalty > 0f ? -herdDefensePenalty : 0f, "struck by a defending herd")
            .And(friendBonus > 0f ? friendBonus : 0f, "packmates beside it");
    }

    private (bool IsSafe, Vector2 ThreatPos, float ThreatDist) AssessSafetyAndThreat(
        Creature creature,
        CreatureMind mind,
        in Quarry quarry,
        CreatureSpace? here,
        bool passive,
        HashSet<int> seeing)
    {
        float nearestDist = float.PositiveInfinity;
        Vector2 nearestPos = mind.FleeFrom ?? new Vector2(quarry.At.X, quarry.At.Z);
        bool inDanger = false;

        // 1. Player threat check
        if (!passive && creature.Space == here && !IsPlayerUnseen && !player.Vitals.IsDown)
        {
            Vector2 playerPos = new(player.WorldPosition.X, player.WorldPosition.Z);
            float dist = Vector2.Distance(creature.Position, playerPos);
            bool seesPlayer = seeing.Contains(creature.Id) || (creature.Foe is null && quarry.Clear);
            if ((seesPlayer && dist < SafeFleeDistanceMetres) || dist < SafeCoverDistanceMetres)
            {
                inDanger = true;
                if (dist < nearestDist) (nearestDist, nearestPos) = (dist, playerPos);
            }
        }

        // 2. Hostile rival creatures (cave vs ruin)
        if (creature.TakesSides)
        {
            foreach (Creature other in about)
            {
                if (other == creature || !other.Awake || other.Space != creature.Space || other.Behavior.State == CreatureState.Resting) continue;
                if (actors.Sides.Of(creature.Who, other.Who) != Attitude.Hostile) continue;
                float dist = Vector2.Distance(creature.Position, other.Position);
                if (dist < SafeCoverDistanceMetres || (dist < SafeFleeDistanceMetres && HasClearLine(creature, other)))
                {
                    inDanger = true;
                    if (dist < nearestDist) (nearestDist, nearestPos) = (dist, other.Position);
                }
            }
        }

        // 3. Explicit flee origin (e.g. grazing herd defender in an overworld near-miss)
        if (mind.FleeFrom is Vector2 origin)
        {
            float dist = Vector2.Distance(creature.Position, origin);
            if (dist < HerdSafeDistanceMetres)
            {
                inDanger = true;
                if (dist < nearestDist) (nearestDist, nearestPos) = (dist, origin);
            }
        }

        if (!float.IsFinite(nearestDist))
            nearestDist = Vector2.Distance(creature.Position, nearestPos);

        return (!inDanger, nearestPos, nearestDist);
    }

    private float MeasureFleeClearance(Creature creature, CreatureSpace space, Vector3 probeOriginLocal, float feetY, Vector2 dir, float radius, float maxDist)
    {
        Vector3 rayDir = new(dir.X, 0f, dir.Y);
        ReadOnlyMemory<SpatialEntityCollider> doors = ExtraSightColliders?.Invoke(space.Session) ?? ReadOnlyMemory<SpatialEntityCollider>.Empty;
        SpatialHit hit = engine.Spatial.CastRay(new SpatialRaycastRequest(
            space.Session,
            probeOriginLocal,
            rayDir,
            maxDist + radius,
            new SpatialQueryFilter(TerrainConstants.CollisionGroupAll, TerrainConstants.CollisionMaskAll),
            doors,
            ReadOnlyMemory<ulong>.Empty,
            ReadOnlyMemory<SpatialEntityCollider>.Empty));
        float wallRoom = hit.Present ? MathF.Max(0f, (float)hit.Distance - radius) : maxDist;
        if (wallRoom < 0.35f) return wallRoom;

        float checkDist = MathF.Min(wallRoom, FleeFloorCheckMetres);
        Vector2 probeGround = creature.Position + (dir * checkDist);
        if (seals.Count > 0 && SealedOff(creature, new Vector3(probeGround.X, feetY, probeGround.Y)))
            return 0f;
        if (space.FloorBelow(probeGround.X, probeGround.Y, feetY + CreatureNavigation.ClimbMetres, FleeDropCheckMetres) is not float floor
            || MathF.Abs(floor - feetY) > FleeDropCheckMetres)
            return 0f;
        return wallRoom;
    }

    private bool IsCornered(Creature creature, CreatureMind mind, Vector2 threatPos, float threatDist, float dt)
    {
        double blockedFor = mind.TrackFleeProgress(creature.Position, threatDist, dt, CorneredProgressMetres);
        if (threatDist > CorneredStuckThreatMetres) return false;
        if (blockedFor >= CorneredStuckSeconds) return true;
        if (threatDist > CorneredThreatDistanceMetres) return false;

        CreatureSpace space = SpaceOf(creature);
        float radius = CapsuleOf(creature).Shape.Radius;
        float feetY = StandingAt(creature);
        Vector3 probeOrigin = space.ToLocal(creature.Position.X, feetY + FleeProbeHeightMetres, creature.Position.Y);
        Vector2 away = creature.Position - threatPos;
        Vector2 awayDir = away.LengthSquared() > 1e-6f ? Vector2.Normalize(away) : WildlifeRules.Facing(creature.Hunter.Member.Yaw);
        float baseYaw = MathF.Atan2(awayDir.X, -awayDir.Y);

        for (int i = -CorneredFanHalfSteps; i <= CorneredFanHalfSteps; i++)
        {
            float yaw = baseYaw + (i * MathF.PI / 8f);
            Vector2 dir = new(MathF.Sin(yaw), -MathF.Cos(yaw));
            if (MeasureFleeClearance(creature, space, probeOrigin, feetY, dir, radius, CorneredRoomMetres + 0.25f) >= CorneredRoomMetres)
                return false;
        }

        return true;
    }

    private Vector2 SteerFleeWaypoint(Creature creature, Vector2 threatPos)
    {
        CreatureSpace space = SpaceOf(creature);
        float radius = CapsuleOf(creature).Shape.Radius;
        float feetY = StandingAt(creature);
        Vector3 probeOrigin = space.ToLocal(creature.Position.X, feetY + FleeProbeHeightMetres, creature.Position.Y);
        Vector2 away = creature.Position - threatPos;
        float threatDist = away.Length();
        Vector2 awayDir = threatDist > 1e-4f ? away / threatDist : WildlifeRules.Facing(creature.Hunter.Member.Yaw);
        float baseYaw = MathF.Atan2(awayDir.X, -awayDir.Y);

        float bestScore = float.NegativeInfinity;
        Vector2 bestDir = awayDir;
        for (int i = 0; i < FleeSteerBearings; i++)
        {
            int stepIndex = (i + 1) / 2;
            float sign = (i % 2 == 0) ? 1f : -1f;
            float yaw = baseYaw + (sign * stepIndex * MathF.Tau / FleeSteerBearings);
            Vector2 dir = new(MathF.Sin(yaw), -MathF.Cos(yaw));
            float room = MeasureFleeClearance(creature, space, probeOrigin, feetY, dir, radius, FleeProbeMetres);
            Vector2 nextPos = creature.Position + (dir * MathF.Min(room, FleeProbeMetres));
            float opening = Vector2.Distance(nextPos, threatPos) - threatDist;
            float score = (Vector2.Dot(dir, awayDir) * 1.2f)
                + (room / FleeProbeMetres * 1.4f)
                + (opening * 0.45f)
                - (room < radius + 0.4f ? 3.0f : 0f);
            if (score > bestScore + 1e-4f)
            {
                bestScore = score;
                bestDir = dir;
            }
        }

        return creature.Position + (bestDir * FleeWaypointLeadMetres);
    }

    /// <summary>
    /// Updates <see cref="CreatureSight"/>, claims <see cref="MeleeCircle"/> turns, prepares every awake creature's
    /// <see cref="CreatureMoment"/>, and steps <see cref="Minds"/> so each creature's <see cref="ChoosingMind{T}"/>
    /// decides its tactical act for this update (#13246).
    /// </summary>
    private void DecideMinds(
        CreatureSpace? here,
        Vector3 playerWorld,
        Vector3 playerFeet,
        bool playerCanBeHit,
        HashSet<int> seeing,
        HashSet<int> alerted,
        double elapsedSeconds)
    {
        UpdateEstimatedPlayerVelocity(playerFeet, elapsedSeconds);
        stepQuarries.Clear();

        float dt = (float)Math.Max(0d, elapsedSeconds);
        bool passiveHere = IsSpacePassive(here);
        double nowSeconds = actors.Started ? actors.Roster.Now : 0d;
        PrunePackLosses(nowSeconds);

        foreach (Creature creature in about)
        {
            if (!creature.Awake || creature.HealthLeft <= 0 || Frozen(creature)) continue;
            Hunter hunter = creature.Hunter;
            Quarry quarry = QuarryOf(creature, playerWorld, playerCanBeHit, seeing, alerted);
            stepQuarries[creature.Id] = quarry;

            bool rooted = Rooted(creature);
            bool crawls = Crawls(creature);
            bool passive = IsSpacePassive(creature.Space);

            bool staggered = Fighting?.IsCreatureStaggered(creature.Id, creature.Who) == true;
            if (!rooted && Fighting is not null && creature.Foe is null && creature.Space == here)
                Fighting.NoticeThreat(creature.Id, playerFeet, player.AimForward, Feet(creature), quarry.Clear, creature.Who);

            bool hasPressureTurn = true;
            if (!rooted && quarry.CanBeHit && Fighting is not null && creature.Foe is null)
            {
                int otherBiting = 0;
                for (int b = 0; b < about.Count; b++)
                {
                    Creature other = about[b];
                    if (other.Id != creature.Id && other.Awake && other.Foe is null && other.Hunter.BiteSeconds > 0)
                        otherBiting++;
                }

                if (otherBiting > 0 && !Fighting.HasCreatureTurn(
                    creature.Id,
                    MathF.Max(MinPressureLeadSeconds, (float)ClipSeconds(hunter, WildlifeClipRole.Bite)),
                    otherBiting,
                    actorId: creature.Who))
                {
                    hasPressureTurn = false;
                }
            }

            if (creature.Mind is not CreatureMind mind) continue;

            // Step and evaluate living creature's Courage heart (#13266). Steadfast kinds skip this completely.
            bool safeToRest = false;
            Vector2 fleeThreatPos = new(quarry.At.X, quarry.At.Z);
            if (mind.HasCourage && !passive && !rooted)
            {
                (bool isSafe, Vector2 threatPos, float threatDist) = AssessSafetyAndThreat(creature, mind, in quarry, here, passive, seeing);
                safeToRest = isSafe;
                fleeThreatPos = threatPos;
                bool lookDue = mind.StepCourage(dt, isSafe);
                if (lookDue)
                {
                    LooksRoundForPackLosses(creature);
                    Heart wasHeart = mind.Heart;
                    Worth heartWorth = ComputeHeartWorth(creature, mind, in quarry, here, passive, playerCanBeHit, seeing, nowSeconds);
                    if (mind.LookHeart(in heartWorth))
                    {
                        if (mind.Heart == Heart.Broken)
                        {
                            HunterRules.CancelBite(hunter);
                            hunter.ThreatSeconds = 0d;
                            meleeWaiting.Remove(creature.Id);
                            stepMeleeTurns.Remove(creature.Id);
                            Fighting?.ReleaseMeleeSlot(creature.Id);
                            mind.FleeFrom = threatPos;
                            mind.ResetFleeProgress();
                            NotifyPackLoss(creature, Loss.Ran);
                            lastEvent = $"{creature.Kind.Name} {creature.Id} lost heart and flees";
                        }
                        else if (wasHeart == Heart.Broken && mind.Heart == Heart.Steady)
                        {
                            mind.FleeFrom = null;
                            mind.ResetFleeProgress();
                            packLosses.RemoveAll(ev => ev.Who == creature.Who && ev.Kind == Loss.Ran);
                            lastEvent = $"{creature.Kind.Name} {creature.Id} found its heart again";
                        }
                        else if (mind.Heart == Heart.Wavering)
                        {
                            lastEvent = $"{creature.Kind.Name} {creature.Id} wavers";
                        }
                    }
                }

                if (mind.Heart == Heart.Broken)
                {
                    if (!isSafe)
                    {
                        mind.FleeFrom = threatPos;
                        if (IsCornered(creature, mind, threatPos, threatDist, dt))
                        {
                            mind.StandCornered();
                            packLosses.RemoveAll(ev => ev.Who == creature.Who && ev.Kind == Loss.Ran);
                            lastEvent = $"{creature.Kind.Name} {creature.Id} is cornered and fights on";
                        }
                    }
                    else
                    {
                        mind.ResetFleeProgress();
                        string? formerFoeName = creature.Foe?.Kind.Name;
                        if (creature.Foe is not null)
                        {
                            TurnTo(creature, null);
                            mind.ResetQuarry();
                        }
                        if (mind.Courage!.Broke > mind.Courage.Values.Returns && !mind.RecordedFinalFlightFear)
                        {
                            mind.RecordedFinalFlightFear = true;
                            string fearTarget = formerFoeName ?? CreatureFeelings.PlayerThreat;
                            feelings.RecordFear(ActorNameForInspector(creature.Who), fearTarget, "barely escaped", FinalEscapeFear, FinalEscapeFearSeconds, nowSeconds);
                        }
                    }
                }
                else
                {
                    mind.ResetFleeProgress();
                }
            }

            double distance = CreatureSimulation.PlanarDistance(creature.Position, quarry.At);
            double sightRange = creature.Kind.Tuning.SightRange * quarry.SightScale;
            double wakeRange = creature.Kind.Tuning.WakeRange * WakeShare(hunter, creature, quarry.At);
            bool inSightRange = quarry.Sensed && distance <= sightRange;
            bool resting = creature.Behavior.State == CreatureState.Resting;
            bool inWakeRange = !resting || (inSightRange && distance <= Math.Min(wakeRange, sightRange));
            bool wasCalm = creature.Behavior.State is CreatureState.Idle or CreatureState.Resting;
            bool searchingActive = !passive && !rooted && mind.Heart != Heart.Broken && (
                (creature.Behavior.State is CreatureState.Alert or CreatureState.Pursuing or CreatureState.Attacking
                    && !inSightRange && creature.Kind.Tuning.SearchTicks > 0)
                || (creature.Behavior.State == CreatureState.Searching && step < creature.Behavior.SearchUntilTick));

            // Reaction-delayed body observation: only updates while the creature has a clear line to its quarry.
            if (!rooted && inSightRange && inWakeRange && mind.Heart != Heart.Broken)
            {
                QuarryBody body = ObserveQuarryBody(creature, quarry);
                mind.ObserveQuarry(in body, quarry.Clear, dt);
            }
            else if (wasCalm && !inSightRange && !searchingActive)
            {
                mind.ClearSight();
                mind.ResetBackOff();
            }

            bool hasDedicatedDisplay = hunter.Kind.Hunt!.Display is not null;
            bool displayActive = mind.Heart != Heart.Broken && hunter.ThreatSeconds > 0 && (hasDedicatedDisplay || distance > creature.Kind.ReachMetres);
            bool passiveStroll = passive && creature.Stroll?.Goal is not null;
            bool offFloor = hunter.Member.Lift > 0 && !hunter.Floats;
            bool crawlerCanBite = !crawls || CrawlerBites(creature);
            bool crawlerCanDrop = crawls && CrawlerCanDrop(creature, quarry.At);
            Vector2 quarryGround = new(quarry.At.X, quarry.At.Z);
            Vector2? packFlankTarget = !rooted && !crawls && !hunter.FlankBlocked && hunter.Kind.Hunt.Pack is { } pack
                ? HunterRules.Flank(creature.Position, quarryGround, hunter.Side, pack)
                : null;
            bool hasPackFlank = packFlankTarget is not null;
            Vector2? ringTarget = !rooted && !crawls && !hunter.RingBlocked && hunter.Side != 0
                ? RingTarget(creature, quarryGround)
                : null;
            bool hasRingPlace = ringTarget is not null;
            bool guardRoundAvailable = !rooted && !crawls && !hunter.Kind.Hunt.Tends && !hunter.Floats
                && (mind.Profile.Agile || mind.Profile.IsConstruct)
                && distance <= creature.Kind.ReachMetres * GuardRoundRangeMultiplier;

            // Wavering beasts hesitate longer between strikes (mirrors Crossroads.Ring.Fighter.ShiesFor).
            BehaviorTuning effectiveTuning = mind.Heart == Heart.Wavering
                ? creature.Kind.Tuning with { AttackCooldownTicks = (long)Math.Ceiling(creature.Kind.Tuning.AttackCooldownTicks * WaveringCooldownFactor) }
                : creature.Kind.Tuning;

            string? displayReason = creature.Ring is not null ? "ringing its crest to call ruin hunters"
                : creature.Puff is not null ? "puffing spore cloud"
                : creature.Raising ? "raising crescent to drink player's lantern"
                : null;
            string? errandReason = creature.Errand is Errand err ? DescribeErrand(err.Why)
                : passiveStroll ? "wandering in passive arena"
                : rooted && creature.Fixture is { Phase: not FixturePhase.Resting } fx ? $"fixture {fx.Phase.ToString().ToLowerInvariant()}"
                : null;

            CreatureMoment moment = new(
                Resting: resting,
                Rests: creature.Kind.Tuning.Rests,
                WasCalm: wasCalm,
                Passive: passive || passiveHere && creature.Space == here,
                QuarrySensed: inSightRange,
                InWakeRange: inWakeRange,
                ClearLine: quarry.Clear,
                CanBeHit: quarry.CanBeHit,
                InReach: distance <= creature.Kind.ReachMetres,
                CooledDown: creature.Behavior.CooledDown(step, effectiveTuning),
                HasPressureTurn: hasPressureTurn,
                MeleeWaiting: meleeWaiting.Contains(creature.Id),
                Staggered: staggered,
                Biting: hunter.BiteSeconds > 0,
                OffFloor: offFloor,
                HasDedicatedDisplay: hasDedicatedDisplay,
                DisplayActive: displayActive,
                Threatened: hunter.Threatened,
                SearchingActive: searchingActive,
                HasErrand: creature.Errand is not null || passiveStroll,
                IsTender: hunter.Kind.Hunt.Tends,
                IsRooted: rooted,
                FixtureActive: rooted && creature.Fixture is { Phase: not FixturePhase.Resting },
                IsFogFoe: hunter.Floats,
                CrawlerCanBite: crawlerCanBite,
                CrawlerCanDrop: crawlerCanDrop,
                HasPackFlank: hasPackFlank,
                HasRingPlace: hasRingPlace,
                Agile: mind.Profile.Agile,
                IsConstruct: mind.Profile.IsConstruct,
                GuardRoundAvailable: guardRoundAvailable,
                Distance: (float)distance,
                Reach: (float)creature.Kind.ReachMetres,
                BackOffCount: mind.BackOffCount,
                Seen: mind.Sight.Seen,
                ErrandReason: errandReason,
                DisplayReason: displayReason,
                Heart: mind.Heart,
                SafeToRest: safeToRest);

            // Flee's Wish carries Way.From QuarryFeet and ignores WaypointFeet; Route performs the 16-bearing flee scan once for movement.
            Vector2? plannedWaypoint = mind.Heart == Heart.Broken && !safeToRest
                ? null
                : stepMeleeTurns.TryGetValue(creature.Id, out RustyWorlds.Walking.MeleeTurn plannedTurn)
                    && plannedTurn.Kind == RustyWorlds.Walking.MeleeTurnKind.Wait
                    ? new Vector2(plannedTurn.Point.X, plannedTurn.Point.Z)
                    : packFlankTarget
                        ?? ringTarget
                        ?? (guardRoundAvailable && mind.Sight.Seen.Guarding ? GuardRoundWaypoint(creature, quarryGround) : creature.Waypoint);
            Vector3? waypointFeet = plannedWaypoint is Vector2 wp
                ? new Vector3(wp.X, StandingAt(creature), wp.Y)
                : null;
            CreatureWishContext wishCtx = new(
                QuarryActor: creature.Foe?.Who ?? actors.Player,
                QuarryFeet: mind.Heart == Heart.Broken ? new Vector3(fleeThreatPos.X, StandingAt(creature), fleeThreatPos.Y) : quarry.At,
                WaypointFeet: waypointFeet,
                LastSeenFeet: creature.LastSeen,
                ErrandWhy: creature.Errand?.Why);

            mind.Prepare(in moment, in wishCtx);
        }

        if (actors.Started)
        {
            EnsureMinds().Step(dt);
            foreach (Creature creature in about)
            {
                if (creature.Awake && !creature.Hunter.Record.Passing && creature.Mind is CreatureMind mind && mind.ConsumePersistenceChange())
                    actors.Changed();
            }
        }
    }

    private void UpdateEstimatedPlayerVelocity(Vector3 playerFeet, double elapsedSeconds)
    {
        if (hasLastPlayerFeet && elapsedSeconds > 1e-4d)
        {
            Vector2 delta = new(playerFeet.X - lastPlayerWorldFeet.X, playerFeet.Z - lastPlayerWorldFeet.Z);
            estimatedPlayerVelocity = delta / (float)elapsedSeconds;
        }
        else if (!hasLastPlayerFeet)
        {
            estimatedPlayerVelocity = Vector2.Zero;
        }

        lastPlayerWorldFeet = playerFeet;
        hasLastPlayerFeet = true;
    }

    private QuarryBody ObserveQuarryBody(Creature creature, in Quarry quarry)
    {
        if (creature.Foe is Creature foe)
        {
            WildlifeMember foeMember = foe.Hunter.Member;
            QuarryArm foeArm = foe.Hunter.BiteSeconds > 0 ? QuarryArm.WindingUp
                : foe.Hunter.HurtSeconds > 0 ? QuarryArm.Open
                : QuarryArm.Still;
            QuarryFeet foeFeet = CreatureSight.ClassifyFeet(creature.Position, foe.Position, foeMember.Velocity);
            bool foeAway = CreatureSight.IsTurnedAway(creature.Position, foe.Position, WildlifeRules.Facing(foeMember.Yaw));
            return new QuarryBody(Guarding: false, foeArm, foeFeet, foeAway);
        }

        bool guarding = Fighting is not null && Fighting.PlayerGuard.IsUp;
        Doing? playerDoing = Fighting?.PlayerDoing;
        QuarryArm arm = playerDoing is null ? QuarryArm.Still
            : playerDoing.IsOpen || playerDoing.Is is DoingIs.Recovery or DoingIs.Flinch or DoingIs.Stagger ? QuarryArm.Open
            : playerDoing.Is is DoingIs.Warning or DoingIs.Committed or DoingIs.Strike ? QuarryArm.WindingUp
            : QuarryArm.Still;
        Vector2 playerVel = new(player.Velocity.X, player.Velocity.Z);
        if (playerVel.LengthSquared() < 1e-4f) playerVel = estimatedPlayerVelocity;
        Vector2 quarryPos = new(quarry.At.X, quarry.At.Z);
        QuarryFeet feet = CreatureSight.ClassifyFeet(creature.Position, quarryPos, playerVel);
        Vector2 playerFwd = new(player.AimForward.X, player.AimForward.Z);
        bool away = CreatureSight.IsTurnedAway(creature.Position, quarryPos, playerFwd);
        return new QuarryBody(guarding, arm, feet, away);
    }

    private bool CrawlerCanDrop(Creature creature, Vector3 quarryAt)
    {
        if (creature.Crawler is not Crawler crawler || creature.Hunter.Kind.Hunt!.Crawls is not WildlifeCrawling crawling)
            return false;
        double planar = CreatureSimulation.PlanarDistance(creature.Position, quarryAt);
        return crawler.Phase == CrawlPhase.Clinging
            && crawler.Hold == CrawlHold.Ceiling
            && crawler.RetreatLeft <= 0
            && planar <= crawling.DropMetres;
    }

    private Vector2? RingTarget(Creature creature, Vector2 quarryGround)
    {
        Hunter hunter = creature.Hunter;
        Creature? first = about.Find(other => other.Awake && other.Space == creature.Space && other.Hunter.Side == 0 && other.Foe == creature.Foe && other.Hunter.Record.Key == hunter.Record.Key);
        if (first is null) return null;
        Vector2 middle = creature.Foe?.Hunter.Member.Position ?? quarryGround;
        if (HunterRules.Ring(creature.Position, middle, first.Position, hunter.Side, hunter.Kind.Hunt!.Pack, creature.Kind.HaltDistanceMetres) is not Vector2 place)
            return null;
        if (creature.Foe is Creature foe)
            place += Vector2.Normalize(place - middle) * ExtentOf(foe, place - middle);
        return place;
    }

    /// <summary>Computes a step-back waypoint away from the quarry when <see cref="CreatureAct.StepBack"/> is chosen (#13246).</summary>
    private static Vector2 StepBackWaypoint(Creature creature, Vector2 quarryGround)
    {
        Vector2 away = creature.Position - quarryGround;
        Vector2 dir = away.LengthSquared() > 1e-6f ? Vector2.Normalize(away) : Vector2.UnitX;
        return creature.Position + (dir * StepBackDistanceMetres);
    }

    /// <summary>Computes a lateral strafe waypoint to circle around a guarding quarry when <see cref="CreatureAct.Flank"/> is chosen (#13246).</summary>
    private static Vector2 GuardRoundWaypoint(Creature creature, Vector2 quarryGround)
    {
        Vector2 toQuarry = quarryGround - creature.Position;
        if (toQuarry.LengthSquared() < 1e-6f) return creature.Position;
        Vector2 forward = Vector2.Normalize(toQuarry);
        float sign = creature.Hunter.Side < 0 || (creature.Hunter.Side == 0 && (creature.Id & 1) == 1) ? -1f : 1f;
        Vector2 lateral = new(-forward.Y * sign, forward.X * sign);
        return creature.Position + (lateral * GuardRoundDistanceMetres);
    }

    private static string DescribeErrand(string why) => why switch
    {
        "door" => "going to doorway to seal it",
        "sealing" => "growing membrane seal across doorway",
        "retreat" => "retreating after tender act",
        "flee" => "fleeing after puffing spores",
        "guard" => "returning to guard its parent",
        CircleErrand => "circling off in the mist",
        LoopErrand => "looping round quarry in the mist",
        GnawErrand => "gnawing the player's guideline",
        HoldErrand => "waiting in mist ambush",
        _ => $"on errand ({why})",
    };

    private void SenseForMind(ActorId who, Actor actor, List<Seen> others)
    {
        if (!actor.TryGet(out Creature? creature) || !creature.Awake || creature.HealthLeft <= 0) return;
        if (!stepQuarries.TryGetValue(creature.Id, out Quarry quarry) || !quarry.Sensed) return;
        ActorId target = creature.Foe?.Who ?? actors.Player;
        others.Add(new Seen(target, quarry.At, quarry.Clear, Attitude.Hostile, Fate.Alive));
    }

    private void CarryMindWish(ActorId who, Actor actor, in Wish wish, float seconds)
    {
        if (!actor.TryGet(out Creature? creature) || !creature.Awake || creature.HealthLeft <= 0 || Frozen(creature)) return;
        if (creature.Mind is not CreatureMind mind) return;

        CreatureAct previousAct = creature.ChosenAct;
        CreatureAct chosen = mind.ChosenAct;

        if (chosen == CreatureAct.StepBack && previousAct != CreatureAct.StepBack && mind.Heart == Heart.Steady)
            mind.NoteBackedOff();

        creature.ChosenAct = chosen;
        creature.LastWish = wish;

        // Rooted fixtures still own their Alert/Idle state via TendFixture.
        if (Rooted(creature)) return;

        CreatureState? forced = ForcedState(creature) ?? ErrandState(creature);
        if (forced is CreatureState held)
        {
            creature.Behavior = creature.Behavior with { State = held };
            return;
        }

        double distance = stepQuarries.TryGetValue(creature.Id, out Quarry q)
            ? CreatureSimulation.PlanarDistance(creature.Position, q.At)
            : double.PositiveInfinity;
        BehaviorTuning tuning = creature.Kind.Tuning;

        creature.Behavior = chosen switch
        {
            CreatureAct.Flee => creature.Behavior with { State = CreatureState.Fleeing, SearchUntilTick = -1 },
            CreatureAct.Rest => creature.Behavior with { State = CreatureState.Resting, SearchUntilTick = -1 },
            CreatureAct.Idle => creature.Behavior with { State = CreatureState.Idle, SearchUntilTick = -1 },
            CreatureAct.Search => creature.Behavior.State == CreatureState.Searching
                ? creature.Behavior
                : creature.Behavior with { State = CreatureState.Searching, SearchUntilTick = step + tuning.SearchTicks },
            CreatureAct.Tend => creature.Behavior with { State = CreatureState.Searching },
            _ when creature.Behavior.State == CreatureState.Resting =>
                creature.Behavior with { State = CreatureState.Alert, SearchUntilTick = -1 },
            CreatureAct.Display => creature.Behavior.State == CreatureState.Idle
                ? creature.Behavior with { State = CreatureState.Alert, SearchUntilTick = -1 }
                : distance <= tuning.AttackRange
                    ? creature.Behavior with { State = CreatureState.Attacking, SearchUntilTick = -1 }
                    : creature.Behavior with { State = CreatureState.Pursuing, SearchUntilTick = -1 },
            CreatureAct.Strike => creature.Behavior with { State = CreatureState.Attacking, SearchUntilTick = -1 },
            CreatureAct.Pursue or CreatureAct.HoldRing when distance <= tuning.AttackRange =>
                creature.Behavior with { State = CreatureState.Attacking, SearchUntilTick = -1 },
            CreatureAct.Flank when distance <= tuning.AttackRange && !mind.Sight.Seen.Guarding =>
                creature.Behavior with { State = CreatureState.Attacking, SearchUntilTick = -1 },
            _ => creature.Behavior with { State = CreatureState.Pursuing, SearchUntilTick = -1 },
        };
    }

    /// <summary>
    /// Executes physical movement and strike launch for one creature whose tactical state and final waypoint were
    /// resolved from <see cref="ChoosingMind{T}"/> before moving (#13246, R13246-1).
    /// </summary>
    private static CreatureStrike? StepMindDrivenCreature(
        Creature creature,
        in Quarry quarry,
        bool canStrikeQuarry,
        bool isMeleeWaiting,
        ProductStep time,
        Vector2 waypoint,
        Func<Creature, Vector2, double, double, Vector2> move)
    {
        CreatureKind kind = creature.Kind;
        double distance = CreatureSimulation.PlanarDistance(creature.Position, quarry.At);
        double travel = 0d;

        if (creature.Behavior.State is CreatureState.Pursuing or CreatureState.Attacking)
        {
            if (creature.ChosenAct == CreatureAct.Display && ForcedState(creature) is null)
            {
                travel = 0d;
            }
            else
            {
                Vector2 quarryGround = new(quarry.At.X, quarry.At.Z);
                bool manoeuvringInClose = creature.ChosenAct == CreatureAct.StepBack
                    || (creature.ChosenAct == CreatureAct.Flank
                        && distance <= kind.HaltDistanceMetres
                        && (creature.Mind?.Sight.Seen.Guarding == true
                            || Vector2.Distance(waypoint, quarryGround) >= kind.HaltDistanceMetres - FlankRingHaltToleranceMetres))
                    || (isMeleeWaiting
                        && Vector2.Distance(waypoint, quarryGround) > Math.Max(distance, kind.HaltDistanceMetres));
                if (manoeuvringInClose)
                {
                    Vector2 offset = waypoint - creature.Position;
                    double leg = offset.Length();
                    double pace = creature.ChosenAct == CreatureAct.StepBack
                        && creature.Mind?.Heart == Heart.Wavering
                        && creature.Mind.Sight.Seen.Arm != QuarryArm.WindingUp
                        ? kind.PursueSpeedMetresPerSecond * WaveringStepBackPaceShare
                        : kind.PursueSpeedMetresPerSecond;
                    travel = Math.Min(pace * time.ElapsedSeconds, leg);
                }
                else if (distance > kind.HaltDistanceMetres)
                {
                    Vector2 offset = waypoint - creature.Position;
                    double leg = offset.Length();
                    travel = Math.Min(Math.Min(kind.PursueSpeedMetresPerSecond * time.ElapsedSeconds, distance - kind.HaltDistanceMetres), leg);
                }
            }
        }
        else if (creature.Behavior.State == CreatureState.Fleeing)
        {
            Vector2 offset = waypoint - creature.Position;
            double leg = offset.Length();
            travel = Math.Min(kind.PursueSpeedMetresPerSecond * time.ElapsedSeconds, leg);
        }
        else if (creature.Behavior.State == CreatureState.Searching)
        {
            Vector2 offset = waypoint - creature.Position;
            double leg = offset.Length();
            travel = Math.Min(kind.PursueSpeedMetresPerSecond * CreatureSimulation.SearchPaceShare * time.ElapsedSeconds, leg);
        }

        if (time.ElapsedSeconds > 0d)
            creature.Position = move(creature, waypoint, travel, time.ElapsedSeconds);

        if (creature.Behavior.State == CreatureState.Fleeing || creature.ChosenAct == CreatureAct.Flee)
            return null;

        distance = CreatureSimulation.PlanarDistance(creature.Position, quarry.At);
        bool wantsStrike = creature.ChosenAct == CreatureAct.Strike || ForcedState(creature) == CreatureState.Attacking;
        BehaviorTuning strikeTuning = creature.Mind?.Heart == Heart.Wavering
            ? kind.Tuning with { AttackCooldownTicks = (long)Math.Ceiling(kind.Tuning.AttackCooldownTicks * WaveringCooldownFactor) }
            : kind.Tuning;
        if (!wantsStrike
            || !canStrikeQuarry
            || !quarry.Sensed
            || !creature.Behavior.CanAttack(time.Step, strikeTuning)
            || distance > kind.ReachMetres)
        {
            return null;
        }

        creature.Behavior = creature.Behavior.AfterAttack(time.Step);
        return new CreatureStrike(creature.Id, kind.Attack);
    }

    /// <summary>Adapter bridging <see cref="CreatureModule"/> into RustyWorlds' <see cref="Minds"/> loop (#13246).</summary>
    private sealed class MindRulesAdapter(CreatureModule owner) : IMindRules
    {
        public void Sense(ActorId who, Actor actor, List<Seen> others) => owner.SenseForMind(who, actor, others);
        public void Carry(ActorId who, Actor actor, in Wish wish, float seconds) => owner.CarryMindWish(who, actor, in wish, seconds);
    }

    // ---------------------------------------------------------------- Developer Tools Inspector / Explain (#13246)

    /// <summary>Contributes live creature choice, quarry, sight, reaction-delay, and dice diagnostics to <see cref="Inspector"/>.</summary>
    public void Explain(Inspected of)
    {
        ArgumentNullException.ThrowIfNull(of);
        if (of.Actor?.TryGet(out Creature? creature) != true || creature is null) return;
        creature.Mind?.ExplainDetails(of, creature, lastSeeing.Contains(creature.Id), lastAlerted.Contains(creature.Id));
    }

    /// <summary>Creates a shared <see cref="Inspector"/> covering creatures, wildlife, and any extra explainers.</summary>
    internal Inspector CreateInspector(
        Func<ActorId, string>? nameOf = null,
        Func<double, string>? formatTime = null,
        IReadOnlyList<IExplains>? extraExplainers = null,
        RustyWorlds.Places.Locations? locations = null)
    {
        List<IExplains> explainers = [this, feelings];
        if (Wildlife is IExplains wildlifeExplains) explainers.Add(wildlifeExplains);
        if (Minds is Minds liveMinds) explainers.Add(liveMinds);
        if (extraExplainers is not null) explainers.AddRange(extraExplainers);
        return new Inspector(
            actors.Roster,
            actors.Ledger,
            nameOf ?? ActorNameForInspector,
            formatTime ?? (static s => string.Create(CultureInfo.InvariantCulture, $"{s:0.0}s")),
            () => actors.Player,
            explainers)
        {
            Locations = locations ?? actors.WorldLocations?.Authority,
        };
    }

    /// <summary>Human-readable actor name used by <see cref="Inspector"/> and <see cref="Minds.Follow"/>.</summary>
    internal string ActorNameForInspector(ActorId who)
    {
        if (who == actors.Player) return "player";
        if (about.Find(c => c.Who == who) is Creature creature)
            return $"{creature.Kind.Name}#{creature.Id}";
        if (actors.Roster.TryGet(who, out Actor? actor) && actor.TryGet(out WildlifeMember? member))
            return $"herd:{member.Name}";
        return actors.Ledger.OriginOf(who).Name;
    }

    /// <summary>Follows (or stops following) a creature's <see cref="Minds"/> decisions for Developer Tools <c>Explain</c> (#13246).</summary>
    internal bool FollowForExplain(int? creatureId)
    {
        followedCreatureId = creatureId;
        if (Minds is not Minds liveMinds) return false;
        if (creatureId is not int id || !TryGet(id, out Creature? creature))
        {
            liveMinds.Follow(null);
            return false;
        }

        liveMinds.Follow(creature.Who, ActorNameForInspector);
        return true;
    }

    /// <summary>Resolves an awake creature for <see cref="ObserverCamera"/> follow mode (<c>creature:&lt;id&gt;</c>, <c>#&lt;id&gt;</c>, <c>nearest-creature</c>, or kind substring).</summary>
    internal ObserverFollowTarget? FindFollowTarget(string query)
    {
        if (!started || string.IsNullOrWhiteSpace(query)) return null;
        string trimmed = query.Trim();
        Creature? match = null;

        if (trimmed.Equals("nearest-creature", StringComparison.OrdinalIgnoreCase))
        {
            Vector3 at = player.WorldPosition;
            match = about.Where(c => c.Awake).MinBy(c => CreatureSimulation.PlanarDistance(c.Position, at));
        }
        else if (trimmed.StartsWith("creature:", StringComparison.OrdinalIgnoreCase)
            && int.TryParse(trimmed[9..], NumberStyles.Integer, CultureInfo.InvariantCulture, out int prefixedId))
        {
            match = about.Find(c => c.Awake && c.Id == prefixedId);
        }
        else if (trimmed.StartsWith('#')
            && int.TryParse(trimmed[1..], NumberStyles.Integer, CultureInfo.InvariantCulture, out int hashId))
        {
            match = about.Find(c => c.Awake && c.Id == hashId);
        }
        else if (int.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out int numericId))
        {
            match = about.Find(c => c.Awake && c.Id == numericId);
        }
        else
        {
            match = about.FirstOrDefault(c => c.Awake
                && ($"{c.Kind.Name}#{c.Id}".Equals(trimmed, StringComparison.OrdinalIgnoreCase)
                    || c.Kind.Name.Contains(trimmed, StringComparison.OrdinalIgnoreCase)));
        }

        if (match is null) return null;
        FollowForExplain(match.Id);
        Vector3 focus = Feet(match) + (Vector3.UnitY * MathF.Max(0.8f, (float)match.Hunter.Kind.Body.HeightMetres * 0.6f));
        return new ObserverFollowTarget($"creature:{match.Id}", $"{match.Kind.Name}#{match.Id}", focus);
    }

    /// <summary>Live <see cref="Inspector"/> explanation for <c>craft.creature.explain &lt;which&gt;</c> (#13246).</summary>
    internal string ExplainReadout(string which)
    {
        if (!started || !actors.Started) return "creatures: not started";
        string token = string.IsNullOrWhiteSpace(which) || which == "-" ? "selected" : which.Trim();
        ActorId? target = null;

        if (token.Equals("selected", StringComparison.OrdinalIgnoreCase))
        {
            var chosen = Selected();
            if (chosen.Creature is Creature sel) target = sel.Who;
            else if (chosen.Herd && SelectedHerd is HerdPick herdPick && Wildlife?.ActorIdOf(herdPick) is ActorId herdWho) target = herdWho;
            else return chosen.Why;
        }
        else if (token.Equals("followed", StringComparison.OrdinalIgnoreCase) && followedCreatureId is int fid && TryGet(fid, out Creature? followed))
        {
            target = followed.Who;
        }
        else if (token.StartsWith("creature:", StringComparison.OrdinalIgnoreCase)
            && int.TryParse(token[9..], NumberStyles.Integer, CultureInfo.InvariantCulture, out int cid)
            && TryGet(cid, out Creature? byPrefix))
        {
            target = byPrefix.Who;
        }
        else if (int.TryParse(token, NumberStyles.Integer, CultureInfo.InvariantCulture, out int id) && TryGet(id, out Creature? byId))
        {
            target = byId.Who;
        }
        else if (token.Equals(Inspector.Nearest, StringComparison.OrdinalIgnoreCase) || token.Equals("nearest", StringComparison.OrdinalIgnoreCase))
        {
            Vector3 at = player.WorldPosition;
            Creature? near = about.Where(c => c.Awake).MinBy(c => CreatureSimulation.PlanarDistance(c.Position, at));
            if (near is not null) target = near.Who;
            else if (Wildlife?.NearestActorId(at) is ActorId nearWildlife) target = nearWildlife;
        }
        else
        {
            Inspector quick = CreateInspector();
            target = quick.Find(token);
        }

        if (target is not ActorId who)
            return $"no creature matching '{which}' (selected, followed, nearest, <id>, creature:<id>, or actor name)";

        return CreateInspector().Of(who).ToString();
    }

    /// <summary>Live explanation of the currently followed creature for the Developer Tools Observe panel (#13246).</summary>
    internal string FollowedExplainReadout()
    {
        if (!started || !actors.Started || followedCreatureId is not int id || !TryGet(id, out Creature? creature))
            return string.Empty;
        return CreateInspector().Of(creature.Who).ToString();
    }

    /// <summary>Snapshot of awake creatures for <see cref="WanderingDeveloperPages"/> Observe rows (#13246).</summary>
    internal IReadOnlyList<DeveloperCreatureRow> DeveloperCreatureRows(string? followedObserverId)
    {
        if (!started) return [];
        List<DeveloperCreatureRow> rows = [];
        Vector3 playerWorld = player.WorldPosition;
        foreach (Creature creature in about.Where(c => c.Awake)
            .OrderBy(c => CreatureSimulation.PlanarDistance(c.Position, playerWorld))
            .Take(MaxDeveloperCreatureRows))
        {
            string obsId = $"creature:{creature.Id}";
            bool isFollowed = followedObserverId is not null
                && string.Equals(followedObserverId, obsId, StringComparison.OrdinalIgnoreCase);
            string summary = creature.Mind?.ShortSummary() ?? creature.Behavior.State.ToString();
            rows.Add(new DeveloperCreatureRow(
                creature.Id,
                $"{creature.Kind.Name}#{creature.Id} · {creature.Behavior.State} ({creature.HealthLeft}/{creature.MostHealth} hp)",
                summary,
                isFollowed));
        }

        return rows;
    }

    /// <summary>Multi-line summary of live creature minds for the Developer Tools Minds page (#13246).</summary>
    internal string DeveloperMindsSummary()
    {
        if (!started) return "Creatures: not started";
        int awakeCount = about.Count(c => c.Awake);
        StringBuilder sb = new();
        sb.AppendLine(string.Create(CultureInfo.InvariantCulture,
            $"Awake creatures: {awakeCount} · Followed: {(followedCreatureId is int fid ? $"creature:{fid}" : "none")}"));
        foreach (Creature creature in about.Where(c => c.Awake).Take(MaxMindsSummaryRows))
        {
            string why = creature.Mind?.Chooser.Why() ?? "not yet evaluated";
            string heartWhy = creature.Mind?.Courage is Courage c
                ? $" | heart={c.Is}{(c.FightsOn ? " (cornered)" : "")} [{c.Why() ?? "untested"}]"
                : " | heart=steadfast";
            sb.AppendLine(string.Create(CultureInfo.InvariantCulture,
                $"#{creature.Id} {creature.Kind.Name} [{creature.Mind?.Chooser.Chosen?.Name ?? "none"}] — {why}{heartWhy}"));
        }

        return sb.ToString().TrimEnd();
    }

    /// <summary>Live courage diagnostics for <c>craft.creature.courage &lt;which&gt;</c> (#13266).</summary>
    internal string CourageReadout(string which)
    {
        if (!started || !actors.Started) return "creatures: not started";
        string token = string.IsNullOrWhiteSpace(which) || which == "-" ? "selected" : which.Trim();
        if (token.Equals("all", StringComparison.OrdinalIgnoreCase))
        {
            Creature[] awake = [.. about.Where(c => c.Awake)];
            if (awake.Length == 0) return "no awake creatures";
            return string.Join(" | ", awake.Select(FormatCourageLine));
        }

        Creature? target = null;
        if (token.Equals("selected", StringComparison.OrdinalIgnoreCase))
        {
            var chosen = Selected();
            if (chosen.Creature is Creature sel) target = sel;
            else return chosen.Why;
        }
        else if (token.Equals("followed", StringComparison.OrdinalIgnoreCase) && followedCreatureId is int fid && TryGet(fid, out Creature? followed))
        {
            target = followed;
        }
        else if (token.Equals("nearest", StringComparison.OrdinalIgnoreCase))
        {
            Vector3 at = player.WorldPosition;
            target = about.Where(c => c.Awake).MinBy(c => CreatureSimulation.PlanarDistance(c.Position, at));
        }
        else if (token.StartsWith("creature:", StringComparison.OrdinalIgnoreCase)
            && int.TryParse(token[9..], NumberStyles.Integer, CultureInfo.InvariantCulture, out int cid)
            && TryGet(cid, out Creature? byPrefix))
        {
            target = byPrefix;
        }
        else if (int.TryParse(token, NumberStyles.Integer, CultureInfo.InvariantCulture, out int id) && TryGet(id, out Creature? byId))
        {
            target = byId;
        }

        return target is null
            ? $"no creature matching '{which}' (all, selected, followed, nearest, <id>, or creature:<id>)"
            : FormatCourageLine(target);
    }

    private string FormatCourageLine(Creature creature)
    {
        if (creature.Mind is not { Courage: Courage c } mind)
            return $"{creature.Kind.Name}#{creature.Id}: steadfast (never wavers)";
        double now = actors.Started ? actors.Roster.Now : 0d;
        string quarryKey = creature.Foe is Creature foe ? foe.Kind.Name : CreatureFeelings.PlayerThreat;
        string holder = ActorNameForInspector(creature.Who);
        float fear = feelings.FearToward(holder, quarryKey, now);
        SavedFearCause[] causes = feelings.CaptureCauses(holder, now);
        string fearNotes = causes.Length == 0 ? "" : $" ({string.Join(", ", causes.Select(static f => f.What))})";
        return string.Create(CultureInfo.InvariantCulture,
            $"{creature.Kind.Name}#{creature.Id}: heart={c.Is} for={c.For:0.00}s broke={c.Broke}/{c.Values.Returns} fightsOn={c.FightsOn} safe={c.Safe:0.0}s fell={c.Of(Loss.Fell)} ran={c.Of(Loss.Ran)} leader={c.Of(Loss.Leader)} pending={c.State.Coming.Count} fear={fear:0.0}{fearNotes} why=[{c.Why() ?? "untested"}]");
    }
}
