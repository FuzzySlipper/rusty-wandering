using System.Globalization;
using System.Numerics;
using CraftSurvive.Game.Modules.Water;
using CraftSurvive.Game.Modules.WorldGen;
using Rusty.Engine;

namespace CraftSurvive.Game.Modules.Weather;

/// <summary>
/// Adapter bridging Wandering's Engine-free <see cref="WeatherField"/> and <see cref="WorldMap"/> to the
/// Engine's terrain-shaped <see cref="IWeatherService"/> (#12358). Keeping this bridge separate from
/// <see cref="WeatherField"/> keeps front scheduling, forecasting and salts pure C# and ready to share in
/// <c>Rusty.Worlds</c> (#12841).
/// <para>
/// Hills modulate rain and snow only; sandstorms hand the Engine only their cloud and wind contribution
/// (<c>Rain = 0, Fog = 0</c>), and arcane glass storms stay off <c>engine.Weather</c> altogether (#12379) so
/// their volumetric <see cref="CloudKind.Cumulonimbus"/> storm towers and inner glow stand unburied on the sky
/// while cutting glass wounds remain on <see cref="WeatherField"/> fronts.
/// </para>
/// </summary>
internal sealed class WeatherMapBridge : IDisposable
{
    /// <summary>Hours of front history handed to the Engine so local wet ground and dawn valley fog need no save state.</summary>
    internal const double LookbackHours = 16d;
    /// <summary>Hours ahead included in each front track batch so approaching fronts already sit on the map.</summary>
    internal const double LookaheadHours = 8d;
    /// <summary>Radius around the player whose fronts are handed to the Engine (covers the 164 km far weather map + margin).</summary>
    internal const double FrontRangeMetres = 180_000d;
    /// <summary>Reach of the near weather map (82 km square = ±41 km) within which <see cref="SnowCover"/> asks for hill-modulated snowfall.</summary>
    internal const double NearMapReachMetres = 41_000d;
    /// <summary>Coarse height cell size for regional worlds (512 to 1000 m recommended by the Engine).</summary>
    internal const double RegionalCellMetres = 512d;
    /// <summary>How often front tracks, fair air, and point queries refresh during continuous play.</summary>
    internal const double FrontRefreshHours = 4d, FrontRefreshMetres = 20_000d;
    internal const double FairRefreshHours = 1d, FairRefreshMetres = 2_000d;
    internal const double AskRefreshHours = 1d / 60d, AskRefreshMetres = 25d;
    /// <summary>Clock difference (hours) or pace difference (h/s) that triggers a fresh <see cref="IWeatherService.SetClock"/>.</summary>
    private const double ClockJumpThresholdHours = 0.05d, RateChangeThreshold = 1e-6d;
    /// <summary>Fair-weather wind speed (m/s), matching <see cref="WeatherFair.Mild"/> so clear nights stay still enough for dawn valley fog.</summary>
    internal const float FairWindMetresPerSecond = 3f;
    /// <summary>Conversion from Wandering's product temperature units (0 polar .. 1 tropical, freezing at <see cref="Seasons.Freezing"/>) to °C.</summary>
    internal const double CelsiusPerProductUnit = 60d;
    /// <summary>Atmospheric lapse rate (°C per metre) matching <c>svc-weather</c> so ground temperature at the player matches Wandering's climate + season.</summary>
    internal const float AtmosphericLapseCelsiusPerMetre = 0.0065f;
    /// <summary>Default dawn valley fog strength (matches the #12351/#12356 trial; 0 disables).</summary>
    internal const float DefaultValleyFogStrength = 1f;
    /// <summary>Bounds on <see cref="WeatherAir.RainShare"/> returned by the Engine's terrain model (≥ ~1/3 behind a ridge, stronger on windward slopes).</summary>
    internal const double MinimumRainShare = 0.35d, MaximumRainShare = 2.5d;
    /// <summary>Linear fallback colour for ground fog when scene distance fog is disabled.</summary>
    internal static readonly Vector3 DefaultGroundFogColor = new(0.52f, 0.58f, 0.64f);
    /// <summary>Minimum linear colour change before re-sending <see cref="WeatherDrawing"/>.</summary>
    private const float FogColorStep = 0.02f;

    // RainFront: towering rain cloud with 4 mm/h flat-land rain (Wandering Precipitation 0.8 × 5 mm/h).
    private static readonly WeatherBrings RainBrings = new(
        Cover: 0.96f, Kind: 1.6f, Base: 1_200f, Top: 5_200f, Darkness: 0.65f, High: 0.7f,
        Rain: 4.0f, Fog: 0f, FogHeight: 0f, Gust: 5.0f, Warmth: -3.0f);

    // Snowstorm: dense stratus sheet, 4.5 mm/h water-equivalent precipitation, blowing snow fog, sharp cooling.
    private static readonly WeatherBrings SnowBrings = new(
        Cover: 0.98f, Kind: 0.3f, Base: 1_000f, Top: 3_600f, Darkness: 0.35f, High: 0.8f,
        Rain: 4.5f, Fog: 0.004f, FogHeight: 160f, Gust: 11.0f, Warmth: -12.0f);

    // FogBank: level ground fog lying in valleys so hills stand out of it, stilling the air.
    private static readonly WeatherBrings FogBrings = new(
        Cover: 0.40f, Kind: 0.0f, Base: 1_300f, Top: 2_100f, Darkness: 0.15f, High: 0.1f,
        Rain: 0f, Fog: 0.018f, FogHeight: 280f, Gust: -3.0f, Warmth: -2.0f);

    // Sandstorm (Q6): cloud and wind only — zero rain, zero Engine fog override; Wandering keeps sand visuals & air tint.
    private static readonly WeatherBrings SandBrings = new(
        Cover: 0.50f, Kind: 0.4f, Base: 1_400f, Top: 3_000f, Darkness: 0.25f, High: 0.3f,
        Rain: 0f, Fog: 0f, FogHeight: 0f, Gust: 12.0f, Warmth: 4.0f);

    // GlassStorm (Q6): cloud and wind only — zero rain, zero Engine fog; hills never block glass wounds or glitter.
    private static readonly WeatherBrings GlassBrings = new(
        Cover: 0.80f, Kind: 2.0f, Base: 1_400f, Top: 7_000f, Darkness: 0.35f, High: 0.9f,
        Rain: 0f, Fog: 0f, FogHeight: 0f, Gust: 6.0f, Warmth: 0f);

    private readonly IWeatherService service;
    private readonly WeatherField field;
    private readonly WorldMap map;
    private readonly Func<SpatialSession?> session;
    private float valleyFogStrength = DefaultValleyFogStrength;
    private bool started;
    private bool landReady;
    private bool disposed;
    private bool shown;
    private SpatialSession? shownSession;
    private Vector3 shownFogColor = DefaultGroundFogColor;
    private double frontsHours = double.NegativeInfinity;
    private Vector2 frontsAt;
    private double handedRange;
    private int frontsRevision = -1;
    private WeatherTrack[] liveTracks = [];
    private int handedTracks;
    private double fairHours = double.NegativeInfinity;
    private Vector2 fairAt;
    private float fairValleyFog = float.NaN;
    private double clockHours = double.NaN;
    private double clockRate = double.NaN;
    private double askedHours = double.NegativeInfinity;
    private Vector2 askedAt;
    private WeatherAir currentAir = NeutralAir;

    internal static WeatherAir NeutralAir => new(
        Cover: 0f, Kind: 1f, Base: 1_400f, Top: 2_600f, Darkness: 0f, High: 0f,
        Rain: 0f, Snow: 0f, RainShare: 1f, Fog: 0f, FogTop: 0f, Wind: Vector2.Zero,
        Warmth: 0f, Temperature: 15f, Wet: 0f);

    internal WeatherMapBridge(IWeatherService service, WeatherField field, WorldMap map, Func<SpatialSession?> session)
    {
        this.service = service ?? throw new ArgumentNullException(nameof(service));
        this.field = field ?? throw new ArgumentNullException(nameof(field));
        this.map = map ?? throw new ArgumentNullException(nameof(map));
        this.session = session ?? throw new ArgumentNullException(nameof(session));
    }

    /// <summary>Current dawn valley fog strength (0 off .. 1 full).</summary>
    internal float ValleyFogStrength => valleyFogStrength;

    /// <summary>Whether the Engine weather map is currently shown in the scene.</summary>
    internal bool Shown => shown;

    /// <summary>Last Engine <see cref="WeatherAir"/> sampled at the player's world spot.</summary>
    internal WeatherAir CurrentAir => currentAir;

    /// <summary>Number of front tracks handed to the Engine in the latest <see cref="IWeatherService.SetFronts"/> call.</summary>
    internal int HandedTrackCount => handedTracks;

    /// <summary>Last player position (world x, z) observed by the bridge, for near-map radius checks.</summary>
    internal Vector2 Focus => askedAt;

    /// <summary>Builds the coarse height grid for <see cref="IWeatherService.SetLand"/> covering the whole world map.</summary>
    internal static WeatherLandRequest BuildLand(WorldMap map)
    {
        ArgumentNullException.ThrowIfNull(map);
        float sea = GenerationConstants.WaterLevel;
        if (map.Scale.Continental)
        {
            // Continental lattice spacing is already 1000 m (within the Engine's 512..1000 m range).
            int width = map.Segments;
            int depth = map.Segments;
            int side = map.Side;
            float[] source = map.Fields.Elevation;
            float[] heights = new float[width * depth];
            for (int iz = 0; iz < depth; iz++)
            {
                int row = iz * side;
                int nextRow = (iz + 1) * side;
                int dest = iz * width;
                for (int ix = 0; ix < width; ix++)
                {
                    float mean = 0.25f * (source[row + ix] + source[row + ix + 1] + source[nextRow + ix] + source[nextRow + ix + 1]);
                    heights[dest + ix] = MathF.Max(sea, mean);
                }
            }

            return new WeatherLandRequest(-map.Radius, -map.Radius, map.Spacing, (uint)width, (uint)depth, heights);
        }

        double cell = RegionalCellMetres;
        int cells = Math.Max(1, (int)Math.Ceiling((map.Radius * 2d) / cell));
        double corner = -map.Radius;
        float[] regional = new float[cells * cells];
        float[] elevation = map.Fields.Elevation;
        for (int iz = 0; iz < cells; iz++)
        {
            double z0 = corner + ((iz + 0.25d) * cell);
            double z1 = corner + ((iz + 0.75d) * cell);
            int dest = iz * cells;
            for (int ix = 0; ix < cells; ix++)
            {
                double x0 = corner + ((ix + 0.25d) * cell);
                double x1 = corner + ((ix + 0.75d) * cell);
                double mean = 0.25d * (
                    map.Grid.Bilinear(elevation, x0, z0)
                    + map.Grid.Bilinear(elevation, x1, z0)
                    + map.Grid.Bilinear(elevation, x0, z1)
                    + map.Grid.Bilinear(elevation, x1, z1));
                regional[dest + ix] = MathF.Max(sea, (float)mean);
            }
        }

        return new WeatherLandRequest(corner, corner, cell, (uint)cells, (uint)cells, regional);
    }

    /// <summary>Translates a Wandering <see cref="WeatherKind"/> to the Engine's <see cref="WeatherBrings"/>.</summary>
    internal static WeatherBrings BringsFor(WeatherKind kind)
    {
        ArgumentNullException.ThrowIfNull(kind);
        return kind.Id switch
        {
            "rain" => RainBrings,
            "snow" => SnowBrings,
            "fog" => FogBrings,
            "sand" => SandBrings,
            "glass" => GlassBrings,
            _ => new WeatherBrings(
                Cover: (float)kind.Channels.Cloud,
                Kind: kind.Arcane ? 2f : 1f,
                Base: 1_300f,
                Top: 3_500f,
                Darkness: (float)(0.5d * kind.Channels.Cloud),
                High: (float)(0.4d * kind.Channels.Cloud),
                Rain: kind.Fall is WeatherFall.Rain or WeatherFall.Snow ? (float)(kind.Channels.Precipitation * 5d) : 0f,
                Fog: 0f,
                FogHeight: 0f,
                Gust: (float)(kind.Channels.Wind * 10d),
                Warmth: (float)(-kind.Channels.Cold * 10d)),
        };
    }

    /// <summary>Converts one Wandering <see cref="WeatherFront"/> to an hourly <see cref="WeatherTrack"/> for the Engine.</summary>
    internal static WeatherTrack ToTrack(WeatherFront front)
    {
        ArgumentNullException.ThrowIfNull(front);
        int hours = Math.Max(1, (int)Math.Ceiling(front.Kind.LifeHours));
        WeatherPoint[] points = new WeatherPoint[hours + 1];
        for (int hour = 0; hour <= hours; hour++)
        {
            double at = front.BirthHours + hour;
            Vector2 centre = front.Centre(at);
            double strength = hour == 0 || hour == hours ? 0d : front.Strength(at);
            points[hour] = new WeatherPoint(centre.X, centre.Y, (float)Math.Clamp(strength, 0d, 1d));
        }

        return new WeatherTrack(
            BringsFor(front.Kind),
            (float)front.RadiusMetres,
            (float)WeatherFront.CoreShare,
            front.BirthHours,
            1d,
            points);
    }

    /// <summary>Builds all tracks touching the Engine weather map over [hours - 16, hours + 8].</summary>
    internal static WeatherTrack[] BuildTracks(WeatherField field, double x, double z, double hours, double? maxRangeMetres = null)
    {
        ArgumentNullException.ThrowIfNull(field);
        double range = maxRangeMetres is double bound
            ? Math.Clamp(bound, 0d, FrontRangeMetres)
            : FrontRangeMetres;
        Dictionary<FrontKey, WeatherFront> unique = [];
        foreach (WeatherFront front in field.AliveBetween(x, z, hours - LookbackHours, hours + LookaheadHours, range))
        {
            if (front.Kind.Arcane) continue;
            unique.TryAdd(front.Key, front);
        }

        WeatherTrack[] tracks = new WeatherTrack[unique.Count];
        int index = 0;
        foreach (WeatherFront front in unique.Values)
        {
            tracks[index++] = ToTrack(front);
        }

        return tracks;
    }

    /// <summary>Builds tracks for all fronts covering (<paramref name="x"/>, <paramref name="z"/>) at <paramref name="hours"/>.</summary>
    internal static WeatherTrack[] BuildTracksAt(WeatherField field, double x, double z, double hours)
    {
        ArgumentNullException.ThrowIfNull(field);
        Dictionary<FrontKey, WeatherFront> unique = [];
        foreach (WeatherFront front in field.Alive(x, z, hours, 0d))
        {
            if (front.Kind.Arcane) continue;
            unique.TryAdd(front.Key, front);
        }

        if (unique.Count == 0) return [];
        WeatherTrack[] tracks = new WeatherTrack[unique.Count];
        int index = 0;
        foreach (WeatherFront front in unique.Values)
        {
            tracks[index++] = ToTrack(front);
        }

        return tracks;
    }

    /// <summary>
    /// Front hand-over range for a world: full 180 km on continents, bounded on small regional worlds so shrunk
    /// regional spawn cells outside the world do not hand thousands of irrelevant tracks to the worker (#12358).
    /// </summary>
    internal static double TrackRangeFor(WorldMap map, WeatherField field)
    {
        ArgumentNullException.ThrowIfNull(map);
        ArgumentNullException.ThrowIfNull(field);
        if (map.Scale.Continental) return FrontRangeMetres;
        return Math.Min(FrontRangeMetres, Math.Max(map.Radius * 2d, FrontRangeMetres * field.Scale.Lengths));
    }

    /// <summary>
    /// Computes <see cref="WeatherFair"/> from the local seasonal base temperature (<c>Ground(player).Temperature + Seasons.Offset(hours)</c>),
    /// prevailing flow, and dawn valley fog strength.
    /// </summary>
    internal static WeatherFair BuildFair(WeatherField field, WorldMap map, double x, double z, double hours, float valleyFogStrength)
    {
        ArgumentNullException.ThrowIfNull(field);
        ArgumentNullException.ThrowIfNull(map);
        double baseProduct = field.Ground(x, z).Sample.Temperature + Seasons.Offset(hours);
        float localCelsius = (float)((baseProduct - Seasons.Freezing) * CelsiusPerProductUnit);
        float groundHeight = MathF.Max(GenerationConstants.WaterLevel, (float)map.Broad(x, z).Elevation);
        float seaLevelCelsius = localCelsius + (AtmosphericLapseCelsiusPerMetre * groundHeight);
        Vector2 wind = field.Flow(x, z) * FairWindMetresPerSecond;
        return WeatherFair.Mild with
        {
            Wind = wind,
            Temperature = seaLevelCelsius,
            ValleyFog = Math.Clamp(valleyFogStrength, 0f, 1f),
        };
    }

    /// <summary>
    /// Applies the Engine's hill precipitation share (<paramref name="rainShare"/>) to a front sample's precipitation
    /// channel for rain and snow fronts only. Sandstorms, fog banks, glass storms, and all non-precipitation channels
    /// stay untouched on the fronts (Q1, Q2, Q6).
    /// </summary>
    internal static EnvironmentChannels ApplyHills(EnvironmentSample sample, double rainShare)
    {
        ArgumentNullException.ThrowIfNull(sample);
        if (sample.Fronts.Count == 0) return sample.Channels;
        double share = ClampShare(rainShare);
        double precip = 0d;
        foreach (FrontPresence presence in sample.Fronts)
        {
            double basePrecip = presence.Front.Kind.Channels.Precipitation * presence.Cover;
            if (basePrecip <= 0d) continue;
            double effective = presence.Front.Kind.Fall is WeatherFall.Rain or WeatherFall.Snow
                ? Math.Clamp(basePrecip * share, 0d, 1d)
                : Math.Clamp(basePrecip, 0d, 1d);
            precip = 1d - ((1d - precip) * (1d - effective));
        }

        return sample.Channels with { Precipitation = precip };
    }

    /// <summary>
    /// Applies <paramref name="rainShare"/> to rain/snow front wetting only (capped on Wandering's 0..1 rain scale so
    /// a windward slope makes a full rain front at most a quarter harder). Travel cost, supplies, event risk, chill,
    /// sight, and glass storm harm remain strictly on the fronts (Q2, Q6).
    /// </summary>
    internal static EnvironmentEffects ApplyHillsEffects(EnvironmentSample sample, double rainShare)
    {
        ArgumentNullException.ThrowIfNull(sample);
        if (sample.Fronts.Count == 0) return sample.Effects;
        double share = ClampShare(rainShare);
        double wetting = 0d;
        foreach (FrontPresence presence in sample.Fronts)
        {
            WeatherKind kind = presence.Front.Kind;
            if (kind.Effects.Wetting <= 0d) continue;
            if (kind.Fall is WeatherFall.Rain or WeatherFall.Snow && kind.Channels.Precipitation > 0d)
            {
                double basePrecip = kind.Channels.Precipitation * presence.Cover;
                double effectivePrecip = Math.Clamp(basePrecip * share, 0d, 1d);
                double factor = basePrecip > 0d ? effectivePrecip / basePrecip : share;
                wetting += kind.Effects.Wetting * presence.Cover * factor;
            }
            else
            {
                wetting += kind.Effects.Wetting * presence.Cover;
            }
        }

        return sample.Effects with { Wetting = wetting };
    }

    /// <summary>Submits the world's coarse land once and prepares initial fronts, fair air, clock, and local query.</summary>
    internal void Start(double x, double z, double hours, double hoursPerSecond, bool show, Vector3 fogColor)
    {
        if (disposed) return;
        if (!started)
        {
            landReady = false;
            service.SetLand(BuildLand(map));
            started = true;
        }

        PrepareAfterJump(x, z, hours, hoursPerSecond, show, fogColor);
    }

    /// <summary>
    /// Updates the dawn valley fog strength (0 disables completely, 1 matches the trial) with zero gameplay impact (Q4).
    /// </summary>
    internal void SetValleyFog(float strength, double x, double z, double hours, double hoursPerSecond)
    {
        float clamped = Math.Clamp(strength, 0f, 1f);
        if (MathF.Abs(clamped - valleyFogStrength) < 1e-4f) return;
        valleyFogStrength = clamped;
        if (!started || disposed) return;
        SyncFair(x, z, hours, force: true);
        SyncClock(hours, hoursPerSecond, force: true);
        if (IsLandReady()) AskFresh(x, z, hours);
    }

    /// <summary>Keeps fronts, seasonal fair weather, clock, visibility, and local <see cref="WeatherAir"/> current.</summary>
    internal void Sync(double x, double z, double hours, double hoursPerSecond, bool show, Vector3 fogColor)
    {
        if (disposed) return;
        if (!started)
        {
            Start(x, z, hours, hoursPerSecond, show, fogColor);
            return;
        }

        bool frontsUpdated = SyncFronts(x, z, hours, force: false);
        bool fairUpdated = SyncFair(x, z, hours, force: false);
        SyncClock(hours, hoursPerSecond, force: frontsUpdated || fairUpdated);
        SyncShown(show, fogColor);

        Vector2 here = new((float)x, (float)z);
        bool askStale = frontsUpdated || fairUpdated
            || Math.Abs(hours - askedHours) >= AskRefreshHours
            || Vector2.Distance(here, askedAt) >= AskRefreshMetres;
        if (askStale && IsLandReady())
        {
            AskFresh(x, z, hours);
        }
        else if (double.IsNegativeInfinity(askedHours))
        {
            askedAt = here;
        }
    }

    /// <summary>
    /// Rebuilds fronts (including the 16-hour lookback), fair temperature, clock, and immediate local weather
    /// after any clock jump (resting, map travel, waiting out a storm, loading a save, or setting the hour) so
    /// the Engine starts rebuilding the near map immediately before the view opens again (Q5).
    /// </summary>
    internal void PrepareAfterJump(double x, double z, double hours, double hoursPerSecond, bool show, Vector3 fogColor)
    {
        if (disposed) return;
        if (!started)
        {
            landReady = false;
            service.SetLand(BuildLand(map));
            started = true;
        }

        SyncFronts(x, z, hours, force: true);
        SyncFair(x, z, hours, force: true);
        SyncClock(hours, hoursPerSecond, force: true);
        SyncShown(show, fogColor);
        // Ask ensures the land precompute is ready and populates exact post-jump wetness & rain share at once.
        AskFresh(x, z, hours);
    }

    /// <summary>
    /// Hill-modulated precipitation share at (<paramref name="x"/>, <paramref name="z"/>, <paramref name="hours"/>) for
    /// cells covered by the near weather map, falling back cleanly to 1.0 (unmodified fronts) for distant cells (Q3).
    /// When <paramref name="hours"/> lies outside the live 16-hour lookback window (e.g. during <see cref="SnowCover"/>
    /// multi-day settlement or catch-up), temporarily hands the bounded historical fronts covering that spot and hour so
    /// storm gusts and wind directions match live queries exactly (#12358 R12358-2).
    /// </summary>
    internal double RainShareAt(double x, double z, double hours)
    {
        if (disposed || !started) return 1d;
        if (Math.Abs(x - askedAt.X) > NearMapReachMetres || Math.Abs(z - askedAt.Y) > NearMapReachMetres)
            return 1d;
        if (!IsLandReady()) return 1d;
        if (CoversFrontWindow(x, z, hours))
            return ClampShare(service.Ask(x, z, hours).RainShare);
        return AskHistoricalRainShare(x, z, hours);
    }

    /// <summary>Queries the Engine's weather at an arbitrary world point and hour (for towns or diagnostics).</summary>
    internal WeatherAir AskAt(double x, double z, double hours)
    {
        if (disposed || !started) return NeutralAir;
        return service.Ask(x, z, hours);
    }

    /// <summary>Reads Engine weather map status (land ready, drawn, drawn hour, worker times, memory).</summary>
    internal WeatherReadout ReadStatus() => disposed || !started ? default : service.Read();

    internal string StatusReadout()
    {
        WeatherReadout read = ReadStatus();
        return string.Create(CultureInfo.InvariantCulture,
            $"weatherMap drawn={read.Drawn} landReady={read.LandReady} drawnHours={read.DrawnHours:F2} landMs={read.LandMs:F0} mapsMs={read.MapsMs:F1} landMB={read.LandBytes / 1_000_000.0:F1} tracks={handedTracks} valleyFog={valleyFogStrength:F2} ")
            + string.Create(CultureInfo.InvariantCulture,
            $"hereRain={currentAir.Rain:F2}mm/h rainShare={currentAir.RainShare:F2} snowShare={currentAir.Snow:F2} wet={currentAir.Wet:F2} fog={currentAir.Fog:F4} fogTop={currentAir.FogTop:F0}m temp={currentAir.Temperature:F1}C");
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        if (shown)
        {
            service.Hide();
            shown = false;
        }
    }

    private bool SyncFronts(double x, double z, double hours, bool force)
    {
        Vector2 here = new((float)x, (float)z);
        bool revisionChanged = frontsRevision != field.Revision;
        if (!force && !revisionChanged
            && Math.Abs(hours - frontsHours) < FrontRefreshHours
            && Vector2.Distance(here, frontsAt) < FrontRefreshMetres)
        {
            return false;
        }

        double range = TrackRangeFor(map, field);
        WeatherTrack[] tracks = BuildTracks(field, x, z, hours, range);
        service.SetFronts(tracks);
        liveTracks = tracks;
        handedRange = range;
        handedTracks = tracks.Length;
        frontsHours = hours;
        frontsAt = here;
        frontsRevision = field.Revision;
        return true;
    }

    private bool CoversFrontWindow(double x, double z, double hours) =>
        !double.IsNegativeInfinity(frontsHours)
        && frontsRevision == field.Revision
        && hours >= frontsHours - LookbackHours
        && hours <= frontsHours + LookaheadHours
        && Vector2.Distance(new((float)x, (float)z), frontsAt) <= handedRange;

    private double AskHistoricalRainShare(double x, double z, double hours)
    {
        WeatherTrack[] historical = BuildTracksAt(field, x, z, hours);
        if (historical.Length == 0)
            return ClampShare(service.Ask(x, z, hours).RainShare);

        service.SetFronts(historical);
        try
        {
            return ClampShare(service.Ask(x, z, hours).RainShare);
        }
        finally
        {
            service.SetFronts(liveTracks);
        }
    }

    private bool SyncFair(double x, double z, double hours, bool force)
    {
        Vector2 here = new((float)x, (float)z);
        if (!force
            && MathF.Abs(fairValleyFog - valleyFogStrength) < 1e-4f
            && Math.Abs(hours - fairHours) < FairRefreshHours
            && Vector2.Distance(here, fairAt) < FairRefreshMetres)
        {
            return false;
        }

        service.SetFair(BuildFair(field, map, x, z, hours, valleyFogStrength));
        fairHours = hours;
        fairAt = here;
        fairValleyFog = valleyFogStrength;
        return true;
    }

    private void SyncClock(double hours, double hoursPerSecond, bool force)
    {
        double clampedRate = double.IsFinite(hoursPerSecond) ? Math.Max(0d, hoursPerSecond) : 0d;
        bool rateChanged = double.IsNaN(clockRate) || Math.Abs(clampedRate - clockRate) > RateChangeThreshold;
        bool jumped = double.IsNaN(clockHours) || Math.Abs(hours - clockHours) >= ClockJumpThresholdHours;
        if (!force && !rateChanged && !jumped)
        {
            clockHours = hours;
            return;
        }

        service.SetClock(new WeatherClock(hours, clampedRate));
        clockHours = hours;
        clockRate = clampedRate;
    }

    private void SyncShown(bool wantShown, Vector3 fogColor)
    {
        if (!wantShown)
        {
            if (shown)
            {
                service.Hide();
                shown = false;
                shownSession = null;
            }

            return;
        }

        SpatialSession? active = session();
        bool colorChanged = Vector3.Distance(fogColor, shownFogColor) >= FogColorStep;
        bool sessionChanged = !ReferenceEquals(active, shownSession);
        if (!shown || colorChanged || sessionChanged)
        {
            service.Show(active, fogColor);
            shown = true;
            shownSession = active;
            shownFogColor = fogColor;
        }
    }

    private bool IsLandReady() => landReady || (landReady = service.Read().LandReady);

    private void AskFresh(double x, double z, double hours)
    {
        currentAir = service.Ask(x, z, hours);
        landReady = true;
        askedAt = new Vector2((float)x, (float)z);
        askedHours = hours;
    }

    private static double ClampShare(double share) =>
        double.IsFinite(share) ? Math.Clamp(share, MinimumRainShare, MaximumRainShare) : 1d;
}
