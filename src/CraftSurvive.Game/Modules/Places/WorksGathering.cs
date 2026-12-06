namespace CraftSurvive.Game.Modules.Places;

/// <summary>
/// When the works are gathered again (#11398 review): on moving a step from where they were last gathered, or, standing still,
/// once the cities that gathering skipped as still laying out are done. Whether a city was skipped comes from the gathering's
/// own pass, never read afresh after it, so a plan completing in between still brings a gathering.
/// </summary>
internal sealed class WorksGathering(double stepMetres)
{
    private (double X, double Z) at = (double.NaN, double.NaN);
    private bool skipped;

    /// <summary>Whether to gather at a point, given whether every city near a point is laid out now.</summary>
    internal bool Due(double x, double z, Func<double, double, bool> laidNear) =>
        double.IsNaN(at.X) || Math.Max(Math.Abs(x - at.X), Math.Abs(z - at.Z)) >= stepMetres || (skipped && laidNear(at.X, at.Z));

    /// <summary>A gathering made at a point, and whether its pass found every city near laid out.</summary>
    internal void Gathered(double x, double z, bool complete)
    {
        at = (x, z);
        skipped = !complete;
    }
}
