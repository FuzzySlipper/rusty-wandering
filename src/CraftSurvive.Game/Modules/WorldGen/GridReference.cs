using System.Globalization;
using System.Text.RegularExpressions;
using CraftSurvive.Game.Modules.Terrain;

namespace CraftSurvive.Game.Modules.WorldGen;

/// <summary>A grid reference's cell: its square, and its position across the square in units of 10^-digits, east and south.</summary>
internal readonly record struct GridCell(int Column, int Row, int Digits, int East, int South);

/// <summary>
/// Grid references (#11266): the positions debug tools name, instead of world metres. Not shown to players.
/// The world is cut into squares, one region tile each (<see cref="MapRegions.TileSpacing"/>), numbered from 0 from the
/// west (column) and from the north (row): `5,2`. A place inside a square adds its position across it as a decimal
/// fraction, east then south, the number of digits giving the precision: `5,2-1,3` is a 1.6 km cell, `5,2-192,325` a 16 m
/// cell. A reference names the cell that holds the point (digits are cut, not rounded), so a shorter one is the cell around
/// a longer one. The CMS reads and writes the same references (authoring/tools/cms/web/src/atlas/gridRef.ts).
/// </summary>
internal sealed partial class GridReference
{
    internal const double SquareMetres = MapRegions.TileSpacing;
    /// <summary>The finest a reference goes: four digits, 1.6 m.</summary>
    internal const int MostDigits = 4;
    /// <summary>The precision debug readouts give: three digits, 16 m.</summary>
    internal const int ReadoutDigits = 3;

    /// <summary>The squares about a world of this radius: the region tiles it touches, so 35 a side on the 551 km continent.</summary>
    internal GridReference(double radius)
    {
        int half = MapRegions.TileAt(radius, 0).X;
        Squares = (2 * half) + 1;
        Origin = -(half + 0.5) * SquareMetres;
    }

    internal static GridReference For(TerrainConfiguration configuration) => new(configuration.Size / 2.0);

    /// <summary>Squares a side.</summary>
    internal int Squares { get; }

    /// <summary>The north-west corner of square 0,0, in world metres.</summary>
    internal double Origin { get; }

    /// <summary>The cell's side at a number of digits, in metres.</summary>
    internal static double CellMetres(int digits) => SquareMetres / Math.Pow(10, digits);

    /// <summary>The cell holding a world point at a number of digits, or null off the grid.</summary>
    internal GridCell? CellAt(double x, double z, int digits)
    {
        if (digits is < 0 or > MostDigits) throw new ArgumentOutOfRangeException(nameof(digits));
        double across = (x - Origin) / SquareMetres, down = (z - Origin) / SquareMetres;
        int column = (int)Math.Floor(across), row = (int)Math.Floor(down);
        if (column < 0 || row < 0 || column >= Squares || row >= Squares) return null;
        double scale = Math.Pow(10, digits);
        return new GridCell(column, row, digits, (int)Math.Floor((across - column) * scale), (int)Math.Floor((down - row) * scale));
    }

    /// <summary>A world point's reference, `5,2` or `5,2-192,325`, or null off the grid.</summary>
    internal string? Reference(double x, double z, int digits) => CellAt(x, z, digits) is GridCell cell ? Format(cell) : null;

    internal static string Format(GridCell cell)
    {
        string square = string.Create(CultureInfo.InvariantCulture, $"{cell.Column},{cell.Row}");
        if (cell.Digits == 0) return square;
        string format = new('0', cell.Digits);
        return $"{square}-{cell.East.ToString(format, CultureInfo.InvariantCulture)},{cell.South.ToString(format, CultureInfo.InvariantCulture)}";
    }

    /// <summary>A reference read back to its cell, or why it is not one. Both halves after the square need as many digits.</summary>
    internal bool TryParse(string text, out GridCell cell, out string error)
    {
        cell = default;
        Match match = ReferencePattern().Match(text ?? "");
        if (!match.Success)
        {
            error = "a reference is column,row then optionally -east,south digits: 5,2 or 5,2-192,325";
            return false;
        }

        int column = int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture), row = int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture);
        if (column >= Squares || row >= Squares)
        {
            error = string.Create(CultureInfo.InvariantCulture, $"squares run 0 to {Squares - 1}");
            return false;
        }

        if (!match.Groups[3].Success)
        {
            cell = new GridCell(column, row, 0, 0, 0);
            error = "";
            return true;
        }

        string east = match.Groups[3].Value, south = match.Groups[4].Value;
        if (east.Length != south.Length)
        {
            error = "both parts after the square need as many digits: 192,325 or 19,32";
            return false;
        }

        cell = new GridCell(column, row, east.Length, int.Parse(east, CultureInfo.InvariantCulture), int.Parse(south, CultureInfo.InvariantCulture));
        error = "";
        return true;
    }

    /// <summary>A cell's centre in world metres.</summary>
    internal (double X, double Z) Centre(GridCell cell)
    {
        double scale = Math.Pow(10, cell.Digits);
        return (Origin + ((cell.Column + ((cell.East + 0.5) / scale)) * SquareMetres), Origin + ((cell.Row + ((cell.South + 0.5) / scale)) * SquareMetres));
    }

    [GeneratedRegex(@"^\s*(\d{1,2})\s*,\s*(\d{1,2})\s*(?:[-/: ]\s*(\d{1,4})\s*,\s*(\d{1,4}))?\s*$")]
    private static partial Regex ReferencePattern();
}
