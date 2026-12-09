namespace WorldSketch;

/// <summary>What the relief says about one point: land or sea, how far inside the coast, its height and its owner.</summary>
internal readonly record struct Ground(bool Land, double Score, double Elevation, int Owner, double Dryness);

/// <summary>
/// The world's relief as a pure function of position, so the grid and the pictures (at any resolution) read the same
/// ground: outlines whose coasts noise moves within a band, a lowland rising from the shore, blended range belts,
/// peaks, areas, and a sea floor that falls off the shelf.
/// </summary>
internal sealed class ReliefModel
{
    private const double BeltBlendPower = 4;
    private const double HillWavelengthKm = 1700;
    private const double RampShare = 0.6;
    private const double CoastHillsKm = 300;
    private const double ShelfDepth = 130;
    private const double SlopeKm = 900;
    private const double SeamountShare = 0.5;
    private const double SeamountCeiling = -40;
    private const double ZoneBandShare = 0.35;
    private const double AreaEdgeNoise = 0.3;

    private readonly WorldDesign design;
    private readonly WorldLayout layout;
    private readonly Noise noise;
    private readonly double kmPerDegree;
    private readonly double needKm;
    private readonly double beltNeedKm;

    internal ReliefModel(WorldDesign design, WorldLayout layout, Noise noise)
    {
        this.design = design;
        this.layout = layout;
        this.noise = noise;
        kmPerDegree = design.RadiusKm * Geo.DegToRad;
        double maxBand = layout.Land.Count > 0 ? layout.Land.Max(l => l.BandKm) : 0;
        needKm = maxBand + design.ShelfKm + SlopeKm + 200;
        beltNeedKm = layout.Belts.Count > 0 ? layout.Belts.Max(b => b.HalfWidthKm) : 0;
    }

    internal Ground Sample(double lat, double lon)
    {
        double coastNoise = noise.Fbm(lat, lon, design.CoastWavelengthKm);
        double score = -needKm * 4;
        int owner = -1;
        for (int k = 0; k < layout.Land.Count; k++)
        {
            LandFeature land = layout.Land[k];
            double s = land.Outline.SignedKm(lat, lon, kmPerDegree, needKm) + (land.BandKm * coastNoise);
            if (s > score)
            {
                score = s;
                owner = k;
            }
        }

        foreach (ZoneFeature zone in layout.Zones)
        {
            double band = design.CoastBandKm * ZoneBandShare;
            double sd = zone.Outline.SignedKm(lat, lon, kmPerDegree, band * 2) + (band * 0.3 * coastNoise);
            if (sd <= 0) continue;
            score = zone.Land ? Math.Max(score, sd) : Math.Min(score, -sd);
        }

        bool landHere = score > 0;
        double dryness = 0;
        double lift = 0;
        double plateau = 0, plateauWeight = 0;
        foreach (AreaFeature area in layout.Areas)
        {
            double d = Geo.LocalKm(lat, lon, area.Lat, area.Lon, kmPerDegree);
            if (d >= area.RadiusKm * 1.3) continue;
            d *= 1 + (AreaEdgeNoise * noise.Fbm(lat, lon, Math.Max(area.RadiusKm * 0.8, 150), 23.0));
            if (d >= area.RadiusKm) continue;
            double w = Geo.Smoothstep(area.RadiusKm, area.RadiusKm * 0.35, d);
            lift += area.Lift * w;
            dryness += area.Dryness * w;
            if (area.Height is { } height)
            {
                double flat = Geo.Smoothstep(area.RadiusKm, area.RadiusKm * 0.7, d);
                if (flat > plateauWeight)
                {
                    plateauWeight = flat;
                    plateau = height;
                }
            }
        }

        double belts = BeltUplift(lat, lon);
        double elevation;
        if (landHere)
        {
            // The lowland rises steadily inland (so interiors drain to the coasts) under rolling hills.
            double ramp = Math.Sqrt(Math.Clamp(score / design.ShoreRampKm, 0, 1));
            double shore = Geo.Smoothstep(0, CoastHillsKm, score);
            double hills = noise.Fbm01(lat, lon, HillWavelengthKm, 17.3);
            elevation = (design.LowlandPeak * ((RampShare * ramp) + ((1 - RampShare) * hills * shore))) + (lift * design.LowlandPeak * Math.Max(shore, 0.3)) + 4;
            elevation += belts;
            if (plateauWeight > 0)
            {
                double top = plateau * (0.97 + (0.06 * noise.Fbm01(lat, lon, 300, 5.1)));
                elevation = Geo.Lerp(elevation, Math.Max(elevation, top), plateauWeight);
            }

            elevation = Math.Max(elevation, PeakHeight(lat, lon));
            elevation = Math.Max(elevation, 2);
        }
        else
        {
            double fall = Geo.Smoothstep(design.ShelfKm, design.ShelfKm + SlopeKm, -score);
            double floor = (ShelfDepth + ((design.AbyssMetres - ShelfDepth) * fall)) * (0.85 + (0.3 * noise.Fbm01(lat, lon, 2400, 3.7)));
            elevation = Math.Min(SeamountCeiling, -floor + (SeamountShare * belts));
        }

        return new Ground(landHere, score, elevation, owner, dryness);
    }

    private double BeltUplift(double lat, double lon)
    {
        double sum = 0;
        foreach (BeltFeature belt in layout.Belts)
        {
            (double km, double crest) = belt.Line.Nearest(lat, lon, kmPerDegree, beltNeedKm);
            if (km >= belt.HalfWidthKm) continue;
            double x = km / belt.HalfWidthKm;
            double profile = Math.Pow(1 - (x * x), belt.Sharpness);
            double rough = noise.Ridged(lat, lon, Math.Max(belt.HalfWidthKm * 0.9, 60), 11.0);
            double u = crest * profile * (1 - (belt.Ruggedness * 0.4 * (1 - rough)));
            sum += Math.Pow(Math.Max(u, 0), BeltBlendPower);
        }

        return Math.Pow(sum, 1 / BeltBlendPower);
    }

    private double PeakHeight(double lat, double lon)
    {
        double best = 0;
        foreach (PeakFeature peak in layout.Peaks)
        {
            double d = Geo.LocalKm(lat, lon, peak.Lat, peak.Lon, kmPerDegree);
            if (d >= peak.RadiusKm) continue;
            best = Math.Max(best, peak.Height * Math.Pow(1 - (d / peak.RadiusKm), 1 + peak.Flank));
        }

        return best;
    }
}

/// <summary>The relief sampled at the grid's cell centres.</summary>
internal sealed class ReliefGrid
{
    internal ReliefGrid(Grid grid, ReliefModel model)
    {
        Land = new bool[grid.Count];
        Elevation = new float[grid.Count];
        Score = new float[grid.Count];
        Owner = new int[grid.Count];
        Dryness = new float[grid.Count];
        Parallel.For(0, grid.Height, j =>
        {
            double lat = grid.Lat(j);
            for (int i = 0; i < grid.Width; i++)
            {
                Ground g = model.Sample(lat, grid.Lon(i));
                int c = (j * grid.Width) + i;
                Land[c] = g.Land;
                Elevation[c] = (float)g.Elevation;
                Score[c] = (float)g.Score;
                Owner[c] = g.Owner;
                Dryness[c] = (float)g.Dryness;
            }
        });
    }

    internal bool[] Land { get; }

    internal float[] Elevation { get; }

    internal float[] Score { get; }

    internal int[] Owner { get; }

    internal float[] Dryness { get; }
}
