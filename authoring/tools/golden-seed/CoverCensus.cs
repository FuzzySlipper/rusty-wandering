using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Text.Json.Nodes;
using System.Numerics;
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
    /// <summary>A test trench's width (its Gaussian's scale), metres.</summary>
    private const double TrenchWidthMetres = 12;

    /// <summary>The coarse probe that finds boxes the ground comes low over, metres apart.</summary>
    private const int ProbeMetres = 8;


    /// <param name="intoBox">A box is taken where its ceiling comes at least this far down into it somewhere (metres; 0 for anywhere).</param>
    /// <param name="trench">
    /// A test (#11332 R11332-2): metres of a valley cut across each box's middle (along x, a Gaussian 12 m wide), lowered from the
    /// walked ground under it, so the seal has real air to cut in the blind box; 0 reads the world's own ground.
    /// </param>
    internal static int Run(TerrainRecipe recipe, string summaryFile, int boxes, int start, double intoBox, Action<string> say, double trench = 0)
    {
        JsonArray systems;
        using (GZipStream gz = new(File.OpenRead(summaryFile), CompressionMode.Decompress))
        {
            systems = JsonNode.Parse(gz)!["systems"]!.AsArray();
        }

        Func<double, double, double> world = recipe.Underground.Surface;
        say("id\tbox\tstyle\tlowestCeiling\tvariant\tair\tsealCut\tcutShare\toverburdenMs\tgenerateMs\tformations\tchambers\tconduits\twalkerFound\twalkerLegs\tonShape\tcomposed\teras");
        int taken = 0, scanned = 0, boxesScanned = 0;
        // Systems in the summary's order, which is tile by tile, from a start row: neighbours share their region tiles.
        int first = Math.Clamp(start, 0, systems.Count - 1);
        long[] airTotal = new long[2], cutTotal = new long[2], formationTotal = new long[2], foundTotal = new long[2], legTotal = new long[2], runtimeTotal = new long[2], shapeTotal = new long[2];
        List<double> overburdenMs = [];
        for (int s = first; s < systems.Count && taken < boxes; s++)
        {
            string id = systems[s]!["id"]!.GetValue<string>();
            if (recipe.Underground.System(id) is not PlannedUnderground.Placed placed) continue;
            UndergroundSystem system = placed.System;
            if (++scanned % 20 == 0) Console.Error.WriteLine($"scanned {scanned} systems, {taken} boxes taken");
            foreach (UndergroundBox box in system.Boxes)
            {
                // One valley across the whole system, so the boxes a link joins see the same ground at its face.
                double middleZ = system.AnchorZ;
                Func<double, double, double> ground = trench <= 0 ? world
                    : (x, z) => world(x, z) - (trench * Math.Exp(-((z - middleZ) / TrenchWidthMetres) * ((z - middleZ) / TrenchWidthMetres)));
                boxesScanned++;
                if (taken >= boxes || !LowOver(box, ground, intoBox)) continue;
                taken++;
                Stopwatch clock = Stopwatch.StartNew();
                (ulong seed, CaveSetting setting, KarstCave.Settings covered) = PlannedCaveSettings.For(system, box.Index, UnderCaves.Settings(), ground);
                double coverMs = clock.Elapsed.TotalMilliseconds;
                overburdenMs.Add(coverMs);
                KarstCave.Overburden overburden = covered.Overburden!;
                CavePlacement placement = placed.Boxes[box.Index];
                (string Name, KarstCave.Settings Settings)[] variants = [("blind", covered with { Overburden = null }), ("covered", covered)];
                for (int v = 0; v < variants.Length; v++)
                {
                    clock.Restart();
                    DungeonCandidate candidate = DungeonCandidates.Generate(DungeonApproach.Karst, seed, 0, 1d, null, setting, variants[v].Settings);
                    double generateMs = clock.Elapsed.TotalMilliseconds;
                    DungeonVolume volume = candidate.AllVoxels.Volume;
                    long air = 0, cut = 0;
                    // The box as the walking session composes it (CaveUnderground.At): the cave's air under the seal, and the
                    // overworld's tendrils' air wherever they reach; everything else rock.
                    int sx = volume.SizeX, sy = volume.SizeY, sz = volume.SizeZ;
                    // The finished shape as the generator's own walker reads it (its touch-up's input), then composed.
                    Func<Vector3, float> shape = candidate.Layout.Shape ?? (q => volume.At((int)q.X, (int)q.Y, (int)q.Z) == BlockId.Air ? 1f : -1f);
                    (bool[] composed, bool[] composedRock) = CaveWalker.Cells(sx, sy, sz, shape);
                    for (int k = 0; k < sz; k++)
                        for (int i = 0; i < sx; i++)
                        {
                            // The seal keeps a voxel below its column's ground less the roof: the ceiling, in box metres.
                            float ceiling = overburden.CeilingAtColumn(i, k);
                            for (int j = 0; j < sy; j++)
                            {
                                Vector3 at = placement.ToWorld(new Vector3(i + 0.5f, j + 0.5f, k + 0.5f));
                                bool tendril = placement.TendrilOpen(at) > 0f;
                                bool open = volume.At(i, j, k) == BlockId.Air;
                                if (open) air++;
                                if (open && j >= ceiling && !tendril) cut++;
                                int cell = (((k * sy) + j) * sx) + i;
                                if (tendril) composed[cell] = composedRock[cell] = false;
                                else if (j >= ceiling) composed[cell] = composedRock[cell] = true;
                            }
                        }

                    CaveWalker runtime = new(sx, sy, sz, composed, editMargin: 1, rock: composedRock);
                    // The same check on the uncomposed shape, so what the composition alone breaks shows.
                    (bool[] plain, bool[] plainRock) = CaveWalker.Cells(sx, sy, sz, shape);
                    CaveWalker generated = new(sx, sy, sz, plain, editMargin: 1, rock: plainRock);
                    IReadOnlyList<KarstCave.WalkerLeg> walked = [.. (candidate.Karst?.WalkerLegs ?? []).Where(l => l.Found && generated.Find(l.From, l.To, edits: false) is not null)];
                    int runtimeFound = walked.Count(l => runtime.Find(l.From, l.To, edits: false) is not null);

                    string verdict = candidate.Verdict.Reason;
                    IReadOnlyList<KarstCave.WalkerLeg> legs = candidate.Karst?.WalkerLegs ?? [];
                    int found = legs.Count(l => l.Found);
                    airTotal[v] += air;
                    cutTotal[v] += cut;
                    formationTotal[v] += Count(verdict, "formations");
                    foundTotal[v] += found;
                    runtimeTotal[v] += runtimeFound;
                    shapeTotal[v] += walked.Count;
                    legTotal[v] += legs.Count;
                    string eras = Regex.Match(verdict, @"eras (\S+)") is { Success: true } e ? e.Groups[1].Value : "?";
                    say(string.Join('\t', id, box.Index, system.Style, overburden.LowestCeiling.ToString("F1", CultureInfo.InvariantCulture), variants[v].Name, air, cut,
                        (cut / (double)Math.Max(1, air)).ToString("P2", CultureInfo.InvariantCulture), coverMs.ToString("F0", CultureInfo.InvariantCulture),
                        generateMs.ToString("F0", CultureInfo.InvariantCulture), Count(verdict, "formations"), Count(verdict, "chambers"), Count(verdict, "conduits"),
                        found, legs.Count, walked.Count, runtimeFound, eras));
                }
            }
        }

        say(string.Create(CultureInfo.InvariantCulture, $"# {scanned} systems, {boxesScanned} boxes read; {taken} with the ground's roof {intoBox:F0} m or more into their top"));
        for (int v = 0; v < 2; v++)
        {
            say(string.Create(CultureInfo.InvariantCulture,
                $"# {(v == 0 ? "blind" : "covered")}: {taken} boxes, air {airTotal[v]}, seal cut {cutTotal[v]} ({cutTotal[v] / (double)Math.Max(1, airTotal[v]):P2}), formations {formationTotal[v]}, walker legs found {foundTotal[v]}/{legTotal[v]}, walking on the finished shape {shapeTotal[v]}, of those still walking on the box as the walking session composes it {runtimeTotal[v]}"));
        }

        if (overburdenMs.Count > 0)
        {
            overburdenMs.Sort();
            say(string.Create(CultureInfo.InvariantCulture,
                $"# overburden per box: median {overburdenMs[overburdenMs.Count / 2]:F0} ms, most {overburdenMs[^1]:F0} ms ({(96 + (2 * PlannedCaveSettings.OverburdenMarginMetres)) * (96 + (2 * PlannedCaveSettings.OverburdenMarginMetres))} columns)"));
        }

        return 0;
    }

    /// <summary>
    /// The cave shader's world beds (#11332 R11332-1) are the generator's: cave-rock-detail.wgsl's formation, beds, salt and split
    /// against CanyonStrata's and the limestone's bed thickness, and a box's partings at the strata's boundaries and their splits.
    /// </summary>
    internal static bool CheckBeds(string repo, Action<string> log)
    {
        string wgsl = File.ReadAllText(Path.Combine(repo, "content", "game", "shaders", "cave-rock-detail.wgsl"));
        double Constant(string name) => double.Parse(Regex.Match(wgsl, $@"const {name}: (?:f32|i32) = ([-0-9.e]+);").Groups[1].Value, CultureInfo.InvariantCulture);
        bool ok = Constant("FORMATION_METRES") == CanyonStrata.FormationMetres && Constant("FORMATION_BEDS") == CanyonStrata.BedsPerFormation
            && Constant("STRATA_SALT") == CanyonStrata.Salt && Constant("SPLIT_METRES") == RockKinds.Of(RockKind.Limestone).BedMetres;
        // A box's partings include every strata boundary within it.
        const double originY = 300;
        float[] partings = PlannedCaveSettings.Partings(originY, 64f);
        foreach (CanyonStrata.Bed bed in CanyonStrata.Formation(CanyonStrata.FormationAt(originY)).Concat(CanyonStrata.Formation(CanyonStrata.FormationAt(originY) + 1)))
        {
            double at = bed.Bottom - originY;
            if (at > 0 && at < 64 && !partings.Any(p => Math.Abs(p - at) < 1e-3)) ok = false;
        }

        log(ok ? "ok: the cave shader's world beds are CanyonStrata's, and a box's partings hold every strata boundary" : "FAIL: the cave shader's world beds or a box's partings disagree with CanyonStrata");
        return ok;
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
