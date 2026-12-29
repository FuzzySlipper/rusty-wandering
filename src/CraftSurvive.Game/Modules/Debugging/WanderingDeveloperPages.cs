using System.Globalization;
using System.Text;
using System.Text.Json;
using CraftSurvive.Game.Modules.World;
using RustyWorlds.Actors;
using RustyWorlds.Developing;

namespace CraftSurvive.Game.Modules.Debugging;

/// <summary>Snapshot of live resident info shown on the Observe developer page.</summary>
internal readonly record struct DeveloperResidentRow(string ShortHex, string Label, bool Followed);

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
    IReadOnlyList<DeveloperResidentRow> Residents);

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
        Func<string>? readDaysSummary = null)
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
        if (readStrikeLog is not null)
            pages.Add(EveryGamesPages.Blows(readStrikeLog));
        if (readGoodsSummary is not null)
            pages.Add(GoodsPage(readGoodsSummary));
        if (readNoticingSummary is not null)
            pages.Add(NoticingPage(readNoticingSummary));
        if (readDaysSummary is not null)
            pages.Add(DaysPage(readDaysSummary));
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

    private static DeveloperPage ObservePage(Func<DeveloperObserveSnapshot> readSnapshot) =>
        new("observe", "Observe", page =>
        {
            DeveloperObserveSnapshot snap = readSnapshot();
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

            page.Under("Active Town & Status");
            page.Says($"{snap.ClockSummary}\n{snap.ObserverSummary}\n{snap.ActiveTownSummary}");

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
            if (!string.IsNullOrEmpty(snap.ActiveDebugRoom))
            {
                page.Says($"Active debug room: {snap.ActiveDebugRoom}");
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
            page.Says(snap.AutosaveSummary);
            page.Button("Read autosave state", "craft.save.autosave", "Reports RustyWorlds.Saving.Autosave status, bad-moment gate, and reasons.");
            page.Button("Read save manifest", "craft.save.manifest", "Lists all persisted world keys, owners, schemas, and byte sizes.");
        });

    private static DeveloperPage GoodsPage(Func<string> readGoodsSummary) =>
        new("goods", "Goods & Trade", page =>
        {
            page.Says(readGoodsSummary());
            page.Button("Read purse & shops", "craft.trade.purse", "Reports player coin purse, stolen-item marks, and active shop counters.");
            page.Button("Settle daily restock", "craft.trade.restock", "Settles RustyWorlds.Trading.Flows for open town shop counters to the current clock.");
        });

    private static DeveloperPage NoticingPage(Func<string> readNoticingSummary) =>
        new("noticing", "Noticing", page =>
        {
            page.Says(readNoticingSummary());
            page.Button("Read noticing status", "craft.noticing.status", "Reports active watchers, suspicion counts, traces, and witness knowledge.");
            page.Button("List active traces", "craft.noticing.traces", "Lists active traces and how much remains after weather wear.");
        });

    private static DeveloperPage DaysPage(Func<string> readDaysSummary) =>
        new("days", "People's Days", page =>
        {
            page.Says(readDaysSummary());
            page.Button("Read People's Days summary", "craft.people.days", "Reports shared RustyWorlds.Days governing Reasons counts, inn seat occupancy, and active SetOut errands.");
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
