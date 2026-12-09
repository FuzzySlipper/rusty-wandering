namespace WorldSketch;

/// <summary>Lines, marks and a 5×7 capital font drawn into an <see cref="Image"/>.</summary>
internal static class Draw
{
    internal static readonly (double R, double G, double B) Ink = (0.06, 0.06, 0.08);
    internal static readonly (double R, double G, double B) Paper = (0.97, 0.96, 0.92);

    private static readonly Dictionary<char, string> Font = new()
    {
        ['A'] = "01110100011000111111100011000110001",
        ['B'] = "11110100011000111110100011000111110",
        ['C'] = "01110100011000010000100001000101110",
        ['D'] = "11110100011000110001100011000111110",
        ['E'] = "11111100001000011110100001000011111",
        ['F'] = "11111100001000011110100001000010000",
        ['G'] = "01110100011000010111100011000101111",
        ['H'] = "10001100011000111111100011000110001",
        ['I'] = "01110001000010000100001000010001110",
        ['J'] = "00111000100001000010000101001001100",
        ['K'] = "10001100101010011000101001001010001",
        ['L'] = "10000100001000010000100001000011111",
        ['M'] = "10001110111010110101100011000110001",
        ['N'] = "10001100011100110101100111000110001",
        ['O'] = "01110100011000110001100011000101110",
        ['P'] = "11110100011000111110100001000010000",
        ['Q'] = "01110100011000110001101011001001101",
        ['R'] = "11110100011000111110101001001010001",
        ['S'] = "01111100001000001110000010000111110",
        ['T'] = "11111001000010000100001000010000100",
        ['U'] = "10001100011000110001100011000101110",
        ['V'] = "10001100011000110001100010101000100",
        ['W'] = "10001100011000110101101011010101010",
        ['X'] = "10001100010101000100010101000110001",
        ['Y'] = "10001100010101000100001000010000100",
        ['Z'] = "11111000010001000100010001000011111",
        ['0'] = "01110100011001110101110011000101110",
        ['1'] = "00100011000010000100001000010001110",
        ['2'] = "01110100010000100010001000100011111",
        ['3'] = "11111000100010000010000011000101110",
        ['4'] = "00010001100101010010111110001000010",
        ['5'] = "11111100001111000001000011000101110",
        ['6'] = "00110010001000011110100011000101110",
        ['7'] = "11111000010001000100010000100001000",
        ['8'] = "01110100011000101110100011000101110",
        ['9'] = "01110100011000101111000010001001100",
        ['.'] = "00000000000000000000000000110001100",
        [','] = "00000000000000000000011000010001000",
        ['-'] = "00000000000000011111000000000000000",
        ['\''] = "00100001000100000000000000000000000",
        ['('] = "00010001000100001000010000010000010",
        [')'] = "01000001000001000010000100010001000",
        ['/'] = "00001000100001000100010000100010000",
        [':'] = "00000011000110000000011000110000000",
        [';'] = "00000011000110000000011000010001000",
        ['%'] = "11001110100001000100010000101110011",
        ['°'] = "01100100101001001100000000000000000",
        ['+'] = "00000001000010011111001000010000000",
        ['='] = "00000000001111100000111110000000000",
        ['?'] = "01110100010000100010001000000000100",
        ['>'] = "01000001000001000001000100010001000",
        ['<'] = "00010001000100010000010000010000010",
        [' '] = "00000000000000000000000000000000000",
    };

    internal static int TextWidth(string text, int scale) => text.Length * 6 * scale;

    /// <summary>Text in capitals with a dark halo, its top-left at (x, y), or centred on x when <paramref name="centre"/>.</summary>
    internal static void Text(Image image, double x, double y, string text, (double R, double G, double B) colour, int scale = 1, bool centre = false, bool halo = true)
    {
        text = text.ToUpperInvariant();
        int left = (int)Math.Round(centre ? x - (TextWidth(text, scale) / 2.0) : x);
        int top = (int)Math.Round(y);
        if (halo)
        {
            (double R, double G, double B) shade = (colour.R + colour.G + colour.B) / 3 > 0.5 ? Ink : Paper;
            for (int oy = -1; oy <= 1; oy++)
            {
                for (int ox = -1; ox <= 1; ox++)
                {
                    if (ox != 0 || oy != 0) Glyphs(image, left + (ox * scale), top + (oy * scale), text, shade, scale);
                }
            }
        }

        Glyphs(image, left, top, text, colour, scale);
    }

    private static void Glyphs(Image image, int left, int top, string text, (double R, double G, double B) colour, int scale)
    {
        for (int k = 0; k < text.Length; k++)
        {
            if (!Font.TryGetValue(text[k], out string? bits)) bits = Font['?'];
            for (int row = 0; row < 7; row++)
            {
                for (int col = 0; col < 5; col++)
                {
                    if (bits[(row * 5) + col] != '1') continue;
                    for (int sy = 0; sy < scale; sy++)
                    {
                        for (int sx = 0; sx < scale; sx++) image.Set(left + (k * 6 * scale) + (col * scale) + sx, top + (row * scale) + sy, colour);
                    }
                }
            }
        }
    }

    /// <summary>A line of the given width; <paramref name="dash"/> &gt; 0 draws it dashed with that period in pixels.</summary>
    internal static void Line(Image image, double x0, double y0, double x1, double y1, (double R, double G, double B) colour, double width = 1, double dash = 0, double alpha = 1)
    {
        double length = Math.Sqrt(((x1 - x0) * (x1 - x0)) + ((y1 - y0) * (y1 - y0)));
        int steps = Math.Max(1, (int)Math.Ceiling(length * 2));
        double radius = width / 2;
        for (int s = 0; s <= steps; s++)
        {
            double t = s / (double)steps;
            if (dash > 0 && (t * length % dash) > dash * 0.55) continue;
            Disc(image, x0 + ((x1 - x0) * t), y0 + ((y1 - y0) * t), radius, colour, alpha);
        }
    }

    internal static void Disc(Image image, double cx, double cy, double radius, (double R, double G, double B) colour, double alpha = 1)
    {
        if (radius <= 0.6)
        {
            image.Blend((int)Math.Floor(cx), (int)Math.Floor(cy), colour, alpha);
            return;
        }

        int r = (int)Math.Ceiling(radius);
        for (int y = -r; y <= r; y++)
        {
            for (int x = -r; x <= r; x++)
            {
                if ((x * x) + (y * y) <= radius * radius) image.Blend((int)Math.Floor(cx) + x, (int)Math.Floor(cy) + y, colour, alpha);
            }
        }
    }

    internal static void Ring(Image image, double cx, double cy, double radius, (double R, double G, double B) colour, double width = 1, double dash = 0)
    {
        int steps = Math.Max(24, (int)(radius * 2));
        for (int s = 0; s < steps; s++)
        {
            double a0 = 2 * Math.PI * s / steps, a1 = 2 * Math.PI * (s + 1) / steps;
            if (dash > 0 && s % 2 == 1) continue;
            Line(image, cx + (radius * Math.Cos(a0)), cy + (radius * Math.Sin(a0)), cx + (radius * Math.Cos(a1)), cy + (radius * Math.Sin(a1)), colour, width);
        }
    }

    internal static void Triangle(Image image, double cx, double cy, double size, (double R, double G, double B) fill, (double R, double G, double B) edge)
    {
        int r = (int)Math.Ceiling(size);
        for (int y = -r; y <= r; y++)
        {
            for (int x = -r; x <= r; x++)
            {
                double fy = (y + r) / (2.0 * r);
                if (Math.Abs(x) > fy * r) continue;
                bool border = Math.Abs(x) > (fy * r) - 1.2 || y >= r - 1;
                image.Set((int)cx + x, (int)cy + y, border ? edge : fill);
            }
        }
    }

    /// <summary>An arrow from (x, y) along (dx, dy).</summary>
    internal static void Arrow(Image image, double x, double y, double dx, double dy, (double R, double G, double B) colour, double width = 1)
    {
        Line(image, x, y, x + dx, y + dy, colour, width);
        double len = Math.Sqrt((dx * dx) + (dy * dy));
        if (len < 1) return;
        double ux = dx / len, uy = dy / len, head = Math.Min(len * 0.45, 5);
        Line(image, x + dx, y + dy, x + dx - (head * ((ux * 0.85) - (uy * 0.5))), y + dy - (head * ((uy * 0.85) + (ux * 0.5))), colour, width);
        Line(image, x + dx, y + dy, x + dx - (head * ((ux * 0.85) + (uy * 0.5))), y + dy - (head * ((uy * 0.85) - (ux * 0.5))), colour, width);
    }

    internal static void Box(Image image, int x, int y, int w, int h, (double R, double G, double B) fill, double alpha)
    {
        for (int yy = y; yy < y + h; yy++)
        {
            for (int xx = x; xx < x + w; xx++) image.Blend(xx, yy, fill, alpha);
        }
    }
}
