namespace WorldSketch;

/// <summary>
/// A sea crossing between two sites, by way of any others: its path, length, sailing days each way, the longest stretch
/// out of reach of land, and what it passes through.
/// </summary>
internal sealed record Route(
    string Name, string From, string To, IReadOnlyList<string> Via, IReadOnlyList<int> Cells, double Km, double DaysOut,
    double DaysBack, double OpenKm, double BlackoutKm, double MaxChaos, double KmPerDay);

/// <summary>
/// Wandering's own layers on the sketch: the bad country's chaos (strong inland on chaos land, held back by open water
/// and by wards), the blackout bands over the ocean, and the sea crossings between named sites.
/// </summary>
internal sealed class WanderingLayers
{
    private const int MaxIterations = 1500;
    private const double Overrelaxation = 1.9;
    private const double Converged = 2e-6;
    private const double BlackoutNoiseKm = 900;
    private const double WindHelp = 0.35;
    private const int SnapCells = 8;
    // Farther from land than this, a ship is on open ocean: no coasting, no landfall, no shelter.
    private const double OpenWaterKm = 150;
    private const double BlackoutThreshold = 0.3;

    internal WanderingLayers(Grid grid, WorldDesign design, WorldLayout layout, ReliefGrid relief, Climate climate, Drainage drainage, Noise noise)
    {
        int n = grid.Count;
        bool[] land = relief.Land;
        bool[] sea = [.. land.Select(l => !l)];
        InlandKm = Distance(grid, sea, land);
        OffshoreKm = Distance(grid, land, sea);

        // Chaos sources: land inside a chaos outline, rising from its coast over InlandKm.
        Source = new float[n];
        List<LandFeature> chaotic = [.. layout.Land.Where(l => l.Chaos > 0)];
        Parallel.For(0, grid.Height, j =>
        {
            double lat = grid.Lat(j);
            for (int i = 0; i < grid.Width; i++)
            {
                int c = (j * grid.Width) + i;
                if (!land[c]) continue;
                double strength = 0;
                foreach (LandFeature feature in chaotic)
                {
                    if (feature.Chaos > strength && feature.Outline.Contains(lat, grid.Lon(i))) strength = feature.Chaos;
                }

                Source[c] = (float)(strength * Geo.Smoothstep(0, design.Chaos.InlandKm, InlandKm[c]));
            }
        });

        double landK = 1 / (design.Chaos.LandReachKm * design.Chaos.LandReachKm);
        double seaK = 1 / (design.Chaos.SeaReachKm * design.Chaos.SeaReachKm);
        double lakeK = 1 / (design.Chaos.LakeReachKm * design.Chaos.LakeReachKm);
        float[] k = new float[n];
        for (int c = 0; c < n; c++) k[c] = (float)(!land[c] ? seaK : drainage.LakeId[c] >= 0 ? lakeK : landK);
        float[] warded = (float[])k.Clone();
        double kmPerDegree = grid.KmPerDegree;
        Parallel.For(0, grid.Height, j =>
        {
            double lat = grid.Lat(j);
            for (int i = 0; i < grid.Width; i++)
            {
                int c = (j * grid.Width) + i;
                foreach (BandFeature ward in layout.Wards)
                {
                    (double km, _) = ward.Line.Nearest(lat, grid.Lon(i), kmPerDegree, ward.HalfWidthKm);
                    if (km < ward.HalfWidthKm) warded[c] += (float)(ward.Strength * seaK * (1 - (km / ward.HalfWidthKm)));
                }
            }
        });

        Chaos = Screened(grid, warded, Source, landK, out int iterations);
        ChaosIterations = iterations;
        Unwarded = layout.Wards.Count > 0 ? Screened(grid, k, Source, landK, out _) : Chaos;

        // Blackouts: over open water, fading toward the coasts, uneven like weather.
        Blackout = new float[n];
        Parallel.For(0, grid.Height, j =>
        {
            double lat = grid.Lat(j);
            for (int i = 0; i < grid.Width; i++)
            {
                int c = (j * grid.Width) + i;
                if (land[c]) continue;
                double best = 0;
                foreach (BandFeature band in layout.Blackouts)
                {
                    (double km, _) = band.Line.Nearest(lat, grid.Lon(i), kmPerDegree, band.HalfWidthKm);
                    if (km >= band.HalfWidthKm) continue;
                    double x = km / band.HalfWidthKm;
                    double coast = band.CoastFadeKm > 0 ? Geo.Smoothstep(0, band.CoastFadeKm, OffshoreKm[c]) : 1;
                    best = Math.Max(best, band.Strength * (1 - (x * x)) * coast);
                }

                if (best <= 0) continue;
                double weather = 0.65 + (0.35 * noise.Fbm01(lat, grid.Lon(i), BlackoutNoiseKm, 41.0));
                Blackout[c] = (float)(best * weather);
            }
        });

        foreach (DesignCrossing crossing in design.Crossings)
        {
            List<string> names = [crossing.From, .. crossing.Via, crossing.To];
            List<int> stops = [];
            foreach (string name in names)
            {
                SiteFeature? site = layout.Sites.FirstOrDefault(s => s.Name == name);
                int cell = site is null ? -1 : Snap(grid, land, grid.Nearest(site.Lat, site.Lon));
                if (cell < 0)
                {
                    Notes.Add(site is null
                        ? $"Crossing {crossing.Name}: no site named {name}."
                        : $"Crossing {crossing.Name}: {name} is more than {SnapCells} cells from the sea.");
                    break;
                }

                stops.Add(cell);
            }

            if (stops.Count < names.Count) continue;

            // Leg by leg: each joined to the next at its stop, and sailed back the other way for the return.
            List<int> outPath = [];
            double outKm = 0, outCost = 0, backCost = 0;
            bool joined = true;
            for (int leg = 1; leg < stops.Count && joined; leg++)
            {
                (List<int> legPath, double legKm, double legCost) = Sail(grid, land, climate, stops[leg - 1], stops[leg]);
                (_, _, double legBack) = Sail(grid, land, climate, stops[leg], stops[leg - 1]);
                joined = legPath.Count > 0;
                outPath.AddRange(outPath.Count > 0 ? legPath.Skip(1) : legPath);
                outKm += legKm;
                outCost += legCost;
                backCost += legBack;
            }

            if (!joined)
            {
                Notes.Add($"Crossing {crossing.Name}: no sea route joins {string.Join(", ", names)}.");
                continue;
            }

            double blackoutKm = 0, maxChaos = 0, openKm = 0, openRun = 0;
            for (int s = 1; s < outPath.Count; s++)
            {
                double step = StepKm(grid, outPath[s - 1], outPath[s]);
                if (Blackout[outPath[s]] > BlackoutThreshold) blackoutKm += step;
                maxChaos = Math.Max(maxChaos, Chaos[outPath[s]]);
                openRun = OffshoreKm[outPath[s]] > OpenWaterKm ? openRun + step : 0;
                openKm = Math.Max(openKm, openRun);
            }

            Routes.Add(new Route(crossing.Name, crossing.From, crossing.To, crossing.Via, outPath, outKm, outCost / crossing.KmPerDay,
                backCost / crossing.KmPerDay, openKm, blackoutKm, maxChaos, crossing.KmPerDay));
        }
    }

    /// <summary>The chaos field, 0 to 1, with the wards holding.</summary>
    internal float[] Chaos { get; }

    /// <summary>The chaos field as it would be with no wards at all (the same as <see cref="Chaos"/> when there are none).</summary>
    internal float[] Unwarded { get; }

    internal float[] Source { get; }

    internal float[] Blackout { get; }

    /// <summary>For land, the distance in km to open water.</summary>
    internal float[] InlandKm { get; }

    /// <summary>For the sea, the distance in km to land.</summary>
    internal float[] OffshoreKm { get; }

    internal int ChaosIterations { get; }

    internal List<Route> Routes { get; } = [];

    internal List<string> Notes { get; } = [];

    /// <summary>
    /// Solves ∇²c − k·c + k_land·s = 0 on the sphere by red-black over-relaxation: chaos spreads about 1/√k from its
    /// sources, so deep inland on a source c reaches s, and the sea's large k drains it within a short reach.
    /// </summary>
    private static float[] Screened(Grid grid, float[] k, float[] source, double sourceK, out int iterations)
    {
        int w = grid.Width, h = grid.Height;
        double dy = grid.CellNorthKm;
        double[] dx = new double[h], north = new double[h], south = new double[h];
        for (int j = 0; j < h; j++)
        {
            dx[j] = grid.CellEastKm(j);
            north[j] = j == 0 ? 0 : 0.5 * (grid.CellEastKm(j) + grid.CellEastKm(j - 1)) / dy;
            south[j] = j == h - 1 ? 0 : 0.5 * (grid.CellEastKm(j) + grid.CellEastKm(j + 1)) / dy;
        }

        float[] c = new float[grid.Count];
        iterations = 0;
        for (int it = 0; it < MaxIterations; it++)
        {
            double change = 0;
            object gate = new();
            for (int colour = 0; colour < 2; colour++)
            {
                Parallel.For(0, h, () => 0.0, (j, _, local) =>
                {
                    double side = dy / dx[j];
                    double area = dx[j] * dy;
                    for (int i = (j + colour) & 1; i < w; i += 2)
                    {
                        int at = (j * w) + i;
                        double sum = side * (c[(j * w) + ((i + w - 1) % w)] + c[(j * w) + ((i + 1) % w)]);
                        double diag = 2 * side;
                        if (j > 0)
                        {
                            sum += north[j] * c[at - w];
                            diag += north[j];
                        }

                        if (j < h - 1)
                        {
                            sum += south[j] * c[at + w];
                            diag += south[j];
                        }

                        double next = (sum + (sourceK * area * source[at])) / (diag + (k[at] * area));
                        double delta = Overrelaxation * (next - c[at]);
                        c[at] = (float)Math.Max(0, c[at] + delta);
                        local = Math.Max(local, Math.Abs(delta));
                    }

                    return local;
                }, local =>
                {
                    lock (gate) change = Math.Max(change, local);
                });
            }

            iterations = it + 1;
            if (change < Converged) break;
        }

        return c;
    }

    /// <summary>Distance in km from the seed cells over passable cells.</summary>
    private static float[] Distance(Grid grid, bool[] seeds, bool[] passable)
    {
        float[] d = new float[grid.Count];
        Array.Fill(d, float.PositiveInfinity);
        PriorityQueue<int, float> open = new();
        for (int c = 0; c < grid.Count; c++)
        {
            if (!seeds[c]) continue;
            d[c] = 0;
            open.Enqueue(c, 0);
        }

        Span<int> nb = stackalloc int[8];
        Span<double> km = stackalloc double[8];
        while (open.TryDequeue(out int c, out float dc))
        {
            if (dc > d[c]) continue;
            int count = grid.Neighbours(c, nb, km);
            for (int k = 0; k < count; k++)
            {
                int x = nb[k];
                if (!passable[x]) continue;
                float nd = dc + (float)km[k];
                if (nd >= d[x]) continue;
                d[x] = nd;
                open.Enqueue(x, nd);
            }
        }

        for (int c = 0; c < grid.Count; c++)
        {
            if (float.IsPositiveInfinity(d[c])) d[c] = 0;
        }

        return d;
    }

    private static int Snap(Grid grid, bool[] land, int cell)
    {
        if (!land[cell]) return cell;
        (int ci, int cj) = grid.Cell(cell);
        int best = -1;
        double bestD = double.MaxValue;
        for (int dj = -SnapCells; dj <= SnapCells; dj++)
        {
            int j = cj + dj;
            if (j < 0 || j >= grid.Height) continue;
            for (int di = -SnapCells; di <= SnapCells; di++)
            {
                int c = grid.Index(ci + di, j);
                if (land[c]) continue;
                double d = (di * di) + (dj * dj);
                if (d < bestD)
                {
                    bestD = d;
                    best = c;
                }
            }
        }

        return best;
    }

    /// <summary>The quickest sea path, a fair wind speeding a step and a foul one slowing it.</summary>
    private static (List<int> Path, double Km, double Cost) Sail(Grid grid, bool[] land, Climate climate, int from, int to)
    {
        double[] cost = new double[grid.Count];
        int[] previous = new int[grid.Count];
        Array.Fill(cost, double.PositiveInfinity);
        Array.Fill(previous, -1);
        PriorityQueue<int, double> open = new();
        cost[from] = 0;
        open.Enqueue(from, 0);
        Span<int> nb = stackalloc int[8];
        Span<double> km = stackalloc double[8];
        while (open.TryDequeue(out int c, out double cc))
        {
            if (c == to) break;
            if (cc > cost[c]) continue;
            (int ci, int cj) = grid.Cell(c);
            int count = grid.Neighbours(c, nb, km);
            for (int k = 0; k < count; k++)
            {
                int x = nb[k];
                if (land[x]) continue;
                (int xi, int xj) = grid.Cell(x);
                int di = xi - ci;
                if (di > 1) di -= grid.Width;
                if (di < -1) di += grid.Width;
                double east = di * grid.CellEastKm(cj), northKm = (cj - xj) * grid.CellNorthKm;
                double along = ((climate.WindEast[c] * east) + (climate.WindNorth[c] * northKm)) / km[k];
                double nc = cc + (km[k] / Math.Max(0.4, 1 + (WindHelp * along)));
                if (nc >= cost[x]) continue;
                cost[x] = nc;
                previous[x] = c;
                open.Enqueue(x, nc);
            }
        }

        if (double.IsPositiveInfinity(cost[to])) return ([], 0, 0);
        List<int> path = [];
        for (int c = to; c >= 0; c = previous[c]) path.Add(c);
        path.Reverse();
        double length = 0;
        for (int s = 1; s < path.Count; s++) length += StepKm(grid, path[s - 1], path[s]);
        return (path, length, cost[to]);
    }

    private static double StepKm(Grid grid, int a, int b)
    {
        (int ai, int aj) = grid.Cell(a);
        (int bi, int bj) = grid.Cell(b);
        int di = Math.Abs(ai - bi);
        if (di > grid.Width / 2) di = grid.Width - di;
        double east = di * 0.5 * (grid.CellEastKm(aj) + grid.CellEastKm(bj));
        double north = (aj - bj) * grid.CellNorthKm;
        return Math.Sqrt((east * east) + (north * north));
    }
}
