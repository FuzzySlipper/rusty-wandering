namespace WorldSketch;

/// <summary>A lake: a filled hollow deep enough to keep, and whether it spills or is closed (a salt lake or pan).</summary>
/// <remarks>A closed lake keeps only the area its inflow can feed against evaporation, in the basin's lowest cells; the
/// rest of its basin (<see cref="BasinKm2"/>) is dry floor, a salt pan.</remarks>
internal sealed record Lake(int Id, int Cells, double AreaKm2, double MaxDepth, bool Closed, double InflowM3s, int Outlet, double BasinKm2);

/// <summary>A river mouth on the sea, with its basin.</summary>
internal sealed record Mouth(int Cell, double DischargeM3s, double BasinKm2, int Owner);

/// <summary>
/// Priority-flood drainage: every land cell drains toward the sea down the filled surface; hollows fill into lakes,
/// and a lake whose evaporation outweighs its inflow closes into a salt lake. Water is the rain left after
/// evaporation (a Budyko curve), in m³/s.
/// </summary>
internal sealed class Drainage
{
    private const double FlatStep = 0.01;
    private const double LakeMinDepth = 12;
    // Smudged land is noisier, and filling every hollow would drown it in lakes: rivers cut through rims up to this
    // high (at full smudge) instead, so only basins behind a steeper rim keep a lake.
    private const double BreachMetres = 450;
    private const double BudykoShape = 2.6;
    private const double SecondsPerYear = 3.156e7;
    private const double MmKm2PerYearToM3s = 1e-3 * 1e6 / SecondsPerYear;

    internal Drainage(Grid grid, ReliefGrid relief, Climate climate, double smudge = 0)
    {
        Build(grid, relief, climate, 0, null);
        if (smudge <= 0) return;

        // Smudged, drain again cutting through rims, but leave closed basins (whose water never spills) as they were.
        Build(grid, relief, climate, BreachMetres * smudge, (bool[])ClosedBasin.Clone());
    }

    private void Build(Grid grid, ReliefGrid relief, Climate climate, double breach, bool[]? closed)
    {
        int n = grid.Count;
        bool[] land = relief.Land;
        Filled = new double[n];
        Receiver = new int[n];
        Discharge = new float[n];
        LakeId = new int[n];
        Array.Fill(Receiver, -1);
        Array.Fill(LakeId, -1);
        bool[] done = new bool[n];
        PriorityQueue<int, double> open = new();
        Span<int> nb = stackalloc int[8];
        Span<double> km = stackalloc double[8];
        for (int c = 0; c < n; c++)
        {
            if (land[c]) continue;
            done[c] = true;
            Filled[c] = Math.Min(0, relief.Elevation[c]);
        }

        for (int c = 0; c < n; c++)
        {
            if (!land[c]) continue;
            int count = grid.Neighbours(c, nb, km);
            for (int k = 0; k < count; k++)
            {
                if (land[nb[k]]) continue;
                Receiver[c] = nb[k];
                Filled[c] = Math.Max(0, relief.Elevation[c]);
                done[c] = true;
                open.Enqueue(c, Filled[c]);
                break;
            }
        }

        List<int> order = new(n);
        while (open.TryDequeue(out int c, out _))
        {
            order.Add(c);
            int count = grid.Neighbours(c, nb, km);
            for (int k = 0; k < count; k++)
            {
                int d = nb[k];
                if (done[d]) continue;
                done[d] = true;
                Receiver[d] = c;
                if (breach > 0 && relief.Hold[d] < 1 && relief.Elevation[d] < Filled[c] + FlatStep && closed?[d] != true && closed?[c] != true
                    && Cut(c, relief.Elevation[d], breach, relief, land))
                {
                    Filled[d] = relief.Elevation[d];
                }
                else
                {
                    Filled[d] = Math.Max(relief.Elevation[d], Filled[c] + FlatStep);
                }

                open.Enqueue(d, Filled[d]);
            }
        }

        // Lakes: connected hollows the fill raised deep enough.
        List<List<int>> lakeCells = [];
        for (int c = 0; c < n; c++)
        {
            if (!land[c] || LakeId[c] >= 0 || Filled[c] - relief.Elevation[c] < LakeMinDepth) continue;
            int id = lakeCells.Count;
            List<int> cells = [];
            Stack<int> stack = new();
            stack.Push(c);
            LakeId[c] = id;
            while (stack.Count > 0)
            {
                int x = stack.Pop();
                cells.Add(x);
                int count = grid.Neighbours(x, nb, km);
                for (int k = 0; k < count; k++)
                {
                    int d = nb[k];
                    if (!land[d] || LakeId[d] >= 0 || Filled[d] - relief.Elevation[d] < 1) continue;
                    LakeId[d] = id;
                    stack.Push(d);
                }
            }

            lakeCells.Add(cells);
        }

        // Each cell's own water: the rain left after evaporation on land; on a lake, the rain on it (its evaporation is
        // charged where the lake spills).
        double[] flow = new double[n];
        for (int c = 0; c < n; c++)
        {
            if (!land[c]) continue;
            int j = c / grid.Width;
            double p = climate.Rain[c], pet = climate.Evaporation[c];
            double own = LakeId[c] >= 0 ? p : p - Budyko(p, pet);
            flow[c] = Math.Max(0, own) * grid.AreaKm2(j) * MmKm2PerYearToM3s;
        }

        int[] rank = new int[n];
        for (int k = 0; k < order.Count; k++) rank[order[k]] = k;
        for (int k = order.Count - 1; k >= 0; k--)
        {
            int c = order[k];
            int r = Receiver[c];
            if (r >= 0 && land[r]) flow[r] += flow[c];
        }

        // Charge each lake's evaporation at its outlet, upstream lakes first, and pass the loss on down to the sea.
        List<(int Id, int Outlet, double Evaporation)> outlets = [];
        for (int id = 0; id < lakeCells.Count; id++)
        {
            int outlet = lakeCells[id].OrderBy(c => rank[c]).First();
            double evaporation = lakeCells[id].Sum(c => climate.Evaporation[c] * grid.AreaKm2(c / grid.Width) * MmKm2PerYearToM3s);
            outlets.Add((id, outlet, evaporation));
        }

        Lake[] lakes = new Lake[lakeCells.Count];
        foreach ((int id, int outlet, double evaporation) in outlets.OrderByDescending(o => rank[o.Outlet]))
        {
            double inflow = flow[outlet];
            double loss = Math.Min(inflow, evaporation);
            for (int c = outlet; c >= 0 && land[c]; c = Receiver[c]) flow[c] = Math.Max(0, flow[c] - loss);
            List<int> cells = lakeCells[id];
            lakes[id] = new Lake(
                id,
                cells.Count,
                cells.Sum(c => grid.AreaKm2(c / grid.Width)),
                cells.Max(c => Filled[c] - relief.Elevation[c]),
                inflow <= evaporation,
                inflow,
                outlet,
                cells.Sum(c => grid.AreaKm2(c / grid.Width)));
        }

        // A closed lake shrinks to the lowest cells its inflow can keep wet; the rest of its basin is salt-pan floor.
        ClosedBasin = new bool[n];
        DryFloor = new bool[n];
        for (int id = 0; id < lakes.Length; id++)
        {
            if (!lakes[id].Closed) continue;
            // What reaches the basin floor were the floor dry land: the inflow less the rain the floor took as lake,
            // plus the floor's own runoff. Each cell turned lake then costs its evaporation less its rain and runoff.
            double available = lakes[id].InflowM3s;
            foreach (int c in lakeCells[id])
            {
                double p = climate.Rain[c], pet = climate.Evaporation[c];
                available -= Budyko(p, pet) * grid.AreaKm2(c / grid.Width) * MmKm2PerYearToM3s;
            }

            double kept = 0, keptArea = 0;
            int keptCells = 0;
            foreach (int c in lakeCells[id].OrderBy(c => relief.Elevation[c]))
            {
                ClosedBasin[c] = true;
                double area = grid.AreaKm2(c / grid.Width);
                double p = climate.Rain[c], pet = climate.Evaporation[c];
                if (kept < available)
                {
                    kept += (pet - Budyko(p, pet)) * area * MmKm2PerYearToM3s;
                    keptArea += area;
                    keptCells++;
                }
                else
                {
                    LakeId[c] = -1;
                    DryFloor[c] = true;
                }
            }

            lakes[id] = lakes[id] with { Cells = keptCells, AreaKm2 = keptArea };
        }

        Lakes = lakes;
        for (int c = 0; c < n; c++) Discharge[c] = (float)flow[c];

        // River mouths: land cells draining straight into the sea, with their basins.
        double[] basin = new double[n];
        for (int c = 0; c < n; c++) basin[c] = land[c] ? grid.AreaKm2(c / grid.Width) : 0;
        for (int k = order.Count - 1; k >= 0; k--)
        {
            int c = order[k];
            int r = Receiver[c];
            if (r >= 0 && land[r]) basin[r] += basin[c];
        }

        List<Mouth> mouths = [];
        for (int c = 0; c < n; c++)
        {
            if (land[c] && Receiver[c] >= 0 && !land[Receiver[c]]) mouths.Add(new Mouth(c, flow[c], basin[c], relief.Owner[c]));
        }

        Mouths = [.. mouths.OrderByDescending(m => m.DischargeM3s)];
        BasinKm2 = basin;
    }

    /// <summary>
    /// Lowers the way to the sea from <paramref name="from"/> so water at <paramref name="level"/> runs out, if no cell on
    /// it has to be cut more than <paramref name="breach"/> (less where the cell is held to the design) below its ground;
    /// otherwise leaves it and returns false.
    /// </summary>
    private bool Cut(int from, double level, double breach, ReliefGrid relief, bool[] land)
    {
        double l = level;
        for (int r = from; r >= 0 && land[r]; r = Receiver[r])
        {
            l -= FlatStep;
            if (Filled[r] <= l) break;
            if (relief.Elevation[r] - Math.Max(l, FlatStep) > breach * (1 - relief.Hold[r])) return false;
        }

        l = level;
        for (int r = from; r >= 0 && land[r]; r = Receiver[r])
        {
            l -= FlatStep;
            if (Filled[r] <= l) break;
            Filled[r] = Math.Max(l, FlatStep);
        }

        return true;
    }

    internal double[] Filled { get; private set; } = [];

    /// <summary>The cell each cell drains to (-1 for the sea).</summary>
    internal int[] Receiver { get; private set; } = [];

    /// <summary>Flow leaving each land cell, m³/s.</summary>
    internal float[] Discharge { get; private set; } = [];

    internal int[] LakeId { get; private set; } = [];

    /// <summary>Cells inside a closed lake's basin (its lake and its dry floor): rivers end there.</summary>
    internal bool[] ClosedBasin { get; private set; } = [];

    /// <summary>The dry floor of a closed basin, beyond its shrunken lake.</summary>
    internal bool[] DryFloor { get; private set; } = [];

    internal IReadOnlyList<Lake> Lakes { get; private set; } = [];

    internal IReadOnlyList<Mouth> Mouths { get; private set; } = [];

    internal double[] BasinKm2 { get; private set; } = [];

    /// <summary>Actual evaporation, mm a year, of <paramref name="rain"/> under <paramref name="potential"/> (Fu's form of Budyko's curve).</summary>
    internal static double Budyko(double rain, double potential)
    {
        if (rain <= 0) return 0;
        double phi = potential / rain;
        return rain * (1 + phi - Math.Pow(1 + Math.Pow(phi, BudykoShape), 1 / BudykoShape));
    }
}
