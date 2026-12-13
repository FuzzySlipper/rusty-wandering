using System.Globalization;
using CraftSurvive.Game.Modules.Sky;
using CraftSurvive.Game.Modules.Weather;
using CraftSurvive.Game.Modules.World;

namespace CraftSurvive.Game.Modules.Debugging;

/// <summary>Live diagnostic weather channel override preset (#11666).</summary>
internal enum WeatherOverridePreset
{
    Auto,
    Clear,
    LightRain,
    HeavyRain,
    Storm,
    Cold,
}

/// <summary>
/// Live simulation speed and diagnostic weather override controller (#11666).
/// Sub-steps fast-forward and explicit <c>debug.time.step</c> advances into bounded slices
/// (<see cref="MaxSubStepSeconds"/> &lt;= 0.25 s, ~0.3 in-game minutes per slice) so <c>TownPeopleSim</c>
/// stays on its live Engine-navigation walking and staggered weather-sheltering path instead of snapping
/// through analytical time-jump reconciliation. Writes zero bytes to saves or <c>PeopleLedger</c>.
/// </summary>
internal sealed class SimulationTimeControl
{
    internal const double MinScale = 0d;
    internal const double MaxScale = 60d;
    internal const double DefaultScale = 1d;

    /// <summary>Maximum simulated play seconds per sub-step (matches <c>TownPeopleSim.MaxStepSeconds</c> and stays well under the 5-minute jump threshold).</summary>
    internal const double MaxSubStepSeconds = 0.25d;

    /// <summary>Upper bound on fast-forward sub-steps per rendered frame so frame rate stays responsive even under hiccups.</summary>
    internal const int MaxSubStepsPerFrame = 32;

    /// <summary>Upper bound on a single explicit <c>debug.time.step</c> invocation (one full 24-hour game day = 1,200 play seconds).</summary>
    internal const double MaxExplicitStepSeconds = WorldClock.DaySeconds;

    internal static readonly EnvironmentChannels LightRainChannels = new(Precipitation: 0.30, Cloud: 0.65, Wind: 0.20, Cold: 0.25, Murk: 0.10, Arcane: 0d);
    internal static readonly EnvironmentChannels HeavyRainChannels = new(Precipitation: 0.78, Cloud: 0.92, Wind: 0.45, Cold: 0.35, Murk: 0.25, Arcane: 0d);
    internal static readonly EnvironmentChannels StormChannels = new(Precipitation: 0.90, Cloud: 0.98, Wind: 0.78, Cold: 0.45, Murk: 0.40, Arcane: 0d);
    internal static readonly EnvironmentChannels ColdChannels = new(Precipitation: 0d, Cloud: 0.45, Wind: 0.35, Cold: 0.85, Murk: 0.10, Arcane: 0d);

    internal double Scale { get; private set; } = DefaultScale;
    internal bool Paused => Scale <= 0d;
    internal bool FastForward => Scale > DefaultScale;
    internal WeatherOverridePreset WeatherPreset { get; private set; } = WeatherOverridePreset.Auto;
    internal EnvironmentChannels? WeatherOverrideChannels { get; private set; }

    /// <summary>
    /// Latched <see langword="true"/> once diagnostic time control (pause, fast-forward, slow-mo, or explicit step)
    /// has altered this session's timeline, keeping <see cref="ShouldSuppressSaves"/> active through teardown until
    /// <see cref="Reset"/> so diagnostic runs never write accelerated state to world saves (#11666).
    /// </summary>
    internal bool DiagnosticSessionActive { get; private set; }

    /// <summary>Whether persistence writes through <see cref="ProductStore"/> must be suppressed for this run (#11666).</summary>
    internal bool ShouldSuppressSaves => Paused || Scale != DefaultScale || WeatherOverrideChannels is not null || DiagnosticSessionActive;

    /// <summary>Latches diagnostic session save suppression when <c>debug.time.step</c> advances the clock.</summary>
    internal void MarkDiagnosticStep() => DiagnosticSessionActive = true;

    /// <summary>Sets the live simulation multiplier within <c>[0, 60]</c>. Returns <see langword="false"/> if out of range or non-finite.</summary>
    internal bool TrySetScale(double scale)
    {
        if (!double.IsFinite(scale) || scale < MinScale || scale > MaxScale)
            return false;

        Scale = scale;
        if (scale != DefaultScale)
            DiagnosticSessionActive = true;
        return true;
    }

    /// <summary>Parses and applies a diagnostic weather override preset (<c>auto</c>, <c>clear</c>, <c>light-rain</c>, <c>heavy-rain</c>, <c>storm</c>, <c>cold</c>).</summary>
    internal bool TrySetWeatherPreset(string name)
    {
        if (!TryParseWeatherPreset(name, out WeatherOverridePreset preset, out EnvironmentChannels? channels))
            return false;

        WeatherPreset = preset;
        WeatherOverrideChannels = channels;
        return true;
    }

    /// <summary>Parses a preset name into its enum value and continuous <see cref="EnvironmentChannels"/> override (or <see langword="null"/> for <c>auto</c>).</summary>
    internal static bool TryParseWeatherPreset(string name, out WeatherOverridePreset preset, out EnvironmentChannels? channels)
    {
        string norm = (name ?? "").Trim().ToLowerInvariant();
        switch (norm)
        {
            case "auto":
                preset = WeatherOverridePreset.Auto;
                channels = null;
                return true;
            case "clear":
                preset = WeatherOverridePreset.Clear;
                channels = EnvironmentChannels.Clear;
                return true;
            case "light-rain":
                preset = WeatherOverridePreset.LightRain;
                channels = LightRainChannels;
                return true;
            case "heavy-rain":
                preset = WeatherOverridePreset.HeavyRain;
                channels = HeavyRainChannels;
                return true;
            case "storm":
                preset = WeatherOverridePreset.Storm;
                channels = StormChannels;
                return true;
            case "cold":
                preset = WeatherOverridePreset.Cold;
                channels = ColdChannels;
                return true;
            default:
                preset = WeatherOverridePreset.Auto;
                channels = null;
                return false;
        }
    }

    /// <summary>Canonical lowercase preset token for readouts and UI syncing.</summary>
    internal static string PresetToken(WeatherOverridePreset preset) => preset switch
    {
        WeatherOverridePreset.Auto => "auto",
        WeatherOverridePreset.Clear => "clear",
        WeatherOverridePreset.LightRain => "light-rain",
        WeatherOverridePreset.HeavyRain => "heavy-rain",
        WeatherOverridePreset.Storm => "storm",
        WeatherOverridePreset.Cold => "cold",
        _ => "auto",
    };

    /// <summary>
    /// Splits <paramref name="totalSimSeconds"/> into bounded sub-steps of at most <see cref="MaxSubStepSeconds"/>
    /// and invokes <paramref name="onSubStep"/> for each slice, returning the number of sub-steps executed and total
    /// simulated seconds applied.
    /// </summary>
    internal static (int Steps, double AppliedSeconds) AdvanceSubSteps(
        double totalSimSeconds,
        Action<double> onSubStep,
        int maxSteps = int.MaxValue)
    {
        ArgumentNullException.ThrowIfNull(onSubStep);
        if (!double.IsFinite(totalSimSeconds) || totalSimSeconds <= 0d || maxSteps <= 0)
            return (0, 0d);

        double remaining = totalSimSeconds;
        double applied = 0d;
        int steps = 0;
        while (remaining > 1e-9 && steps < maxSteps)
        {
            double slice = Math.Min(remaining, MaxSubStepSeconds);
            onSubStep(slice);
            applied += slice;
            remaining -= slice;
            steps++;
        }

        return (steps, applied);
    }

    /// <summary>Resets simulation speed to 1x and clears any active weather override and diagnostic save latch (for world reload/teardown).</summary>
    internal void Reset()
    {
        Scale = DefaultScale;
        WeatherPreset = WeatherOverridePreset.Auto;
        WeatherOverrideChannels = null;
        DiagnosticSessionActive = false;
    }

    internal string Readout(WorldTime? time = null)
    {
        string clockPart = time is WorldTime t ? $" time={WorldClock.Describe(t)}" : "";
        string weatherPart = WeatherOverrideChannels is EnvironmentChannels ch
            ? string.Create(CultureInfo.InvariantCulture,
                $"{PresetToken(WeatherPreset)} (precip={ch.Precipitation:F2} cold={ch.Cold:F2} wind={ch.Wind:F2})")
            : "auto";
        string savePart = ShouldSuppressSaves ? " saves=suppressed" : "";
        return string.Create(CultureInfo.InvariantCulture,
            $"scale={Scale:F1}x paused={Paused} weather={weatherPart}{savePart}{clockPart}");
    }
}

/// <summary>
/// Shared bounded simulation-tick dispatcher used by both <see cref="CraftSurviveProduct.Update"/> and
/// <c>debug.time.step</c> (#11666). Routes active world simulation modules and <c>TownPeopleSim</c> through
/// one consistent pause / 1x / bounded sub-stepped fast-forward / explicit-step path while:
/// <list type="bullet">
/// <item>preserving a single strictly monotonic <see cref="ProductStep.Step"/> timeline in fixed-tick units
/// (<c>1 / FixedDeltaSeconds</c>, e.g. 60 ticks/s) across pause, fast-forward, explicit steps, and return to 1x, so
/// tick-based timers (<c>HunterRules</c>, <c>CreatureSimulation</c>, autosave intervals) stay locked to
/// <see cref="ProductStep.ElapsedSeconds"/>;</item>
/// <item>bounding each slice to at most <see cref="SimulationTimeControl.MaxSubStepSeconds"/> (0.25 s) so
/// <c>TownPeopleSim</c> stays on live Engine navigation;</item>
/// <item>enforcing <see cref="ProductStore.DiagnosticSavesSuppressed"/> whenever diagnostic time or weather control is active.</item>
/// </list>
/// </summary>
internal sealed class SimulationTickDriver
{
    internal const double DefaultFixedDeltaSeconds = 1d / 60d;

    private readonly SimulationTimeControl control;
    private readonly ProductStore store;
    private readonly IReadOnlyList<IProductModule> simulationModules;
    private readonly Action<double> stepTownPeople;
    private readonly Action<IProductModule, double>? onModuleTimed;

    private long simulationStep;
    private double fixedDeltaSeconds = DefaultFixedDeltaSeconds;
    private double fractionalTicks;
    private bool timelineDiverged;

    internal SimulationTickDriver(
        SimulationTimeControl control,
        ProductStore store,
        IReadOnlyList<IProductModule> simulationModules,
        Action<double> stepTownPeople,
        Action<IProductModule, double>? onModuleTimed = null)
    {
        this.control = control ?? throw new ArgumentNullException(nameof(control));
        this.store = store ?? throw new ArgumentNullException(nameof(store));
        this.simulationModules = simulationModules ?? throw new ArgumentNullException(nameof(simulationModules));
        this.stepTownPeople = stepTownPeople ?? throw new ArgumentNullException(nameof(stepTownPeople));
        this.onModuleTimed = onModuleTimed;
    }

    /// <summary>Current canonical simulation step on the unified fixed-tick timeline.</summary>
    internal long CurrentSimulationStep => simulationStep;

    /// <summary>Synchronizes <see cref="ProductStore.DiagnosticSavesSuppressed"/> with <see cref="SimulationTimeControl"/>.</summary>
    internal void SyncSavePolicy() => store.DiagnosticSavesSuppressed = control.ShouldSuppressSaves;

    /// <summary>
    /// Advances one rendered frame of world simulation according to <see cref="SimulationTimeControl.Scale"/>:
    /// zero simulation ticks when paused, one continuous fixed-tick step at 1x, or bounded &lt;= 0.25 s fixed-tick
    /// slices when scaled.
    /// </summary>
    internal (int Steps, double AppliedSeconds) AdvanceFrame(ProductStep engineStep)
    {
        SyncSavePolicy();
        if (double.IsFinite(engineStep.FixedDeltaSeconds) && engineStep.FixedDeltaSeconds > 0d)
            fixedDeltaSeconds = engineStep.FixedDeltaSeconds;

        if (control.Paused)
        {
            timelineDiverged = true;
            return (0, 0d);
        }

        if (control.Scale == SimulationTimeControl.DefaultScale)
        {
            if (engineStep.AdmittedSteps == 0)
                return (0, 0d);

            if (!timelineDiverged)
            {
                simulationStep = engineStep.Step;
                RunSingleStep(engineStep);
                return (1, engineStep.ElapsedSeconds);
            }

            // Once paused, fast-forwarded, or stepped, keep advancing monotonically from simulationStep
            // in exact fixed-tick units rather than jumping back/forward to raw host step indices (#11666 R11666-3).
            simulationStep += engineStep.AdmittedSteps;
            ProductStep continuous = new(simulationStep, engineStep.AdmittedSteps, fixedDeltaSeconds);
            RunSingleStep(continuous);
            return (1, continuous.ElapsedSeconds);
        }

        timelineDiverged = true;
        if (engineStep.AdmittedSteps == 0)
            return (0, 0d);

        double totalTicks = fractionalTicks + (engineStep.AdmittedSteps * control.Scale);
        long wholeTicks = (long)Math.Floor(totalTicks + 1e-9);
        if (wholeTicks <= 0)
        {
            fractionalTicks = totalTicks;
            return (0, 0d);
        }

        uint maxTicksPerSlice = MaxTicksPerSubStep(fixedDeltaSeconds);
        long maxFrameTicks = (long)maxTicksPerSlice * SimulationTimeControl.MaxSubStepsPerFrame;
        if (wholeTicks > maxFrameTicks)
        {
            wholeTicks = maxFrameTicks;
            fractionalTicks = 0d;
        }
        else
        {
            fractionalTicks = Math.Max(0d, totalTicks - wholeTicks);
        }

        return DispatchTickSlices(wholeTicks, maxTicksPerSlice);
    }

    /// <summary>
    /// Advances active world simulation explicitly by <paramref name="simSeconds"/> in bounded &lt;= 0.25 s fixed-tick
    /// slices for <c>debug.time.step</c>, keeping <see cref="ProductStep.Step"/> in exact fixed-tick units and
    /// suppressing diagnostic persistence writes.
    /// </summary>
    internal (int Steps, double AppliedSeconds) StepExplicit(double simSeconds)
    {
        if (!double.IsFinite(simSeconds) || simSeconds <= 0d)
            return (0, 0d);

        control.MarkDiagnosticStep();
        SyncSavePolicy();
        timelineDiverged = true;

        double exactTicks = fractionalTicks + (simSeconds / fixedDeltaSeconds);
        long wholeTicks = (long)Math.Floor(exactTicks + 1e-9);
        if (wholeTicks <= 0)
        {
            wholeTicks = 1;
            fractionalTicks = 0d;
        }
        else
        {
            fractionalTicks = Math.Max(0d, exactTicks - wholeTicks);
        }

        return DispatchTickSlices(wholeTicks, MaxTicksPerSubStep(fixedDeltaSeconds));
    }

    private static uint MaxTicksPerSubStep(double tickSeconds) =>
        (uint)Math.Max(1L, (long)Math.Floor((SimulationTimeControl.MaxSubStepSeconds / tickSeconds) + 1e-9));

    private (int Steps, double AppliedSeconds) DispatchTickSlices(long totalTicks, uint maxTicksPerSlice)
    {
        long remaining = totalTicks;
        int slices = 0;
        double applied = 0d;
        while (remaining > 0)
        {
            uint sliceTicks = (uint)Math.Min(remaining, maxTicksPerSlice);
            simulationStep += sliceTicks;
            ProductStep sliceStep = new(simulationStep, sliceTicks, fixedDeltaSeconds);
            RunSingleStep(sliceStep);
            applied += sliceStep.ElapsedSeconds;
            remaining -= sliceTicks;
            slices++;
        }

        return (slices, applied);
    }

    private void RunSingleStep(ProductStep step)
    {
        for (int i = 0; i < simulationModules.Count; i++)
        {
            IProductModule module = simulationModules[i];
            long started = System.Diagnostics.Stopwatch.GetTimestamp();
            module.Update(step);
            if (onModuleTimed is not null)
            {
                double elapsedMs = System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds;
                onModuleTimed(module, elapsedMs);
            }
        }

        stepTownPeople(step.ElapsedSeconds);
    }
}
