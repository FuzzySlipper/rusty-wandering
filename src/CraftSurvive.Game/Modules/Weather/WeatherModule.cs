using System.Globalization;
using System.Numerics;
using CraftSurvive.Game.Modules.Sky;
using CraftSurvive.Game.Modules.Survival;
using CraftSurvive.Game.Modules.Water;
using CraftSurvive.Game.Modules.World;
using CraftSurvive.Game.Modules.WorldGen;
using Rusty.Engine;

namespace CraftSurvive.Game.Modules.Weather;

/// <summary>
/// The owner of the world's weather (#9738, #12358, Den <c>design/weather-and-environment</c>): the pure
/// deterministic <see cref="WeatherField"/> for this world, paired with <see cref="WeatherMapBridge"/>
/// handing front tracks (including the last 16 game hours) and coarse land heights to the Engine's weather map.
/// Map travel, forecasts, arrivals, lake wind, river stage, and glass-storm harm stay on <see cref="Field"/>;
/// local wetting, slippery ground, rain on fires, townspeople indoors, and visual sky/rain/fog/wet ground
/// follow <c>engine.Weather</c> at the local spot.
/// </summary>
internal sealed class WeatherModule : IProductModule
{
    private const double HoursPerDay = 24;
    /// <summary>How far around the player fronts are listed, and how far ahead the forecast looks, by default.</summary>
    internal const double DefaultListKilometres = 120, DefaultForecastHours = 48;
    private const double ForecastStepHours = 3;
    private const double MetresPerKilometre = 1000;
    private static readonly string[] Compass = ["N", "NE", "E", "SE", "S", "SW", "W", "NW"];

    /// <summary>The look eases toward the weather's with this time constant, in game hours: conditions blend in over game minutes.</summary>
    private const double LookEaseHours = 0.25;
    /// <summary>Puddles gather once diagnostic fallback wetness passes this threshold.</summary>
    private const float PuddlesAbove = 0.5f;
    /// <summary>
    /// Frozen ground (#10068): the wet stands still and puddles stand as ice; diagnostic fallback ground darkening is this share.
    /// </summary>
    private const float FrozenWetShare = 0.35f;
    /// <summary>
    /// Puddles freeze over this many game hours in freezing air, the ice growing in from their edges, and thaw over this
    /// many once it is above freezing (rusty-engine #10076 draws the ice).
    /// </summary>
    private const double FreezeHours = 2, ThawHours = 1;
    private bool frozen;
    /// <summary>How much of the puddles is ice, 0 to 1.</summary>
    private float ice;

    /// <summary>How wet the outdoor ground currently is at the player's spot (0 dry to 1 soaked), read from the Engine's weather map (#12358).</summary>
    internal float GroundWetness => diagnosticOverride is EnvironmentChannels ov
        ? Math.Clamp((float)ov.Precipitation, 0f, 1f)
        : Math.Clamp(Bridge.CurrentAir.Wet, 0f, 1f);

    /// <summary>How much of the outdoor ground's puddles stand frozen (0..1), for footing (#11275).</summary>
    internal float FrozenPuddleShare => ice;

    /// <summary>Whether the air at the player's current spot and clock hour is freezing (evaluated directly from <see cref="SnowCover.AirAt"/> so jumps snap immediately, #12358 R12358-3).</summary>
    internal bool IsFreezing => frozen;

    private readonly Func<WorldTime> clock;
    private readonly Func<double> clockHoursPerSecond;
    private readonly Func<Vector3> playerWorld;
    private readonly Func<bool> inTheOpen;
    private readonly Func<bool> covered;
    private readonly DayNightSky sky;
    private readonly WeatherHere here;
    /// <summary>A move farther than this between updates is a teleport or travel arrival: snap sky look and rebuild the near map immediately.</summary>
    private const float TeleportSnapMetres = 200f;
    private EnvironmentChannels? diagnosticOverride;
    private double lookedHours = double.NaN;
    private Vector2 presentedAt = new(float.NaN, float.NaN);

    /// <param name="inTheOpen">Whether the player is under the open sky: not in a dungeon, not under water.</param>
    /// <param name="covered">Whether something solid stands over the player's head: a roof, an overhang.</param>
    /// <param name="clockHoursPerSecond">Live game hours per presentation second (0 while paused/on map/in dialogue).</param>
    internal WeatherModule(IEngineContext engine, WorldMap map, DayNightSky sky, Func<WorldTime> clock, Func<double> clockHoursPerSecond,
        Func<Vector3> playerWorld, Func<bool> inTheOpen, Func<bool> covered, Func<SpatialSession?> walkingSession)
    {
        ArgumentNullException.ThrowIfNull(engine);
        this.covered = covered ?? throw new ArgumentNullException(nameof(covered));
        Field = WeatherField.For(map ?? throw new ArgumentNullException(nameof(map)));
        Bridge = new WeatherMapBridge(engine.Weather, Field, map, walkingSession ?? throw new ArgumentNullException(nameof(walkingSession)));
        this.sky = sky ?? throw new ArgumentNullException(nameof(sky));
        this.clock = clock ?? throw new ArgumentNullException(nameof(clock));
        this.clockHoursPerSecond = clockHoursPerSecond ?? throw new ArgumentNullException(nameof(clockHoursPerSecond));
        this.playerWorld = playerWorld ?? throw new ArgumentNullException(nameof(playerWorld));
        this.inTheOpen = inTheOpen ?? throw new ArgumentNullException(nameof(inTheOpen));
        here = new WeatherHere(Field, () => Hours, () =>
        {
            Vector3 at = playerWorld();
            return new Vector2(at.X, at.Z);
        });
    }

    internal WeatherField Field { get; }

    internal WeatherMapBridge Bridge { get; }

    /// <summary>The weather front sample over the player now: diagnostic channel override if active (#11666), else sampled from the pure field.</summary>
    internal EnvironmentSample Here => diagnosticOverride is EnvironmentChannels ov
        ? new EnvironmentSample(ov, EnvironmentEffects.Neutral, [])
        : here.Current;

    /// <summary>Hill-modulated precipitation share at the player's current spot from <c>engine.Weather</c> (1.0 under diagnostic override).</summary>
    internal double LocalRainShare => diagnosticOverride is not null
        ? 1d
        : double.IsFinite(Bridge.CurrentAir.RainShare)
            ? Math.Clamp(Bridge.CurrentAir.RainShare, WeatherMapBridge.MinimumRainShare, WeatherMapBridge.MaximumRainShare)
            : 1d;

    /// <summary>
    /// Channels at the player's spot with rain/snow precipitation modulated by the Engine's weather map (#12358).
    /// Used by local gameplay rules that feel hills (rain on fires, townspeople indoors, falling precipitation).
    /// </summary>
    internal EnvironmentChannels LocalChannels => diagnosticOverride is EnvironmentChannels ov
        ? ov
        : WeatherMapBridge.ApplyHills(Here, LocalRainShare);

    /// <summary>Hill-modulated channels at a specific world spot (e.g. an active town's centre for indoor sheltering, #12358).</summary>
    internal EnvironmentChannels LocalChannelsAt(double x, double z) => diagnosticOverride is EnvironmentChannels ov
        ? ov
        : WeatherMapBridge.ApplyHills(Field.Sample(x, z, Hours), Bridge.RainShareAt(x, z, Hours));

    /// <summary>
    /// Local air temperature at (<paramref name="x"/>, <paramref name="z"/>) in product units (freezing at <see cref="Seasons.Freezing"/>),
    /// or <see langword="null"/> while a diagnostic continuous-channel override is active so diagnostic weather presets stay exact.
    /// </summary>
    internal double? AirAt(double x, double z) => diagnosticOverride is not null
        ? null
        : SnowCover.AirAt(Field, x, z, Hours, Field.Sample(x, z, Hours));

    /// <summary>Hill-modulated precipitation share for <see cref="SnowCover"/> cells on the near weather map (falling back to 1.0 beyond it, #12358).</summary>
    internal double SnowRainShareAt(double x, double z, double hours) => diagnosticOverride is not null
        ? 1d
        : Bridge.RainShareAt(x, z, hours);

    internal EnvironmentChannels? DiagnosticOverride => diagnosticOverride;

    /// <summary>Applies or clears a live diagnostic continuous weather override without mutating world saves (#11666).</summary>
    internal void SetDiagnosticOverride(EnvironmentChannels? channels)
    {
        diagnosticOverride = channels;
        lookedHours = double.NaN;
        Present();
    }

    /// <summary>Updates the visual dawn valley fog strength (0 off .. 1 full, zero gameplay penalties, #12358).</summary>
    internal void SetValleyFog(float strength)
    {
        Vector3 at = playerWorld();
        Bridge.SetValleyFog(strength, at.X, at.Z, Hours, clockHoursPerSecond());
    }

    /// <summary>Re-evaluates sky and weather map after a fast-forward sub-step advances <see cref="WorldClock"/> (#11666).</summary>
    internal void RefreshForClock() => Present();

    /// <summary>
    /// Rebuilds the Engine's near weather map immediately after a clock jump (resting, map travel, waiting out a storm,
    /// loading a save, or setting the hour) before the view opens again (#12358).
    /// </summary>
    internal void PrepareForJump()
    {
        double hours = Hours;
        Vector3 at = playerWorld();
        bool show = inTheOpen() && !sky.IsUnderground && !sky.IsOnMap && diagnosticOverride is null;
        Bridge.PrepareAfterJump(at.X, at.Z, hours, clockHoursPerSecond(), show, sky.OpenFogColor);
        lookedHours = double.NaN;
        here.Fresh();
        Present();
    }

    /// <summary>
    /// What the weather over the player does to them (#9741, #12358): hill-modulated rain/snow wetting,
    /// front-driven chill and glass-storm harm, and whether they are sheltered.
    /// </summary>
    internal WeatherExposure Exposure { get; private set; } = WeatherExposure.None;

    /// <summary>The clock as absolute game hours, the weather's time.</summary>
    internal double Hours => Of(clock());

    internal static double Of(WorldTime time) => (time.Day * HoursPerDay) + (time.DayFraction * HoursPerDay);

    public void Start()
    {
        double hours = Hours;
        Vector3 at = playerWorld();
        bool show = inTheOpen() && !sky.IsUnderground && !sky.IsOnMap && diagnosticOverride is null;
        Bridge.Start(at.X, at.Z, hours, clockHoursPerSecond(), show, sky.OpenFogColor);
        lookedHours = double.NaN;
        here.Fresh();
        Present();
    }

    public void Update(ProductStep step)
    {
        Present();
    }

    public void Restart()
    {
        PrepareForJump();
    }

    public void Dispose()
    {
        sky.SetWeatherMapActive(false);
        Bridge.Dispose();
    }

    /// <summary>
    /// Synchronizes the Engine's terrain-shaped weather map and eases local sky/lighting/precipitation cues
    /// toward the weather over the player (#9740, #12358).
    /// </summary>
    private void Present()
    {
        bool open = inTheOpen();
        double hours = Hours;
        Vector3 at = playerWorld();
        Vector2 hereAt = new(at.X, at.Z);
        bool showMap = open && !sky.IsUnderground && !sky.IsOnMap && diagnosticOverride is null;
        bool teleported = !float.IsNaN(presentedAt.X) && Vector2.Distance(hereAt, presentedAt) >= TeleportSnapMetres;
        if (teleported)
        {
            Bridge.PrepareAfterJump(at.X, at.Z, hours, clockHoursPerSecond(), showMap, sky.OpenFogColor);
            lookedHours = double.NaN;
            here.Fresh();
        }
        else
        {
            Bridge.Sync(at.X, at.Z, hours, clockHoursPerSecond(), showMap, sky.OpenFogColor);
        }
        presentedAt = hereAt;
        sky.SetWeatherMapActive(Bridge.Shown);

        EnvironmentSample sample = Here;
        EnvironmentEffects effects = diagnosticOverride is not null
            ? EnvironmentEffects.Neutral
            : WeatherMapBridge.ApplyHillsEffects(sample, LocalRainShare);
        // Shelter is the cover overhead, whatever the sky: a wet player under a roof dries as one under
        // cover after the rain has passed, not as one in the open.
        Exposure = new WeatherExposure(effects.Wetting, effects.Chill, effects.Harm, !open || covered());

        EnvironmentChannels localChannels = diagnosticOverride is EnvironmentChannels ov
            ? ov
            : WeatherMapBridge.ApplyHills(sample, LocalRainShare);
        WeatherLook target = WeatherLook.From(sample, localChannels, Field.Flow(at.X, at.Z), engineDrawsFog: Bridge.Shown);
        if (Bridge.Shown)
        {
            // Keep lighting/grading/sun-shafts aligned with the Engine's hill-shaped cloud cover overhead,
            // while preserving arcane glass storm cloud cover since glass storms stay off engine.Weather (#12379).
            float cloud = Bridge.CurrentAir.Cover;
            if (sample.Fronts.Any(presence => presence.Front.Kind.Arcane))
                cloud = Math.Max(cloud, (float)localChannels.Cloud);
            target = target with { Cloud = Math.Clamp(cloud, 0f, 1f) };
        }
        else if (diagnosticOverride is EnvironmentChannels diag && diag.Precipitation > 0d)
        {
            target = target with { Fall = diag.Cold >= 0.80d ? WeatherFall.Snow : WeatherFall.Rain, FallDensity = (float)diag.Precipitation };
        }

        // Evaluate air temperature directly at the destination spot and hour before snapping look/ice (#12358 R12358-3).
        frozen = SnowCover.AirAt(Field, at.X, at.Z, hours, sample) <= Seasons.Freezing;
        if (frozen && target.Fall == WeatherFall.Rain) target = target with { Fall = WeatherFall.Snow };
        double passed = double.IsNaN(lookedHours) ? double.PositiveInfinity : Math.Max(0, hours - lookedHours);
        float share = (float)(1 - Math.Exp(-passed / LookEaseHours));
        sky.Weather(sky.Look.Toward(target, share));

        float iceShare = (float)(1 - Math.Exp(-passed / (frozen ? FreezeHours : ThawHours)));
        ice += ((frozen ? 1f : 0f) - ice) * iceShare;
        float wet = GroundWetness;
        float puddles = Math.Max(0f, (wet - PuddlesAbove) / (1f - PuddlesAbove));
        sky.Wetness(wet * (1f + ((FrozenWetShare - 1f) * ice)), puddles, ice);
        lookedHours = hours;
    }

    internal string Readout()
    {
        Vector3 at = playerWorld();
        // Exactly the weather of the time and place it is labelled with, even when updates were skipped.
        EnvironmentSample now = diagnosticOverride is EnvironmentChannels ov
            ? new EnvironmentSample(ov, EnvironmentEffects.Neutral, [])
            : here.Fresh();
        EnvironmentChannels c = diagnosticOverride is EnvironmentChannels diag ? diag : WeatherMapBridge.ApplyHills(now, LocalRainShare);
        EnvironmentEffects e = diagnosticOverride is not null ? EnvironmentEffects.Neutral : WeatherMapBridge.ApplyHillsEffects(now, LocalRainShare);
        WeatherAir air = Bridge.CurrentAir;
        return string.Create(CultureInfo.InvariantCulture,
            $"weather={now.Describe()} hours={Hours:F2} at={at.X:F0},{at.Z:F0} flow={Heading(Field.Flow(at.X, at.Z))} ")
            + string.Create(CultureInfo.InvariantCulture,
            $"precipitation={c.Precipitation:F2} rainShare={LocalRainShare:F2} mapRain={air.Rain:F2}mm/h cloud={c.Cloud:F2} wind={c.Wind:F2} cold={c.Cold:F2} murk={c.Murk:F2} arcane={c.Arcane:F2} ")
            + string.Create(CultureInfo.InvariantCulture,
            $"travelCost={e.TravelCost:F2} supplyUse={e.SupplyUse:F2} eventRisk={e.EventRisk:F2} wetting={e.Wetting:F2}/h chill={e.Chill:F2}/h harm={e.Harm:F2}/h sight={e.Sight:F2} ")
            + $"sheltered={Exposure.Sheltered} fronts={now.Fronts.Count} remembered={Field.Remembered} scale={Field.Scale.Lengths:F2} "
            + string.Create(CultureInfo.InvariantCulture, $"look=cloud:{sky.Look.Cloud:F2},murk:{sky.Look.Murk:F2},fall:{sky.Look.Fall}@{sky.Look.FallDensity:F2} wetGround={GroundWetness:F2} frozen={frozen} ice={ice:F2} falling={sky.Falling.Drops} underWater={sky.ViewSubmerged} mapDrawn={Bridge.Shown} valleyFog={Bridge.ValleyFogStrength:F2}");
    }

    internal string AskReadout(double x, double z)
    {
        double hours = Hours;
        WeatherAir air = Bridge.AskAt(x, z, hours);
        EnvironmentSample sample = Field.Sample(x, z, hours);
        return string.Create(CultureInfo.InvariantCulture,
            $"ask at={x:F0},{z:F0} hours={hours:F2} front={sample.Describe()} frontPrecip={sample.Channels.Precipitation:F2} ")
            + string.Create(CultureInfo.InvariantCulture,
            $"rain={air.Rain:F2}mm/h rainShare={air.RainShare:F2} snow={air.Snow:F2} cover={air.Cover:F2} base={air.Base:F0}m top={air.Top:F0}m fog={air.Fog:F4} fogTop={air.FogTop:F0}m wind={air.Wind.X:F1},{air.Wind.Y:F1} temp={air.Temperature:F1}C wet={air.Wet:F2}");
    }

    /// <summary>The fronts within reach of the player: where, which way they go, how strong, and when they would arrive.</summary>
    internal string FrontsReadout(double kilometres)
    {
        Vector3 at = playerWorld();
        double hours = Hours;
        List<string> rows = [];
        foreach (WeatherFront front in Field.Alive(at.X, at.Z, hours, kilometres * MetresPerKilometre)
            .OrderBy(front => Vector2.Distance(front.Centre(hours), new Vector2(at.X, at.Z))))
        {
            Vector2 centre = front.Centre(hours);
            Vector2 offset = centre - new Vector2(at.X, at.Z);
            double arrives = Arrival(front, at.X, at.Z, hours);
            rows.Add(string.Create(CultureInfo.InvariantCulture,
                $"{front.Kind.Id} {offset.Length() / MetresPerKilometre:F1}km {Heading(offset)} heading={Heading(front.Velocity(hours))} speed={front.Velocity(hours).Length() / MetresPerKilometre:F2}km/h radius={front.RadiusMetres / MetresPerKilometre:F1}km strength={front.Strength(hours):F2} ")
                + (double.IsNaN(arrives) ? "misses" : arrives <= 0 ? "here" : string.Create(CultureInfo.InvariantCulture, $"arrives+{arrives:F0}h"))
                + string.Create(CultureInfo.InvariantCulture, $" ends+{front.EndHours - hours:F0}h"));
        }

        return rows.Count == 0 ? "no fronts" : $"{rows.Count} fronts: " + string.Join(" | ", rows);
    }

    /// <summary>The weather over the player for the hours ahead: the forecast is the field later.</summary>
    internal string ForecastReadout(double ahead)
    {
        Vector3 at = playerWorld();
        double hours = Hours;
        List<string> steps = [];
        for (double later = 0; later <= ahead; later += ForecastStepHours)
        {
            EnvironmentSample sample = Field.Sample(at.X, at.Z, hours + later);
            steps.Add(string.Create(CultureInfo.InvariantCulture, $"+{later:F0}h {sample.Describe()}"));
        }

        return string.Join(" | ", steps);
    }

    /// <summary>For diagnosis: a front of a kind standing over the player now, or <paramref name="upwindKilometres"/> upwind of them.</summary>
    internal string Summon(string id, double upwindKilometres)
    {
        if (WeatherKinds.Find(id) is not WeatherKind kind) return $"unknown weather '{id}'; kinds: {string.Join(", ", WeatherKinds.All.Select(k => k.Id))}";
        Vector3 at = playerWorld();
        Vector2 back = Field.Flow(at.X, at.Z) * (float)(upwindKilometres * MetresPerKilometre);
        WeatherFront front = Field.Summon(kind, at.X - back.X, at.Z - back.Y, Hours);
        PrepareForJump();
        return string.Create(CultureInfo.InvariantCulture, $"summoned {kind.Name} {upwindKilometres:F1}km upwind, radius {front.RadiusMetres / MetresPerKilometre:F1}km; {Readout()}");
    }

    internal string ClearSummoned()
    {
        int cleared = Field.ClearSummoned();
        PrepareForJump();
        return $"cleared {cleared} summoned front(s); {Readout()}";
    }

    /// <summary>Hours until a front first covers a place, 0 if it already does, or NaN if it passes by.</summary>
    private static double Arrival(WeatherFront front, double x, double z, double hours)
    {
        for (double later = 0; hours + later <= front.EndHours; later += 1)
        {
            if (front.Cover(x, z, hours + later) > 0) return later;
        }

        return double.NaN;
    }

    /// <summary>The compass point a world direction points to: north is -Z, east +X.</summary>
    internal static string Heading(Vector2 direction)
    {
        if (direction.LengthSquared() < 1e-6f) return "-";
        double clockwise = Math.Atan2(direction.X, -direction.Y);
        int sector = (int)Math.Round(clockwise / (Math.PI / 4));
        return Compass[((sector % Compass.Length) + Compass.Length) % Compass.Length];
    }
}
