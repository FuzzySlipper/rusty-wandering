namespace CraftSurvive.Game.Modules.WorldGen;

/// <summary>
/// A place the walked world builds on its ground (#11514): its site as the settled land places it, the bounds its seat keeps to, and
/// its seat, laid when first asked for (<see cref="Settlements.Walking"/>). A seat is a pure function of the map and the place, so
/// asking early or late, on any thread, seats it the same.
/// </summary>
internal sealed class WalkedPlace
{
    private readonly Lazy<Settlement> seat;

    /// <summary>A place seated already: a port, town or hold, which a world seats at its start.</summary>
    internal WalkedPlace(Settlement seated)
    {
        Site = seated;
        seat = new(seated);
        ReachMetres = seated.Ground.ReachMetres;
    }

    /// <summary>A place seated on first need by <paramref name="seating"/>.</summary>
    /// <param name="moveMetres">The farthest its seat, its own point or its pad's middle, stands from its site.</param>
    /// <param name="reachMetres">The farthest any point of its seated pad, apron included, lies from its site.</param>
    internal WalkedPlace(Settlement site, double moveMetres, double reachMetres, Func<Settlement> seating)
    {
        Site = site;
        MoveMetres = moveMetres;
        ReachMetres = reachMetres;
        seat = new(seating, LazyThreadSafetyMode.ExecutionAndPublication);
    }

    /// <summary>Where the place was chosen; a seated town's seat.</summary>
    internal Settlement Site { get; }

    /// <summary>The farthest its seat, its own point or its pad's middle, stands from its site (m).</summary>
    internal double MoveMetres { get; }

    /// <summary>The farthest any point of its seated pad, apron included, lies from its site (m).</summary>
    internal double ReachMetres { get; }

    /// <summary>The place seated on its ground, seated now if it was not yet: it reads the region tiles about it.</summary>
    internal Settlement Seated => seat.Value;

    /// <summary>Whether it is seated already, so reading <see cref="Seated"/> costs nothing.</summary>
    internal bool IsSeated => seat.IsValueCreated;

    /// <summary>Whether its seat stands: not passed over as too steep or too wet for its least grid.</summary>
    internal bool Stands => Seated.Ground.Grid.Fit is not (TownFit.Steep or TownFit.Wet);
}
