using System.Globalization;
using CraftSurvive.Game.Modules.Sky;
using CraftSurvive.Game.Modules.Weather;
using Rusty.Engine.Debugging;

namespace CraftSurvive.Game.Modules.Debugging;

/// <summary>
/// Live-debug command adapter over <see cref="SimulationTimeControl"/> (#11666): controls live fast-forward
/// multiplier, explicit bounded sub-stepped advances, and diagnostic continuous weather channel overrides.
/// </summary>
public sealed class TimeDebugModule : IDebugCommandModule
{
    private readonly SimulationTimeControl control;
    private readonly Func<bool> hasWorld;
    private readonly Func<WorldTime?> currentTime;
    private readonly Func<double, (int Steps, double AppliedSeconds)> stepLive;
    private readonly Action<EnvironmentChannels?> applyWeatherOverride;
    private readonly Action? onPolicyChanged;

    internal TimeDebugModule(
        SimulationTimeControl control,
        Func<bool> hasWorld,
        Func<WorldTime?> currentTime,
        Func<double, (int Steps, double AppliedSeconds)> stepLive,
        Action<EnvironmentChannels?> applyWeatherOverride,
        Action? onPolicyChanged = null)
    {
        this.control = control ?? throw new ArgumentNullException(nameof(control));
        this.hasWorld = hasWorld ?? throw new ArgumentNullException(nameof(hasWorld));
        this.currentTime = currentTime ?? throw new ArgumentNullException(nameof(currentTime));
        this.stepLive = stepLive ?? throw new ArgumentNullException(nameof(stepLive));
        this.applyWeatherOverride = applyWeatherOverride ?? throw new ArgumentNullException(nameof(applyWeatherOverride));
        this.onPolicyChanged = onPolicyChanged;
    }

    [DebugCommand("debug.time.readout", Description = "Reads the live simulation time scale, pause state, weather override preset, and current world clock.")]
    public DebugCommandResult Readout() => DebugCommandResult.Success(control.Readout(hasWorld() ? currentTime() : null));

    [DebugCommand("debug.time.scale", Description = "Sets live simulation time multiplier (0 to pause, 1 normal, up to 60 for bounded sub-stepped fast-forward without analytical time-jump snaps).")]
    public DebugCommandResult Scale(double multiplier)
    {
        if (!control.TrySetScale(multiplier))
        {
            return DebugCommandResult.Failure(DebugCommandStatus.InvalidArguments,
                string.Create(CultureInfo.InvariantCulture,
                    $"Expected scale in [{SimulationTimeControl.MinScale:F0}, {SimulationTimeControl.MaxScale:F0}], not {multiplier}."));
        }

        onPolicyChanged?.Invoke();
        return DebugCommandResult.Success(control.Readout(hasWorld() ? currentTime() : null));
    }

    [DebugCommand("debug.time.step", Description = "Advances live simulation by simSeconds (up to 1200 s = 24 game hours) in bounded <=0.25 s sub-steps so town residents walk real routes instead of snapping analytically.")]
    public DebugCommandResult Step(double simSeconds)
    {
        if (!hasWorld())
            return DebugCommandResult.Failure(DebugCommandStatus.Failed, "No world is active.");

        if (!double.IsFinite(simSeconds) || simSeconds <= 0d || simSeconds > SimulationTimeControl.MaxExplicitStepSeconds)
        {
            return DebugCommandResult.Failure(DebugCommandStatus.InvalidArguments,
                string.Create(CultureInfo.InvariantCulture,
                    $"Expected simSeconds in (0, {SimulationTimeControl.MaxExplicitStepSeconds:F0}], not {simSeconds}."));
        }

        (int steps, double applied) = stepLive(simSeconds);
        return DebugCommandResult.Success(string.Create(CultureInfo.InvariantCulture,
            $"stepped {applied:F2}s in {steps} sub-step(s); {control.Readout(currentTime())}"));
    }

    [DebugCommand("debug.weather.override", Description = "Sets a live diagnostic continuous weather override (auto, clear, light-rain, heavy-rain, storm, cold) without mutating world saves.")]
    public DebugCommandResult WeatherOverride(string preset)
    {
        if (!control.TrySetWeatherPreset(preset))
        {
            return DebugCommandResult.Failure(DebugCommandStatus.InvalidArguments,
                $"Expected auto, clear, light-rain, heavy-rain, storm or cold, not '{preset}'.");
        }

        onPolicyChanged?.Invoke();
        if (hasWorld())
            applyWeatherOverride(control.WeatherOverrideChannels);

        return DebugCommandResult.Success(control.Readout(hasWorld() ? currentTime() : null));
    }
}
