using Rusty.Engine;

namespace CraftSurvive.Game.Modules.World;

/// <summary>The player's pose, vitals and progress, for the UI projection.</summary>
internal readonly record struct PlayerUiFacts(
    double EyeX,
    double EyeY,
    double EyeZ,
    double YawDegrees,
    double PitchDegrees,
    bool Grounded,
    bool Crouched)
{
    internal int Health { get; init; }

    internal int MaximumHealth { get; init; }

    internal int Defeats { get; init; }

    internal int Experience { get; init; }

    internal int Level { get; init; }

    internal int NextLevelExperience { get; init; }

    internal int Might { get; init; } = 5;

    internal int Agility { get; init; } = 5;

    internal int Vitality { get; init; } = 5;

    internal int Will { get; init; } = 5;

    internal int ItemsCollected { get; init; }

    internal double Stamina { get; init; }

    internal int MaximumStamina { get; init; }

    internal bool Exhausted { get; init; }

    internal bool Climbing { get; init; }

    /// <summary>How many times health has been lost this session; the HUD flashes when it rises.</summary>
    internal long HitsTaken { get; init; }

    /// <summary>Whether the player's head is under water.</summary>
    internal bool Submerged { get; init; }

    /// <summary>How long a channel sifter's spore mark has left on the player (#10971), and its share of its whole; 0 unmarked.</summary>
    internal double SporeMarkSeconds { get; init; }

    internal double SporeMarkShare { get; init; }

    /// <summary>Ruin fixture hazards (#10963): whether held by a fixture, struggle share [0..1], and remaining numb seconds.</summary>
    internal bool Seized { get; init; }

    internal double SeizedStruggle { get; init; }

    internal double NumbSeconds { get; init; }

    /// <summary>What placing builds now and the keys that change it (#9729); empty where nothing can be built.</summary>
    internal string Building { get; init; } = string.Empty;

    /// <summary>Active surface footing under the player's feet when slippery (e.g. ice/wet, #11275); empty on normal dry ground.</summary>
    internal string Footing { get; init; } = string.Empty;

    /// <summary>Most recent material hardness / Ancient masonry refusal message (#11289).</summary>
    internal string LastEditNotice { get; init; } = string.Empty;

    /// <summary>Monotonic counter incremented on every edit refusal notice (#11289).</summary>
    internal long EditNoticeSequence { get; init; }

    /// <summary>Id of the active artificial debug room, or empty in the open world.</summary>
    internal string DebugRoom { get; init; } = string.Empty;

    /// <summary>Active mist-sump guideline status and attack cue (#10173); empty when inactive outside line-lab.</summary>
    internal string Guideline { get; init; } = string.Empty;

    /// <summary>First-person combat weapon, arena AI state, and console button prompt.</summary>
    internal string Combat { get; init; } = string.Empty;

    /// <summary>A gun's own sights are up, so the crosshair is not drawn.</summary>
    internal bool AimingThroughSights { get; init; }

    /// <summary>True when the equipped weapon is drawn/readied, false when put away (#12728).</summary>
    internal bool WeaponReady { get; init; } = true;

    /// <summary>True while the player stands inside a separate space (cave/dungeon or debug room) whose coordinates are not overworld coordinates (#11783 R11783-12).</summary>
    internal bool InSeparateSpace { get; init; }

    /// <summary>True when the player's last gameplay input came from a controller rather than keyboard/mouse (#12646).</summary>
    internal bool OnController { get; init; }

    /// <summary>Dynamic keyboard label for the Use action from <c>PlayerControls.Label</c> (#12646).</summary>
    internal string UseKeyLabel { get; init; } = "E";

    /// <summary>Dynamic controller button label for the Use action from <c>PlayerControls.Label</c> (#12646).</summary>
    internal string UseControllerLabel { get; init; } = "X";
}

/// <summary>One C#-owned non-item hotbar slot binding (formula, technique, or field action, #11785).</summary>
internal readonly record struct HotbarSlotBinding(
    int Slot,
    string Kind,
    string Id,
    string Label,
    string Use,
    int Count = 0,
    bool Usable = true,
    string Refusal = "");

/// <summary>One C#-owned outcome log entry with a stable monotonic identity so identical consecutive messages still appear (#11785).</summary>
internal readonly record struct UiOutcomeEntry(long Id, string Text, string Tone = "info");

/// <summary>One C#-owned bindable option advertised to the hotbar assignment UI (#11785 R11785-9).</summary>
internal readonly record struct HotbarBindOption(string Kind, string Id, string Label);

/// <summary>What the player's UI requests came to, the build palette, C#-owned hotbar bindings, and structured outcome log.</summary>
internal readonly record struct ActionUiFacts(
    long Applied,
    long Refused,
    string Last,
    string Palette,
    IReadOnlyList<HotbarSlotBinding>? HotbarBindings = null,
    IReadOnlyList<UiOutcomeEntry>? Outcomes = null,
    IReadOnlyList<HotbarBindOption>? BindableEntries = null,
    bool UndoAllowed = false,
    string UndoReason = "Nothing to undo.");

/// <summary>
/// What the journal knows, for the UI projection: its counts, the last place as numbers, and that
/// place named for a player.
/// </summary>
internal readonly record struct DiscoveryUiFacts(
    double Places,
    double Visited,
    double Seen,
    double Refused,
    double NearestMetres,
    double LastX,
    double LastZ,
    double LastKind,
    double LastStage,
    double LastTick,
    string LastFound,
    string Journal);

/// <summary>One plain-prose expedition field note projected into the Journal (word heard on the frontier, not a chore checklist, #13247).</summary>
internal readonly record struct JournalNoteUiFact(
    string Id,
    string Heading,
    string Speaker,
    string When,
    string Body,
    bool Settled = false);

/// <summary>C#-owned eligible move, half-split, and equipment drop targets for one occupied inventory slot (#11784 R11784-5, #11804).</summary>
internal readonly record struct SlotDropRule(
    int Slot,
    IReadOnlyList<int> MoveTargets,
    IReadOnlyList<int> SplitTargets,
    string EquipSlot = "");

/// <summary>One projected equipment slot on the traveller (empty or occupied, with C#-owned valid unequip destinations, #11804).</summary>
internal readonly record struct EquippedSlotUiFact(
    string SlotId,
    string Label,
    bool Equipped,
    string ItemId = "",
    string ItemName = "",
    int Armour = 0,
    int GuardBonus = 0,
    double Warmth = 0d,
    double Waterproof = 0d,
    string WeaponId = "",
    string Summary = "",
    IReadOnlyList<int>? UnequipTargets = null);

/// <summary>Aggregate combat and weather bonuses from all equipped gear (#11804).</summary>
internal readonly record struct EquipmentSummaryUiFact(
    int Armour,
    int GuardBonus,
    double Warmth,
    double Waterproof,
    string WeaponName);

/// <summary>
/// What the player carries, for the UI projection: the items as one line, each occupied slot as a
/// <c>slot|id|name|count|use</c> entry (use is food, healing, light, equipment, or material), the recipe book as
/// <c>id|makes|count|name*count+name*count|ready</c> entries, entries separated by <c>;</c>, how
/// much is carried of how much can be, the torches for lights, and what the last inventory action
/// came to.
/// </summary>
internal readonly record struct InventoryUiFacts(string Carried, string Items, string RecipeBook, double Load, double Limit, int Torches, string Last)
{
    /// <summary>How many hotbar slots there are, numbered first, and pack slots after them.</summary>
    internal double HotbarSlots { get; init; }

    internal double PackSlots { get; init; }

    /// <summary>The selected hotbar slot.</summary>
    internal double Selected { get; init; }

    /// <summary>Monotonic sequence for automatic pickup / supply-cache inventory outcomes that bypass PlayerActionModule (#11783 R11783-9, R11783-10).</summary>
    internal long PassiveOutcomeId { get; init; }

    /// <summary>Ordered buffer of all automatic pickup / supply-cache outcomes so multi-drop ticks never lose earlier pickups.</summary>
    internal IReadOnlyList<UiOutcomeEntry>? PassiveOutcomes { get; init; }

    /// <summary>C#-owned valid move/split/equip destinations computed by <see cref="Inventory.InventorySlots.PlanMove"/> (#11784 R11784-5, #11804).</summary>
    internal IReadOnlyList<SlotDropRule>? SlotDropRules { get; init; }

    /// <summary>Structured snapshot of all 6 wearable/wielded equipment slots (#11804).</summary>
    internal IReadOnlyList<EquippedSlotUiFact>? Equipment { get; init; }

    /// <summary>Aggregate stats from all currently equipped gear (#11804).</summary>
    internal EquipmentSummaryUiFact? EquipmentSummary { get; init; }
}

/// <summary>
/// Where the player stands with dungeons, for the UI projection: outside, loading (with progress) or
/// inside, the prompt to show, whether entering or leaving is possible now, and the last outcome.
/// </summary>
internal readonly record struct DungeonUiFacts(string State, double Progress, string Prompt, bool CanEnter, bool CanLeave, string Last, string LanternPhase = "");

/// <summary>The player's survival tracks for the UI projection: food and air, and the last harm they did.</summary>
/// <summary>The survival tracks for the HUD, with how wet and chilled the player is (whole percents) and the weather over them (#9741).</summary>
internal readonly record struct SurvivalUiFacts(double Satiety, double Breath, double MaximumBreath, string LastHarm,
    double Wetness = 0, double Chill = 0, string Weather = "", bool Sheltered = true, bool WeatherWounds = false, string RestRefusal = "",
    long HarmSequence = 0, bool AirShowing = false);

/// <summary>The world's conditions for the UI projection: the time as a player reads it, calendar year/season/day, daylight, and difficulty.</summary>
internal readonly record struct ConditionsUiFacts(
    string Time,
    double Daylight,
    bool Night,
    string Difficulty,
    string Difficulties,
    long Day = 1,
    int Year = 1,
    string Season = "");

/// <summary>The world's facts for the UI projection, read when it is published.</summary>
internal readonly record struct WorldUiFacts(VoxelSceneReadout Scene, int OverlayEntries);

/// <summary>The sled for the pack screen and compass (#9473, #11783): whether it is within reach, load, cargo, and world XZ.</summary>
internal readonly record struct SledUiFacts(bool Near, int Load, int Limit, string Cargo, double DistanceMetres, string ExpeditionPrompt = "",
    double X = double.NaN, double Z = double.NaN, string Notice = "", long NoticeSequence = 0);

/// <summary>
/// The pause and startup title menu (#9916, #11669): whether the game is held under the pause menu or the
/// startup title screen, whether the host can quit, whether a world is ready to continue, and the
/// product-declared Debug Start presets and registered overlay layers as JSON.
/// </summary>
internal readonly record struct GameMenuUiFacts(
    bool Paused,
    bool QuitAvailable,
    bool OnTitle = false,
    bool HasWorld = false,
    string DebugStartsJson = "",
    string OverlayLayersJson = "",
    string ActiveDebugRoom = "",
    long RadialOpenSequence = 0,
    long ScreenOpenSequence = 0,
    string ScreenOpenTarget = "",
    bool PassingInPause = false,
    bool ScreenStickOwned = false,
    float ScreenStickX = 0f,
    float ScreenStickY = 0f,
    string ScreenFocusOwner = "");

/// <summary>
/// Talking in a walked town (#9895, #11405): whether a conversation is open, the service and its place, the conversation's
/// identity, what is said, and, while walking, the keeper the traveller faces ("Mara at The Gull's Rest"), or none.
/// </summary>
internal readonly record struct TownUiFacts(
    bool Open,
    string Selected,
    string SelectedName,
    string Visit,
    TownServiceUiFacts? Service,
    string Prompt,
    string PromptSpeaker = "",
    string PromptPlace = "");

/// <summary>
/// A service conversation: who speaks, what is said, the name the UI anchors its portrait window under (empty when the
/// keeper has no portrait), the choices (key|label|detail|enabled|reason|kind) and what the last one did.
/// </summary>
internal readonly record struct TownServiceUiFacts(string Speaker, string Role, string Text, string Portrait,
    string Choices, string Outcome, string Hint);

/// <summary>
/// The casting panel (#10529): the trigrams to compose from (id|glyph|name|lines, ';' between), every hexagram
/// (number|upper|lower|name), the composition chosen, what it compiles to (its label, its trigrams and balance, its steps,
/// and its JSON), the shipped formulas (id|label), the overlays (quantity|label) and the one shown, and what the last cast did.
/// </summary>
internal readonly record struct ChemistryUiFacts(string Trigrams, string Hexagrams, string Upper, string Lower, string Composed, string Detail,
    string Steps, string Json, string Formulas, string Overlays, string Overlay, string Last);

/// <summary>One choice shown in the unified HUD prompt when holding Use on a multi-use thing (#13108).</summary>
internal readonly record struct ThingsPromptChoice(string VerbId, string Label, string? Refusal);

/// <summary>
/// Unified contextual interaction prompt produced directly from <see cref="RustyWorlds.Handling.Pointing"/>
/// and <see cref="RustyWorlds.Handling.UseKey"/> so prompt words and execution always ask the exact same
/// question (<c>docs/things.md</c> Rule 1, #13108).
/// </summary>
internal sealed record ThingsPromptSnapshot(
    string ThingId,
    string Action,
    string Label,
    string Detail,
    string? Refusal,
    bool ShowingList,
    IReadOnlyList<ThingsPromptChoice> Choices,
    int ChosenIndex);

internal readonly record struct WorldMapUiFacts(bool Open, string Seed, int Size, string Sites, string Message, long Generation,
    string Travel, string TravelPhase, string Supplies, string Event, int TravelSpeed,
    bool HasWaypoint = false, double WaypointX = 0, double WaypointZ = 0, string CurrentPlace = "", bool Preparing = false, string Warning = "",
    bool WeatherPreparing = false);

/// <summary>
/// The product's one UI stream. Owners push their facts - the player its pose and vitals, discovery
/// its counts, the UI actions their outcome, the world its scene - and each push republishes the
/// whole projection.
/// </summary>
internal sealed class ProductUiPublisher : IDisposable
{
    /// <summary>
    /// The product's one UI stream and its contract, which the project file and the UI
    /// (<c>src/ui/hud.ts</c>) name too.
    /// </summary>
    internal const string StreamName = "craftsurvive.game";
    internal const string StreamContract = "craftsurvive.game.v1";

    private readonly IEngineContext engine;
    private UiStream? stream;
    private Func<WorldUiFacts>? world;
    private PlayerUiFacts? player;
    private DiscoveryUiFacts? discovery;
    private ActionUiFacts? actions;
    private ConditionsUiFacts? conditions;
    private SurvivalUiFacts? survival;
    private InventoryUiFacts? inventory;
    private DungeonUiFacts? dungeon;
    private ulong sequence;
    private WorldMapUiFacts? map;
    private TownUiFacts? town;
    private SledUiFacts? sled;
    private ChemistryUiFacts? chemistry;
    private ThingsPromptSnapshot? thingsPrompt;
    private IReadOnlyList<JournalNoteUiFact>? journalNotes;
    private Func<Rusty.Engine.UiValueBuilder, uint>? worldsPackWriter;
    private Func<Rusty.Engine.UiValueBuilder, uint>? worldsHotbarWriter;
    private Func<Rusty.Engine.UiValueBuilder, uint>? worldsCommandsWriter;
    private Func<Rusty.Engine.UiValueBuilder, uint>? worldsTalkWriter;
    private Func<Rusty.Engine.UiValueBuilder, uint>? worldsWordsWriter;

    /// <summary>Raised whenever an outcome is appended so <c>WanderingWordsLog</c> records it into <c>TextLog</c> without adding a <c>RustyWorlds</c> reference here (#13195).</summary>
    internal event Action<string, string, string?, bool>? OnTextLogged;

    // Monotonic C#-owned outcome log merged across actions, edit refusals, survival harm, and discoveries (#11785).
    private const int MaximumOutcomeLog = 6;
    private readonly List<UiOutcomeEntry> outcomeLog = [];
    private long outcomeSequence;
    private long seenActionOutcomeId;
    private long seenInventoryOutcomeId;
    private long seenEditNoticeSeq;
    private double seenDiscoveryTick;
    private long seenHarmSequence;

    private void AppendOutcome(string text, string tone)
    {
        if (string.IsNullOrWhiteSpace(text) || string.Equals(text, "none", StringComparison.OrdinalIgnoreCase)) return;
        outcomeLog.Add(new UiOutcomeEntry(++outcomeSequence, text, tone));
        while (outcomeLog.Count > MaximumOutcomeLog) outcomeLog.RemoveAt(0);
        string kind = tone switch
        {
            "danger" => "happened",
            "warn" => "refusal",
            "ok" => "deed",
            _ => "notice",
        };
        OnTextLogged?.Invoke(kind, text, null, tone is "danger" or "warn");
    }

    /// <summary>How many projections this publisher has sent.</summary>
    internal ulong Published => sequence;

    /// <summary>Current merged outcome entries held by the publisher.</summary>
    internal IReadOnlyList<UiOutcomeEntry> CurrentOutcomes => outcomeLog;

    internal ProductUiPublisher(IEngineContext engine) => this.engine = engine ?? throw new ArgumentNullException(nameof(engine));

    /// <summary>
    /// Open the product's stream. The product does this at start, before any world exists, so a
    /// fresh store's generating map is published; the terrain later attaches its scene facts.
    /// </summary>
    internal void OpenStream() => stream ??= engine.Ui.OpenStream(new UiStreamRequest(StreamName, StreamContract));

    internal void Open(string name, string contract, Func<WorldUiFacts> worldFacts)
    {
        stream ??= engine.Ui.OpenStream(new UiStreamRequest(name, contract));
        world = worldFacts ?? throw new ArgumentNullException(nameof(worldFacts));
    }

    /// <summary>
    /// Clears visible pre-restart outcomes and producer high-water marks while keeping
    /// <see cref="outcomeSequence"/> strictly monotonic so both C# and the DOM display the first post-restart outcome (#11783 R11783-8, #11785 R11785-12).
    /// </summary>
    internal void ResetOutcomes()
    {
        outcomeLog.Clear();
        seenActionOutcomeId = 0;
        seenInventoryOutcomeId = 0;
        seenEditNoticeSeq = 0;
        seenDiscoveryTick = 0;
        seenHarmSequence = 0;
        if (actions is ActionUiFacts currentActions)
        {
            actions = currentActions with { Outcomes = [], HotbarBindings = [] };
        }
    }

    /// <summary>Aligns the discovery outcome high-water mark with a restored journal without appending an outcome (#11785 R11785-16).</summary>
    internal void AlignDiscoveryCursor(double lastTick)
    {
        if (lastTick > seenDiscoveryTick)
        {
            seenDiscoveryTick = lastTick;
        }
    }

    internal void ResetWorld()
    {
        world = null; player = null; discovery = null; actions = null; conditions = null; survival = null; inventory = null; dungeon = null; sled = null;
        chemistry = null; thingsPrompt = null; journalNotes = null; worldsPackWriter = null; worldsHotbarWriter = null;
        worldsCommandsWriter = null; worldsTalkWriter = null; worldsWordsWriter = null;
        ResetOutcomes();
    }

    internal void BindWorldsPack(
        Func<Rusty.Engine.UiValueBuilder, uint>? packWriter,
        Func<Rusty.Engine.UiValueBuilder, uint>? hotbarWriter)
    {
        worldsPackWriter = packWriter;
        worldsHotbarWriter = hotbarWriter;
    }

    internal void BindWorldsCommands(Func<Rusty.Engine.UiValueBuilder, uint>? commandsWriter) => worldsCommandsWriter = commandsWriter;

    internal void BindWorldsTalk(Func<Rusty.Engine.UiValueBuilder, uint>? talkWriter) => worldsTalkWriter = talkWriter;

    internal void BindWorldsWords(Func<Rusty.Engine.UiValueBuilder, uint>? wordsWriter) => worldsWordsWriter = wordsWriter;

    internal void PublishThingsPrompt(ThingsPromptSnapshot? prompt)
    {
        if (SameThingsPrompt(thingsPrompt, prompt)) return;
        thingsPrompt = prompt;
        Publish();
    }

    private static bool SameThingsPrompt(ThingsPromptSnapshot? left, ThingsPromptSnapshot? right)
    {
        if (ReferenceEquals(left, right)) return true;
        if (left is null || right is null) return false;
        if (left.ThingId != right.ThingId || left.Action != right.Action || left.Label != right.Label
            || left.Detail != right.Detail || left.Refusal != right.Refusal
            || left.ShowingList != right.ShowingList || left.ChosenIndex != right.ChosenIndex
            || left.Choices.Count != right.Choices.Count)
            return false;
        for (int i = 0; i < left.Choices.Count; i++)
        {
            if (left.Choices[i] != right.Choices[i]) return false;
        }
        return true;
    }

    internal void PublishTown(TownUiFacts facts) { town = facts; Publish(); }

    internal void PublishMap(WorldMapUiFacts facts) { map = facts; Publish(); }

    /// <summary>The pause menu (#9916): the install's, so a world's reset keeps it.</summary>
    internal void PublishMenu(GameMenuUiFacts facts)
    {
        if (menu == facts) return;
        menu = facts;
        Publish();
    }

    private GameMenuUiFacts? menu;

    internal void PublishSled(SledUiFacts facts)
    {
        if (sled == facts) return;
        sled = facts;
        Publish();
    }

    internal void PublishChemistry(ChemistryUiFacts facts)
    {
        if (chemistry == facts) return;
        chemistry = facts;
        Publish();
    }

    internal void PublishPlayer(PlayerUiFacts facts)
    {
        if (facts.EditNoticeSequence > seenEditNoticeSeq)
        {
            seenEditNoticeSeq = facts.EditNoticeSequence;
            AppendOutcome(facts.LastEditNotice, "warn");
        }

        player = facts;
        Publish();
    }

    internal void PublishDiscovery(DiscoveryUiFacts facts)
    {
        if (facts.LastTick > seenDiscoveryTick && !string.IsNullOrWhiteSpace(facts.LastFound))
        {
            seenDiscoveryTick = facts.LastTick;
            AppendOutcome($"Found {facts.LastFound}", "ok");
        }

        discovery = facts;
        Publish();
    }

    internal void PublishJournalNotes(IReadOnlyList<JournalNoteUiFact>? notes)
    {
        if (SameJournalNotes(journalNotes, notes)) return;
        journalNotes = notes is { Count: > 0 } ? [.. notes] : null;
        Publish();
    }

    private static bool SameJournalNotes(IReadOnlyList<JournalNoteUiFact>? left, IReadOnlyList<JournalNoteUiFact>? right)
    {
        int leftCount = left?.Count ?? 0;
        int rightCount = right?.Count ?? 0;
        if (leftCount != rightCount) return false;
        for (int i = 0; i < leftCount; i++)
            if (left![i] != right![i]) return false;
        return true;
    }

    internal void PublishActions(ActionUiFacts facts)
    {
        if (facts.Outcomes is IReadOnlyList<UiOutcomeEntry> entries)
        {
            foreach (UiOutcomeEntry entry in entries)
            {
                if (entry.Id > seenActionOutcomeId)
                {
                    seenActionOutcomeId = entry.Id;
                    AppendOutcome(entry.Text, entry.Tone);
                }
            }
        }

        actions = facts;
        Publish();
    }

    internal void PublishDungeon(DungeonUiFacts facts)
    {
        dungeon = facts;
        Publish();
    }

    internal void PublishInventory(InventoryUiFacts facts)
    {
        if (facts.PassiveOutcomes is IReadOnlyList<UiOutcomeEntry> entries)
        {
            foreach (UiOutcomeEntry entry in entries)
            {
                if (entry.Id > seenInventoryOutcomeId)
                {
                    seenInventoryOutcomeId = entry.Id;
                    AppendOutcome(entry.Text, entry.Tone);
                }
            }
        }

        inventory = facts;
        Publish();
    }

    internal void PublishSurvival(SurvivalUiFacts facts)
    {
        if (facts.HarmSequence > seenHarmSequence)
        {
            seenHarmSequence = facts.HarmSequence;
            AppendOutcome(facts.LastHarm, "danger");
        }

        survival = facts;
        Publish();
    }

    internal void PublishConditions(ConditionsUiFacts facts)
    {
        conditions = facts;
        Publish();
    }

    internal void Publish()
    {
        if (stream is null)
        {
            return;
        }

        // Without a world there is no scene; the map and its generating message still publish.
        WorldUiFacts? facts = world?.Invoke();
        sequence++;
        engine.Ui.PublishProjection(new UiProjection(stream,
            ProductUiProjection.Create(facts, player, discovery, actions, conditions, survival, inventory, dungeon, map, sled, menu, town,
                chemistry, outcomeLog, thingsPrompt, worldsPackWriter, worldsHotbarWriter, worldsCommandsWriter, worldsTalkWriter, worldsWordsWriter, journalNotes)));
    }

    public void Dispose()
    {
        stream?.Dispose();
        stream = null;
    }
}
