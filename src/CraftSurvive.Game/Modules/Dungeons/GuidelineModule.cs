using System.Numerics;
using CraftSurvive.Game.Modules.Feedback;
using CraftSurvive.Game.Modules.Player;
using CraftSurvive.Game.Modules.Terrain;
using CraftSurvive.Game.Modules.World;
using Rusty.Engine;

namespace CraftSurvive.Game.Modules.Dungeons;

/// <summary>
/// Product module owning the player's mist-sump guideline (#10173): coordinates <see cref="GuidelineSimulation"/>,
/// dynamic 3D <see cref="GuidelineLook"/> presentation, audio/particle cues (anchor, tug/fray, snap, secured),
/// wall-corner raycasts so laid rope wraps pillars, and fade-ribbon attack callbacks.
/// Works identically in the controlled <c>line-lab</c> debug room and in generated caves with mist sumps.
/// </summary>
internal sealed class GuidelineModule : IProductModule
{
    private readonly IEngineContext engine;
    private readonly PlayerController player;
    private readonly WorldFrame frame;
    private readonly Cues cues;
    private readonly Func<Vector3, bool> inMist;
    private readonly GuidelineSimulation simulation = new();
    private readonly GuidelineLook look;
    private readonly GuidelineDryNavigation dryNav;
    private SpatialSession? boundSession;

    internal GuidelineModule(
        IEngineContext engine,
        PlayerController player,
        WorldFrame frame,
        Cues cues,
        Func<Vector3, bool> inMist)
    {
        this.engine = engine ?? throw new ArgumentNullException(nameof(engine));
        this.player = player ?? throw new ArgumentNullException(nameof(player));
        this.frame = frame ?? throw new ArgumentNullException(nameof(frame));
        this.cues = cues ?? throw new ArgumentNullException(nameof(cues));
        this.inMist = inMist ?? throw new ArgumentNullException(nameof(inMist));
        look = new GuidelineLook(engine);
        dryNav = new GuidelineDryNavigation(engine);
    }

    internal GuidelineSimulation Simulation => simulation;

    internal IEnumerable<AppearanceFact> AppearanceFacts => look.Facts;

    /// <summary>HUD status string published on the product projection (#10173).</summary>
    internal string HudSummary
    {
        get
        {
            Vector3 feet = player.WorldFeetPosition;
            bool playerInMist = inMist(feet + Vector3.UnitY);
            if (simulation.Status == GuidelineStatus.Inactive
                && !simulation.AnchorBlockedHintActive
                && player.ActiveDebugRoom?.Spec.Id == Debugging.DebugRoomCatalog.LineLabId)
            {
                return playerInMist
                    ? "step onto dry bank, then press L to anchor line"
                    : "ready (press L to anchor & lay line)";
            }
            return simulation.HudSummary(feet, playerInMist);
        }
    }

    public void Start()
    {
    }

    public void Update(ProductStep step)
    {
        // Clear the active line automatically if the player changed spatial sessions (e.g. entered/left a debug room or dungeon).
        if (boundSession is not null && !ReferenceEquals(boundSession, player.Session))
            Reset();

        Vector3 feet = player.WorldFeetPosition;
        bool playerInMist = inMist(feet + Vector3.UnitY);

        if (player.TakeLineToggleRequested())
        {
            GuidelineEvent ev = simulation.ToggleAt(feet, playerInMist, ClassifyBank);
            if (simulation.Status != GuidelineStatus.Inactive)
                boundSession = player.Session;
            RaiseCues(ev, feet);
        }

        GuidelineEvent stepEvents = simulation.Step(
            step.ElapsedSeconds,
            feet,
            playerInMist,
            inMist,
            IsSegmentBlocked,
            ClassifyBank);
        RaiseCues(stepEvents, feet);

        if (simulation.Status != GuidelineStatus.Inactive)
        {
            look.Refresh(simulation, ToLocal);
        }
        else
        {
            look.Clear();
        }
    }

    public void Restart() => Reset();

    public void Dispose()
    {
        simulation.Reset();
        dryNav.Dispose();
        look.Dispose();
    }

    internal void AfterAppearanceSnapshot() => look.AfterAppearanceSnapshot();

    internal void Reset()
    {
        simulation.Reset();
        boundSession = null;
        dryNav.Clear();
        look.Clear();
    }

    /// <summary>Returns an exposed mist node for a fade-ribbon in <paramref name="session"/> to swim toward and gnaw, or null if none.</summary>
    internal GuidelineAttackTarget? SelectAttackTarget(SpatialSession session, Vector3 creaturePosition)
    {
        if (boundSession is null || !ReferenceEquals(boundSession, session))
            return null;
        return simulation.SelectTargetFor(creaturePosition);
    }

    /// <summary>Applies continuous fade-ribbon gnawing to the guideline, raising tug/fray/snap cues.</summary>
    internal GuidelineEvent ApplyGnaw(SpatialSession session, int attackerId, int nodeIndex, float deltaSeconds)
    {
        if (boundSession is null || !ReferenceEquals(boundSession, session))
            return GuidelineEvent.None;
        GuidelineEvent ev = simulation.ApplyGnaw(attackerId, nodeIndex, deltaSeconds);
        RaiseCues(ev, player.WorldFeetPosition);
        return ev;
    }

    // --- Scriptable debug actions (same code path as player KeyL / enemy gnaw) ---

    internal string ToggleFromCommand()
    {
        Vector3 feet = player.WorldFeetPosition;
        GuidelineEvent ev = simulation.ToggleAt(feet, inMist(feet + Vector3.UnitY), ClassifyBank);
        if (simulation.Status != GuidelineStatus.Inactive)
            boundSession = player.Session;
        RaiseCues(ev, feet);
        look.Refresh(simulation, ToLocal);
        return $"event={ev}; {Readout()}";
    }

    internal string LayFromCommand()
    {
        Vector3 feet = player.WorldFeetPosition;
        if (!simulation.StartAt(feet, inMist(feet + Vector3.UnitY), ClassifyBank))
            return $"refused: must anchor on starting dry bank outside mist; {Readout()}";
        boundSession = player.Session;
        RaiseCues(GuidelineEvent.Anchored, feet);
        look.Refresh(simulation, ToLocal);
        return Readout();
    }

    internal string SecureFromCommand()
    {
        if (simulation.Status != GuidelineStatus.Laying)
            return $"refused: line is {simulation.Status}";
        Vector3 feet = player.WorldFeetPosition;
        simulation.SecureAt(feet);
        RaiseCues(GuidelineEvent.Secured, feet);
        look.Refresh(simulation, ToLocal);
        return Readout();
    }

    internal string PulseTugFromCommand()
    {
        if (simulation.Status != GuidelineStatus.Laying || simulation.Nodes.Count < 2)
            return $"refused: line is {simulation.Status}";
        int mid = simulation.Nodes.Count / 2;
        GuidelineEvent ev = simulation.PulseTugAt(mid);
        RaiseCues(ev, player.WorldFeetPosition);
        look.Refresh(simulation, ToLocal);
        return Readout();
    }

    internal string SeverFromCommand()
    {
        if (simulation.Status != GuidelineStatus.Laying || simulation.Nodes.Count < 2)
            return $"refused: line is {simulation.Status}";
        int cut = Math.Max(0, simulation.Nodes.Count / 2);
        GuidelineEvent ev = simulation.SeverAt(cut);
        RaiseCues(ev, player.WorldFeetPosition);
        look.Refresh(simulation, ToLocal);
        return Readout();
    }

    internal string Readout() => simulation.Readout(player.WorldFeetPosition);

    private Vector3 ToLocal(Vector3 world) => player.InSeparateSpace ? world : frame.ToLocal(world);

    private Vector3 ToWorld(Vector3 local) => player.InSeparateSpace ? local : frame.ToWorld(local);

    private GuidelineBankRelation ClassifyBank(Vector3 playerWorldFeet, Vector3 anchorWorldFeet) =>
        !player.Grounded
            ? GuidelineBankRelation.NoDryGround
            : dryNav.ClassifyBank(player.Session, playerWorldFeet, anchorWorldFeet, ToLocal, ToWorld, inMist);

    private bool IsSegmentBlocked(Vector3 fromWorld, Vector3 toWorld)
    {
        Vector3 a = ToLocal(fromWorld);
        Vector3 b = ToLocal(toWorld);
        Vector3 delta = b - a;
        float dist = delta.Length();
        if (dist <= 0.35f) return false;
        SpatialHit hit = engine.Spatial.CastRay(new SpatialRaycastRequest(
            player.Session,
            a,
            delta / dist,
            dist - 0.15f,
            new SpatialQueryFilter(TerrainConstants.CollisionGroupAll, TerrainConstants.CollisionMaskAll),
            ReadOnlyMemory<SpatialEntityCollider>.Empty,
            ReadOnlyMemory<ulong>.Empty,
            ReadOnlyMemory<SpatialEntityCollider>.Empty));
        return hit.Present;
    }

    private void RaiseCues(GuidelineEvent events, Vector3 playerFeet)
    {
        if (events == GuidelineEvent.None) return;
        if (events.HasFlag(GuidelineEvent.Anchored) || events.HasFlag(GuidelineEvent.PitonPlaced))
            cues.RaiseAt(Cue.LineAnchor, ToLocal(playerFeet + (Vector3.UnitY * GuidelineConstants.AnchorHeightMetres)));
        if (events.HasFlag(GuidelineEvent.Tugged))
        {
            // Raise both at the attack point (fray particles + directional sound) and at the player (felt tug).
            cues.RaiseAt(Cue.LineTug, ToLocal(simulation.LastGnawPoint));
        }
        if (events.HasFlag(GuidelineEvent.Severed))
            cues.RaiseAt(Cue.LineSnap, ToLocal(simulation.LastGnawPoint));
        if (events.HasFlag(GuidelineEvent.Secured))
            cues.RaiseAt(Cue.LineSecured, ToLocal(playerFeet + (Vector3.UnitY * GuidelineConstants.AnchorHeightMetres)));
        if (events.HasFlag(GuidelineEvent.Reeled))
            cues.Raise(Cue.Pickup);
    }
}
