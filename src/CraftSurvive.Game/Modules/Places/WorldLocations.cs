using System.Numerics;
using CraftSurvive.Game.Modules.World;
using Rusty.Engine;
using RustyWorlds.Actors;
using RustyWorlds.Places;
using RustyWorlds.Roads;

namespace CraftSurvive.Game.Modules.Places;

/// <summary>
/// Wandering Years' unified location &amp; crossing authority (#13416): owns one shared <see cref="RustyWorlds.Places.Atlas"/>,
/// <see cref="RustyWorlds.Places.Edges"/>, <see cref="RustyWorlds.Places.Crossings"/>, and <see cref="RustyWorlds.Places.Locations"/>
/// over <see cref="GameActors"/> and <see cref="RoadTravel"/>, routing dungeon, debug-room, separate-space, cold-landing, and
/// road step-down crossings atomically through <see cref="ICrossingRules.Moved"/> and persisting
/// <see cref="Locations.Read"/>/<see cref="Locations.Restore"/> under <see cref="SaveManifest.PlayerLocations"/>.
/// </summary>
internal sealed class WorldLocations : ICrossingRules
{
    /// <summary>Canonical outermost land place name (matches <c>GameActors.Land</c> and <c>PlayerRecovery.OverworldPlace</c>).</summary>
    internal const string DefaultOutermostPlace = "land";

    private readonly Ledger ledger;
    private readonly Roster roster;
    private readonly ActorId player;
    private readonly ProductSaveSlot<LocationState>? saveSlot;
    private readonly Dictionary<Trip, ActiveCrossing> activeCrossings = [];

    private ICrossingRules? roadRules;
    private Locations authority;
    private bool dirty;

    internal WorldLocations(
        Ledger ledger,
        Roster roster,
        ActorId player,
        IEngineContext? engine = null,
        ProductStore? store = null,
        SaveIdentity? identity = null,
        string outermostPlace = DefaultOutermostPlace)
    {
        this.ledger = ledger ?? throw new ArgumentNullException(nameof(ledger));
        this.roster = roster ?? throw new ArgumentNullException(nameof(roster));
        this.player = player;
        OutermostPlace = string.IsNullOrWhiteSpace(outermostPlace) ? DefaultOutermostPlace : outermostPlace;

        Atlas = new Atlas();
        Atlas.Outermost(OutermostPlace);
        Edges = new Edges(Atlas, roster);
        Crossings = new Crossings(player, Atlas, roster, Edges, this);
        authority = new Locations(Atlas, ledger, roster, Crossings);

        if (engine is not null && store is not null && identity is SaveIdentity saveId)
            saveSlot = new ProductSaveSlot<LocationState>(engine, store, SaveManifest.PlayerLocations, new LocationStateCodec(saveId));
    }

    internal string OutermostPlace { get; }

    internal ActorId Player => player;

    internal Atlas Atlas { get; }

    internal Edges Edges { get; }

    internal Crossings Crossings { get; }

    /// <summary>The single authoritative <see cref="Locations"/> instance over <see cref="Atlas"/>, <see cref="Ledger"/>, <see cref="Roster"/>, <see cref="Crossings"/>, and active <see cref="RoadTravel"/>.</summary>
    internal Locations Authority => authority;

    /// <summary>Whether persisted <see cref="LocationState"/> has unsaved changes.</summary>
    internal bool Unsaved => dirty;

    /// <summary>Raised whenever <see cref="Authority"/> is rebound (for instance when <see cref="RoadTravel"/> attaches or detaches).</summary>
    internal event Action<Locations>? AuthorityChanged;

    /// <summary>
    /// Raised atomically inside <see cref="ICrossingRules.Moved"/> after the player and party have been moved to their settled
    /// spots and <see cref="Crossings.Returns"/> has been updated, and strictly BEFORE <see cref="Edges"/> notifications and
    /// <see cref="IGetsReady.Arrived"/> unload the old spatial session.
    /// </summary>
    internal event Action<Trip, IReadOnlyList<Arrival>>? CrossingCommitted;

    /// <summary>Authoritative location of <paramref name="who"/>.</summary>
    internal Location Of(ActorId who) => authority.Of(who);

    /// <summary>Authoritative location of the player.</summary>
    internal Location PlayerLocation => authority.Of(player);

    /// <summary>Whether the player currently has a live resident body in the scene (false during map travel or while away).</summary>
    internal bool HasLivePlayerBody => authority.HasLiveBody(player);

    /// <summary>Whether the player is currently inside an apart place (dungeon, debug room, or separate space).</summary>
    internal bool IsPlayerInApartPlace => authority.Of(player).InApartPlace;

    /// <summary>Immediate return spot outside the player's current apart place, or null when on outermost ground.</summary>
    internal Spot? PlayerReturnSpot => authority.ReturnSpotOf(player);

    /// <summary>Outermost-ground continuation spot of the player (current spot on outermost ground, or outermost return spot when inside apart places).</summary>
    internal Spot? PlayerContinuationSpot => authority.ContinuationSpotOf(player);

    /// <summary>
    /// Whether <paramref name="spot"/> lies on the destination ground of an in-flight <see cref="WorldLocations"/> crossing
    /// (for instance returning from a separate dungeon/debug room to <c>land</c> while open-world creatures are still paused, #13416).
    /// </summary>
    internal bool IsCrossingTargetReady(in Spot spot) =>
        Crossings.UnderWay is Trip trip
        && activeCrossings.ContainsKey(trip)
        && Atlas.Find(spot.Place) is not null
        && Atlas.Together(trip.Place, spot.Place);

    /// <summary>Binds or detaches <see cref="RoadTravel"/> and its road-landing <see cref="ICrossingRules"/> on this shared authority.</summary>
    internal void BindTravel(RoadTravel? travel, ICrossingRules? roadCrossingRules = null)
    {
        roadRules = roadCrossingRules;
        authority = new Locations(Atlas, ledger, roster, Crossings, travel);
        AuthorityChanged?.Invoke(authority);
    }

    /// <summary>
    /// Ensures an apart place named <paramref name="name"/> exists in <see cref="Atlas"/> under <paramref name="aroundPlace"/>
    /// at <paramref name="at"/>. Re-registers cleanly if an unloaded empty place with the same name is re-entered at a new entrance.
    /// </summary>
    internal Place EnsureApartPlace(string name, string aroundPlace, Vector3 at)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(aroundPlace);

        Place around = Atlas.Find(aroundPlace)
            ?? throw new InvalidOperationException($"Surrounding place '{aroundPlace}' is not registered in Atlas.");

        if (Atlas.Find(name) is Place existing)
        {
            if (existing.Joined)
                throw new InvalidOperationException($"Place '{name}' is already registered as a joined place.");
            if (existing.Around == around && Vector3.DistanceSquared(existing.At, at) <= 1e-4f)
                return existing;
            if (!string.Equals(roster.Where(player)?.Place, name, StringComparison.Ordinal))
            {
                try
                {
                    Atlas.Remove(existing);
                    return Atlas.Apart(name, around, at);
                }
                catch (InvalidOperationException)
                {
                    return existing;
                }
            }
            return existing;
        }

        return Atlas.Apart(name, around, at);
    }

    /// <summary>Reads the recorded apart-place return stack for saving alongside the ledger.</summary>
    internal LocationState Read() => authority.Read();

    /// <summary>Restores a saved apart-place return stack before completing a cold-landing save load.</summary>
    internal void Restore(LocationState? state)
    {
        authority.Restore(state);
        dirty = false;
    }

    /// <summary>Restores <see cref="LocationState"/> from <see cref="SaveManifest.PlayerLocations"/> when present.</summary>
    internal SaveRestoreOutcome Start()
    {
        if (saveSlot is null) return SaveRestoreOutcome.Absent;
        SaveRestoreDecision<LocationState> restored = saveSlot.Restore();
        if (restored.Outcome == SaveRestoreOutcome.Restored && restored.State is LocationState state)
            Restore(state);
        return restored.Outcome;
    }

    /// <summary>Saves the current <see cref="LocationState"/> under <see cref="SaveManifest.PlayerLocations"/>.</summary>
    internal bool SaveNow()
    {
        if (saveSlot is null) return false;
        bool ok = saveSlot.Save(Read());
        if (ok) dirty = false;
        return ok;
    }

    /// <summary>Saves only when the apart-place return stack changed since the last save.</summary>
    internal bool SaveIfUnsaved() => !dirty || saveSlot is null || SaveNow();

    /// <summary>Clears recorded apart-place return entries for a fresh restart.</summary>
    internal void Restart()
    {
        authority.Restore(new LocationState([]));
        dirty = true;
        SaveNow();
    }

    /// <summary>
    /// Begins an asynchronous or immediate crossing through <see cref="Crossings"/> using custom crossing callbacks.
    /// Returns a refusal string immediately if <see cref="Crossings.Ask"/> refused, leaving all state untouched.
    /// </summary>
    internal string? BeginCrossing(
        Trip trip,
        IGetsReady ready,
        Func<Trip, string?>? refuses = null,
        Func<Traveller, Spot, IReadOnlyList<Arrival>, Spot?>? findRoom = null,
        Action<Trip, IReadOnlyList<Arrival>>? applyMoved = null)
    {
        ArgumentNullException.ThrowIfNull(trip);
        ArgumentNullException.ThrowIfNull(ready);

        ActiveCrossing ctx = new(ready, refuses, findRoom, applyMoved);
        activeCrossings[trip] = ctx;
        string? refusal = Crossings.Ask(trip);
        if (refusal is not null)
            activeCrossings.Remove(trip);
        return refusal;
    }

    /// <summary>
    /// Atomically enters an apart place (dungeon, debug room, or separate space) via <see cref="Crossings"/>.
    /// Registers the apart place in <see cref="Atlas"/>, records <paramref name="returnSpot"/> on commit, runs
    /// <paramref name="applyMoved"/> and <see cref="CrossingCommitted"/> inside <see cref="ICrossingRules.Moved"/>
    /// before <paramref name="onArrived"/>, and leaves everything untouched on any refusal or <see cref="TripOutcome.NoRoom"/>.
    /// </summary>
    internal TripEnd CrossIntoApartPlace(
        string why,
        string apartPlace,
        Spot destination,
        Spot? returnSpot = null,
        string? aroundPlace = null,
        Func<Trip, string?>? refuses = null,
        Func<Traveller, Spot, IReadOnlyList<Arrival>, Spot?>? findRoom = null,
        Action<Trip, IReadOnlyList<Arrival>>? applyMoved = null,
        Action? onArrived = null,
        Action? onFailed = null)
    {
        string parent = string.IsNullOrWhiteSpace(aroundPlace) ? OutermostPlace : aroundPlace;
        Spot? currentSpot = authority.SpotOf(player);
        Vector3 anchor = (returnSpot ?? currentSpot)?.Feet ?? Vector3.Zero;
        EnsureApartPlace(apartPlace, parent, anchor);

        Spot? explicitReturn = returnSpot is Spot ret && Atlas.Find(ret.Place) is not null ? ret : null;
        Spot? throughDoor = explicitReturn is null && currentSpot is Spot cur && Atlas.Find(cur.Place) is not null ? cur : null;

        TripEnd? ended = null;
        Trip trip = new(why, destination)
        {
            HoldsWorld = true,
            ReturnTo = explicitReturn,
            Through = throughDoor,
            Then = end => ended = end,
        };

        return ExecuteImmediateCrossing(trip, refuses, findRoom, applyMoved, onArrived, onFailed, () => ended);
    }

    /// <summary>
    /// Atomically leaves the current apart place via <see cref="Crossings"/>, returning to <paramref name="explicitTarget"/>
    /// or the authoritative <see cref="Locations.ReturnSpotOf"/> / <see cref="Locations.ContinuationSpotOf"/>.
    /// Runs <paramref name="applyMoved"/> and <see cref="CrossingCommitted"/> inside <see cref="ICrossingRules.Moved"/>
    /// strictly BEFORE <paramref name="onArrived"/> unloads the old spatial session.
    /// </summary>
    internal TripEnd CrossOutOfApartPlace(
        string why,
        Spot? explicitTarget = null,
        Func<Trip, string?>? refuses = null,
        Func<Traveller, Spot, IReadOnlyList<Arrival>, Spot?>? findRoom = null,
        Action<Trip, IReadOnlyList<Arrival>>? applyMoved = null,
        Action? onArrived = null,
        Action? onFailed = null)
    {
        Spot target = explicitTarget
            ?? authority.ReturnSpotOf(player)
            ?? authority.ContinuationSpotOf(player)
            ?? new Spot(OutermostPlace, Vector3.Zero);

        if (Atlas.Find(target.Place) is null)
            target = new Spot(OutermostPlace, target.Feet, target.Turn);

        TripEnd? ended = null;
        Trip trip = new(why, target)
        {
            HoldsWorld = true,
            Then = end => ended = end,
        };

        return ExecuteImmediateCrossing(trip, refuses, findRoom, applyMoved, onArrived, onFailed, () => ended);
    }

    /// <summary>
    /// Completes a cold-landing save load onto <paramref name="target"/> via <see cref="Crossings"/>, preserving any restored
    /// apart-place return stack when landing inside that apart place or clearing it when landing on outermost ground.
    /// </summary>
    internal TripEnd ColdLand(
        Spot target,
        string why = "save-load",
        Func<Trip, string?>? refuses = null,
        Func<Traveller, Spot, IReadOnlyList<Arrival>, Spot?>? findRoom = null,
        Action<Trip, IReadOnlyList<Arrival>>? applyMoved = null,
        Action? onArrived = null,
        Action? onFailed = null)
    {
        if (Atlas.Find(target.Place) is null)
            throw new InvalidOperationException($"Cold-landing target place '{target.Place}' is not registered in Atlas.");

        TripEnd? ended = null;
        Trip trip = new(why, target)
        {
            HoldsWorld = true,
            Then = end => ended = end,
        };

        return ExecuteImmediateCrossing(trip, refuses, findRoom, applyMoved, onArrived, onFailed, () => ended);
    }

    private TripEnd ExecuteImmediateCrossing(
        Trip trip,
        Func<Trip, string?>? refuses,
        Func<Traveller, Spot, IReadOnlyList<Arrival>, Spot?>? findRoom,
        Action<Trip, IReadOnlyList<Arrival>>? applyMoved,
        Action? onArrived,
        Action? onFailed,
        Func<TripEnd?> readEnded)
    {
        ImmediateReady ready = new(onArrived, onFailed);
        string? immediateRefusal = BeginCrossing(trip, ready, refuses, findRoom, applyMoved);
        if (immediateRefusal is not null)
        {
            onFailed?.Invoke();
            return new TripEnd(TripOutcome.Refused, immediateRefusal);
        }

        Crossings.Step();
        return readEnded() ?? new TripEnd(TripOutcome.NeverReady, "Crossing did not settle.");
    }

    // --- ICrossingRules ---

    string? ICrossingRules.Refuses(Trip trip) =>
        activeCrossings.TryGetValue(trip, out ActiveCrossing? ctx)
            ? ctx.Refuses?.Invoke(trip)
            : roadRules?.Refuses(trip);

    IGetsReady ICrossingRules.MakeReady(Trip trip) =>
        activeCrossings.TryGetValue(trip, out ActiveCrossing? ctx)
            ? new TrackedGetsReady(this, trip, ctx.Ready)
            : roadRules?.MakeReady(trip) ?? new ImmediateReady(null, null);

    void ICrossingRules.Party(Trip trip, List<Traveller> along)
    {
        if (!activeCrossings.ContainsKey(trip))
            roadRules?.Party(trip, along);
    }

    double? ICrossingRules.Follows(Trip trip, ActorId who, float far) =>
        activeCrossings.ContainsKey(trip) ? null : roadRules?.Follows(trip, who, far);

    bool ICrossingRules.GivesUp(ActorId who, double waited) =>
        roadRules?.GivesUp(who, waited) ?? waited >= 5d;

    Spot? ICrossingRules.Room(in Traveller who, in Spot near, IReadOnlyList<Arrival> taken)
    {
        if (Crossings.UnderWay is Trip trip && activeCrossings.TryGetValue(trip, out ActiveCrossing? ctx))
            return ctx.FindRoom is not null ? ctx.FindRoom(who, near, taken) : near;
        return roadRules is not null ? roadRules.Room(who, near, taken) : near;
    }

    ActorId? ICrossingRules.AlsoFits(Trip trip, IReadOnlyList<Arrival> taken) =>
        activeCrossings.ContainsKey(trip) ? null : roadRules?.AlsoFits(trip, taken);

    Spot ICrossingRules.Settles(in Traveller who, in Spot found) =>
        Crossings.UnderWay is Trip trip && activeCrossings.ContainsKey(trip)
            ? found
            : (roadRules?.Settles(who, found) ?? found);

    void ICrossingRules.Moved(Trip trip, IReadOnlyList<Arrival> arrivals)
    {
        dirty = true;
        if (activeCrossings.TryGetValue(trip, out ActiveCrossing? ctx))
        {
            ctx.ApplyMoved?.Invoke(trip, arrivals);
            CrossingCommitted?.Invoke(trip, arrivals);
            return;
        }

        roadRules?.Moved(trip, arrivals);
        CrossingCommitted?.Invoke(trip, arrivals);
    }

    private sealed class ActiveCrossing(
        IGetsReady ready,
        Func<Trip, string?>? refuses,
        Func<Traveller, Spot, IReadOnlyList<Arrival>, Spot?>? findRoom,
        Action<Trip, IReadOnlyList<Arrival>>? applyMoved)
    {
        internal IGetsReady Ready { get; } = ready;
        internal Func<Trip, string?>? Refuses { get; } = refuses;
        internal Func<Traveller, Spot, IReadOnlyList<Arrival>, Spot?>? FindRoom { get; } = findRoom;
        internal Action<Trip, IReadOnlyList<Arrival>>? ApplyMoved { get; } = applyMoved;
    }

    private sealed class TrackedGetsReady(WorldLocations owner, Trip trip, IGetsReady inner) : IGetsReady
    {
        public Readiness Look() => inner.Look();

        public void Arrived()
        {
            owner.activeCrossings.Remove(trip);
            inner.Arrived();
        }

        public void LetGo()
        {
            owner.activeCrossings.Remove(trip);
            inner.LetGo();
        }
    }

    private sealed class ImmediateReady(Action? onArrived, Action? onFailed) : IGetsReady
    {
        public Readiness Look() => Readiness.Ready;
        public void Arrived() => onArrived?.Invoke();
        public void LetGo() => onFailed?.Invoke();
    }
}
