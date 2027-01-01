using System.Globalization;
using System.Numerics;
using CraftSurvive.Game.Modules.Things;
using CraftSurvive.Game.Modules.World;
using Rusty.Engine;
using Rusty.Engine.Entities;
using RustyWorlds.Actors;
using RustyWorlds.Between;
using RustyWorlds.Handling;
using RustyWorlds.Holding;
using RustyWorlds.Places;
using RustyWorlds.Walking;

namespace CraftSurvive.Game.Modules.Handling;

/// <summary>
/// Shared Wandering owner over <see cref="RustyWorlds.Handling.Carrying"/> (#13267):
/// <list type="bullet">
/// <item>Simulates loose physical objects over Engine <see cref="IDynamicsService"/> and <see cref="WorldBarriers"/> (<see cref="Barriers.Doors"/>).</item>
/// <item>Respects <see cref="HeldHands"/> two-hand occupancy (<see cref="Hands.Right"/>, <see cref="Hands.Left"/>, <see cref="Hands.Both"/>, <see cref="Hands.None"/>).</item>
/// <item>Freezes loose objects cleanly when <see cref="Ground"/> is not <see cref="Ground.Ready"/> (unloaded chunks or deferred-settle spots).</item>
/// <item>Routes thrown/falling actor impacts through <see cref="ICarryRules.BlowOf"/> into <see cref="Harm.Hurt(ActorId, in Blow)"/> so protected townspeople stay protected against accidental death (<c>wiki/wandering-years/towns-and-explorers.md</c>).</item>
/// <item>Supports <see cref="RebaseOrigin"/>, <see cref="CarryAcross"/> place transitions (both intra-session and overworld &lt;-&gt; separate spaces), and fail-closed <see cref="CarryState"/> persistence under <see cref="SaveManifest.WorldCarrying"/>.</item>
/// <item>Exposes <see cref="OnCarriedMoved"/> so Wave 3 theft-witnessing (<c>#13273</c>) can plug directly into <see cref="ICarryRules.OnCarried"/> without turning lifting into theft here.</item>
/// </list>
/// </summary>
internal sealed class WanderingCarrying : ICarryRules, IRosterRules, IDisposable
{
    private readonly IDynamicsService dynamics;
    private readonly WorldFrame frame;
    private readonly Func<bool> inSeparateSpace;
    private readonly Func<string, CarrySpec> specOf;
    private readonly Func<string, bool> isSeparatePlace;
    private readonly CarryTuning tuning;
    private readonly ProductSaveSlot<CarryState>? saveSlot;

    private readonly RustyWorlds.Handling.Things? overworldThings;
    private readonly List<CarryImpact> recordedImpacts = [];

    private Barriers overworldBarriers;
    private Carrying overworld;
    private Barriers? separateBarriers;
    private RustyWorlds.Handling.Things? separateThings;
    private Carrying? separate;

    private Roster? actorRoster;
    private Harm? actorHarm;
    private ActorId playerActor;

    private HeldHands? heldHands;
    private Func<string?, HeldItemSpec>? heldSpecOf;
    private Func<Doing?>? playerDoingOf;
    private Func<bool>? isHandBusy;
    private Func<Spot, Ground>? groundCheck;
    private Locations? locations;
    private ActorId? locationsPlayer;
    private Func<ActorId, string, CarryAction, string?>? customActRefusal;

    private (long X, long Y, long Z) lastAppliedOrigin;
    private bool suppressingLostCarry;
    private bool dirty;
    private bool disposed;

    internal WanderingCarrying(
        IDynamicsService dynamics,
        Barriers overworldBarriers,
        WorldFrame frame,
        Func<bool> inSeparateSpace,
        Func<string, CarrySpec> specOf,
        ActorId playerActor,
        RustyWorlds.Handling.Things? overworldThings = null,
        Roster? actorRoster = null,
        Harm? actorHarm = null,
        Func<Spot, Ground>? groundCheck = null,
        Func<string, bool>? isSeparatePlace = null,
        CarryTuning? tuning = null,
        ProductSaveSlot<CarryState>? saveSlot = null)
    {
        this.dynamics = dynamics ?? throw new ArgumentNullException(nameof(dynamics));
        this.overworldBarriers = overworldBarriers ?? throw new ArgumentNullException(nameof(overworldBarriers));
        this.frame = frame ?? throw new ArgumentNullException(nameof(frame));
        this.inSeparateSpace = inSeparateSpace ?? throw new ArgumentNullException(nameof(inSeparateSpace));
        this.specOf = specOf ?? throw new ArgumentNullException(nameof(specOf));
        this.playerActor = playerActor;
        this.overworldThings = overworldThings;
        this.actorRoster = actorRoster;
        this.actorHarm = actorHarm;
        this.groundCheck = groundCheck;
        this.isSeparatePlace = isSeparatePlace ?? DefaultIsSeparatePlace;
        this.tuning = (tuning ?? CarryableCatalog.DefaultTuning).Validate();
        this.saveSlot = saveSlot;
        lastAppliedOrigin = frame.Origin;

        overworld = new Carrying(
            this.dynamics,
            this.overworldBarriers,
            this,
            this,
            this.tuning,
            things: this.overworldThings,
            roster: this.actorRoster,
            harm: this.actorHarm);
    }

    /// <summary>Persistent overworld <see cref="Carrying"/> instance bound to the walking spatial session.</summary>
    internal Carrying Overworld => overworld;

    /// <summary>Transient separate-space <see cref="Carrying"/> instance when inside a dungeon or debug room, or null in the overworld.</summary>
    internal Carrying? Separate => separate;

    private bool IsSeparateNow => locations is not null
        ? locations.Of(locationsPlayer ?? playerActor).InApartPlace
        : inSeparateSpace();

    /// <summary>Active <see cref="Carrying"/> for the space the player currently occupies.</summary>
    internal Carrying Active => IsSeparateNow && separate is not null ? separate : overworld;

    /// <summary>Authoritative player actor identity tracked by this carrying owner.</summary>
    internal ActorId PlayerActor => playerActor;

    /// <summary>Physics and reach tuning applied to all carried loose objects.</summary>
    internal CarryTuning Tuning => tuning;

    /// <summary>Whether persisted overworld carry state has unsaved changes.</summary>
    internal bool Unsaved => dirty;

    /// <summary>Recorded deduplicated significant impacts (for telemetry, audio/noticing hooks, and tests).</summary>
    internal IReadOnlyList<CarryImpact> Impacts => recordedImpacts;

    /// <summary>Raised once per deduplicated significant physical impact.</summary>
    internal event Action<CarryImpact>? OnImpactRecorded;

    /// <summary>Raised as a carried object moves from its lift origin (clean extension point for Wave 3 #13273).</summary>
    internal event Action<ActorId, string, Spot, Spot>? OnCarriedMoved;

    /// <summary>Raised when a carrier loses hold of an object involuntarily (blocked, lost reach, interrupted, out-of-bounds, removed).</summary>
    internal event Action<ActorId, string, CarryLostReason, string?>? OnLostCarryNotice;

    /// <summary>Raised whenever a tracked object changes <see cref="CarryPhase"/>.</summary>
    internal event Action<string, CarryPhase, CarryPhase, CarryPose>? OnObjectStateChanged;

    /// <summary>Optional game-specific action refusal policy (e.g. forbidding throwing certain subjects).</summary>
    internal Func<ActorId, string, CarryAction, string?>? CustomActRefusal
    {
        get => customActRefusal;
        set => customActRefusal = value;
    }

    /// <summary>Binds Wandering's shared <see cref="HeldHands"/> so hand occupancy checks stay synchronized.</summary>
    internal void BindHeldHands(
        HeldHands? hands,
        Func<string?, HeldItemSpec>? specResolver,
        Func<Doing?>? doingResolver = null,
        Func<bool>? busyResolver = null)
    {
        heldHands = hands;
        heldSpecOf = specResolver;
        playerDoingOf = doingResolver;
        isHandBusy = busyResolver;
    }

    /// <summary>Binds live terrain residency / deferred-settle ground readiness checks.</summary>
    internal void BindGroundCheck(Func<Spot, Ground>? check) => groundCheck = check;

    /// <summary>Binds the unified <see cref="Locations"/> authority used to query apart-place state and outermost continuation spots (#13416).</summary>
    internal void BindLocations(Locations? locations, ActorId? authoritativePlayer = null)
    {
        this.locations = locations;
        locationsPlayer = authoritativePlayer;
    }

    /// <summary>
    /// Binds live <see cref="Roster"/> and <see cref="Harm"/> (typically <c>GameActors</c>) so thrown/falling
    /// actor hits route through <see cref="Harm.Hurt(ActorId, in Blow)"/> and respect protected townspeople.
    /// </summary>
    internal bool BindActors(Roster? roster, Harm? harm, ActorId player)
    {
        bool changed = !ReferenceEquals(actorRoster, roster) || !ReferenceEquals(actorHarm, harm) || playerActor != player;
        actorRoster = roster;
        actorHarm = harm;
        playerActor = player;
        if (!changed || disposed) return false;

        // Rebind overworld Carrying preserving exact CarryState so Roster/Harm are live on actor impacts.
        CarryState savedOverworld = overworld.Read();
        overworld.Dispose();
        overworld = new Carrying(
            dynamics,
            overworldBarriers,
            this,
            this,
            tuning,
            things: overworldThings,
            roster: actorRoster,
            harm: actorHarm);
        if (savedOverworld.Objects.Count > 0 || savedOverworld.NextImpactId > 1UL)
            overworld.Restore(savedOverworld);

        if (separate is not null && separateBarriers is not null)
        {
            CarryState savedSep = separate.Read();
            separate.Dispose();
            separate = new Carrying(
                dynamics,
                separateBarriers,
                this,
                this,
                tuning,
                things: separateThings,
                roster: actorRoster,
                harm: actorHarm);
            if (savedSep.Objects.Count > 0 || savedSep.NextImpactId > 1UL)
                separate.Restore(savedSep);
        }

        return true;
    }

    /// <summary>Binds or rebinds the transient separate-space <see cref="Carrying"/> for a loaded dungeon or debug room.</summary>
    internal Carrying BindSeparate(Barriers liveBarriers, RustyWorlds.Handling.Things liveSeparateThings)
    {
        ArgumentNullException.ThrowIfNull(liveBarriers);
        ArgumentNullException.ThrowIfNull(liveSeparateThings);

        if (separate is not null
            && ReferenceEquals(separateBarriers, liveBarriers)
            && ReferenceEquals(separateThings, liveSeparateThings))
        {
            return separate;
        }

        separate?.Dispose();
        separateBarriers = liveBarriers;
        separateThings = liveSeparateThings;
        separate = new Carrying(
            dynamics,
            liveBarriers,
            this,
            this,
            tuning,
            things: liveSeparateThings,
            roster: actorRoster,
            harm: actorHarm);
        return separate;
    }

    /// <summary>Disposes the transient separate-space <see cref="Carrying"/> after that space closes.</summary>
    internal void ClearSeparate()
    {
        separate?.Dispose();
        separate = null;
        separateBarriers = null;
        separateThings = null;
    }

    /// <summary>The loose object currently carried by the player in the active space, or null.</summary>
    internal string? CarriedByPlayer => Active.CarriedBy(playerActor);

    /// <summary>Whether the player is currently carrying a loose physical object.</summary>
    internal bool IsPlayerCarrying => CarriedByPlayer is not null;

    /// <summary>Hands currently occupied by loose objects carried by <paramref name="carrier"/>.</summary>
    internal Hands OccupiedHands(ActorId carrier) => Active.OccupiedHands(carrier);

    /// <summary>Hands currently occupied by loose objects carried by the player.</summary>
    internal Hands PlayerOccupiedHands => Active.OccupiedHands(playerActor);

    /// <summary>Whether <paramref name="id"/> is currently held by any carrier in either space.</summary>
    internal bool IsHeld(string id) =>
        overworld.IsHeld(id) || (separate is not null && separate.IsHeld(id));

    /// <summary>Whether <paramref name="id"/> is currently held specifically by <paramref name="carrier"/> in either space.</summary>
    internal bool IsHeldBy(string id, ActorId carrier) =>
        (overworld.TryGetPose(id, out CarryPose owPose) && owPose.Phase == CarryPhase.Held && owPose.Carrier == carrier)
        || (separate is not null && separate.TryGetPose(id, out CarryPose sepPose) && sepPose.Phase == CarryPhase.Held && sepPose.Carrier == carrier);

    /// <summary>Whether <paramref name="id"/> is currently tracked in the active space (or either space).</summary>
    internal bool Contains(string id, bool inSeparate) =>
        inSeparate ? (separate?.Contains(id) == true) : overworld.Contains(id);

    /// <summary>Reads the current 6-DOF pose and phase of <paramref name="id"/>.</summary>
    internal bool TryGetPose(string id, out CarryPose pose, bool? preferSeparate = null)
    {
        EnsureOriginSynced();
        if (preferSeparate == true)
        {
            if (separate is not null && separate.TryGetPose(id, out pose)) return true;
            return overworld.TryGetPose(id, out pose);
        }
        if (preferSeparate == false)
        {
            if (overworld.TryGetPose(id, out pose)) return true;
            if (separate is not null && separate.TryGetPose(id, out pose)) return true;
            pose = default;
            return false;
        }
        if (Active.TryGetPose(id, out pose)) return true;
        Carrying? fallback = ReferenceEquals(Active, overworld) ? separate : overworld;
        if (fallback is not null && fallback.TryGetPose(id, out pose)) return true;
        pose = default;
        return false;
    }

    /// <summary>Registers a loose carryable subject in the appropriate space.</summary>
    internal void Track(string id, in Spot spot, Quaternion? rotation = null, bool settled = true, bool inSeparate = false)
    {
        EnsureOriginSynced();
        Carrying target = inSeparate && separate is not null ? separate : overworld;
        target.Track(id, in spot, rotation, settled);
        if (!inSeparate) dirty = true;
    }

    /// <summary>Removes a loose carryable subject from whichever space tracks it.</summary>
    internal bool Remove(string id, bool suppressLostCarry = false)
    {
        bool prev = suppressingLostCarry;
        if (suppressLostCarry) suppressingLostCarry = true;
        try
        {
            bool wasPlayerHeldSeparate = separate is not null
                && separate.TryGetPose(id, out CarryPose sepPose)
                && sepPose.Phase == CarryPhase.Held
                && sepPose.Carrier == playerActor;
            bool removedOverworld = overworld.Remove(id);
            bool removedSeparate = separate?.Remove(id) == true;
            if (removedOverworld || (removedSeparate && wasPlayerHeldSeparate)) dirty = true;
            return removedOverworld || removedSeparate;
        }
        finally
        {
            suppressingLostCarry = prev;
        }
    }

    /// <summary>Updates mass and dimensions after a carryable container's contents change.</summary>
    internal void RefreshSpec(string id)
    {
        if (overworld.Contains(id)) overworld.RefreshSpec(id);
        if (separate is not null && separate.Contains(id)) separate.RefreshSpec(id);
    }

    /// <summary>Updates a settled or settling object's canonical world spot (e.g. after deferred ground-bag floor settling).</summary>
    internal void RelocateSettled(string id, in Spot newSpot, bool inSeparate)
    {
        EnsureOriginSynced();
        Carrying target = inSeparate && separate is not null ? separate : overworld;
        if (!target.Contains(id))
        {
            target.Track(id, in newSpot, settled: true);
        }
        else if (target.TryGetPose(id, out CarryPose existing) && existing.Phase != CarryPhase.Held)
        {
            target.Remove(id);
            target.Track(id, in newSpot, existing.Rotation, settled: true);
        }
        if (!inSeparate) dirty = true;
    }

    /// <summary>Wakes any settled carryable object overlapping <paramref name="sceneBounds"/>.</summary>
    internal void Disturb(in Extent sceneBounds) => Active.Disturb(in sceneBounds);

    /// <summary>Checks why <paramref name="carrier"/> cannot lift <paramref name="id"/> right now, or null if allowed.</summary>
    internal string? WouldRefuseLift(ActorId carrier, string id, in CarryHand hand)
    {
        EnsureOriginSynced();
        return Active.WouldRefuseLift(carrier, id, in hand);
    }

    /// <summary>Checks why <paramref name="action"/> on a carried object would be refused right now, or null if allowed.</summary>
    internal string? WouldRefuseAct(in CarryHand hand, CarryAction action, string? id = null)
    {
        EnsureOriginSynced();
        return Active.WouldRefuseAct(in hand, action, id);
    }

    /// <summary>Lifts <paramref name="id"/> into <paramref name="hand"/>.</summary>
    internal CarryResult Lift(string id, in CarryHand hand)
    {
        EnsureOriginSynced();
        CarryResult res = Active.Lift(id, in hand);
        if (res.Succeeded && (ReferenceEquals(Active, overworld) || hand.Carrier == playerActor)) dirty = true;
        return res;
    }

    /// <summary>Sets down a carried object onto a supported surface along <paramref name="hand"/>'s gaze.</summary>
    internal CarryResult PutDown(in CarryHand hand, string? id = null)
    {
        EnsureOriginSynced();
        CarryResult res = Active.PutDown(in hand, id);
        if (res.Succeeded && (ReferenceEquals(Active, overworld) || hand.Carrier == playerActor)) dirty = true;
        return res;
    }

    /// <summary>Gently releases a carried object where held so it settles under Dynamics.</summary>
    internal CarryResult Release(in CarryHand hand, string? id = null)
    {
        EnsureOriginSynced();
        CarryResult res = Active.Release(in hand, id);
        if (res.Succeeded && (ReferenceEquals(Active, overworld) || hand.Carrier == playerActor)) dirty = true;
        return res;
    }

    /// <summary>Throws a carried object along <paramref name="hand"/>'s gaze.</summary>
    internal CarryResult Throw(in CarryHand hand, string? id = null)
    {
        EnsureOriginSynced();
        CarryResult res = Active.Throw(in hand, id);
        if (res.Succeeded && (ReferenceEquals(Active, overworld) || hand.Carrier == playerActor)) dirty = true;
        return res;
    }

    /// <summary>
    /// Brings every object currently carried by <paramref name="carrier"/> across a place boundary
    /// within the same <see cref="Carrying"/> session (e.g. overworld &lt;-&gt; building interior or cave).
    /// </summary>
    internal int CarryAcross(ActorId carrier, in Spot newCarrierSpot, Vector3 newEyeLocal, Vector3 newForward)
    {
        EnsureOriginSynced();
        int moved = Active.CarryAcross(carrier, in newCarrierSpot, newEyeLocal, newForward);
        if (moved > 0 && ReferenceEquals(Active, overworld)) dirty = true;
        return moved;
    }

    /// <summary>
    /// Transfers every object currently held by <paramref name="carrier"/> between the overworld and a separate
    /// space (<see cref="SpatialSession"/> boundary), preserving exact object id, <see cref="CarriedObjectState.LiftedFrom"/>,
    /// occupied hands, and impact-deduplication counters without emitting a spurious drop notice.
    /// </summary>
    internal List<string> TransferHeldBetweenSpaces(
        ActorId carrier,
        bool toSeparate,
        in Spot newCarrierSpot,
        Vector3 newEyeLocal,
        Vector3 newForward)
    {
        EnsureOriginSynced();
        List<string> movedIds = [];
        Carrying? source = toSeparate ? overworld : separate;
        Carrying? dest = toSeparate ? separate : overworld;
        if (source is null || dest is null) return movedIds;

        CarryState srcState = source.Read();
        List<CarriedObjectState> heldByCarrier = [];
        for (int i = 0; i < srcState.Objects.Count; i++)
        {
            CarriedObjectState obj = srcState.Objects[i];
            if (obj.Phase == CarryPhase.Held && obj.Carrier == carrier)
                heldByCarrier.Add(obj);
        }
        if (heldByCarrier.Count == 0) return movedIds;

        CarryState dstState = dest.Read();
        List<CarriedObjectState> mergedObjects = [.. dstState.Objects];
        ulong mergedNextImpactId = Math.Max(dstState.NextImpactId, srcState.NextImpactId);

        suppressingLostCarry = true;
        try
        {
            for (int i = 0; i < heldByCarrier.Count; i++)
            {
                CarriedObjectState item = heldByCarrier[i];
                movedIds.Add(item.Id);
                source.Remove(item.Id);
                mergedObjects.RemoveAll(existing => string.Equals(existing.Id, item.Id, StringComparison.Ordinal));
                mergedObjects.Add(item with
                {
                    Spot = newCarrierSpot,
                    LastSafeSpot = newCarrierSpot,
                    LinearVelocity = Vector3.Zero,
                    AngularVelocity = Vector3.Zero,
                });
            }
        }
        finally
        {
            suppressingLostCarry = false;
        }

        dest.Restore(new CarryState(mergedNextImpactId, mergedObjects));
        dest.CarryAcross(carrier, in newCarrierSpot, newEyeLocal, newForward);
        dirty = true;
        return movedIds;
    }

    /// <summary>
    /// Relocates any separate-space carryable object whose <see cref="Spot.Place"/> still holds a stale or fallback
    /// place (such as <see cref="WorldThingsModule.SeparatePlaceName"/>) to <paramref name="newPlace"/> once the
    /// concrete space (e.g. <c>dungeon:&lt;name&gt;</c>) becomes available (#13267).
    /// </summary>
    internal int RebindSeparatePlace(string newPlace)
    {
        if (separate is null || string.IsNullOrWhiteSpace(newPlace)) return 0;
        CarryState current = separate.Read();
        int changed = 0;
        for (int i = 0; i < current.Objects.Count; i++)
        {
            CarriedObjectState obj = current.Objects[i];
            if (!string.Equals(obj.Spot.Place, newPlace, StringComparison.Ordinal)
                || (isSeparatePlace(obj.LastSafeSpot.Place) && !string.Equals(obj.LastSafeSpot.Place, newPlace, StringComparison.Ordinal)))
            {
                changed++;
            }
        }
        if (changed == 0) return 0;

        List<CarriedObjectState> rebound = new(current.Objects.Count);
        for (int i = 0; i < current.Objects.Count; i++)
        {
            CarriedObjectState obj = current.Objects[i];
            Spot nextSpot = string.Equals(obj.Spot.Place, newPlace, StringComparison.Ordinal)
                ? obj.Spot
                : obj.Spot with { Place = newPlace };
            Spot nextSafe = isSeparatePlace(obj.LastSafeSpot.Place) && !string.Equals(obj.LastSafeSpot.Place, newPlace, StringComparison.Ordinal)
                ? obj.LastSafeSpot with { Place = newPlace }
                : obj.LastSafeSpot;
            rebound.Add(obj with { Spot = nextSpot, LastSafeSpot = nextSafe });
        }

        separate.Restore(new CarryState(current.NextImpactId, rebound));
        return changed;
    }

    /// <summary>Steps loose carryable physics for the active space.</summary>
    internal void Step(float seconds, in CarryHand hand, ulong collisionVersion = 0UL)
    {
        if (disposed) return;
        EnsureOriginSynced();
        Active.Step(seconds, in hand, collisionVersion);
    }

    /// <summary>Applies an Engine <see cref="WorldOriginCommitReceipt"/> to overworld simulated bodies without drift.</summary>
    internal void RebaseOrigin(WorldOriginCommitReceipt receipt)
    {
        if (disposed) return;
        overworld.RebaseOrigin(receipt);
        lastAppliedOrigin = (
            lastAppliedOrigin.X - (long)Math.Round(receipt.LocalDelta.X),
            lastAppliedOrigin.Y - (long)Math.Round(receipt.LocalDelta.Y),
            lastAppliedOrigin.Z - (long)Math.Round(receipt.LocalDelta.Z));
    }

    /// <summary>Reconciles manual <see cref="WorldFrame.Commit"/> shifts that did not emit an Engine receipt.</summary>
    internal void EnsureOriginSynced()
    {
        if (disposed) return;
        (long X, long Y, long Z) current = frame.Origin;
        if (current == lastAppliedOrigin) return;
        Vector3 localDelta = new(
            lastAppliedOrigin.X - current.X,
            lastAppliedOrigin.Y - current.Y,
            lastAppliedOrigin.Z - current.Z);
        lastAppliedOrigin = current;
        overworld.MoveOrigin(localDelta);
    }

    /// <summary>
    /// Reads plain-value persisted overworld <see cref="CarryState"/>. While inside a separate space, any loose
    /// object currently held by the player is projected onto the overworld continuation spot so saving before
    /// returning preserves it cleanly on reload (#13267).
    /// </summary>
    internal CarryState Read(Spot? continuationOverworldSpot = null)
    {
        EnsureOriginSynced();
        CarryState ow = overworld.Read();
        if (!IsSeparateNow || separate is null)
            return ow;

        CarryState sep = separate.Read();
        ulong nextImpactId = Math.Max(ow.NextImpactId, sep.NextImpactId);
        List<CarriedObjectState>? merged = null;

        for (int i = 0; i < sep.Objects.Count; i++)
        {
            CarriedObjectState obj = sep.Objects[i];
            if (obj.Phase != CarryPhase.Held || obj.Carrier != playerActor)
                continue;

            Spot targetSpot = ResolveContinuationSpot(obj, continuationOverworldSpot);
            CarrySpec spec = SpecOf(obj.Id);
            Quaternion rot = spec.KeepUpright
                ? Quaternion.Identity
                : Quaternion.CreateFromAxisAngle(Vector3.UnitY, targetSpot.Yaw);
            Spot liftedFrom = obj.LiftedFrom is Spot lifted && !isSeparatePlace(lifted.Place)
                ? lifted
                : targetSpot;

            CarriedObjectState projected = obj with
            {
                Spot = targetSpot,
                Rotation = rot,
                LinearVelocity = Vector3.Zero,
                AngularVelocity = Vector3.Zero,
                LastSafeSpot = targetSpot,
                SupportId = null,
                ReachedHold = false,
                LiftedFrom = liftedFrom,
            };
            merged ??= [.. ow.Objects];
            merged.RemoveAll(existing => string.Equals(existing.Id, projected.Id, StringComparison.Ordinal));
            merged.Add(projected);
        }

        if (merged is null)
            return nextImpactId == ow.NextImpactId ? ow : new CarryState(nextImpactId, ow.Objects);

        merged.Sort(static (a, b) => string.CompareOrdinal(a.Id, b.Id));
        return new CarryState(nextImpactId, merged);
    }

    private Spot ResolveContinuationSpot(CarriedObjectState held, Spot? explicitContinuation)
    {
        Spot candidate = explicitContinuation
            ?? locations?.ContinuationSpotOf(locationsPlayer ?? playerActor)
            ?? (held.LiftedFrom is Spot lifted && !isSeparatePlace(lifted.Place)
                ? lifted
                : new Spot(WorldThingsModule.PlaceName, Vector3.Zero));
        string place = string.IsNullOrWhiteSpace(candidate.Place) || isSeparatePlace(candidate.Place)
            ? WorldThingsModule.PlaceName
            : candidate.Place;
        return new Spot(place, candidate.Feet, candidate.Yaw);
    }

    /// <summary>Restores persisted overworld <see cref="CarryState"/>.</summary>
    internal void Restore(CarryState saved)
    {
        ArgumentNullException.ThrowIfNull(saved);
        EnsureOriginSynced();
        overworld.Restore(saved);
        dirty = false;
    }

    /// <summary>Saves current overworld <see cref="CarryState"/> under <see cref="SaveManifest.WorldCarrying"/>.</summary>
    internal bool SaveNow(Spot? continuationOverworldSpot = null)
    {
        if (saveSlot is null) return false;
        CarryState state = Read(continuationOverworldSpot);
        bool ok = saveSlot.Save(state);
        if (ok) dirty = false;
        return ok;
    }

    /// <summary>Saves only when persisted overworld carry state changed since the last save.</summary>
    internal bool SaveIfUnsaved() => !dirty || saveSlot is null || SaveNow();

    /// <summary>Restores persisted overworld <see cref="CarryState"/> from <see cref="SaveManifest.WorldCarrying"/> when present.</summary>
    internal SaveRestoreOutcome RestoreFromSave()
    {
        if (saveSlot is null) return SaveRestoreOutcome.Absent;
        SaveRestoreDecision<CarryState> restored = saveSlot.Restore();
        if (restored.Outcome == SaveRestoreOutcome.Restored && restored.State is CarryState state)
            Restore(state);
        return restored.Outcome;
    }

    /// <summary>Clears all tracked loose objects and recorded impacts (for full restart).</summary>
    internal void Restart()
    {
        recordedImpacts.Clear();
        overworld.Restore(new CarryState(1UL, []));
        separate?.Restore(new CarryState(1UL, []));
        dirty = true;
        SaveNow();
    }

    /// <summary>Concise diagnostic readout for <c>craft.things.carry</c>.</summary>
    internal string Readout()
    {
        string? held = CarriedByPlayer;
        string phase = held is not null && TryGetPose(held, out CarryPose pose) ? pose.Phase.ToString() : "none";
        return string.Create(CultureInfo.InvariantCulture,
            $"tracked={Active.Count} overworld={overworld.Count} held={held ?? "none"} hands={PlayerOccupiedHands} phase={phase} impacts={recordedImpacts.Count} saves={saveSlot?.Saves ?? 0}");
    }

    // --- ICarryRules ---

    public CarrySpec SpecOf(string id) => specOf(id);

    public string? WhyCannotLift(ActorId carrier, string id, in CarrySpec spec) =>
        spec.Mass > CarryableCatalog.MaxLiftMassKg ? CarryableCatalog.TooHeavyMessage : null;

    public string? WhyCannotAct(ActorId carrier, string id, CarryAction action) =>
        customActRefusal?.Invoke(carrier, id, action);

    public float ThrowImpulse(ActorId carrier, string id, in CarrySpec spec) =>
        MathF.Min(spec.Mass * CarryableCatalog.ThrowImpulsePerKg, CarryableCatalog.MaxThrowImpulseNs);

    public float MaxThrowSpeed(ActorId carrier, string id, in CarrySpec spec) =>
        CarryableCatalog.MaxThrowSpeedMps;

    public float ThrowLift(ActorId carrier, string id, in CarrySpec spec) =>
        CarryableCatalog.ThrowLiftMps;

    public float CarrierRadius(ActorId carrier) => CarryableCatalog.CarrierBodyRadiusMetres;

    public bool HandsAvailable(ActorId carrier, Hands hands)
    {
        if (carrier != playerActor) return true;

        Hands busy = Hands.None;
        Doing? doing = playerDoingOf?.Invoke();
        if (heldHands is not null && heldSpecOf is not null)
        {
            HeldSample right = heldHands.Sample(Hands.Right, doing);
            if (!right.IsStowed && !string.IsNullOrEmpty(right.Shown))
            {
                HeldItemSpec rSpec = heldSpecOf(right.Shown);
                busy |= rSpec.Occupies;
                if (heldHands.IsWorking)
                    busy |= Hands.Both;
            }

            HeldSample left = heldHands.Sample(Hands.Left, doing);
            if (!left.IsStowed && !left.IsYielded && !string.IsNullOrEmpty(left.Shown))
            {
                HeldItemSpec lSpec = heldSpecOf(left.Shown);
                busy |= lSpec.Occupies != Hands.None ? lSpec.Occupies : Hands.Left;
            }
        }

        if (doing is not null)
        {
            if (!doing.IsFree(Hands.Right)) busy |= Hands.Right;
            if (!doing.IsFree(Hands.Left)) busy |= Hands.Left;
        }

        if (isHandBusy?.Invoke() == true)
            busy |= Hands.Both;

        return (busy & hands) == Hands.None;
    }

    public Blow? BlowOf(in CarryImpact impact)
    {
        if (impact.HitActor is null) return null;
        if (impact.ImpactSpeed < CarryableCatalog.MinBlowSpeedMps) return null;
        double momentum = impact.Mass * impact.ImpactSpeed;
        if (momentum < CarryableCatalog.MinBlowImpulseNs) return null;

        double raw = Math.Round(momentum * CarryableCatalog.BlowDamagePerMomentum);
        double damage = Math.Clamp(raw, CarryableCatalog.MinBlowDamage, CarryableCatalog.MaxBlowDamage);
        string cause = impact.Phase == CarryPhase.Airborne || impact.ThrownBy.HasValue
            ? CarryableCatalog.ThrownObjectBlowCause
            : CarryableCatalog.FallingObjectBlowCause;
        return new Blow(damage, cause, impact.ThrownBy);
    }

    public void OnImpact(in CarryImpact impact)
    {
        recordedImpacts.Add(impact);
        if (overworld.Contains(impact.Id) || (separate is not null && separate.Contains(impact.Id))) dirty = true;
        OnImpactRecorded?.Invoke(impact);
    }

    public void OnCarried(ActorId carrier, string id, in Spot liftedFrom, in Spot now)
    {
        if (overworld.Contains(id) || carrier == playerActor) dirty = true;
        OnCarriedMoved?.Invoke(carrier, id, liftedFrom, now);
    }

    public void OnLostCarry(ActorId carrier, string id, CarryLostReason reason, string? message)
    {
        if (suppressingLostCarry) return;
        if (overworld.Contains(id) || carrier == playerActor) dirty = true;
        OnLostCarryNotice?.Invoke(carrier, id, reason, message);
    }

    public void OnStateChanged(string id, CarryPhase from, CarryPhase to, in CarryPose pose)
    {
        if (overworld.Contains(id)
            || (separate is not null && separate.Contains(id) && (from == CarryPhase.Held || to == CarryPhase.Held)))
        {
            dirty = true;
        }
        OnObjectStateChanged?.Invoke(id, from, to, pose);
    }

    // --- IRosterRules ---

    public Ground GroundAt(in Spot spot)
    {
        bool separateNow = IsSeparateNow;
        bool spotIsSeparate = isSeparatePlace(spot.Place);
        if (separateNow != spotIsSeparate)
            return Ground.Elsewhere;
        if (spotIsSeparate)
            return Ground.Ready;
        if (groundCheck is not null)
            return groundCheck(spot);
        return Ground.Ready;
    }

    public Vector3 SceneOffset(string place) =>
        isSeparatePlace(place) ? Vector3.Zero : frame.ToLocal(Vector3.Zero);

    public bool Together(string place, string other) =>
        string.Equals(place, other, StringComparison.Ordinal)
        || (!isSeparatePlace(place) && !isSeparatePlace(other));

    public Spot Innermost(in Spot at) => at;

    public bool Within(string place, string around) => Together(place, around);

    public Spot? Room(ActorId who, in Spot near, BodySize body) => near;

    public void CatchUp(ActorId who, Actor actor, in Lapse lapse) { }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        separate?.Dispose();
        separate = null;
        overworld.Dispose();
    }

    internal static bool DefaultIsSeparatePlace(string place) =>
        string.Equals(place, WorldThingsModule.SeparatePlaceName, StringComparison.Ordinal)
        || string.Equals(place, "apart", StringComparison.Ordinal)
        || place.StartsWith("debug-room:", StringComparison.Ordinal)
        || place.StartsWith("room:", StringComparison.Ordinal)
        || place.StartsWith("apart:", StringComparison.Ordinal)
        || place.StartsWith("dungeon:", StringComparison.Ordinal);
}
