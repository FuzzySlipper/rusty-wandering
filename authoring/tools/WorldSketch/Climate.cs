namespace WorldSketch;

/// <summary>
/// A latitude-band climate. Winds follow the three cells (trade winds, westerlies, polar easterlies); air carries the
/// sea's moisture, warmth or chill along them, raining where it rises over ground, in the rising air of the equator and
/// along the polar front, and little in the sinking air of the subtropics. The land gives part of its rain back. Warm
/// and cold ocean currents shade the coasts. Every figure is an annual mean.
/// </summary>
internal sealed class Climate
{
    // The tables are by latitude band, with 30° and 60° at the band edges; DesignClimate.Bands stretches them.
    private static readonly double[] BandLats = [0, 5, 10, 15, 20, 25, 30, 35, 40, 45, 50, 55, 60, 65, 70, 75, 80, 85, 90];
    private static readonly double[] EastWind = [-0.6, -0.8, -1.0, -1.0, -0.9, -0.6, -0.05, 0.45, 0.85, 1.0, 1.0, 0.9, 0.6, 0.2, -0.3, -0.5, -0.4, -0.2, 0];
    private static readonly double[] PolewardWind = [0, -0.3, -0.45, -0.5, -0.45, -0.3, 0, 0.2, 0.3, 0.3, 0.25, 0.2, 0, -0.15, -0.25, -0.25, -0.2, -0.1, 0];
    private static readonly double[] Lift = [1.0, 1.0, 0.8, 0.5, 0.3, 0.2, 0.2, 0.4, 0.7, 0.9, 0.95, 0.9, 0.75, 0.55, 0.4, 0.3, 0.25, 0.2, 0.18];
    private static readonly double[] ShapeLats = [0, 10, 20, 30, 40, 50, 60, 70, 80, 90];
    private static readonly double[] Warmth = [1.0, 1.0, 0.957, 0.862, 0.734, 0.585, 0.447, 0.298, 0.128, 0.0];
    private static readonly double[] ContinentalLats = [0, 20, 40, 60, 90];
    private static readonly double[] ContinentalChill = [0, 0.5, 3, 7, 8];

    private const int Iterations = 220;
    private const int AveragedTail = 30;
    private const double BaseRate = 0.04;
    private const double EvaporationRate = 0.3;
    private const double SeaHumidity = 0.8;
    private const double OrographicRate = 0.004;
    private const double MaxRainShare = 0.35;
    private const double Mixing = 0.1;
    private const double LapseCPerKm = 6.5;
    private const double MinAdvection = 0.6;
    private const double MaxCellsPerStep = 4;
    private const double LeeMetres = 1200;
    private const double LeeReachKm = 350;
    private const double CurrentReachKm = 900;
    private const double CurrentScanKm = 3500;
    private const double CurrentLiftPerC = 0.07;
    internal const double SeaIceC = -1.8;
    private const double SeaWarmthBelowC = 8;
    private const double SeaWarmthShare = 0.35;

    internal Climate(Grid grid, WorldDesign design, ReliefGrid relief)
    {
        DesignClimate settings = design.Climate;
        int n = grid.Count;
        WindEast = new float[n];
        WindNorth = new float[n];
        Temperature = new float[n];
        Rain = new float[n];
        Evaporation = new float[n];
        Current = new float[n];
        Marine = new float[n];
        bool[] land = relief.Land;

        double[] rowEast = new double[grid.Height], rowNorth = new double[grid.Height], rowLift = new double[grid.Height];
        double[] rowWarm = new double[grid.Height], rowChill = new double[grid.Height];
        for (int j = 0; j < grid.Height; j++)
        {
            double lat = grid.Lat(j);
            double band = BandLatitude(Math.Abs(lat), settings.Bands);
            double hemisphere = lat >= 0 ? 1 : -1;
            rowEast[j] = Geo.Table(BandLats, EastWind, band);
            rowNorth[j] = hemisphere * Geo.Table(BandLats, PolewardWind, band);
            rowLift[j] = Geo.Table(BandLats, Lift, band);
            rowWarm[j] = settings.PoleC + ((settings.EquatorC - settings.PoleC) * Geo.Table(ShapeLats, Warmth, Math.Abs(lat)));
            rowChill[j] = Geo.Table(ContinentalLats, ContinentalChill, Math.Abs(lat));
            for (int i = 0; i < grid.Width; i++)
            {
                WindEast[(j * grid.Width) + i] = (float)rowEast[j];
                WindNorth[(j * grid.Width) + i] = (float)rowNorth[j];
            }
        }

        ShadeCurrents(grid, land, settings.Currents);

        // Where each cell's air comes from, one step upwind.
        double stepKm = grid.CellNorthKm;
        float[] fromI = new float[n], fromJ = new float[n], upwindGround = new float[n], ground = new float[n];
        for (int c = 0; c < n; c++) ground[c] = land[c] ? Math.Max(0, relief.Elevation[c]) : 0;
        for (int j = 0; j < grid.Height; j++)
        {
            double speed = Math.Sqrt((rowEast[j] * rowEast[j]) + (rowNorth[j] * rowNorth[j]));
            double travel = stepKm * Math.Clamp(speed, MinAdvection, 1) / Math.Max(speed, 1e-6);
            double di = Math.Clamp(rowEast[j] * travel / grid.CellEastKm(j), -MaxCellsPerStep, MaxCellsPerStep);
            double dj = rowNorth[j] * travel / grid.CellNorthKm;
            for (int i = 0; i < grid.Width; i++)
            {
                int c = (j * grid.Width) + i;
                fromI[c] = (float)(i - di);
                fromJ[c] = (float)(j + dj);
                upwindGround[c] = (float)grid.Sample(ground, fromI[c], fromJ[c]);
            }
        }

        // q is the air's moisture, m its marine share, a its warmth against the latitude, and l how far it has sunk
        // down lee slopes lately (sinking air rains little: the rain shadow).
        float[] q = new float[n], m = new float[n], a = new float[n], l = new float[n];
        float[] q2 = new float[n], m2 = new float[n], a2 = new float[n], l2 = new float[n];
        float[] rainSum = new float[n], rainStep = new float[n];
        for (int c = 0; c < n; c++)
        {
            int j = c / grid.Width;
            q[c] = land[c] ? 0.3f : (float)(SeaHumidity * Saturation(SeaSurface(rowWarm[j]) + Current[c]));
            m[c] = land[c] ? 0 : 1;
            a[c] = land[c] ? 0 : (float)(SeaSurface(rowWarm[j]) - rowWarm[j] + Current[c]);
        }

        double decay = Math.Exp(-stepKm / settings.ContinentalKm);
        double leeDecay = Math.Exp(-stepKm / LeeReachKm);
        for (int iteration = 0; iteration < Iterations; iteration++)
        {
            float[] qq = q, mm = m, aa = a, ll = l, qn = q2, mn = m2, an = a2, ln = l2;
            Parallel.For(0, grid.Height, j =>
            {
                for (int i = 0; i < grid.Width; i++)
                {
                    int c = (j * grid.Width) + i;
                    double qIn = grid.Sample(qq, fromI[c], fromJ[c]);
                    double around = 0.25 * (qq[grid.Index(i - 1, j)] + qq[grid.Index(i + 1, j)]
                        + qq[grid.Index(i, Math.Max(0, j - 1))] + qq[grid.Index(i, Math.Min(grid.Height - 1, j + 1))]);
                    qIn = ((1 - Mixing) * qIn) + (Mixing * around);
                    double mIn = grid.Sample(mm, fromI[c], fromJ[c]);
                    double aIn = grid.Sample(aa, fromI[c], fromJ[c]);
                    double lIn = grid.Sample(ll, fromI[c], fromJ[c]);
                    double rain;
                    if (!land[c])
                    {
                        double lift = rowLift[j] * Math.Clamp(1 + (CurrentLiftPerC * Current[c]), 0.3, 1.8);
                        rain = qIn * BaseRate * lift;
                        double left = qIn - rain;
                        double surface = SeaSurface(rowWarm[j]) + Current[c];
                        double saturated = SeaHumidity * Saturation(surface);
                        qn[c] = (float)(left + ((saturated - left) * EvaporationRate));
                        mn[c] = 1;
                        an[c] = (float)(surface - rowWarm[j]);
                        ln[c] = 0;
                    }
                    else
                    {
                        double marine = mIn * decay;
                        double t = rowWarm[j] + (marine * aIn) - ((1 - marine) * rowChill[j]) - (LapseCPerKm * ground[c] / 1000);
                        double lift = rowLift[j] * Math.Clamp(1 + (CurrentLiftPerC * marine * aIn), 0.3, 1.8);
                        double rise = Math.Max(0, ground[c] - upwindGround[c]) / stepKm;
                        double sunk = Math.Max(0, (lIn * leeDecay) + upwindGround[c] - ground[c]);
                        double dryScale = Math.Clamp(1 - (0.6 * relief.Dryness[c]), 0.2, 2.5);
                        double share = Math.Min(MaxRainShare, ((BaseRate * lift * Math.Exp(-sunk / LeeMetres)) + (OrographicRate * rise)) * dryScale);
                        rain = qIn * share;
                        double left = qIn - rain;
                        // Rain falls mostly in the warm season, so the air's ceiling follows the latitude's warmth and
                        // the height of the ground, not the interior's winter chill.
                        double ceiling = Saturation(rowWarm[j] - (LapseCPerKm * ground[c] / 1000));
                        if (left > ceiling)
                        {
                            rain += left - ceiling;
                            left = ceiling;
                        }

                        qn[c] = (float)(left + (settings.Recycle * rain * Geo.Smoothstep(-25, 0, t)));
                        mn[c] = (float)marine;
                        an[c] = (float)aIn;
                        ln[c] = (float)sunk;
                    }

                    rainStep[c] = (float)rain;
                }
            });
            (q, q2) = (q2, q);
            (m, m2) = (m2, m);
            (a, a2) = (a2, a);
            (l, l2) = (l2, l);
            if (iteration >= Iterations - AveragedTail)
            {
                for (int c = 0; c < n; c++) rainSum[c] += rainStep[c];
            }
        }

        double weighted = 0, area = 0;
        for (int c = 0; c < n; c++)
        {
            double cellArea = grid.AreaKm2(c / grid.Width);
            weighted += rainSum[c] * cellArea;
            area += cellArea;
        }

        double scale = settings.GlobalRainMm / Math.Max(weighted / area, 1e-9);
        for (int c = 0; c < n; c++)
        {
            int j = c / grid.Width;
            Rain[c] = (float)(rainSum[c] * scale);
            Marine[c] = m[c];
            double t = land[c]
                ? rowWarm[j] + (m[c] * a[c]) - ((1 - m[c]) * rowChill[j]) - (LapseCPerKm * ground[c] / 1000)
                : SeaSurface(rowWarm[j]) + Current[c];
            Temperature[c] = (float)t;
            Evaporation[c] = (float)PotentialEvaporation(t);
        }
    }

    internal float[] WindEast { get; }

    internal float[] WindNorth { get; }

    /// <summary>Annual mean temperature, °C, at the ground (the sea's surface over the sea).</summary>
    internal float[] Temperature { get; }

    /// <summary>Annual rain (all precipitation), mm.</summary>
    internal float[] Rain { get; }

    /// <summary>Potential evaporation, mm a year: what the air would take from open water or wet ground.</summary>
    internal float[] Evaporation { get; }

    /// <summary>Over the sea, the currents' warmth (+) or chill (-), °C.</summary>
    internal float[] Current { get; }

    /// <summary>1 over the sea, fading inland as the sea's air loses its hold.</summary>
    internal float[] Marine { get; }

    internal static double PotentialEvaporation(double temperatureC) => Math.Max(80, 260 + (52 * temperatureC));

    private static double Saturation(double temperatureC) => Math.Exp(0.045 * temperatureC);

    /// <summary>The open sea's surface, milder than the latitude's air where that air is cold.</summary>
    private static double SeaSurface(double airC) => airC + (SeaWarmthShare * Math.Max(0, SeaWarmthBelowC - airC));

    /// <summary>Maps a latitude so the design's band edges fall where the tables put 30° and 60°.</summary>
    private static double BandLatitude(double lat, double[] bands)
    {
        double hadley = bands.Length > 0 ? bands[0] : 30, ferrel = bands.Length > 1 ? bands[1] : 60;
        if (lat < hadley) return lat * 30 / hadley;
        if (lat < ferrel) return 30 + ((lat - hadley) * 30 / (ferrel - hadley));
        return 60 + ((lat - ferrel) * 30 / (90 - ferrel));
    }

    /// <summary>
    /// Ocean gyres, crudely: near a basin's eastern shore (land to the east) the subtropics run cold and the subpolar
    /// sea warm; near its western shore the subtropics run warm and the subpolar sea cold.
    /// </summary>
    private void ShadeCurrents(Grid grid, bool[] land, double strength)
    {
        if (strength <= 0) return;
        Parallel.For(0, grid.Height, j =>
        {
            double lat = Math.Abs(grid.Lat(j));
            double subtropic = Geo.Smoothstep(8, 20, lat) * (1 - Geo.Smoothstep(32, 44, lat));
            double subpolar = Geo.Smoothstep(40, 50, lat) * (1 - Geo.Smoothstep(62, 72, lat));
            if (subtropic + subpolar <= 0) return;
            int scan = (int)Math.Min(grid.Width / 2, CurrentScanKm / grid.CellEastKm(j));
            for (int i = 0; i < grid.Width; i++)
            {
                int c = (j * grid.Width) + i;
                if (land[c]) continue;
                double east = ScanKm(grid, land, i, j, 1, scan), west = ScanKm(grid, land, i, j, -1, scan);
                double nearEast = Math.Exp(-east / CurrentReachKm), nearWest = Math.Exp(-west / CurrentReachKm);
                Current[c] = (float)(strength * ((nearEast * ((-5 * subtropic) + (4 * subpolar))) + (nearWest * ((3.5 * subtropic) - (4 * subpolar)))));
            }
        });

        float[] next = new float[grid.Count];
        for (int pass = 0; pass < 4; pass++)
        {
            Parallel.For(0, grid.Height, j =>
            {
                for (int i = 0; i < grid.Width; i++)
                {
                    int c = (j * grid.Width) + i;
                    if (land[c])
                    {
                        next[c] = 0;
                        continue;
                    }

                    double sum = Current[c] * 2, weight = 2;
                    foreach (int nb in (ReadOnlySpan<int>)[grid.Index(i - 1, j), grid.Index(i + 1, j), grid.Index(i, Math.Max(0, j - 1)), grid.Index(i, Math.Min(grid.Height - 1, j + 1))])
                    {
                        if (land[nb]) continue;
                        sum += Current[nb];
                        weight++;
                    }

                    next[c] = (float)(sum / weight);
                }
            });
            Array.Copy(next, Current, next.Length);
        }
    }

    private static double ScanKm(Grid grid, bool[] land, int i, int j, int step, int scan)
    {
        for (int k = 1; k <= scan; k++)
        {
            if (land[grid.Index(i + (k * step), j)]) return k * grid.CellEastKm(j);
        }

        return double.PositiveInfinity;
    }
}
