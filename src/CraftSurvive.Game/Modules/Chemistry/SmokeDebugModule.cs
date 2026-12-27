using Rusty.Engine.Debugging;

namespace CraftSurvive.Game.Modules.Chemistry;

/// <summary>Live-debug adapter over <see cref="IndoorSmokeModule"/> (<c>engine.VoxelPlace</c> + <c>engine.Smoke</c>, #12339).</summary>
public sealed class SmokeDebugModule : IDebugCommandModule
{
    private readonly Func<IndoorSmokeModule> smokeSource;

    internal SmokeDebugModule(Func<IndoorSmokeModule> smoke)
    {
        smokeSource = smoke ?? throw new ArgumentNullException(nameof(smoke));
    }

    [DebugCommand("craft.smoke.status", Description = "Reads active indoor smoke voxel places (#12339): bounds, smoke/heat/steam totals, eye-height sample & 5 m visibility, worker load, and update timings.")]
    public string Status() => smokeSource().StatusReadout();

    [DebugCommand("craft.smoke.place", Description = "Assisted: creates or inspects a bounded indoor smoke VoxelPlace around the player (no args) or at x y z.")]
    public string Place(string x = "", string y = "", string z = "") => smokeSource().PlaceCommand(x, y, z);

    [DebugCommand("craft.smoke.source", Description = "Assisted: places a sustained smoke and heat source at x y z with optional watts and smoke grams/s.")]
    public string Source(double x, double y, double z, float watts = IndoorSmokeDefaults.DefaultSourceWatts, float smokeGramsPerSec = IndoorSmokeDefaults.DefaultSourceSmokeGramsPerSecond) =>
        smokeSource().SourceCommand(x, y, z, watts, smokeGramsPerSec);

    [DebugCommand("craft.smoke.puff", Description = "Assisted: injects an instantaneous smoke, heat, and optional steam puff at x y z (grams, joules, steam).")]
    public string Puff(double x, double y, double z, float grams = IndoorSmokeDefaults.DefaultPuffGrams, float joules = IndoorSmokeDefaults.DefaultPuffJoules, float steam = 0f) =>
        smokeSource().PuffCommand(x, y, z, grams, joules, steam);

    [DebugCommand("craft.smoke.clear", Description = "Assisted: disposes all active indoor smoke VoxelPlaces, drift emitters, and sources.")]
    public string Clear() => smokeSource().ClearCommand();

    [DebugCommand("craft.smoke.sample", Description = "Samples indoor smoke density, warmth, steam, and draught at world/session coordinates x y z (#12339).")]
    public string Sample(double x, double y, double z) => smokeSource().SampleCommand(x, y, z);

    [DebugCommand("craft.smoke.line", Description = "Reads integrated indoor smoke, steam, and light transmittance (Seen) between (x1,y1,z1) and (x2,y2,z2) (#12339).")]
    public string Line(double x1, double y1, double z1, double x2, double y2, double z2) => smokeSource().LineCommand(x1, y1, z1, x2, y2, z2);
}
