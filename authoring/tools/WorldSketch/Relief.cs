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
    // Freedom: the warp's reach and wavelengths, the coast's extra roughness, the belts' variation along their length.
    private const double WarpKm = 320;
    private const double WarpWavelengthKm = 1800;
    private const double WarpDetailShare = 0.35;
    private const double WarpDetailWavelengthKm = 520;
    private const double FreeCoastBand = 0.6;
    private const int FreeCoastOctaves = 7;
    private const double BeltCrestVary = 0.4;
    // Freedom varies the shelf's and the slope's width, so shallows are not even halos about the land.
    private const double FreeShelf = 0.8;
    private const double FreeShelfWavelengthKm = 700;
    private const double BeltWidthVary = 0.45;
    private const double BeltVaryWavelengthKm = 800;
    // Placed things the warp leaves where they are: the peninsula (out past its box) and each site.
    private const double PeninsulaHoldShare = 0.75;
    private const double PeninsulaFadeKm = 700;
    private const double SiteFadeKm = 450;
    // Biome edges: how far freedom moves the temperature and scales the rain the colours read.
    private const double JitterC = 2.5;
    private const double JitterRain = 0.35;

    private readonly WorldDesign design;
    private readonly WorldLayout layout;
    private readonly Noise noise;
    private readonly double kmPerDegree;
    private readonly double needKm;
    private readonly double beltNeedKm;
    private readonly double freedom;
    private readonly double bandScale;
    private readonly int coastOctaves;

    internal ReliefModel(WorldDesign design, WorldLayout layout, Noise noise)
    {
        this.design = design;
        this.layout = layout;
        this.noise = noise;
        kmPerDegree = design.RadiusKm * Geo.DegToRad;
        freedom = Math.Clamp(design.Freedom, 0, 1);
        bandScale = 1 + (FreeCoastBand * freedom);
        coastOctaves = freedom > 0 ? FreeCoastOctaves : 5;
        double maxBand = layout.Land.Count > 0 ? layout.Land.Max(l => l.BandKm) * bandScale : 0;
        needKm = maxBand + design.ShelfKm + SlopeKm + 200;
        beltNeedKm = layout.Belts.Count > 0 ? layout.Belts.Max(b => b.HalfWidthKm) * (1 + (BeltWidthVary * freedom)) : 0;
    }

    internal double Freedom => freedom;

    /// <summary>Where the design is read for a point: the point bent along the warp, less near what stays placed.</summary>
    private (double Lat, double Lon) Warp(double lat, double lon)
    {
        if (freedom <= 0) return (lat, lon);
        double hold = 0;
        if (layout.Frame is { } frame)
        {
            double inner = frame.SizeKm * PeninsulaHoldShare;
            double d = Geo.LocalKm(lat, lon, frame.Lat, frame.Lon, kmPerDegree);
            hold = Geo.Smoothstep(inner + PeninsulaFadeKm, inner, d);
        }

        foreach (SiteFeature site in layout.Sites)
        {
            if (hold >= 1) break;
            if (Math.Abs(site.Lat - lat) * kmPerDegree > SiteFadeKm) continue;
            hold = Math.Max(hold, Geo.Smoothstep(SiteFadeKm, 0, Geo.LocalKm(lat, lon, site.Lat, site.Lon, kmPerDegree)));
        }

        double reach = WarpKm * freedom * (1 - hold);
        if (reach <= 0) return (lat, lon);
        double north = reach * (noise.Fbm(lat, lon, WarpWavelengthKm, 41.0, 3) + (WarpDetailShare * noise.Fbm(lat, lon, WarpDetailWavelengthKm, 43.0, 3)));
        double east = reach * (noise.Fbm(lat, lon, WarpWavelengthKm, 59.0, 3) + (WarpDetailShare * noise.Fbm(lat, lon, WarpDetailWavelengthKm, 61.0, 3)));
        double wlat = Math.Clamp(lat + (north / kmPerDegree), -89.9, 89.9);
        double wlon = Geo.WrapLon(lon + (east / (kmPerDegree * Math.Max(0.05, Math.Cos(lat * Geo.DegToRad)))));
        return (wlat, wlon);
    }

    /// <summary>Freedom's ragged biome edges: degrees added to the temperature and a factor on the rain.</summary>
    internal (double TemperatureC, double RainFactor) Jitter(double lat, double lon)
    {
        if (freedom <= 0) return (0, 1);
        return (JitterC * freedom * noise.Fbm(lat, lon, 420, 71.0, 4), Math.Exp(JitterRain * freedom * noise.Fbm(lat, lon, 560, 73.0, 4)));
    }

    internal Ground Sample(double lat, double lon)
    {
        double trueLat = lat, trueLon = lon;
        (lat, lon) = Warp(lat, lon);
        double coastNoise = noise.Fbm(lat, lon, design.CoastWavelengthKm, 0, coastOctaves);
        double score = -needKm * 4;
        int owner = -1;
        for (int k = 0; k < layout.Land.Count; k++)
        {
            LandFeature land = layout.Land[k];
            double s = land.Outline.SignedKm(lat, lon, kmPerDegree, needKm) + (land.BandKm * bandScale * coastNoise);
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

            elevation = Math.Max(elevation, PeakHeight(trueLat, trueLon));
            elevation = Math.Max(elevation, 2);
        }
        else
        {
            double shelf = design.ShelfKm, slope = SlopeKm;
            if (freedom > 0)
            {
                shelf *= 1 + (FreeShelf * freedom * noise.Fbm(lat, lon, FreeShelfWavelengthKm, 79.0, 4));
                slope *= 1 + (FreeShelf * freedom * noise.Fbm(lat, lon, FreeShelfWavelengthKm, 83.0, 4));
            }

            double fall = Geo.Smoothstep(shelf, shelf + slope, -score);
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
            double halfWidth = belt.HalfWidthKm;
            if (freedom > 0)
            {
                halfWidth *= 1 + (BeltWidthVary * freedom * noise.Fbm(lat, lon, BeltVaryWavelengthKm, 67.0, 3));
                crest *= 1 + (BeltCrestVary * freedom * noise.Fbm(lat, lon, BeltVaryWavelengthKm, 63.0, 3));
            }

            if (km >= halfWidth) continue;
            double x = km / halfWidth;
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
