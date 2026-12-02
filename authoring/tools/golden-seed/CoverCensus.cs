using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using CraftSurvive.Game.Modules.Content;
using CraftSurvive.Game.Modules.Dungeons;
using CraftSurvive.Game.Modules.WorldGen;

namespace GoldenSeed;

/// <summary>
/// What the seal cut from planned boxes under low ground, and what a box generated with its overburden leaves for it (#11332):
/// a spread of the plan's boxes whose ground comes within the overworld's roof of their top, each generated blind (as before the
/// overburden) and with it, counting its air and the air the seal closes (a voxel at or above its column's ground less
/// <see cref="CavePlacement.RoofMetres"/>, as CaveUnderground.At closes it), with the overburden's own cost, the generation's,
/// and its formations, chambers and walker legs found, so a change to routes or formations shows.
/// </summary>
internal static class CoverCensus
{
    /// <summary>The coarse probe that finds boxes the ground comes low over, metres apart.</summary>
    private const int ProbeMetres = 8;


    /// <param name="intoBox">A box is taken where its ceiling comes at least this far down into it somewhere (metres; 0 for anywhere).</param>
    internal static int Run(TerrainRecipe recipe, string summaryFile, int boxes, int start, double intoBox, Action<string> say)
    {
        JsonArray systems;
        using (GZipStream gz = new(File.OpenRead(summaryFile), CompressionMode.Decompress))
        {
            systems = JsonNode.Parse(gz)!["systems"]!.AsArray();
        }

        Func<double, double, double> ground = recipe.Underground.Ground;
        say("id\tbox\tstyle\tlowestCeiling\tvariant\tair\tsealCut\tcutShare\toverburdenMs\tgenerateMs\tformations\tchambers\tconduits\twalkerFound\twalkerLegs\teras");
        int taken = 0, scanned = 0, boxesScanned = 0;
        // Systems in the summary's order, which is tile by tile, from a start row: neighbours share their region tiles.
        int first = Math.Clamp(start, 0, systems.Count - 1);
        long[] airTotal = new long[2], cutTotal = new long[2], formationTotal = new long[2], foundTotal = new long[2], legTotal = new long[2];
        List<double> overburdenMs = [];
        for (int s = first; s < systems.Count && taken < boxes; s++)
        {
            string id = systems[s]!["id"]!.GetValue<string>();
            if (recipe.Underground.System(id) is not PlannedUnderground.Placed placed) continue;
            UndergroundSystem system = placed.System;
            if (++scanned % 20 == 0) Console.Error.WriteLine($"scanned {scanned} systems, {taken} boxes taken");
            foreach (UndergroundBox box in system.Boxes)
            {
                boxesScanned++;
                if (taken >= boxes || !LowOver(box, ground, intoBox)) continue;
                taken++;
                Stopwatch clock = Stopwatch.StartNew();
                (ulong seed, CaveSetting setting, KarstCave.Settings covered) = PlannedCaveSettings.For(system, box.Index, UnderCaves.Settings(), ground);
                double coverMs = clock.Elapsed.TotalMilliseconds;
                overburdenMs.Add(coverMs);
                KarstCave.Overburden overburden = covered.Overburden!;
                (string Name, KarstCave.Settings Settings)[] variants = [("blind", covered with { Overburden = null }), ("covered", covered)];
                for (int v = 0; v < variants.Length; v++)
                {
                    clock.Restart();
                    DungeonCandidate candidate = DungeonCandidates.Generate(DungeonApproach.Karst, seed, 0, 1d, null, setting, variants[v].Settings);
                    double generateMs = clock.Elapsed.TotalMilliseconds;
                    DungeonVolume volume = candidate.AllVoxels.Volume;
                    long air = 0, cut = 0;
                    for (int k = 0; k < volume.SizeZ; k++)
                        for (int i = 0; i < volume.SizeX; i++)
                        {
                            // The seal keeps a voxel below its column's ground less the roof: the ceiling, in box metres.
                            float ceiling = overburden.CeilingAtColumn(i, k);
                            for (int j = 0; j < volume.SizeY; j++)
                            {
                                if (volume.At(i, j, k) != BlockId.Air) continue;
                                air++;
                                if (j >= ceiling) cut++;
                            }
                        }

                    string verdict = candidate.Verdict.Reason;
                    IReadOnlyList<KarstCave.WalkerLeg> legs = candidate.Karst?.WalkerLegs ?? [];
                    int found = legs.Count(l => l.Found);
                    airTotal[v] += air;
                    cutTotal[v] += cut;
                    formationTotal[v] += Count(verdict, "formations");
                    foundTotal[v] += found;
                    legTotal[v] += legs.Count;
                    string eras = Regex.Match(verdict, @"eras (\S+)") is { Success: true } e ? e.Groups[1].Value : "?";
                    say(string.Join('\t', id, box.Index, system.Style, overburden.LowestCeiling.ToString("F1", CultureInfo.InvariantCulture), variants[v].Name, air, cut,
                        (cut / (double)Math.Max(1, air)).ToString("P2", CultureInfo.InvariantCulture), coverMs.ToString("F0", CultureInfo.InvariantCulture),
                        generateMs.ToString("F0", CultureInfo.InvariantCulture), Count(verdict, "formations"), Count(verdict, "chambers"), Count(verdict, "conduits"),
                        found, legs.Count, eras));
                }
            }
        }

        say(string.Create(CultureInfo.InvariantCulture, $"# {scanned} systems, {boxesScanned} boxes read; {taken} with the ground's roof {intoBox:F0} m or more into their top"));
        for (int v = 0; v < 2; v++)
        {
            say(string.Create(CultureInfo.InvariantCulture,
                $"# {(v == 0 ? "blind" : "covered")}: {taken} boxes, air {airTotal[v]}, seal cut {cutTotal[v]} ({cutTotal[v] / (double)Math.Max(1, airTotal[v]):P2}), formations {formationTotal[v]}, walker legs found {foundTotal[v]}/{legTotal[v]}"));
        }

        if (overburdenMs.Count > 0)
        {
            overburdenMs.Sort();
            say(string.Create(CultureInfo.InvariantCulture,
                $"# overburden per box: median {overburdenMs[overburdenMs.Count / 2]:F0} ms, most {overburdenMs[^1]:F0} ms ({(96 + (2 * PlannedCaveSettings.OverburdenMarginMetres)) * (96 + (2 * PlannedCaveSettings.OverburdenMarginMetres))} columns)"));
        }

        return 0;
    }

    /// <summary>Whether the ground comes within the overworld's roof of a box's top anywhere over it, on a coarse probe.</summary>
    private static bool LowOver(UndergroundBox box, Func<double, double, double> ground, double intoBox)
    {
        for (int z = 0; z <= box.ChunksZ * 16; z += ProbeMetres)
            for (int x = 0; x <= box.ChunksX * 16; x += ProbeMetres)
            {
                if (Math.Round(ground(box.OriginX + x, box.OriginZ + z)) - CavePlacement.RoofMetres < box.TopY - intoBox) return true;
            }

        return false;
    }

    private static long Count(string verdict, string what) =>
        Regex.Match(verdict, @"(\d+) " + what) is { Success: true } m ? long.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) : 0;
}
