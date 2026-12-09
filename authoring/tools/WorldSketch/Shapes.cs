namespace WorldSketch;

/// <summary>
/// A closed outline of [latitude, longitude] vertices whose edges are straight on the equirectangular map. Longitudes
/// are unwrapped so an outline may cross the date line; an outline whose vertices run once round the globe is a polar
/// cap, closed through its pole.
/// </summary>
internal sealed class Outline
{
    private readonly double[] lat;
    private readonly double[] lon;
    private readonly bool[] coastEdge;
    private readonly double minLat, maxLat, minLon, maxLon;
    private readonly bool polar;
    private readonly double polarStart;

    internal Outline(IReadOnlyList<(double Lat, double Lon)> points)
    {
        if (points.Count < 3) throw new InvalidDataException("An outline needs at least three points.");
        List<double> la = [points[0].Lat], lo = [points[0].Lon];
        for (int k = 1; k < points.Count; k++)
        {
            la.Add(points[k].Lat);
            lo.Add(lo[^1] + Geo.LonDelta(lo[^1], points[k].Lon));
        }

        double closing = lo[^1] + Geo.LonDelta(lo[^1], lo[0]);
        List<bool> coast = [.. Enumerable.Repeat(true, la.Count)];
        if (Math.Abs(closing - lo[0]) > 180)
        {
            // The ring runs round the globe: close it along the far side of the first vertex, then through the pole.
            polar = true;
            polarStart = Math.Min(lo[0], closing);
            double poleLat = la.Average() >= 0 ? 90 : -90;
            la.Add(la[0]);
            lo.Add(closing);
            coast.Add(false);
            la.Add(poleLat);
            lo.Add(closing);
            coast.Add(false);
            la.Add(poleLat);
            lo.Add(lo[0]);
            coast.Add(false);
        }

        lat = [.. la];
        lon = [.. lo];
        coastEdge = [.. coast];
        minLat = lat.Min();
        maxLat = lat.Max();
        minLon = lon.Min();
        maxLon = lon.Max();
        CentreLat = 0.5 * (minLat + maxLat);
        CentreLon = Geo.WrapLon(0.5 * (minLon + maxLon));
    }

    internal double CentreLat { get; }

    internal double CentreLon { get; }

    internal IEnumerable<(double Lat, double Lon)> Ring()
    {
        int n = polar ? lat.Length - 2 : lat.Length;
        for (int k = 0; k < n; k++) yield return (lat[k], lon[k]);
        if (!polar) yield return (lat[0], lon[0]);
    }

    /// <summary>
    /// Signed distance in km to the outline's coast, positive inside. Beyond <paramref name="needKm"/> of its bounds
    /// the distance to the bounds stands in, which is enough for a land test and a sea floor.
    /// </summary>
    internal double SignedKm(double pLat, double pLon, double kmPerDegree, double needKm)
    {
        double x = Shift(pLon);
        double cosP = Math.Max(0.02, Math.Cos(pLat * Geo.DegToRad));
        double dLat = Math.Max(0, Math.Max(minLat - pLat, pLat - maxLat)) * kmPerDegree;
        double best = double.MaxValue;
        bool any = false;
        for (int s = polar ? -1 : 0; s <= (polar ? 1 : 0); s++)
        {
            double px = x + (360 * s);
            double dLon = Math.Max(0, Math.Max(minLon - px, px - maxLon)) * kmPerDegree * cosP;
            double boxKm = Math.Sqrt((dLat * dLat) + (dLon * dLon));
            if (boxKm > needKm)
            {
                best = Math.Min(best, boxKm);
                continue;
            }

            any = true;
            best = Math.Min(best, EdgeKm(pLat, px, cosP, kmPerDegree));
        }

        if (!any) return -best;
        return Inside(pLat, x) ? best : -best;
    }

    /// <summary>Whether a point is inside, by crossings on the map.</summary>
    internal bool Contains(double pLat, double pLon)
    {
        if (pLat < minLat || pLat > maxLat) return false;
        double x = Shift(pLon);
        return x >= minLon && x <= maxLon && Inside(pLat, x);
    }

    private double Shift(double pLon) => polar
        ? polarStart + (((pLon - polarStart) % 360) + 360) % 360
        : pLon + (360 * Math.Round((0.5 * (minLon + maxLon) - pLon) / 360));

    private bool Inside(double pLat, double x)
    {
        bool inside = false;
        int n = lat.Length;
        for (int a = 0, b = n - 1; a < n; b = a++)
        {
            if ((lat[a] > pLat) != (lat[b] > pLat))
            {
                double cross = lon[a] + ((pLat - lat[a]) * (lon[b] - lon[a]) / (lat[b] - lat[a]));
                if (x < cross) inside = !inside;
            }
        }

        return inside;
    }

    private double EdgeKm(double pLat, double px, double cosP, double kmPerDegree)
    {
        double best = double.MaxValue;
        int n = lat.Length;
        for (int a = 0; a < n; a++)
        {
            if (!coastEdge[a]) continue;
            int b = (a + 1) % n;
            double ax = (lon[a] - px) * cosP * kmPerDegree, ay = (lat[a] - pLat) * kmPerDegree;
            double bx = (lon[b] - px) * cosP * kmPerDegree, by = (lat[b] - pLat) * kmPerDegree;
            best = Math.Min(best, SegmentKm(ax, ay, bx, by).Km);
        }

        return best;
    }

    /// <summary>Distance from the origin to the segment a-b, and where along it (0 to 1) the nearest point lies.</summary>
    internal static (double Km, double T) SegmentKm(double ax, double ay, double bx, double by)
    {
        double ex = bx - ax, ey = by - ay;
        double len2 = (ex * ex) + (ey * ey);
        double t = len2 > 0 ? Math.Clamp(-((ax * ex) + (ay * ey)) / len2, 0, 1) : 0;
        double cx = ax + (t * ex), cy = ay + (t * ey);
        return (Math.Sqrt((cx * cx) + (cy * cy)), t);
    }
}

/// <summary>An open line of [latitude, longitude] vertices, each carrying a value (a crest height, a strength).</summary>
internal sealed class Polyline
{
    private readonly double[] lat;
    private readonly double[] lon;
    private readonly double[] value;
    private readonly double minLat, maxLat, minLon, maxLon;

    internal Polyline(IReadOnlyList<(double Lat, double Lon, double Value)> points)
    {
        if (points.Count < 2) throw new InvalidDataException("A line needs at least two points.");
        lat = new double[points.Count];
        lon = new double[points.Count];
        value = new double[points.Count];
        for (int k = 0; k < points.Count; k++)
        {
            lat[k] = points[k].Lat;
            lon[k] = k == 0 ? points[0].Lon : lon[k - 1] + Geo.LonDelta(lon[k - 1], points[k].Lon);
            value[k] = points[k].Value;
        }

        minLat = lat.Min();
        maxLat = lat.Max();
        minLon = lon.Min();
        maxLon = lon.Max();
    }

    internal IEnumerable<(double Lat, double Lon)> Points()
    {
        for (int k = 0; k < lat.Length; k++) yield return (lat[k], lon[k]);
    }

    internal double MaxValue => value.Max();

    /// <summary>Distance in km to the line and the value there, or <c>double.MaxValue</c> beyond <paramref name="needKm"/>.</summary>
    internal (double Km, double Value) Nearest(double pLat, double pLon, double kmPerDegree, double needKm)
    {
        double px = pLon + (360 * Math.Round((0.5 * (minLon + maxLon) - pLon) / 360));
        double cosP = Math.Max(0.02, Math.Cos(pLat * Geo.DegToRad));
        double dLat = Math.Max(0, Math.Max(minLat - pLat, pLat - maxLat)) * kmPerDegree;
        double dLon = Math.Max(0, Math.Max(minLon - px, px - maxLon)) * kmPerDegree * cosP;
        if (Math.Sqrt((dLat * dLat) + (dLon * dLon)) > needKm) return (double.MaxValue, 0);
        double best = double.MaxValue, bestValue = 0;
        for (int a = 0; a + 1 < lat.Length; a++)
        {
            double ax = (lon[a] - px) * cosP * kmPerDegree, ay = (lat[a] - pLat) * kmPerDegree;
            double bx = (lon[a + 1] - px) * cosP * kmPerDegree, by = (lat[a + 1] - pLat) * kmPerDegree;
            (double km, double t) = Outline.SegmentKm(ax, ay, bx, by);
            if (km < best)
            {
                best = km;
                bestValue = Geo.Lerp(value[a], value[a + 1], t);
            }
        }

        return (best, bestValue);
    }
}
