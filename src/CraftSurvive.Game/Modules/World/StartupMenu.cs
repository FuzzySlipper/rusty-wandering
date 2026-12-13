using System.Globalization;
using System.Text;
using System.Text.Json;
using CraftSurvive.Game.Modules.Debugging;

namespace CraftSurvive.Game.Modules.World;

/// <summary>Top-level startup phase owned by the product (#11669): landing Title screen vs active Playing session.</summary>
internal enum StartupPhase
{
    Title,
    Playing,
}

/// <summary>Kind of world destination targeted by a <see cref="DebugStartPreset"/> (#11669).</summary>
internal enum DebugStartDestinationKind
{
    Town,
    LandscapeStudy,
}

/// <summary>Initial camera posture applied when launching a <see cref="DebugStartPreset"/> (#11669).</summary>
internal enum DebugStartCameraKind
{
    FirstPerson,
    OverheadTown,
}

/// <summary>
/// Declarative C#-owned Debug Start preset published to the Title Screen and <c>debug.start.list</c> (#11669).
/// TypeScript renders whatever catalog C# publishes with zero hardcoded preset IDs.
/// </summary>
internal sealed record DebugStartPreset(
    string Id,
    string Label,
    string Group,
    string Description,
    DebugStartDestinationKind DestinationKind,
    string DestinationTarget,
    DebugStartCameraKind Camera,
    IReadOnlyList<string> DefaultOverlays,
    double DefaultTimeScale = SimulationTimeControl.DefaultScale,
    double? DefaultHour = null,
    string DefaultWeather = "auto",
    bool DefaultSchematic = false);

/// <summary>Optional pre-launch debug overrides supplied from the Title Screen or <c>debug.start.launch</c> (#11669).</summary>
internal sealed record DebugStartLaunchOptions(
    double? StartHour = null,
    string? WeatherPreset = null,
    double? TimeScale = null,
    bool? Schematic = null,
    IReadOnlyList<string>? Overlays = null);

/// <summary>Resolved, validated launch plan produced by <see cref="StartupMenu.ResolveLaunch"/> (#11669).</summary>
internal sealed record DebugStartPlan(
    DebugStartPreset Preset,
    double? StartHour,
    string WeatherPreset,
    double TimeScale,
    bool Schematic,
    IReadOnlyList<string> Overlays);

/// <summary>
/// Product-owned startup phase (<see cref="StartupPhase.Title"/> vs <see cref="StartupPhase.Playing"/>) and
/// declarative <see cref="DebugStartPreset"/> catalog (#11669). Keeps zero UI-owned gameplay state: the DOM
/// companion only renders what <see cref="StartupMenu"/> publishes and claims <c>menu-play</c>, <c>menu-title</c>,
/// <c>create</c>, or <c>debug-start</c> intents.
/// </summary>
internal sealed class StartupMenu
{
    internal const string PortLeeObserverId = "port-lee-observer";
    internal const string PortLeeWalkId = "port-lee-walk";
    internal const string AlderReachId = "alder-reach";
    internal const string CedarRunId = "cedar-run";
    internal const string StudyCanyonId = "study-canyon";
    internal const string StudyUplandsId = "study-uplands";
    internal const string StudyTundraId = "study-tundra";

    internal static readonly IReadOnlyList<DebugStartPreset> DefaultPresets =
    [
        new(
            Id: PortLeeObserverId,
            Label: "Port Lee — Overhead People Observer",
            Group: "Towns",
            Description: "Overhead camera above Port Lee at dawn with people beacons, town anchors, and 15x fast-forward ready to watch daily routines unfold.",
            DestinationKind: DebugStartDestinationKind.Town,
            DestinationTarget: "Port Lee",
            Camera: DebugStartCameraKind.OverheadTown,
            DefaultOverlays: ["people.actors", "people.anchors"],
            DefaultTimeScale: 15d,
            DefaultHour: 6.0,
            DefaultWeather: "auto",
            DefaultSchematic: false),
        new(
            Id: PortLeeWalkId,
            Label: "Port Lee — Street Walk",
            Group: "Towns",
            Description: "First-person arrival at Port Lee harbour & market square at mid-morning.",
            DestinationKind: DebugStartDestinationKind.Town,
            DestinationTarget: "Port Lee",
            Camera: DebugStartCameraKind.FirstPerson,
            DefaultOverlays: [],
            DefaultTimeScale: 1d,
            DefaultHour: 10.0,
            DefaultWeather: "auto",
            DefaultSchematic: false),
        new(
            Id: AlderReachId,
            Label: "Alder Reach — River Town",
            Group: "Towns",
            Description: "First-person arrival at Alder Reach river town (mill and townsfolk routines).",
            DestinationKind: DebugStartDestinationKind.Town,
            DestinationTarget: "Alder Reach",
            Camera: DebugStartCameraKind.FirstPerson,
            DefaultOverlays: [],
            DefaultTimeScale: 1d,
            DefaultHour: 10.0,
            DefaultWeather: "auto",
            DefaultSchematic: false),
        new(
            Id: CedarRunId,
            Label: "Cedar Run — Village",
            Group: "Towns",
            Description: "First-person arrival at Cedar Run village (crofters, market, and lane routines).",
            DestinationKind: DebugStartDestinationKind.Town,
            DestinationTarget: "Cedar Run",
            Camera: DebugStartCameraKind.FirstPerson,
            DefaultOverlays: [],
            DefaultTimeScale: 1d,
            DefaultHour: 10.0,
            DefaultWeather: "auto",
            DefaultSchematic: false),
        new(
            Id: StudyCanyonId,
            Label: "Ochre Canyon — Landscape Study",
            Group: "Landscape Studies",
            Description: "Authored ochre canyon terrain and material study space.",
            DestinationKind: DebugStartDestinationKind.LandscapeStudy,
            DestinationTarget: "canyon",
            Camera: DebugStartCameraKind.FirstPerson,
            DefaultOverlays: [],
            DefaultTimeScale: 1d,
            DefaultHour: null,
            DefaultWeather: "auto",
            DefaultSchematic: false),
        new(
            Id: StudyUplandsId,
            Label: "Sage Uplands — Landscape Study",
            Group: "Landscape Studies",
            Description: "Authored sage uplands terrain and flora study space.",
            DestinationKind: DebugStartDestinationKind.LandscapeStudy,
            DestinationTarget: "uplands",
            Camera: DebugStartCameraKind.FirstPerson,
            DefaultOverlays: [],
            DefaultTimeScale: 1d,
            DefaultHour: null,
            DefaultWeather: "auto",
            DefaultSchematic: false),
        new(
            Id: StudyTundraId,
            Label: "Frost Ridge — Landscape Study",
            Group: "Landscape Studies",
            Description: "Authored frost ridge snow and cold-exposure study space.",
            DestinationKind: DebugStartDestinationKind.LandscapeStudy,
            DestinationTarget: "tundra",
            Camera: DebugStartCameraKind.FirstPerson,
            DefaultOverlays: [],
            DefaultTimeScale: 1d,
            DefaultHour: null,
            DefaultWeather: "auto",
            DefaultSchematic: false),
    ];

    private readonly IReadOnlyList<DebugStartPreset> presets;
    private readonly string presetsJson;

    internal StartupMenu(IReadOnlyList<DebugStartPreset>? presets = null)
    {
        this.presets = presets ?? DefaultPresets;
        if (this.presets.Count == 0)
            throw new ArgumentException("StartupMenu requires at least one DebugStartPreset.", nameof(presets));

        HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);
        foreach (DebugStartPreset preset in this.presets)
        {
            if (string.IsNullOrWhiteSpace(preset.Id))
                throw new ArgumentException("DebugStartPreset Id must be non-empty.", nameof(presets));
            if (!seen.Add(preset.Id))
                throw new ArgumentException($"Duplicate DebugStartPreset Id '{preset.Id}'.", nameof(presets));
            if (!SimulationTimeControl.TryParseWeatherPreset(preset.DefaultWeather, out _, out _))
                throw new ArgumentException($"DebugStartPreset '{preset.Id}' names invalid DefaultWeather '{preset.DefaultWeather}'.", nameof(presets));
            if (!double.IsFinite(preset.DefaultTimeScale) || preset.DefaultTimeScale < SimulationTimeControl.MinScale || preset.DefaultTimeScale > SimulationTimeControl.MaxScale)
                throw new ArgumentException($"DebugStartPreset '{preset.Id}' has out-of-range DefaultTimeScale {preset.DefaultTimeScale}.", nameof(presets));
            if (preset.DefaultHour is double h && (!double.IsFinite(h) || h < 0d || h >= 24d))
                throw new ArgumentException($"DebugStartPreset '{preset.Id}' has out-of-range DefaultHour {h}.", nameof(presets));
        }

        presetsJson = SerializePresetsJson(this.presets);
    }

    internal StartupPhase Phase { get; private set; } = StartupPhase.Title;
    internal bool OnTitle => Phase == StartupPhase.Title;
    internal IReadOnlyList<DebugStartPreset> Presets => presets;
    internal string LastLaunchSummary { get; private set; } = "none";

    internal bool EnterPlay()
    {
        if (Phase == StartupPhase.Playing) return false;
        Phase = StartupPhase.Playing;
        return true;
    }

    internal bool ReturnToTitle()
    {
        if (Phase == StartupPhase.Title) return false;
        Phase = StartupPhase.Title;
        return true;
    }

    internal DebugStartPreset? FindPreset(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        string needle = id.Trim();
        for (int i = 0; i < presets.Count; i++)
        {
            if (string.Equals(presets[i].Id, needle, StringComparison.OrdinalIgnoreCase))
                return presets[i];
        }

        return null;
    }

    /// <summary>
    /// Resolves and validates a <see cref="DebugStartPlan"/> merging optional pre-launch overrides onto the preset's
    /// declared defaults. Throws <see cref="FormatException"/> on unknown preset or invalid option values.
    /// </summary>
    internal DebugStartPlan ResolveLaunch(string presetId, DebugStartLaunchOptions? overrides = null)
    {
        DebugStartPreset preset = FindPreset(presetId)
            ?? throw new FormatException($"Unknown debug start preset '{presetId}'.");

        double? hour = overrides?.StartHour ?? preset.DefaultHour;
        if (hour is double h && (!double.IsFinite(h) || h < 0d || h >= 24d))
            throw new FormatException(string.Create(CultureInfo.InvariantCulture, $"Start hour must be in [0, 24), not {h}."));

        string weatherToken = string.IsNullOrWhiteSpace(overrides?.WeatherPreset)
            ? preset.DefaultWeather
            : overrides!.WeatherPreset!.Trim().ToLowerInvariant();
        if (!SimulationTimeControl.TryParseWeatherPreset(weatherToken, out WeatherOverridePreset parsedWeather, out _))
            throw new FormatException($"Unknown weather override '{weatherToken}' (expected auto, clear, light-rain, heavy-rain, storm, or cold).");
        weatherToken = SimulationTimeControl.PresetToken(parsedWeather);

        double timeScale = overrides?.TimeScale ?? preset.DefaultTimeScale;
        if (!double.IsFinite(timeScale) || timeScale < SimulationTimeControl.MinScale || timeScale > SimulationTimeControl.MaxScale)
        {
            throw new FormatException(string.Create(CultureInfo.InvariantCulture,
                $"Time scale must be in [{SimulationTimeControl.MinScale:F0}, {SimulationTimeControl.MaxScale:F0}], not {timeScale}."));
        }

        bool schematic = overrides?.Schematic ?? preset.DefaultSchematic;

        IReadOnlyList<string> rawOverlays = overrides?.Overlays ?? preset.DefaultOverlays;
        List<string> cleanOverlays = [];
        HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);
        foreach (string entry in rawOverlays)
        {
            string trimmed = (entry ?? "").Trim();
            if (trimmed.Length > 0 && seen.Add(trimmed))
                cleanOverlays.Add(trimmed);
        }

        return new DebugStartPlan(preset, hour, weatherToken, timeScale, schematic, cleanOverlays);
    }

    internal void NoteLaunched(DebugStartPlan plan, string destinationSummary)
    {
        ArgumentNullException.ThrowIfNull(plan);
        string hourPart = plan.StartHour is double h ? string.Create(CultureInfo.InvariantCulture, $" hour={h:F1}") : "";
        string overlaysPart = plan.Overlays.Count > 0 ? $" overlays=[{string.Join(',', plan.Overlays)}]" : "";
        LastLaunchSummary = string.Create(CultureInfo.InvariantCulture,
            $"preset={plan.Preset.Id} dest={destinationSummary} camera={plan.Preset.Camera} scale={plan.TimeScale:F1}x weather={plan.WeatherPreset} schematic={(plan.Schematic ? "on" : "off")}{hourPart}{overlaysPart}");
    }

    /// <summary>Returns the pre-serialized JSON catalog of product-declared Debug Start presets.</summary>
    internal string DescribePresetsJson() => presetsJson;

    internal string Readout() => $"phase={Phase} presets={presets.Count} last=({LastLaunchSummary})";

    private static string SerializePresetsJson(IReadOnlyList<DebugStartPreset> items)
    {
        using MemoryStream stream = new();
        using (Utf8JsonWriter writer = new(stream))
        {
            writer.WriteStartObject();
            writer.WritePropertyName("presets");
            writer.WriteStartArray();
            foreach (DebugStartPreset preset in items)
            {
                writer.WriteStartObject();
                writer.WriteString("id", preset.Id);
                writer.WriteString("label", preset.Label);
                writer.WriteString("group", preset.Group);
                writer.WriteString("description", preset.Description);
                writer.WriteString("camera", preset.Camera == DebugStartCameraKind.OverheadTown ? "overhead" : "first-person");
                writer.WritePropertyName("defaultOverlays");
                writer.WriteStartArray();
                foreach (string overlay in preset.DefaultOverlays)
                    writer.WriteStringValue(overlay);
                writer.WriteEndArray();
                writer.WriteNumber("defaultTimeScale", preset.DefaultTimeScale);
                if (preset.DefaultHour is double h) writer.WriteNumber("defaultHour", h);
                else writer.WriteNull("defaultHour");
                writer.WriteString("defaultWeather", preset.DefaultWeather);
                writer.WriteBoolean("defaultSchematic", preset.DefaultSchematic);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }
}
