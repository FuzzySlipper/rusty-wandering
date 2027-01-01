using System.Globalization;
using System.Numerics;
using CraftSurvive.Game.Modules.Inventory;
using CraftSurvive.Game.Modules.Noticing;
using CraftSurvive.Game.Modules.Things;
using CraftSurvive.Game.Modules.Travel;
using RustyWorlds.Actors;
using RustyWorlds.Between;
using RustyWorlds.Handling;
using RustyWorlds.Noticing;
using RustyWorlds.Playing;
using RustyWorlds.Roads;
using RustyWorlds.Time;
using RustyWorlds.Walking;
using WorldActions = RustyWorlds.Playing.Actions;
using WorldPlayerAction = RustyWorlds.Playing.PlayerAction;

namespace CraftSurvive.Game.Modules.Actions;

/// <summary>
/// Player-blind bindings wiring Wandering Years' live modules into <see cref="WanderingTypedGame"/> (#13418).
/// Every callback must return only player-known or scene-local facts — never runner ground truth.
/// </summary>
internal sealed record WanderingTypedGameBindings(
    WorldThingsModule Things,
    WanderingPackScreen PackScreen,
    WorldBarriers Barriers,
    Func<WanderingNoticingModule?> Noticing,
    Func<ExpeditionRoads?> Roads,
    Func<string> SceneName,
    Func<Vector3> FeetLocal,
    Func<Vector3> EyesLocal,
    Func<Vector3> FeetWorld,
    Func<float> YawRadians,
    Func<bool> IsLoading,
    Func<string?> LoadingMessage,
    Func<FocusState> ResolveFocus,
    Func<bool> IsPaused,
    Func<bool> IsHardHeld,
    Func<double> ClockSeconds,
    Func<string?> BusyPackUse,
    Action<Vector3> TurnTowardLocal,
    Action<Vector3, float> StepPlayerLocal,
    Func<string> EverythingExtra,
    Action? OnCloseScreen = null,
    Action<List<Thing>>? ExtraThings = null,
    Func<bool>? HasLiveBody = null);

/// <summary>
/// Channel 1 — strictly player-blind <see cref="ITypedGame"/> adapter over Wandering Years' real gameplay modules
/// (<see cref="WorldThingsModule"/>, <see cref="WanderingPackScreen"/>, <see cref="WanderingNoticingModule"/>,
/// <see cref="ExpeditionRoads"/>, and <see cref="WorldBarriers"/>) for <see cref="AgentSession"/> (#13418).
/// <para>
/// Implements <see cref="ITypedGame.Focus"/> and <see cref="ITypedGame.Reports"/> so <see cref="AgentSession"/>
/// produces zero-time, non-dropping structured JSON <see cref="Observation"/> snapshots with current screen &amp; focus,
/// offered actions with stable player-known targets, visible changes, and player-only report age/source without ever
/// leaking hidden ground truth.
/// </para>
/// </summary>
internal sealed class WanderingTypedGame : ITypedGame, IDisposable
{
    private const float WalkSpeedMetresPerSecond = 3.5f;
    private const float ObjectStopBufferMetres = 0.55f;
    private const float MinimumObjectStopMetres = 0.95f;
    private const float ShutDoorStopMetres = 1.15f;
    private const float OpenPlaceStopMetres = 0.35f;
    private const float PersonStopBufferMetres = 1.10f;
    private const float BarrierArrivalReachMetres = 1.60f;
    private const float WalkKneeHeightMetres = 0.45f;
    private const float WalkChestHeightMetres = 1.05f;
    private const float WalkTargetLookHeightMetres = 0.90f;
    private const float WalkSlideAxisThreshold = 0.15f;
    private const float WalkProbeLeadMetres = 0.30f;
    private const float MinimumWalkProgressMetres = 0.02f;
    private const double WalkStuckTimeoutSeconds = 1.5d;
    private const double MaximumWalkSeconds = 20.0d;
    private const double MinimumWaitSeconds = 0.05d;
    private const double MaximumWaitSeconds = 60.0d;
    private const int MaximumRetainedHappenings = 256;

    private static readonly string[] CardinalDirections = ["north", "south", "east", "west"];

    private sealed class ActiveWalk(string targetName, ThingKind kind, float targetRadius, Vector3 goalLocal, bool isDoor)
    {
        internal string TargetName { get; } = targetName;
        internal ThingKind Kind { get; } = kind;
        internal float TargetRadius { get; } = targetRadius;
        internal Vector3 GoalLocal { get; set; } = goalLocal;
        internal bool IsDoor { get; } = isDoor;
        internal double Elapsed { get; set; }
        internal double StillSeconds { get; set; }
    }

    private readonly WanderingTypedGameBindings bindings;
    private readonly PlayTime playTime;
    private readonly WanderingSightRules sightRules;
    private readonly List<Happening> happenings = [];
    private readonly List<WorldThingsModule.WorldThingSightSnapshot> snapshotScratch = [];
    private readonly Dictionary<string, WorldThingsModule.WorldThingSightSnapshot> snapshotsById = new(StringComparer.Ordinal);
    private readonly HashSet<long> seenReportAccounts = [];
    private readonly HashSet<string> wrappedUseActionNames = new(StringComparer.Ordinal);

    private Barriers boundBarriers = null!;
    private Uses boundUses = null!;
    private UseKey boundUseKey = null!;
    private Contents boundContents = null!;
    private Sight sight = null!;
    private Search search = null!;
    private WorldActions playingActions = null!;
    private WorldActions backingUseActions = null!;
    private UseActions useActions = null!;

    private long nextHappeningNumber;
    private long stepCount;
    private double played;
    private string? lastAsked;
    private string? lastOutcome;
    private ActiveWalk? activeWalk;
    private bool rebindingSpace;
    private bool disposed;

    internal WanderingTypedGame(WanderingTypedGameBindings bindings)
    {
        this.bindings = bindings ?? throw new ArgumentNullException(nameof(bindings));
        sightRules = new WanderingSightRules(this);

        playTime = new PlayTime { Waits = true };
        playTime.Takes("using", () => bindings.Things.Uses.Busy(bindings.Things.PlayerActor));
        playTime.Takes("door", () => bindings.Things.AnyDoorTransitioning(), canAct: true);
        playTime.Takes("walking", () => activeWalk is not null, canAct: true);
        playTime.Takes("pack-use", () => bindings.BusyPackUse() is not null);
        playTime.Holds("loading", () => Loads || Loading is not null, alsoByHand: true);
        playTime.Holds("world-held", () => bindings.IsHardHeld(), alsoByHand: true);
        playTime.Holds("paused", () => bindings.IsPaused() || bindings.ResolveFocus().Mode == InputFocusMode.Modal, alsoByHand: false);

        BindSpace(
            bindings.Barriers.Current,
            bindings.Things.Uses,
            bindings.Things.UseKey,
            bindings.Things.ActiveContents);

        bindings.Things.OnUsed += HandleWorldThingUsed;
        bindings.Things.OnWitnessCallout += HandleWitnessCallout;
        LookAbout();
    }

    /// <summary>Live <see cref="Search"/> screen state mirrored for Channel 1 typed portion verbs (#13418).</summary>
    internal Search Search
    {
        get
        {
            EnsureSpaceBound();
            return search;
        }
    }

    /// <summary>Underlying <see cref="UseActions"/> wired into this typed adapter (#13418).</summary>
    internal UseActions UseActions
    {
        get
        {
            EnsureSpaceBound();
            return useActions;
        }
    }

    /// <summary>Monotonic count of live product steps actually delivered to <see cref="OnProductStepped"/> (#13418 R13418-2).</summary>
    internal long StepCount => stepCount;

    /// <inheritdoc />
    public string Scene => bindings.SceneName();

    /// <inheritdoc />
    public double Played => played;

    /// <inheritdoc />
    public Sight Sight
    {
        get
        {
            EnsureSpaceBound();
            return sight;
        }
    }

    /// <inheritdoc />
    public WorldActions Actions
    {
        get
        {
            EnsureSpaceBound();
            return playingActions;
        }
    }

    /// <inheritdoc />
    public PlayTime Time => playTime;

    /// <inheritdoc />
    public Going? Going => null;

    /// <inheritdoc />
    public WalkGrid? Grid => null;

    /// <inheritdoc />
    public Vector3 Feet => bindings.FeetLocal();

    /// <inheritdoc />
    public Vector3 Eyes => bindings.EyesLocal();

    /// <inheritdoc />
    public float Yaw => bindings.YawRadians();

    /// <inheritdoc />
    public Typist? Typist { get; set; }

    /// <inheritdoc />
    public bool Loads => bindings.IsLoading();

    /// <inheritdoc />
    public string? Loading => bindings.LoadingMessage();

    /// <inheritdoc />
    public FocusState? Focus
    {
        get
        {
            EnsureSpaceBound();
            if (Loads || Loading is not null)
                return FocusState.Loading(Loading ?? "Loading");
            FocusState productFocus = bindings.ResolveFocus();
            if (productFocus.Mode != InputFocusMode.World)
                return productFocus;
            if (search.IsOpen)
                return FocusState.OnScreen("pack");
            return FocusState.World;
        }
    }

    /// <inheritdoc />
    public IReadOnlyList<Reported> Reports
    {
        get
        {
            List<Reported> reports = [];
            seenReportAccounts.Clear();
            Vector3 playerWorldFeet = bindings.FeetWorld();
            float playerYaw = bindings.YawRadians();

            if (bindings.Roads() is ExpeditionRoads roads)
            {
                double roadNow = roads.Clock.Now;
                IReadOnlyList<SightingRecord> known = roads.Sightings.KnownBy(RoadSightingRules.PlayerHolder, roadNow);
                foreach (SightingRecord record in known)
                {
                    if (record.AccountNumber > 0)
                        seenReportAccounts.Add(record.AccountNumber);
                    reports.Add(Reported.From(record, roadNow, playerWorldFeet, playerYaw));
                }
            }

            if (bindings.Noticing() is WanderingNoticingModule noticing)
            {
                double noticingNow = noticing.ClockNow;
                foreach (Learned learned in noticing.Knowledge.Of(WanderingNoticingIds.PlayerId, noticingNow))
                {
                    if (learned.Account.Number > 0 && !seenReportAccounts.Add(learned.Account.Number))
                        continue;
                    reports.Add(Reported.From(learned, noticingNow, playerFeet: playerWorldFeet, playerYaw: playerYaw));
                }
            }

            reports.Sort(static (left, right) =>
            {
                int cmp = StringComparer.Ordinal.Compare(left.Matter, right.Matter);
                if (cmp != 0) return cmp;
                cmp = StringComparer.Ordinal.Compare(left.Kind, right.Kind);
                if (cmp != 0) return cmp;
                cmp = left.EventAt.CompareTo(right.EventAt);
                if (cmp != 0) return cmp;
                cmp = StringComparer.Ordinal.Compare(left.Source, right.Source);
                if (cmp != 0) return cmp;
                return StringComparer.Ordinal.Compare(left.What, right.What);
            });
            return reports;
        }
    }

    /// <inheritdoc />
    public string? Outcome
    {
        get
        {
            EnsureSpaceBound();
            return lastOutcome ?? (IsOfHands ? useActions.Came : null);
        }
    }

    /// <inheritdoc />
    public IReadOnlyList<Offer>? Offered
    {
        get
        {
            EnsureSpaceBound();
            return IsOfHands ? useActions.Offered : null;
        }
    }

    /// <inheritdoc />
    public Refusal? Ask(Asked asked) => AskInternal(asked);

    /// <inheritdoc />
    public void Stop()
    {
        activeWalk = null;
        playTime.Stop();
    }

    /// <inheritdoc />
    public string Everything()
    {
        EnsureSpaceBound();
        Vector3 feet = Feet;
        FocusState focus = Focus ?? FocusState.World;
        return string.Create(
            CultureInfo.InvariantCulture,
            $"{Scene}|{Math.Round(played, 3):0.000}|{focus.Mode}:{focus.Screen ?? ""}|{MathF.Round(feet.X, 2):0.00},{MathF.Round(feet.Y, 2):0.00},{MathF.Round(feet.Z, 2):0.00}|{MathF.Round(Yaw, 2):0.00}|s:{(search.IsOpen ? search.Showing ?? "pack" : "")}|p:{(bindings.PackScreen.IsOpen ? bindings.PackScreen.OpenContainerId ?? "pack" : "")}|w:{(activeWalk?.TargetName ?? "")}|{bindings.Things.FingerprintState()}|{bindings.EverythingExtra()}");
    }

    /// <summary>Records a player-facing notice into the blind <see cref="Sight"/> happening log (#13418).</summary>
    internal void RecordPlayerHappening(string what, string? who = null, string? why = null)
    {
        if (string.IsNullOrWhiteSpace(what)) return;
        RecordHappening(new Happening(++nextHappeningNumber, Math.Round(played, 2), what)
        {
            Who = who ?? WanderingNoticingIds.PlayerId,
            Why = why,
        });
    }

    /// <summary>
    /// Advances adapter play time, steps any active player-blind walk against <see cref="WorldBarriers"/>,
    /// refreshes <see cref="Sight"/>, and notifies any attached <see cref="Typist"/> (#13418).
    /// </summary>
    internal void OnProductStepped(double elapsedSeconds)
    {
        if (disposed || elapsedSeconds <= 0d) return;
        EnsureSpaceBound();
        stepCount++;
        played += elapsedSeconds;
        playTime.Passed(elapsedSeconds);
        StepWalk(elapsedSeconds);
        LookAbout();
        Typist?.Stepped(elapsedSeconds);
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        bindings.Things.OnUsed -= HandleWorldThingUsed;
        bindings.Things.OnWitnessCallout -= HandleWitnessCallout;
        activeWalk = null;
    }

    private void EnsureSpaceBound()
    {
        if (disposed || rebindingSpace) return;
        Barriers liveBarriers = bindings.Barriers.Current;
        Uses liveUses = bindings.Things.Uses;
        UseKey liveUseKey = bindings.Things.UseKey;
        Contents liveContents = bindings.Things.ActiveContents;
        if (ReferenceEquals(liveBarriers, boundBarriers)
            && ReferenceEquals(liveUses, boundUses)
            && ReferenceEquals(liveUseKey, boundUseKey)
            && ReferenceEquals(liveContents, boundContents))
        {
            return;
        }

        rebindingSpace = true;
        try
        {
            activeWalk = null;
            lastAsked = null;
            lastOutcome = null;
            snapshotsById.Clear();
            snapshotScratch.Clear();
            BindSpace(liveBarriers, liveUses, liveUseKey, liveContents);
            LookAbout();
        }
        finally
        {
            rebindingSpace = false;
        }
    }

    private void BindSpace(Barriers liveBarriers, Uses liveUses, UseKey liveUseKey, Contents liveContents)
    {
        boundBarriers = liveBarriers;
        boundUses = liveUses;
        boundUseKey = liveUseKey;
        boundContents = liveContents;
        wrappedUseActionNames.Clear();

        sight = new Sight(sightRules, new WalkGround(liveBarriers));
        search = new Search(liveUses, liveContents, bindings.Things.PlayerActor, AskInternal);
        playingActions = new WorldActions(sight, bindings.TurnTowardLocal, LookAbout)
        {
            Held = ResolveWorldActionHold,
            Time = playTime,
        };

        // Keep UseActions on a private backing Actions instance and project every use verb onto playingActions
        // with product focus gating so WhileHeld=true verbs (world-targeted uses under pack focus, `deal` and
        // `pack` under map/title/paused/modal focus) are refused for both offers and execution (#13418 R13418-2, R13418-5).
        backingUseActions = new WorldActions(sight, static _ => { }, look: null);
        RegisterAdapterActions();
        ReserveAdapterActionNamesOnBacking();

        useActions = new UseActions(backingUseActions, sight, liveUses, liveUseKey, bindings.Things.PlayerActor, search)
        {
            Held = ResolveUseActionHold,
            HeldFromPack = ResolvePackActionHold,
        };
        playingActions.Also(ProjectWrappedUseActions);
    }

    private void ReserveAdapterActionNamesOnBacking()
    {
        IReadOnlyList<WorldPlayerAction> adapterActions = playingActions.All;
        for (int i = 0; i < adapterActions.Count; i++)
        {
            WorldPlayerAction action = adapterActions[i];
            wrappedUseActionNames.Add(action.Name);
            backingUseActions.Add(new WorldPlayerAction(action.Name, action.Says, static _ => { }));
        }
    }

    private IEnumerable<WorldPlayerAction> ProjectWrappedUseActions()
    {
        List<WorldPlayerAction> projected = [];
        IReadOnlyList<WorldPlayerAction> rawAll = backingUseActions.All;
        for (int i = 0; i < rawAll.Count; i++)
        {
            WorldPlayerAction raw = rawAll[i];
            if (!wrappedUseActionNames.Add(raw.Name))
                continue;
            projected.Add(WrapUseAction(raw));
        }
        return projected;
    }

    private WorldPlayerAction WrapUseAction(WorldPlayerAction raw) =>
        new(raw.Name, raw.Says, ExecuteWrappedUseAction)
        {
            On = raw.On,
            NeedsOne = raw.NeedsOne,
            Nearest = raw.Nearest,
            Fits = raw.Fits,
            Unfit = raw.Unfit,
            Unknown = raw.Unknown,
            Choices = raw.Choices,
            Plain = raw.Plain,
            Reach = raw.Reach,
            Much = raw.Much,
            NeedsMuch = raw.NeedsMuch,
            Takes = raw.Takes,
            WhileHeld = true,
            Refuses = asked => ResolveFocusRefusalForUseAction(raw, in asked) ?? raw.Refuses?.Invoke(asked),
            Minded = raw.Minded,
            Radial = raw.Radial,
        };

    private void ExecuteWrappedUseAction(Asked asked)
    {
        // When playingActions already resolved a world Thing.Id, pass { To = null } so backingUseActions
        // binds directly to that Thing.Id without re-running Point() or colliding with Choices.
        Asked forwarded = asked.Id is not null ? asked with { To = null } : asked;
        _ = backingUseActions.Ask(forwarded);
    }

    private Refusal? ResolveFocusRefusalForUseAction(WorldPlayerAction raw, in Asked asked)
    {
        if (Loads || Loading is not null)
            return new Refusal(RefusalKind.QuestionWaiting, Loading ?? "Loading.");

        FocusState focus = Focus ?? FocusState.World;

        if (bindings.IsHardHeld())
            return new Refusal(RefusalKind.QuestionWaiting, FormatScreenOrHoldReason(focus, "World is held."));

        if (IsPausedNow)
            return new Refusal(RefusalKind.QuestionWaiting, "Game is paused.");

        if (focus.AcceptsWorldActions)
            return null;

        // Under pack focus (own pack or open container), allow ONLY pack-screen operations:
        // - `pack` (showing own pack)
        // - portion verbs acting on open-container or own-pack choices (Id == null, Choices != null)
        // World-targeted uses (e.g. `open door-1`, `inspect crate-1`, `take crate-1`, `use`, `deal`) are refused.
        if (IsPackScreenFocus(focus))
        {
            if (string.Equals(raw.Name, "pack", StringComparison.Ordinal))
                return null;

            if (raw.Choices is not null && asked.Id is null)
                return null;

            return new Refusal(RefusalKind.QuestionWaiting, FormatScreenOrHoldReason(focus, "Close pack before acting in the world."));
        }

        // Under use-menu focus (opened via `deal <thing>` in World focus), allow ONLY verbs targeting that shown thing.
        if (IsUseMenuFocus(focus))
        {
            if (asked.Id is string targetId
                && string.Equals(targetId, boundUseKey.Showing, StringComparison.Ordinal)
                && !string.Equals(raw.Name, "deal", StringComparison.Ordinal))
            {
                return null;
            }

            return new Refusal(RefusalKind.QuestionWaiting, FormatScreenOrHoldReason(focus, "Close the use menu before acting elsewhere."));
        }

        // Any other screen or modal focus (map, title, town, etc.) refuses all use verbs, `deal`, and `pack`.
        return new Refusal(RefusalKind.QuestionWaiting, FormatScreenOrHoldReason(focus, "Close the open screen first."));
    }

    private bool IsPausedNow =>
        bindings.IsPaused() || bindings.ResolveFocus().Mode == InputFocusMode.Modal;

    private string? ResolveWorldActionHold()
    {
        if (Loads || Loading is not null)
            return Loading ?? "Loading.";
        FocusState focus = Focus ?? FocusState.World;
        if (bindings.IsHardHeld())
            return FormatScreenOrHoldReason(focus, "World is held.");
        if (IsPausedNow)
            return "Game is paused.";
        if (!focus.AcceptsWorldActions)
            return FormatScreenOrHoldReason(focus, "Close the open screen before acting in the world.");
        return null;
    }

    private string? ResolveUseActionHold()
    {
        if (Loads || Loading is not null)
            return Loading ?? "Loading.";
        FocusState focus = Focus ?? FocusState.World;
        if (bindings.IsHardHeld())
            return FormatScreenOrHoldReason(focus, "World is held.");
        if (IsPausedNow)
            return "Game is paused.";
        if (!focus.AcceptsWorldActions && !IsPackScreenFocus(focus) && !IsUseMenuFocus(focus))
            return FormatScreenOrHoldReason(focus, "Close the open screen first.");
        return null;
    }

    private string? ResolvePackActionHold()
    {
        if (Loads || Loading is not null)
            return Loading ?? "Loading.";
        FocusState focus = Focus ?? FocusState.World;
        if (bindings.IsHardHeld())
            return FormatScreenOrHoldReason(focus, "World is held.");
        if (IsPausedNow)
            return "Game is paused.";
        if (focus.Mode != InputFocusMode.World && !IsPackScreenFocus(focus))
            return FormatScreenOrHoldReason(focus, "Close the open screen first.");
        return null;
    }

    private Refusal? ResolveCloseRefusal()
    {
        if (Loads || Loading is not null)
            return new Refusal(RefusalKind.NotReady, Loading ?? "Loading.");
        FocusState focus = Focus ?? FocusState.World;
        if (bindings.IsHardHeld())
            return new Refusal(RefusalKind.NotReady, FormatScreenOrHoldReason(focus, "Cannot close that screen here."));
        if (IsPausedNow)
            return new Refusal(RefusalKind.NotReady, "Game is paused.");
        if (IsPackScreenFocus(focus) && (search.IsOpen || bindings.PackScreen.IsOpen))
            return null;
        if (IsUseMenuFocus(focus) && boundUseKey.Showing is not null)
            return null;
        return new Refusal(RefusalKind.AgainstTheRules, "No screen is open to close.");
    }

    private static bool IsPackScreenFocus(FocusState focus) =>
        focus.Mode == InputFocusMode.Screen
        && string.Equals(focus.Screen, "pack", StringComparison.Ordinal);

    private static bool IsUseMenuFocus(FocusState focus) =>
        focus.Mode == InputFocusMode.Screen
        && string.Equals(focus.Screen, "use-menu", StringComparison.Ordinal);

    private static string FormatScreenOrHoldReason(FocusState focus, string fallback) =>
        focus.Screen is { Length: > 0 } screen
            ? $"Cannot act while {screen} is open."
            : fallback;

    private bool IsOfHands =>
        lastAsked is string cmd && (cmd == "deal" || useActions.Names.Contains(cmd));

    private Refusal? AskInternal(Asked asked)
    {
        EnsureSpaceBound();
        lastOutcome = null;
        Refusal? refusal = playingActions.Ask(asked);
        lastAsked = refusal is null ? asked.Do : null;
        // When a Typist is attached, Typist.Begin invokes Sight.Look + Notice immediately after Ask();
        // calling LookAbout here would consume synchronous Sight.News (such as witness callouts) before Typist reads them.
        if (refusal is null && Typist is null)
            LookAbout();
        return refusal;
    }

    private void RegisterAdapterActions()
    {
        playingActions.Add(new WorldPlayerAction("go", "Walk to something you see or know of.", BeginWalk)
        {
            Plain = true,
            On = ActsOn.WhatIsKnown,
            NeedsOne = true,
            Fits = static _ => true,
            Takes = "walking",
        });

        playingActions.Add(new WorldPlayerAction("wait", "Let play time pass for the given seconds.", asked =>
        {
            double seconds = asked.Much ?? 1d;
            lastOutcome = playTime.LetPass(seconds)
                ? string.Create(CultureInfo.InvariantCulture, $"Waited {seconds:0.##} s.")
                : "Cannot wait while the world is held.";
        })
        {
            On = ActsOn.Nothing,
            Much = new("seconds", MinimumWaitSeconds, MaximumWaitSeconds),
            NeedsMuch = true,
            Refuses = _ => playTime.HeldFast is not null
                ? new Refusal(RefusalKind.NotReady, ResolveWorldActionHold() ?? "Cannot wait while the world is held.")
                : null,
        });

        playingActions.Add(new WorldPlayerAction("turn", "Turn to face a cardinal direction.", asked =>
        {
            float yaw = (asked.To ?? string.Empty).ToLowerInvariant() switch
            {
                "north" => 0f,
                "east" => MathF.PI * 0.5f,
                "south" => MathF.PI,
                "west" => -MathF.PI * 0.5f,
                _ => Yaw,
            };
            Vector3 forward = Facing.Forward(yaw);
            bindings.TurnTowardLocal(Eyes + forward);
            lastOutcome = $"Turned {asked.To}.";
        })
        {
            On = ActsOn.AChoice,
            Choices = static () => CardinalDirections,
            NeedsOne = true,
        });

        playingActions.Add(new WorldPlayerAction("close", "Close the open pack, container, or use-menu screen.", _ =>
        {
            CloseOpenScreens();
            lastOutcome = "Closed screen.";
        })
        {
            On = ActsOn.Nothing,
            WhileHeld = true,
            Refuses = _ => ResolveCloseRefusal(),
        });
    }

    private void CloseOpenScreens()
    {
        if (search.IsOpen) search.Close();
        if (bindings.PackScreen.IsOpen) bindings.PackScreen.Close();
        if (boundUseKey.Showing is not null) boundUseKey.Close();
        bindings.OnCloseScreen?.Invoke();
    }

    private void BeginWalk(Asked asked)
    {
        CloseOpenScreens();
        if (asked.To is not string name || !sight.Knows(name, out Sighting sighting))
            return;

        bool isDoor = snapshotsById.TryGetValue(sighting.Thing.Id, out WorldThingsModule.WorldThingSightSnapshot snap) && snap.IsDoor;
        activeWalk = new ActiveWalk(
            name,
            sighting.Thing.Kind,
            sighting.Thing.Body.Radius,
            sighting.Thing.Feet,
            isDoor);
    }

    private void StepWalk(double dt)
    {
        if (activeWalk is null) return;
        activeWalk.Elapsed += dt;

        // Refresh goal ONLY while the target is actively in view and not a frozen map landmark.
        if (sight.Knows(activeWalk.TargetName, out Sighting current) && current.InView && !current.Thing.OnMap)
            activeWalk.GoalLocal = current.Thing.Feet;

        Vector3 feet = Feet;
        Vector3 delta = activeWalk.GoalLocal - feet;
        delta.Y = 0f;
        float dist = delta.Length();

        bool isShutDoor = activeWalk.IsDoor
            && sight.Knows(activeWalk.TargetName, out Sighting doorSighting)
            && !bindings.Things.IsDoorOpen(doorSighting.Thing.Id);

        float stopDist = activeWalk.Kind switch
        {
            ThingKind.Something => MathF.Max(MinimumObjectStopMetres, activeWalk.TargetRadius + ObjectStopBufferMetres),
            ThingKind.Place => isShutDoor ? ShutDoorStopMetres : OpenPlaceStopMetres,
            ThingKind.Someone => activeWalk.TargetRadius + PersonStopBufferMetres,
            _ => OpenPlaceStopMetres,
        };

        if (dist <= stopDist)
        {
            bindings.TurnTowardLocal(activeWalk.GoalLocal + (Vector3.UnitY * WalkTargetLookHeightMetres));
            lastOutcome = $"Arrived at {activeWalk.TargetName}.";
            activeWalk = null;
            return;
        }

        if (activeWalk.Elapsed >= MaximumWalkSeconds)
        {
            lastOutcome = $"Stopped before reaching {activeWalk.TargetName}.";
            activeWalk = null;
            return;
        }

        Vector3 dir = delta / dist;
        float stepMetres = MathF.Min(dist - (stopDist * 0.5f), WalkSpeedMetresPerSecond * (float)dt);
        if (stepMetres <= 1e-4f) stepMetres = MathF.Min(dist, WalkSpeedMetresPerSecond * (float)dt);
        Barriers barriers = bindings.Barriers.Current;

        Vector3? chosenStep = TryClearWalkStep(barriers, feet, dir, stepMetres);
        if (chosenStep is null)
        {
            // Slide along a doorjamb/wall corner when approaching an open doorway at a shallow angle,
            // while still refusing any step that would cross a solid wall or shut door.
            Vector3? slideX = MathF.Abs(dir.X) > WalkSlideAxisThreshold
                ? TryClearWalkStep(barriers, feet, new Vector3(MathF.Sign(dir.X), 0f, 0f), stepMetres)
                : null;
            Vector3? slideZ = MathF.Abs(dir.Z) > WalkSlideAxisThreshold
                ? TryClearWalkStep(barriers, feet, new Vector3(0f, 0f, MathF.Sign(dir.Z)), stepMetres)
                : null;
            if (slideX is Vector3 sx && slideZ is Vector3 sz)
            {
                float dx = Vector2.DistanceSquared(new(sx.X, sx.Z), new(activeWalk.GoalLocal.X, activeWalk.GoalLocal.Z));
                float dz = Vector2.DistanceSquared(new(sz.X, sz.Z), new(activeWalk.GoalLocal.X, activeWalk.GoalLocal.Z));
                chosenStep = dx <= dz ? sx : sz;
            }
            else
            {
                chosenStep = slideX ?? slideZ;
            }
        }

        if (chosenStep is not Vector3 candidate)
        {
            if (dist <= BarrierArrivalReachMetres && activeWalk.Kind is ThingKind.Something or ThingKind.Place)
            {
                bindings.TurnTowardLocal(activeWalk.GoalLocal + (Vector3.UnitY * WalkTargetLookHeightMetres));
                lastOutcome = $"Arrived beside {activeWalk.TargetName}.";
            }
            else
            {
                lastOutcome = $"Way to {activeWalk.TargetName} is blocked.";
            }
            activeWalk = null;
            return;
        }

        Vector3 stepVec = candidate - feet;
        float yaw = MathF.Atan2(stepVec.X, -stepVec.Z);
        bindings.StepPlayerLocal(candidate, yaw);
        Vector3 moved = Feet - feet;
        moved.Y = 0f;
        if (moved.Length() < MinimumWalkProgressMetres * (float)(dt * 60d))
        {
            activeWalk.StillSeconds += dt;
            if (activeWalk.StillSeconds >= WalkStuckTimeoutSeconds)
            {
                lastOutcome = $"Way to {activeWalk.TargetName} is blocked.";
                activeWalk = null;
            }
        }
        else
        {
            activeWalk.StillSeconds = 0d;
        }
    }

    private static Vector3? TryClearWalkStep(Barriers barriers, Vector3 feet, Vector3 unitDir, float stepMetres)
    {
        Vector3 candidate = feet + (unitDir * stepMetres);
        Vector3 probe = feet + (unitDir * (stepMetres + WalkProbeLeadMetres));
        Vector3 kneeFrom = feet + (Vector3.UnitY * WalkKneeHeightMetres);
        Vector3 kneeTo = probe + (Vector3.UnitY * WalkKneeHeightMetres);
        Vector3 chestFrom = feet + (Vector3.UnitY * WalkChestHeightMetres);
        Vector3 chestTo = probe + (Vector3.UnitY * WalkChestHeightMetres);
        return barriers.Stops(Reaching.Body, kneeFrom, kneeTo) || barriers.Stops(Reaching.Body, chestFrom, chestTo)
            ? null
            : candidate;
    }

    private void LookAbout()
    {
        if (disposed || Loads) return;
        sight.Look(new Gaze(Eyes, Facing.Forward(Yaw)), played);
    }

    private void HandleWorldThingUsed(in Used used)
    {
        if (disposed) return;
        EnsureSpaceBound();
        search.Told(in used);

        if (used.Who != bindings.Things.PlayerActor) return;
        string? what = used.How switch
        {
            UsedHow.Done => FormatDoneUse(in used),
            UsedHow.Failed => !string.IsNullOrWhiteSpace(used.Why) ? used.Why : "Action prevented.",
            UsedHow.BrokeOff => !string.IsNullOrWhiteSpace(used.Why) ? used.Why : "Action interrupted.",
            _ => null,
        };
        if (what is null) return;

        lastOutcome = what;
        RecordHappening(new Happening(++nextHappeningNumber, Math.Round(played, 2), what)
        {
            Who = WanderingNoticingIds.PlayerId,
            By = used.Thing,
            Why = used.Why,
        });
    }

    private void HandleWitnessCallout(ActorId witness, string thingId, UsedHow how, string line)
    {
        if (disposed || string.IsNullOrWhiteSpace(line)) return;
        RecordHappening(new Happening(++nextHappeningNumber, Math.Round(played, 2), line)
        {
            Who = WanderingNoticingIds.PlayerId,
            By = bindings.Things.WitnessNameOf(witness),
        });
    }

    private static string FormatDoneUse(in Used used)
    {
        if (used.Hands is { Went.Count: > 0 } hands)
        {
            ulong total = 0;
            for (int i = 0; i < hands.Went.Count; i++)
                total += hands.Went[i].Count;
            return string.Create(CultureInfo.InvariantCulture, $"{used.Verb.Name} {total} item(s).");
        }
        return $"{used.Verb.Name} completed.";
    }

    private void RecordHappening(Happening entry)
    {
        happenings.Add(entry);
        while (happenings.Count > MaximumRetainedHappenings)
            happenings.RemoveAt(0);
    }

    private void GatherThings(List<Thing> things)
    {
        snapshotScratch.Clear();
        snapshotsById.Clear();
        bindings.Things.GatherSightSnapshots(snapshotScratch);
        for (int i = 0; i < snapshotScratch.Count; i++)
        {
            WorldThingsModule.WorldThingSightSnapshot snap = snapshotScratch[i];
            snapshotsById[snap.Id] = snap;
            things.Add(new Thing(snap.Id, snap.Kind, snap.FeetLocal, snap.Body)
            {
                Sort = snap.Sort,
                Stands = snap.Stands,
            });
        }
        bindings.ExtraThings?.Invoke(things);
    }

    private void DescribeThing(string id, List<Fact> facts)
    {
        if (!snapshotsById.TryGetValue(id, out WorldThingsModule.WorldThingSightSnapshot snap))
            return;
        if (snap.IsDoor)
        {
            string state = snap.DoorOpen ? "open" : snap.DoorWaits ? "blocked" : "shut";
            facts.Add(new Fact("door", state, state));
        }
        else if (snap.Kind == ThingKind.Something && snap.IsOwned)
        {
            facts.Add(new Fact("owned", true, "belongs to someone"));
        }
    }

    private void DescribeHere(List<Fact> facts)
    {
        if (bindings.Things.PlayerPackHolds is HoldsThings pack)
        {
            ulong totalItems = 0;
            foreach (Lot lot in pack.Lots) totalItems += lot.Count;
            facts.Add(new Fact("packItems", totalItems, string.Create(CultureInfo.InvariantCulture, $"{totalItems} item(s)")));
        }
        if (bindings.Things.CarriedByPlayer is not null)
            facts.Add(new Fact("carrying", true, "carrying something"));
        if (search.IsOpen || bindings.PackScreen.IsOpen)
            facts.Add(new Fact("screen", "pack", "pack screen open"));
    }

    private void ReadHappeningsSince(long number, List<Happening> into)
    {
        for (int i = 0; i < happenings.Count; i++)
        {
            if (happenings[i].Number > number)
                into.Add(happenings[i]);
        }
    }

    private sealed class WanderingSightRules(WanderingTypedGame owner) : ISightRules
    {
        public string Self => WanderingNoticingIds.PlayerId;
        public bool HasLiveBody => owner.bindings.HasLiveBody?.Invoke() ?? true;
        public void About(List<Thing> things) => owner.GatherThings(things);
        public void Describe(string id, List<Fact> facts) => owner.DescribeThing(id, facts);
        public void Here(List<Fact> facts) => owner.DescribeHere(facts);
        public void HappenedSince(long number, List<Happening> happenings) => owner.ReadHappeningsSince(number, happenings);
        public string Say(Happening known) => known.What;
    }
}
