using System.Globalization;
using System.Numerics;
using CraftSurvive.Game.Modules.Content;
using CraftSurvive.Game.Modules.Debugging;
using CraftSurvive.Game.Modules.Player;
using CraftSurvive.Game.Modules.Terrain;
using CraftSurvive.Game.Modules.World;
using Rusty.Engine;
using TerrainVoxelAddress = CraftSurvive.Game.Modules.Terrain.VoxelAddress;

namespace CraftSurvive.Game.Modules.Combat;

/// <summary>
/// Owns physical musket ball and scatter-pellet flight, flintlock pan-delay launch synchronization,
/// aerodynamic drag and gravity drop, swept actor and voxel collision, material-aware cover penetration
/// (strictly honoring #11289 Ancient/Primary masonry unbreakability via <see cref="TerrainEditAdmission"/>),
/// <see cref="WorldFrame.Rebased"/> shifting, and <see cref="BallEffects"/> visual glints &amp; impacts (#12145).
/// </summary>
internal sealed class BallisticsModule : IProductModule, IDisposable
{
    private const float GoldenAngleRadians = 2.39996323f;
    private const float MinVelocityMetresPerSecond = 8.0f;
    private const float MaxFlightSeconds = 3.5f;
    private const float MaxStepSeconds = 0.10f;
    private const float AdsSpreadScale = 0.12f;
    private const float HipSpreadScale = 0.35f;
    private const float PenetrationExitOffsetMetres = 1.02f;
    private const float OverPenetrationMinPower = 3.0f;
    private const float OverPenetrationCost = 2.2f;
    private const float AdsMuzzleRightScale = 0.22f;
    private const float AdsMuzzleDownScale = 0.35f;

    private sealed class PendingFlintlockLaunch
    {
        internal required FirearmSpec Spec { get; init; }
        internal required WeaponDefinition Weapon { get; init; }
        internal required bool AimingDownSights { get; init; }
        internal required SpatialSession Session { get; init; }
        internal required bool IsOverworld { get; init; }
        internal float RemainingSeconds;
    }

    /// <summary>Shared discharge state across all pellets/segments of a single trigger pull (enforces Bystander rules, R12145-2).</summary>
    private sealed class ShotGroup
    {
        internal required object? DirectBystanderTarget { get; init; }
        internal readonly HashSet<object> Struck = new(ReferenceEqualityComparer.Instance);
    }

    private sealed class ActiveProjectile
    {
        internal required FirearmSpec Spec { get; init; }
        internal required WeaponDefinition Weapon { get; init; }
        internal required SpatialSession Session { get; init; }
        internal required bool IsOverworld { get; init; }
        internal required ShotGroup Group { get; init; }
        internal required float DamageScale { get; init; }
        internal required float InitialPower { get; init; }
        internal Vector3 WorldPos;
        internal Vector3 Velocity;
        internal Vector3 LastTrailLocal;
        internal float Force;
        internal float RemainingPower;
        internal float FlownMetres;
        internal float AgeSeconds;
        internal readonly HashSet<object> Struck = new(ReferenceEqualityComparer.Instance);
    }

    private readonly IEngineContext engine;
    private readonly PlayerController player;
    private readonly TerrainWorld terrain;
    private readonly PlayerStrike strike;
    private readonly WorldFrame frame;
    private readonly BallEffects effects;
    private readonly List<PendingFlintlockLaunch> pendingLaunches = [];
    private readonly List<ActiveProjectile> projectiles = [];
    private readonly List<StrikeTarget> targetBuffer = [];

    private ulong shotSequence;
    private bool disposed;

    /// <summary>Whether any flintlock pan launch or musket ball / scatter pellet is currently in flight (for <see cref="World.ExpeditionAutosave"/>).</summary>
    internal bool HasActiveShots => pendingLaunches.Count > 0 || projectiles.Count > 0;

    internal BallisticsModule(
        IEngineContext engine,
        PlayerController player,
        TerrainWorld terrain,
        PlayerStrike strike,
        WorldFrame frame)
    {
        this.engine = engine ?? throw new ArgumentNullException(nameof(engine));
        this.player = player ?? throw new ArgumentNullException(nameof(player));
        this.terrain = terrain ?? throw new ArgumentNullException(nameof(terrain));
        this.strike = strike ?? throw new ArgumentNullException(nameof(strike));
        this.frame = frame ?? throw new ArgumentNullException(nameof(frame));
        effects = new BallEffects(engine);
        this.frame.Rebased += OnRebased;
    }

    /// <summary>Callback invoked whenever a flying ball or pellet hits or kills an actor.</summary>
    internal Action<StrikeResult>? OnActorStruck { get; set; }

    /// <summary>Optional test/diagnostic hook invoked on every resolved surface/voxel impact.</summary>
    internal Action<BallImpact>? OnSurfaceImpact { get; set; }

    internal int ActiveProjectileCount => projectiles.Count;
    internal int PendingFlintlockCount => pendingLaunches.Count;
    internal long ShotsLaunched { get; private set; }
    internal long ProjectilesLaunched { get; private set; }
    internal long ActorHits { get; private set; }
    internal long SurfaceImpacts { get; private set; }
    internal long Penetrations { get; private set; }
    internal long VoxelsChipped { get; private set; }
    internal BallImpact? LastImpact { get; private set; }
    internal int GlintsEmitted => effects.GlintsEmitted;
    internal int ImpactsEmitted => effects.ImpactsEmitted;

    public void Start()
    {
    }

    public void Restart()
    {
        pendingLaunches.Clear();
        projectiles.Clear();
        targetBuffer.Clear();
        LastImpact = null;
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        frame.Rebased -= OnRebased;
        pendingLaunches.Clear();
        projectiles.Clear();
        targetBuffer.Clear();
    }

    /// <summary>Cancels in-flight projectiles and pending flintlock discharges belonging to a closing separate session.</summary>
    internal void CancelSession(SpatialSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        pendingLaunches.RemoveAll(p => ReferenceEquals(p.Session, session));
        projectiles.RemoveAll(p => ReferenceEquals(p.Session, session));
    }

    /// <summary>
    /// Queues one player firearm discharge: flintlocks wait for their authentic pan ignition delay
    /// (~0.04 s, matching <see cref="PowderSmokeModule"/>) and launch along live aim; percussion arms launch immediately.
    /// </summary>
    internal void QueuePlayerShot(FirearmSpec spec, WeaponDefinition weapon, bool aimingDownSights)
    {
        ArgumentNullException.ThrowIfNull(spec);
        ArgumentNullException.ThrowIfNull(weapon);

        SpatialSession session = player.Session;
        bool isOverworld = !player.InSeparateSpace;

        if (spec.IgnitionDelaySeconds > 0f)
        {
            pendingLaunches.Add(new PendingFlintlockLaunch
            {
                Spec = spec,
                Weapon = weapon,
                AimingDownSights = aimingDownSights,
                Session = session,
                IsOverworld = isOverworld,
                RemainingSeconds = spec.IgnitionDelaySeconds,
            });
            return;
        }

        LaunchFromPlayer(spec, weapon, aimingDownSights, session, isOverworld);
    }

    public void Update(ProductStep step)
    {
        if (disposed) return;
        float dt = (float)Math.Clamp(step.ElapsedSeconds, 0d, MaxStepSeconds);
        if (dt <= 0f) return;

        StepPendingFlintlocks(dt);
        StepProjectiles(dt);
    }

    internal string Readout() => string.Create(CultureInfo.InvariantCulture,
        $"active={projectiles.Count} pendingFlint={pendingLaunches.Count} shots={ShotsLaunched} balls={ProjectilesLaunched} actorHits={ActorHits} impacts={SurfaceImpacts} penetrations={Penetrations} chipped={VoxelsChipped} glints={effects.GlintsEmitted} last={(LastImpact is BallImpact li ? $"{li.Material}:chip={li.RemovedVoxels}:exit={li.ExitDistance:F1}" : "none")}");

    private void StepPendingFlintlocks(float dt)
    {
        for (int index = pendingLaunches.Count - 1; index >= 0; index--)
        {
            PendingFlintlockLaunch pending = pendingLaunches[index];
            pending.RemainingSeconds -= dt;
            if (pending.RemainingSeconds > 0f)
                continue;

            pendingLaunches.RemoveAt(index);
            if (!ReferenceEquals(pending.Session, player.Session))
                continue;

            LaunchFromPlayer(pending.Spec, pending.Weapon, pending.AimingDownSights, pending.Session, pending.IsOverworld);
        }
    }

    private void LaunchFromPlayer(FirearmSpec spec, WeaponDefinition weapon, bool aimingDownSights, SpatialSession session, bool isOverworld)
    {
        if (player.Vitals.IsDown)
            return;

        ShotsLaunched++;
        ulong seq = ++shotSequence;

        Vector3 eyeWorld = player.WorldEyePosition;
        Vector3 eyeLocal = isOverworld ? frame.ToLocal(eyeWorld) : eyeWorld;
        Vector3 aim = player.ResolveShotAim(player.AimForward);
        Vector3 forward = aim.LengthSquared() > 1e-6f ? Vector3.Normalize(aim) : -Vector3.UnitZ;
        Vector3 right = RightOf(forward);
        Vector3 up = Vector3.Normalize(Vector3.Cross(right, forward));

        // Visual muzzle point for the first glint segment (matches PowderSmokeModule's muzzle offset).
        Vector3 muzzleLocal = eyeLocal;
        if (PowderWeaponSpecs.TryGet(spec.WeaponId, out PowderWeaponSpec powder))
        {
            float rOff = powder.MuzzleRightMetres * (aimingDownSights ? AdsMuzzleRightScale : 1f);
            float dOff = powder.MuzzleDownMetres * (aimingDownSights ? AdsMuzzleDownScale : 1f);
            muzzleLocal = eyeLocal + (forward * powder.MuzzleForwardMetres) + (right * rOff) - (Vector3.UnitY * dOff);
        }

        // Honor shared StrikeRules at discharge:
        // 1. Holds priority (R12145-1): a seizing creature or shut bower membrane around the player receives the shot
        //    regardless of aim direction through shared StrikeRules.Choose and absorbs the discharge at point-blank range.
        // 2. Bystander protection (R12145-2): a protected bystander (townsperson) may ONLY be struck if the player's
        //    primary sightline aims directly at them with no wall and no non-bystander creature ahead of them.
        targetBuffer.Clear();
        StrikeReach dischargeReach = new(eyeWorld, forward, player.WorldFeetPosition);
        strike.GatherTargets(dischargeReach, targetBuffer);

        WeaponDefinition rangeWeapon = weapon with { ReachMetres = MathF.Max(weapon.ReachMetres, spec.MaxRangeMetres) };
        IReadOnlyList<StrikeTarget> orderedDischarge = ChooseAtDischarge(dischargeReach, rangeWeapon, session, isOverworld, targetBuffer);

        if (orderedDischarge.Count > 0 && orderedDischarge[0].Holds)
        {
            StrikeTarget holder = orderedDischarge[0];
            StrikeResult holdResult = strike.ApplyBallisticHit(holder, weapon, forward, damageScale: 1f);
            if (holdResult.Hits > 0)
                ActorHits += holdResult.Hits;
            OnActorStruck?.Invoke(holdResult);

            Vector3 holdLocal = isOverworld ? frame.ToLocal(holder.Point) : holder.Point;
            BallImpact holdHit = new(
                holdLocal,
                -forward,
                forward,
                BallImpactMaterial.Flesh,
                new Color(0.55f, 0.14f, 0.12f, 0.8f),
                Force: 1f,
                ExitDistance: 0f,
                RemovedVoxels: 0);
            LastImpact = holdHit;
            effects.EmitImpact(holdHit);
            targetBuffer.Clear();
            return;
        }

        object? directBystander = orderedDischarge.Count > 0 && orderedDischarge[0].Bystander
            ? orderedDischarge[0].What
            : null;
        targetBuffer.Clear();

        ShotGroup group = new() { DirectBystanderTarget = directBystander };
        int count = Math.Max(1, spec.PelletCount);
        float damageScale = count > 1 ? 1f / MathF.Sqrt(count) : 1f;
        float spreadRad = spec.PelletSpreadDegrees * (MathF.PI / 180f)
            * (count > 1 ? 1f : (aimingDownSights ? AdsSpreadScale : HipSpreadScale));

        for (int pellet = 0; pellet < count; pellet++)
        {
            // Keep the primary shot line exact when directly targeting a narrow bystander box (or ADS single-ball)
            // so aiming directly at a keeper reliably reaches their TownBlows attack roll.
            float pelletSpread = (pellet == 0 && directBystander is not null) ? 0f : spreadRad;
            Vector3 dir = PelletDirection(forward, right, up, pelletSpread, pellet, count, seq);
            projectiles.Add(new ActiveProjectile
            {
                Spec = spec,
                Weapon = weapon,
                Session = session,
                IsOverworld = isOverworld,
                Group = group,
                DamageScale = damageScale,
                InitialPower = spec.PenetrationPower,
                WorldPos = eyeWorld + (dir * 0.25f),
                Velocity = dir * spec.MuzzleVelocityMetresPerSecond,
                LastTrailLocal = muzzleLocal,
                Force = 1.0f,
                RemainingPower = spec.PenetrationPower,
                FlownMetres = 0.25f,
                AgeSeconds = 0f,
            });
            ProjectilesLaunched++;
        }
    }

    private void StepProjectiles(float dt)
    {
        for (int index = projectiles.Count - 1; index >= 0; index--)
        {
            ActiveProjectile ball = projectiles[index];
            if (!StepOneProjectile(ball, dt))
            {
                projectiles.RemoveAt(index);
            }
        }
    }

    private bool StepOneProjectile(ActiveProjectile ball, float dt)
    {
        ball.AgeSeconds += dt;
        if (ball.AgeSeconds > MaxFlightSeconds || ball.FlownMetres >= ball.Spec.MaxRangeMetres)
            return false;

        // Aerodynamic drag + gravity drop (exact physical musket-ball trajectory).
        float speedBefore = ball.Velocity.Length();
        if (speedBefore < MinVelocityMetresPerSecond)
            return false;

        float dragFactor = MathF.Exp(-ball.Spec.DragPerMetre * speedBefore * dt);
        Vector3 nextVel = (ball.Velocity * dragFactor) - (Vector3.UnitY * (ball.Spec.GravityMetresPerSecondSq * dt));
        Vector3 avgVel = (ball.Velocity + nextVel) * 0.5f;
        Vector3 delta = avgVel * dt;
        float segLen = delta.Length();
        if (segLen < 1e-4f)
            return false;

        Vector3 segDir = delta / segLen;
        float remainingRange = ball.Spec.MaxRangeMetres - ball.FlownMetres;
        if (segLen > remainingRange)
        {
            segLen = MathF.Max(0.01f, remainingRange);
            delta = segDir * segLen;
        }

        Vector3 startWorld = ball.WorldPos;
        Vector3 startLocal = ball.IsOverworld ? frame.ToLocal(startWorld) : startWorld;

        // 1. Swept spatial ray against world voxels, static colliders, and shut swinging doors (#13108).
        ReadOnlyMemory<SpatialEntityCollider> doorColliders = ExtraWallColliders?.Invoke(ball.Session) ?? ReadOnlyMemory<SpatialEntityCollider>.Empty;
        SpatialHit wallHit = engine.Spatial.CastRay(new SpatialRaycastRequest(
            ball.Session,
            startLocal,
            segDir,
            segLen,
            new SpatialQueryFilter(TerrainConstants.CollisionGroupAll, TerrainConstants.CollisionMaskAll),
            ReadOnlyMemory<SpatialEntityCollider>.Empty,
            ReadOnlyMemory<ulong>.Empty,
            doorColliders));

        float maxActorDist = wallHit.Present ? MathF.Min(segLen, (float)wallHit.Distance) : segLen;

        // 2. Swept actor/seal check along [0, maxActorDist] — nearest target struck first!
        if (TryFindNearestActorHit(ball, startWorld, segDir, maxActorDist, out StrikeTarget? actorTarget, out float actorDist))
        {
            Vector3 hitWorld = startWorld + (segDir * actorDist);
            Vector3 hitLocal = ball.IsOverworld ? frame.ToLocal(hitWorld) : hitWorld;
            ball.FlownMetres += actorDist;
            effects.EmitGlint(ball.LastTrailLocal, hitLocal, segDir, ball.FlownMetres);
            ball.LastTrailLocal = hitLocal;

            StrikeResult strikeResult = strike.ApplyBallisticHit(actorTarget!, ball.Weapon, segDir, ball.DamageScale * ball.Force);
            if (strikeResult.Hits > 0)
            {
                ActorHits += strikeResult.Hits;
            }
            OnActorStruck?.Invoke(strikeResult);

            BallImpact fleshHit = new(
                hitLocal,
                -segDir,
                segDir,
                BallImpactMaterial.Flesh,
                new Color(0.55f, 0.14f, 0.12f, 0.8f),
                ball.Force,
                ExitDistance: 0f,
                RemovedVoxels: 0);
            LastImpact = fleshHit;
            effects.EmitImpact(fleshHit);

            // High-power rifle ball can over-penetrate a non-bystander body with attenuated force
            // (never over-penetrating a bystander, and any bystander behind is still protected by ShotGroup, R12145-2).
            if (!actorTarget!.Bystander && ball.RemainingPower >= OverPenetrationMinPower)
            {
                ball.RemainingPower -= OverPenetrationCost;
                ball.Force = Math.Clamp(ball.RemainingPower / MathF.Max(0.1f, ball.InitialPower), 0.25f, 1f);
                ball.WorldPos = hitWorld + (segDir * 0.25f);
                ball.Velocity = nextVel * 0.72f;
                return true;
            }

            return false;
        }

        // 3. World / voxel surface impact & material-aware penetration.
        if (wallHit.Present)
        {
            Vector3 hitLocal = wallHit.Point;
            Vector3 normal = wallHit.Normal.LengthSquared() > 0.25f ? Vector3.Normalize(wallHit.Normal) : -segDir;
            ball.FlownMetres += (float)wallHit.Distance;
            effects.EmitGlint(ball.LastTrailLocal, hitLocal, segDir, ball.FlownMetres);

            return ResolveWallImpact(ball, wallHit, normal, segDir, nextVel);
        }

        // 4. Clean flight step: advance ball and emit glint streak.
        Vector3 endWorld = startWorld + delta;
        Vector3 endLocal = ball.IsOverworld ? frame.ToLocal(endWorld) : endWorld;
        ball.WorldPos = endWorld;
        ball.Velocity = nextVel;
        ball.FlownMetres += segLen;
        effects.EmitGlint(ball.LastTrailLocal, endLocal, segDir, ball.FlownMetres);
        ball.LastTrailLocal = endLocal;
        return ball.FlownMetres < ball.Spec.MaxRangeMetres;
    }

    private bool ResolveWallImpact(ActiveProjectile ball, in SpatialHit wallHit, Vector3 normal, Vector3 segDir, Vector3 nextVel)
    {
        SurfaceImpacts++;

        BallSurfaceSpec surface = new(
            BallImpactMaterial.Masonry,
            new Color(0.56f, 0.54f, 0.50f, 1f),
            PenetrationCost: 100f,
            CanChip: false,
            ChipEditStrength: 0f);
        TerrainVoxelAddress hitCell = default;
        bool hasVoxelCell = false;

        if (wallHit.Kind == SpatialHitKind.Voxel)
        {
            hitCell = ResolveVoxelAddress(ball, wallHit, normal);
            hasVoxelCell = true;
            ushort mat = ReadMaterialAt(ball, hitCell);
            if (mat != 0)
            {
                surface = BallEffects.ClassifyBlock((BlockId)mat);
            }
        }
        else if (wallHit.Kind == SpatialHitKind.Entity)
        {
            surface = new(
                BallImpactMaterial.Wood,
                new Color(0.58f, 0.39f, 0.20f, 1f),
                PenetrationCost: 100f,
                CanChip: false,
                ChipEditStrength: 0f);
        }

        int removed = 0;
        float exitDistance = 0f;
        bool penetrated = false;

        if (hasVoxelCell && surface.CanChip && ball.RemainingPower >= surface.PenetrationCost)
        {
            // Every voxel breach routes strictly through TerrainWorld / DebugRoomSession (TerrainEditAdmission + #11289 hardness).
            // Ancient/Primary masonry and non-editable rooms refuse automatically with zero mutation.
            TerrainWorldEditResult edit = TryChipVoxel(ball, hitCell, surface.ChipEditStrength);
            if (edit is TerrainWorldEditApplied)
            {
                removed = 1;
                VoxelsChipped++;
                ball.RemainingPower -= surface.PenetrationCost;
                if (ball.RemainingPower > 0.20f && ball.FlownMetres + PenetrationExitOffsetMetres < ball.Spec.MaxRangeMetres)
                {
                    penetrated = true;
                    Penetrations++;
                    exitDistance = PenetrationExitOffsetMetres;
                    ball.Force = Math.Clamp(ball.RemainingPower / MathF.Max(0.1f, ball.InitialPower), 0.22f, 1f);
                }
            }
        }

        BallImpact impact = new(
            wallHit.Point,
            normal,
            segDir,
            surface.Material,
            surface.ChipColor,
            ball.Force,
            exitDistance,
            removed);
        LastImpact = impact;
        effects.EmitImpact(impact);
        OnSurfaceImpact?.Invoke(impact);

        if (!penetrated)
            return false;

        Vector3 exitLocal = wallHit.Point + (segDir * PenetrationExitOffsetMetres);
        ball.WorldPos = ball.IsOverworld ? frame.ToWorld(exitLocal) : exitLocal;
        ball.LastTrailLocal = exitLocal;
        ball.Velocity = nextVel * 0.68f;
        ball.FlownMetres += PenetrationExitOffsetMetres;
        return true;
    }

    private bool TryFindNearestActorHit(
        ActiveProjectile ball,
        Vector3 startWorld,
        Vector3 segDir,
        float maxDist,
        out StrikeTarget? bestTarget,
        out float bestDist)
    {
        bestTarget = null;
        bestDist = float.PositiveInfinity;
        if (maxDist <= 0f)
            return false;

        targetBuffer.Clear();
        StrikeReach reach = new(startWorld, segDir, player.WorldFeetPosition);
        strike.GatherTargets(reach, targetBuffer);

        for (int index = 0; index < targetBuffer.Count; index++)
        {
            StrikeTarget candidate = targetBuffer[index];
            if (ball.Struck.Contains(candidate.What))
                continue;

            // Preserve shared Bystander protection across over-penetration and scatter pellets (R12145-2):
            // a bystander is only eligible when the player's primary sightline directly targeted them first
            // and nothing else has been struck by this shot.
            if (candidate.Bystander)
            {
                if (ball.Group.Struck.Count > 0 || !ReferenceEquals(candidate.What, ball.Group.DirectBystanderTarget))
                    continue;
            }

            float hitDist = float.PositiveInfinity;
            if (candidate.Bars is StrikeBox box && box.Crossed(startWorld, segDir, maxDist) is Vector3 boxHit)
            {
                hitDist = Vector3.Distance(startWorld, boxHit);
            }
            else
            {
                // Segment-to-sphere/capsule intersection around target.Point with generous body radius.
                Vector3 toTarget = candidate.Point - startWorld;
                float proj = Vector3.Dot(toTarget, segDir);
                if (proj < -candidate.Radius || proj > maxDist + candidate.Radius)
                    continue;
                float clamped = Math.Clamp(proj, 0f, maxDist);
                Vector3 closest = startWorld + (segDir * clamped);
                float hitRadius = MathF.Max(0.32f, candidate.Radius);
                float distSq = Vector3.DistanceSquared(closest, candidate.Point);
                if (distSq <= hitRadius * hitRadius)
                {
                    hitDist = clamped;
                }
            }

            if (hitDist < bestDist && hitDist <= maxDist)
            {
                bestDist = hitDist;
                bestTarget = candidate;
            }
        }

        if (bestTarget is not null)
        {
            ball.Struck.Add(bestTarget.What);
            ball.Group.Struck.Add(bestTarget.What);
            return true;
        }

        return false;
    }

    /// <summary>
    /// Runs shared <see cref="StrikeRules.Choose"/> at discharge to honor <see cref="StrikeTarget.Holds"/> priority
    /// (R12145-1) and identify whether a protected <see cref="StrikeTarget.Bystander"/> is directly targeted first (R12145-2).
    /// </summary>
    /// <summary>Extra dynamic wall colliders (such as shut swinging doors from <c>WorldBarriers</c>, #13108).</summary>
    internal Func<SpatialSession, ReadOnlyMemory<SpatialEntityCollider>>? ExtraWallColliders { get; set; }

    private IReadOnlyList<StrikeTarget> ChooseAtDischarge(
        in StrikeReach reach,
        WeaponDefinition weapon,
        SpatialSession session,
        bool isOverworld,
        List<StrikeTarget> candidates)
    {
        if (candidates.Count == 0)
            return [];

        ReadOnlyMemory<SpatialEntityCollider> doorColliders = ExtraWallColliders?.Invoke(session) ?? ReadOnlyMemory<SpatialEntityCollider>.Empty;
        bool WallBetween(Vector3 fromWorld, Vector3 toWorld)
        {
            Vector3 a = isOverworld ? frame.ToLocal(fromWorld) : fromWorld;
            Vector3 b = isOverworld ? frame.ToLocal(toWorld) : toWorld;
            Vector3 delta = b - a;
            float dist = delta.Length();
            if (dist <= 0.35f) return false;
            SpatialHit hit = engine.Spatial.CastRay(new SpatialRaycastRequest(
                session,
                a,
                delta / dist,
                dist - 0.15f,
                new SpatialQueryFilter(TerrainConstants.CollisionGroupAll, TerrainConstants.CollisionMaskAll),
                ReadOnlyMemory<SpatialEntityCollider>.Empty,
                ReadOnlyMemory<ulong>.Empty,
                doorColliders));
            return hit.Present;
        }

        return StrikeRules.Choose(candidates, reach, weapon, WallBetween, aimed: true);
    }

    private TerrainVoxelAddress ResolveVoxelAddress(ActiveProjectile ball, in SpatialHit hit, Vector3 normal)
    {
        if (ball.IsOverworld)
        {
            Vector3 insideLocal = hit.Point - (normal * 0.05f);
            Vector3 world = frame.ToWorld(insideLocal);
            return new TerrainVoxelAddress(
                (long)Math.Floor(world.X),
                (long)Math.Floor(world.Y),
                (long)Math.Floor(world.Z));
        }

        Vector3 insideRoom = hit.Point - (normal * 0.05f);
        return new TerrainVoxelAddress(
            (long)Math.Floor(insideRoom.X),
            (long)Math.Floor(insideRoom.Y),
            (long)Math.Floor(insideRoom.Z));
    }

    private ushort ReadMaterialAt(ActiveProjectile ball, TerrainVoxelAddress cell)
    {
        if (ball.IsOverworld)
            return terrain.MaterialAt(cell);
        if (player.ActiveDebugRoom is DebugRoomSession room && ReferenceEquals(room.Session, ball.Session))
            return room.MaterialAt(cell);
        return 0;
    }

    private TerrainWorldEditResult TryChipVoxel(ActiveProjectile ball, TerrainVoxelAddress cell, float strength)
    {
        if (ball.IsOverworld)
        {
            return terrain.TryEditCells([cell], TerrainEditKind.Clear, TerrainConstants.EmptyMaterial, strength: strength);
        }

        if (player.ActiveDebugRoom is DebugRoomSession room && ReferenceEquals(room.Session, ball.Session))
        {
            return room.TryEditCells([cell], TerrainEditKind.Clear, TerrainConstants.EmptyMaterial, strength: strength);
        }

        return TerrainWorldEditResult.CastMiss;
    }

    private void OnRebased(Vector3 offset)
    {
        for (int index = 0; index < projectiles.Count; index++)
        {
            ActiveProjectile ball = projectiles[index];
            if (ball.IsOverworld)
            {
                ball.LastTrailLocal += offset;
            }
        }
    }

    private static Vector3 PelletDirection(
        Vector3 forward,
        Vector3 right,
        Vector3 up,
        float spreadRad,
        int pelletIndex,
        int pelletCount,
        ulong sequence)
    {
        if (spreadRad <= 1e-5f || (pelletCount > 1 && pelletIndex == 0))
            return forward;

        float angle;
        float radius;
        if (pelletCount == 1)
        {
            // Deterministic subtle single-ball dispersion seeded by shot sequence.
            uint hash = unchecked((uint)((sequence * 0x9E37_79B9UL) ^ (sequence >> 17)));
            angle = (hash & 0xFFFFu) * (MathF.Tau / 65536f);
            radius = ((hash >> 16) / 65536f) * spreadRad;
        }
        else
        {
            // Golden-angle concentric pattern filling the scatter cone evenly across every shot.
            float phase = (sequence % 17UL) * 0.37f;
            angle = phase + (pelletIndex * GoldenAngleRadians);
            radius = MathF.Sqrt((float)pelletIndex / (pelletCount - 1)) * spreadRad;
        }

        Vector3 offset = ((right * MathF.Cos(angle)) + (up * MathF.Sin(angle))) * MathF.Tan(radius);
        return Vector3.Normalize(forward + offset);
    }

    private static Vector3 RightOf(Vector3 forward)
    {
        Vector3 cross = Vector3.Cross(forward, Vector3.UnitY);
        return cross.LengthSquared() > 1e-6f ? Vector3.Normalize(cross) : Vector3.UnitX;
    }
}
