using System.Globalization;
using System.Numerics;
using CraftSurvive.Game.Modules.Content;
using Rusty.Engine;
using RustyWorlds.Actors;
using RustyWorlds.Footwork;
using RustyWorlds.Presentation;
using RustyWorlds.Walking;

namespace CraftSurvive.Game.Modules.People;

/// <summary>Semantic civilian motion states mapped onto <c>MotionBank</c> activities, <see cref="MotionSequence"/> chains, upper-body layers, and <c>Footwork</c> (#13421, #13441).</summary>
internal enum CivilianMotionState
{
    Idle,
    Walking,
    Carrying,
    Working,
    Sheltering,
    Conversing,
    Greeting,
    Flinching,
    Fallen,
    StaggerFall,
    CombatStrike,
    Ragdoll,
}

/// <summary>Live or headless test override forcing a civilian into a specific animation state, sequence, clip, upper-body layer, or physics ragdoll (#13421, #13441).</summary>
internal sealed record CivilianMotionTestOverride(
    CivilianMotionState? State = null,
    string? ActivityOrClip = null,
    string? LayerId = null,
    float LayerWeight = 1f,
    bool ActiveRagdollDrive = false,
    float RagdollBlend = 1f,
    Vector3? RagdollImpulse = null);

/// <summary>
/// Pure policy mapping Wandering Years' civilian simulation snapshots onto <c>MotionBank</c> semantic activities,
/// upper-body gesture layers, and <see cref="Facing"/> yaw conventions (#13421).
/// </summary>
internal static class CivilianMotionPolicy
{
    internal const float WalkStrideThreshold = 0.08f;

    /// <summary>
    /// Converts Wandering's model yaw (0 faces +Z, +PI/2 faces +X) into <see cref="Facing"/> yaw
    /// (0 faces -Z, +PI/2 faces +X) expected by <see cref="Steps"/> and <see cref="RustyWorlds.Presentation.PlantedLegs"/>.
    /// </summary>
    internal static float ToFacingYaw(float modelYawRadians) =>
        MathF.IEEERemainder(MathF.PI - modelYawRadians, MathF.Tau);

    /// <summary>Converts a <see cref="Facing"/> yaw (0 faces -Z) back to Wandering's model yaw (0 faces +Z).</summary>
    internal static float ToModelYaw(float facingYawRadians) =>
        MathF.IEEERemainder(MathF.PI - facingYawRadians, MathF.Tau);

    /// <summary>Resolves the semantic <see cref="CivilianMotionState"/> from live snapshot state, held prop, and optional test override.</summary>
    internal static CivilianMotionState ResolveState(
        in ActiveTownPersonSnapshot snap,
        bool holdingProp,
        CivilianMotionTestOverride? testOverride = null)
    {
        if (testOverride?.State is CivilianMotionState forced)
            return forced;
        if (snap.State is TownPersonState.Down or TownPersonState.Rising)
            return CivilianMotionState.Fallen;
        if (snap.Flinch > 0f)
            return CivilianMotionState.Flinching;

        bool walking = snap.State == TownPersonState.Walking && snap.Stride >= WalkStrideThreshold;
        if (walking)
            return holdingProp ? CivilianMotionState.Carrying : CivilianMotionState.Walking;

        if (snap.SocialTurn == SocialExchangeTurn.Speaking)
            return CivilianMotionState.Conversing;
        if (snap.WorkMove > 0 && !snap.WorkPaused)
            return CivilianMotionState.Working;
        if (IsSheltering(snap.Activity, snap.Reason))
            return CivilianMotionState.Sheltering;
        if (IsConversing(snap.Activity, snap.Reason))
            return CivilianMotionState.Conversing;
        if (IsGreeting(snap.Activity, snap.Reason))
            return CivilianMotionState.Greeting;
        if (IsWorking(snap.Activity, snap.Reason))
            return CivilianMotionState.Working;
        if (holdingProp)
            return CivilianMotionState.Carrying;
        return CivilianMotionState.Idle;
    }

    /// <summary>Maps a <see cref="CivilianMotionState"/> to its semantic <c>MotionBank</c> activity identifier.</summary>
    internal static string ResolveActivityId(CivilianMotionState state, in ActiveTownPersonSnapshot snap, float hurryStrideThreshold = 1.35f) =>
        state switch
        {
            CivilianMotionState.Fallen or CivilianMotionState.StaggerFall or CivilianMotionState.Ragdoll => "fall",
            CivilianMotionState.Flinching => "flinch",
            CivilianMotionState.Walking => snap.Stride >= hurryStrideThreshold ? "hurry"
                : string.Equals(snap.Activity, "stroll", StringComparison.Ordinal) ? "stroll" : "walk",
            CivilianMotionState.Carrying => snap.State == TownPersonState.Walking && snap.Stride >= WalkStrideThreshold ? "walk" : "carry",
            CivilianMotionState.Working => "work",
            CivilianMotionState.Sheltering => "shelter",
            CivilianMotionState.Conversing => "converse",
            CivilianMotionState.Greeting => "greet",
            CivilianMotionState.CombatStrike => "work",
            _ => "stand",
        };

    /// <summary>Maps a <see cref="CivilianMotionState"/> without snapshot context to its semantic <c>MotionBank</c> activity identifier.</summary>
    internal static string ResolveActivityId(CivilianMotionState state) =>
        state switch
        {
            CivilianMotionState.Fallen or CivilianMotionState.StaggerFall or CivilianMotionState.Ragdoll => "fall",
            CivilianMotionState.Flinching => "flinch",
            CivilianMotionState.Walking => "walk",
            CivilianMotionState.Carrying => "carry",
            CivilianMotionState.Working => "work",
            CivilianMotionState.Sheltering => "shelter",
            CivilianMotionState.Conversing => "converse",
            CivilianMotionState.Greeting => "greet",
            CivilianMotionState.CombatStrike => "work",
            _ => "stand",
        };

    /// <summary>Returns the semantic <c>MotionBank</c> upper-body layer activity for a state, or null when full-body base suffices.</summary>
    internal static string? ResolveUpperLayerActivity(CivilianMotionState state) => state switch
    {
        CivilianMotionState.Carrying => "carry",
        CivilianMotionState.Working => "work",
        CivilianMotionState.Sheltering => "shelter",
        CivilianMotionState.Conversing => "converse",
        CivilianMotionState.Greeting => "greet",
        _ => null,
    };

    /// <summary>Maps a <see cref="CivilianMotionState"/> to a declared <c>animations.json</c> upper-body layer on legacy Parahuman rigs.</summary>
    internal static string? ResolveParahumanLayerId(CivilianMotionState state, PeopleAnimationsConfig config)
    {
        string? preferred = state switch
        {
            CivilianMotionState.Working => "upper-body-work",
            CivilianMotionState.Conversing => "upper-body-talk",
            CivilianMotionState.Greeting => "upper-body-talk",
            CivilianMotionState.Carrying => "upper-body-lantern",
            CivilianMotionState.Sheltering => "upper-body-crossed",
            _ => null,
        };
        return preferred is not null && config.Layers.ContainsKey(preferred) ? preferred : null;
    }

    internal static bool TryParseState(string token, out CivilianMotionState state)
    {
        switch ((token ?? string.Empty).Trim().ToLowerInvariant())
        {
            case "idle" or "stand":
                state = CivilianMotionState.Idle;
                return true;
            case "walk" or "walking" or "stroll" or "hurry":
                state = CivilianMotionState.Walking;
                return true;
            case "carry" or "carrying":
                state = CivilianMotionState.Carrying;
                return true;
            case "work" or "working":
                state = CivilianMotionState.Working;
                return true;
            case "shelter" or "sheltering":
                state = CivilianMotionState.Sheltering;
                return true;
            case "talk" or "converse" or "conversing":
                state = CivilianMotionState.Conversing;
                return true;
            case "greet" or "greeting":
                state = CivilianMotionState.Greeting;
                return true;
            case "flinch" or "flinching":
                state = CivilianMotionState.Flinching;
                return true;
            case "fall" or "fallen":
                state = CivilianMotionState.Fallen;
                return true;
            case "stagger" or "stagger-fall" or "knockdown":
                state = CivilianMotionState.StaggerFall;
                return true;
            case "combat" or "strike" or "attack":
                state = CivilianMotionState.CombatStrike;
                return true;
            case "ragdoll" or "ragdoll-active":
                state = CivilianMotionState.Ragdoll;
                return true;
            default:
                state = default;
                return false;
        }
    }

    private static bool IsSheltering(string activity, string reason) =>
        ContainsIgnoreCase(activity, "shelter") || ContainsIgnoreCase(reason, "shelter") || ContainsIgnoreCase(reason, "rain");

    private static bool IsConversing(string activity, string reason) =>
        string.Equals(activity, "talk", StringComparison.OrdinalIgnoreCase)
        || string.Equals(activity, "evening-social", StringComparison.OrdinalIgnoreCase)
        || string.Equals(activity, "midday", StringComparison.OrdinalIgnoreCase)
        || ContainsIgnoreCase(reason, "talk")
        || ContainsIgnoreCase(reason, "converse");

    private static bool IsGreeting(string activity, string reason) =>
        ContainsIgnoreCase(activity, "greet") || ContainsIgnoreCase(reason, "greet");

    private static bool IsWorking(string activity, string reason) =>
        string.Equals(activity, "work", StringComparison.OrdinalIgnoreCase)
        || string.Equals(activity, "morning-yard", StringComparison.OrdinalIgnoreCase)
        || string.Equals(activity, "errand", StringComparison.OrdinalIgnoreCase)
        || ContainsIgnoreCase(reason, "work")
        || ContainsIgnoreCase(reason, "counter");

    private static bool ContainsIgnoreCase(string value, string needle) =>
        !string.IsNullOrEmpty(value) && value.Contains(needle, StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// Resolves Engine <see cref="Ue5HumanoidRig.Twists"/> (<see cref="JointTwistKind.Follow"/> forearm/calf and
/// <see cref="JointTwistKind.Counter"/> upper-arm/thigh twists) through <see cref="RigTwist.Resolve"/> for any
/// skeleton, cleanly skipping absent twist bones on legacy or partial rigs (#13421).
/// </summary>
internal static class CivilianRigTwists
{
    internal static JointTwist[] ResolvePresent(ReadOnlySpan<AnimationJointInfo> joints)
    {
        if (joints.IsEmpty) return [];

        HashSet<string> present = new(joints.Length, StringComparer.Ordinal);
        for (int i = 0; i < joints.Length; i++)
            present.Add(joints[i].Id);

        List<RigTwist> matched = new(Ue5HumanoidRig.Twists.Count);
        for (int i = 0; i < Ue5HumanoidRig.Twists.Count; i++)
        {
            RigTwist twist = Ue5HumanoidRig.Twists[i];
            if (present.Contains(twist.Joint) && present.Contains(twist.From) && present.Contains(twist.To))
                matched.Add(twist);
        }

        return matched.Count > 0 ? RigTwist.Resolve(joints, matched) : [];
    }

    internal static int CountByKind(ReadOnlySpan<JointTwist> twists, JointTwistKind kind)
    {
        int count = 0;
        for (int i = 0; i < twists.Length; i++)
        {
            if (twists[i].Kind == kind) count++;
        }

        return count;
    }
}

/// <summary>Maps Wandering Years' terrain blocks, water, and weather wetness onto <see cref="SurfaceTag"/> for <see cref="Footsteps"/> (#13421).</summary>
internal static class CivilianSurfaceTags
{
    internal static readonly SurfaceTag Stone = new("stone", Loudness: 1.15f, CarriesScale: 1.15f);
    internal static readonly SurfaceTag Wood = new("wood", Loudness: 1.10f, CarriesScale: 1.10f);
    internal static readonly SurfaceTag Gravel = new("gravel", Loudness: 1.05f, CarriesScale: 1.05f);
    internal static readonly SurfaceTag Grass = new("grass", Loudness: 0.72f, CarriesScale: 0.75f);
    internal static readonly SurfaceTag Dirt = new("dirt", Loudness: 0.85f, CarriesScale: 0.85f);
    internal static readonly SurfaceTag Snow = new("snow", Loudness: 0.65f, CarriesScale: 0.70f);
    internal static readonly SurfaceTag Mud = new("mud", Loudness: 0.90f, CarriesScale: 0.85f);
    internal static readonly SurfaceTag Ice = new("ice", Loudness: 1.20f, CarriesScale: 1.15f);
    internal static readonly SurfaceTag Water = new("water", Loudness: 1.30f, CarriesScale: 1.25f);
    internal static readonly SurfaceTag Ground = SurfaceTag.Default;

    internal static SurfaceTag FromBlock(BlockId block, bool wet = false, bool snowy = false)
    {
        if (snowy || block == BlockId.Snow) return Snow;
        if (block == BlockId.CaveMud) return Mud;
        if (wet && block is BlockId.Dirt or BlockId.Grass or BlockId.DryGrass or BlockId.Sand or BlockId.TrodEarth or BlockId.CaveSilt or BlockId.BurntGround or BlockId.SproutingGround)
            return Mud;

        return block switch
        {
            BlockId.Paving or BlockId.Stone or BlockId.Cobblestone or BlockId.Brick or BlockId.Bedrock
                or BlockId.WashedRock or BlockId.PatinatedRock or BlockId.Flowstone or BlockId.Rubble
                or BlockId.MossyRock or BlockId.SlimyRock or BlockId.Moonmilk or BlockId.CaveLimestone
                or BlockId.BeddedSandstone or BlockId.BeddedLimestone => Stone,
            BlockId.Log or BlockId.Planks or BlockId.TreeCore => Wood,
            BlockId.Gravel => Gravel,
            BlockId.Grass or BlockId.DryGrass or BlockId.SproutingGround => Grass,
            BlockId.Dirt or BlockId.Sand or BlockId.TrodEarth or BlockId.CaveSilt or BlockId.BurntGround => Dirt,
            BlockId.Water => Water,
            _ => Ground,
        };
    }

    internal static SurfaceTag FromSurfaceCues(BlockId block, bool inWater, bool onIce, float snowShare, float groundWetness)
    {
        if (onIce) return Ice;
        if (inWater) return Water;
        if (snowShare >= 0.45f) return Snow;
        return FromBlock(block, wet: groundWetness >= 0.35f, snowy: false);
    }
}

/// <summary>
/// Per-walker zero-allocation wrapper pairing <see cref="RustyWorlds.Footwork.Steps"/> (grounded stride/stance
/// foot planting with 0.1.139-dev brisk trailing-foot recovery) and <see cref="RustyWorlds.Footwork.Footsteps"/>
/// (surface-aware footstep cadence, loudness, and hearing carry distance) (#13421).
/// </summary>
internal sealed class CivilianFootworkState
{
    private readonly Steps steps;
    private readonly Footsteps footsteps;
    private bool initialized;

    internal CivilianFootworkState(
        Stride walkStride,
        StepsTuning? stepsTuning = null,
        Stride? runStride = null,
        Func<Vector3, FootstepKind, SurfaceTag>? surfaceAt = null,
        FootstepTuning? footstepTuning = null)
    {
        ArgumentNullException.ThrowIfNull(walkStride);
        steps = new Steps(walkStride, stepsTuning ?? new StepsTuning(), runStride);
        footsteps = new Footsteps(surfaceAt, footstepTuning);
    }

    internal Steps Steps => steps;
    internal Footsteps Footsteps => footsteps;
    internal bool Initialized => initialized;
    internal Vector3 LocalFeet => steps.Feet;
    internal float ModelYaw => CivilianMotionPolicy.ToModelYaw(steps.Yaw);
    internal bool IsPlanted => steps.Planted;
    internal float Walks => steps.Walks;
    internal float Runs => steps.Runs;
    internal float Phase => steps.Phase;
    internal int TotalFootfalls { get; private set; }
    internal Footfall? LastFootfall { get; private set; }

    internal void Appear(Vector3 localPos, float modelYawRadians)
    {
        steps.Appear(localPos, CivilianMotionPolicy.ToFacingYaw(modelYawRadians));
        footsteps.Reset(steps);
        initialized = true;
    }

    internal void MoveOrigin(Vector3 delta)
    {
        if (!initialized) return;
        steps.MoveOrigin(delta);
        footsteps.Reset(steps);
    }

    internal int Step(
        Vector3 localPos,
        float modelYawRadians,
        float deltaSeconds,
        in FootstepPosture posture,
        Span<Footfall> into,
        float? toGo = null)
    {
        if (!initialized)
        {
            Appear(localPos, modelYawRadians);
            return 0;
        }

        float dt = float.IsFinite(deltaSeconds) && deltaSeconds > 0f ? deltaSeconds : 0f;
        steps.Step(localPos, CivilianMotionPolicy.ToFacingYaw(modelYawRadians), dt, toGo);
        int written = footsteps.Update(steps, dt, posture, into);
        if (written > 0)
        {
            TotalFootfalls += written;
            LastFootfall = into[written - 1];
        }

        return written;
    }
}

/// <summary>Alternating third-person civilian/guard combat swing pattern chosen via <see cref="CombatTiming.SelectCombo{T}"/> (#13441).</summary>
internal enum CivilianSwingPattern
{
    ForehandRight,
    BackhandRight,
    ThrustRight,
}

/// <summary>
/// Zero-allocation helper mapping simulation strike time onto 3-equal-thirds combat phases
/// (<see cref="StrikePhase.WindUp"/>, <see cref="StrikePhase.Active"/>, <see cref="StrikePhase.Recovery"/>)
/// and alternating combo patterns via <see cref="CombatTiming"/> (#13441).
/// </summary>
internal static class CivilianCombatStrikePolicy
{
    internal static readonly BlowTimes SwingTimes = new(Back: 0.24f, Strike: 0.16f, Recovery: 0.34f) { Holds = 0.06f };
    internal static readonly float CycleSeconds = SwingTimes.Back + SwingTimes.Holds + SwingTimes.Strike + SwingTimes.Recovery;
    private static readonly CivilianSwingPattern[] ComboPatterns =
    [
        CivilianSwingPattern.ForehandRight,
        CivilianSwingPattern.BackhandRight,
        CivilianSwingPattern.ThrustRight,
    ];

    internal static StrikeSample Sample(float elapsedSeconds, uint swingCount, out CivilianSwingPattern pattern)
    {
        pattern = CombatTiming.SelectCombo<CivilianSwingPattern>(ComboPatterns, swingCount);
        return CombatTiming.Sample(elapsedSeconds, in SwingTimes);
    }
}

/// <summary>
/// Lazy, zero-overhead <see cref="DynamicsWorld"/> owner for <see cref="HumanoidRagdoll"/> instances on fitted
/// <c>ue5-core-82</c> humanoid actors (#13441). Creates the physics world only while at least one ragdoll is live,
/// binds terrain/static collision when a <see cref="SpatialSession"/> is supplied, steps only while awake, and
/// closes the world once the last ragdoll is released.
/// </summary>
internal sealed class CivilianRagdollWorld : IDisposable
{
    /// <summary>Ragdolls collide with terrain/statics and never with each other or unlinked sibling bones.</summary>
    internal const uint RagdollCollisionGroup = 2u;
    internal const uint RagdollCollisionMask = ~RagdollCollisionGroup;
    private const float GravityMetersPerSecondSq = -9.81f;
    private const float MaxPhysicsStepSeconds = 1f / 30f;

    internal static readonly HumanoidRagdollTuning DefaultTuning = new(
        CollisionGroups: RagdollCollisionGroup,
        CollisionMask: RagdollCollisionMask,
        Friction: 0.7f,
        Restitution: 0.05f,
        LinearDamping: 0.35f,
        AngularDamping: 0.8f,
        Blend: 1f);

    private readonly IEngineContext engine;
    private readonly Func<SpatialSession?>? sessionProvider;
    private readonly List<HumanoidRagdoll> active = [];
    private DynamicsWorld? world;
    private bool disposed;

    internal CivilianRagdollWorld(IEngineContext engine, Func<SpatialSession?>? sessionProvider = null)
    {
        this.engine = engine ?? throw new ArgumentNullException(nameof(engine));
        this.sessionProvider = sessionProvider;
    }

    internal int ActiveCount => active.Count;
    internal bool HasWorld => world is not null;

    internal int RestingCount
    {
        get
        {
            int count = 0;
            for (int i = 0; i < active.Count; i++)
            {
                if (!active[i].IsDisposed && active[i].IsResting)
                    count++;
            }
            return count;
        }
    }

    internal HumanoidRagdoll Spawn(
        AnimationInstance instance,
        HumanoidRagdollRig rig,
        HumanoidRagdollTuning? tuning = null)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        DynamicsWorld dynWorld = EnsureWorld();
        HumanoidRagdoll ragdoll = HumanoidRagdoll.Spawn(
            engine.Dynamics,
            dynWorld,
            instance,
            rig,
            tuning ?? DefaultTuning);
        active.Add(ragdoll);
        return ragdoll;
    }

    internal void Release(HumanoidRagdoll? ragdoll)
    {
        if (ragdoll is null) return;
        active.Remove(ragdoll);
        ragdoll.Dispose();
        if (active.Count == 0)
            CloseWorld();
    }

    internal void Step(float deltaSeconds)
    {
        if (disposed || world is null) return;
        if (active.Count == 0)
        {
            CloseWorld();
            return;
        }

        bool anyAwake = false;
        for (int i = active.Count - 1; i >= 0; i--)
        {
            HumanoidRagdoll ragdoll = active[i];
            if (ragdoll.IsDisposed)
            {
                active.RemoveAt(i);
                continue;
            }
            if (!ragdoll.IsResting)
                anyAwake = true;
        }

        if (active.Count == 0)
        {
            CloseWorld();
            return;
        }

        if (!anyAwake || !float.IsFinite(deltaSeconds) || deltaSeconds <= 0f)
            return;

        if (sessionProvider?.Invoke() is SpatialSession session)
            engine.Dynamics.BindWorldCollision(new DynamicsWorldCollisionBindingRequest(world, session));

        float dt = MathF.Min(deltaSeconds, MaxPhysicsStepSeconds);
        engine.Dynamics.Step(new DynamicsStepRequest(world, dt, 1, ReadOnlyMemory<DynamicsAction>.Empty));

        for (int i = 0; i < active.Count; i++)
        {
            HumanoidRagdoll ragdoll = active[i];
            if (!ragdoll.IsDisposed)
                ragdoll.ReadPose(engine.Dynamics);
        }
    }

    internal void OnOriginCommitted(WorldOriginCommitReceipt receipt)
    {
        if (disposed || world is null) return;
        if (sessionProvider?.Invoke() is SpatialSession session)
            engine.Dynamics.RebaseWorldOrigin(new(world, session, receipt));
    }

    internal string Readout() => string.Create(CultureInfo.InvariantCulture,
        $"ragdolls={active.Count}(resting={RestingCount}) world={world is not null}");

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        for (int i = 0; i < active.Count; i++)
            active[i].Dispose();
        active.Clear();
        CloseWorld();
    }

    private DynamicsWorld EnsureWorld()
    {
        if (world is not null) return world;
        DynamicsWorld opened = engine.Dynamics.CreateWorld(new DynamicsWorldConfig(new Vector3(0f, GravityMetersPerSecondSq, 0f)));
        if (sessionProvider?.Invoke() is SpatialSession session)
            engine.Dynamics.BindWorldCollision(new DynamicsWorldCollisionBindingRequest(opened, session));
        world = opened;
        return opened;
    }

    private void CloseWorld()
    {
        world?.Dispose();
        world = null;
    }
}
