namespace WorldSketch;

using Rgb = (double R, double G, double B);

/// <summary>An equirectangular window on the globe, at a pixel size; the whole-globe view wraps east-west.</summary>
internal sealed class MapView(double west, double lonSpan, double north, double latSpan, int width, int height, bool wraps)
{
    internal int Width => width;

    internal int Height => height;

    internal bool Wraps => wraps;

    internal double PixelsPerDegreeLon => width / lonSpan;

    internal double PixelsPerDegreeLat => height / latSpan;

    internal double X(double lon) => (wraps
        ? (((lon - west) % 360) + 360) % 360
        : Geo.LonDelta(west + (lonSpan / 2), lon) + (lonSpan / 2)) * width / lonSpan;

    internal double Y(double lat) => (north - lat) * height / latSpan;

    internal (double Lat, double Lon) Unproject(double x, double y) =>
        (north - (y * latSpan / height), Geo.WrapLon(west + (x * lonSpan / width)));

    /// <summary>Kilometres a pixel spans east and north at a latitude.</summary>
    internal (double East, double North) PixelKm(double lat, double kmPerDegree) =>
        (lonSpan / width * kmPerDegree * Math.Max(0.02, Math.Cos(lat * Geo.DegToRad)), latSpan / height * kmPerDegree);
}

/// <summary>Everything a picture may read.</summary>
internal sealed record Sketch(
    WorldDesign Design, int Seed, Grid Grid, WorldLayout Layout, ReliefModel Model, ReliefGrid Relief, Climate Climate,
    Drainage Drainage, WanderingLayers Wandering, GlobeNames Names)
{
    /// <summary>A landmass's name on the maps: its label's, a seeded continent's from the pool, else its design name.</summary>
    internal string LandName(LandFeature land) =>
        land.Source == "random" && int.TryParse(land.Name.AsSpan(land.Name.LastIndexOf(' ') + 1), out int n) ? Names.Seeded(n) : Names.Of("land", land.Name);
}

/// <summary>The sketch's pictures.</summary>
internal static class Render
{
    private static readonly Rgb Shallow = (0.30, 0.52, 0.68);
    private static readonly Rgb Deep = (0.09, 0.19, 0.36);
    private static readonly Rgb LakeColour = (0.26, 0.50, 0.70);
    private static readonly Rgb SaltColour = (0.86, 0.83, 0.74);
    private static readonly Rgb SaltLakeColour = (0.36, 0.62, 0.66);
    private static readonly Rgb RiverColour = (0.20, 0.42, 0.68);
    private static readonly Rgb Rock = (0.60, 0.57, 0.53);
    private static readonly Rgb Snow = (0.95, 0.96, 0.98);
    private static readonly Rgb ChaosColour = (0.55, 0.06, 0.32);
    private static readonly Rgb BlackoutColour = (0.92, 0.35, 0.92);
    /// <summary>How far, in line widths, a group's name may stand from its members' middle.</summary>
    private const double GroupLabelReachLines = 12;

    private static readonly Rgb BlackoutLabelColour = (1, 0.75, 1);
    private static readonly Rgb SeaLabelColour = (0.75, 0.88, 1);
    private static readonly Rgb BeltLabelColour = (1, 0.86, 0.7);
    private static readonly Rgb WardLabelColour = (0.85, 0.78, 1);
    private static readonly Rgb TowerLabelColour = (1, 0.9, 0.6);
    private static readonly Rgb AreaLabelColour = (0.95, 0.95, 0.82);
    private static readonly Rgb RouteLabelColour = (1, 0.95, 0.6);
    private static readonly Rgb White = (1, 1, 1);
    private static readonly Rgb OutlineColour = (0.98, 0.98, 0.94);
    private static readonly Rgb BeltColour = (0.62, 0.36, 0.16);
    private static readonly Rgb PeninsulaColour = (0.95, 0.20, 0.15);
    private static readonly Rgb NeckColour = (1.0, 0.62, 0.10);
    private static readonly Rgb WardColour = (0.65, 0.45, 1.0);
    private static readonly Rgb RouteColour = (1.0, 0.90, 0.25);
    // The bitmap font's glyphs are seven pixels tall at scale 1.
    private const int LabelHeight = 7;
    private static readonly Rgb TowerColour = (1.0, 0.78, 0.20);
    private static readonly Rgb GridColour = (0.85, 0.85, 0.85);
    private const double LapseCPerKm = 6.5;
    private const double RiverMinM3s = 800;
    private const double RiverMinBasinKm2 = 60000;

    /// <summary>The relief at a view's pixel resolution: biomes, rock and snow, sea depth, hillshade, lakes and rivers.</summary>
    /// <remarks>With <paramref name="detail"/>, the land's height is the detailed globe's and its rivers are drawn.</remarks>
    internal static Image Relief(Sketch s, MapView view, double exaggeration, DetailedRelief? detail = null)
    {
        Grid grid = s.Grid;
        int w = view.Width, h = view.Height;
        Image image = new(w, h);
        double[] height = new double[w * h];
        bool[] land = new bool[w * h];
        float[] ground = new float[grid.Count];
        float[] lake = new float[grid.Count], salt = new float[grid.Count], pan = new float[grid.Count];
        for (int c = 0; c < grid.Count; c++)
        {
            ground[c] = s.Relief.Land[c] ? Math.Max(0, s.Relief.Elevation[c]) : 0;
            if (s.Drainage.DryFloor[c]) pan[c] = 1;
            int id = s.Drainage.LakeId[c];
            if (id < 0) continue;
            if (s.Drainage.Lakes[id].Closed) salt[c] = 1;
            else lake[c] = 1;
        }

        Rgb[] colour = new Rgb[w * h];
        Parallel.For(0, h, y =>
        {
            for (int x = 0; x < w; x++)
            {
                (double lat, double lon) = view.Unproject(x + 0.5, y + 0.5);
                Ground g = s.Model.Sample(lat, lon);
                if (detail is not null && g.Land) g = g with { Elevation = detail.HeightAt(lat, lon, true) };
                int p = (y * w) + x;
                height[p] = g.Elevation;
                land[p] = g.Land;
                (double fi, double fj) = grid.Fraction(lat, lon);
                double temperature = grid.Sample(s.Climate.Temperature, fi, fj);
                if (g.Land) temperature += LapseCPerKm * (grid.Sample(ground, fi, fj) - Math.Max(0, g.Elevation)) / 1000;
                double rain = grid.Sample(s.Climate.Rain, fi, fj);
                (double warmer, double wetter) = s.Model.Jitter(lat, lon);
                temperature += warmer;
                rain *= wetter;
                Biome biome = Biomes.Classify(g.Land, temperature, rain, g.Elevation);
                Rgb c;
                if (!g.Land)
                {
                    c = biome == Biome.SeaIce ? Biomes.Colour(Biome.SeaIce) : Mix(Shallow, Deep, Geo.Smoothstep(0, 4200, -g.Elevation));
                }
                else
                {
                    c = Biomes.Colour(biome);
                    c = Mix(c, Rock, 0.65 * Geo.Smoothstep(2800, 5500, g.Elevation));
                    if (temperature < -5 && g.Elevation > 1500) c = Mix(c, Snow, Geo.Smoothstep(-5, -12, temperature));
                    if (biome != Biome.IceCap)
                    {
                        c = Mix(c, SaltColour, 0.55 * Geo.Smoothstep(0.3, 0.8, grid.Sample(pan, fi, fj)));
                        if (grid.Sample(salt, fi, fj) > 0.5) c = SaltLakeColour;
                        else if (grid.Sample(lake, fi, fj) > 0.5) c = LakeColour;
                    }
                }

                colour[p] = c;
            }
        });

        Parallel.For(0, h, y =>
        {
            (double lat, _) = view.Unproject(0, y + 0.5);
            (double eastKm, double northKm) = view.PixelKm(lat, grid.KmPerDegree);
            for (int x = 0; x < w; x++)
            {
                int p = (y * w) + x;
                int xl = view.Wraps ? (x + w - 1) % w : Math.Max(0, x - 1), xr = view.Wraps ? (x + 1) % w : Math.Min(w - 1, x + 1);
                int yu = Math.Max(0, y - 1), yd = Math.Min(h - 1, y + 1);
                double Height(int q) => land[p] ? Math.Max(0, height[q]) : Math.Min(0, height[q]);
                int span = xr - xl + (xr < xl ? w : 0);
                double dzdx = (Height((y * w) + xr) - Height((y * w) + xl)) / (Math.Max(1, span) * eastKm * 1000);
                double dzdy = (Height((yu * w) + x) - Height((yd * w) + x)) / (Math.Max(1, yd - yu) * northKm * 1000);
                double e = land[p] ? exaggeration : exaggeration * 0.25;
                double nx = -dzdx * e, ny = -dzdy * e;
                double shade = ((-nx + ny) / Math.Sqrt(2) + 1) / Math.Sqrt((nx * nx) + (ny * ny) + 1);
                double factor = Math.Clamp(0.25 + (0.75 * shade), 0.45, 1.35);
                Rgb c = colour[p];
                image.Set(x, y, (c.R * factor, c.G * factor, c.B * factor));
            }
        });

        if (detail is null) DrawRivers(s, view, image);
        else DrawRivers(detail, view, image);
        return image;
    }

    private static void DrawRivers(DetailedRelief detail, MapView view, Image image)
    {
        Grid grid = detail.Grid;
        double scale = view.PixelsPerDegreeLat * grid.DegreesPerCell;
        for (int c = 0; c < grid.Count; c++)
        {
            double q = detail.Discharge[c];
            int r = detail.Receiver[c];
            if (!detail.Land[c] || r < 0 || detail.Lake[c] || detail.Sink[c] || q < DetailedRelief.RiverMinM3s || detail.BasinKm2[c] < DetailedRelief.RiverMinBasinKm2) continue;
            (int ci, int cj) = grid.Cell(c);
            (int ri, int rj) = grid.Cell(r);
            double lat0 = grid.Lat(cj), lon0 = grid.Lon(ci);
            double lat1 = grid.Lat(rj), lon1 = lon0 + Geo.LonDelta(lon0, grid.Lon(ri));
            double width = Math.Clamp(0.3 + (0.45 * Math.Log10(q / DetailedRelief.RiverMinM3s)), 0.3, 1.6) * Math.Clamp(scale, 0.8, 4);
            Segment(image, view, lat0, lon0, lat1, lon1, RiverColour, width, 0, Math.Clamp(0.55 + (0.25 * Math.Log10(q / DetailedRelief.RiverMinM3s)), 0.55, 1));
        }
    }

    /// <summary>The detailed globe as an atlas: its relief with the graticule, peaks, crossings, names and sites.</summary>
    internal static Image Atlas(Sketch s, MapView view, Image relief, int textScale, double line)
    {
        Image image = new(view.Width, view.Height);
        image.Paste(relief, 0, 0);
        Graticule(image, view, textScale, line);
        foreach (PeakFeature peak in s.Layout.Peaks.Where(p => p.Kind == "AncientTower"))
        {
            Draw.Triangle(image, view.X(peak.Lon), view.Y(peak.Lat), 2 + (1.5 * line), TowerColour, Draw.Ink);
        }

        Grid grid = s.Grid;
        foreach (Route route in s.Wandering.Routes)
        {
            Path(image, view, route.Cells.Select(c => (grid.Lat(c / grid.Width), grid.Lon(c % grid.Width))), RouteColour, line, 5 * line);
        }

        if (s.Layout.PeninsulaOutline is { } outline) Path(image, view, outline.Ring(), (1, 0.85, 0.8), line * 0.7);
        Sites(s, view, image, Labels(s, view, image, line, textScale), line, textScale);
        return image;
    }

    private static void DrawRivers(Sketch s, MapView view, Image image)
    {
        Grid grid = s.Grid;
        double scale = view.PixelsPerDegreeLat * grid.DegreesPerCell;
        for (int c = 0; c < grid.Count; c++)
        {
            double q = s.Drainage.Discharge[c];
            int r = s.Drainage.Receiver[c];
            if (!s.Relief.Land[c] || q < RiverMinM3s || s.Drainage.BasinKm2[c] < RiverMinBasinKm2 || r < 0 || s.Drainage.LakeId[c] >= 0 || s.Drainage.ClosedBasin[c]) continue;
            (int ci, int cj) = grid.Cell(c);
            (int ri, int rj) = grid.Cell(r);
            double lat0 = grid.Lat(cj), lon0 = grid.Lon(ci);
            double lat1 = grid.Lat(rj), lon1 = lon0 + Geo.LonDelta(lon0, grid.Lon(ri));
            double width = Math.Clamp(0.35 + (0.5 * Math.Log10(q / RiverMinM3s)), 0.35, 1.6) * Math.Clamp(scale * 0.5, 0.8, 3);
            Segment(image, view, lat0, lon0, lat1, lon1, RiverColour, width);
        }
    }

    /// <summary>A segment between two points whose longitudes are already continuous, repeated across the seam.</summary>
    private static void Segment(Image image, MapView view, double lat0, double lon0, double lat1, double lon1, Rgb colour, double width, double dash = 0, double alpha = 1)
    {
        double x0 = view.X(lon0), y0 = view.Y(lat0);
        double x1 = x0 + ((lon1 - lon0) * view.PixelsPerDegreeLon), y1 = view.Y(lat1);
        Draw.Line(image, x0, y0, x1, y1, colour, width, dash, alpha);
        if (!view.Wraps) return;
        if (Math.Min(x0, x1) < 0) Draw.Line(image, x0 + view.Width, y0, x1 + view.Width, y1, colour, width, dash, alpha);
        if (Math.Max(x0, x1) >= view.Width) Draw.Line(image, x0 - view.Width, y0, x1 - view.Width, y1, colour, width, dash, alpha);
    }

    private static void Path(Image image, MapView view, IEnumerable<(double Lat, double Lon)> points, Rgb colour, double width, double dash = 0, bool closed = false)
    {
        List<(double Lat, double Lon)> list = [.. points];
        if (closed && list.Count > 2) list.Add(list[0]);
        double lonPrev = list.Count > 0 ? list[0].Lon : 0;
        for (int k = 1; k < list.Count; k++)
        {
            double lon1 = lonPrev + Geo.LonDelta(lonPrev, list[k].Lon);
            Segment(image, view, list[k - 1].Lat, lonPrev, list[k].Lat, lon1, colour, width, dash);
            lonPrev = lon1;
        }
    }

    /// <summary>The relief with every name from the names file on it (#11520), and no design lines.</summary>
    internal static Image Named(Sketch s, MapView view, Image relief, int textScale, double line)
    {
        Image image = new(view.Width, view.Height);
        image.Paste(relief, 0, 0);
        Names(s, view, image, line, textScale);
        return image;
    }

    /// <summary>Every name on a picture (#11520): lands, seas, bands, groups, the peninsula, named features, then sites.</summary>
    private static void Names(Sketch s, MapView view, Image image, double line, int textScale) =>
        Sites(s, view, image, Labels(s, view, image, line, textScale), line, textScale);

    /// <summary>
    /// Names on each half of a two-panel world picture at grid resolution (climate, chaos): each panel is the whole world,
    /// so each gets the names as the world map does.
    /// </summary>
    private static void PanelNames(Sketch s, Image image, int panels)
    {
        int w = image.Width / panels, h = image.Height;
        MapView view = new(-180, 360, 90, 180, w, h, true);
        for (int panel = 0; panel < panels; panel++)
        {
            Image part = image.Crop(panel * w, 0, w, h);
            Names(s, view, part, 1, 1);
            image.Paste(part, panel * w, 0);
        }
    }

    /// <summary>The relief with the design drawn over it: outlines, belts, peaks, the peninsula's box, chaos, blackouts, crossings, sites and names.</summary>
    internal static Image Design(Sketch s, MapView view, Image relief, int textScale, double line)
    {
        Image image = new(view.Width, view.Height);
        image.Paste(relief, 0, 0);
        Grid grid = s.Grid;
        Parallel.For(0, view.Height, y =>
        {
            for (int x = 0; x < view.Width; x++)
            {
                (double lat, double lon) = view.Unproject(x + 0.5, y + 0.5);
                (double fi, double fj) = grid.Fraction(lat, lon);
                double chaos = grid.Sample(s.Wandering.Chaos, fi, fj);
                image.Blend(x, y, ChaosColour, 0.6 * Geo.Smoothstep(0.08, 0.85, chaos));
                double blackout = grid.Sample(s.Wandering.Blackout, fi, fj);
                if (blackout > 0.15 && ((x + y) % (int)(6 * line + 2)) < Math.Max(1, (int)line)) image.Blend(x, y, BlackoutColour, Math.Min(0.9, 0.4 + blackout));
            }
        });

        Contours(image, view, grid, s.Wandering.Chaos, [0.25, 0.5, 0.75], (0.35, 0.02, 0.22), line);
        Graticule(image, view, textScale, line);

        foreach (LandFeature land in s.Layout.Land)
        {
            if (land.Source == "peninsula") continue;
            Path(image, view, land.Outline.Ring(), land.Chaos > 0 ? (1.0, 0.75, 0.85) : OutlineColour, line, 0, false);
        }

        foreach (ZoneFeature zone in s.Layout.Zones) Path(image, view, zone.Outline.Ring(), zone.Land ? (0.5, 1, 0.5) : (0.5, 0.9, 1), line, 5 * line);
        foreach (BeltFeature belt in s.Layout.Belts) Path(image, view, belt.Line.Points(), BeltColour, line * 1.6);
        foreach (BandFeature band in s.Layout.Blackouts) Path(image, view, band.Line.Points(), BlackoutColour, line, 8 * line);
        foreach (BandFeature ward in s.Layout.Wards) Path(image, view, ward.Line.Points(), WardColour, line * 1.5);
        foreach (AreaFeature area in s.Layout.Areas.Where(a => a.RadiusKm > 300))
        {
            double r = area.RadiusKm / grid.KmPerDegree * view.PixelsPerDegreeLat;
            Draw.Ring(image, view.X(area.Lon), view.Y(area.Lat), r, (0.85, 0.85, 0.7), Math.Max(1, line * 0.7), 1);
        }

        foreach (PeakFeature peak in s.Layout.Peaks)
        {
            bool tower = peak.Kind == "AncientTower";
            Draw.Triangle(image, view.X(peak.Lon), view.Y(peak.Lat), 2 + (1.5 * line), tower ? TowerColour : White, Draw.Ink);
        }

        PeninsulaMarks(s, view, image, line);
        foreach (Route route in s.Wandering.Routes)
        {
            Path(image, view, route.Cells.Select(c => (grid.Lat(c / grid.Width), grid.Lon(c % grid.Width))), RouteColour, line * 1.4, 5 * line);
        }

        Sites(s, view, image, Labels(s, view, image, line, textScale), line, textScale);
        return image;
    }

    private static void Sites(Sketch s, MapView view, Image image, List<LabelBox> placed, double line, int textScale)
    {
        foreach (SiteFeature site in s.Layout.Sites.Where(site => !view.Wraps || !site.InPeninsula))
        {
            double x = view.X(site.Lon), y = view.Y(site.Lat);
            Draw.Disc(image, x, y, 2.5 * line, Draw.Ink);
            Draw.Disc(image, x, y, 1.6 * line, site.Kind == "Port" ? RouteColour : White);
            string name = s.Names.Of("site", site.Name);
            (double left, double top) = PlaceLabel(placed, image, x, y, line, name, textScale);
            Draw.Text(image, left, top, name, White, textScale);
        }
    }

    /// <summary>A drawn label's extent, so later labels keep clear of it.</summary>
    private readonly record struct LabelBox(double Left, double Top, double Right, double Bottom)
    {
        internal bool Overlaps(LabelBox other) => Overlap(other) > 0;

        internal double Overlap(LabelBox other) =>
            Math.Max(0, Math.Min(Right, other.Right) - Math.Max(Left, other.Left)) * Math.Max(0, Math.Min(Bottom, other.Bottom) - Math.Max(Top, other.Top));
    }

    private static LabelBox BoxOf(double left, double top, string text, int textScale) =>
        new(left - (2 * textScale), top - (2 * textScale), left + Draw.TextWidth(text.ToUpperInvariant(), textScale) + (2 * textScale), top + (LabelHeight + 2) * textScale);

    /// <summary>
    /// A site label's top-left: beside its dot to the right if that is clear, else left, above, below or aslant; where
    /// none is clear, the one on the picture that overlaps the others least. `clear` keeps it at least that far from the
    /// point, past the edge of what it names.
    /// </summary>
    private static (double Left, double Top) PlaceLabel(List<LabelBox> placed, Image image, double x, double y, double line, string text, int textScale, double clear = 0)
    {
        double w = Draw.TextWidth(text.ToUpperInvariant(), textScale), h = LabelHeight * textScale, gap = Math.Max(4 * line, clear);
        (double, double)[] spots =
        [
            (x + gap, y - (h / 2)), (x - gap - w, y - (h / 2)), (x - (w / 2), y - gap - h), (x - (w / 2), y + gap),
            (x + gap, y - gap - h), (x + gap, y + gap), (x - gap - w, y - gap - h), (x - gap - w, y + gap),
        ];
        (double Left, double Top) chosen = spots[0];
        double least = double.MaxValue;
        foreach ((double left, double top) in spots)
        {
            LabelBox box = BoxOf(left, top, text, textScale);
            if (box.Left < 0 || box.Top < 0 || box.Right > image.Width || box.Bottom > image.Height) continue;
            double overlap = placed.Sum(other => box.Overlap(other));
            if (overlap >= least) continue;
            (chosen, least) = ((left, top), overlap);
            if (overlap == 0) break;
        }

        placed.Add(BoxOf(chosen.Left, chosen.Top, text, textScale));
        return chosen;
    }

    private static void PeninsulaMarks(Sketch s, MapView view, Image image, double line)
    {
        if (s.Layout.Frame is not { } frame) return;
        (double, double)[] box = [frame.ToGlobe(-1, -1), frame.ToGlobe(1, -1), frame.ToGlobe(1, 1), frame.ToGlobe(-1, 1)];
        Path(image, view, box, PeninsulaColour, line * 1.5, 0, true);
        if (s.Layout.PeninsulaOutline is { } outline) Path(image, view, outline.Ring(), (1, 0.85, 0.8), line);
        if (s.Layout.Neck is { } neck) Path(image, view, neck.Ring(), NeckColour, line * 1.3, 4 * line);
        if (s.Layout.Frontier.Count > 1) Path(image, view, s.Layout.Frontier, PeninsulaColour, line, 3 * line);
    }

    private static List<LabelBox> Labels(Sketch s, MapView view, Image image, double line, int textScale)
    {
        List<LabelBox> placed = [];
        Grid grid = s.Grid;
        for (int k = 0; k < s.Layout.Land.Count; k++)
        {
            LandFeature land = s.Layout.Land[k];
            // A group's member is named by its group (#11520) unless the names file labels it too.
            bool own = s.Names.LabelOf("land", land.Name) is { } label ? label.Shown : land.Label && s.Names.GroupOf(land.Name) is null;
            if (!own) continue;
            string name = s.LandName(land);
            int best = -1;
            double bestScore = 0;
            double minX = double.MaxValue, maxX = double.MinValue, minY = double.MaxValue, maxY = double.MinValue;
            for (int c = 0; c < grid.Count; c++)
            {
                if (s.Relief.Owner[c] != k || !s.Relief.Land[c]) continue;
                double cx = view.X(grid.Lon(c % grid.Width)), cy = view.Y(grid.Lat(c / grid.Width));
                (minX, maxX, minY, maxY) = (Math.Min(minX, cx), Math.Max(maxX, cx), Math.Min(minY, cy), Math.Max(maxY, cy));
                if (s.Relief.Score[c] <= bestScore) continue;
                bestScore = s.Relief.Score[c];
                best = c;
            }

            if (best < 0) continue;
            double x = view.X(grid.Lon(best % grid.Width)), y = view.Y(grid.Lat(best / grid.Width));
            if (x < 0 || y < 0 || x >= view.Width || y >= view.Height) continue;
            double width = Draw.TextWidth(name.ToUpperInvariant(), textScale);
            double across = Math.Max(maxX - minX, maxY - minY);
            if (across >= width)
            {
                Draw.Text(image, x, y, name, White, textScale, centre: true);
                placed.Add(BoxOf(x - (width / 2.0), y, name, textScale));
                continue;
            }

            // Land narrower than its name (an isle) is named beside itself, as a site is, rather than hidden under it.
            (double left, double top) = PlaceLabel(placed, image, (minX + maxX) / 2, (minY + maxY) / 2, line, name, textScale, (across / 2) + line);
            Draw.Text(image, left, top, name, White, textScale);
        }

        // Seas and oceans (#11520), and each Foul or blackout band where its label stands, else at its middle.
        foreach (GlobeNames.Label sea in s.Names.Seas) FreeLabel(placed, image, view, sea.At!, sea.Name, SeaLabelColour, textScale);
        foreach (BandFeature band in s.Layout.Blackouts)
        {
            if (s.Names.LabelOf("blackout", band.Name) is not { Shown: true } label) continue;
            List<(double Lat, double Lon)> points = [.. band.Line.Points()];
            (double lat, double lon) = label.At is { } at ? (at[0], at[1]) : points[points.Count / 2];
            FreeLabel(placed, image, view, [lat, lon], label.Name, BlackoutLabelColour, textScale);
        }

        // An island group (#11520) is named once, where its file says or beside the middle of its members' land.
        foreach (GlobeNames.Label group in s.Names.Groups.Where(group => group.Shown))
        {
            int[] members = [.. s.Layout.Land.Select((land, k) => (land, k)).Where(p => group.Members.Contains(p.land.Name)).Select(p => p.k)];
            double sumX = 0, sumY = 0, minX = double.MaxValue, maxX = double.MinValue, minY = double.MaxValue, maxY = double.MinValue;
            int count = 0;
            for (int c = 0; c < grid.Count; c++)
            {
                if (!s.Relief.Land[c] || !members.Contains(s.Relief.Owner[c])) continue;
                double cx = view.X(grid.Lon(c % grid.Width)), cy = view.Y(grid.Lat(c / grid.Width));
                if (cx < 0 || cy < 0 || cx >= view.Width || cy >= view.Height) continue;
                (sumX, sumY, count) = (sumX + cx, sumY + cy, count + 1);
                (minX, maxX, minY, maxY) = (Math.Min(minX, cx), Math.Max(maxX, cx), Math.Min(minY, cy), Math.Max(maxY, cy));
            }

            if (group.At is { } at)
            {
                FreeLabel(placed, image, view, at, group.Name, White, textScale);
                continue;
            }

            if (count == 0) continue;
            // Beside the members' middle, but no farther out than a site's label: a strung-out chain keeps its name close.
            double reach = Math.Min(Math.Max(maxX - minX, maxY - minY) / 2, GroupLabelReachLines * line) + line;
            (double left, double top) = PlaceLabel(placed, image, sumX / count, sumY / count, line, group.Name, textScale, reach);
            Draw.Text(image, left, top, group.Name, White, textScale);
        }

        FeatureLabels(s, view, image, placed, line, textScale);

        // On the world map only: up close, the red box marks the peninsula.
        if (view.Wraps && s.Layout.Frame is { } frame)
        {
            (double lat, double lon) = frame.ToGlobe(1.25, 0.2);
            Draw.Text(image, view.X(lon), view.Y(lat), s.Names.Peninsula, (1, 0.85, 0.8), textScale);
            placed.Add(BoxOf(view.X(lon), view.Y(lat), s.Names.Peninsula, textScale));
        }

        return placed;
    }

    /// <summary>
    /// The named features (#11520): each mountain belt, ward, tower or peak, area and crossing the names file labels is named
    /// beside it - a line at its middle, a point beside itself, an area at its centre, a crossing at its middle - or where its
    /// label says (at). A feature the file does not label stays unnamed on the maps, so the design's own working names never
    /// crowd them.
    /// </summary>
    private static void FeatureLabels(Sketch s, MapView view, Image image, List<LabelBox> placed, double line, int textScale)
    {
        void Beside(GlobeNames.Label label, (double Lat, double Lon) point, Rgb colour, double clear)
        {
            (double lat, double lon) = label.At is { } at ? (at[0], at[1]) : point;
            double x = view.X(lon), y = view.Y(lat);
            if (x < 0 || y < 0 || x >= view.Width || y >= view.Height) return;
            if (label.At is not null)
            {
                FreeLabel(placed, image, view, [lat, lon], label.Name, colour, textScale);
                return;
            }

            (double left, double top) = PlaceLabel(placed, image, x, y, line, label.Name, textScale, clear);
            Draw.Text(image, left, top, label.Name, colour, textScale);
        }

        (double Lat, double Lon) Middle(Polyline polyline)
        {
            List<(double Lat, double Lon)> points = [.. polyline.Points()];
            return points[points.Count / 2];
        }

        foreach (BeltFeature belt in s.Layout.Belts)
        {
            if (s.Names.LabelOf("belt", belt.Name) is { Shown: true } label) Beside(label, Middle(belt.Line), BeltLabelColour, 2 * line);
        }

        foreach (BandFeature ward in s.Layout.Wards)
        {
            if (s.Names.LabelOf("ward", ward.Name) is { Shown: true } label) Beside(label, Middle(ward.Line), WardLabelColour, 2 * line);
        }

        foreach (PeakFeature peak in s.Layout.Peaks)
        {
            if (s.Names.LabelOf("peak", peak.Name) is { Shown: true } label) Beside(label, (peak.Lat, peak.Lon), TowerLabelColour, 3 * line);
        }

        foreach (AreaFeature area in s.Layout.Areas)
        {
            if (s.Names.LabelOf("area", area.Name) is not { Shown: true } label) continue;
            FreeLabel(placed, image, view, label.At ?? [area.Lat, area.Lon], label.Name, AreaLabelColour, textScale);
        }

        Grid grid = s.Grid;
        foreach (Route route in s.Wandering.Routes)
        {
            if (s.Names.LabelOf("crossing", route.Name) is not { Shown: true } label || route.Cells.Count == 0) continue;
            int middle = route.Cells[route.Cells.Count / 2];
            Beside(label, (grid.Lat(middle / grid.Width), grid.Lon(middle % grid.Width)), RouteLabelColour, 2 * line);
        }
    }

    /// <summary>A label set where its file says, centred there, when that is on the picture.</summary>
    private static void FreeLabel(List<LabelBox> placed, Image image, MapView view, double[] at, string text, Rgb colour, int textScale)
    {
        double x = view.X(at[1]), y = view.Y(at[0]);
        if (x < 0 || y < 0 || x >= view.Width || y >= view.Height) return;
        double width = Draw.TextWidth(text.ToUpperInvariant(), textScale);
        Draw.Text(image, x, y, text, colour, textScale, centre: true);
        placed.Add(BoxOf(x - (width / 2.0), y, text, textScale));
    }

    private static void Graticule(Image image, MapView view, int textScale, double line)
    {
        for (int lat = -60; lat <= 60; lat += 30)
        {
            double y = view.Y(lat);
            if (y < 0 || y >= view.Height) continue;
            Draw.Line(image, 0, y, view.Width - 1, y, GridColour, Math.Max(1, line * 0.6), lat == 0 ? 0 : 6 * line, 0.35);
            Draw.Text(image, 4, y + 3, $"{Math.Abs(lat)}°{(lat > 0 ? "N" : lat < 0 ? "S" : "")}", GridColour, textScale);
        }

        for (int lon = -150; lon <= 180; lon += 30)
        {
            double x = view.X(lon);
            if (x < 0 || x >= view.Width) continue;
            Draw.Line(image, x, 0, x, view.Height - 1, GridColour, Math.Max(1, line * 0.6), 6 * line, 0.25);
        }
    }

    private static void Contours(Image image, MapView view, Grid grid, float[] field, double[] levels, Rgb colour, double line)
    {
        double[] value = new double[view.Width * view.Height];
        Parallel.For(0, view.Height, y =>
        {
            for (int x = 0; x < view.Width; x++)
            {
                (double lat, double lon) = view.Unproject(x + 0.5, y + 0.5);
                value[(y * view.Width) + x] = grid.SampleAt(field, lat, lon);
            }
        });

        for (int y = 0; y + 1 < view.Height; y++)
        {
            for (int x = 0; x + 1 < view.Width; x++)
            {
                double v = value[(y * view.Width) + x], vr = value[(y * view.Width) + x + 1], vd = value[((y + 1) * view.Width) + x];
                foreach (double level in levels)
                {
                    if ((v >= level) != (vr >= level) || (v >= level) != (vd >= level))
                    {
                        Draw.Disc(image, x, y, Math.Max(0.5, line * 0.5), colour, 0.9);
                        break;
                    }
                }
            }
        }
    }

    /// <summary>Temperature and rain side by side at grid resolution, with isotherms, the currents and the winds.</summary>
    internal static Image Climate(Sketch s)
    {
        Grid grid = s.Grid;
        int w = grid.Width, h = grid.Height;
        Image image = new(w * 2, h);
        for (int j = 0; j < h; j++)
        {
            for (int i = 0; i < w; i++)
            {
                int c = (j * w) + i;
                bool land = s.Relief.Land[c];
                double t = s.Climate.Temperature[c];
                Rgb tc = TemperatureColour(t);
                if (!land) tc = Mix(tc, (0.2, 0.25, 0.35), 0.35);
                if (!land && Math.Abs(s.Climate.Current[c]) > 1) tc = Mix(tc, s.Climate.Current[c] > 0 ? (0.95, 0.35, 0.1) : (0.1, 0.45, 0.95), Math.Min(0.6, Math.Abs(s.Climate.Current[c]) / 8));
                image.Set(i, j, tc);
                Rgb rc = RainColour(s.Climate.Rain[c]);
                if (!land) rc = Mix(rc, (0.12, 0.16, 0.25), 0.55);
                image.Set(w + i, j, rc);
            }
        }

        for (int j = 0; j + 1 < h; j++)
        {
            for (int i = 0; i < w; i++)
            {
                int c = (j * w) + i, r = grid.Index(i + 1, j), d = c + w;
                bool coast = s.Relief.Land[c] != s.Relief.Land[r] || s.Relief.Land[c] != s.Relief.Land[d];
                if (coast)
                {
                    image.Set(i, j, Draw.Ink);
                    image.Set(w + i, j, Draw.Ink);
                }

                foreach (double level in (ReadOnlySpan<double>)[0, 10, 20])
                {
                    double t = s.Climate.Temperature[c];
                    if ((t >= level) != (s.Climate.Temperature[r] >= level) || (t >= level) != (s.Climate.Temperature[d] >= level))
                    {
                        image.Blend(i, j, level == 0 ? (0.1, 0.2, 0.8) : (0.4, 0.1, 0.1), 0.8);
                    }
                }
            }
        }

        for (int j = 12; j < h; j += 24)
        {
            for (int i = 16; i < w; i += 32)
            {
                int c = (j * w) + i;
                double u = s.Climate.WindEast[c], v = s.Climate.WindNorth[c];
                Draw.Arrow(image, w + i, j, u * 13, -v * 13, (0.05, 0.05, 0.1), 1);
            }
        }

        PanelNames(s, image, 2);
        Draw.Text(image, 6, 6, "Temperature °C (0, 10, 20 lines); warm and cold currents", White, 1);
        Draw.Text(image, w + 6, 6, "Rain mm a year and winds", White, 1);
        Legend(image, 6, h - 20, [(-20, TemperatureColour(-20)), (0, TemperatureColour(0)), (10, TemperatureColour(10)), (20, TemperatureColour(20)), (28, TemperatureColour(28))]);
        Legend(image, w + 6, h - 20, [(100, RainColour(100)), (250, RainColour(250)), (500, RainColour(500)), (1000, RainColour(1000)), (2000, RainColour(2000)), (3500, RainColour(3500))]);
        return image;
    }

    /// <summary>The chaos field with the wards holding and without them, side by side, with the blackout bands.</summary>
    internal static Image Chaos(Sketch s)
    {
        Grid grid = s.Grid;
        int w = grid.Width, h = grid.Height;
        Image image = new(w * 2, h);
        for (int panel = 0; panel < 2; panel++)
        {
            float[] field = panel == 0 ? s.Wandering.Chaos : s.Wandering.Unwarded;
            for (int j = 0; j < h; j++)
            {
                for (int i = 0; i < w; i++)
                {
                    int c = (j * w) + i;
                    Rgb baseColour = s.Relief.Land[c] ? (0.78, 0.76, 0.68) : (0.20, 0.27, 0.38);
                    Rgb colour = Mix(baseColour, ChaosColour, Math.Min(1, field[c] * 1.15));
                    if (s.Wandering.Blackout[c] > 0.15 && (i + j) % 5 == 0) colour = Mix(colour, BlackoutColour, 0.8);
                    int r = grid.Index(i + 1, j), d = Math.Min(h - 1, j + 1) * w + i;
                    if (s.Relief.Land[c] != s.Relief.Land[r] || s.Relief.Land[c] != s.Relief.Land[d]) colour = Draw.Ink;
                    foreach (double level in (ReadOnlySpan<double>)[0.1, 0.25, 0.5, 0.75])
                    {
                        if ((field[c] >= level) != (field[r] >= level) || (field[c] >= level) != (field[d] >= level)) colour = (1, 0.85, 0.95);
                    }

                    image.Set((panel * w) + i, j, colour);
                }
            }
        }

        MapView left = new(-180, 360, 90, 180, w, h, true);
        foreach (BandFeature ward in s.Layout.Wards)
        {
            Path(image, left, ward.Line.Points(), WardColour, 2);
        }

        PanelNames(s, image, 2);
        string bands = s.Layout.Blackouts.Count > 0 ? string.Join(", ", s.Layout.Blackouts.Select(band => s.Names.Of("blackout", band.Name))) + " hatched" : "no blackout bands";
        Draw.Text(image, 6, 6, s.Layout.Wards.Count > 0 ? $"Chaos with the wards holding (0.1, 0.25, 0.5, 0.75 lines); {bands}" : $"Chaos (0.1, 0.25, 0.5, 0.75 lines); {bands}", White, 1);
        Draw.Text(image, w + 6, 6, s.Layout.Wards.Count > 0 ? "Chaos with no wards: geography alone" : "(no wards in the design)", White, 1);
        return image;
    }

    /// <summary>A close view about the peninsula with its design over the coarse world, winds and chaos lines.</summary>
    internal static Image? Peninsula(Sketch s, double spanKm, int pixelsHigh)
    {
        if (s.Layout.Frame is not { } frame) return null;
        double kmPerDegree = s.Grid.KmPerDegree;
        double latSpan = spanKm / kmPerDegree;
        double lonSpan = spanKm * 1.4 / (kmPerDegree * Math.Cos(frame.Lat * Geo.DegToRad));
        int width = (int)(pixelsHigh * 1.4);
        MapView view = new(frame.Lon - (lonSpan / 2), lonSpan, frame.Lat + (latSpan / 2), latSpan, width, pixelsHigh, false);
        Image relief = Relief(s, view, 2.5);
        Image image = Design(s, view, relief, 1, 1.5);
        if (s.Layout.Peninsula is { } design)
        {
            foreach (PeakFeature peak in s.Layout.Peaks)
            {
                if (Geo.GreatCircleKm(peak.Lat, peak.Lon, frame.Lat, frame.Lon, s.Grid.RadiusKm) > frame.SizeKm) continue;
                Draw.Triangle(image, view.X(peak.Lon), view.Y(peak.Lat), 4, peak.Kind == "AncientTower" ? TowerColour : White, Draw.Ink);
            }

            Draw.Text(image, 8, pixelsHigh - 34, $"Peninsula box {frame.SizeKm:0} km, design north at bearing {frame.Bearing:0}°; design wind toward {design.Climate?.WindToward ?? 90:0}°", White, 1);
        }

        Grid grid = s.Grid;
        for (int y = 30; y < pixelsHigh; y += 60)
        {
            for (int x = 30; x < width; x += 60)
            {
                (double lat, double lon) = view.Unproject(x, y);
                double u = grid.SampleAt(s.Climate.WindEast, lat, lon), v = grid.SampleAt(s.Climate.WindNorth, lat, lon);
                Draw.Arrow(image, x, y, u * 18, -v * 18, (0.95, 0.95, 1), 1.2);
            }
        }

        Draw.Text(image, 8, pixelsHigh - 18, $"{spanKm:0} km tall; arrows are the sketch's prevailing wind; chaos lines 0.25 0.5 0.75", White, 1);
        return image;
    }

    private static void Legend(Image image, int x, int y, (double Value, Rgb Colour)[] stops)
    {
        int at = x;
        foreach ((double value, Rgb colour) in stops)
        {
            Draw.Box(image, at, y, 12, 10, colour, 1);
            string text = value.ToString("0");
            Draw.Text(image, at + 15, y + 2, text, White, 1);
            at += 22 + Draw.TextWidth(text, 1);
        }
    }

    internal static Rgb TemperatureColour(double t)
    {
        double[] ts = [-30, -15, 0, 8, 16, 24, 32];
        Rgb[] cs = [(0.35, 0.10, 0.55), (0.25, 0.40, 0.85), (0.80, 0.90, 0.98), (0.55, 0.80, 0.55), (0.95, 0.85, 0.40), (0.92, 0.45, 0.20), (0.65, 0.08, 0.10)];
        return Ramp(ts, cs, t);
    }

    internal static Rgb RainColour(double mm)
    {
        double[] ms = [0, 150, 350, 700, 1200, 2000, 3500];
        Rgb[] cs = [(0.90, 0.80, 0.58), (0.86, 0.76, 0.50), (0.78, 0.78, 0.45), (0.50, 0.72, 0.40), (0.22, 0.58, 0.36), (0.14, 0.44, 0.58), (0.20, 0.22, 0.62)];
        return Ramp(ms, cs, mm);
    }

    private static Rgb Ramp(double[] xs, Rgb[] cs, double x)
    {
        if (x <= xs[0]) return cs[0];
        for (int k = 1; k < xs.Length; k++)
        {
            if (x <= xs[k]) return Mix(cs[k - 1], cs[k], (x - xs[k - 1]) / (xs[k] - xs[k - 1]));
        }

        return cs[^1];
    }

    internal static Rgb Mix(Rgb a, Rgb b, double t) => (Geo.Lerp(a.R, b.R, t), Geo.Lerp(a.G, b.G, t), Geo.Lerp(a.B, b.B, t));
}
