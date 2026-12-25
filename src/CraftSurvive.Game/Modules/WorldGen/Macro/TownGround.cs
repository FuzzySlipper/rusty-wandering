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

    /// <summary>Water stands over its pad even at its least grid (#11452): the site is passed over, and no town stands there.</summary>
    Wet,
}

/// <summary>
/// A town's grid of blocks on its ground (#11402): how many blocks it is toward its water (<see cref="Columns"/>) and across
/// (<see cref="Rows"/>), where its first row starts across the frame, and each block's level (m, whole metres once levelled),
/// <c>Levels[column * Rows + row]</c>. Column 0 is the landward one; the last stands on the water.
/// </summary>
internal sealed record TownGrid(int Columns, int Rows, double AcrossMin, double[] Levels, TownFit Fit)
{
    internal double Level(int column, int row) => Levels[(column * Rows) + row];

    /// <summary>The largest difference between two neighbouring blocks' levels (m), for the census (#11404).</summary>
    internal double LargestStep
    {
        get
        {
            double largest = 0;
            for (int column = 0; column < Columns; column++)
                for (int row = 0; row < Rows; row++)
                {
                    if (column + 1 < Columns) largest = Math.Max(largest, Math.Abs(Level(column, row) - Level(column + 1, row)));
                    if (row + 1 < Rows) largest = Math.Max(largest, Math.Abs(Level(column, row) - Level(column, row + 1)));
                }

            return largest;
        }
    }

    public bool Equals(TownGrid? other) =>
        other is not null && Columns == other.Columns && Rows == other.Rows && AcrossMin == other.AcrossMin && Fit == other.Fit
        && Levels.AsSpan().SequenceEqual(other.Levels);

    public override int GetHashCode() => HashCode.Combine(Columns, Rows, AcrossMin, Fit, Levels.Length > 0 ? Levels[0] : 0);
}

/// <summary>
/// What the ground of one 2 m tile of a town's grid is laid with (#11403, #11423): trodden earth (a lane, a working yard or a
/// garden), a street's paving, grass, or the natural ground as the country around it has it. A town's plan lays them from its
/// blocks' ground tiles.
/// </summary>
internal enum TownSurface : byte { Earth, Paving, Grass, Natural }

/// <summary>Where a mill's wheel turns (#11487): its axle in its town's frame (m along, across) and its radius (m).</summary>
internal readonly record struct TownWheel(double Along, double Across, double Radius);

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

    /// <summary>The lattice a block is searched for standing water on (m, #11452): fine enough to find a stream a couple of metres wide.</summary>
    internal const double WetSampleMetres = 2;

    /// <summary>The grid; until levelled, the size drawn for the town (<see cref="Sized"/>), every block at the seat's height.</summary>
    internal TownGrid Grid { get; init; } = Unlevelled(LeastBlocks, LeastBlocks, Height);

    /// <summary>A river town's grid is two or three blocks toward the water and two or three across, drawn from its key (#11403).</summary>
    internal const int LeastBlocks = 2, MostBlocks = 3;

    /// <summary>
    /// A village's grid is one or two blocks each way, one to four blocks, drawn from its key (#11452); on steep ground it drops to a
    /// single block.
    /// </summary>
    internal const int LeastVillageBlocks = 1, MostVillageBlocks = 2;

    /// <summary>
    /// The fewest blocks a kind's grid keeps each way on steep ground, and the most it is drawn with (#11452, #11453): a river town two
    /// to three; a village one to two; a hamlet two to four farmstead blocks (one or two each way, never one alone); a farmstead and a
    /// trading post one block. Below a town, a grid drops to a single block rather than go unstood.
    /// </summary>
    internal static (int Least, int Most) Blocks(SettlementKind kind) => kind switch
    {
        SettlementKind.Village or SettlementKind.Hamlet => (LeastVillageBlocks, MostVillageBlocks),
        SettlementKind.Farmstead or SettlementKind.TradingPost => (1, 1),
        _ => (LeastBlocks, MostBlocks),
    };

    /// <summary>
    /// Whether the town stands inland, with no water beside it (#11452, a crossroads village): its pad eases back into the natural
    /// ground on every side, the frame's +X side too, and nothing holds its blocks over a water level.
    /// </summary>
    internal bool Inland { get; init; }

    /// <summary>How far past the waterfront a mill's wheel turns (m, #11487): where its water is measured.</summary>
    internal const double WheelReachMetres = 2.5;

    /// <summary>The least water a mill's wheel turns in (m, #11487): a mill is laid only where its wheel's water is this deep.</summary>
    internal const double WheelWaterMetres = .3;

    /// <summary>
    /// Where along its waterfront a mill's wheel would have water (#11487), measured on the walked geography when the ground is
    /// levelled: bit <c>row * BlockTiles + tile</c> is set where the water <see cref="WheelReachMetres"/> past the waterfront, at the
    /// middle of that 2 m tile across the row, is at least <see cref="WheelWaterMetres"/> deep. None inland, or before it is measured.
    /// </summary>
    internal ulong WheelWater { get; init; }

    /// <summary>The port's grid: three blocks toward the water, four across, the size of its hand-laid plan (#11403).</summary>
    internal const int PortColumns = 3, PortRows = 4;

    private const ulong HashBasis = 0xCBF29CE484222325UL, HashPrime = 0x100000001B3UL;

    /// <summary>
    /// A town's grid size before its ground is levelled (#11403): the port's fixed, a river town's drawn from its key, so the same
    /// town is always the same size.
    /// </summary>
    internal static (int Columns, int Rows) Sized(SettlementKind kind, string key)
    {
        if (kind == SettlementKind.Port) return (PortColumns, PortRows);
        ulong hash = HashBasis;
        foreach (char c in "town-size/" + key) hash = (hash ^ c) * HashPrime;
        (int least, int most) = Blocks(kind);
        int span = most - least + 1;
        (int columns, int rows) = (least + (int)(hash % (ulong)span), least + (int)(hash / (ulong)span % (ulong)span));
        // A hamlet is at least two farmsteads (#11453): a single drawn block takes a second across.
        return kind == SettlementKind.Hamlet && columns * rows == 1 ? (1, 2) : (columns, rows);
    }

    /// <summary>A town's ground at its seat, on the grid sized for it (<see cref="Sized"/>), every block at the seat's height.</summary>
    internal static TownGround Stood(SettlementKind kind, string key, double x, double z, double facingX, double facingZ, double height)
    {
        (int columns, int rows) = Sized(kind, key);
        return new(x, z, facingX, facingZ, height) { Grid = Unlevelled(columns, rows, height) };
    }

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
        return Land(along) * (1 - Ease(0, ApronMetres, outside));
    }

    /// <summary>A side of a ground tile (m): a block's ground is <see cref="BlockMetres"/> / this tiles a side.</summary>
    internal const double SurfaceTileMetres = 2;

    /// <summary>The ground tiles a block's side holds.</summary>
    internal const int BlockTiles = (int)(BlockMetres / SurfaceTileMetres);

    /// <summary>
    /// What the grid's ground tiles are laid with (#11403), <c>[tileAlong * Rows * BlockTiles + tileAcross]</c> from the grid's
    /// landward, first-row corner; none where no plan laid them, and the whole grid is yard.
    /// </summary>
    internal TownSurface[]? Surfaces { get; init; }

    /// <summary>Where its plan's mills turn their wheels (#11487), in its frame; none without a mill.</summary>
    internal TownWheel[]? Wheels { get; init; }

    /// <summary>
    /// A wheel pit's bed lies this far under the water (m): below a wheel's lowest float, which dips into the town's water, and
    /// deeper than <see cref="WheelWaterMetres"/>, so a wheel turns wherever its mill was laid at the water.
    /// </summary>
    internal const double PitMetres = .8;

    /// <summary>A pit reaches this far each side of a wheel's axle along the frame (m): past the wheel's width and the pit's walls.</summary>
    internal const double PitHalfAlong = 1.4;

    /// <summary>A pit reaches this share of a wheel's radius each side of its axle across the frame, and eases back over <see cref="PitEaseMetres"/>.</summary>
    internal const double PitRadiusShare = .8, PitEaseMetres = 1.5;

    /// <summary>
    /// The ground at a point with its mills' wheel pits cut (#11487): under each wheel the bed is lowered to <see cref="PitMetres"/>
    /// below <paramref name="water"/>, eased back into the bed around it; ground already that deep, and ground with no water over it
    /// within the pit's depth, is left as it is.
    /// </summary>
    internal double Pit(double ground, double x, double z, double water)
    {
        if (Wheels is not TownWheel[] wheels || ground <= water - PitMetres || ground > water + PitMetres) return ground;
        (double along, double across) = Local(x, z);
        double cut = 0;
        foreach (TownWheel wheel in wheels)
        {
            double outside = Math.Max(Math.Abs(along - wheel.Along) - PitHalfAlong, Math.Abs(across - wheel.Across) - (wheel.Radius * PitRadiusShare));
            cut = Math.Max(cut, 1 - Ease(0, PitEaseMetres, outside));
        }

        return cut <= 0 ? ground : ground + ((water - PitMetres - ground) * cut);
    }

    /// <summary>What the ground at a point is laid with, if it is on the grid.</summary>
    internal TownSurface? SurfaceAt(double x, double z)
    {
        (double along, double across) = Local(x, z);
        if (Block(along, across) is null) return null;
        if (Surfaces is not TownSurface[] surfaces) return TownSurface.Earth;
        int across0 = Grid.Rows * BlockTiles;
        int tileAlong = Math.Clamp((int)((along - Landward) / SurfaceTileMetres), 0, (Grid.Columns * BlockTiles) - 1);
        int tileAcross = Math.Clamp((int)((across - Grid.AcrossMin) / SurfaceTileMetres), 0, across0 - 1);
        return surfaces[(tileAlong * across0) + tileAcross];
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
        double weight = Land(along) * (1 - Ease(0, ApronMetres, outside));
        if (weight <= 0) return ground;
        // At the pad's edge the nearest block's level, so the pad meets the apron without a step; a few metres out, the levels
        // blended between the blocks' centres, so a step between two blocks dies out past the wall's end rather than run on as a cliff.
        double target = NearestLevel(x, z);
        if (outside > 0) target += (Blended(along, across) - target) * Ease(0, StepFadeMetres, outside);
        return ground + ((target - ground) * weight);
    }

    /// <summary>How far past an inland pad's edges its apron is read for a step (m), and the step its edges are walked at (m).</summary>
    private const double ApronReadMetres = 4, ApronReadStep = 2;

    /// <summary>
    /// The steepest metre of an inland pad's apron (#11453): out from each of its edges, the <paramref name="natural"/> ground with the
    /// pad eased in (<see cref="Level(double, double, double)"/>), one metre at a time for the first few. Where it is more than
    /// <see cref="StepMetres"/> the pad meets a cliff it cannot ease into, and a farm stands somewhere else.
    /// </summary>
    internal double ApronStep(Func<double, double, double> natural)
    {
        TownGround ground = this;
        double Height(double along, double across)
        {
            (double x, double z) = ground.World(along, across);
            (x, z) = (Math.Round(x), Math.Round(z));
            return ground.Level(natural(x, z), x, z);
        }

        double worst = 0;
        void Out(double along, double across, double outAlong, double outAcross)
        {
            double last = Height(along, across);
            for (double t = 1; t <= ApronReadMetres; t++)
            {
                double here = Height(along + (outAlong * t), across + (outAcross * t));
                worst = Math.Max(worst, Math.Abs(here - last));
                last = here;
            }
        }

        for (double across = Grid.AcrossMin; across <= AcrossMax; across += ApronReadStep)
        {
            Out(Landward, across, -1, 0);
            Out(Waterfront, across, 1, 0);
        }

        for (double along = Landward; along <= Waterfront; along += ApronReadStep)
        {
            Out(along, Grid.AcrossMin, 0, -1);
            Out(along, AcrossMax, 0, 1);
        }

        return worst;
    }

    /// <summary>How much of the pad's hold the water side leaves at a point along the frame: none past the waterfront, all inland.</summary>
    private double Land(double along) => Inland ? 1 : 1 - Ease(Waterfront - ShoreFade, Waterfront + ShoreFade, along);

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
    /// outer row (the landward column, or a row at either side), down to <paramref name="least"/> columns of as many blocks (two for a
    /// town, one for a village, #11452). At its least columns only the waterfront's blocks are held to that span, as a grid of one
    /// column less was before: a town keeps a land column for its services (#11403), its landward blocks cut down into the slope to a
    /// step over their neighbours. A site whose waterfront is that steep even across its least rows is <see cref="TownFit.Steep"/>; a
    /// village's single block never is. An inland town (<see cref="Inland"/>) passes a water surface of negative infinity.
    /// <para>
    /// Given <paramref name="water"/>, a grid also drops its outer rows while water stands over a block's levelled pad (#11452): a
    /// stream across it, or an upstream bend of its own water; the drop that leaves the fewest such blocks goes first. A site with
    /// water over its least grid is <see cref="TownFit.Wet"/>.
    /// </para>
    /// </summary>
    internal static TownGround Levelled(TownGround ground, Func<double, double, double> natural, double waterSurface, int least = LeastBlocks,
        Func<double, double, double>? water = null)
    {
        double floor = Math.Ceiling(waterSurface + LeastOverWaterMetres);
        TownGrid drawn = ground.Grid;
        int columns = drawn.Columns, rows = drawn.Rows, first = 0;
        // Each block's own ground, read once on the grid as drawn, and the highest water standing anywhere on it.
        double[] means = new double[columns * rows], flooded = new double[columns * rows];
        for (int column = 0; column < columns; column++)
        for (int row = 0; row < rows; row++)
        {
            means[(column * rows) + row] = MeanUnder(ground, drawn, column, row, natural);
            flooded[(column * rows) + row] = water is null ? double.NegativeInfinity : WaterOver(ground, drawn, column, row, natural, water);
        }

        bool dropped = false;
        while (Excess(columns, rows, first) > SteepMetres || Wet(columns, rows, first) > 0)
        {
            // The landward column, the first row or the last: whichever leaves the fewest blocks under water, then the least spread;
            // the landward first on a tie.
            List<(int Columns, int Rows, int First, int Order)> options = [];
            if (columns > least) options.Add((columns - 1, rows, first, 0));
            if (rows > least) { options.Add((columns, rows - 1, first + 1, 1)); options.Add((columns, rows - 1, first, 2)); }
            if (options.Count == 0)
            {
                TownFit unfit = Excess(columns, rows, first) > SteepMetres ? TownFit.Steep : TownFit.Wet;
                return ground with { Grid = drawn with { Fit = unfit, Levels = Window(drawn.Columns, drawn.Rows, 0) } };
            }

            (columns, rows, first, _) = options.OrderBy(o => Wet(o.Columns, o.Rows, o.First)).ThenBy(o => Excess(o.Columns, o.Rows, o.First))
                .ThenBy(o => o.Order).First();
            dropped = true;
        }

        double[] levels = Lowered(columns, rows, first);
        TownGrid levelled = new(columns, rows, drawn.AcrossMin + (first * BlockMetres), levels, dropped ? TownFit.Dropped : TownFit.Level);
        return ground with { Grid = levelled };

        // The drawn grid's landward columns are the ones dropped, so a kept column keeps its index from the water side. Each kept
        // block stands on its own ground's mean, its town's pieces standing on their own block since #11403.
        double[] Window(int keptColumns, int keptRows, int firstRow)
        {
            double[] kept = new double[keptColumns * keptRows];
            int skip = drawn.Columns - keptColumns;
            for (int column = 0; column < keptColumns; column++)
            for (int row = 0; row < keptRows; row++)
                kept[(column * keptRows) + row] = Math.Max(floor, Math.Round(means[((column + skip) * drawn.Rows) + row + firstRow], MidpointRounding.AwayFromZero));
            return kept;
        }

        // A kept window's levels, a block more than a step over a neighbour lowered until none is.
        double[] Lowered(int keptColumns, int keptRows, int firstRow)
        {
            double[] kept = Window(keptColumns, keptRows, firstRow);
            for (bool lowered = true; lowered;)
            {
                lowered = false;
                for (int i = 0; i < kept.Length; i++)
                {
                    int column = i / keptRows, row = i % keptRows;
                    foreach (int j in (int[])[column + 1 < keptColumns ? i + keptRows : -1, row + 1 < keptRows ? i + 1 : -1])
                    {
                        if (j < 0 || Math.Abs(kept[i] - kept[j]) <= StepMetres) continue;
                        // Only ever down: the higher block comes down a metre, never below the floor every block already stands on.
                        kept[kept[i] > kept[j] ? i : j] -= StepMetres;
                        lowered = true;
                    }
                }
            }

            return kept;
        }

        // How many of a kept window's blocks have water standing over their levelled pad (#11452): a stream or an upstream bend
        // of the town's own water running across the grid.
        int Wet(int keptColumns, int keptRows, int firstRow)
        {
            if (water is null) return 0;
            double[] kept = Lowered(keptColumns, keptRows, firstRow);
            int skip = drawn.Columns - keptColumns, count = 0;
            for (int column = 0; column < keptColumns; column++)
            for (int row = 0; row < keptRows; row++)
                if (flooded[((column + skip) * drawn.Rows) + row + firstRow] > kept[(column * keptRows) + row]) count++;
            return count;
        }

        // How steep a grid's ground is: its blocks' own levels apart.
        double Spread(int keptColumns, int keptRows, int firstRow)
        {
            double[] kept = Window(keptColumns, keptRows, firstRow);
            return kept.Max() - kept.Min();
        }

        // How steep a grid's waterfront is: its blocks' own levels apart.
        double Waterside(int keptColumns, int keptRows, int firstRow)
        {
            ArraySegment<double> levels = new(Window(keptColumns, keptRows, firstRow), (keptColumns - 1) * keptRows, keptRows);
            return levels.Max() - levels.Min();
        }

        // What a grid must shed: all its spread while it has a column to drop, then its waterfront's.
        double Excess(int keptColumns, int keptRows, int firstRow) =>
            keptColumns > least ? Spread(keptColumns, keptRows, firstRow) : Waterside(keptColumns, keptRows, firstRow);
    }

    /// <summary>
    /// The highest water surface standing over the natural ground anywhere on one block of a grid (#11452), sampled at the centres
    /// of a <see cref="WetSampleMetres"/> lattice over it; negative infinity where it is dry. <paramref name="water"/> answers the
    /// surface at a point, which is water only where it stands over the ground there.
    /// </summary>
    private static double WaterOver(TownGround ground, TownGrid grid, int column, int row, Func<double, double, double> natural,
        Func<double, double, double> water)
    {
        double along0 = Waterfront - ((grid.Columns - column) * BlockMetres), across0 = grid.AcrossMin + (row * BlockMetres);
        int samples = (int)(BlockMetres / WetSampleMetres);
        double highest = double.NegativeInfinity;
        for (int i = 0; i < samples; i++)
        for (int k = 0; k < samples; k++)
        {
            (double x, double z) = ground.World(along0 + ((i + .5) * WetSampleMetres), across0 + ((k + .5) * WetSampleMetres));
            double surface = water(x, z);
            if (surface > natural(x, z)) highest = Math.Max(highest, surface);
        }

        return highest;
    }

    /// <summary>
    /// The water a mill's wheel would have along a levelled grid's waterfront (#11487, <see cref="WheelWater"/>): the depth of
    /// <paramref name="water"/> over <paramref name="natural"/> ground at the middle of each 2 m tile across each row,
    /// <see cref="WheelReachMetres"/> past the waterfront. None inland, nor past the rows a mask holds.
    /// </summary>
    internal static ulong MeasureWheelWater(TownGround ground, Func<double, double, double> natural, Func<double, double, double> water)
    {
        if (ground.Inland) return 0;
        ulong wet = 0;
        for (int row = 0; row < Math.Min(ground.Grid.Rows, 64 / BlockTiles); row++)
            for (int k = 0; k < BlockTiles; k++)
            {
                (double x, double z) = ground.World(Waterfront + WheelReachMetres, ground.Grid.AcrossMin + (row * BlockMetres) + ((k + .5) * SurfaceTileMetres));
                if (water(x, z) - natural(x, z) >= WheelWaterMetres) wet |= 1UL << ((row * BlockTiles) + k);
            }

        return wet;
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

    /// <summary>How far a point of the frame lies outside the grid on its land side (m); 0 on it or past its water edge. An inland town's
    /// every side is a land side.</summary>
    internal double Outside(double along, double across)
    {
        double landward = Math.Max(Landward - along, 0) + (Inland ? Math.Max(along - Waterfront, 0) : 0);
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
