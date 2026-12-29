using System.Globalization;
using CraftSurvive.Game.Modules.Player;
using Rusty.Engine;
using Rusty.Engine.Options;

namespace CraftSurvive.Game.Modules.Options;

/// <summary>How pressing hotbar keys <c>1–9</c> acts on what sits in that slot (#12729).</summary>
internal enum HotbarUseMode : byte
{
    /// <summary>Acts at once for consumables and actions, and puts held gear (weapons/tools) into your hand (Patch's default).</summary>
    ByKind,
    /// <summary>Always uses or equips immediately on key press.</summary>
    ActAtOnce,
    /// <summary>Selects the slot first; pressing Use slot (<c>R</c> / D-pad Up) uses or equips it.</summary>
    ChooseFirst,
}

/// <summary>
/// Wandering's options declared on the Engine's <see cref="PlayerOptions"/> (#12646):
/// View distance, Ground cover, and Weather effects beside the Engine's built-in Field of view,
/// Camera motion, Interface size, Mouse/Stick look, Sound buses, and Video/Lighting renderer settings.
/// The Engine owns persistence (<c>engine-player-options.json</c>) and the standard options menu;
/// Wandering reads live values here and applies them whenever <see cref="Revision"/> advances.
/// </summary>
internal sealed class WanderingOptions : IDisposable
{
    /// <summary>Default field of view in degrees when the player has not chosen another.</summary>
    internal const double DefaultFieldOfViewDegrees = PlayerConstants.CameraFieldOfViewDegrees;

    /// <summary>Default controller stick deadzone share when the player has not chosen another.</summary>
    internal const double DefaultStickDeadZone = PlayerConstants.ControllerStickDeadzone;

    /// <summary>The far field's reach in chunk columns (128 m each): twelve is the game's default.</summary>
    internal static readonly RangeOption ViewDistance = new(
        "viewDistance",
        "View distance",
        minimum: 6f,
        maximum: 16f,
        step: 1f,
        start: 12f)
    {
        Unit = "× 128 m",
        Tab = "video",
        Group = "World",
        Description = "How far the land is drawn beyond the near ground, in 128 m steps. The haze closes in to match a shorter reach.",
    };

    /// <summary>How far ground cover grows (#10016): thins with distance, each kept plant grown to keep cover.</summary>
    internal static readonly RangeOption GroundCover = new(
        "groundCover",
        "Ground cover",
        minimum: 128f,
        maximum: 384f,
        step: 32f,
        start: 256f)
    {
        Unit = "m",
        Tab = "video",
        Group = "World",
        Description = "How far grass, flowers and stones grow, thinning with distance. Farther costs more on the graphics card.",
    };

    /// <summary>Intensity of rain, snow, dust, and glass storm screen effects (weather still acts on gameplay).</summary>
    internal static readonly RangeOption WeatherEffects = new(
        "weatherEffects",
        "Weather effects",
        minimum: 0f,
        maximum: 100f,
        step: 5f,
        start: 100f)
    {
        Unit = "%",
        Tab = PlayerOption.GameTab,
        Group = "World",
        Description = "How much rain, snow, dust and glass falls on screen, and how strongly the glass storm ripples the view. Weather still acts on the game.",
    };

    /// <summary>Strength of visual dawn fog in valleys after clear, still nights (0% = off, zero gameplay penalties, #12358).</summary>
    internal static readonly RangeOption ValleyFog = new(
        "valleyFog",
        "Dawn valley fog",
        minimum: 0f,
        maximum: 100f,
        step: 5f,
        start: 100f)
    {
        Unit = "%",
        Tab = PlayerOption.GameTab,
        Group = "World",
        Description = "How thick dawn fog grows in valleys after clear, still nights. Visual only, with no effect on travel or events. Set to 0% to turn it off.",
    };

    /// <summary>Controller aim help strength for foes and world targets (0% = off, #12728).</summary>
    internal static readonly RangeOption AimHelp = new(
        "aimHelp",
        "Aim help",
        minimum: 0f,
        maximum: 100f,
        step: 5f,
        start: PlayerConstants.AimHelpDefaultPercent)
    {
        Unit = "%",
        Tab = "controls",
        Group = "Controller",
        Description = "How strongly the controller slows and steadies your aim near foes and things you can use. Set to 0% to turn it off completely.",
    };

    /// <summary>Hotbar key activation behavior: By kind (default), Act at once, or Choose first (#12729).</summary>
    internal static readonly ChoiceOption<HotbarUseMode> HotbarMode = new(
        "hotbarMode",
        "Hotbar keys",
        HotbarUseMode.ByKind,
        (HotbarUseMode.ByKind, "By kind"),
        (HotbarUseMode.ActAtOnce, "Act at once"),
        (HotbarUseMode.ChooseFirst, "Choose first"))
    {
        Tab = PlayerOption.GameTab,
        Group = "Hotbar",
        Description = "By kind acts at once for consumables and actions and readies held weapons or tools; Act at once always uses or equips; Choose first only selects until you press Use slot.",
    };

    /// <summary>Whether the open sea uses the Engine's waves and shore breaking (<c>engine.Ocean</c>, #12715); off draws calm water.</summary>
    internal static readonly ToggleOption SeaWaves = new(
        "seaWaves",
        "Waves on the sea",
        start: true)
    {
        Tab = "video",
        Group = "World",
        Description = "The sea moves with wind and swell and breaks on the shore. Without waves it lies still and costs less on the graphics card.",
    };

    /// <summary>All product-owned options declared on <see cref="PlayerOptions"/>.</summary>
    internal static readonly PlayerOption[] ProductOptions = [ViewDistance, GroundCover, SeaWaves, WeatherEffects, ValleyFog, AimHelp, HotbarMode];

    private static readonly Dictionary<string, string> OptionAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["viewdistance"] = "viewDistance",
        ["groundcover"] = "groundCover",
        ["seawaves"] = "seaWaves",
        ["weathereffects"] = "weatherEffects",
        ["valleyfog"] = "valleyFog",
        ["dawnvalleyfog"] = "valleyFog",
        ["aimhelp"] = "aimHelp",
        ["hotbarmode"] = "hotbarMode",
        ["fieldofview"] = "fieldOfView",
        ["fov"] = "fieldOfView",
        ["uiscale"] = "interfaceSize",
        ["interfacesize"] = "interfaceSize",
        ["cameramotion"] = "cameraMotion",
    };

    private readonly PlayerOptions options;

    internal WanderingOptions(IEngineContext engine)
    {
        ArgumentNullException.ThrowIfNull(engine);
        options = new PlayerOptions(engine, ProductOptions);
        options.Use(PlayerOptionPart.FieldOfView, DefaultFieldOfViewDegrees);
        options.Use(PlayerOptionPart.CameraMotion);
        options.Use(PlayerOptionPart.InterfaceSize);
        options.Use(PlayerOptionPart.MouseLook);
        options.Use(PlayerOptionPart.StickLook);
        options.Use(PlayerOptionPart.StickDeadZone, Math.Round(DefaultStickDeadZone * 100d));
        options.Use(PlayerOptionPart.Music);
        options.Use(PlayerOptionPart.Effects);
        options.Use(PlayerOptionPart.Ambience);
        options.Use(PlayerOptionPart.InterfaceSounds);
    }

    /// <summary>Underlying Engine <see cref="PlayerOptions"/> holding all product and Engine choices.</summary>
    internal PlayerOptions EngineOptions => options;

    /// <summary>Monotonic revision incremented on every product or Engine option change.</summary>
    internal ulong Revision => options.Revision;

    /// <summary>Current Engine look, FOV, deadzone, and camera motion choices.</summary>
    internal PlayerLookReadout Look => options.Look;

    internal int ViewDistanceChunks => (int)MathF.Round(options.Get(ViewDistance));

    internal int GroundCoverMetres => (int)MathF.Round(options.Get(GroundCover));

    internal bool SeaWavesEnabled => options.Get(SeaWaves);

    internal int WeatherEffectsPercent => (int)MathF.Round(options.Get(WeatherEffects));

    internal int ValleyFogPercent => (int)MathF.Round(options.Get(ValleyFog));

    internal float ValleyFogStrength => Math.Clamp(options.Get(ValleyFog) / 100f, 0f, 1f);

    internal int AimHelpPercent => (int)MathF.Round(options.Get(AimHelp));

    internal float AimHelpStrength => Math.Clamp(options.Get(AimHelp) / 100f, 0f, 1f);

    internal HotbarUseMode HotbarUse => options.Get(HotbarMode);

    internal double FieldOfViewDegrees =>
        options.Look.FieldOfViewDegrees > 0f ? options.Look.FieldOfViewDegrees : DefaultFieldOfViewDegrees;

    internal float CameraMotion => Math.Clamp(options.Look.CameraMotion, 0f, 1f);

    /// <summary>
    /// Changes any product or Engine option by name (accepting both Engine canonical ids and legacy
    /// lowercase command ids like <c>viewdistance</c> / <c>fieldofview</c>).
    /// </summary>
    internal bool TryChange(string name, string value, out string refusal)
    {
        string resolved = OptionAliases.TryGetValue(name, out string? mapped) ? mapped : name;
        return options.TryChange(resolved, value, out refusal);
    }

    /// <summary>Changes a numeric option by name, throwing <see cref="FormatException"/> on refusal.</summary>
    internal string Change(string name, int value)
    {
        string textValue = value.ToString(CultureInfo.InvariantCulture);
        if (!TryChange(name, textValue, out string refusal))
            throw new FormatException(refusal);
        return $"{name} {textValue}";
    }

    public void Dispose() => options.Dispose();
}
