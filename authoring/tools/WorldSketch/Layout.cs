namespace WorldSketch;

/// <summary>Maps the peninsula design's [x, z] (x east, z south, -1 to 1) onto the globe and back.</summary>
internal sealed class PeninsulaFrame(double lat, double lon, double sizeKm, double bearing, double kmPerDegree)
{
    private readonly double sin = Math.Sin(bearing * Geo.DegToRad);
    private readonly double cos = Math.Cos(bearing * Geo.DegToRad);
    private readonly double half = sizeKm / 2;
    private readonly double lonKm = kmPerDegree * Math.Cos(lat * Geo.DegToRad);

    internal double Lat => lat;

    internal double Lon => lon;

    internal double SizeKm => sizeKm;

    internal double Bearing => bearing;

    /// <summary>Design kilometres per design unit.</summary>
    internal double HalfKm => half;

    internal (double Lat, double Lon) ToGlobe(double x, double z)
    {
        double designEast = x * half, designNorth = -z * half;
        double east = (designEast * cos) + (designNorth * sin);
        double north = (-designEast * sin) + (designNorth * cos);
        return (lat + (north / kmPerDegree), Geo.WrapLon(lon + (east / lonKm)));
    }

    internal (double X, double Z) ToDesign(double pLat, double pLon)
    {
        double north = (pLat - lat) * kmPerDegree;
        double east = Geo.LonDelta(lon, pLon) * lonKm;
        double designEast = (east * cos) - (north * sin);
        double designNorth = (east * sin) + (north * cos);
        return (designEast / half, -designNorth / half);
    }

    /// <summary>A true bearing of a bearing in the design's frame.</summary>
    internal double TrueBearing(double designBearing) => ((designBearing + bearing) % 360 + 360) % 360;
}

internal sealed record LandFeature(string Name, Outline Outline, double BandKm, double Chaos, bool Label, string Source);

internal sealed record ZoneFeature(string Name, Outline Outline, bool Land);

internal sealed record BeltFeature(string Name, Polyline Line, double HalfWidthKm, double Sharpness, double Ruggedness, string Source);

internal sealed record PeakFeature(string Name, string Kind, double Lat, double Lon, double Height, double RadiusKm, double Flank);

internal sealed record AreaFeature(string Name, double Lat, double Lon, double RadiusKm, double Lift, double? Height, double Dryness);

internal sealed record BandFeature(string Name, Polyline Line, double HalfWidthKm, double Strength, double CoastFadeKm = 0);

internal sealed record SiteFeature(string Name, string Kind, double Lat, double Lon, bool InPeninsula = false);

/// <summary>Everything the sketch draws its world from, in globe coordinates: the design, the seeded continents and the peninsula.</summary>
internal sealed class WorldLayout
{
    internal List<LandFeature> Land { get; } = [];

    internal List<ZoneFeature> Zones { get; } = [];

    internal List<BeltFeature> Belts { get; } = [];

    internal List<PeakFeature> Peaks { get; } = [];

    internal List<AreaFeature> Areas { get; } = [];

    internal List<BandFeature> Blackouts { get; } = [];

    internal List<BandFeature> Wards { get; } = [];

    internal List<SiteFeature> Sites { get; } = [];

    internal PeninsulaFrame? Frame { get; private set; }

    internal PeninsulaDesign? Peninsula { get; private set; }

    /// <summary>The peninsula's own outline (the playable land), on the globe.</summary>
    internal Outline? PeninsulaOutline { get; private set; }

    internal Outline? Neck { get; private set; }

    internal List<(double Lat, double Lon)> Frontier { get; } = [];

    internal static WorldLayout Build(WorldDesign design, int seed, string repoRoot, double cellKm, List<string> notes)
    {
        WorldLayout layout = new();
        double kmPerDegree = design.RadiusKm * Geo.DegToRad;
        foreach (DesignLand land in design.Land)
        {
            layout.Land.Add(new(land.Name, new Outline(LatLons(land.Points)), land.CoastBandKm ?? design.CoastBandKm, land.Chaos, land.Label, "design"));
        }

        foreach (DesignZone zone in design.Fixed) layout.Zones.Add(new(zone.Name, new Outline(LatLons(zone.Points)), zone.Land));
        foreach (DesignBelt belt in design.Belts)
        {
            layout.Belts.Add(new(belt.Name, new Polyline(Valued(belt.Points)), Math.Max(belt.HalfWidthKm, cellKm), belt.Sharpness, belt.Ruggedness, "design"));
        }

        foreach (DesignPeak peak in design.Peaks)
        {
            layout.Peaks.Add(new(peak.Name, peak.Kind, peak.At[0], peak.At[1], peak.Height, Math.Max(peak.RadiusKm, 1.5 * cellKm), peak.Flank));
        }

        foreach (DesignArea area in design.Areas)
        {
            layout.Areas.Add(new(area.Name, area.At[0], area.At[1], area.RadiusKm, area.Lift, area.Height, area.Dryness));
        }

        if (design.Peninsula is { } placement) layout.PlacePeninsula(placement, repoRoot, kmPerDegree, cellKm, notes);
        if (design.Random is { } random) layout.SeedContinents(random, seed, design, kmPerDegree, notes);

        foreach (DesignBand band in design.Blackouts)
        {
            layout.Blackouts.Add(new(band.Name, new Polyline(Valued(band.Points, 1)), band.HalfWidthKm, band.Strength, band.CoastFadeKm));
        }

        foreach (DesignWard ward in design.Chaos.Wards)
        {
            List<(double, double, double)> points = [.. Valued(ward.Points, 1)];
            if (ward.DesignPoints.Count > 0)
            {
                if (layout.Frame is null) throw new InvalidDataException($"Ward {ward.Name} has design points but the world places no peninsula.");
                points.AddRange(ward.DesignPoints.Select(p =>
                {
                    (double la, double lo) = layout.Frame.ToGlobe(p[0], p[1]);
                    return (la, lo, 1.0);
                }));
            }

            layout.Wards.Add(new(ward.Name, new Polyline(points), Math.Max(ward.HalfWidthKm, 0.6 * cellKm), ward.Strength));
        }

        foreach (DesignSite site in design.Sites)
        {
            if (site.At is { } at)
            {
                layout.Sites.Add(new(site.Name, site.Kind, at[0], at[1]));
            }
            else if (site.Design is { } xz && layout.Frame is { } frame)
            {
                (double la, double lo) = frame.ToGlobe(xz[0], xz[1]);
                layout.Sites.Add(new(site.Name, site.Kind, la, lo, true));
            }
            else
            {
                throw new InvalidDataException($"Site {site.Name} needs At, or Design with a placed peninsula.");
            }
        }

        return layout;
    }

    private void PlacePeninsula(DesignPeninsula placement, string repoRoot, double kmPerDegree, double cellKm, List<string> notes)
    {
        string path = Path.IsPathRooted(placement.Design) ? placement.Design : Path.Combine(repoRoot, placement.Design);
        PeninsulaDesign design = PeninsulaDesign.Load(path);
        PeninsulaFrame frame = new(placement.At[0], placement.At[1], placement.SizeKm, placement.Bearing, kmPerDegree);
        Frame = frame;
        Peninsula = design;
        double half = frame.HalfKm;
        double band = Math.Max(design.CoastBand * half * 0.5, 0.3 * cellKm);
        foreach (PeninsulaLand land in design.Land)
        {
            Outline outline = new([.. land.Points.Select(p => frame.ToGlobe(p[0], p[1]))]);
            Land.Add(new(land.Name, outline, band, land.Forbidden ? placement.MainlandChaos : 0, false, "peninsula"));
            if (!land.Forbidden && PeninsulaOutline is null) PeninsulaOutline = outline;
        }

        foreach (PeninsulaZone zone in design.Fixed)
        {
            Zones.Add(new(zone.Name, new Outline([.. zone.Points.Select(p => frame.ToGlobe(p[0], p[1]))]), zone.Land));
        }

        if (design.Neck.Count >= 3) Neck = new Outline([.. design.Neck.Select(p => frame.ToGlobe(p[0], p[1]))]);
        Frontier.AddRange(design.Frontier.Select(p => frame.ToGlobe(p[0], p[1])));
        int widened = 0;
        foreach (PeninsulaBelt belt in design.Belts)
        {
            double halfWidth = belt.HalfWidth * half;
            if (halfWidth < 0.8 * cellKm) widened++;
            Polyline line = new([.. belt.Points.Select(p =>
            {
                (double la, double lo) = frame.ToGlobe(p[0], p[1]);
                return (la, lo, p[2]);
            })]);
            Belts.Add(new(belt.Name, line, Math.Max(halfWidth, 0.8 * cellKm), belt.Sharpness, belt.Ruggedness, "peninsula"));
        }

        foreach (PeninsulaPeak peak in design.Peaks)
        {
            (double la, double lo) = frame.ToGlobe(peak.At[0], peak.At[1]);
            Peaks.Add(new(peak.Name, peak.Kind, la, lo, peak.Height, Math.Max(peak.Radius * half, 1.2 * cellKm), peak.Flank));
        }

        foreach (PeninsulaArea area in design.Areas)
        {
            (double la, double lo) = frame.ToGlobe(area.At[0], area.At[1]);
            Areas.Add(new(area.Name, la, lo, Math.Max(area.Radius * half, cellKm), area.Lift, area.Height, area.Dryness));
        }

        if (widened > 0)
        {
            notes.Add($"{widened} of the peninsula's {design.Belts.Count} belts are narrower than the grid resolves; they are drawn {0.8 * cellKm:0} km half-wide.");
        }
    }

    private void SeedContinents(DesignRandom random, int seed, WorldDesign design, double kmPerDegree, List<string> notes)
    {
        Random rng = new(random.Seed ?? seed * 7919);
        List<(double Lat, double Lon, double Km)> taken = [.. Land.Select(l => Cap(l.Outline, kmPerDegree))];
        int placed = 0;
        for (int attempt = 0; attempt < 4000 && placed < random.Count; attempt++)
        {
            double radius = Geo.Lerp(random.MinRadiusKm, random.MaxRadiusKm, rng.NextDouble());
            double sinLat = Geo.Lerp(-1, 1, rng.NextDouble());
            double lat = Math.Asin(sinLat) / Geo.DegToRad;
            if (Math.Abs(lat) + (radius / kmPerDegree * 0.6) > random.MaxLatitude) continue;
            double lon = Geo.Lerp(-180, 180, rng.NextDouble());
            bool clear = taken.All(t => Geo.GreatCircleKm(lat, lon, t.Lat, t.Lon, design.RadiusKm) > t.Km + radius + random.ClearKm);
            if (!clear) continue;
            placed++;
            double aspect = Geo.Lerp(1.2, 2.4, rng.NextDouble());
            double angle = rng.NextDouble() * Math.PI;
            List<(double, double)> ring = [];
            const int Vertices = 28;
            double phase = rng.NextDouble() * 10;
            for (int k = 0; k < Vertices; k++)
            {
                double a = 2 * Math.PI * k / Vertices;
                double wobble = 1 + (0.22 * Math.Sin((3 * a) + phase)) + (0.12 * Math.Sin((5 * a) + (2 * phase))) + (0.15 * ((rng.NextDouble() * 2) - 1));
                double ex = Math.Cos(a) * Math.Sqrt(aspect), ny = Math.Sin(a) / Math.Sqrt(aspect);
                double east = radius * wobble * ((ex * Math.Cos(angle)) - (ny * Math.Sin(angle)));
                double north = radius * wobble * ((ex * Math.Sin(angle)) + (ny * Math.Cos(angle)));
                double vLat = Math.Clamp(lat + (north / kmPerDegree), -85, 85);
                double vLon = lon + (east / (kmPerDegree * Math.Max(0.15, Math.Cos(vLat * Geo.DegToRad))));
                ring.Add((vLat, Geo.WrapLon(vLon)));
            }

            string name = $"Seeded continent {placed}";
            Land.Add(new(name, new Outline(ring), design.CoastBandKm, 0, true, "random"));
            taken.Add((lat, lon, radius * Math.Sqrt(aspect) * 1.3));
            if (random.Ranges)
            {
                // One range along the continent's long axis, set off its middle, like a collision belt along a margin.
                double offset = Geo.Lerp(-0.45, 0.45, rng.NextDouble()) * radius / Math.Sqrt(aspect);
                double crest = Geo.Lerp(2500, 6000, rng.NextDouble());
                List<(double, double, double)> line = [];
                for (int k = -3; k <= 3; k++)
                {
                    double along = k / 3.0 * radius * Math.Sqrt(aspect) * 0.75;
                    double bend = Math.Sin((k * 0.7) + phase) * radius * 0.12;
                    double east = (along * Math.Cos(angle)) - ((offset + bend) * Math.Sin(angle));
                    double north = (along * Math.Sin(angle)) + ((offset + bend) * Math.Cos(angle));
                    double vLat = Math.Clamp(lat + (north / kmPerDegree), -85, 85);
                    double vLon = lon + (east / (kmPerDegree * Math.Max(0.15, Math.Cos(vLat * Geo.DegToRad))));
                    line.Add((vLat, Geo.WrapLon(vLon), crest * (1 - (0.35 * Math.Abs(k) / 3.0))));
                }

                Belts.Add(new($"{name}'s range", new Polyline(line), Geo.Lerp(140, 320, rng.NextDouble()), 1.2, 0.6, "random"));
            }
        }

        if (placed < random.Count) notes.Add($"Only {placed} of {random.Count} seeded continents found room clear of the designed land.");
    }

    /// <summary>A cap about an outline: its centre and the farthest vertex's distance.</summary>
    private static (double Lat, double Lon, double Km) Cap(Outline outline, double kmPerDegree)
    {
        double radiusKm = kmPerDegree / Geo.DegToRad;
        double far = outline.Ring().Max(p => Geo.GreatCircleKm(outline.CentreLat, outline.CentreLon, p.Lat, p.Lon, radiusKm));
        return (outline.CentreLat, outline.CentreLon, far);
    }

    private static List<(double Lat, double Lon)> LatLons(IReadOnlyList<double[]> points) => [.. points.Select(p => (p[0], p[1]))];

    private static List<(double Lat, double Lon, double Value)> Valued(IReadOnlyList<double[]> points, double fallback = 0) =>
        [.. points.Select(p => (p[0], p[1], p.Length > 2 ? p[2] : fallback))];
}
