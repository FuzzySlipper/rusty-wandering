using System.Globalization;
using System.Text;
using System.Text.Json;
using CraftSurvive.Game.Modules.Actions;
using CraftSurvive.Game.Modules.World;
using Rusty.Engine;
using Rusty.Engine.Input;
using RustyWorlds.Actors;
using RustyWorlds.Developing;
using RustyWorlds.Holding;
using RustyWorlds.Moving;

namespace CraftSurvive.Game.Modules.Debugging;

/// <summary>Snapshot of live resident info shown on the Observe developer page.</summary>
internal readonly record struct DeveloperResidentRow(string ShortHex, string Label, bool Followed);

/// <summary>Snapshot of an awake creature's current <see cref="Chooser{T}"/> decision shown on the Observe developer page (#13246).</summary>
internal readonly record struct DeveloperCreatureRow(int Id, string Label, string ChoiceSummary, bool Followed);

/// <summary>Live observation facts supplied to <see cref="WanderingDeveloperPages"/> only while the menu is read.</summary>
internal readonly record struct DeveloperObserveSnapshot(
    bool WorldBuilt,
    ObserverCameraMode CameraMode,
    bool Schematic,
    double TimeScale,
    string WeatherPreset,
    string ClockSummary,
    string ObserverSummary,
    string ActiveTownSummary,
    string ActiveDebugRoom,
    string AutosaveSummary,
    IReadOnlyList<DeveloperResidentRow> Residents,
    string PlayHelpHeading = "",
    IReadOnlyList<string>? PlayHelpLines = null,
    IReadOnlyList<DeveloperCreatureRow>? Creatures = null,
    string FollowedExplain = "");

/// <summary>Live first-person view, stick, and <see cref="BodyMotion"/> facts shown on the View &amp; Feel developer page (#13264).</summary>
internal readonly record struct DeveloperViewSnapshot(
    bool WorldBuilt,
    double WorldFovDegrees,
    double HandFovDegrees,
    float? DeveloperHandFovOverride,
    float CameraMotion,
    float AimProgress,
    ControlFocus Focus,
    bool MoveStickLatched,
    bool LookStickLatched,
    bool AssistEnabled,
    bool FineAimOverride,
    MotionAmounts Amounts,
    float GaitDistance,
    long LandingCount,
    long CueCount,
    string LastOutcome,
    double HitstopRate,
    ViewOffset ViewOffset,
    HandOffset RightHand,
    HandOffset LeftHand);

/// <summary>
/// C#-declared <see cref="DeveloperPage"/>s served through <see cref="RustyWorlds.Developing.MenuDebugModule"/>
/// (<c>menu.list</c>, <c>menu.data</c>) for <c>worlds-developer.ts</c> (#13098).
/// Replaces the hand-rolled <c>src/ui/observe.ts</c> panel with shared command-backed pages while keeping
/// every control bound to an ordinary debug command.
/// </summary>
internal static class WanderingDeveloperPages
{
    private const string FiveGameMinutesPlaySeconds = "4.167";
    private const int MaxResidentRows = 32;

    private static readonly (string Label, string Scale)[] SpeedPresets =
    [
        ("Pause", "0"),
        ("1×", "1"),
        ("5×", "5"),
        ("15×", "15"),
        ("30×", "30"),
        ("60×", "60"),
    ];

    private static readonly (string Label, string Hour)[] HourPresets =
    [
        ("06:00", "6"),
        ("10:00", "10"),
        ("18:30", "18.5"),
        ("22:30", "22.5"),
    ];

    private static readonly (string Label, string Token)[] WeatherPresets =
    [
        ("Auto", "auto"),
        ("Clear", "clear"),
        ("Light rain", "light-rain"),
        ("Heavy rain", "heavy-rain"),
        ("Storm", "storm"),
        ("Cold", "cold"),
    ];

    /// <summary>Builds all developer menu pages in tab order.</summary>
    internal static IReadOnlyList<DeveloperPage> CreatePages(
        Overlays overlays,
        Timings timings,
        Func<DeveloperObserveSnapshot> readSnapshot,
        Func<StrikeLog?>? readStrikeLog = null,
        Func<string>? readGoodsSummary = null,
        Func<string>? readNoticingSummary = null,
        Func<string>? readDaysSummary = null,
        Func<string>? readMindsSummary = null,
        Func<DeveloperViewSnapshot>? readViewSnapshot = null)
    {
        ArgumentNullException.ThrowIfNull(overlays);
        ArgumentNullException.ThrowIfNull(timings);
        ArgumentNullException.ThrowIfNull(readSnapshot);

        List<DeveloperPage> pages =
        [
            EveryGamesPages.OverlaysOf(overlays),
            ObservePage(readSnapshot),
            StartsPage(readSnapshot),
            SavingPage(readSnapshot),
            EveryGamesPages.Slow(timings),
        ];
        if (readViewSnapshot is not null)
            pages.Add(ViewAndFeelPage(readViewSnapshot));
        if (readStrikeLog is not null)
            pages.Add(EveryGamesPages.Blows(readStrikeLog));
        if (readGoodsSummary is not null)
            pages.Add(GoodsPage(readGoodsSummary));
        if (readNoticingSummary is not null)
            pages.Add(NoticingPage(readNoticingSummary));
        if (readDaysSummary is not null)
            pages.Add(DaysPage(readDaysSummary));
        if (readMindsSummary is not null)
            pages.Add(MindsPage(readMindsSummary));
        return pages;
    }

    /// <summary>
    /// Formats <see cref="Overlays"/> as the <c>{"sets":[...]}</c> JSON published in
    /// <c>ProductUiProjection</c> (<c>menuOverlayLayers</c>) for the Title/System Debug Starts form.
    /// </summary>
    internal static string DescribeOverlaysJson(Overlays overlays)
    {
        ArgumentNullException.ThrowIfNull(overlays);
        HashSet<string> enabled = new(overlays.On, StringComparer.Ordinal);
        using MemoryStream buffer = new();
        using (Utf8JsonWriter writer = new(buffer))
        {
            writer.WriteStartObject();
            writer.WriteStartArray("sets");
            foreach (IOverlay layer in overlays.Here)
            {
                writer.WriteStartObject();
                writer.WriteString("name", layer.Name);
                writer.WriteString("group", GroupForOverlay(layer.Name));
                writer.WriteString("description", layer.Shows);
                writer.WriteBoolean("on", enabled.Contains(layer.Name));
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    internal static string GroupForOverlay(string name)
    {
        int dot = name.IndexOf('.');
        string prefix = dot > 0 ? name[..dot] : name;
        return prefix switch
        {
            "people" => "People",
            "creatures" => "Creatures",
            "debug" => "Debug Rooms",
            _ => prefix.Length > 0 ? char.ToUpperInvariant(prefix[0]) + prefix[1..] : "Overlays",
        };
    }

    /// <summary>
    /// Builds a live "How to play now" structured panel for <see cref="PageLines.Panel"/> showing only what
    /// holds for the current scene, device, and camera mode (<c>docs/screens.md</c>, #13195).
    /// </summary>
    internal static (string Heading, IReadOnlyList<string> Lines) BuildPlayHelp(
        PlayerControls? controls,
        ObserverCameraMode cameraMode,
        string where,
        bool sticksSwapped = false)
    {
        bool onController = controls?.OnController == true;
        string device = onController ? "controller" : "keyboard & mouse";
        string mode = cameraMode switch
        {
            ObserverCameraMode.Off => "walking",
            ObserverCameraMode.OverheadTown => "overhead town",
            ObserverCameraMode.FreeFly => "free-fly",
            ObserverCameraMode.Follow => "following",
            _ => "observing",
        };
        string place = string.IsNullOrWhiteSpace(where) ? "overworld" : where;
        string heading = $"How to play now — {place} ({device}, {mode})";

        string Key(InputAction action, string fallback) =>
            controls?.Label(action) is { Length: > 0 } label ? label : fallback;

        if (cameraMode != ObserverCameraMode.Off)
        {
            return (heading, [
                "Observer camera is active; the player stays anchored so nearby towns and simulation keep running.",
                "Move with WASD / arrows, steer view with mouse drag or Q/E, or choose First-person below to walk again.",
                "Developer menu: ` toggles; Escape closes overlays one step at a time before opening Pause.",
            ]);
        }

        if (onController)
        {
            string moveStick = sticksSwapped ? "Right Stick" : "Left Stick";
            string lookStick = sticksSwapped ? "Left Stick" : "Right Stick";
            return (heading, [
                $"{moveStick} moves, {lookStick} looks; {Key(WanderingControls.Jump, "A")} jumps, {Key(WanderingControls.Sprint, "L3")} sprints, {Key(WanderingControls.Crouch, "B")} crouches/dives.",
                $"{Key(WanderingControls.Use, "X")} uses what you face (hold for multi-action menu); {Key(WanderingControls.Climb, "D-pad Left")} climbs; {Key(WanderingControls.Primary, "RT")} strikes/digs/places, {Key(WanderingControls.Aim, "LT")} aims.",
                $"{Key(WanderingControls.HotbarPrev, "LB")}/{Key(WanderingControls.HotbarNext, "RB")} step hotbar, {Key(WanderingControls.HotbarUse, "D-pad Up")} uses slot, {Key(WanderingControls.Radial, "Y")} opens Command Radial.",
                "Menus (fixed): A selects, B steps back one layer at a time, LB/RB step tabs, LT/RT scroll pages or replies, Start pauses.",
            ]);
        }

        return (heading, [
            $"{Key(WanderingControls.MoveForward, "W")}/{Key(WanderingControls.MoveLeft, "A")}/{Key(WanderingControls.MoveBackward, "S")}/{Key(WanderingControls.MoveRight, "D")} and mouse move and look; {Key(WanderingControls.Jump, "Space")} jumps, {Key(WanderingControls.Sprint, "Shift")} sprints, {Key(WanderingControls.Crouch, "Ctrl")} crouches/dives.",
            $"{Key(WanderingControls.Use, "E")} uses what you face (hold for numbered 1–9 action menu); {Key(WanderingControls.Climb, "F")} climbs; {Key(WanderingControls.Primary, "Left-Click")} strikes/digs/places, {Key(WanderingControls.Aim, "Right-Click")} aims, {Key(WanderingControls.ReadyWeapon, "V")} readies weapon.",
            $"1–9 or wheel select hotbar, {Key(WanderingControls.HotbarUse, "R")} uses slot, {Key(WanderingControls.Radial, "X")} opens Command Radial; {Key(WanderingControls.Pack, "I")} Pack, {Key(WanderingControls.Character, "U")} Character, {Key(WanderingControls.Fieldcraft, "K")} Fieldcraft, {Key(WanderingControls.Journal, "M")} Journal.",
            "Menus (fixed): Enter selects, Escape steps back one layer at a time (never double-closing on hold), [ / ] step tabs, PgUp/PgDn scroll pages or conversation replies, ` toggles Developer Tools.",
        ]);
    }

    private static void WritePlayHelpPanel(PageLines page, DeveloperObserveSnapshot snap)
    {
        if (!string.IsNullOrWhiteSpace(snap.PlayHelpHeading) && snap.PlayHelpLines is { Count: > 0 })
        {
            page.Panel(snap.PlayHelpHeading, snap.PlayHelpLines);
            return;
        }

        string where = !snap.WorldBuilt ? "no world"
            : !string.IsNullOrWhiteSpace(snap.ActiveDebugRoom) ? $"room:{snap.ActiveDebugRoom}"
            : "overworld";
        (string heading, IReadOnlyList<string> lines) = BuildPlayHelp(controls: null, snap.CameraMode, where);
        page.Panel(heading, lines);
    }

    private static DeveloperPage ObservePage(Func<DeveloperObserveSnapshot> readSnapshot) =>
        new("observe", "Observe", page =>
        {
            DeveloperObserveSnapshot snap = readSnapshot();
            WritePlayHelpPanel(page, snap);
            if (!snap.WorldBuilt)
            {
                page.Says("No world is active yet.");
                return;
            }

            page.Under("Camera & View");
            string currentCamera = snap.CameraMode switch
            {
                ObserverCameraMode.Off => "First-person",
                ObserverCameraMode.OverheadTown => "Overhead town",
                ObserverCameraMode.FreeFly => "Free-fly",
                _ => "Following",
            };
            page.Choice("View", currentCamera,
            [
                ("First-person", "debug.observe.mode off"),
                ("Overhead town", "debug.observe.town"),
                ("Free-fly", "debug.observe.mode free"),
            ]);
            page.Switch(
                "Schematic clutter hidden",
                snap.Schematic,
                "debug.observe.schematic on",
                "debug.observe.schematic off",
                "Hide terrain grass and clutter for clear overhead observation.");

            page.Under("Time & Weather");
            string currentSpeed = SpeedLabel(snap.TimeScale);
            page.Choice("Speed", currentSpeed, SpeedPresets.Select(p => (p.Label, $"debug.time.scale {p.Scale}")));
            page.Button("+5m live step", $"debug.time.step {FiveGameMinutesPlaySeconds}", "Advance 5 in-game minutes in bounded live walking sub-steps.");
            page.Choice("Jump hour", null, HourPresets.Select(p => (p.Label, $"craft.world.hour {p.Hour}")));
            page.Choice("Weather", WeatherLabel(snap.WeatherPreset), WeatherPresets.Select(p => (p.Label, $"debug.weather.override {p.Token}")));

            page.Panel("Active Town & Status", snap.ClockSummary, snap.ObserverSummary, snap.ActiveTownSummary);

            if (!string.IsNullOrWhiteSpace(snap.FollowedExplain))
                page.Panel("Followed Decision & Explain", snap.FollowedExplain.Split('\n'));

            if (snap.Creatures is { Count: > 0 } awakeCreatures)
            {
                page.Under("Awake Creatures");
                foreach (DeveloperCreatureRow creature in awakeCreatures)
                {
                    page.Row(
                        creature.Label,
                        creature.ChoiceSummary,
                        creature.Followed,
                        [
                            ("Follow", $"debug.observe.follow creature:{creature.Id}"),
                            ("Explain", $"craft.creature.explain {creature.Id}"),
                        ]);
                }
            }

            if (snap.Residents.Count > 0)
            {
                page.Under("Town Residents");
                foreach (DeveloperResidentRow resident in snap.Residents.Take(MaxResidentRows))
                {
                    page.Row(
                        resident.Label,
                        resident.ShortHex,
                        resident.Followed,
                        [
                            ("Follow", $"debug.observe.follow {resident.ShortHex}"),
                            ("Inspect", $"craft.people.inspect {resident.ShortHex} near"),
                        ]);
                }
            }
        });

    private static DeveloperPage StartsPage(Func<DeveloperObserveSnapshot> readSnapshot) =>
        new("starts", "Starts", page =>
        {
            DeveloperObserveSnapshot snap = readSnapshot();
            WritePlayHelpPanel(page, snap);
            if (!string.IsNullOrEmpty(snap.ActiveDebugRoom))
            {
                page.Panel("Active debug room", snap.ActiveDebugRoom);
                page.Button("Reset room", "craft.debugroom.reset", "Reset edits and respawn room fixtures.");
                page.Button("Return to overworld", "craft.debugroom.leave", "Leave the debug room and return to the overworld.");
            }

            string? currentGroup = null;
            foreach (DebugStartPreset preset in StartupMenu.DefaultPresets)
            {
                if (!string.Equals(preset.Group, currentGroup, StringComparison.Ordinal))
                {
                    currentGroup = preset.Group;
                    page.Under(currentGroup);
                }

                bool activeRoom = preset.DestinationKind == DebugStartDestinationKind.DebugRoom
                    && string.Equals(preset.DestinationTarget, snap.ActiveDebugRoom, StringComparison.OrdinalIgnoreCase);
                page.Row(
                    preset.Label,
                    preset.Description,
                    activeRoom,
                    [("Launch", PageLines.Command("debug.start.launch", preset.Id, "-", "-", "-", "-", "-"))]);
            }
        });

    private static DeveloperPage SavingPage(Func<DeveloperObserveSnapshot> readSnapshot) =>
        new("saving", "Saving", page =>
        {
            DeveloperObserveSnapshot snap = readSnapshot();
            page.Panel("Autosave status", snap.AutosaveSummary.Split('\n'));
            page.Button("Read autosave state", "craft.save.autosave", "Reports RustyWorlds.Saving.Autosave status, bad-moment gate, and reasons.");
            page.Button("Read save manifest", "craft.save.manifest", "Lists all persisted world keys, owners, schemas, and byte sizes.");
        });

    private static DeveloperPage GoodsPage(Func<string> readGoodsSummary) =>
        new("goods", "Goods & Trade", page =>
        {
            page.Panel("Goods & Trade", readGoodsSummary().Split('\n'));
            page.Button("Read purse & shops", "craft.trade.purse", "Reports player coin purse, stolen-item marks, and active shop counters.");
            page.Button("Settle daily restock", "craft.trade.restock", "Settles RustyWorlds.Trading.Flows for open town shop counters to the current clock.");
        });

    private static DeveloperPage NoticingPage(Func<string> readNoticingSummary) =>
        new("noticing", "Noticing", page =>
        {
            page.Panel("Noticing", readNoticingSummary().Split('\n'));
            page.Button("Read noticing status", "craft.noticing.status", "Reports active watchers, suspicion counts, traces, and witness knowledge.");
            page.Button("List active traces", "craft.noticing.traces", "Lists active traces and how much remains after weather wear.");
        });

    private static DeveloperPage DaysPage(Func<string> readDaysSummary) =>
        new("days", "People's Days", page =>
        {
            page.Panel("People's Days", readDaysSummary().Split('\n'));
            page.Button("Read People's Days summary", "craft.people.days", "Reports shared RustyWorlds.Days governing Reasons counts, inn seat occupancy, and active SetOut errands.");
        });

    private static DeveloperPage ViewAndFeelPage(Func<DeveloperViewSnapshot> readView) =>
        new("view", "View & Feel", page =>
        {
            DeveloperViewSnapshot snap = readView();
            if (!snap.WorldBuilt)
            {
                page.Says("No world is active yet.");
                return;
            }

            MotionAmounts a = snap.Amounts;
            page.Says("Tune first-person lenses, stick controls, and independent BodyMotion channels down to 0. Authoritative gaze and contact geometry never change.");
            page.Under("Lenses & stick");
            string currentHandLens = snap.DeveloperHandFovOverride switch
            {
                null => "Default",
                <= 0f => "Follow world (0°)",
                float fixedDeg => string.Create(CultureInfo.InvariantCulture, $"Fixed {fixedDeg:0.#}°"),
            };
            page.Choice("Held-item lens", currentHandLens,
            [
                ("Default", "view.hand-lens default"),
                ("Follow world (0°)", "view.hand-lens 0"),
                ("Fixed 55.1°", "view.hand-lens 55.1"),
            ]);
            page.Switch("Stick aiming help", snap.AssistEnabled, "view.stick-help on", "view.stick-help off",
                "Enables controller stick aiming assistance via StickControl (never alters mouse look).");
            page.Switch("Stick fine aim (45% turn)", snap.FineAimOverride, "view.fine-aim on", "view.fine-aim off",
                "Slows controller right-stick turn speed to 45% without altering mouse pointer deltas.");

            page.Under("Feel presets");
            page.Button("All zero (off)", "view.feel.preset off", "Sets every BodyMotion channel to 0 (bit-exact gaze, zero hand offset, hitstop 1.0x).");
            page.Button("Gentle (default)", "view.feel.preset gentle", "Gentle starting feel with impact hitstop at 0.");
            page.Button("Stronger trial", "view.feel.preset strong", "Higher amplitudes including brief impact catch.");

            page.Under("Gait & landing");
            page.Slider("Eye bob", "view.feel.amount eye {value}", a.EyeBob, 0, 1, 0.05);
            page.Slider("Hand walk sway", "view.feel.amount hand {value}", a.HandSway, 0, 1, 0.05);
            page.Slider("Landing dip", "view.feel.amount land {value}", a.LandingDip, 0, 1, 0.05);
            page.Slider("Idle breath", "view.feel.amount breath {value}", a.IdleBreath, 0, 1, 0.05);

            page.Under("Blows & shots");
            page.Slider("View blow jolt", "view.feel.amount view-blow {value}", a.ViewBlow, 0, 1, 0.05);
            page.Slider("Hand blow jolt", "view.feel.amount hand-blow {value}", a.HandBlow, 0, 1, 0.05);
            page.Slider("Impact hitstop catch", "view.feel.amount hitstop {value}", a.HitstopScale, 0, 1, 0.05);

            page.Under("Live readout");
            page.Says(string.Create(CultureInfo.InvariantCulture,
                $"Lens: world {snap.WorldFovDegrees:0.#}° · hand {(snap.HandFovDegrees > 0d ? $"{snap.HandFovDegrees:0.#}°" : "world")} · aim {snap.AimProgress * 100:0}% · CameraMotion {snap.CameraMotion * 100:0}%"));
            page.Says(string.Create(CultureInfo.InvariantCulture,
                $"Focus: {snap.Focus} · latches: move={snap.MoveStickLatched} look={snap.LookStickLatched}"));
            page.Says(string.Create(CultureInfo.InvariantCulture,
                $"Gait: {snap.GaitDistance:0.00} m · Landings: {snap.LandingCount} · Cues: {snap.CueCount} ({snap.LastOutcome}) · Rate: {snap.HitstopRate:0.00}x"));
            ViewOffset v = snap.ViewOffset;
            HandOffset r = snap.RightHand;
            HandOffset l = snap.LeftHand;
            page.Says(string.Create(CultureInfo.InvariantCulture,
                $"Eye: ({v.LocalPosition.X:+0.000;-0.000;0.000}, {v.LocalPosition.Y:+0.000;-0.000;0.000}) roll {v.RollDegrees:+0.00;-0.00;0.00}° · Right: ({r.Position.X:+0.000;-0.000;0.000}, {r.Position.Y:+0.000;-0.000;0.000}) · Left: ({l.Position.X:+0.000;-0.000;0.000}, {l.Position.Y:+0.000;-0.000;0.000})"));
        });

    private static DeveloperPage MindsPage(Func<string> readMindsSummary) =>
        new("minds", "Minds", page =>
        {
            page.Panel("Creature & Wildlife Minds", readMindsSummary().Split('\n'));
            page.Button("List actors & minds", "people.list", "Lists awake actors via RustyWorlds Inspector (people.list).");
            page.Button("Explain nearest creature", "craft.creature.explain nearest", "Explains the nearest awake creature's current ChoosingMind decision and reasons.");
        });

    private static string SpeedLabel(double scale) =>
        scale <= 0d ? "Pause" : string.Create(CultureInfo.InvariantCulture, $"{scale:0.##}×");

    private static string WeatherLabel(string token) => token switch
    {
        "auto" => "Auto",
        "clear" => "Clear",
        "light-rain" => "Light rain",
        "heavy-rain" => "Heavy rain",
        "storm" => "Storm",
        "cold" => "Cold",
        _ => token,
    };
}
