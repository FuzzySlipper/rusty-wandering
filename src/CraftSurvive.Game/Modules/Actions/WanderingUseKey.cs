using System.Numerics;
using CraftSurvive.Game.Modules.Things;
using Rusty.Engine;
using Rusty.Engine.Entities;
using RustyWorlds.Actors;
using RustyWorlds.Between;
using RustyWorlds.Commands;
using RustyWorlds.Handling;
using RustyWorlds.Places;
using RustyWorlds.Playing;
using RustyWorlds.Presentation;
using RustyWorlds.Walking;

namespace CraftSurvive.Game.Modules.Actions;

/// <summary>One action offered by the object or world feature the player is currently facing.</summary>
/// <param name="Id">Stable identifier of the use offer (e.g. <c>button</c>, <c>talk</c>, <c>gate</c>, <c>boat</c>, <c>enter</c>, <c>leave</c>).</param>
/// <param name="Label">Short player-facing label for the offer.</param>
/// <param name="Run">Performs the use and returns a refusal/outcome message, or null when handled silently.</param>
/// <param name="WhyNot">Optional refusal reason when this offer cannot be run right now (kept reachable in the use menu).</param>
/// <param name="Minded">True when somebody would mind this action so choosing it requires holding to confirm.</param>
internal readonly record struct UseOffer(string Id, string Label, Func<string?> Run, string? WhyNot = null, bool Minded = false);

/// <summary>
/// Thin Wandering adapter over <see cref="RustyWorlds.Handling.UseKey"/> (#11308, #12727):
/// delegates all tap-vs-hold timing, single-use immediate press, multi-use tap-on-release, hold-for-list,
/// and <see cref="UseKey.LetGo"/> cancellation directly to <see cref="RustyWorlds.Handling.UseKey"/> and
/// dispatches chosen uses through Wandering's shared <see cref="RustyWorlds.Playing.Actions"/> catalog.
/// </summary>
internal sealed class WanderingUseKey : IActorMaker<object, object>, IRosterRules, IUseRules, IDisposable
{
    internal const string FacedThingId = "faced";
    private const string PlaceName = "wandering";
    private static readonly BodySize PlayerBody = new(0.35f, 1.8f);
    private static readonly Shape FacedShape = new(new Extent(new(-0.15f, -0.15f, -0.15f), new(0.15f, 0.15f, 0.15f))) { Reach = 4.0f };

    private readonly ISpatialService spatial;
    private readonly Func<SpatialSession> currentSession;
    private readonly Func<Asked, Refusal?> wrappedAsk;
    private readonly EntityStore store = new();
    private readonly Ledger<object, object> ledger;
    private readonly Roster roster;
    private readonly ActorId playerActor;
    private readonly FacedUsables usables;

    private SpatialSession? boundSession;
    private Uses uses = null!;
    private Pointing pointing = null!;
    private UseKey useKey = null!;

    private readonly Func<Search?>? searchProvider;
    private readonly List<string> currentOfferIds = [];
    private readonly CommandsPage commandsPage = new();
    private CommandRing commandRing = null!;
    private string ringTitle = "Actions";
    private bool ringActive;
    private IReadOnlyList<UseOffer> currentOffers = [];
    private string? lastOutcome;
    private string lastUseSaid = string.Empty;
    private bool actedInCurrentUpdate;
    private bool disposed;

    internal WanderingUseKey(ISpatialService spatial, Func<SpatialSession> currentSession, Func<Asked, Refusal?> ask, Func<Search?>? searchProvider = null)
    {
        this.spatial = spatial ?? throw new ArgumentNullException(nameof(spatial));
        this.currentSession = currentSession ?? throw new ArgumentNullException(nameof(currentSession));
        this.searchProvider = searchProvider;
        ArgumentNullException.ThrowIfNull(ask);

        wrappedAsk = asked =>
        {
            actedInCurrentUpdate = true;
            return ask(asked);
        };

        store.Register(EngineComponentTypes.Transform);
        ledger = new Ledger<object, object>(this);
        roster = new Roster(store, ledger, this, now: 0d);
        ActorOrigin origin = ActorOrigin.Seeded(PlaceName, "player");
        roster.Belong(PlaceName, [new(origin, new Spot(PlaceName, Vector3.Zero))]);
        roster.Step(0d);
        playerActor = ledger.Know(origin);

        usables = new FacedUsables(store, this);
        BindSession(this.currentSession());
    }

    private void BindSession(SpatialSession session)
    {
        ringActive = false;
        commandRing?.Close();
        boundSession = session;
        Barriers barriers = new(spatial, session);
        uses = new Uses(ledger, roster, barriers, this, usables);
        pointing = new Pointing(uses, playerActor, new PointingTuning { Far = 4.0f });
        useKey = new UseKey(uses, pointing, playerActor, wrappedAsk)
        {
            Search = searchProvider?.Invoke(),
            WouldRefuse = WouldRefuseOffer,
        };
        commandRing = new CommandRing(new Ring("Actions", (RingLine?)null), _ => { }, _ => null)
        {
            OnPoint = tag =>
            {
                if (useKey is { Showing: not null } key && tag is >= 0 and int idx && idx < key.Shown.Count && idx != key.Chosen)
                    key.Move(idx - key.Chosen);
            },
        };
    }

    private Refusal? WouldRefuseOffer(string thingId, string verbName)
    {
        if (!string.Equals(thingId, FacedThingId, StringComparison.Ordinal))
            return null;
        for (int i = 0; i < currentOffers.Count; i++)
        {
            if (string.Equals(currentOffers[i].Id, verbName, StringComparison.OrdinalIgnoreCase))
                return currentOffers[i].WhyNot is { Length: > 0 } why ? new Refusal(RefusalKind.AgainstTheRules, why) : null;
        }
        return null;
    }

    private void EnsureLiveSession()
    {
        SpatialSession live = currentSession();
        if (!EqualityComparer<SpatialSession>.Default.Equals(live, boundSession))
            BindSession(live);
    }

    /// <summary>The underlying <see cref="RustyWorlds.Handling.UseKey"/> instance owning hold timing and list selection.</summary>
    internal UseKey Underlying => useKey;

    /// <summary>Shared <see cref="CommandsPage"/> publishing and handling <c>worlds.commands</c> radial intents (#13195, #13243).</summary>
    internal CommandsPage Page => commandsPage;

    /// <summary>Underlying <see cref="CommandRing"/> hosting the transient thing-use radial (#13243).</summary>
    internal CommandRing Ring => commandRing;

    /// <summary>Latest refusal or status sentence from the interactive use radial.</summary>
    internal string LastSaid => lastUseSaid;

    /// <summary>Offers currently shown after holding Use on a multi-use object; empty when no list is open.</summary>
    internal IReadOnlyList<Use> Shown => useKey.Shown;

    /// <summary>Whether a multi-use list is currently shown.</summary>
    internal bool ShowingList => useKey.Showing is not null;

    /// <summary>Writes <c>worldsCommands</c> projection facts for <c>worlds-commands.ts</c>, or null while no radial is open (#13195, #13243).</summary>
    internal uint WriteUseMenu(Rusty.Engine.UiValueBuilder values, string title = "Actions", Func<int, string>? numberLabel = null, string keys = "", bool types = true)
    {
        if (disposed)
            return commandsPage.Write(values, null);
        SyncCommandRing(title);
        if (!commandRing.IsOpen)
            return commandsPage.Write(values, null);
        return commandsPage.Write(values, commandRing, lastUseSaid, keys, numberLabel: numberLabel, types: types);
    }

    /// <summary>Handles incoming <c>worlds.commands</c> product payload intents with rule-9 and minded-hold validation (#13195, #13243).</summary>
    internal bool HandleUseInput(ReadOnlySpan<ProductInputEvent> input, out string? outcome)
    {
        outcome = null;
        if (disposed)
            return false;
        bool anyHandled = false;
        for (int i = 0; i < input.Length; i++)
        {
            ProductInputEvent ev = input[i];
            if (ev.ValueKind != InputValueKind.ProductPayload || !CommandsPage.Intent.Matches(ev))
                continue;
            SyncCommandRing();
            lastOutcome = null;
            if (!commandsPage.Do(commandRing, arranging: null, ev, out Refusal? refused))
                continue;
            anyHandled = true;
            if (refused is not null)
            {
                lastUseSaid = refused.Why;
                outcome = refused.Why;
            }
            else
            {
                lastUseSaid = string.Empty;
                outcome = lastOutcome;
            }
            SyncCommandRing();
        }
        return anyHandled;
    }

    private void SyncCommandRing(string? requestedTitle = null)
    {
        string title = string.IsNullOrWhiteSpace(requestedTitle) ? ringTitle : requestedTitle;
        if (useKey.Showing is not null && useKey.Shown.Count > 0)
        {
            if (!commandRing.IsOpen || !string.Equals(ringTitle, title, StringComparison.Ordinal))
            {
                int? preservedPointed = commandRing.IsOpen ? commandRing.Pointed : null;
                Ring useRing = Radial.OfUses(title, useKey, out int? defaultSlot, WorldThingsModule.UseVerbPlaces, WouldRefuseOffer, search: searchProvider?.Invoke());
                ringTitle = title;
                ringActive = false;
                commandRing.Open(useRing, held: false, defaultSlot: preservedPointed ?? defaultSlot, onClose: () =>
                {
                    if (ringActive)
                    {
                        ringActive = false;
                        if (useKey.Showing is not null)
                            useKey.Close();
                    }
                });
                ringActive = true;
            }
        }
        else if (commandRing.IsOpen)
        {
            ringActive = false;
            commandRing.Close();
        }
    }

    /// <summary>Verb IDs currently offered by the faced object(s) so shared <see cref="WanderingActions"/> accepts every offer.</summary>
    internal IReadOnlyList<string> CurrentOfferIds => currentOfferIds;

    public void Dispose()
    {
        if (disposed)
            return;
        disposed = true;
        store.Dispose();
    }

    /// <summary>Advances the real <see cref="UseKey"/> for one update using the player's current gaze and faced offers.</summary>
    internal (bool Acted, string? Outcome) Update(
        bool isDown,
        float elapsedSeconds,
        Vector3 eyes,
        Vector3 forward,
        Func<IReadOnlyList<UseOffer>> gatherOffers)
    {
        ArgumentNullException.ThrowIfNull(gatherOffers);
        EnsureLiveSession();

        Vector3 lookDir = forward.LengthSquared() > 1e-6f ? Vector3.Normalize(forward) : -Vector3.UnitZ;
        Vector3 feet = eyes - Vector3.UnitY * (PlayerBody.Height * 0.92f);
        roster.Walk(playerActor, feet, MathF.Atan2(lookDir.X, -lookDir.Z));

        currentOffers = gatherOffers();
        currentOfferIds.Clear();
        for (int i = 0; i < currentOffers.Count; i++)
            currentOfferIds.Add(currentOffers[i].Id);
        usables.Sync(currentOffers, eyes + lookDir * 0.15f);
        pointing.Look(new Gaze(eyes, lookDir));

        actedInCurrentUpdate = false;
        lastOutcome = null;
        _ = useKey.Update(isDown, MathF.Max(0f, elapsedSeconds));
        SyncCommandRing();
        if (commandRing.IsOpen && commandRing.Update() is Refusal gone)
        {
            lastUseSaid = gone.Why;
            if (string.IsNullOrEmpty(lastOutcome)) lastOutcome = gone.Why;
        }
        return (actedInCurrentUpdate || useKey.Showing is not null, lastOutcome);
    }

    /// <summary>Runs the currently offered use matching <paramref name="verbId"/> (invoked by shared <see cref="WanderingActions"/>).</summary>
    internal string? ExecuteOffer(string? verbId)
    {
        if (currentOffers.Count == 0)
            return null;

        UseOffer chosen = currentOffers[0];
        if (!string.IsNullOrEmpty(verbId))
        {
            foreach (UseOffer offer in currentOffers)
            {
                if (string.Equals(offer.Id, verbId, StringComparison.OrdinalIgnoreCase))
                {
                    chosen = offer;
                    break;
                }
            }
        }

        lastOutcome = chosen.Run();
        return lastOutcome;
    }

    /// <summary>Cancels any pending hold on focus loss or menu handoff without firing a tap.</summary>
    internal void LetGo()
    {
        useKey.LetGo();
        commandRing.Lose();
    }

    // --- IActorMaker<object, object> ---
    public void Make(ActorId who, Actor actor, ActorOrigin origin, object? kept, object? notes) =>
        actor.Add(new Body(PlayerBody));

    public object? Read(ActorId who, Actor actor, ActorOrigin origin) => null;

    // --- IRosterRules ---
    public Ground GroundAt(in Spot spot) => Ground.Ready;
    public Spot? Room(ActorId who, in Spot near, BodySize body) => near;
    public void CatchUp(ActorId who, Actor actor, in Lapse lapse) { }
    public Vector3 SceneOffset(string place) => Vector3.Zero;
    public bool Together(string place, string other) => true;
    public Spot Innermost(in Spot at) => at;
    public bool Within(string place, string around) => true;

    // --- IUseRules ---
    public float Reach(ActorId who, Actor actor) => 4.0f;
    public void Told(in Used used) { }
    public void Warn(string what) { }

    /// <summary>Exposes the currently faced world interaction(s) as one <see cref="Usable"/> for <see cref="Pointing"/> and <see cref="UseKey"/>.</summary>
    private sealed class FacedUsables : IUsables, IOffersUses
    {
        private readonly Actor actor;
        private readonly List<Verb> verbs = [];
        private readonly List<Use> usesList = [];
        private Usable? current;

        internal FacedUsables(EntityStore store, WanderingUseKey owner)
        {
            _ = owner;
            EntityId entity = store.Create();
            actor = new Actor(store, entity);
            actor.Give(this);
        }

        public IReadOnlyList<Verb> Verbs => verbs;

        internal void Sync(IReadOnlyList<UseOffer> offers, Vector3 at)
        {
            verbs.Clear();
            usesList.Clear();
            if (offers.Count == 0)
            {
                current = null;
                return;
            }

            foreach (UseOffer offer in offers)
            {
                Verb verb = new(offer.Id, offer.Label);
                verbs.Add(verb);
                usesList.Add(new Use(verb, offer.Label) { WhyNot = offer.WhyNot, Minded = offer.Minded });
            }

            current = new Usable(FacedThingId, actor, new Placed(at, 0f, FacedShape));
        }

        public void Offer(in Asking asking, List<Use> into) => into.AddRange(usesList);

        public string? Do(in Asking asking, Verb verb) => null;

        public void Near(ActorId who, Vector3 at, float reach, List<Usable> into)
        {
            if (current is Usable usable)
                into.Add(usable);
        }

        public bool TryGet(string id, out Usable usable)
        {
            if (current is Usable active && string.Equals(id, FacedThingId, StringComparison.Ordinal))
            {
                usable = active;
                return true;
            }

            usable = default;
            return false;
        }
    }
}
