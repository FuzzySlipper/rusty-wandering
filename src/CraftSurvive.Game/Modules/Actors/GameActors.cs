using System.Globalization;
using System.Numerics;
using CraftSurvive.Game.Modules.Creatures;
using CraftSurvive.Game.Modules.People;
using CraftSurvive.Game.Modules.Places;
using CraftSurvive.Game.Modules.Player;
using CraftSurvive.Game.Modules.Rpg;
using CraftSurvive.Game.Modules.Sky;
using CraftSurvive.Game.Modules.Survival;
using CraftSurvive.Game.Modules.Wildlife;
using CraftSurvive.Game.Modules.World;
using Rusty.Engine;
using Rusty.Engine.Entities;
using Rusty.Engine.Mechanics;
using Rusty.Engine.Persistence;
using RustyWorlds.Actors;
using RustyWorlds.Living;
using RustyWorlds.Moving;
using RustyWorlds.Places;
using RustyWorlds.Time;
using RustyWorlds.Walking;

namespace CraftSurvive.Game.Modules.Actors;

/// <summary>
/// Everyone in the world who can be hurt or lost, by Rusty Worlds' actors (#12607): the ledger of what has happened to them,
/// the roster of who is here, the one way to be harmed, the one save that keeps it, and the one place that pays for a kill.
/// The animals are such actors, those that graze and those that hunt (#12608), the people of the towns (#12611), and the player.
///
/// It keeps time by the world's clock, in seconds of play, and runs before anyone who moves or strikes: whoever is hurt
/// heals, and whoever was sent off or called comes and goes. What an animal is like comes from <see cref="WildlifeActors"/>,
/// and what being hurt means for the player from <see cref="PlayerVitals"/>.
/// </summary>
internal sealed class GameActors : IProductModule, IActorMaker<ActorChanges, string>, IRosterRules, IHarmRules, IBodyRules, ITimeRules
{
    /// <summary>The land with the caves beneath it, which the player walks into: one ground, by its world metres.</summary>
    internal const string Land = "land";

    /// <summary>A separate space that nobody but the player is ever in.</summary>
    private const string Apart = "apart";

    /// <summary>Someone hurt until almost nothing is left is whole again after this many days.</summary>
    internal const double DaysToHeal = 2;

    /// <summary>What has changed is saved this often, in update steps, and a kill at once.</summary>
    internal const long SaveIntervalSteps = 300;

    /// <summary>The save falls this many steps before the player's continuation's, clear of the clock's and of survival's (#10907).</summary>
    private const long SaveOffsetSteps = 50;

    /// <summary>When the clock is this much further on than the update took, time has passed at once: the player slept or travelled.</summary>
    private const double PassedAtOnceSeconds = 1;

    private static readonly TrackId HealthTrack = TrackId.Parse("health");
    private static readonly StatId MostHealth = StatId.Parse("most-health");

    private readonly ulong seed;
    private readonly PlayerController player;
    private readonly WalkingCreatureSpace walking;
    private readonly Func<WorldTime> clock;
    private readonly ProductSaveSlot<LedgerState<ActorChanges, string>> slot;
    private readonly List<ActorId> hurt = [];
    private Roster? roster;
    private Harm? harm;
    private Bodies? bodies;
    private Clock? bodyClock;
    private Sides? sides;
    private Airway? airway;
    private Func<(PlayerAirwaySnapshot? Snapshot, double FallbackAirSeconds)>? prepareAirwayRestore;
    private Action? beforeBodyClockStep;
    private Action<double>? onPlayerDrowningHurt;
    private ConditionState? pendingPlayerCondition;
    private double? pendingFallbackAir;
    private bool changed;
    private long lastSaveStep = long.MinValue;

    internal GameActors(IEngineContext engine, ProductStore store, SaveIdentity identity, PlayerController player, WalkingCreatureSpace walking, Func<WorldTime> clock)
    {
        seed = identity.Seed;
        this.player = player ?? throw new ArgumentNullException(nameof(player));
        this.walking = walking ?? throw new ArgumentNullException(nameof(walking));
        this.walking.Rebased += () => roster?.OriginMoved();
        this.clock = clock ?? throw new ArgumentNullException(nameof(clock));
        slot = new ProductSaveSlot<LedgerState<ActorChanges, string>>(engine, store, SaveManifest.ActorLedger, new ActorLedgerCodec(identity));
        EntityStore.Register(EngineComponentTypes.Transform);
        Ledger = new Ledger<ActorChanges, string>(this);
        Player = Ledger.Know(ActorOrigin.Named("player"));
    }

    internal EntityStore EntityStore { get; } = new();

    internal Ledger<ActorChanges, string> Ledger { get; }

    internal bool Started => roster is not null;

    internal Roster Roster => roster ?? throw new InvalidOperationException("the actors have not started");

    internal Harm Harm => harm ?? throw new InvalidOperationException("the actors have not started");

    /// <summary>Shared body-condition simulation driving oxygen gauges and drowning effects on <see cref="BodyClock"/> (#13244).</summary>
    internal Bodies Bodies => bodies ?? throw new InvalidOperationException("the actors have not started");

    /// <summary>Shared <see cref="Clock"/> advancing <see cref="Bodies"/> and <see cref="Roster"/> with exact due-event stopping (#13244).</summary>
    internal Clock BodyClock => bodyClock ?? throw new InvalidOperationException("the actors have not started");

    /// <summary>What one thinks of another (#12610): which animals fight each other.</summary>
    internal Sides Sides => sides ?? throw new InvalidOperationException("the actors have not started");

    /// <summary>Who has yielded beside the ledger (<see cref="RustyWorlds.Actors.Yields"/>, #13266): wildlife never yields; plumbed cleanly for Strikes.</summary>
    internal Yields Yields { get; } = new();

    internal ActorId Player { get; private set; }

    /// <summary>The space of its own that the player is in, a loaded dungeon's or a debug room's, where creatures can live in it.</summary>
    internal Func<CreatureSpace?>? SeparateSpace { get; set; }

    /// <summary>The space the player is in: the walking session, a separate space's, or none for a separate space that holds no creatures.</summary>
    internal CreatureSpace? PlayerSpace => player.InSeparateSpace ? SeparateSpace?.Invoke() : walking;

    /// <summary>Someone has died, whatever killed them. Their body lies where they fell.</summary>
    internal event Action<ActorId, Actor>? Died;

    /// <summary>Someone who was here is going, dead or alive, and takes all their parts along.</summary>
    internal event Action<ActorId, Actor>? Left;

    /// <summary>What an animal is like, once the wildlife has read its kinds.</summary>
    internal WildlifeActors? Wildlife { get; set; }

    /// <summary>Who the people of the towns are, once there are towns.</summary>
    internal TownFolk? Folk { get; set; }

    /// <summary>How long someone takes to heal from almost nothing, in days: endless for none at all, as a test may want.</summary>
    internal double HealingDays { get; set; } = DaysToHeal;

    /// <summary>Optional <see cref="IRosterRules.GroundAt"/> override while <see cref="RustyWorlds.Roads.RoadTravel"/> is active (#13196).</summary>
    internal Func<Spot, Ground?>? GroundOverride { get; set; }

    /// <summary>Optional <see cref="IRosterRules.Directed"/> lookup for <see cref="RustyWorlds.Roads.Journeys"/> (#13196).</summary>
    internal Func<ActorId, string, double, Spot?>? DirectedLookup { get; set; }

    /// <summary>Optional <see cref="IRosterRules.Room"/> lookup for <see cref="RustyWorlds.Roads.Journeys.CouldCome"/> (#13196).</summary>
    internal Func<ActorId, Spot, BodySize, Spot?>? RoomLookup { get; set; }

    /// <summary>Shared <see cref="RustyWorlds.Places.Atlas"/> backing <see cref="IRosterRules.Together"/>, <see cref="IRosterRules.Within"/>, and <see cref="IRosterRules.Innermost"/> (#13416).</summary>
    internal Atlas? Atlas { get; set; }

    /// <summary>Shared <see cref="Modules.Places.WorldLocations"/> authority governing player crossings and live residency (#13416).</summary>
    internal WorldLocations? WorldLocations { get; set; }

    /// <summary>When true, <see cref="Start"/> leaves the player <see cref="Presence.Away"/> until a cold-landing crossing lands them (#13416).</summary>
    internal bool DeferInitialPlayerPlacement { get; set; }

    /// <summary>When true, skips syncing the player's body transform into <see cref="Roster"/> while <see cref="RustyWorlds.Roads.RoadTravel"/> owns the player's position (#13196).</summary>
    internal Func<bool>? SuppressPlayerFollow { get; set; }

    /// <summary>What the last kill paid, in words.</summary>
    internal string LastPay { get; private set; } = "";

    /// <summary>
    /// Binds shared <see cref="Airway"/> and its persistence/sync callbacks to <see cref="Bodies"/>, <see cref="Harm"/>,
    /// and <see cref="BodyClock"/> (#13244). Safe to call either before or after <see cref="Start"/>.
    /// </summary>
    internal void BindAirway(
        Airway airwayOwner,
        Func<(PlayerAirwaySnapshot? Snapshot, double FallbackAirSeconds)> prepareRestore,
        Action<double>? onDrowningHurt = null,
        Action? beforeClockStep = null)
    {
        airway = airwayOwner ?? throw new ArgumentNullException(nameof(airwayOwner));
        prepareAirwayRestore = prepareRestore ?? throw new ArgumentNullException(nameof(prepareRestore));
        onPlayerDrowningHurt = onDrowningHurt;
        beforeBodyClockStep = beforeClockStep;

        if (roster is not null && bodies is not null)
        {
            (PlayerAirwaySnapshot? saved, double fallbackAir) = prepareAirwayRestore();
            if (saved is not null)
            {
                airway.Restore(saved.Airway);
                if (saved.PlayerCondition is not null && roster.TryGet(Player, out Actor? livePlayer))
                {
                    RestorePlayerAirTrack(livePlayer, saved.PlayerCondition);
                }
            }
            else if (roster.TryGet(Player, out Actor? livePlayer)
                && livePlayer.TryGet(out StatsComponent? stats)
                && stats.TryGetTrack(PlayerAirway.AirTrack, out Track? track))
            {
                double clamped = Math.Clamp(fallbackAir, track.Minimum, track.MaximumValue);
                double diff = clamped - track.Current;
                if (Math.Abs(diff) > 1e-9d) bodies.Change(Player, PlayerAirway.AirGauge, diff);
            }
        }
    }

    /// <summary>Captures the player's current <see cref="ConditionState"/> (oxygen gauge, depletion mark, and active drowning effect) for persistence (#13244).</summary>
    internal ConditionState? CapturePlayerCondition() =>
        roster is not null && roster.TryGet(Player, out Actor? actor) ? Condition.Read(actor) : null;

    /// <summary>Advances the body clock and roster by <paramref name="seconds"/> in one stretch (long-vs-short equivalence, #13244).</summary>
    internal void AdvanceBodyClock(double seconds)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(seconds);
        if (bodyClock is null || roster is null)
            throw new InvalidOperationException("the actors have not started");
        if (seconds > 0d)
            bodyClock.Step(seconds);
        roster.Step(bodyClock.Now);
    }

    /// <summary>Resets the player's oxygen track to <paramref name="airSeconds"/> and clears any gradual drowning effect (respawn/restart, #13244).</summary>
    internal void ResetPlayerAir(double airSeconds)
    {
        if (roster is null || bodies is null) return;
        airway?.Clear(Player);
        bodies.EndAll(Player, static effect => PlayerAirway.IsKnownEffectSame(effect.Kind.Same), Ending.CauseGone);
        if (roster.TryGet(Player, out Actor? actor)
            && actor.TryGet(out StatsComponent? stats)
            && stats.TryGetTrack(PlayerAirway.AirTrack, out Track? track))
        {
            double clamped = Math.Clamp(airSeconds, track.Minimum, track.MaximumValue);
            double diff = clamped - track.Current;
            if (Math.Abs(diff) > 1e-9d) bodies.Change(Player, PlayerAirway.AirGauge, diff);
        }
    }

    public void Start()
    {
        if (roster is not null) return;
        LedgerState<ActorChanges, string>? saved = slot.Restore() is { Outcome: SaveRestoreOutcome.Restored, State: LedgerState<ActorChanges, string> state } ? state : null;
        if (saved is not null)
        {
            Ledger.Restore(saved);
            Player = Ledger.Know(ActorOrigin.Named("player"));
        }

        PlayerAirwaySnapshot? savedAirway = null;
        pendingPlayerCondition = null;
        pendingFallbackAir = null;
        if (prepareAirwayRestore is not null)
        {
            (savedAirway, double fallbackAir) = prepareAirwayRestore();
            if (savedAirway is not null)
                pendingPlayerCondition = savedAirway.PlayerCondition;
            else
                pendingFallbackAir = fallbackAir;
        }

        double start = Math.Max(clock().Seconds, savedAirway?.ClockSeconds ?? 0d);
        roster = new Roster(EntityStore, Ledger, this, start);
        harm = new Harm(Ledger, roster, this);
        bodies = new Bodies(Ledger, roster, harm, this);
        sides = new Sides(Ledger, roster, WildlifeSides.Between);
        bodyClock = new Clock(this,
        [
            new Steady("bodies", stretch =>
            {
                if (stretch.Doing is not null)
                {
                    if (stretch.To > roster.Now)
                    {
                        roster.Pass(stretch.To);
                    }
                    else
                    {
                        foreach (ActorId who in roster.Awake)
                            if (roster.TryGet(who, out Actor? actor)) bodies.Live(who, actor, stretch.To);
                    }
                }
                else
                {
                    foreach (ActorId who in roster.Awake)
                        if (roster.TryGet(who, out Actor? actor)) bodies.Live(who, actor, stretch.To);
                    HealThoseHere(stretch.From, stretch.To);
                    if (stretch.To > roster.Now)
                        roster.Lived(stretch.To);
                }
            }),
            new Due("bodies", () => bodies.Next, bodies.Happen),
        ], new ClockState(start));
        // The player begins again where nobody was about: the dead they left are gone, and the living are off about their day.
        foreach (LedgerEntry<ActorChanges, string> entry in saved?.Entries ?? [])
        {
            if (entry.Fate == Fate.Dead) roster.ClearBody(entry.Id);
            else if (entry.Where is { Kind: WhereKind.At }) roster.Send(entry.Id, null);
        }

        if (!DeferInitialPlayerPlacement)
            FollowPlayer();
        roster.Step(roster.Now);
        if (savedAirway is not null)
            airway?.Restore(savedAirway.Airway);
        pendingPlayerCondition = null;
        pendingFallbackAir = null;
        player.Vitals.Join(harm, Player);
    }

    /// <summary>When <see langword="true"/>, <see cref="ExpeditionAutosave"/> schedules periodic and teardown saves instead of standalone timers.</summary>
    internal bool AutosaveManaged { get; set; }

    public void Update(ProductStep step)
    {
        player.Vitals.Step = step.Step;
        if (SuppressPlayerFollow?.Invoke() != true)
            FollowPlayer();
        beforeBodyClockStep?.Invoke();
        // The clock can be set back for a look at the light; for the actors it stands still until it is past where it was.
        double before = bodyClock!.Now, now = Math.Max(before, Math.Max(Roster.Now, clock().Seconds));
        double delta = now - before;
        if (delta > step.ElapsedSeconds + PassedAtOnceSeconds)
        {
            _ = bodyClock.Begin("jump", delta);
            bodyClock.Pass();
            Roster.Place();
        }
        else if (delta > 0d)
        {
            bodyClock.Step(delta);
        }
        Roster.Step(Math.Max(now, Roster.Now));
        if (AutosaveManaged) return;
        if (lastSaveStep == long.MinValue) lastSaveStep = step.Step - SaveOffsetSteps;
        else if (step.Step - lastSaveStep >= SaveIntervalSteps)
        {
            lastSaveStep = step.Step;
            Save();
        }
    }

    /// <summary>A fresh session over the same world: what has happened to whom stays, as the world's other saves do.</summary>
    public void Restart()
    {
    }

    public void Dispose()
    {
        if (!AutosaveManaged) Save();
    }

    /// <summary>The name the actors know a space by.</summary>
    internal string PlaceOf(CreatureSpace space) => space == walking ? Land : space.Name;

    /// <summary>These come now, each as hurt as they are by today, to where somebody has found a place for them.</summary>
    internal Actor[] Call(string place, IReadOnlyCollection<Placing> there) => Roster.Call(Ledger, place, there);

    /// <summary>These go home now, each as hurt as they are, and may be called again at once.</summary>
    internal void SendHome(IReadOnlyCollection<ActorId> those) => Roster.SendHome(those);

    /// <summary>Test aid: leaves someone here so many points of health, and at least one.</summary>
    internal void SetHealth(ActorId who, int points)
    {
        if (!Roster.TryGet(who, out Actor? actor)) return;
        Track health = HealthOf(actor);
        health.SetCurrent(Math.Clamp(points, 1, health.MaximumValue));
        Remember(who, actor);
        changed = true;
    }

    /// <summary>Something is so that the save has yet to say.</summary>
    internal void Changed() => changed = true;

    /// <summary>Saves everyone something has happened to, if anything has since the last time.</summary>
    internal bool Save()
    {
        if (!changed) return true;
        if (!slot.Save(Kept())) return false;
        changed = false;
        return true;
    }

    /// <summary>Someone's health, whoever they are.</summary>
    internal static Track HealthOf(Actor actor) => HealthOf(actor.Get<StatsComponent>());

    internal static Track HealthOf(StatsComponent numbers) => numbers.GetTrack(HealthTrack);

    /// <summary>The numbers of someone who has this much health at most, and what was left of it when they were last seen.</summary>
    internal static StatsComponent Numbers(double most, int? left)
    {
        StatsComponent numbers = new();
        Stat whole = new(most);
        numbers.AddStat(MostHealth, whole);
        Track health = new(whole);
        numbers.AddTrack(HealthTrack, health);
        if (left is int points) health.SetCurrent(Math.Min(points, most));
        return numbers;
    }

    /// <summary>How the ledger and its save stand, for a readout.</summary>
    internal string Readout()
    {
        LedgerState<ActorChanges, string> kept = Kept();
        return string.Create(CultureInfo.InvariantCulture,
            $"here={Roster.Here.Count} hurt={kept.Entries.Count(entry => entry.Kept?.Health is not null)} usedUp={kept.Entries.Count(entry => entry.Kept?.Used is not null)} short={kept.Herds.Count(herd => herd.Members.Count < herd.Began)} restore={slot.RestoreOutcome} saves={slot.Saves} failure={slot.LastFailure ?? "none"}");
    }

    /// <summary>Everything the save keeps: herds that only pass through are no part of the world, and the player has a save of their own.</summary>
    private LedgerState<ActorChanges, string> Kept()
    {
        LedgerState<ActorChanges, string> all = Ledger.Read();
        bool Stays(string herd) => Wildlife?.Passes(herd) != true;
        return all with
        {
            Entries = [.. all.Entries.Where(entry => entry.Id != Player && (entry.Origin.Kind != OriginKind.Born || Stays(entry.Origin.Name)))],
            Herds = [.. all.Herds.Where(herd => Stays(herd.Key))],
        };
    }

    void IActorMaker<ActorChanges, string>.Make(ActorId who, Actor actor, ActorOrigin origin, ActorChanges? kept, string? notes)
    {
        actor.Add(new Doing());
        if (who == Player)
        {
            actor.Add(new Body(new BodySize(PlayerConstants.CapsuleRadius, PlayerConstants.StandingHeight)));
            if (!player.Vitals.Numbers.TryGetTrack(PlayerAirway.AirTrack, out Track? airTrack))
            {
                airTrack = new Track(SurvivalRules.MaximumBreathSeconds);
                player.Vitals.Numbers.AddTrack(PlayerAirway.AirTrack, airTrack);
            }
            actor.Add(player.Vitals.Numbers);
            Condition.Give(actor, pendingPlayerCondition, PlayerAirway.ResolveEffectKind, [PlayerAirway.AirGauge]);
            if (pendingPlayerCondition is null && pendingFallbackAir is double fallbackAir)
            {
                airTrack.SetCurrent(Math.Clamp(fallbackAir, airTrack.Minimum, airTrack.MaximumValue));
            }
            return;
        }

        if (origin.Kind == OriginKind.Born) (Wildlife ?? throw new InvalidOperationException("the wildlife has not started")).Make(actor, origin, kept);
        else if (origin.Kind == OriginKind.Made || origin.Name.StartsWith("road:", StringComparison.Ordinal))
        {
            actor.Add(new Body(new BodySize(PlayerConstants.CapsuleRadius, PlayerConstants.StandingHeight)));
            actor.Add(Numbers(TownFolk.MostHealth, kept?.Health));
        }
        else
        {
            StatsComponent numbers = Numbers(TownFolk.MostHealth, kept?.Health);
            actor.Add(numbers);
            (Folk ?? throw new InvalidOperationException("the towns have not started")).Make(actor, origin, HealthOf(numbers), kept?.AfraidUntil);
        }
    }

    ActorChanges? IActorMaker<ActorChanges, string>.Read(ActorId who, Actor actor, ActorOrigin origin)
    {
        if (who == Player) return null;
        Track health = HealthOf(actor);
        int? left = health.Current < health.MaximumValue ? (int)health.Current : null;
        UsedUp? used = actor.TryGet(out Reserve? reserve) ? reserve.Missing(Roster.Now) : null;
        double? afraidUntil = actor.TryGet(out Townsperson? one) ? one.StillAfraidUntil(Roster.Now) : null;
        MindSave? mind = actor.TryGet(out IMindPersistence? saveable) ? saveable.CaptureMindSave() : null;
        return left is null && used is null && afraidUntil is null && mind is null ? null : new ActorChanges(left, used, afraidUntil, mind);
    }

    /// <summary>The land is there while the player walks it, or while a crossing lands onto it. Another space is only ever spoken of while it is loaded.</summary>
    Ground IRosterRules.GroundAt(in Spot spot)
    {
        if (GroundOverride?.Invoke(spot) is Ground overridden)
            return overridden;
        if (WorldLocations is { } loc && loc.IsCrossingTargetReady(spot))
            return Ground.Ready;
        return spot.Place != Land || walking.Live ? Ground.Ready : Ground.Elsewhere;
    }

    /// <summary>Maps world coordinates in <see cref="Land"/> into the active session's local frame for <see cref="Strikes"/> barriers (#13109).</summary>
    Vector3 IRosterRules.SceneOffset(string place) => IsOverworldPlace(place) ? walking.ToLocal(Vector3.Zero) : Vector3.Zero;

    /// <summary>Overworld places (<see cref="Land"/>, <c>overworld</c>, buildings, and caves) share one walking scene; separate spaces stay isolated (#13267, #13416).</summary>
    bool IRosterRules.Together(string place, string other)
    {
        if (string.Equals(place, other, StringComparison.Ordinal)) return true;
        if (Atlas is not null && Atlas.Find(place) is not null && Atlas.Find(other) is not null)
            return Atlas.Together(place, other);
        return IsOverworldPlace(place) && IsOverworldPlace(other);
    }

    bool IRosterRules.Within(string place, string around)
    {
        if (string.Equals(place, around, StringComparison.Ordinal)) return true;
        if (Atlas is not null && Atlas.Find(place) is not null && Atlas.Find(around) is not null)
            return Atlas.Within(place, around);
        return IsOverworldPlace(place) && IsOverworldPlace(around);
    }

    Spot IRosterRules.Innermost(in Spot at) =>
        Atlas is not null && Atlas.Find(at.Place) is not null ? Atlas.Innermost(at) : at;

    private static bool IsOverworldPlace(string place) =>
        string.Equals(place, Land, StringComparison.Ordinal)
        || string.Equals(place, "overworld", StringComparison.Ordinal)
        || place.StartsWith("building:", StringComparison.Ordinal)
        || place.StartsWith("cave:", StringComparison.Ordinal);

    Spot? IRosterRules.Directed(ActorId who, string director, double moment) => DirectedLookup?.Invoke(who, director, moment);

    /// <summary>Whoever calls someone here has found their place already; road journeys may supply a room check for <c>CouldCome</c>.</summary>
    Spot? IRosterRules.Room(ActorId who, in Spot near, BodySize body) => RoomLookup is not null ? RoomLookup(who, near, body) : near;

    void IRosterRules.CatchUp(ActorId who, Actor actor, in Lapse lapse)
    {
        bodies?.CatchUp(who, actor, lapse);
        Heal(who, actor, lapse.Now - lapse.Elapsed, lapse.Now, isPast: true);
    }

    void IRosterRules.Came(ActorId who, Actor actor) => Remember(who, actor);

    void IRosterRules.Going(ActorId who, Actor actor, Parting parting)
    {
        if (parting != Parting.Asleep) Left?.Invoke(who, actor);
    }

    TrackId IHarmRules.Health => HealthTrack;

    /// <summary>The player goes down and comes round, and so do the people of the towns (#12612). Any animal can be killed.</summary>
    bool IHarmRules.Protects(ActorId who, ActorOrigin origin) => origin.Kind != OriginKind.Born;

    bool IHarmRules.MayHurt(ActorId who, Actor actor, in Blow blow) => who != Player || player.Vitals.MayBeHurt;

    Fate IHarmRules.WithoutHealth(ActorId who, Actor actor, Fate was, in Blow blow) => Fate.Dead;

    void IHarmRules.Hurt(ActorId who, Actor actor, in Blow blow, double lost)
    {
        if (who == Player)
        {
            player.Vitals.WasHurt();
            if (PlayerAirway.IsDrowningCause(blow.Cause))
                onPlayerDrowningHurt?.Invoke(lost);
            return;
        }

        changed = true;
        if (Roster.PresenceOf(who) != Presence.Away) Remember(who, actor);
    }

    /// <summary>What follows from a death, whatever killed them: the herd is told, the player who did it is paid, and it is saved with that.</summary>
    void IHarmRules.FateChanged(in FateChange change, Actor actor)
    {
        bodies?.FateChanged(change, actor);
        if (change.Who == Player)
        {
            if (change.Is == Fate.Down) player.Vitals.WentDown();
            return;
        }

        changed = true;
        if (actor.TryGet(out Townsperson? one)) Folk!.FateChanged(one, change.Is);
        if (change.Is != Fate.Dead) return;
        Died?.Invoke(change.Who, actor);
        LastPay = "";
        // What animals do to each other is saved with the rest, in its turn.
        if (change.By != Player) return;
        // A debug room and what is killed in it are no part of the world.
        if (player.ActiveDebugRoom is null) Pay(change.Who, actor);
        Save();
    }

    /// <summary>The player is paid for a kill: experience, and what the body yields, drawn from who it was. Both are saved now.</summary>
    private void Pay(ActorId who, Actor actor)
    {
        if (!actor.TryGet(out Prey? prey)) return;
        ActorOrigin origin = Ledger.OriginOf(who);
        EncounterReward reward = EncounterResolutionRules.Reward(prey.Experience, prey.Loot,
            string.Create(CultureInfo.InvariantCulture, $"wildlife:{origin.Name}:{origin.Seed}"), KeyedDraws.For(seed));
        ProgressionOutcome progression = player.Progress.Award(reward);
        player.SaveContinuationNow();
        LastPay = string.Create(CultureInfo.InvariantCulture,
            $"xp={progression.Experience} drops={string.Join(",", reward.Drops.Select(drop => $"{drop.ItemId}:{drop.Quantity}"))}");
    }

    /// <summary>The player stands among the actors where they have got to, in whichever space they are.</summary>
    private void FollowPlayer()
    {
        if (WorldLocations is { Crossings.UnderWay: not null })
            return;
        if (WorldLocations is not null && Roster.PresenceOf(Player) == Presence.Away)
            return;

        string place;
        if (WorldLocations?.Authority.Of(Player) is { HasLiveBody: true, PlaceName: string authoritativePlace }
            && (player.InSeparateSpace == !string.Equals(authoritativePlace, Land, StringComparison.Ordinal)))
        {
            place = authoritativePlace;
        }
        else if (PlayerSpace is CreatureSpace space)
        {
            place = PlaceOf(space);
        }
        else if (player.InSeparateSpace && !string.IsNullOrWhiteSpace(player.CurrentPlace))
        {
            place = player.CurrentPlace;
        }
        else
        {
            place = Apart;
        }

        Vector3 feet = player.WorldFeetPosition;
        if (Roster.TryGet(Player, out _) && string.Equals(Roster.StandingOf(Player).Place, place, StringComparison.Ordinal))
            Roster.Walk(Player, feet, player.YawRadians);
        else
            Roster.Send(Player, Whereabouts.At(new Spot(place, feet, player.YawRadians)));
    }

    /// <summary>Has time heal someone who is here and hurt. The player has rules of their own for it.</summary>
    private void Remember(ActorId who, Actor actor)
    {
        if (who == Player) return;
        Track health = HealthOf(actor);
        if (health.Current < health.MaximumValue && !hurt.Contains(who)) hurt.Add(who);
    }

    /// <summary>
    /// Whoever is here and hurt heals as time goes by, until they are whole, dead or gone. What time does to those asleep is
    /// worked out when they wake.
    /// </summary>
    private void HealThoseHere(double from, double to)
    {
        for (int i = hurt.Count - 1; i >= 0; i--)
        {
            if (Roster.TryGet(hurt[i], out Actor? actor) && Ledger.FateOf(hurt[i]) != Fate.Dead)
            {
                if (Roster.PresenceOf(hurt[i]) == Presence.Awake) Heal(hurt[i], actor, from, to);
                Track health = HealthOf(actor);
                if (health.Current < health.MaximumValue) continue;
            }

            hurt.RemoveAt(i);
        }
    }

    /// <summary>
    /// Gives someone the whole points of health that a stretch of time brings, so many whether it comes in one piece or in
    /// many. Someone down gets none until they have lain there long enough, and gets up with their first.
    /// </summary>
    /// <param name="isPast">Whether they are being caught up with time that is over.</param>
    private void Heal(ActorId who, Actor actor, double from, double to, bool isPast = false)
    {
        if (who == Player || Ledger.FateOf(who) == Fate.Dead) return;
        if (Ledger.FateOf(who) == Fate.Down)
        {
            double up = Math.Max(from, Ledger.FateSince(who) + TownFolk.LiesSeconds);
            if (up > to) return;
            if (isPast) Roster.Reach(who, up);
            Harm.Heal(who, Math.Ceiling(HealthOf(actor).MaximumValue * TownFolk.UpAgainShare), "time");
            from = up;
        }

        double each = HealthOf(actor).MaximumValue / (HealingDays * WorldClock.DaySeconds);
        double points = Math.Floor(to * each) - Math.Floor(from * each);
        if (points > 0 && Harm.Heal(who, points, "time").Amount > 0) changed = true;
    }

    double IBodyRules.Mends(ActorId who, Actor actor) => 0d;

    double IBodyRules.Rate(ActorId who, Actor actor, GaugeKind gauge, double at) =>
        airway?.Rate(who, actor, gauge) ?? 0d;

    void IBodyRules.Reached(ActorId who, Actor actor, GaugeKind gauge, GaugeMark mark)
    {
        if (airway is not null && bodies is not null && harm is not null)
            airway.Reached(who, actor, gauge, mark, bodies, harm);
    }

    void IBodyRules.Recovered(ActorId who, Actor actor, GaugeKind gauge, GaugeMark mark)
    {
        if (airway is not null && bodies is not null)
            airway.Recovered(who, actor, gauge, mark, bodies);
    }

    private void RestorePlayerAirTrack(Actor livePlayer, ConditionState savedCondition)
    {
        if (bodies is null) return;
        GaugeState? airState = savedCondition.Gauges?.FirstOrDefault(static g => g.Kind == PlayerAirway.AirGauge.Name);
        if (airState is not null
            && livePlayer.TryGet(out StatsComponent? stats)
            && stats.TryGetTrack(PlayerAirway.AirTrack, out Track? track))
        {
            double diff = Math.Clamp(airState.Amount, track.Minimum, track.MaximumValue) - track.Current;
            if (Math.Abs(diff) > 1e-9d) bodies.Change(Player, PlayerAirway.AirGauge, diff);
        }
    }
}
