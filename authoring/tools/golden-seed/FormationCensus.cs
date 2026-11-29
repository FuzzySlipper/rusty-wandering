using System.Globalization;
using System.IO.Compression;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using CraftSurvive.Game.Modules.Dungeons;
using CraftSurvive.Game.Modules.WorldGen;

namespace GoldenSeed;

/// <summary>
/// Formations per planned box against the landmark caves' (#11220): a sample of the plan's systems by style and by box role,
/// each box generated as the walking session generates it and again with one planned switch at a time put back to the
/// landmark caves' (no water table target, no planned spring, the landmark settings), so the switch that moves the count shows.
/// </summary>
internal static class FormationCensus
{
    private static readonly string[] Styles = ["ActiveRiver", "Relict", "Hypogene", "Ice"];

    internal static int Run(TerrainRecipe recipe, string summaryFile, int singles, int multis, Action<string> say)
    {
        JsonArray systems;
        using (GZipStream gz = new(File.OpenRead(summaryFile), CompressionMode.Decompress))
        {
            systems = JsonNode.Parse(gz)!["systems"]!.AsArray();
        }

        say("id\tstyle\tboxes\tlevels\tbox\tlevel\ttable\tspring\tvariant\tformations\teras\tchambers\tconduits");
        for (int style = 0; style < Styles.Length; style++)
        {
            List<string> single = [], multi = [];
            foreach (JsonNode? s in systems)
            {
                if (s!["st"]!.GetValue<int>() != style) continue;
                (s["boxes"]!.AsArray().Count == 1 ? single : multi).Add(s["id"]!.GetValue<string>());
            }

            // A spread of each: every n-th, so the sample is not one corner of the map.
            foreach (string id in Spread(single, singles).Concat(Spread(multi, multis)))
            {
                if (recipe.Underground.System(id) is not PlannedUnderground.Placed placed) continue;
                UndergroundSystem system = placed.System;
                for (int b = 0; b < system.Boxes.Count; b++)
                {
                    (ulong seed, CaveSetting setting, KarstCave.Settings settings) = PlannedCaveSettings.For(system, b, UnderCaves.Settings());
                    KarstCave.Settings landmark = UnderCaves.Settings() with { WayIn = settings.WayIn ?? new System.Numerics.Vector2(12.5f, 48.5f) };
                    (string Name, CaveSetting Setting, KarstCave.Settings Settings)[] variants =
                    [
                        ("planned", setting, settings),
                        ("noTable", setting, settings with { WaterTableTarget = null }),
                        ("noSpring", setting, settings with { SpringAt = null }),
                        ("landmark", CaveSetting.Temperate, landmark),
                    ];
                    foreach (var v in variants)
                    {
                        string verdict = KarstCave.Generate(seed, 1d, null, v.Setting, v.Settings).Verdict.Reason;
                        string eras = Regex.Match(verdict, @"eras (\S+)") is { Success: true } e ? e.Groups[1].Value : "?";
                        say(string.Join('\t', id, Styles[style], system.Boxes.Count, system.Levels, b, system.Boxes[b].GridY,
                            v.Settings.WaterTableTarget?.ToString("F1", CultureInfo.InvariantCulture) ?? "-",
                            v.Settings.SpringAt is System.Numerics.Vector2 sp ? FormattableString.Invariant($"{sp.X:F0},{sp.Y:F0}") : "-", v.Name,
                            Count(verdict, "formations"), eras, Count(verdict, "chambers"), Count(verdict, "conduits")));
                    }
                }
            }
        }

        return 0;
    }

    private static IEnumerable<string> Spread(List<string> ids, int take) =>
        ids.Count == 0 || take == 0 ? [] : Enumerable.Range(0, Math.Min(take, ids.Count)).Select(i => ids[(int)((long)i * ids.Count / Math.Min(take, ids.Count))]);

    private static long Count(string text, string word) =>
        Regex.Match(text, $@"(\d+) {word}") is { Success: true } m ? long.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) : 0;
}
