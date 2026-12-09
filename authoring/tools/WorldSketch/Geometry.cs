namespace WorldSketch;

/// <summary>Small numeric helpers on the sphere and on tables.</summary>
internal static class Geo
{
    internal const double DegToRad = Math.PI / 180;

    /// <summary>Wraps a longitude into [-180, 180).</summary>
    internal static double WrapLon(double lon)
    {
        double wrapped = (lon + 180) % 360;
        if (wrapped < 0) wrapped += 360;
        return wrapped - 180;
    }

    /// <summary>The longitude difference b - a, wrapped into [-180, 180).</summary>
    internal static double LonDelta(double a, double b) => WrapLon(b - a);

    internal static double Smoothstep(double edge0, double edge1, double x)
    {
        double t = Math.Clamp((x - edge0) / (edge1 - edge0), 0, 1);
        return t * t * (3 - (2 * t));
    }

    internal static double Lerp(double a, double b, double t) => a + ((b - a) * t);

    /// <summary>Great-circle distance in kilometres.</summary>
    internal static double GreatCircleKm(double lat1, double lon1, double lat2, double lon2, double radiusKm)
    {
        double p1 = lat1 * DegToRad, p2 = lat2 * DegToRad;
        double dp = p2 - p1, dl = LonDelta(lon1, lon2) * DegToRad;
        double a = (Math.Sin(dp / 2) * Math.Sin(dp / 2)) + (Math.Cos(p1) * Math.Cos(p2) * Math.Sin(dl / 2) * Math.Sin(dl / 2));
        return 2 * radiusKm * Math.Asin(Math.Min(1, Math.Sqrt(a)));
    }

    /// <summary>The unit vector of a latitude and longitude (x toward 0°E, z toward the north pole).</summary>
    internal static (double X, double Y, double Z) Unit(double lat, double lon)
    {
        double p = lat * DegToRad, l = lon * DegToRad;
        return (Math.Cos(p) * Math.Cos(l), Math.Cos(p) * Math.Sin(l), Math.Sin(p));
    }

    /// <summary>A short local distance in kilometres (plane about the mean latitude), cheap for discs and areas.</summary>
    internal static double LocalKm(double lat1, double lon1, double lat2, double lon2, double kmPerDegree)
    {
        double dLat = (lat2 - lat1) * kmPerDegree;
        double dLon = LonDelta(lon1, lon2) * kmPerDegree * Math.Cos((lat1 + lat2) * 0.5 * DegToRad);
        return Math.Sqrt((dLat * dLat) + (dLon * dLon));
    }

    /// <summary>Piecewise-linear lookup of <paramref name="x"/> in ascending <paramref name="xs"/>.</summary>
    internal static double Table(ReadOnlySpan<double> xs, ReadOnlySpan<double> ys, double x)
    {
        if (x <= xs[0]) return ys[0];
        for (int i = 1; i < xs.Length; i++)
        {
            if (x <= xs[i]) return Lerp(ys[i - 1], ys[i], (x - xs[i - 1]) / (xs[i] - xs[i - 1]));
        }

        return ys[^1];
    }

    /// <summary>Bearing in degrees clockwise from north of an eastward and northward vector.</summary>
    internal static double Bearing(double east, double north)
    {
        double b = Math.Atan2(east, north) / DegToRad;
        return b < 0 ? b + 360 : b;
    }

    /// <summary>The smallest difference between two bearings, 0 to 180 degrees.</summary>
    internal static double BearingGap(double a, double b)
    {
        double d = Math.Abs(((a - b) % 360 + 360) % 360);
        return d > 180 ? 360 - d : d;
    }

    internal static string Compass(double bearing)
    {
        string[] names = ["N", "NNE", "NE", "ENE", "E", "ESE", "SE", "SSE", "S", "SSW", "SW", "WSW", "W", "WNW", "NW", "NNW"];
        int i = (int)Math.Round(((bearing % 360) + 360) % 360 / 22.5) % 16;
        return names[i];
    }

    internal static string LatLon(double lat, double lon) =>
        $"{Math.Abs(lat):0.0}°{(lat >= 0 ? "N" : "S")} {Math.Abs(WrapLon(lon)):0.0}°{(WrapLon(lon) >= 0 ? "E" : "W")}";
}

/// <summary>
/// The sketch's equirectangular grid: <see cref="Width"/> columns of longitude eastward from 180°W, wrapping, and
/// <see cref="Height"/> rows of latitude southward from the north pole.
/// </summary>
internal sealed class Grid
{
    private const double MinPolarCos = 0.02;

    internal Grid(int width, double radiusKm)
    {
        Width = width;
        Height = width / 2;
        RadiusKm = radiusKm;
        KmPerDegree = radiusKm * Geo.DegToRad;
        CellNorthKm = Math.PI * radiusKm / Height;
        cellEastKm = new double[Height];
        for (int j = 0; j < Height; j++)
        {
            cellEastKm[j] = 2 * Math.PI * radiusKm * Math.Max(MinPolarCos, Math.Cos(Lat(j) * Geo.DegToRad)) / Width;
        }
    }

    private readonly double[] cellEastKm;

    internal int Width { get; }

    internal int Height { get; }

    internal int Count => Width * Height;

    internal double RadiusKm { get; }

    internal double KmPerDegree { get; }

    internal double CellNorthKm { get; }

    internal double DegreesPerCell => 180.0 / Height;

    internal double Lat(int j) => 90 - ((j + 0.5) * 180.0 / Height);

    internal double Lon(int i) => -180 + ((i + 0.5) * 360.0 / Width);

    internal double CellEastKm(int j) => cellEastKm[j];

    internal double AreaKm2(int j) => cellEastKm[j] * CellNorthKm;

    internal int Wrap(int i) => ((i % Width) + Width) % Width;

    internal int Index(int i, int j) => (j * Width) + Wrap(i);

    internal (int I, int J) Cell(int index) => (index % Width, index / Width);

    /// <summary>Fractional column and row of a latitude and longitude (cell centres at whole numbers).</summary>
    internal (double I, double J) Fraction(double lat, double lon) =>
        (((Geo.WrapLon(lon) + 180) * Width / 360.0) - 0.5, ((90 - lat) * Height / 180.0) - 0.5);

    internal int Nearest(double lat, double lon)
    {
        (double fi, double fj) = Fraction(lat, lon);
        int j = Math.Clamp((int)Math.Round(fj), 0, Height - 1);
        return Index((int)Math.Round(fi), j);
    }

    /// <summary>Bilinear sample of a field at a fractional column and row, wrapping east-west.</summary>
    internal double Sample(float[] field, double fi, double fj)
    {
        fj = Math.Clamp(fj, 0, Height - 1);
        int i0 = (int)Math.Floor(fi), j0 = Math.Min((int)Math.Floor(fj), Height - 2);
        double ti = fi - i0, tj = fj - j0;
        double a = field[Index(i0, j0)], b = field[Index(i0 + 1, j0)];
        double c = field[Index(i0, j0 + 1)], d = field[Index(i0 + 1, j0 + 1)];
        return Geo.Lerp(Geo.Lerp(a, b, ti), Geo.Lerp(c, d, ti), tj);
    }

    internal double SampleAt(float[] field, double lat, double lon)
    {
        (double fi, double fj) = Fraction(lat, lon);
        return Sample(field, fi, fj);
    }

    /// <summary>The eight neighbours of a cell (wrapping east-west, stopping at the poles) and their distances in km.</summary>
    internal int Neighbours(int index, Span<int> cells, Span<double> km)
    {
        (int i, int j) = Cell(index);
        int n = 0;
        for (int dj = -1; dj <= 1; dj++)
        {
            int jj = j + dj;
            if (jj < 0 || jj >= Height) continue;
            for (int di = -1; di <= 1; di++)
            {
                if (di == 0 && dj == 0) continue;
                cells[n] = Index(i + di, jj);
                double east = di * 0.5 * (cellEastKm[j] + cellEastKm[jj]);
                double north = dj * CellNorthKm;
                km[n] = Math.Sqrt((east * east) + (north * north));
                n++;
            }
        }

        return n;
    }
}
