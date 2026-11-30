using CraftSurvive.Game.Modules.Terrain;
using CraftSurvive.Game.Modules.WorldGen;
using CraftSurvive.Game.Tests;

/// <summary>
/// Grid references (#11266), the debug tools' positions: region-tile squares numbered from the north-west, a decimal
/// position inside, the digit count its precision. The same cases as the CMS's (authoring/tools/cms/web/test/relief.test.mjs).
/// </summary>
internal static class GridReferenceChecks
{
    internal static void Run()
    {
        GridReference grid = GridReference.For(new TerrainConfiguration(19, MapScale.DefaultContinentalSize));
        // The CMS draws the default continent with 35 squares from (-286720, -286720): the product must agree.
        Check.That(grid.Squares == 35 && grid.Origin == -286_720, $"the continent has 35 squares from -286720 ({grid.Squares} from {grid.Origin})");

        double x = grid.Origin + (5 * GridReference.SquareMetres) + (0.1925 * GridReference.SquareMetres);
        double z = grid.Origin + (2 * GridReference.SquareMetres) + (0.3251 * GridReference.SquareMetres);
        Check.That(grid.Reference(x, z, 0) == "5,2" && grid.Reference(x, z, 1) == "5,2-1,3" && grid.Reference(x, z, 2) == "5,2-19,32"
            && grid.Reference(x, z, 3) == "5,2-192,325", "a reference names the square and, digit by digit, the cell inside it");
        Check.That(grid.Reference(grid.Origin + 1, grid.Origin + 70_000, 3) == "0,4-000,272", "inner digits keep their leading zeros");
        Check.That(grid.Reference(0, 0, 1) == "17,17-5,5", "the world's origin is the middle of the middle square");
        Check.That(grid.Reference(grid.Origin - 1, 0, 1) is null, "off the grid there is no reference");

        Check.That(grid.TryParse(" 5,2 - 192,325 ", out GridCell cell, out _) && cell == new GridCell(5, 2, 3, 192, 325), "a reference reads back");
        (double cx, double cz) = grid.Centre(cell);
        Check.That(grid.Reference(cx, cz, 3) == "5,2-192,325" && grid.Reference(cx, cz, 1) == "5,2-1,3", "a cell's centre is named by it and by every shorter reference");
        Check.That(grid.TryParse("17,17", out GridCell square, out _) && square == new GridCell(17, 17, 0, 0, 0), "a square alone reads back");
        Check.That(!grid.TryParse("35,2", out _, out _) && !grid.TryParse("5,2-19,325", out _, out _) && !grid.TryParse("x marks the spot", out _, out _),
            "a square past the grid, uneven digits and words are refused");
        Check.That(GridReference.CellMetres(2) == 163.84, "two digits name a 164 m cell");

        // A smaller world has fewer squares about the same origin rule.
        GridReference regional = new(4096 / 2.0);
        Check.That(regional.Squares == 1 && regional.Reference(0, 0, 0) == "0,0", "a world inside one region tile is one square");
    }
}
