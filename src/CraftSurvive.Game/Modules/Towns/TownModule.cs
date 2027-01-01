using System.Globalization;
using System.Numerics;
using CraftSurvive.Game.Modules.World;
using Rusty.Engine;
using Rusty.Engine.Interaction;

namespace CraftSurvive.Game.Modules.Towns;

/// <summary>
/// Talking to a walked town's keepers (#9895, #11405): which keeper the traveller faces within reach, the conversation opened
/// with them, and the town's soundscape while the traveller is in it. The town's art and collision are
/// <see cref="TownPresence"/>'s and the walking is the player's; the expedition's state is the product's, which applies a
/// service's real action and hands back its outcome. A conversation is not a place: the traveller stands where they talked,
/// and Back returns them to walking.
/// </summary>
internal sealed class TownModule : IWorldInteractionScene, IDisposable
{
    private const double MaximumPresentationStep = .25;
    /// <summary>How near (m) the traveller's eye must be to a keeper or a door to talk, and how far it may drift before focus lets go.</summary>
    private const float TalkReach = 3.5f, TalkRelease = 4.5f;
    /// <summary>How far off the look (radians) a keeper is still faced, and let go of: generous, as they are talked to close up.</summary>
    private const float TalkAngle = .5f, TalkReleaseAngle = .7f;
    /// <summary>Where a keeper is looked at, over their feet (m), about their face; a door without one is looked at its own middle.</summary>
    private const float KeeperHeight = 1.5f;
    private const float VisibilityClearance = .01f;
    private const double SpatialVoxelMetres = 1;
    private const uint SpatialChunkSize = 16, SelectionGroup = 1;
    // A keeper's bust talks for about the time the line takes to say, then rests (#10027).
    private const double SpokenCharactersPerSecond = 15, ShortestTalkSeconds = 1.2, LongestTalkSeconds = 6;

    /// <summary>The UI anchor name the live 3D parahuman portrait renders into when a conversation is open (#11642).</summary>
    internal const string PortraitAnchor = "town-portrait";

    private readonly IEngineContext engine;
    private readonly TownContent content;
    private readonly Action<TownUiFacts> publish;
    private TownPresence? presence;
    private TownServices? services;
    private TownAudio? audio;
    private SpatialSession? session;
    private WorldFrame? frame;
    private TownSite? site;
    private TownConditions conditions;
    private (Vector3 Eye, Vector3 Forward)? look;
    private string spoken = "";
    private double talking;
    private ulong standing;
    private ulong visit;
    private ulong hover;
    private TownUiFacts? lastFacts;

    internal TownModule(IEngineContext engine, TownContent content, Action<TownUiFacts> publish)
    {
        this.engine = engine;
        this.content = content;
        this.publish = publish;
        Interactions = new(this);
    }

    internal WorldInteraction Interactions { get; }

    /// <summary>Whether a conversation is open: walking waits while the traveller talks.</summary>
    internal bool Open => Selected is not null;
    internal bool IsTalking => talking > 0;
    internal TownSite? Site => site;
    internal PlacedService? Selected { get; private set; }
    internal TownConditions Conditions => conditions;
    internal ulong Visit => visit;
    internal float OutdoorGain => 1 - (audio?.Presence ?? 0);
    internal int AudioVoices => audio?.Voices ?? 0;

    /// <summary>The product's live reasons a service choice cannot be taken (a full pack), for the menu.</summary>
    internal Func<ServiceChoice, string?> Blocked { get; set; } = _ => null;

    /// <summary>The conditions a conversation opens under: the weather, the hour and the kind of place.</summary>
    internal Func<TownSite, TownConditions> ConditionsNow { get; set; } = town => new(false, false, town.Port);

    /// <summary>Resolves the speaking keeper's name from <c>Modules/People/</c> residents (#11642); falls back to the service role if unset.</summary>
    internal Func<TownSite, string, string?>? KeeperName { get; set; }

    /// <summary>
    /// Whether a staffed service's live keeper is currently attending their counter/workpost (#13114 R13114-1).
    /// Applies only to services with a keeper spot (<see cref="PlacedService.Keeper"/> non-null); door-only services
    /// without a keeper remain independently interactive. When unset (offline unit tests), all services remain available.
    /// </summary>
    internal Func<TownSite, string, bool>? IsServiceAttended { get; set; }

    /// <summary>
    /// Optional <see cref="TownOpeningHours"/> closure reason for a service when it is currently closed (#13422).
    /// Returns null when open or when opening-hours gating is unset.
    /// </summary>
    internal Func<TownSite, string, string?>? ServiceClosedReason { get; set; }

    /// <summary>Whether a live 3D portrait view is attached to <see cref="PortraitAnchor"/> during conversations (#11642).</summary>
    internal bool HasPortrait { get; set; }

    /// <summary>Optional supplier of dynamic product topics (e.g. event-driven frontier asks) offered during town conversations (#13247).</summary>
    internal Func<TownSite, string, IReadOnlyList<TownExtraTopic>>? ExtraTopics { get; set; }

    /// <summary>Fired right as a town conversation opens (before choices are built) so event-driven asks can respond (#13247).</summary>
    internal event Action<TownSite, string, string>? OnOpened;

    /// <summary>Fired when a town conversation closes.</summary>
    internal event Action? OnClosed;

    /// <summary>Fired whenever a keeper greets or replies so <c>TextLog</c> preserves every line in order (#13195).</summary>
    internal event Action<string, string, string>? OnSpoken;

    /// <summary>Display name of the currently speaking keeper, or empty when closed.</summary>
    internal string CurrentSpeakerName => Selected is PlacedService selected && services is not null ? services.CurrentSpeaker(selected.Service) : string.Empty;

    /// <summary>Structured choices offered in the open conversation, in stable non-jumping order (#13195).</summary>
    internal IReadOnlyList<OfferedTownChoice> CurrentChoices => Selected is PlacedService selected && services is not null
        ? services.DescribeChoices(selected.Service, conditions, Blocked)
        : [];

    /// <summary>Latest spoken line from the open conversation, or empty when closed.</summary>
    internal string CurrentSpeech => Selected is PlacedService selected && services is not null
        ? services.CurrentSpeech(selected.Service, conditions)
        : string.Empty;

    /// <summary>Latest service outcome line from the open conversation, or empty.</summary>
    internal string CurrentOutcome => services?.CurrentOutcome ?? string.Empty;

    /// <summary>The keeper the traveller faces now, by service, or none.</summary>
    internal string Focused => presence?.Services.FirstOrDefault(s => s.Id == hover && IsPlaceAvailable(s))?.Service ?? "";

    /// <summary>
    /// Follows the town standing in the world: a new one starts its own services (a meal taken is spent until the traveller
    /// leaves and comes back), and one withdrawn ends any conversation in it.
    /// </summary>
    internal void Stand(TownPresence placed, WorldFrame drawing)
    {
        presence = placed;
        frame = drawing;
        // A town stood again for a swap (#11407) starts its services anew, as one walked back into does.
        if (ReferenceEquals(placed.Site, site)) return;
        Back();
        site = placed.Site;
        services = site is null ? null : new(content, site, service => KeeperName?.Invoke(site, service), (s, svc) => ExtraTopics?.Invoke(s, svc) ?? []);
        standing++;
        hover = 0;
        Interactions.Focus.Clear();
        session ??= engine.Spatial.CreateSession(new(SpatialVoxelMetres, SpatialChunkSize, VoxelSurfaceMode.GreedyCubes));
        Publish();
    }

    /// <summary>
    /// Where the traveller looks from (the session's local frame) and along, each walking update, or none (a separate space):
    /// the keeper they face within reach is focused, and offered.
    /// </summary>
    internal void Aim(Vector3? eye, Vector3 forward)
    {
        look = eye is Vector3 from && forward != Vector3.Zero ? (from, Vector3.Normalize(forward)) : null;
        hover = Open || look is null ? 0 : Interactions.Update().Selected?.Id ?? 0;
        if (hover == 0 && look is null) Interactions.Focus.Clear();
        Publish();
    }

    /// <summary>Talks to the keeper the traveller faces (the use key); false when they face none.</summary>
    internal bool Talk() => !Open && hover != 0 && Interactions.UseFocused().Performed;

    /// <summary>Collects in-reach town keepers/doors in world coordinates as world targets for controller aim assist (#12728).</summary>
    internal void CollectAimCandidates(Vector3 playerWorldEye, List<InteractionCandidate> into)
    {
        const float KeeperPriority = 1.5f;
        const float KeeperAimReach = 8f;
        if (Open || site is null || presence is null) return;
        foreach (PlacedService place in presence.Services)
        {
            if (!IsPlaceAvailable(place)) continue;
            Vector3 worldPoint = place.Keeper is (double kx, double ky, double kz)
                ? new Vector3((float)kx, (float)ky + KeeperHeight, (float)kz)
                : new Vector3((float)place.Entrance.X, (float)place.Entrance.Y, (float)place.Entrance.Z);
            if (Vector3.Distance(playerWorldEye, worldPoint) > KeeperAimReach) continue;
            into.Add(new InteractionCandidate(
                new InteractionTarget(0x544F_574E_0000_0000UL | place.Id, standing),
                Talker(place),
                worldPoint,
                KeeperAimReach,
                InteractionVisibility.Visible,
                InteractionAvailability.Available,
                Priority: KeeperPriority,
                Route: InteractionRoute.Unknown));
        }
    }

    /// <summary>The town's sounds, on host time, which keeps passing while a conversation holds the game: up while the traveller is in it.</summary>
    internal void Present(double seconds, bool inTown)
    {
        bool heard = inTown || Open;
        if (audio is null && !heard) return;
        audio ??= new(engine);
        audio.Advance(Math.Clamp(seconds, 0, MaximumPresentationStep), heard, Open, site);
        if (!heard && audio.Silent)
        {
            audio.Dispose();
            audio = null;
        }
    }

    internal void ClearInput()
    {
        hover = 0;
        Interactions.Focus.Clear();
    }

    /// <summary>Ends the conversation; the traveller walks on from where they stand.</summary>
    internal void Back()
    {
        if (!Open) return;
        Selected = null;
        ClearInput();
        OnClosed?.Invoke();
        Publish();
    }

    /// <summary>Talks to a service's keeper by name, as the use key does (debug assistance): only within reach and in sight.</summary>
    internal bool Select(string service)
    {
        if (Open || presence?.Services.FirstOrDefault(s => s.Service == service) is not PlacedService place || !IsPlaceAvailable(place))
            return false;
        return Interactions.UseTarget(new(place.Id, standing)).Performed;
    }

    /// <summary>A service choice the product should apply, or none when it only talks or is not on offer.</summary>
    internal TownServiceRequest? Choose(string service, string key, ulong revision)
    {
        // A delayed choice must not act at a different counter, or in a later conversation.
        if (!Open || revision != visit || Selected is not PlacedService selected || selected.Service != service || services is null) return null;
        if (ServiceUnavailableReason(selected) is not null)
        {
            Back();
            return null;
        }
        if (services.Offered(service, key, conditions) is ServiceChoice choice)
        {
            if (choice.Action == TownServices.Talk)
            {
                services.Record(service, choice, conditions, null);
                OnSpoken?.Invoke(services.CurrentSpeaker(service), services.CurrentSpeech(service, conditions), string.Empty);
                Publish();
                return null;
            }

            return services.Unavailable(service, choice, Blocked).Length == 0 ? new(service, choice) : null;
        }

        if (services.FindExtraTopic(service, key) is TownExtraTopic extra && extra.Reason.Length == 0)
        {
            TownExtraTopicOutcome result = extra.Run();
            if (result.EndsConversation)
            {
                Back();
                return null;
            }

            services.RecordDirect(service, extra.Key, result.Speech, result.Outcome);
            OnSpoken?.Invoke(services.CurrentSpeaker(service), result.Speech, result.Outcome);
            Publish();
        }

        return null;
    }

    /// <summary>Records what the product did for a choice, under the conditions after it.</summary>
    internal void Record(TownServiceRequest request, TownServiceOutcome outcome, TownConditions now)
    {
        conditions = now;
        if (services is not null)
        {
            services.Record(request.Service, request.Choice, conditions, outcome);
            OnSpoken?.Invoke(services.CurrentSpeaker(request.Service), services.CurrentSpeech(request.Service, conditions), outcome.Text);
        }
        Publish();
    }

    /// <summary>
    /// Evaluates and runs one topic key in the open conversation (used by <c>WanderingTownTalk</c> / <c>TalkView</c>, #13195).
    /// Returns the keeper's spoken reply (or null with <paramref name="refusal"/> when unavailable), and reports whether the action ended the conversation.
    /// </summary>
    internal string? AskTopic(
        string topicKey,
        Func<TownServiceRequest, TownServiceOutcome> applyService,
        Func<TownSite, TownConditions> conditionsNow,
        out string? refusal,
        out bool ended)
    {
        refusal = null;
        ended = false;
        if (!Open || Selected is not PlacedService selected || services is null || site is null)
        {
            refusal = "You aren't talking to anyone.";
            ended = true;
            return null;
        }

        if (ServiceUnavailableReason(selected) is string unavailable)
        {
            Back();
            refusal = unavailable;
            ended = true;
            return null;
        }

        string service = selected.Service;
        if (services.Offered(service, topicKey, conditions) is not ServiceChoice choice)
        {
            if (services.FindExtraTopic(service, topicKey) is TownExtraTopic extra)
            {
                if (extra.Reason.Length > 0)
                {
                    refusal = extra.Reason;
                    return null;
                }

                TownExtraTopicOutcome extraResult = extra.Run();
                if (extraResult.EndsConversation)
                {
                    Back();
                    ended = true;
                    return extraResult.Speech;
                }

                services.RecordDirect(service, extra.Key, extraResult.Speech, extraResult.Outcome);
                OnSpoken?.Invoke(services.CurrentSpeaker(service), extraResult.Speech, extraResult.Outcome);
                Publish();
                return extraResult.Speech;
            }

            refusal = "It isn't as it was any more.";
            return null;
        }

        string whyNot = services.Unavailable(service, choice, Blocked);
        if (whyNot.Length > 0)
        {
            refusal = whyNot;
            return null;
        }

        if (choice.Action == TownServices.Talk)
        {
            services.Record(service, choice, conditions, null);
            string said = services.CurrentSpeech(service, conditions);
            OnSpoken?.Invoke(services.CurrentSpeaker(service), said, string.Empty);
            Publish();
            return said;
        }

        TownServiceRequest request = new(service, choice);
        TownServiceOutcome outcome = applyService(request);
        if (!Open)
        {
            // E.g. opening the trade counter closes the conversation to hand off to Pack & Counter.
            ended = true;
            return outcome.Text;
        }

        Record(request, outcome, conditionsNow(site));
        return services.CurrentSpeech(service, conditions);
    }

    /// <summary>The bust's talking runs down on host time while a conversation is open.</summary>
    internal void Advance(double seconds)
    {
        if (!Open) return;
        talking = Math.Max(0, talking - Math.Max(0, seconds));
        Publish();
    }

    public InteractionSceneSnapshot ReadInteraction()
    {
        if (look is not (Vector3 eye, Vector3 forward) || session is null || frame is null || site is null || presence is null)
        {
            InteractionQuery idle = new(Vector3.Zero, -Vector3.UnitZ, TalkAngle, TalkReleaseAngle, TalkReach, TalkRelease, 1, 0, null);
            return new(idle, ReadOnlyMemory<InteractionCandidate>.Empty, $"town:none:{standing}", "talk to keeper");
        }

        InteractionQuery query = new(eye, forward, TalkAngle, TalkReleaseAngle, TalkReach, TalkRelease, 1, 0, null);
        // Computed from the world on every read: the drawing frame moves under a walking traveller.
        SpatialEntityCollider[] colliders = [.. presence.Services.Select(service => Collider(service.Id, service.Min, service.Max)),
            .. presence.Blockers.Select((box, i) => Collider(ProductIds.TownBlockerBase + (ulong)i, box.Min, box.Max))];
        InteractionCandidate[] candidates = [.. presence.Services.Where(IsPlaceAvailable).Select(place =>
        {
            Vector3 point = TalkPoint(place);
            return new InteractionCandidate(new(place.Id, standing), Talker(place), point, TalkReach,
                InteractionVisibilityQuery.Cast(engine.Spatial, session, eye, point, new(uint.MaxValue, uint.MaxValue), colliders,
                    new ulong[] { place.Id }, VisibilityClearance),
                Open ? InteractionAvailability.Unavailable : InteractionAvailability.Available, 0, InteractionRoute.Unknown);
        })];
        return new(query, candidates, $"town:{site.Key}:{standing}:{Selected?.Service ?? "walking"}", "talk to keeper");
    }

    public InteractionActionResult UseInteraction(InteractionTarget target)
    {
        if (Open || site is null || services is null || target.Revision != standing
            || presence?.Services.FirstOrDefault(s => s.Id == target.Id) is not PlacedService place)
            return new(false, "No keeper is there to talk to.");
        if (ServiceUnavailableReason(place) is string unavailable)
            return new(false, unavailable);
        conditions = ConditionsNow(site);
        visit++;
        Selected = place;
        services.Greet();
        ClearInput();
        OnOpened?.Invoke(site, place.Service, services.CurrentSpeaker(place.Service));
        OnSpoken?.Invoke(services.CurrentSpeaker(place.Service), services.CurrentSpeech(place.Service, conditions), string.Empty);
        Publish();
        return new(true, $"Talking to {Talker(place)}");
    }

    /// <summary>Display name of the keeper keeping <paramref name="place"/> (or role fallback), for unified <c>E</c> prompts (#13108).</summary>
    internal string KeeperDisplayName(PlacedService place) =>
        site is null ? content.Services[place.Service].Role : KeeperName?.Invoke(site, place.Service) ?? content.Services[place.Service].Role;

    /// <summary>Local-frame interaction point for <paramref name="place"/> (keeper face or entrance), for unified <c>E</c> prompts (#13108).</summary>
    internal Vector3 KeeperLocalPosition(PlacedService place) => TalkPoint(place);

    /// <summary>
    /// Returns why <paramref name="place"/> cannot be accessed for service now, requiring BOTH effective
    /// <see cref="TownOpeningHours"/> (<see cref="ServiceClosedReason"/>) AND keeper attendance (<see cref="IsServiceAttended"/>)
    /// (#13114 R13114-1, #13422 R13422-1).
    /// </summary>
    private string? ServiceUnavailableReason(PlacedService place)
    {
        if (site is null) return "No keeper is there to talk to.";
        string? closed = ServiceClosedReason?.Invoke(site, place.Service);
        if (!string.IsNullOrWhiteSpace(closed))
            return closed;
        if (place.Keeper is not null && IsServiceAttended is not null && !IsServiceAttended(site, place.Service))
            return "No keeper is there to talk to.";
        return null;
    }

    /// <summary>Whether <paramref name="place"/> may be interacted with now (requires both open hours and keeper attendance).</summary>
    private bool IsPlaceAvailable(PlacedService place) =>
        site is not null && ServiceUnavailableReason(place) is null;

    /// <summary>"Margot Thibodeau at The Tidewater": the keeper by name (or role fallback) where they keep.</summary>
    private string Talker(PlacedService place) => $"{KeeperName?.Invoke(site!, place.Service) ?? content.Services[place.Service].Role} at {place.Name}";

    /// <summary>Where a service is talked to, in the session's frame: its keeper at head height, or its door.</summary>
    private Vector3 TalkPoint(PlacedService place) => place.Keeper is (double x, double y, double z)
        ? Local((x, y, z)) + (Vector3.UnitY * KeeperHeight)
        : Local(place.Entrance);

    private SpatialEntityCollider Collider(ulong id, (double X, double Y, double Z) min, (double X, double Y, double Z) max) =>
        new(id, Local(min), Local(max), SelectionGroup, uint.MaxValue, true, true, false);

    private Vector3 Local((double X, double Y, double Z) world) => frame!.ToLocal(world.X, world.Y, world.Z);

    /// <summary>How long a keeper's bust talks for a line: about the time it takes to say.</summary>
    internal static double TalkSeconds(string line) =>
        Math.Clamp(line.Length / SpokenCharactersPerSecond, ShortestTalkSeconds, LongestTalkSeconds);

    /// <summary>
    /// Updates talking duration for the live 3D portrait whenever the spoken line changes, and publishes
    /// <see cref="PortraitAnchor"/> when a portrait view is active (#11642).
    /// </summary>
    private TownServiceUiFacts Converse(TownServiceUiFacts said)
    {
        if (said.Text != spoken)
        {
            spoken = said.Text;
            talking = TalkSeconds(said.Text);
        }

        return said with { Portrait = HasPortrait ? PortraitAnchor : "" };
    }

    private void Publish()
    {
        TownServiceUiFacts? service = null;
        if (Selected is PlacedService selected && services is not null && site is not null)
            service = Converse(services.Describe(selected.Service, conditions, Blocked));
        if (service is null)
        {
            spoken = "";
            talking = 0;
        }

        PlacedService? faced = Open ? null : presence?.Services.FirstOrDefault(s => s.Id == hover && IsPlaceAvailable(s));
        string promptSpeaker = faced is null || site is null
            ? ""
            : KeeperName?.Invoke(site, faced.Service) ?? content.Services[faced.Service].Role;
        string promptPlace = faced is null || site is null ? "" : faced.Name;
        TownUiFacts facts = new(Open, Selected?.Service ?? "", Selected?.Name ?? "", visit.ToString(CultureInfo.InvariantCulture), service,
            faced is null || site is null ? "" : Talker(faced),
            PromptSpeaker: promptSpeaker,
            PromptPlace: promptPlace);
        if (facts == lastFacts) return;
        lastFacts = facts;
        publish(facts);
    }

    /// <summary>The open service's conversation as published: speaker, speech, outcome and choices.</summary>
    internal string ServiceReadout => lastFacts?.Service is TownServiceUiFacts service
        ? $"speaker={service.Speaker};said={service.Text};outcome={(service.Outcome.Length > 0 ? service.Outcome : "none")};choices={service.Choices}"
        : "service=none";

    internal string Readout() => string.Create(CultureInfo.InvariantCulture,
        $"open={Open};visit={visit};town={site?.Key ?? "none"};recipe={site?.Recipe ?? "none"};means={site?.Means ?? "none"};selected={Selected?.Service ?? "none"};" +
        $"focused={(Focused.Length > 0 ? Focused : "none")};portrait={(lastFacts?.Service is null ? "none" : talking > 0 ? "talk" : "rest")};" +
        $"wet={conditions.Wet};night={conditions.Night};prompt={(lastFacts?.Prompt is { Length: > 0 } prompt ? prompt : "none")};" +
        $"{audio?.Readout ?? "voices=0;presence=0"}");

    public void Dispose()
    {
        Back();
        session?.Dispose();
        session = null;
        audio?.Dispose();
        audio = null;
    }
}
