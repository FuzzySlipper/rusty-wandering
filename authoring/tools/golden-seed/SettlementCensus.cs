using System.Globalization;
using CraftSurvive.Game.Modules.WorldGen;

namespace GoldenSeed;

/// <summary>
/// The settled land's census (#11425): every settlement kind on the continent, against its design target, with why each stands
/// where it does, how far from what it gathers about, the closest any two keep, and whether the land is settled as designed: in
/// pockets, mostly in the river west, none in the frontier, the neck, the high country or on a tower's flanks.
/// </summary>
internal static class SettlementCensus
{
    private const int Pixels = 1100;

    /// <summary>The area density from which a place counts as in the densest settled country.</summary>
    private const double DenseCountry = 0.9;

    /// <param name="picture">A PPM to draw the land, the settlement field and every place to; null draws none.</param>
    internal static int Run(WorldMap map, Action<string> log, string? picture = null)
    {
        ulong seed = map.Configuration.Seed;
        ContinentDesign? design = ContinentDesign.For(map.Configuration.Size);
        MapDrainage drainage = MapRegions.For(map).Drainage;
        if (SettlementField.For(map, design, drainage) is not SettlementField field || design is null)
        {
            log($"settlements: seed {seed}: the design asks for no settled land");
            return 1;
        }

        double radius = map.Radius;
        Settlement[] places = [.. SettledLand.All(map)];
        string Km(double metres) => (metres / 1000).ToString("F1", CultureInfo.InvariantCulture);
        double Distance(Settlement a, Settlement b) => Math.Sqrt(((a.X - b.X) * (a.X - b.X)) + ((a.Z - b.Z) * (a.Z - b.Z)));
        log(FormattableString.Invariant($"settlements: seed {seed}: {places.Length} places"));
        foreach (SettlementKind kind in SettledLand.Order)
        {
            Settlement[] ofKind = [.. places.Where(p => p.Kind == kind)];
            int target = field.Design.Of(kind)?.Count ?? 0;
            string reasons = string.Join(", ", ofKind.GroupBy(p => p.Reason).OrderByDescending(g => g.Count()).Select(g => $"{g.Count()} {g.Key}"));
            double closest = double.MaxValue;
            foreach (Settlement a in ofKind)
                foreach (Settlement b in places)
                    if (!ReferenceEquals(a, b) && SettledLand.Rank(b.Kind) <= SettledLand.Rank(kind)) closest = Math.Min(closest, Distance(a, b) / SettledLand.Spacing(field.Design, kind, b.Kind));
            string gathered = "";
            if (SettledLand.GathersAbout(kind).Length > 0 && ofKind.Length > 0)
            {
                double[] from = [.. ofKind.Select(p => places.Where(q => SettledLand.GathersAbout(kind).Contains(q.Kind)).Min(q => Distance(p, q))).Order()];
                gathered = FormattableString.Invariant($"; from what it gathers about {Km(from[0])}-{Km(from[^1])} km, median {Km(from[from.Length / 2])} km");
            }

            double[] fields = [.. ofKind.Select(p => p.Field).Order()];
            string fieldSpread = fields.Length == 0 ? "" : FormattableString.Invariant($"; field {fields[0]:F2}-{fields[^1]:F2}, median {fields[fields.Length / 2]:F2}");
            log(FormattableString.Invariant($"  {kind}: {ofKind.Length} of {target} ({reasons}){fieldSpread}{gathered}; closest spacing {(closest == double.MaxValue ? "-" : closest.ToString("F2", CultureInfo.InvariantCulture))}x its least"));
        }

        Settlement[] settled = [.. places.Where(p => p.Kind != SettlementKind.Hold)];
        int dense = settled.Count(p => field.Density(p.X, p.Z, p.Kind) >= DenseCountry);
        int west = settled.Count(p => p.X < 0);
        int empty = settled.Count(p => field.Density(p.X, p.Z, p.Kind) <= 0);
        int forbidden = settled.Count(p => design.BeyondFrontier(p.X / radius, p.Z / radius) || design.InNeck(p.X / radius, p.Z / radius));
        int high = settled.Count(p => drainage.GroundAt(p.X, p.Z) > field.Design.HighestGroundMetres);
        log(FormattableString.Invariant($"  clustering: {dense} of {settled.Length} in the densest country (area density {DenseCountry:F1}+), {west} west of the middle; {empty} where the areas give none, {forbidden} in the frontier or neck, {high} above {field.Design.HighestGroundMetres:F0} m"));
        foreach (Settlement place in places)
            log(FormattableString.Invariant($"    {place.Kind} {place.Name} at ({place.X / 1000:F1}, {place.Z / 1000:F1}) km, {place.Reason}{(place.Parent is null ? "" : $" about {place.Parent}")}, field {place.Field:F2}"));

        if (picture is not null) Draw(map, field, places, picture);
        return 0;
    }

    /// <summary>The land by height (grey, sea dark), the town's settlement field (green, brighter where denser) and every place, as a binary PPM.</summary>
    private static void Draw(WorldMap map, SettlementField field, IReadOnlyList<Settlement> places, string path)
    {
        MapDrainage drainage = MapRegions.For(map).Drainage;
        MapGrid grid = drainage.Grid;
        double radius = map.Radius, cell = 2 * radius / Pixels;
        byte[] rgb = new byte[Pixels * Pixels * 3];
        Parallel.For(0, Pixels, row =>
        {
            for (int col = 0; col < Pixels; col++)
            {
                double x = -radius + ((col + 0.5) * cell), z = -radius + ((row + 0.5) * cell);
                double e = drainage.GroundAt(x, z);
                int o = ((row * Pixels) + col) * 3;
                if (e < GenerationConstants.WaterLevel) { (rgb[o], rgb[o + 1], rgb[o + 2]) = (20, 30, 70); continue; }
                byte g = (byte)Math.Clamp(60 + (e / 25), 60, 200);
                double value = field.At(grid.Nearest(x, z), SettlementKind.Village);
                (rgb[o], rgb[o + 1], rgb[o + 2]) = ((byte)(g * (1 - (0.5 * value))), (byte)Math.Min(255, g + (90 * value)), (byte)(g * (1 - (0.5 * value))));
            }
        });

        void Plot(double x, double z, (byte R, byte G, byte B) colour, int size)
        {
            int col = (int)((x + radius) / cell), row = (int)((z + radius) / cell);
            for (int dz = -size + 1; dz < size; dz++)
            for (int dx = -size + 1; dx < size; dx++)
            {
                int c = col + dx, w = row + dz;
                if (c < 0 || w < 0 || c >= Pixels || w >= Pixels) continue;
                int o = ((w * Pixels) + c) * 3;
                (rgb[o], rgb[o + 1], rgb[o + 2]) = colour;
            }
        }

        foreach (Reach reach in drainage.Network.Reaches)
        {
            if (reach.Flow < WaterNetwork.CanoeFlow) continue;
            foreach (int node in reach.Nodes) Plot(grid.X(node), grid.Z(node), (50, 90, 170), 1);
        }

        foreach (Settlement place in places.OrderByDescending(p => SettledLand.Rank(p.Kind)))
        {
            (int r, int g, int b, int size) = place.Kind switch
            {
                SettlementKind.Port => (255, 255, 255, 6),
                SettlementKind.Town => (230, 40, 40, 5),
                SettlementKind.Hold => (40, 220, 230, 5),
                SettlementKind.Village => (250, 150, 30, 4),
                SettlementKind.Hamlet => (250, 230, 60, 3),
                SettlementKind.Farmstead => (200, 255, 160, 2),
                _ => (230, 60, 230, 4),
            };
            Plot(place.X, place.Z, (0, 0, 0), size + 1);
            Plot(place.X, place.Z, ((byte)r, (byte)g, (byte)b), size);
        }

        using FileStream file = File.Create(path);
        file.Write(System.Text.Encoding.ASCII.GetBytes($"P6\n{Pixels} {Pixels}\n255\n"));
        file.Write(rgb);
    }
}
