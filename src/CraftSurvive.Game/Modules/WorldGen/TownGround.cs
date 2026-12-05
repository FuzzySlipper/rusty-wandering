namespace CraftSurvive.Game.Modules.WorldGen;

/// <summary>How a town's grid came to fit its ground (#11402), for the census.</summary>
internal enum TownFit
{
    /// <summary>Not levelled: one level for every block, the seat's quay height (a town not yet measured).</summary>
    Unlevelled,

    /// <summary>Every block on its own ground's level, the grid as drawn.</summary>
    Level,

    /// <summary>Rows were dropped from the grid, its steepest edge first, until its blocks stood within <see cref="TownGround.SteepMetres"/>.</summary>
    Dropped,

    /// <summary>Too steep even at its least grid: the site is passed over, and no town stands there.</summary>
    Steep,
}

/// <summary>
/// A town's grid of blocks on its ground (#11402): how many blocks it is toward its water (<see cref="Columns"/>) and across
/// (<see cref="Rows"/>), where its first row starts across the frame, and each block's level (m, whole metres once levelled),
/// <c>Levels[column * Rows + row]</c>. Column 0 is the landward one; the last stands on the water.
/// </summary>
internal sealed record TownGrid(int Columns, int Rows, double AcrossMin, double[] Levels, TownFit Fit)
{
    internal double Level(int column, int row) => Levels[(column * Rows) + row];

    public bool Equals(TownGrid? other) =>
        other is not null && Columns == other.Columns && Rows == other.Rows && AcrossMin == other.AcrossMin && Fit == other.Fit
        && Levels.AsSpan().SequenceEqual(other.Levels);

    public override int GetHashCode() => HashCode.Combine(Columns, Rows, AcrossMin, Fit, Levels.Length > 0 ? Levels[0] : 0);
}

/// <summary>Where two neighbouring blocks of a town meet at different levels (#11402): the line between them, in the town's frame, and the
/// two levels. <see cref="Along"/> says whether the line runs along the frame (between two rows) or across it (between two columns).</summary>
internal readonly record struct TownStep(double FromAlong, double FromAcross, double ToAlong, double ToAcross, bool Along, double High, double Low,
    bool HighFirst);

/// <summary>
/// The ground a town stands on (#9895, #11402): a seat beside its water, the way to that water, and a grid of 32 m blocks, each
/// flattened to its own level. A town's frame has +X toward the water; the grid's last column ends at <see cref="Waterfront"/>,
/// which stands on the measured shore (#10004), and the pad never reaches past it, so the river or the sea beside a quay is left as
/// it is. Past the grid the pad eases back into the natural ground over an apron of <see cref="ApronMetres"/>. Neighbouring blocks
/// are at most <see cref="StepMetres"/> apart; a step between two is a retaining edge the town stands a piece on.
/// </summary>
internal readonly record struct TownGround(double X, double Z, double FacingX, double FacingZ, double Height)
{
    /// <summary>A town block's side (m): four cells of the 8 m lattice. A product block (<c>TownBlock.Metres</c>) is the same.</summary>
    internal const double BlockMetres = 32;

    /// <summary>How far past the grid the ground eases back to its natural height (m).</summary>
    internal const double ApronMetres = 18;

    /// <summary>Where the pad meets the water: this far from the seat toward it (m, the frame's +X).</summary>
    internal const double Waterfront = 12;

    /// <summary>How far either side of the waterfront the pad fades out (m).</summary>
    internal const double ShoreFade = 2;

    /// <summary>How far the seat's quay stands above the water beside it (m).</summary>
    internal const double QuayMetres = 1.2;

    /// <summary>The least a block stands over the water beside its town (m): a block's level is at least this, rounded up to a metre.</summary>
    internal const double LeastOverWaterMetres = 1;

    /// <summary>The most two neighbouring blocks differ (m).</summary>
    internal const double StepMetres = 1;

    /// <summary>The most a town's highest block may stand over its lowest (m), before levelling, or rows are dropped.</summary>
    internal const double SteepMetres = 3;

    /// <summary>How far apart the ground under a block is sampled for its level (m): eight samples a side.</summary>
    internal const double LevelSampleMetres = 4;

    /// <summary>
    /// The grid; until levelled, a stand-in size for the kind of town (#11403 draws it from the town's key), every block at the
    /// seat's height.
    /// </summary>
    internal TownGrid Grid { get; init; } = Unlevelled(StandInColumns, StandInRows, Height);

    /// <summary>The stand-in grid until a town's plan draws one (#11403): two blocks toward the water, two across (a port three).</summary>
    internal const int StandInColumns = 2, StandInRows = 2, StandInPortRows = 3;

    /// <summary>A town's ground at its seat, on the stand-in grid for its kind until a plan draws one (#11403), every block at the seat's height.</summary>
    internal static TownGround Stood(SettlementKind kind, double x, double z, double facingX, double facingZ, double height) =>
        new(x, z, facingX, facingZ, height) { Grid = Unlevelled(StandInColumns, kind == SettlementKind.Port ? StandInPortRows : StandInRows, height) };

    /// <summary>A grid every block of which stands at one level.</summary>
    internal static TownGrid Unlevelled(int columns, int rows, double level) =>
        new(columns, rows, -rows * BlockMetres / 2, [.. Enumerable.Repeat(level, columns * rows)], TownFit.Unlevelled);

    /// <summary>The grid's landward edge, along the frame (m from the seat).</summary>
    internal double Landward => Waterfront - (Grid.Columns * BlockMetres);

    /// <summary>The grid's far edge across the frame (m from the seat).</summary>
    internal double AcrossMax => Grid.AcrossMin + (Grid.Rows * BlockMetres);

    /// <summary>The farthest the pad reaches from its seat (m): the grid's far corner and the apron past it.</summary>
    internal double ReachMetres => Math.Sqrt(Square(Landward) + Square(Math.Max(-Grid.AcrossMin, AcrossMax))) + ApronMetres;

    /// <summary>A point in the town's frame: along the facing toward the water, and across it.</summary>
    internal (double Along, double Across) Local(double x, double z)
    {
        double dx = x - X, dz = z - Z;
        return ((dx * FacingX) + (dz * FacingZ), (-dx * FacingZ) + (dz * FacingX));
    }

    /// <summary>A point of the town's frame in the world.</summary>
    internal (double X, double Z) World(double along, double across) =>
        (X + (along * FacingX) - (across * FacingZ), Z + (along * FacingZ) + (across * FacingX));

    /// <summary>The block a point of the frame falls in (column, row), if it is on the grid.</summary>
    internal (int Column, int Row)? Block(double along, double across)
    {
        if (along < Landward || along >= Waterfront || across < Grid.AcrossMin || across >= AcrossMax) return null;
        return (Math.Min((int)((along - Landward) / BlockMetres), Grid.Columns - 1), Math.Min((int)((across - Grid.AcrossMin) / BlockMetres), Grid.Rows - 1));
    }

    /// <summary>The level of the block under a point, if it is on the grid.</summary>
    internal double? LevelAt(double x, double z)
    {
        (double along, double across) = Local(x, z);
        return Block(along, across) is (int column, int row) ? Grid.Level(column, row) : null;
    }

    /// <summary>The level of the block nearest a point: the one under it on the grid, else the one it is drawn onto past the grid's edge.</summary>
    internal double NearestLevel(double x, double z)
    {
        (double along, double across) = Local(x, z);
        (int column, int row) = Block(Math.Clamp(along, Landward, Waterfront - Epsilon), Math.Clamp(across, Grid.AcrossMin, AcrossMax - Epsilon))!.Value;
        return Grid.Level(column, row);
    }

    /// <summary>
    /// How much the pad holds a point to its level: 1 on the grid, easing to 0 across the apron, and to 0 at the water past the
    /// waterfront.
    /// </summary>
    internal double Weight(double x, double z)
    {
        (double along, double across) = Local(x, z);
        double outside = Outside(along, across);
        if (outside >= ApronMetres) return 0;
        double land = 1 - Ease(Waterfront - ShoreFade, Waterfront + ShoreFade, along);
        return land * (1 - Ease(0, ApronMetres, outside));
    }

    /// <summary>Whether a point is on the town's yard: on its grid, the land side of the waterfront.</summary>
    internal bool InYard(double x, double z)
    {
        (double along, double across) = Local(x, z);
        return Block(along, across) is not null;
    }

    /// <summary>The ground at a point with the pad applied: on the grid its block's level, over the apron the nearest block's eased in.</summary>
    internal double Level(double ground, double x, double z)
    {
        (double along, double across) = Local(x, z);
        double outside = Outside(along, across);
        if (outside >= ApronMetres) return ground;
        double land = 1 - Ease(Waterfront - ShoreFade, Waterfront + ShoreFade, along);
        double weight = land * (1 - Ease(0, ApronMetres, outside));
        if (weight <= 0) return ground;
        // At the pad's edge the nearest block's level, so the pad meets the apron without a step; a few metres out, the levels
        // blended between the blocks' centres, so a step between two blocks dies out past the wall's end rather than run on as a cliff.
        double target = NearestLevel(x, z);
        if (outside > 0) target += (Blended(along, across) - target) * Ease(0, StepFadeMetres, outside);
        return ground + ((target - ground) * weight);
    }

    /// <summary>How far past the grid (m) a step between two blocks fades out into the apron.</summary>
    internal const double StepFadeMetres = 6;

    /// <summary>The blocks' levels blended between their centres at a point drawn onto the grid (bilinear, held at the outer centres).</summary>
    private double Blended(double along, double across)
    {
        TownGrid grid = Grid;
        double u = Math.Clamp(((along - Landward) / BlockMetres) - .5, 0, grid.Columns - 1), v = Math.Clamp(((across - grid.AcrossMin) / BlockMetres) - .5, 0, grid.Rows - 1);
        int c0 = (int)Math.Floor(u), r0 = (int)Math.Floor(v), c1 = Math.Min(c0 + 1, grid.Columns - 1), r1 = Math.Min(r0 + 1, grid.Rows - 1);
        double fu = u - c0, fv = v - r0;
        double near = grid.Level(c0, r0) + ((grid.Level(c0, r1) - grid.Level(c0, r0)) * fv);
        double far = grid.Level(c1, r0) + ((grid.Level(c1, r1) - grid.Level(c1, r0)) * fv);
        return near + ((far - near) * fu);
    }

    /// <summary>Every step between two neighbouring blocks at different levels.</summary>
    internal IEnumerable<TownStep> Steps()
    {
        TownGrid grid = Grid;
        for (int column = 0; column < grid.Columns; column++)
        for (int row = 0; row < grid.Rows; row++)
        {
            double here = grid.Level(column, row), along = Landward + (column * BlockMetres), across = grid.AcrossMin + (row * BlockMetres);
            if (column + 1 < grid.Columns && grid.Level(column + 1, row) is double toward && toward != here)
                yield return new(along + BlockMetres, across, along + BlockMetres, across + BlockMetres, false, Math.Max(here, toward), Math.Min(here, toward), here > toward);
            if (row + 1 < grid.Rows && grid.Level(column, row + 1) is double beside && beside != here)
                yield return new(along, across + BlockMetres, along + BlockMetres, across + BlockMetres, true, Math.Max(here, beside), Math.Min(here, beside), here > beside);
        }
    }

    /// <summary>
    /// Levels a town's grid on its ground (#11402): each block the mean of the natural ground under it, rounded to whole metres and
    /// at least <see cref="LeastOverWaterMetres"/> over the town's water; then a block more than <see cref="StepMetres"/> over a
    /// neighbour is lowered until none is. A grid whose blocks would span more than <see cref="SteepMetres"/> drops its steepest
    /// outer row (the landward column, or a row at either side), down to one column of two blocks; a site still that steep is
    /// <see cref="TownFit.Steep"/>.
    /// </summary>
    /// <para>
    /// The waterfront column's blocks share one level, the mean of the ground under them all (R11402-2): the composed town stands
    /// across them, a building or its keeper either side of the line between two rows, until town plans (#11403) stand each block's
    /// own pieces on it. A step is then only ever between the landward column and the waterfront, or between landward blocks.
    /// </para>
    internal static TownGround Levelled(TownGround ground, Func<double, double, double> natural, double waterSurface)
    {
        double floor = Math.Ceiling(waterSurface + LeastOverWaterMetres);
        TownGrid drawn = ground.Grid;
        int columns = drawn.Columns, rows = drawn.Rows, first = 0;
        // Each block's own ground, read once on the grid as drawn.
        double[] means = new double[columns * rows];
        for (int column = 0; column < columns; column++)
        for (int row = 0; row < rows; row++)
            means[(column * rows) + row] = MeanUnder(ground, drawn, column, row, natural);

        bool dropped = false;
        while (Spread(columns, rows, first) > SteepMetres)
        {
            // The landward column, the first row or the last: whichever leaves the least spread; the landward first on a tie.
            List<(int Columns, int Rows, int First, int Order)> options = [];
            if (columns > 1) options.Add((columns - 1, rows, first, 0));
            if (rows > 2) { options.Add((columns, rows - 1, first + 1, 1)); options.Add((columns, rows - 1, first, 2)); }
            if (options.Count == 0)
            {
                return ground with { Grid = drawn with { Fit = TownFit.Steep, Levels = Window(drawn.Columns, drawn.Rows, 0) } };
            }

            (columns, rows, first, _) = options.OrderBy(o => Spread(o.Columns, o.Rows, o.First)).ThenBy(o => o.Order).First();
            dropped = true;
        }

        double[] levels = Window(columns, rows, first);
        for (bool lowered = true; lowered;)
        {
            lowered = false;
            for (int i = 0; i < levels.Length; i++)
            {
                int column = i / rows, row = i % rows;
                foreach (int j in (int[])[column + 1 < columns ? i + rows : -1, row + 1 < rows ? i + 1 : -1])
                {
                    if (j < 0 || Math.Abs(levels[i] - levels[j]) <= StepMetres) continue;
                    // Only ever down: the higher block comes down a metre, never below the floor every block already stands on; the
                    // waterfront's blocks come down together, as they stand at one level.
                    int higher = levels[i] > levels[j] ? i : j;
                    if (higher / rows == columns - 1)
                        for (int r = 0; r < rows; r++) levels[((columns - 1) * rows) + r] -= StepMetres;
                    else levels[higher] -= StepMetres;
                    lowered = true;
                }
            }
        }

        TownGrid levelled = new(columns, rows, drawn.AcrossMin + (first * BlockMetres), levels, dropped ? TownFit.Dropped : TownFit.Level);
        return ground with { Grid = levelled };

        // The drawn grid's landward columns are the ones dropped, so a kept column keeps its index from the water side. Each kept
        // block stands on its own ground's mean; joined, the waterfront's stand on the mean of all of theirs.
        double[] Window(int keptColumns, int keptRows, int firstRow, bool joined = true)
        {
            double[] kept = new double[keptColumns * keptRows];
            int skip = drawn.Columns - keptColumns;
            double Mean(int column, int row) => means[((column + skip) * drawn.Rows) + row + firstRow];
            double Rounded(double mean) => Math.Max(floor, Math.Round(mean, MidpointRounding.AwayFromZero));
            double waterfront = Rounded(Enumerable.Range(0, keptRows).Average(row => Mean(keptColumns - 1, row)));
            for (int column = 0; column < keptColumns; column++)
            for (int row = 0; row < keptRows; row++)
                kept[(column * keptRows) + row] = joined && column == keptColumns - 1 ? waterfront : Rounded(Mean(column, row));
            return kept;
        }

        // How steep a grid's ground is: its blocks' own levels apart, before the waterfront's are joined.
        double Spread(int keptColumns, int keptRows, int firstRow)
        {
            double[] kept = Window(keptColumns, keptRows, firstRow, joined: false);
            return kept.Max() - kept.Min();
        }
    }

    /// <summary>The mean of the natural ground under one block of a grid, sampled at the centres of a 4 m lattice over it.</summary>
    private static double MeanUnder(TownGround ground, TownGrid grid, int column, int row, Func<double, double, double> natural)
    {
        double along0 = Waterfront - ((grid.Columns - column) * BlockMetres), across0 = grid.AcrossMin + (row * BlockMetres);
        int samples = (int)(BlockMetres / LevelSampleMetres);
        double sum = 0;
        for (int i = 0; i < samples; i++)
        for (int k = 0; k < samples; k++)
        {
            (double x, double z) = ground.World(along0 + ((i + .5) * LevelSampleMetres), across0 + ((k + .5) * LevelSampleMetres));
            sum += natural(x, z);
        }

        return sum / (samples * samples);
    }

    /// <summary>How far a point of the frame lies outside the grid on its land side (m); 0 on it or past its water edge.</summary>
    private double Outside(double along, double across)
    {
        double landward = Math.Max(Landward - along, 0);
        double side = Math.Max(Math.Max(Grid.AcrossMin - across, across - AcrossMax), 0);
        return Math.Sqrt((landward * landward) + (side * side));
    }

    private const double Epsilon = 1e-6;

    private static double Square(double value) => value * value;

    private static double Ease(double start, double end, double value)
    {
        double t = Math.Clamp((value - start) / (end - start), 0, 1);
        return t * t * (3 - (2 * t));
    }
}
