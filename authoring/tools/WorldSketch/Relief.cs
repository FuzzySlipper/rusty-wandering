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
    // Smudge, freedom past 1: the coast is read from the same field as the heights. Land ranges push the coast out
    // (km per metre of crest), a broad upland field raises and floods the lowland and moves the coast with it, and a
    // rough fractal moves it further (scaled by each land's own band, so isles stay isles).
    private const double SmudgeCoastKm = 320;
    private const double SmudgeCoastWavelengthKm = 2600;
    private const int SmudgeCoastOctaves = 8;
    private const double SmudgeCoastGain = 0.6;
    private const double BeltPushKmPerMetre = 0.035;
    private const double UplandMetres = 700;
    // Low ground in the upland field floods the coast into gulfs but sinks the interior only a little, or it fills with lakes.
    private const double UplandSink = 0.1;
    // Smudged shelves: width varies by a rough fractal, so the shallows are not halos.
    private const double SmudgeShelf = 0.8;
    // and the continental slope steepens, so the shelf ends in a break rather than fading out over 900 km.
    private const double SmudgeSlope = 0.55;
    private const double UplandPushKm = 160;
    private const double UplandWavelengthKm = 1500;
    private const double UplandRidgedShare = 0.5;
    private const double UplandRidgedWavelengthKm = 700;
    // Smudged belts: wider, bent locally into spurs, broken into massifs along the crest, with a skirt of foothills.
    private const double SmudgeBeltWidth = 0.6;
    private const double SpurKm = 140;
    private const double SpurWavelengthKm = 380;
    private const double MassifShare = 0.55;
    private const double MassifWavelengthKm = 650;
    private const double FoothillWidth = 2.6;
    private const double FoothillShare = 0.3;
    // Smudged peaks and areas: ragged footprints instead of cones and discs.
    private const double SmudgePeakEdge = 0.4;
    private const double SmudgeAreaEdge = 0.35;

    private readonly WorldDesign design;
    private readonly WorldLayout layout;
    private readonly Noise noise;
    private readonly double kmPerDegree;
    private readonly double needKm;
    private readonly double beltNeedKm;
    private readonly double freedom;
    private readonly double lead;
    private readonly double smudge;
    private readonly double bandScale;
    private readonly int coastOctaves;
    private const int HeldCoastOctaves = 5;
    private readonly bool[] beltOnLand;

    internal ReliefModel(WorldDesign design, WorldLayout layout, Noise noise)
    {
        this.design = design;
        this.layout = layout;
        this.noise = noise;
        kmPerDegree = design.RadiusKm * Geo.DegToRad;
        freedom = Math.Clamp(design.Freedom, 0, MaxFreedom);
        lead = Math.Min(freedom, 1);
        smudge = Math.Clamp(freedom - 1, 0, 1);
        bandScale = 1 + (FreeCoastBand * lead);
        coastOctaves = freedom > 0 ? FreeCoastOctaves : HeldCoastOctaves;
        double maxBand = layout.Land.Count > 0 ? layout.Land.Max(l => l.BandKm) * bandScale : 0;
        double maxCrest = layout.Belts.Count > 0 ? layout.Belts.Max(b => b.Line.MaxValue) : 0;
        double smudgeKm = smudge * (SmudgeCoastKm + UplandPushKm + (maxCrest * BeltPushKmPerMetre));
        needKm = maxBand + smudgeKm + design.ShelfKm + SlopeKm + 200;
        double beltReach = (1 + (BeltWidthVary * lead)) * (1 + (SmudgeBeltWidth * smudge)) * (smudge > 0 ? FoothillWidth : 1);
        beltNeedKm = layout.Belts.Count > 0 ? (layout.Belts.Max(b => b.HalfWidthKm) * beltReach) + (SpurKm * smudge) : 0;

        // A belt on land moves the coast when smudged; one under the sea (a mid-ocean ridge) would swell its isles.
        beltOnLand = new bool[layout.Belts.Count];
        for (int b = 0; b < layout.Belts.Count; b++)
        {
            int on = 0, all = 0;
            foreach ((double pLat, double pLon) in layout.Belts[b].Line.Points())
            {
                all++;
                if (layout.Land.Any(l => l.Outline.Contains(pLat, pLon))) on++;
            }

            beltOnLand[b] = on * 2 > all;
        }
    }

    /// <summary>The most freedom a design may take: past 1 the world is smudged (see <see cref="WorldDesign.Freedom"/>).</summary>
    internal const double MaxFreedom = 2;

    internal double Freedom => freedom;

    /// <summary>How far past freedom 1 the world is smudged, 0 to 1.</summary>
    internal double Smudge => smudge;

    /// <summary>
    /// How firmly a point is held to the design, 0 to 1 (always 1 at freedom 0): every freedom term is scaled by one less
    /// this, so a fully held point (the peninsula, a site) draws as it would at freedom 0.
    /// </summary>
    internal double HoldAt(double lat, double lon) => freedom > 0 ? Hold(lat, lon) : 1;

    /// <summary>How firmly a point is held to the design, 0 to 1: fully on the peninsula and at each site, fading out.</summary>
    private double Hold(double lat, double lon)
    {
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

        return hold;
    }

    /// <summary>Where the design is read for a point: the point bent along the warp, less near what stays placed.</summary>
    private (double Lat, double Lon) Warp(double lat, double lon, double hold)
    {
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
        double here = freedom * (1 - Hold(lat, lon));
        if (here <= 0) return (0, 1);
        return (JitterC * here * noise.Fbm(lat, lon, 420, 71.0, 4), Math.Exp(JitterRain * here * noise.Fbm(lat, lon, 560, 73.0, 4)));
    }

    internal Ground Sample(double lat, double lon)
    {
        double trueLat = lat, trueLon = lon;
        double hold = HoldAt(lat, lon);
        (lat, lon) = Warp(lat, lon, hold);
        // Every freedom term is held here as the warp is: the peninsula's own land, belts, peaks and areas stay as designed.
        double leadHere = lead * (1 - hold);
        double free = smudge * (1 - hold);
        double coastNoise = noise.Fbm(lat, lon, design.CoastWavelengthKm, 0, HeldCoastOctaves);
        if (hold < 1 && coastOctaves > HeldCoastOctaves)
        {
            coastNoise += (1 - hold) * (noise.Fbm(lat, lon, design.CoastWavelengthKm, 0, coastOctaves) - coastNoise);
        }

        double coastBand = 1 + (FreeCoastBand * leadHere);
        double score = -needKm * 4;
        int owner = -1;
        for (int k = 0; k < layout.Land.Count; k++)
        {
            LandFeature land = layout.Land[k];
            double s = land.Outline.SignedKm(lat, lon, kmPerDegree, needKm) + (land.BandKm * coastBand * coastNoise);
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

        (double belts, double landBelts) = BeltUplift(lat, lon, leadHere, free);
        double upland = 0;
        if (free > 0)
        {
            // One field for the coast and the heights: ranges push headlands out, uplands swell the land, low ground floods
            // into gulfs, and a rough fractal frays what is left. Small land moves less, so isles stay isles.
            double share = owner >= 0 ? Math.Clamp(layout.Land[owner].BandKm / design.CoastBandKm, 0.15, 1.5) : 1;
            upland = noise.Fbm(lat, lon, UplandWavelengthKm, 91.0, 5) + (UplandRidgedShare * ((2 * noise.Ridged(lat, lon, UplandRidgedWavelengthKm, 93.0)) - 1));
            double fray = noise.Fbm(lat, lon, SmudgeCoastWavelengthKm, 89.0, SmudgeCoastOctaves, SmudgeCoastGain);
            score += free * ((share * ((SmudgeCoastKm * fray) + (UplandPushKm * upland))) + (BeltPushKmPerMetre * landBelts));
        }

        bool landHere = score > 0;
        double dryness = 0;
        double lift = 0;
        double plateau = 0, plateauWeight = 0;
        foreach (AreaFeature area in layout.Areas)
        {
            double d = Geo.LocalKm(lat, lon, area.Lat, area.Lon, kmPerDegree);
            if (d >= area.RadiusKm * 1.3) continue;
            d *= 1 + ((AreaEdgeNoise + (SmudgeAreaEdge * free)) * noise.Fbm(lat, lon, Math.Max(area.RadiusKm * 0.8, 150), 23.0));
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

        double elevation;
        if (landHere)
        {
            // The lowland rises steadily inland (so interiors drain to the coasts) under rolling hills.
            double ramp = Math.Sqrt(Math.Clamp(score / design.ShoreRampKm, 0, 1));
            double shore = Geo.Smoothstep(0, CoastHillsKm, score);
            double hills = noise.Fbm01(lat, lon, HillWavelengthKm, 17.3);
            elevation = (design.LowlandPeak * ((RampShare * ramp) + ((1 - RampShare) * hills * shore))) + (lift * design.LowlandPeak * Math.Max(shore, 0.3)) + 4;
            elevation += belts;
            if (free > 0) elevation += free * UplandMetres * Math.Max(upland, -UplandSink) * Math.Max(shore, 0.3);
            if (plateauWeight > 0)
            {
                double top = plateau * (0.97 + (0.06 * noise.Fbm01(lat, lon, 300, 5.1)));
                elevation = Geo.Lerp(elevation, Math.Max(elevation, top), plateauWeight);
            }

            elevation = Math.Max(elevation, PeakHeight(trueLat, trueLon, free));
            elevation = Math.Max(elevation, 2);
        }
        else
        {
            double shelf = design.ShelfKm, slope = SlopeKm;
            if (freedom > 0)
            {
                shelf *= 1 + (FreeShelf * leadHere * noise.Fbm(lat, lon, FreeShelfWavelengthKm, 79.0, 4));
                slope *= 1 + (FreeShelf * leadHere * noise.Fbm(lat, lon, FreeShelfWavelengthKm, 83.0, 4));
                if (free > 0)
                {
                    shelf *= Math.Exp(SmudgeShelf * free * noise.Fbm(lat, lon, FreeShelfWavelengthKm, 105.0, 7, SmudgeCoastGain));
                    slope *= 1 - (SmudgeSlope * free);
                }
            }

            double fall = Geo.Smoothstep(shelf, shelf + slope, -score);
            double floor = (ShelfDepth + ((design.AbyssMetres - ShelfDepth) * fall)) * (0.85 + (0.3 * noise.Fbm01(lat, lon, 2400, 3.7)));
            elevation = Math.Min(SeamountCeiling, -floor + (SeamountShare * belts));
        }

        return new Ground(landHere, score, elevation, owner, dryness);
    }

    /// <summary>The belts' uplift here, all of them and only those on land, under this point's own (held) freedom.</summary>
    private (double All, double OnLand) BeltUplift(double lat, double lon, double lead, double smudge)
    {
        double sum = 0, landSum = 0;
        double qLat = lat, qLon = lon;
        if (smudge > 0)
        {
            // Bend the belts locally, so crests wander and throw spurs instead of following their lines.
            double north = SpurKm * smudge * noise.Fbm(lat, lon, SpurWavelengthKm, 95.0, 3);
            double east = SpurKm * smudge * noise.Fbm(lat, lon, SpurWavelengthKm, 97.0, 3);
            qLat = Math.Clamp(lat + (north / kmPerDegree), -89.9, 89.9);
            qLon = Geo.WrapLon(lon + (east / (kmPerDegree * Math.Max(0.05, Math.Cos(lat * Geo.DegToRad)))));
        }

        for (int b = 0; b < layout.Belts.Count; b++)
        {
            BeltFeature belt = layout.Belts[b];
            (double km, double crest) = belt.Line.Nearest(qLat, qLon, kmPerDegree, beltNeedKm);
            double halfWidth = belt.HalfWidthKm * (1 + (SmudgeBeltWidth * smudge));
            if (lead > 0)
            {
                halfWidth *= 1 + (BeltWidthVary * lead * noise.Fbm(lat, lon, BeltVaryWavelengthKm, 67.0, 3));
                crest *= 1 + (BeltCrestVary * lead * noise.Fbm(lat, lon, BeltVaryWavelengthKm, 63.0, 3));
            }

            if (smudge > 0) crest *= 1 - (MassifShare * smudge * (1 - noise.Fbm01(lat, lon, MassifWavelengthKm, 99.0 + b)));
            double u = 0;
            if (km < halfWidth)
            {
                double x = km / halfWidth;
                double profile = Math.Pow(1 - (x * x), belt.Sharpness);
                double rough = noise.Ridged(lat, lon, Math.Max(belt.HalfWidthKm * 0.9, 60), 11.0);
                u = crest * profile * (1 - (belt.Ruggedness * 0.4 * (1 - rough)));
            }

            if (smudge > 0 && km < halfWidth * FoothillWidth)
            {
                double x = km / (halfWidth * FoothillWidth);
                double hills = noise.Fbm01(lat, lon, belt.HalfWidthKm * 0.7, 101.0);
                u = Math.Max(u, crest * FoothillShare * smudge * (1 - (x * x)) * (1 - (x * x)) * hills);
            }

            if (u <= 0) continue;
            double p = Math.Pow(u, BeltBlendPower);
            sum += p;
            if (beltOnLand[b]) landSum += p;
        }

        return (Math.Pow(sum, 1 / BeltBlendPower), Math.Pow(landSum, 1 / BeltBlendPower));
    }

    private double PeakHeight(double lat, double lon, double smudge)
    {
        double best = 0;
        foreach (PeakFeature peak in layout.Peaks)
        {
            double d = Geo.LocalKm(lat, lon, peak.Lat, peak.Lon, kmPerDegree);
            if (d >= peak.RadiusKm * (1 + SmudgePeakEdge)) continue;
            // Smudged, the footprint is ragged (never at the summit itself, so the peak stays where it was placed).
            if (smudge > 0) d *= 1 + (SmudgePeakEdge * smudge * Math.Min(1, d / (peak.RadiusKm * 0.3)) * noise.Fbm(lat, lon, peak.RadiusKm * 0.6, 103.0, 4));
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
        Hold = new float[grid.Count];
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
                Hold[c] = (float)model.HoldAt(lat, grid.Lon(i));
            }
        });
    }

    internal bool[] Land { get; }

    internal float[] Elevation { get; }

    internal float[] Score { get; }

    internal int[] Owner { get; }

    internal float[] Dryness { get; }

    /// <summary>How firmly each cell is held to the design (see <see cref="ReliefModel.HoldAt"/>).</summary>
    internal float[] Hold { get; }
}
