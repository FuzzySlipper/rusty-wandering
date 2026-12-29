using System.Globalization;
using System.Numerics;
using CraftSurvive.Game.Modules.Inventory;
using CraftSurvive.Game.Modules.Player;
using CraftSurvive.Game.Modules.Survival;
using Rusty.Engine;
using Rusty.Engine.Entities;
using RustyWorlds.Actors;
using RustyWorlds.Between;
using RustyWorlds.Containers;
using RustyWorlds.Handling;
using RustyWorlds.Places;
using RustyWorlds.Playing;
using RustyWorlds.Time;
using RustyWorlds.Walking;

namespace CraftSurvive.Game.Modules.Actions;

/// <summary>Post-use notification raised via <see cref="IUseRules.Told"/> after a pack item is consumed (including when the last item of a stack goes 1 → 0, #12730).</summary>
internal readonly record struct PackUseNotice(
    string ItemId,
    string ItemName,
    string Verb,
    ulong Count,
    string Message,
    int RemainingCount);

/// <summary>Outcome of attempting to use a pack item through <see cref="WanderingPackUses"/>.</summary>
internal readonly record struct PackUseResult(bool Succeeded, string Outcome, Refusal? Refusal);

/// <summary>
/// Wandering's pack item use engine backed by <see cref="RustyWorlds.Handling.PackUses"/>,
/// <see cref="RustyWorlds.Handling.Uses"/>, and <see cref="RustyWorlds.Time.PlayTime"/> (#12730):
/// <list type="bullet">
/// <item><c>Meat</c> and <c>Ration</c>: verb <c>eat</c>, <c>1.5 s</c> <c>Keeps</c> hold-up, refused when already full, <see cref="Verb.OneAtATime"/>.</item>
/// <item><c>Bandage</c>: verb <c>bandage</c>, <c>2.0 s</c> <c>Keeps</c> hold-up, refused at full health, <see cref="Verb.OneAtATime"/>.</item>
/// <item><c>Torch</c>: verb <c>place-torch</c>, <c>0.5 s</c> <c>Keeps</c> hold-up, refused with no reachable surface or while paused, <see cref="Verb.OneAtATime"/>.</item>
/// <item>Paused pack uses (<see cref="Uses.StandsStill"/>) apply immediately and accumulate owed hold-up time (<see cref="Uses.Owed"/>) that plays out once live play resumes and persists across saves (<see cref="Uses.Owe"/>).</item>
/// <item>Post-use notifications fire via <see cref="IUseRules.Told"/> even when the last item of a stack (<c>1 → 0</c>) is consumed.</item>
/// </list>
/// </summary>
internal sealed class WanderingPackUses : IPackUseRules, IContentRules, IUseRules, IActorMaker<object, object>, IRosterRules, IDisposable
{
    /// <summary>Settled hold-up duration after eating Meat or Ration (seconds of play, #12730).</summary>
    internal const float EatKeepSeconds = 1.5f;

    /// <summary>Settled hold-up duration after applying a Bandage (seconds of play, #12730).</summary>
    internal const float BandageKeepSeconds = 2.0f;

    /// <summary>Settled hold-up duration after placing a Torch (seconds of play, #12730).</summary>
    internal const float TorchKeepSeconds = 0.5f;

    internal const string EatVerbName = "eat";
    internal const string BandageVerbName = "bandage";
    internal const string PlaceTorchVerbName = "place-torch";

    internal const string AlreadyFullRefusal = "already full";
    internal const string AlreadyFullHealthRefusal = "already at full health";
    internal const string ResumeToPlaceTorchRefusal = "resume play to place a torch";

    private const string PlaceName = "wandering";
    private const string PlayerThingId = "player";
    private static readonly BodySize PlayerBody = new(0.35f, 1.8f);

    internal static readonly Verb EatVerb = new(EatVerbName, "Eat food from your pack") { Portions = true, OneAtATime = true };
    internal static readonly Verb BandageVerb = new(BandageVerbName, "Apply a bandage from your pack") { Portions = true, OneAtATime = true };
    internal static readonly Verb PlaceTorchVerb = new(PlaceTorchVerbName, "Place a torch from your pack") { Portions = true, OneAtATime = true };
    private static readonly IReadOnlyList<Verb> AllVerbs = [EatVerb, BandageVerb, PlaceTorchVerb];

    private readonly ISpatialService spatial;
    private readonly Func<SpatialSession> currentSession;
    private readonly PlayerController player;
    private readonly InventoryModule inventory;
    private readonly SurvivalModule survival;
    private readonly Func<bool> isPaused;
    private readonly Func<bool> isHardHeld;
    private readonly Func<Vector3?, bool> hasTorchSurface;
    private readonly Func<Vector3?, (bool Placed, string Outcome)> placeTorchAtAim;

    private readonly EntityStore actorStore = new();
    private readonly Ledger<object, object> ledger;
    private readonly Roster roster;
    private readonly RustyWorlds.Handling.Things things;
    private readonly Contents contents;
    private readonly RustyWorlds.Handling.People people;
    private readonly PlayTime playTime;
    private readonly ActorId playerActor;
    private readonly HoldsThings playerPack;
    private readonly PackUses packUses;

    private SpatialSession? boundSession;
    private Uses uses = null!;
    private Vector3? pendingTorchDirection;
    private string lastTorchOutcome = string.Empty;
    private string? lastToldOutcome;
    private bool disposed;

    internal WanderingPackUses(
        ISpatialService spatial,
        Func<SpatialSession> currentSession,
        PlayerController player,
        InventoryModule inventory,
        SurvivalModule survival,
        Func<bool> isPaused,
        Func<bool> isHardHeld,
        Func<Vector3?, bool> hasTorchSurface,
        Func<Vector3?, (bool Placed, string Outcome)> placeTorchAtAim)
    {
        this.spatial = spatial ?? throw new ArgumentNullException(nameof(spatial));
        this.currentSession = currentSession ?? throw new ArgumentNullException(nameof(currentSession));
        this.player = player ?? throw new ArgumentNullException(nameof(player));
        this.inventory = inventory ?? throw new ArgumentNullException(nameof(inventory));
        this.survival = survival ?? throw new ArgumentNullException(nameof(survival));
        this.isPaused = isPaused ?? throw new ArgumentNullException(nameof(isPaused));
        this.isHardHeld = isHardHeld ?? throw new ArgumentNullException(nameof(isHardHeld));
        this.hasTorchSurface = hasTorchSurface ?? throw new ArgumentNullException(nameof(hasTorchSurface));
        this.placeTorchAtAim = placeTorchAtAim ?? throw new ArgumentNullException(nameof(placeTorchAtAim));

        actorStore.Register(EngineComponentTypes.Transform);
        ledger = new Ledger<object, object>(this);
        roster = new Roster(actorStore, ledger, this, now: 0d);
        ActorOrigin origin = ActorOrigin.Seeded(PlaceName, PlayerThingId);
        roster.Belong(PlaceName, [new(origin, new Spot(PlaceName, Vector3.Zero))]);
        roster.Step(0d);
        playerActor = ledger.Know(origin);

        things = new RustyWorlds.Handling.Things(actorStore, this, static _ => { });
        contents = new Contents(things, ledger, roster, this.inventory.Holdings.Containers, this);
        people = new RustyWorlds.Handling.People(roster, PlayerBody, _ => PlayerThingId);

        playerPack = new HoldsThings(contents, this.inventory.Holdings.Pack, playerActor);
        packUses = new PackUses(contents, this);

        // Attach the player's HoldsThings and PackUses directly onto the player's actor in the roster.
        if (roster.TryGet(playerActor, out Actor? standing) && standing is not null)
        {
            standing.Give(playerPack);
            standing.Give(packUses);
        }

        playTime = new PlayTime();
        // #12787 (RustyWorlds 0.1.33-dev+): split pause (alsoByHand: false, lets pack uses run and pass their
        // hold-up time directly) from hard holds (title, town conversation, world map, diagnostic time freeze).
        playTime.Holds("the pause", () => this.isPaused(), alsoByHand: false);
        playTime.Holds("world-held", () => this.isHardHeld(), alsoByHand: true);
        playTime.Takes(Verb.AtIt, () => uses is not null && uses.Busy(playerActor));

        BindSession(this.currentSession(), carriedOwed: 0f);
    }

    /// <summary>Underlying shared <see cref="RustyWorlds.Handling.Uses"/> instance.</summary>
    internal Uses UnderlyingUses => uses;

    /// <summary>Underlying shared <see cref="RustyWorlds.Handling.PackUses"/> instance.</summary>
    internal PackUses UnderlyingPackUses => packUses;

    /// <summary>Underlying shared <see cref="RustyWorlds.Time.PlayTime"/> instance (#12787).</summary>
    internal PlayTime PlayTime => playTime;

    /// <summary>True while the player is held up by a pack use or still owes recovery time in live play.</summary>
    internal bool IsBusy => uses.Busy(playerActor);

    /// <summary>Remaining owed hold-up seconds in play (<see cref="Uses.Owed"/>).</summary>
    internal float OwedSeconds => uses.Owed(playerActor);

    /// <summary>True when <see cref="PlayTime"/> holds the world still (nothing is currently advancing play time).</summary>
    internal bool StandsStill => !playTime.Goes;

    /// <summary>True when a pack use started in pause is actively letting play time pass until it completes (#12787).</summary>
    internal bool PassingInPause => playTime.PassesFor is not null;

    /// <summary>Human-readable refusal reason while <see cref="IsBusy"/> is true.</summary>
    internal string BusyReason => string.Create(CultureInfo.InvariantCulture,
        $"Hands busy ({MathF.Max(0.1f, OwedSeconds):F1} s left).");

    /// <summary>Raised from <see cref="IUseRules.Told"/> after every completed pack use, including when the last item of a stack is spent.</summary>
    internal event Action<PackUseNotice>? OnUsed;

    /// <summary>Raised when owed hold-up time finishes draining to zero in live play so persistence updates cleanly.</summary>
    internal event Action? OnOwedCleared;

    /// <summary>Most recent post-use notification raised through <see cref="IUseRules.Told"/>.</summary>
    internal PackUseNotice? LastPostUseNotice { get; private set; }

    /// <summary>Total number of post-use notifications raised through <see cref="IUseRules.Told"/>.</summary>
    internal long PostUseCount { get; private set; }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        actorStore.Dispose();
    }

    /// <summary>Advances underway/owed hold-up time whenever <see cref="PlayTime.Goes"/> is true (live play OR a pack deed passing time in pause, #12787).</summary>
    internal void Step(float elapsedSeconds)
    {
        if (elapsedSeconds <= 0f || !playTime.Goes)
            return;

        EnsureLiveSession();
        float before = uses.Owed(playerActor);
        uses.Step(elapsedSeconds);
        playTime.Passed(elapsedSeconds);
        float after = uses.Owed(playerActor);
        if (before > 0f && after <= 0f)
        {
            OnOwedCleared?.Invoke();
        }
    }

    /// <summary>Restores persisted owed hold-up time from save via <see cref="Uses.Owe"/> (#12730).</summary>
    internal void RestoreOwed(float seconds)
    {
        EnsureLiveSession();
        BindSession(currentSession(), carriedOwed: MathF.Max(0f, seconds));
    }

    /// <summary>Resets underway/owed hold-up time for a fresh session restart.</summary>
    internal void Reset()
    {
        EnsureLiveSession();
        BindSession(currentSession(), carriedOwed: 0f);
        LastPostUseNotice = null;
        PostUseCount = 0;
        lastToldOutcome = null;
        lastTorchOutcome = string.Empty;
    }

    /// <summary>Returns the canonical pack-use verb for <paramref name="item"/>, or null for non-pack-consumable items.</summary>
    internal static Verb? VerbFor(CatalogItem item) => item.Use switch
    {
        ItemUse.Food => EatVerb,
        ItemUse.Healing => BandageVerb,
        ItemUse.Light => PlaceTorchVerb,
        _ => null,
    };

    /// <summary>
    /// Non-mutating eligibility check backed directly by <see cref="Uses.WouldRefuse"/> and <see cref="IPackUseRules.Offer"/>,
    /// shared identically between execution and <see cref="RustyWorlds.Hotbars.Hotbar.Look"/> (#12730).
    /// </summary>
    internal Refusal? WouldRefuse(CatalogItem item, int fromSlot = -1, Vector3? torchDirection = null, ulong count = 1UL)
    {
        Verb? verb = VerbFor(item);
        if (verb is null)
            return new Refusal(RefusalKind.AgainstTheRules, $"{item.Name} is for crafting, not using");

        EnsureLiveSession();
        Portion? portion = ResolvePortion(item, fromSlot, count);
        if (portion is null)
            return new Refusal(RefusalKind.AgainstTheRules, $"Carrying no {item.Name.ToLowerInvariant()}.");

        pendingTorchDirection = torchDirection;
        try
        {
            return uses.WouldRefuse(playerActor, PlayerThingId, verb.Name, portion);
        }
        finally
        {
            pendingTorchDirection = null;
        }
    }

    /// <summary>Executes a pack use through <see cref="Uses.Begin"/> and <see cref="PackUses"/> (#12730).</summary>
    internal PackUseResult Use(CatalogItem item, int fromSlot = -1, Vector3? torchDirection = null, ulong count = 1UL)
    {
        Verb? verb = VerbFor(item);
        if (verb is null)
        {
            string why = $"{item.Name.ToLowerInvariant()} is for crafting, not using";
            return new PackUseResult(false, why, new Refusal(RefusalKind.AgainstTheRules, why));
        }

        EnsureLiveSession();
        Portion? portion = ResolvePortion(item, fromSlot, count);
        if (portion is null)
        {
            string why = $"carrying no {item.Id}";
            return new PackUseResult(false, why, new Refusal(RefusalKind.AgainstTheRules, why));
        }

        pendingTorchDirection = torchDirection;
        lastToldOutcome = null;
        try
        {
            Refusal? refusal = uses.Begin(playerActor, PlayerThingId, verb.Name, portion);
            if (refusal is Refusal why)
            {
                return new PackUseResult(false, why.Why, why);
            }

            if (uses.Busy(playerActor))
            {
                // Tell PlayTime so a deed begun while paused lets its hold-up time pass directly (#12787).
                playTime.Begins(Verb.AtIt);
            }

            string outcome = lastToldOutcome ?? FormatDefaultOutcome(verb, item, count);
            return new PackUseResult(true, outcome, null);
        }
        finally
        {
            pendingTorchDirection = null;
        }
    }

    private Portion? ResolvePortion(CatalogItem item, int fromSlot, ulong count)
    {
        if (count == 0UL) count = 1UL;
        if (fromSlot >= 0 && InventorySlots.IsSlot(fromSlot))
        {
            var stackId = InventorySlots.Stack(fromSlot);
            IReadOnlyList<Lot> lots = playerPack.Lots;
            for (int i = 0; i < lots.Count; i++)
            {
                if (lots[i].Item == item.DefinitionId && lots[i].Stack == stackId && lots[i].Count >= count)
                {
                    return new Portion(lots[i], count);
                }
            }
        }

        IReadOnlyList<Lot> lines = playerPack.Lines;
        for (int i = 0; i < lines.Count; i++)
        {
            if (lines[i].Item == item.DefinitionId && lines[i].Count >= count)
            {
                return new Portion(lines[i], count);
            }
        }

        return null;
    }

    private void BindSession(SpatialSession session, float carriedOwed)
    {
        boundSession = session;
        Barriers barriers = new(spatial, session);
        uses = new Uses(ledger, roster, barriers, this, people) { Play = playTime };
        if (carriedOwed > 0f)
        {
            uses.Owe(playerActor, carriedOwed);
        }
    }

    private void EnsureLiveSession()
    {
        SpatialSession live = currentSession();
        if (!EqualityComparer<SpatialSession>.Default.Equals(live, boundSession))
        {
            float carried = uses?.Owed(playerActor) ?? 0f;
            BindSession(live, carried);
        }
    }

    private string FormatDefaultOutcome(Verb verb, CatalogItem item, ulong count)
    {
        if (verb == EatVerb) return count > 1UL ? $"ate {count} {item.Id}" : $"ate a {item.Id}";
        if (verb == BandageVerb) return count > 1UL ? $"applied {count} {item.Id}" : $"applied a {item.Id}";
        if (verb == PlaceTorchVerb) return !string.IsNullOrEmpty(lastTorchOutcome) ? lastTorchOutcome : "placed a torch";
        return $"used {item.Id}";
    }

    // --- IPackUseRules ---
    public IReadOnlyList<Verb> Verbs => AllVerbs;

    public void Offer(in Asking asking, in Lot lot, List<Use> into)
    {
        CatalogItem item = ItemCatalog.Of(lot.Item);
        ulong requested = asking.What is Portion p && p.Many > 0UL ? p.Many : 1UL;
        switch (item.Use)
        {
            case ItemUse.Food:
                string? foodWhy = survival.State.Satiety >= SurvivalRules.MaximumSatiety
                    ? AlreadyFullRefusal
                    : (requested > 1UL && survival.State.Satiety + item.Value >= SurvivalRules.MaximumSatiety ? "One is enough." : null);
                into.Add(new Use(EatVerb, $"Eat {item.Name}") { Keeps = EatKeepSeconds, WhyNot = foodWhy });
                break;

            case ItemUse.Healing:
                string? healWhy = player.Vitals.State.Health >= player.Vitals.MaximumHealth
                    ? AlreadyFullHealthRefusal
                    : (requested > 1UL && player.Vitals.State.Health + (int)item.Value >= player.Vitals.MaximumHealth ? "One is enough." : null);
                into.Add(new Use(BandageVerb, $"Apply {item.Name}") { Keeps = BandageKeepSeconds, WhyNot = healWhy });
                break;

            case ItemUse.Light:
                string? torchWhy = (isPaused() || isHardHeld())
                    ? ResumeToPlaceTorchRefusal
                    : requested > 1UL
                        ? "One is enough."
                        : !hasTorchSurface(pendingTorchDirection)
                            ? WanderingActions.NothingForTorchRefusal
                            : null;
                into.Add(new Use(PlaceTorchVerb, "Place Torch") { Keeps = TorchKeepSeconds, WhyNot = torchWhy });
                break;
        }
    }

    public string? Do(in Asking asking, Verb verb, in Lot lot, ulong many)
    {
        CatalogItem item = ItemCatalog.Of(lot.Item);
        if (verb == EatVerb && item.Use == ItemUse.Food)
        {
            if (survival.State.Satiety >= SurvivalRules.MaximumSatiety)
                return AlreadyFullRefusal;
            survival.Eat(item.Value * many);
            return null;
        }

        if (verb == BandageVerb && item.Use == ItemUse.Healing)
        {
            if (player.Vitals.State.Health >= player.Vitals.MaximumHealth)
                return AlreadyFullHealthRefusal;
            player.Vitals.Heal((int)(item.Value * many));
            return null;
        }

        if (verb == PlaceTorchVerb && item.Use == ItemUse.Light)
        {
            if (isPaused() || isHardHeld())
                return ResumeToPlaceTorchRefusal;
            (bool placed, string outcome) = placeTorchAtAim(pendingTorchDirection);
            if (!placed)
                return outcome;
            lastTorchOutcome = outcome;
            return null;
        }

        return $"{item.Name.ToLowerInvariant()} is for crafting, not using";
    }

    public bool UsesUp(Verb verb, in Lot lot) =>
        verb == EatVerb || verb == BandageVerb || verb == PlaceTorchVerb;

    // --- IUseRules ---
    public float Reach(ActorId who, Actor actor) => 4.0f;

    public void Told(in Used used)
    {
        if (used.How != UsedHow.Done)
            return;

        if (used.What is not Portion portion || portion.Of is not Lot lot)
            return;

        CatalogItem item = ItemCatalog.Of(lot.Item);
        ulong count = portion.Many > 0UL ? portion.Many : 1UL;
        string outcome = FormatDefaultOutcome(used.Verb, item, count);
        int remaining = inventory.Count(item);
        lastToldOutcome = outcome;

        PackUseNotice notice = new(item.Id, item.Name, used.Verb.Name, count, outcome, remaining);
        LastPostUseNotice = notice;
        PostUseCount++;

        inventory.NotifyExternalChange(outcome);
        OnUsed?.Invoke(notice);
    }

    public void Warn(string what) { }

    // --- IContentRules ---
    public Container Make(EntityId owner, string thing) => new(owner);
    public string Write(Container container) => string.Empty;
    public void Read(Container container, string written) { }
    public void Gone(IReadOnlyList<EntityId> items) { }
    public string Call(in Lot lot) => ItemCatalog.Of(lot.Item).Id;
    public string? KindOf(in Lot lot) => null;
    public string Why(in Asking asking, ContainerStop stop, bool intoPack) => stop.ToString();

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
}
