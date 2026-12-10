namespace WorldSketch;

/// <summary>
/// The detailed globe (<c>--detail</c>): the sketch's land on a finer grid, worn by rivers. The coasts are the relief
/// model's own at the finer cells, the design's closed basins stay sinks, and the land is the steady state of uplift
/// against stream-power erosion (each cell stands above the cell it drains to by its steepness times its drainage area
/// to the power -<see cref="AreaExponent"/>), with the steepness fitted until the land, smoothed over
/// <see cref="FitKm"/>, stands as high as the design. Belts, peaks and plateaus keep their place and height at that
/// scale; ridges, valleys and river networks are the erosion's own. Under the sea the relief model is unchanged.
/// </summary>
internal sealed class DetailedRelief
{
    private const double AreaExponent = 0.45;
    private const double FitKm = 90;
    // Freedom widens the span the land is fitted over and makes the rock wear more unevenly.
    private const double FreeFitKm = 260;
    private const double FreeHardness = 0.45;
    // Smudged (freedom past 1), the fit loosens further, so erosion shapes the ranges rather than tracing them.
    private const double SmudgeFitKm = 350;
    private const double SmudgeHardness = 0.3;
    internal const int Passes = 24;
    private const double FitPower = 0.7;
    private const double MaxFitStep = 3;
    private const double MinSteepness = 0.05;
    private const double MaxSteepness = 5000;
    private const double StartSteepness = 60;
    // Rock that wears unevenly, so ridges and valleys do not follow the grid.
    private const double HardnessWavelengthKm = 160;
    private const double Hardness = 0.45;
    // The first drainage follows a rough surface, so the river networks branch rather than run side by side.
    private const double RoughMetres = 120;
    private const double RoughShare = 0.25;
    private const double RoughWavelengthKm = 90;
    // Summits a little over the design's highest ground; heights above the lower share are pressed down to fit.
    private const double SummitAllowance = 1.05;
    private const double PressFrom = 0.6;
    // A lake is near flat between its shores.
    private const double LakeSteepness = 0.02;
    private const double LowestLand = 2;
    private const double SecondsPerYear = 3.156e7;
    private const double MmKm2PerYearToM3s = 1e-3 * 1e6 / SecondsPerYear;
    private const double SummitSpacingKm = 500;
    private const int SummitsListed = 10;

    /// <summary>The rivers the detailed pictures draw and count.</summary>
    internal const double RiverMinM3s = 150;
    internal const double RiverMinBasinKm2 = 4000;

    private static readonly int[] StepI = [-1, 0, 1, -1, 1, -1, 0, 1];
    private static readonly int[] StepJ = [-1, -1, -1, 0, 0, 1, 1, 1];

    private readonly double[] eastKm;
    private readonly double[] diagonalKm;

    internal DetailedRelief(Sketch s, int width)
    {
        Grid coarse = s.Grid;
        Grid grid = new(width - (width % 2), s.Design.RadiusKm);
        Grid = grid;
        int n = grid.Count;
        eastKm = new double[grid.Height];
        diagonalKm = new double[grid.Height];
        for (int j = 0; j < grid.Height; j++)
        {
            eastKm[j] = grid.CellEastKm(j);
            diagonalKm[j] = Math.Sqrt((eastKm[j] * eastKm[j]) + (grid.CellNorthKm * grid.CellNorthKm));
        }

        Land = new bool[n];
        Height = new float[n];
        float[] target = new float[n];
        float[] steep = new float[n];
        Sink = new bool[n];
        Lake = new bool[n];
        float[] openLake = new float[coarse.Count], closed = new float[coarse.Count];
        for (int c = 0; c < coarse.Count; c++)
        {
            if (s.Drainage.ClosedBasin[c]) closed[c] = 1;
            int id = s.Drainage.LakeId[c];
            if (id >= 0 && !s.Drainage.Lakes[id].Closed) openLake[c] = 1;
        }

        Noise noise = new(s.Seed + 101, s.Design.RadiusKm);
        double freedom = Math.Min(s.Model.Freedom, 1);
        double smudge = Math.Clamp(s.Model.Freedom - 1, 0, 1);
        FitSpanKm = FitKm + (FreeFitKm * freedom) + (SmudgeFitKm * smudge);
        double hardnessReach = Hardness + (FreeHardness * freedom) + (SmudgeHardness * smudge);
        // Where the land is held to the design (the peninsula, about each site), it is fitted and worn as at freedom 0.
        float[] hold = new float[n];

        Parallel.For(0, grid.Height, j =>
        {
            double lat = grid.Lat(j);
            for (int i = 0; i < grid.Width; i++)
            {
                double lon = grid.Lon(i);
                int c = (j * grid.Width) + i;
                Ground g = s.Model.Sample(lat, lon);
                Land[c] = g.Land;
                target[c] = (float)(g.Land ? Math.Max(LowestLand, g.Elevation) : g.Elevation);
                if (!g.Land)
                {
                    Height[c] = (float)g.Elevation;
                    continue;
                }

                (double fi, double fj) = coarse.Fraction(lat, lon);
                Sink[c] = coarse.Sample(closed, fi, fj) > 0.5;
                Lake[c] = !Sink[c] && coarse.Sample(openLake, fi, fj) > 0.5;
                double held = s.Model.HoldAt(lat, lon);
                hold[c] = (float)held;
                double reach = Geo.Lerp(hardnessReach, Hardness, held);
                double hardness = Math.Exp(reach * (noise.Fbm(lat, lon, HardnessWavelengthKm, 7.7) + ((1 - held) * freedom * 0.5 * noise.Fbm(lat, lon, HardnessWavelengthKm * 3, 9.1, 3))));
                steep[c] = (float)(StartSteepness * hardness * (Lake[c] ? LakeSteepness : 1));
                Height[c] = Sink[c]
                    ? (float)Math.Max(LowestLand, coarse.Sample(s.Relief.Elevation, fi, fj))
                    : target[c] + (float)((RoughMetres + (RoughShare * target[c])) * noise.Fbm(lat, lon, RoughWavelengthKm, 3.3, 6));
            }
        });

        float[] hardnessOnly = (float[])steep.Clone();
        Receiver = Flood();
        int[] order = [];
        float[] area = new float[n];
        float[] smoothTarget = Smooth(target, FitSpanKm);
        bool held = FitSpanKm > FitKm && hold.Any(h => h > 0);
        float[]? heldTarget = held ? Smooth(target, FitKm) : null;
        for (int pass = 0; pass < Passes; pass++)
        {
            order = Ordered(Receiver);
            Accumulate(order, Receiver, c => (float)grid.AreaKm2(c / grid.Width), area);
            Lift(order, steep, area);
            float[] smooth = Smooth(Height, FitSpanKm);
            float[]? heldSmooth = held ? Smooth(Height, FitKm) : null;
            double moved = 0;
            int counted = 0;
            for (int c = 0; c < n; c++)
            {
                if (!Land[c] || Sink[c] || Lake[c]) continue;
                double ratio = Math.Max(LowestLand, smoothTarget[c]) / Math.Max(LowestLand, smooth[c]);
                if (heldSmooth is not null && hold[c] > 0)
                {
                    // Held land is fitted over the narrow span: blend the two fits' ratios by how firmly it is held.
                    double heldRatio = Math.Max(LowestLand, heldTarget![c]) / Math.Max(LowestLand, heldSmooth[c]);
                    ratio = Math.Exp(Geo.Lerp(Math.Log(ratio), Math.Log(heldRatio), hold[c]));
                }

                double step = Math.Clamp(Math.Pow(ratio, FitPower), 1 / MaxFitStep, MaxFitStep);
                double limit = hardnessOnly[c] / StartSteepness;
                steep[c] = (float)Math.Clamp(steep[c] * step, MinSteepness * limit, MaxSteepness * limit);
                moved += Math.Abs(Math.Log(ratio));
                counted++;
            }

            Fit = counted > 0 ? Math.Exp(moved / counted) - 1 : 0;
            if (pass < Passes - 1) Receiver = Steepest();
        }

        Lift(order, steep, area);
        Press(s.Relief);
        DrainOrder = order;
        BasinKm2 = area;

        // Rivers: the rain left after evaporation, from the sketch's climate, gathered down the finer drainage.
        Discharge = new float[n];
        Accumulate(order, Receiver, c =>
        {
            (int i, int j) = grid.Cell(c);
            (double fi, double fj) = coarse.Fraction(grid.Lat(j), grid.Lon(i));
            double p = coarse.Sample(s.Climate.Rain, fi, fj), pet = coarse.Sample(s.Climate.Evaporation, fi, fj);
            double own = Lake[c] || Sink[c] ? p - pet : p - Drainage.Budyko(p, pet);
            return (float)(Math.Max(0, own) * grid.AreaKm2(j) * MmKm2PerYearToM3s);
        }, Discharge);
    }

    internal Grid Grid { get; }

    /// <summary>The span the land's height is fitted to the design over, km.</summary>
    internal double FitSpanKm { get; }

    internal bool[] Land { get; }

    /// <summary>Height in metres: the worn land, and the relief model's sea floor.</summary>
    internal float[] Height { get; }

    /// <summary>The design's closed basins (salt lakes and pans): rivers end there.</summary>
    internal bool[] Sink { get; }

    internal bool[] Lake { get; }

    /// <summary>The cell each land cell drains to: a land cell, a sea cell, or -1 in a closed basin.</summary>
    internal int[] Receiver { get; private set; }

    internal float[] Discharge { get; }

    internal float[] BasinKm2 { get; }

    /// <summary>The land's mean departure from the design's height, smoothed, on the last fitting pass (0.1 is 10%).</summary>
    internal double Fit { get; private set; }

    /// <summary>Land cells, each after the cell it drains to.</summary>
    internal int[] DrainOrder { get; }

    /// <summary>Bilinear height at a point; on land, never below the lowest land.</summary>
    internal double HeightAt(double lat, double lon, bool land)
    {
        (double fi, double fj) = Grid.Fraction(lat, lon);
        fj = Math.Clamp(fj, 0, Grid.Height - 1);
        int i0 = (int)Math.Floor(fi), j0 = Math.Min((int)Math.Floor(fj), Grid.Height - 2);
        double ti = fi - i0, tj = fj - j0;
        double sum = 0, weight = 0;
        for (int dj = 0; dj <= 1; dj++)
        {
            for (int di = 0; di <= 1; di++)
            {
                int c = Grid.Index(i0 + di, j0 + dj);
                if (Land[c] != land) continue;
                double w = (di == 0 ? 1 - ti : ti) * (dj == 0 ? 1 - tj : tj);
                sum += Height[c] * w;
                weight += w;
            }
        }

        if (weight <= 0) return land ? LowestLand : -40;
        double h = sum / weight;
        return land ? Math.Max(LowestLand, h) : Math.Min(-1, h);
    }

    /// <summary>The detailed globe's numbers: its grid, how close it stands to the design, its summits and rivers.</summary>
    internal string Summary(Sketch s, double seconds)
    {
        System.Text.StringBuilder text = new();
        text.AppendLine($"Detailed globe: grid {Grid.Width}×{Grid.Height} ({Grid.CellNorthKm:0.0} km a cell north-south), {Passes} passes, {seconds:0.0} s; the land stands within {Fit * 100:0}% of the design's height on average over {FitSpanKm:0} km (freedom {s.Model.Freedom:0.##})");
        List<(int Cell, double Height)> summits = [];
        for (int c = 0; c < Grid.Count; c++)
        {
            if (Land[c] && !Sink[c]) summits.Add((c, Height[c]));
        }

        text.AppendLine("  Summits (at least 500 km apart):");
        List<(double Lat, double Lon)> kept = [];
        foreach ((int c, double h) in summits.OrderByDescending(x => x.Height))
        {
            (int i, int j) = Grid.Cell(c);
            double lat = Grid.Lat(j), lon = Grid.Lon(i);
            if (kept.Any(k => Geo.GreatCircleKm(k.Lat, k.Lon, lat, lon, Grid.RadiusKm) < SummitSpacingKm)) continue;
            kept.Add((lat, lon));
            text.AppendLine($"    {h,6:0} m at {Geo.LatLon(lat, lon)}{Named(s, lat, lon)}");
            if (kept.Count >= SummitsListed) break;
        }

        List<int> mouths = [];
        int rivers = 0;
        for (int c = 0; c < Grid.Count; c++)
        {
            if (!Land[c] || Receiver[c] < 0 || Land[Receiver[c]]) continue;
            mouths.Add(c);
            if (Discharge[c] >= RiverMinM3s && BasinKm2[c] >= RiverMinBasinKm2) rivers++;
        }

        text.AppendLine($"  Rivers reaching the sea with over {RiverMinM3s:0} m³/s from over {RiverMinBasinKm2:0} km²: {rivers}. The largest mouths:");
        foreach (int c in mouths.OrderByDescending(c => Discharge[c]).Take(SummitsListed))
        {
            (int i, int j) = Grid.Cell(c);
            text.AppendLine($"    {Discharge[c],8:0} m³/s from {BasinKm2[c] / 1000,6:0}k km² at {Geo.LatLon(Grid.Lat(j), Grid.Lon(i))}{Named(s, Grid.Lat(j), Grid.Lon(i))}");
        }

        return text.ToString();
    }

    private static string Named(Sketch s, double lat, double lon)
    {
        int owner = s.Relief.Owner[s.Grid.Nearest(lat, lon)];
        return owner >= 0 && owner < s.Layout.Land.Count ? $" ({s.Layout.Land[owner].Name})" : "";
    }

    /// <summary>
    /// Fitting the land's smoothed height lets the summits stand above the design's crests; heights over
    /// <see cref="PressFrom"/> of the design's highest ground are pressed so the highest summit stands
    /// <see cref="SummitAllowance"/> times it. The same curve everywhere, so every cell stays above the one it drains to.
    /// </summary>
    private void Press(ReliefGrid relief)
    {
        double designTop = 0, top = 0;
        for (int c = 0; c < relief.Land.Length; c++)
        {
            if (relief.Land[c]) designTop = Math.Max(designTop, relief.Elevation[c]);
        }

        for (int c = 0; c < Height.Length; c++)
        {
            if (Land[c]) top = Math.Max(top, Height[c]);
        }

        double goal = designTop * SummitAllowance, from = designTop * PressFrom;
        if (top <= goal || top <= from) return;
        double squeeze = (goal - from) / (top - from);
        for (int c = 0; c < Height.Length; c++)
        {
            if (Land[c] && Height[c] > from) Height[c] = (float)(from + ((Height[c] - from) * squeeze));
        }
    }

    private double StepKm(int j, int k) => StepJ[k] == 0 ? eastKm[j] : StepI[k] == 0 ? Grid.CellNorthKm : diagonalKm[j];

    /// <summary>Priority-flood from the sea and the closed basins: a first drainage with no hollows.</summary>
    private int[] Flood()
    {
        int n = Grid.Count;
        int[] receiver = new int[n];
        Array.Fill(receiver, -1);
        bool[] done = new bool[n];
        float[] level = (float[])Height.Clone();
        PriorityQueue<int, float> open = new();
        for (int c = 0; c < n; c++)
        {
            if (!Land[c])
            {
                done[c] = true;
                continue;
            }

            if (Sink[c])
            {
                done[c] = true;
                open.Enqueue(c, level[c]);
                continue;
            }

            (int i, int j) = Grid.Cell(c);
            for (int k = 0; k < 8; k++)
            {
                int jj = j + StepJ[k];
                if (jj < 0 || jj >= Grid.Height) continue;
                int d = Grid.Index(i + StepI[k], jj);
                if (Land[d]) continue;
                receiver[c] = d;
                done[c] = true;
                open.Enqueue(c, level[c]);
                break;
            }
        }

        while (open.TryDequeue(out int c, out _))
        {
            (int i, int j) = Grid.Cell(c);
            for (int k = 0; k < 8; k++)
            {
                int jj = j + StepJ[k];
                if (jj < 0 || jj >= Grid.Height) continue;
                int d = Grid.Index(i + StepI[k], jj);
                if (done[d]) continue;
                done[d] = true;
                level[d] = Math.Max(level[d], level[c] + 0.01f);
                receiver[d] = c;
                open.Enqueue(d, level[d]);
            }
        }

        return receiver;
    }

    /// <summary>Each land cell's steepest way down; the steady state leaves no hollows, so there always is one.</summary>
    private int[] Steepest()
    {
        int[] receiver = new int[Grid.Count];
        Parallel.For(0, Grid.Height, j =>
        {
            for (int i = 0; i < Grid.Width; i++)
            {
                int c = (j * Grid.Width) + i;
                receiver[c] = -1;
                if (!Land[c] || Sink[c]) continue;
                double best = 0;
                for (int k = 0; k < 8; k++)
                {
                    int jj = j + StepJ[k];
                    if (jj < 0 || jj >= Grid.Height) continue;
                    int d = Grid.Index(i + StepI[k], jj);
                    double below = Land[d] ? Height[d] : 0;
                    double slope = (Height[c] - below) / StepKm(j, k);
                    if (slope <= best) continue;
                    best = slope;
                    receiver[c] = d;
                }

                if (receiver[c] < 0) receiver[c] = Receiver[c];
            }
        });
        return receiver;
    }

    /// <summary>Land cells ordered so each comes after the cell it drains to, from the sea and the sinks upward.</summary>
    private int[] Ordered(int[] receiver)
    {
        int n = Grid.Count;
        int[] start = new int[n + 1];
        for (int c = 0; c < n; c++)
        {
            if (Land[c] && receiver[c] >= 0) start[receiver[c] + 1]++;
        }

        for (int c = 0; c < n; c++) start[c + 1] += start[c];
        int[] donors = new int[start[n]];
        int[] fill = new int[n];
        for (int c = 0; c < n; c++)
        {
            if (!Land[c] || receiver[c] < 0) continue;
            int r = receiver[c];
            donors[start[r] + fill[r]++] = c;
        }

        List<int> order = new(n / 3);
        for (int c = 0; c < n; c++)
        {
            if (Land[c] && (Sink[c] || (receiver[c] >= 0 && !Land[receiver[c]]))) order.Add(c);
        }

        for (int k = 0; k < order.Count; k++)
        {
            int c = order[k];
            for (int q = start[c]; q < start[c + 1]; q++) order.Add(donors[q]);
        }

        return [.. order];
    }

    private static void Accumulate(int[] order, int[] receiver, Func<int, float> own, float[] into)
    {
        Array.Clear(into);
        foreach (int c in order) into[c] = own(c);
        for (int k = order.Length - 1; k >= 0; k--)
        {
            int c = order[k];
            int r = receiver[c];
            if (r >= 0) into[r] += into[c];
        }
    }

    /// <summary>The steady state: each cell above the one it drains to by steepness × area^-m × distance.</summary>
    private void Lift(int[] order, float[] steep, float[] area)
    {
        foreach (int c in order)
        {
            if (Sink[c]) continue;
            int r = Receiver[c];
            if (r < 0) continue;
            double below = Land[r] ? Height[r] : 0;
            (int i, int j) = Grid.Cell(c);
            (int ri, int rj) = Grid.Cell(r);
            int di = ri - i;
            if (di > 1) di -= Grid.Width;
            if (di < -1) di += Grid.Width;
            double km = rj == j ? eastKm[j] : di == 0 ? Grid.CellNorthKm : diagonalKm[j];
            Height[c] = (float)Math.Max(LowestLand, below + (steep[c] * Math.Pow(area[c], -AreaExponent) * km) + 0.01);
        }
    }

    /// <summary>The land's field averaged over about <paramref name="km"/> of land (two box passes each way).</summary>
    private float[] Smooth(float[] field, double km)
    {
        int w = Grid.Width, h = Grid.Height, n = Grid.Count;
        double[] value = new double[n], weight = new double[n];
        for (int c = 0; c < n; c++)
        {
            if (!Land[c]) continue;
            value[c] = field[c];
            weight[c] = 1;
        }

        for (int pass = 0; pass < 2; pass++)
        {
            Parallel.For(0, h, j =>
            {
                int r = (int)Math.Clamp(Math.Round(km / 2 / eastKm[j]), 1, (w / 2) - 1);
                BoxRow(value, j * w, w, r);
                BoxRow(weight, j * w, w, r);
            });
            int rv = (int)Math.Max(1, Math.Round(km / 2 / Grid.CellNorthKm));
            Parallel.For(0, w, i =>
            {
                BoxColumn(value, i, w, h, rv);
                BoxColumn(weight, i, w, h, rv);
            });
        }

        float[] result = new float[n];
        for (int c = 0; c < n; c++) result[c] = weight[c] > 1e-6 ? (float)(value[c] / weight[c]) : field[c];
        return result;
    }

    private static void BoxRow(double[] a, int offset, int w, int r)
    {
        double[] copy = new double[w];
        Array.Copy(a, offset, copy, 0, w);
        double sum = 0;
        for (int k = -r; k <= r; k++) sum += copy[((k % w) + w) % w];
        for (int i = 0; i < w; i++)
        {
            a[offset + i] = sum / ((2 * r) + 1);
            sum += copy[(i + r + 1) % w] - copy[((i - r) % w + w) % w];
        }
    }

    private static void BoxColumn(double[] a, int i, int w, int h, int r)
    {
        double[] copy = new double[h];
        for (int j = 0; j < h; j++) copy[j] = a[(j * w) + i];
        double sum = 0;
        int count = 0;
        for (int k = 0; k <= Math.Min(r, h - 1); k++)
        {
            sum += copy[k];
            count++;
        }

        for (int j = 0; j < h; j++)
        {
            a[(j * w) + i] = sum / count;
            int add = j + r + 1, drop = j - r;
            if (add < h)
            {
                sum += copy[add];
                count++;
            }

            if (drop >= 0)
            {
                sum -= copy[drop];
                count--;
            }
        }
    }
}
