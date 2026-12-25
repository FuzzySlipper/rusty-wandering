namespace CraftSurvive.Game.Modules.WorldGen;

/// <summary>How a town's grid came to fit its ground (#11402), for the census.</summary>
internal enum TownFit
{
    /// <summary>Not levelled: one level for every block, the seat's quay height (a town not yet measured).</summary>
    Unlevelled,

    /// <summary>Every block on its own ground's level, the grid as drawn.</summary>
    Level,

    /// <summary>Rows were dropped from the grid, its steepest edge first, until its blocks stood within the steep limit.</summary>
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
/// Plain layout data and frame geometry for a town's ground (#9895, #11402): a seat beside its water, its facing, its 32 m block
/// grid and footprint bounds. Walked pad levelling, terrain shaping, wheel-water measurement, and wheel-pit cutting live in
/// Layer 3 (<c>Walked/TownGround.cs</c>).
/// </summary>
internal readonly partial record struct TownGround(double X, double Z, double FacingX, double FacingZ, double Height)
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

    /// <summary>The most two neighbouring blocks differ (m).</summary>
    internal const double StepMetres = 1;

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

    /// <summary>
    /// Where along its waterfront a mill's wheel would have water (#11487), measured on the walked geography when the ground is
    /// levelled: bit <c>row * BlockTiles + tile</c> is set where the water past the waterfront at the middle of that 2 m tile across
    /// the row is deep enough. None inland, or before it is measured.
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

    /// <summary>How far a point of the frame lies outside the grid on its land side (m); 0 on it or past its water edge. An inland town's
    /// every side is a land side.</summary>
    internal double Outside(double along, double across)
    {
        double landward = Math.Max(Landward - along, 0) + (Inland ? Math.Max(along - Waterfront, 0) : 0);
        double side = Math.Max(Math.Max(Grid.AcrossMin - across, across - AcrossMax), 0);
        return Math.Sqrt((landward * landward) + (side * side));
    }

    /// <summary>How much of the pad's hold the water side leaves at a point along the frame: none past the waterfront, all inland.</summary>
    private double Land(double along) => Inland ? 1 : 1 - Ease(Waterfront - ShoreFade, Waterfront + ShoreFade, along);

    private static double Square(double value) => value * value;

    private static double Ease(double start, double end, double value)
    {
        double t = Math.Clamp((value - start) / (end - start), 0, 1);
        return t * t * (3 - (2 * t));
    }
}
