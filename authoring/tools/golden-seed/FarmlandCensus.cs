using System.Globalization;
using CraftSurvive.Game.Modules.WorldGen;
using RustyWorlds.Land;

namespace GoldenSeed;

/// <summary>
/// The farmland's census (#11428): which settlements farm and which don't by kind, each kind's hinterland area by band, how much of
/// the land within reach is too poor to farm, and the settlements left with little or no farmland. It can draw the whole continent
/// and a close view about one settlement, each band in its own colour over the land.
/// </summary>
internal static class FarmlandCensus
{
    private const int Pixels = 1100, ClosePixels = 900;

    /// <summary>A farmed settlement with less farmed land than this (km²) is named as short of it.</summary>
    private const double ShortSquareKilometres = 1;

    /// <summary>The close view's half-side (m) when none is given.</summary>
    private const double CloseHalfMetres = 7000;

    /// <param name="picture">A PPM to draw the continent's farmland to; null draws none.</param>
    /// <param name="around">A settlement's name or key to draw a close view about; null draws none.</param>
    internal static int Run(WorldMap map, Action<string> log, string? picture, string? around, string? closePicture, double half)
    {
        ulong seed = map.Configuration.Seed;
        System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();
        Settlement[] places = [.. SettledLand.All(map)];
        double settleMs = clock.Elapsed.TotalMilliseconds;
        clock.Restart();
        if (Farmland.For(map) is not Farmland farmland)
        {
            log($"farmland: seed {seed}: the design asks for no farmland");
            return 1;
        }

        double layMs = clock.Elapsed.TotalMilliseconds;
        MapGrid grid = farmland.Grid;
        double nodeKm2 = grid.Spacing * grid.Spacing / 1e6;
        int[,] tally = farmland.Tally();
        log(FormattableString.Invariant($"farmland: seed {seed}: {farmland.Hinterlands.Count} hinterlands of {places.Length} settlements, {farmland.Cells.Count} lattice nodes within reach; laid in {layMs / 1000:F1} s (settled land {settleMs / 1000:F1} s)"));

        double Km2(int nodes) => nodes * nodeKm2;
        double Farmed(int h) => Km2(tally[h, (int)FarmBand.Close] + tally[h, (int)FarmBand.Infield] + tally[h, (int)FarmBand.Outfield]);
        foreach (SettlementKind kind in SettledLand.Order.Append(SettlementKind.Hold))
        {
            Settlement[] ofKind = [.. places.Where(p => p.Kind == kind)];
            if (ofKind.Length == 0) continue;
            Hinterland[] held = [.. farmland.Hinterlands.Where(h => h.Settlement.Kind == kind)];
            string bands = "";
            if (held.Length > 0)
            {
                string Spread(Func<Hinterland, double> of)
                {
                    double[] values = [.. held.Select(of).Order()];
                    return FormattableString.Invariant($"{values[0]:F1}-{values[^1]:F1} (median {values[values.Length / 2]:F1})");
                }

                bands = $"; km² infield {Spread(h => Km2(tally[h.Index, (int)FarmBand.Infield]))}, outfield {Spread(h => Km2(tally[h.Index, (int)FarmBand.Outfield]))}, "
                    + $"scrub {Spread(h => Km2(tally[h.Index, (int)FarmBand.Scrub]))}; outfield reach {Spread(h => h.OutfieldMetres / 1000)} km";
            }

            log(FormattableString.Invariant($"  {kind}: {held.Length} of {ofKind.Length} farm{bands}"));
        }

        // How the land within reach divides: farmed by band, scrub, and too poor (or wet) to farm.
        int[] bandNodes = new int[Enum.GetValues<FarmBand>().Length];
        int poor = 0, floodplain = 0;
        foreach ((int node, FarmCell cell) in farmland.Cells)
        {
            FarmBand band = farmland.BandAt(node);
            bandNodes[(int)band]++;
            if (band == FarmBand.None && cell.Quality < farmland.Design.LeastQuality)
            {
                poor++;
                if (MapRegions.For(map).Drainage.Network.OnFloodPlain(node)) floodplain++;
            }
        }

        log(FormattableString.Invariant($"  land within reach: {Km2(bandNodes[(int)FarmBand.Close]):F0} km² close, {Km2(bandNodes[(int)FarmBand.Infield]):F0} infield, {Km2(bandNodes[(int)FarmBand.Outfield]):F0} outfield, {Km2(bandNodes[(int)FarmBand.Scrub]):F0} scrub; {Km2(poor):F0} km² too poor to farm ({Km2(floodplain):F0} of it floodplain)"));
        Hinterland[] shortOf = [.. farmland.Hinterlands.Where(h => Farmed(h.Index) < ShortSquareKilometres)];
        log(FormattableString.Invariant($"  short of farmland (under {ShortSquareKilometres:F0} km² farmed): {shortOf.Length}")
            + (shortOf.Length == 0 ? "" : ": " + string.Join(", ", shortOf.Select(h => FormattableString.Invariant($"{h.Settlement.Kind} {h.Settlement.Name} {Farmed(h.Index):F2}")))));
        foreach (Hinterland h in farmland.Hinterlands.Where(h => h.Settlement.Kind is not SettlementKind.Farmstead))
            log(FormattableString.Invariant($"    {h.Settlement.Kind} {h.Settlement.Name} at ({h.Settlement.X:F0}, {h.Settlement.Z:F0}): reach {h.InfieldMetres / 1000:F1}/{h.OutfieldMetres / 1000:F1} km, farmed {Farmed(h.Index):F1} km² (infield {Km2(tally[h.Index, (int)FarmBand.Infield]):F1}, outfield {Km2(tally[h.Index, (int)FarmBand.Outfield]):F1}), scrub {Km2(tally[h.Index, (int)FarmBand.Scrub]):F1}"));

        if (picture is not null) Draw(map, farmland, places, -map.Radius, -map.Radius, 2 * map.Radius, Pixels, picture);
        if (around is not null)
        {
            Settlement centre = places.FirstOrDefault(p => p.Name == around || p.Key == around) ?? throw new ArgumentException($"No settlement is named {around}.");
            Draw(map, farmland, places, centre.X - half, centre.Z - half, 2 * half, ClosePixels, closePicture ?? $"farmland-{centre.Name.Replace(' ', '-')}.ppm");
            log(FormattableString.Invariant($"  close view about {centre.Kind} {centre.Name} at ({centre.X:F0}, {centre.Z:F0}), {2 * half / 1000:F1} km across"));
        }

        return 0;
    }

    internal static double DefaultHalf => CloseHalfMetres;

    /// <summary>The band colours: close gardens, infield, outfield, scrub.</summary>
    internal static (byte R, byte G, byte B) Colour(FarmBand band) => band switch
    {
        FarmBand.Close => (232, 200, 80),
        FarmBand.Infield => (214, 150, 52),
        FarmBand.Outfield => (196, 186, 92),
        FarmBand.Scrub => (120, 132, 70),
        _ => (0, 0, 0),
    };

    /// <summary>A square of the world (west and north edge, side in m) at a given number of pixels a side: the land greyed by height under a hillshade, each band tinted over it, rivers, trails and every place.</summary>
    private static void Draw(WorldMap map, Farmland farmland, IReadOnlyList<Settlement> places, double west, double north, double side, int pixels, string path)
    {
        MapDrainage drainage = MapRegions.For(map).Drainage;
        MapGrid grid = drainage.Grid;
        double cell = side / pixels;
        byte[] rgb = new byte[pixels * pixels * 3];
        Parallel.For(0, pixels, row =>
        {
            for (int col = 0; col < pixels; col++)
            {
                double x = west + ((col + 0.5) * cell), z = north + ((row + 0.5) * cell);
                double e = drainage.GroundAt(x, z);
                int o = ((row * pixels) + col) * 3;
                if (e < GenerationConstants.WaterLevel) { (rgb[o], rgb[o + 1], rgb[o + 2]) = (20, 30, 70); continue; }
                // A hillshade from the north-west, so the bands read against the land they follow.
                double dx = drainage.GroundAt(x + cell, z) - drainage.GroundAt(x - cell, z), dz = drainage.GroundAt(x, z + cell) - drainage.GroundAt(x, z - cell);
                double light = Math.Clamp(0.8 + ((dx + dz) / (4 * Math.Max(cell, grid.Spacing / 2)) * -1.5), 0.45, 1.15);
                double g = Math.Clamp(70 + (e / 25), 70, 190) * light;
                (FarmBand band, _) = farmland.At(x, z);
                (double r, double gg, double b) = (g, g, g);
                if (band != FarmBand.None)
                {
                    (byte cr, byte cg, byte cb) = Colour(band);
                    (r, gg, b) = (cr * light, cg * light, cb * light);
                }

                (rgb[o], rgb[o + 1], rgb[o + 2]) = ((byte)Math.Clamp(r, 0, 255), (byte)Math.Clamp(gg, 0, 255), (byte)Math.Clamp(b, 0, 255));
            }
        });

        void Plot(double x, double z, (byte R, byte G, byte B) colour, int size)
        {
            int col = (int)((x - west) / cell), row = (int)((z - north) / cell);
            for (int dz = -size + 1; dz < size; dz++)
            for (int dx = -size + 1; dx < size; dx++)
            {
                int c = col + dx, w = row + dz;
                if (c < 0 || w < 0 || c >= pixels || w >= pixels) continue;
                int o = ((w * pixels) + c) * 3;
                (rgb[o], rgb[o + 1], rgb[o + 2]) = colour;
            }
        }

        // Rivers and trails along their lattice edges, a dot every couple of pixels.
        void Edge(double ax, double az, double bx, double bz, (byte, byte, byte) colour, int size)
        {
            int steps = Math.Max(1, (int)(Math.Sqrt(((bx - ax) * (bx - ax)) + ((bz - az) * (bz - az))) / cell));
            for (int t = 0; t <= steps; t++) Plot(ax + ((bx - ax) * t / steps), az + ((bz - az) * t / steps), colour, size);
        }

        int riverSize = cell < grid.Spacing / 4 ? 2 : 1;
        foreach (Reach reach in drainage.Network.Reaches)
        {
            if (reach.Flow < RiverShaping.Waterways.CanoeFlow) continue;
            for (int i = 1; i < reach.Nodes.Length; i++)
                Edge(grid.X(reach.Nodes[i - 1]), grid.Z(reach.Nodes[i - 1]), grid.X(reach.Nodes[i]), grid.Z(reach.Nodes[i]), (50, 90, 170), riverSize);
        }

        if (SettledLand.Trails(map) is TrailNetwork trails)
            foreach ((int a, int b, int _) in trails.Steps)
                Edge(grid.X(a), grid.Z(a), grid.X(b), grid.Z(b), (110, 60, 30), 1);

        int scale = cell < grid.Spacing / 4 ? 2 : 1;
        foreach (Settlement place in places.OrderByDescending(p => SettledLand.Rank(p.Kind)))
        {
            (int r, int g, int b, int size) = place.Kind switch
            {
                SettlementKind.Port => (255, 255, 255, 6),
                SettlementKind.Town => (230, 40, 40, 5),
                SettlementKind.Hold => (40, 220, 230, 5),
                SettlementKind.Village => (250, 120, 30, 4),
                SettlementKind.Hamlet => (250, 230, 60, 3),
                SettlementKind.Farmstead => (120, 60, 20, 2),
                _ => (230, 60, 230, 4),
            };
            Plot(place.X, place.Z, (0, 0, 0), (size * scale) + 1);
            Plot(place.X, place.Z, ((byte)r, (byte)g, (byte)b), size * scale);
        }

        using FileStream file = File.Create(path);
        file.Write(System.Text.Encoding.ASCII.GetBytes($"P6\n{pixels} {pixels}\n255\n"));
        file.Write(rgb);
    }
}
