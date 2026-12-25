using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.Json;
using CraftSurvive.Game.Modules.Terrain;
using CraftSurvive.Game.Modules.WorldGen;

namespace CraftSurvive.Game.Modules.World;

internal sealed partial class WorldExport
{
    /// <summary>
    /// Every place, cave way and crossing whose anchor cell lies in one region tile's owned square (#11125): the whole continent is
    /// these pages, one a tile. Places and cave ways are decided here, on the thread that owns the keyed draws; a crossing's two
    /// draws are made here too, a batch at a time, and its scan of the ground is shared among <paramref name="workers"/> threads,
    /// as the chunk workers share it (#10907). Places are [cellX, cellZ, kind, x, z, ground, height, variant, aspect]; crossings
    /// [cellX, cellZ, fromX, fromZ, toX, toZ, deck]; a cave carries what its interior is generated from (seed and setting).
    /// </summary>
    /// <param name="stage">Told each stage's wall time in seconds as it ends (#11126): "places" (the sites, caves among them) and
    /// "crossings".</param>
    internal string Tile(int tileX, int tileZ, int workers, Action<string, double>? stage = null)
    {
        if (workers < 1) throw new ArgumentOutOfRangeException(nameof(workers));
        long stageFrom = System.Diagnostics.Stopwatch.GetTimestamp();
        void Stage(string name)
        {
            stage?.Invoke(name, System.Diagnostics.Stopwatch.GetElapsedTime(stageFrom).TotalSeconds);
            stageFrom = System.Diagnostics.Stopwatch.GetTimestamp();
        }

        TerrainRecipe terrain = recipe.Value;
        double half = MapRegions.TileSpacing / 2, centreX = tileX * MapRegions.TileSpacing, centreZ = tileZ * MapRegions.TileSpacing;
        long cell = PoiConstants.CellSize, edge = (long)(map.Radius / cell) + 1;
        long firstX = Math.Max(-edge, GridMath.FloorDivide((long)(centreX - half), cell)), lastX = Math.Min(edge, GridMath.FloorDivide((long)(centreX + half), cell) - 1);
        long firstZ = Math.Max(-edge, GridMath.FloorDivide((long)(centreZ - half), cell)), lastZ = Math.Min(edge, GridMath.FloorDivide((long)(centreZ + half), cell) - 1);
        List<(long X, long Z)> cells = [];
        for (long z = firstZ; z <= lastZ; z++)
        for (long x = firstX; x <= lastX; x++)
            cells.Add((x, z));

        ParallelOptions parallel = new() { MaxDegreeOfParallelism = workers };
        // Pre-gate this tile's own underground sites in parallel before the cell scan: otherwise the first cell
        // hitting MouthsIn/SpringsIn serializes every site in the tile inside UndergroundPlanner.Network's Lazy lock.
        if (workers > 1 && map.Scale.Continental)
        {
            UndergroundPlanner planner = terrain.Underground.Planner;
            Parallel.ForEach(planner.Skeleton(tileX, tileZ).Sites, parallel, site => planner.Gate(site));
        }

        // Each cell's sites: its own, and any further plan mouth's (#11220 R11220-1).
        PoiSite[][] foundSites = new PoiSite[cells.Count][];
        Parallel.For(0, cells.Count, parallel, k =>
        {
            foundSites[k] = [.. terrain.Placement.SitesAt(cells[k].X, cells[k].Z)];
        });
        List<PoiSite> sites = [.. foundSites.SelectMany(found => found)];

        Stage("places");
        CrossingSite?[] crossings = new CrossingSite?[cells.Count];
        Parallel.For(0, cells.Count, parallel, k =>
        {
            crossings[k] = terrain.Crossings.SiteAt(cells[k].X, cells[k].Z);
        });

        Stage("crossings");

        return Json(writer =>
        {
            writer.WriteStartArray("tile");
            writer.WriteNumberValue(tileX);
            writer.WriteNumberValue(tileZ);
            writer.WriteEndArray();
            writer.WriteNumber("cells", cells.Count);
            writer.WriteStartArray("places");
            foreach (PoiSite site in sites)
            {
                writer.WriteStartArray();
                foreach (long value in (ReadOnlySpan<long>)[site.CellX, site.CellZ, (long)site.Kind, site.X, site.Z, site.Ground, site.Height, site.Variant, site.Aspect])
                {
                    writer.WriteNumberValue(value);
                }

                writer.WriteEndArray();
            }

            writer.WriteEndArray();
            writer.WriteStartArray("caves");
            foreach (PoiSite site in sites)
            {
                // A mouth's cave is its planned box (#11220), generated with the plan's own seed and setting.
                if (terrain.Caves.For(site) is not CavePlacement cave || cave.Planned is not PlannedBox planned) continue;
                UndergroundBox box = planned.Box;
                writer.WriteStartObject();
                writer.WriteString("id", site.Id);
                writer.WriteNumber("x", site.X);
                writer.WriteNumber("z", site.Z);
                writer.WriteNumber("ground", site.Ground);
                writer.WriteString("system", planned.System.Id);
                writer.WriteNumber("boxIndex", box.Index);
                writer.WriteString("seed", box.BoxSeed.ToString("x16", CultureInfo.InvariantCulture));
                writer.WriteStartArray("setting");
                writer.WriteNumberValue(planned.System.Temperature);
                writer.WriteNumberValue(planned.System.Moisture);
                writer.WriteNumberValue(box.DepthBelowSurface);
                writer.WriteEndArray();
                writer.WriteNumber("turns", cave.QuarterTurns);
                CaveWay(writer, cave, site);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteStartArray("crossings");
            foreach (CrossingSite? found in crossings)
            {
                if (found is not CrossingSite crossing) continue;
                writer.WriteStartArray();
                foreach (long value in (ReadOnlySpan<long>)[crossing.CellX, crossing.CellZ, crossing.FromX, crossing.FromZ, crossing.ToX, crossing.ToZ, crossing.DeckY])
                {
                    writer.WriteNumberValue(value);
                }

                writer.WriteEndArray();
            }

            writer.WriteEndArray();
        });
    }

    /// <summary>How near its mouth a mouth's own tendril starts, in metres (one starts just outside it, #11219).</summary>
    private const float MouthTendrilReach = 8f;

    /// <summary>
    /// A mouth's way underground: its own tendril's centre line (#11220: a box holds one per mouth; none for a cliff mouth, which
    /// opens straight into the box), and the box.
    /// </summary>
    private static void CaveWay(Utf8JsonWriter writer, CavePlacement cave, PoiSite mouth)
    {
        System.Numerics.Vector2 at = new(mouth.X, mouth.Z);
        CaveTendril? own = cave.Tendrils.Where(t => t.Path.Count > 0)
            .MinBy(t => System.Numerics.Vector2.Distance(new System.Numerics.Vector2(t.Path[0].X, t.Path[0].Z), at));
        IReadOnlyList<System.Numerics.Vector3> path = own is not null
            && System.Numerics.Vector2.Distance(new System.Numerics.Vector2(own.Path[0].X, own.Path[0].Z), at) <= MouthTendrilReach ? own.Path : [];
        writer.WriteStartArray("path");
        foreach (System.Numerics.Vector3 point in path)
        {
            writer.WriteNumberValue(Math.Round(point.X, 1));
            writer.WriteNumberValue(Math.Round(point.Y, 1));
            writer.WriteNumberValue(Math.Round(point.Z, 1));
        }

        writer.WriteEndArray();
        writer.WriteStartArray("box");
        foreach (long value in (ReadOnlySpan<long>)[cave.BoxMinimum.X, cave.BoxMinimum.Y, cave.BoxMinimum.Z, cave.BoxMaximum.X, cave.BoxMaximum.Y, cave.BoxMaximum.Z])
        {
            writer.WriteNumberValue(value);
        }

        writer.WriteEndArray();
    }

    private static string Json(Action<Utf8JsonWriter> body)
    {
        ArrayBufferWriter<byte> buffer = new();
        using (Utf8JsonWriter writer = new(buffer))
        {
            writer.WriteStartObject();
            body(writer);
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }
}
