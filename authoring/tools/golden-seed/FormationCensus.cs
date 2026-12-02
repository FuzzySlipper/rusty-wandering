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
                    (ulong seed, CaveSetting setting, KarstCave.Settings settings) = PlannedCaveSettings.For(system, b, UnderCaves.Settings(), recipe.Underground.Surface);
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

    /// <summary>
    /// What a system's style makes of its caves (#11234): a spread of each style's boxes (half from single-box systems, half from
    /// multi-box ones, one box a system), each generated as the walking session generates it, with its formations, live water
    /// (the 1 m cells of its lakes and pools; mist sumps apart), eras, chambers, conduits and sinks that ran; then each style's
    /// means and how often each era appears.
    /// </summary>
    /// <param name="blind">Generates each box without its overburden (#11332), as before it: the census to compare against.</param>
    internal static int RunStyles(TerrainRecipe recipe, string summaryFile, int perStyle, Action<string> say, string? only = null, bool blind = false)
    {
        JsonArray systems;
        using (GZipStream gz = new(File.OpenRead(summaryFile), CompressionMode.Decompress))
        {
            systems = JsonNode.Parse(gz)!["systems"]!.AsArray();
        }

        say("id\tstyle\tboxes\tbox\tlevel\ttable\tformations\tliveWater\tfrozenWater\tmistSump\teras\tchambers\tconduits\tkit");
        List<string> summary = [];
        for (int style = 0; style < Styles.Length; style++)
        {
            if (only is not null && !string.Equals(only, Styles[style], StringComparison.OrdinalIgnoreCase)) continue;
            List<string> single = [], multi = [];
            foreach (JsonNode? s in systems)
            {
                if (s!["st"]!.GetValue<int>() != style) continue;
                (s["boxes"]!.AsArray().Count == 1 ? single : multi).Add(s["id"]!.GetValue<string>());
            }

            List<(long Formations, long Water, long Frozen, long Mist, string[] Eras, long Chambers, long Conduits)> rows = [];
            foreach (string id in Spread(single, perStyle / 2).Concat(Spread(multi, perStyle - (perStyle / 2))))
            {
                if (recipe.Underground.System(id) is not PlannedUnderground.Placed placed) continue;
                UndergroundSystem system = placed.System;
                // One box a system, the same one each run: the system's seed picks it.
                int b = (int)(system.Seed % (ulong)system.Boxes.Count);
                (ulong seed, CaveSetting setting, KarstCave.Settings settings) = PlannedCaveSettings.For(system, b, UnderCaves.Settings(), recipe.Underground.Surface);
                if (blind) settings = settings with { Overburden = null };
                var generated = KarstCave.Generate(seed, 1d, null, setting, settings);
                string verdict = generated.Verdict.Reason;
                string[] eras = Regex.Match(verdict, @"eras (\S+)") is { Success: true } e ? e.Groups[1].Value.Split('+') : [];
                IReadOnlyList<WaterZone> zones = generated.Layout.WaterZones ?? [];
                // Live water is still water that is not frozen (R11234-1): an ice box's frozen pools are ice, counted apart.
                long water = zones.Where(z => z.Kind is WaterZoneKind.Lake or WaterZoneKind.Pool && !z.Frozen).Sum(z => (long)z.Cells.Count);
                long frozen = zones.Where(z => z.Kind is WaterZoneKind.Lake or WaterZoneKind.Pool && z.Frozen).Sum(z => (long)z.Cells.Count);
                long mist = zones.Where(z => z.Kind == WaterZoneKind.MistSump).Sum(z => (long)z.Cells.Count);
                long formations = Count(verdict, "formations"), chambers = Count(verdict, "chambers"), conduits = Count(verdict, "conduits");
                rows.Add((formations, water, frozen, mist, eras, chambers, conduits));
                say(string.Join('\t', id, Styles[style], system.Boxes.Count, b, system.Boxes[b].GridY,
                    settings.WaterTableTarget?.ToString("F1", CultureInfo.InvariantCulture) ?? "-", formations, water, frozen, mist, string.Join('+', eras), chambers, conduits,
                    generated.Layout.Kit.Count));
            }

            if (rows.Count == 0) continue;
            string mix = string.Join(" ", Enum.GetNames<KarstCave.Era>()
                .Select(era => (era, share: rows.Count(r => r.Eras.Contains(era)) / (double)rows.Count))
                .Where(x => x.share > 0).Select(x => FormattableString.Invariant($"{x.era} {x.share:P0}")));
            summary.Add(FormattableString.Invariant(
                $"{Styles[style]}: {rows.Count} boxes; formations {rows.Average(r => r.Formations):F0}; live water {rows.Average(r => r.Water):F0} m3 (boxes with any {rows.Count(r => r.Water > 0)}); frozen water {rows.Average(r => r.Frozen):F0} m3 (boxes with any {rows.Count(r => r.Frozen > 0)}); mist sump {rows.Average(r => r.Mist):F0} m3; chambers {rows.Average(r => r.Chambers):F1}; conduits {rows.Average(r => r.Conduits):F0}; eras {rows.Average(r => r.Eras.Length):F1} a box: {mix}"));
        }

        say("");
        foreach (string line in summary) say(line);
        return 0;
    }

    private static IEnumerable<string> Spread(List<string> ids, int take) =>
        ids.Count == 0 || take == 0 ? [] : Enumerable.Range(0, Math.Min(take, ids.Count)).Select(i => ids[(int)((long)i * ids.Count / Math.Min(take, ids.Count))]);

    private static long Count(string text, string word) =>
        Regex.Match(text, $@"(\d+) {word}") is { Success: true } m ? long.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) : 0;
}
