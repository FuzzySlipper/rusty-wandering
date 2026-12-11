using System.Text;

namespace WorldSketch;

/// <summary>The sketch's numbers, as a short text.</summary>
internal static class Stats
{
    private const double MinLandmassKm2 = 20000;
    private const double SpineEastX = 0.45;

    internal static string Write(Sketch s, IReadOnlyList<string> notes, TimeSpan elapsed)
    {
        Grid grid = s.Grid;
        StringBuilder text = new();
        text.AppendLine($"WorldSketch: {s.Design.Name}, seed {s.Seed}, radius {grid.RadiusKm:0} km, grid {grid.Width}×{grid.Height} ({grid.CellNorthKm:0} km a cell north-south), {elapsed.TotalSeconds:0.0} s");
        foreach (string note in notes) text.AppendLine($"  note: {note}");
        foreach (string note in s.Wandering.Notes) text.AppendLine($"  note: {note}");
        text.AppendLine();

        double landKm2 = 0, globeKm2 = 0, highest = 0;
        int highestCell = 0;
        Dictionary<Biome, double> biomes = [];
        for (int c = 0; c < grid.Count; c++)
        {
            double area = grid.AreaKm2(c / grid.Width);
            globeKm2 += area;
            if (!s.Relief.Land[c]) continue;
            landKm2 += area;
            Biome b = BiomeAt(s, c);
            biomes[b] = biomes.GetValueOrDefault(b) + area;
            if (s.Relief.Elevation[c] > highest)
            {
                highest = s.Relief.Elevation[c];
                highestCell = c;
            }
        }

        List<double> masses = Landmasses(s);
        text.AppendLine("World");
        text.AppendLine($"  land {landKm2 / globeKm2:P0} of the globe, {landKm2 / 1e6:0.0} million km², in {masses.Count} landmasses over {MinLandmassKm2:N0} km² (largest {string.Join(", ", masses.Take(5).Select(m => $"{m / 1e6:0.0}"))} million km²)");
        text.AppendLine($"  highest ground {highest:0} m at {Where(grid, highestCell)}");
        text.AppendLine($"  land biomes: {Shares(biomes, landKm2, 8)}");
        text.AppendLine();

        text.AppendLine("Landmasses (land each outline holds)");
        for (int k = 0; k < s.Layout.Land.Count; k++)
        {
            LandFeature land = s.Layout.Land[k];
            List<int> cells = [.. Enumerable.Range(0, grid.Count).Where(c => s.Relief.Land[c] && s.Relief.Owner[c] == k)];
            if (cells.Count == 0)
            {
                text.AppendLine($"  {Landmass(s, land)}: no land");
                continue;
            }

            text.AppendLine($"  {Landmass(s, land)} ({land.Source}{(land.Chaos > 0 ? $", chaos source {land.Chaos:0.##}" : "")}): {Area(grid, cells) / 1e6:0.00} million km²; {Climate(s, cells)}; chaos mean {Mean(s, cells, s.Wandering.Chaos):0.00}, max {cells.Max(c => s.Wandering.Chaos[c]):0.00}");
            text.AppendLine($"    {Shares(BiomeAreas(s, cells), Area(grid, cells), 4)}");
        }

        text.AppendLine();
        Gazetteer(s, text);
        Peninsula(s, text);
        Crossings(s, text);

        text.AppendLine("Chaos");
        text.AppendLine($"  solved in {s.Wandering.ChaosIterations} sweeps; spreads about {s.Design.Chaos.LandReachKm:0} km over land, {s.Design.Chaos.SeaReachKm:0} km over the sea, {s.Design.Chaos.LakeReachKm:0} km over lakes; sources reach full strength {s.Design.Chaos.InlandKm:0} km from open water");
        foreach (BandFeature ward in s.Layout.Wards) text.AppendLine($"  ward: {s.Names.Of("ward", ward.Name)}, strength {ward.Strength:0.##}, {ward.HalfWidthKm:0} km half-wide");
        text.AppendLine();

        text.AppendLine("Rivers (largest mouths)");
        foreach (Mouth mouth in s.Drainage.Mouths.Take(10))
        {
            string owner = mouth.Owner >= 0 ? Landmass(s, s.Layout.Land[mouth.Owner]) : "?";
            text.AppendLine($"  {mouth.DischargeM3s,8:N0} m³/s from {mouth.BasinKm2 / 1e6,5:0.00} million km², {owner}, mouth at {Where(grid, mouth.Cell)}");
        }

        int closed = s.Drainage.Lakes.Count(l => l.Closed);
        text.AppendLine();
        text.AppendLine($"Lakes: {s.Drainage.Lakes.Count} kept ({closed} closed, salt), largest:");
        foreach (Lake lake in s.Drainage.Lakes.OrderByDescending(l => l.BasinKm2).Take(6))
        {
            string kind = lake.Closed ? $"closed: a salt lake in a {lake.BasinKm2:N0} km² basin of salt pans" : $"spills {lake.InflowM3s:N0} m³/s";
            text.AppendLine($"  {lake.AreaKm2,9:N0} km², {lake.MaxDepth:0} m deep, {kind}, at {Where(grid, lake.Outlet)}");
        }

        return text.ToString();
    }

    private static void Peninsula(Sketch s, StringBuilder text)
    {
        if (s.Layout.Frame is not { } frame || s.Layout.Peninsula is not { } design) return;
        Grid grid = s.Grid;
        text.AppendLine($"{s.Names.Peninsula} ({design.Name})");
        text.AppendLine($"  box {frame.SizeKm:0} km about {Geo.LatLon(frame.Lat, frame.Lon)}, design north at bearing {frame.Bearing:0}°");
        int centre = grid.Nearest(frame.Lat, frame.Lon);
        double u = s.Climate.WindEast[centre], v = s.Climate.WindNorth[centre];
        double toward = Geo.Bearing(u, v);
        double asked = frame.TrueBearing(design.Climate?.WindToward ?? 90);
        string fit = Geo.BearingGap(toward, asked) <= 45 ? "fits" : Geo.BearingGap(toward, asked) <= 90 ? "is off" : "is against";
        text.AppendLine($"  wind here blows toward {toward:0}° ({Geo.Compass(toward)}, from the {Geo.Compass(toward + 180)}), strength {Math.Sqrt((u * u) + (v * v)):0.00}; the design asks toward {asked:0}°: it {fit} ({Geo.BearingGap(toward, asked):0}° apart)");
        double cold = frame.TrueBearing(design.Climate?.ColdToward ?? 0);
        double pole = frame.Lat >= 0 ? 0 : 180;
        text.AppendLine($"  the design's cold side is toward {cold:0}°; the nearer pole is toward {pole:0}° ({(Geo.BearingGap(cold, pole) <= 45 ? "fits" : "does not fit")})");

        List<int> land = [], west = [], east = [], neck = [];
        for (int c = 0; c < grid.Count; c++)
        {
            if (!s.Relief.Land[c]) continue;
            double lat = grid.Lat(c / grid.Width), lon = grid.Lon(c % grid.Width);
            if (s.Layout.Neck is { } neckOutline && neckOutline.Contains(lat, lon)) neck.Add(c);
            if (s.Layout.PeninsulaOutline is not { } outline || !outline.Contains(lat, lon)) continue;
            land.Add(c);
            (double x, _) = frame.ToDesign(lat, lon);
            if (x < 0) west.Add(c);
            if (x > SpineEastX) east.Add(c);
        }

        if (land.Count == 0)
        {
            text.AppendLine("  no grid cell falls on the peninsula");
            text.AppendLine();
            return;
        }

        text.AppendLine($"  land {Area(grid, land):N0} km² in {land.Count} cells; {Climate(s, land)}");
        if (west.Count > 0 && east.Count > 0)
        {
            double wr = Mean(s, west, s.Climate.Rain), er = Mean(s, east, s.Climate.Rain);
            text.AppendLine($"  rain on the west half {wr:0} mm, east of the eastern spine {er:0} mm ({er / wr:P0} of the west); the design wants the east coast desert");
        }

        text.AppendLine($"  biomes: {Shares(BiomeAreas(s, land), Area(grid, land), 5)}");
        if (east.Count > 0) text.AppendLine($"  east of the spine: {Shares(BiomeAreas(s, east), Area(grid, east), 3)}");
        double withWards = Mean(s, land, s.Wandering.Chaos), without = Mean(s, land, s.Wandering.Unwarded);
        text.AppendLine($"  chaos on the peninsula: mean {withWards:0.000}, max {land.Max(c => s.Wandering.Chaos[c]):0.000}; with no wards mean {without:0.000}, max {land.Max(c => s.Wandering.Unwarded[c]):0.000}");
        if (neck.Count > 0)
        {
            text.AppendLine($"  chaos in the neck: max {neck.Max(c => s.Wandering.Chaos[c]):0.000} (no wards {neck.Max(c => s.Wandering.Unwarded[c]):0.000})");
        }

        List<int> source = [.. Enumerable.Range(0, grid.Count).Where(c => s.Wandering.Source[c] > 0.5)];
        if (source.Count > 0) text.AppendLine($"  for scale, chaos deep in the bad country: mean {Mean(s, source, s.Wandering.Chaos):0.00}");
        text.AppendLine();
    }

    private static void Crossings(Sketch s, StringBuilder text)
    {
        if (s.Wandering.Routes.Count == 0) return;
        text.AppendLine("Crossings");
        foreach (Route route in s.Wandering.Routes)
        {
            string via = route.Via.Count > 0 ? $" by way of {string.Join(", ", route.Via.Select(site => s.Names.Of("site", site)))}" : "";
            text.AppendLine($"  {s.Names.Of("crossing", route.Name)}: {s.Names.Of("site", route.From)} to {s.Names.Of("site", route.To)}{via}, {route.Km:N0} km by sea");
            text.AppendLine($"    {route.DaysOut:0} days out and {route.DaysBack:0} back at {route.KmPerDay:0} km a day in a fair wind; longest stretch on open ocean {route.OpenKm:N0} km (about {route.OpenKm / route.KmPerDay:0} days)");
            text.AppendLine($"    {route.BlackoutKm:N0} km ({route.BlackoutKm / Math.Max(1, route.Km):P0}) through {string.Join(" or ", s.Layout.Blackouts.Select(band => s.Names.Of("blackout", band.Name)).DefaultIfEmpty("blackout bands"))}; chaos on the way at most {route.MaxChaos:0.000}");
        }

        text.AppendLine();
    }

    /// <summary>A landmass as the stats name it: its map name (and everyday name), with its group's, and its design name where they differ.</summary>
    private static string Landmass(Sketch s, LandFeature land)
    {
        if (s.Names.LabelOf("land", land.Name) is null && s.Names.GroupOf(land.Name) is { } group) return $"{group.Name}: {land.Name}";
        string name = land.Source == "random" ? s.LandName(land) : s.Names.Spoken("land", land.Name);
        return name == land.Name ? name : $"{name} [{land.Name}]";
    }

    /// <summary>Every label the names file gives (#11520), by kind, for checking the maps against.</summary>
    private static void Gazetteer(Sketch s, StringBuilder text)
    {
        if (s.Names.Source is null) return;
        text.AppendLine($"Names ({Path.GetFileName(s.Names.Source)})");
        foreach (IGrouping<string, GlobeNames.Label> kind in s.Names.All.GroupBy(label => label.Kind))
        {
            string Entry(GlobeNames.Label label) => kind.Key switch
            {
                "random" => $"seeded continents: {string.Join(", ", label.Pool)}",
                "group" => $"{label.Name}{(label.Everyday is { Length: > 0 } e ? $" (\"{e}\")" : "")}: {label.Members.Count} isles",
                _ => $"{label.Name}{(label.Everyday is { Length: > 0 } e ? $" (\"{e}\")" : "")}{(label.Id.Length > 0 && label.Id != label.Name && GlobeNames.FeatureKinds.Contains(kind.Key) ? $" [{label.Id}]" : "")}",
            };
            text.AppendLine($"  {kind.Key}: {string.Join("; ", kind.Select(Entry))}");
        }

        text.AppendLine();
    }

    private static List<double> Landmasses(Sketch s)
    {
        Grid grid = s.Grid;
        bool[] seen = new bool[grid.Count];
        List<double> areas = [];
        Span<int> nb = stackalloc int[8];
        Span<double> km = stackalloc double[8];
        Stack<int> stack = new();
        for (int c = 0; c < grid.Count; c++)
        {
            if (!s.Relief.Land[c] || seen[c]) continue;
            double area = 0;
            seen[c] = true;
            stack.Push(c);
            while (stack.Count > 0)
            {
                int x = stack.Pop();
                area += grid.AreaKm2(x / grid.Width);
                int count = grid.Neighbours(x, nb, km);
                for (int k = 0; k < count; k++)
                {
                    if (!s.Relief.Land[nb[k]] || seen[nb[k]]) continue;
                    seen[nb[k]] = true;
                    stack.Push(nb[k]);
                }
            }

            if (area >= MinLandmassKm2) areas.Add(area);
        }

        return [.. areas.OrderDescending()];
    }

    private static Biome BiomeAt(Sketch s, int c) =>
        Biomes.Classify(s.Relief.Land[c], s.Climate.Temperature[c], s.Climate.Rain[c], s.Relief.Elevation[c]);

    private static Dictionary<Biome, double> BiomeAreas(Sketch s, List<int> cells)
    {
        Dictionary<Biome, double> areas = [];
        foreach (int c in cells)
        {
            Biome b = BiomeAt(s, c);
            areas[b] = areas.GetValueOrDefault(b) + s.Grid.AreaKm2(c / s.Grid.Width);
        }

        return areas;
    }

    private static string Shares(Dictionary<Biome, double> areas, double total, int count) =>
        string.Join(", ", areas.OrderByDescending(p => p.Value).Take(count).Select(p => $"{Biomes.Name(p.Key)} {p.Value / total:P0}"));

    private static string Climate(Sketch s, List<int> cells) =>
        $"mean {Mean(s, cells, s.Climate.Temperature):0.0} °C, rain {Mean(s, cells, s.Climate.Rain):0} mm";

    private static double Area(Grid grid, List<int> cells) => cells.Sum(c => grid.AreaKm2(c / grid.Width));

    private static double Mean(Sketch s, List<int> cells, float[] field)
    {
        double sum = 0, area = 0;
        foreach (int c in cells)
        {
            double a = s.Grid.AreaKm2(c / s.Grid.Width);
            sum += field[c] * a;
            area += a;
        }

        return area > 0 ? sum / area : 0;
    }

    private static string Where(Grid grid, int cell) => Geo.LatLon(grid.Lat(cell / grid.Width), grid.Lon(cell % grid.Width));
}
