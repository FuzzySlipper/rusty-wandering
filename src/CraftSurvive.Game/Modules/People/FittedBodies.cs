using System.Text.Json;
using CraftSurvive.Game.Modules.WorldGen;

namespace CraftSurvive.Game.Modules.People;

internal readonly record struct FittedBody(string Key, int HeightCm, float Scale);

/// <summary>Heights are independent of the Studio shape. Scale the complete dressed
/// person from the soles. The same named build fits several cuts and heads.</summary>
internal sealed class FittedBodies
{
    private readonly record struct Choice<T>(T Value, int Urban, int Mixed, int Rural)
    {
        internal int Weight(SettlementKind kind) => kind switch
        {
            SettlementKind.Port or SettlementKind.Town => Urban,
            SettlementKind.Village or SettlementKind.Hamlet or SettlementKind.Farmstead => Rural,
            _ => Mixed
        };
    }

    private readonly float nativeCm;
    private readonly Choice<string>[] builds;
    private readonly Choice<int>[] heights;

    internal FittedBodies(JsonElement library, string frameId)
    {
        var frame = library.GetProperty("frames").GetProperty(frameId);
        nativeCm = frame.GetProperty("statureM").GetSingle() * 100;
        int centre = frame.GetProperty("centreCm").GetInt32();
        static Choice<T> Read<T>(JsonElement row, T value) => new(value,
            row.GetProperty("urban").GetInt32(), row.GetProperty("mixed").GetInt32(), row.GetProperty("rural").GetInt32());
        builds = [.. frame.GetProperty("builds").EnumerateArray().Select(b => Read(b, b.GetProperty("key").GetString()!))];
        heights = [.. library.GetProperty("heights").EnumerateArray().Select(h => Read(h, centre + h.GetProperty("offsetCm").GetInt32()))];
    }

    internal FittedBody Pick(ulong seed, SettlementKind kind)
    {
        T Draw<T>(Choice<T>[] rows, string purpose)
        {
            double roll = TownPopulation.Unit($"recipe|{seed:x16}|{purpose}") * rows.Sum(r => r.Weight(kind));
            foreach (var row in rows)
            {
                roll -= row.Weight(kind);
                if (roll < 0) return row.Value;
            }
            return rows[^1].Value;
        }
        int cm = Draw(heights, "stature");
        return new(Draw(builds, "build"), cm, cm / nativeCm);
    }

    internal FittedBody? Preview(string key, int cm) =>
        builds.Any(b => b.Value == key) && heights.Any(h => h.Value == cm)
            ? new FittedBody(key, cm, cm / nativeCm) : null;
}
