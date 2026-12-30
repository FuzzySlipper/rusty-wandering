using System.Text.Json;
using CraftSurvive.Game.Modules.Content;
using CraftSurvive.Game.Modules.Terrain;
using CraftSurvive.Game.Modules.WorldGen;
using Rusty.Engine.Heightfields;

namespace CraftSurvive.Game.Tests;

/// <summary>
/// The far field's ground palette (#11498, after #10041 review R10041-1): FarGround.Natural decides a far cell's ground,
/// FarPalette its layer, one a ground, in one material the heightfield weighs whole. Each ground draws its own map (dry
/// meadow and snow stay distinct, as do a town's trodden earth and paving), the farmland's fields draw their crops' look in
/// the season, and where grounds meet every vertex weighs the grounds about it, so no ground is drawn as another.
/// </summary>
internal static class FarPaletteChecks
{
    private const int Reach = 2;
    private const int Side = 40;
    private const double CellMetres = FarGround.CellMetres, Gentle = 0, Height = 60;
    private const string GroundManifest = "content/game/textures/terrain-studies/materials.json";
    private const float WeightTolerance = 1e-5f;

    internal static void Run()
    {
        MapSample dry = new(Height, Temperature: 0.5, Moisture: 0.15, Rock: 0, Detail: 0.5);
        MapSample lush = new(Height, Temperature: 0.5, Moisture: 0.6, Rock: 0, Detail: 0.5);
        MapSample frozen = new(Height, Temperature: 0.05, Moisture: 0.5, Rock: 0, Detail: 0.5);
        BlockId dryGround = FarGround.Natural(dry, Gentle, Height, CellMetres);
        BlockId lushGround = FarGround.Natural(lush, Gentle, Height, CellMetres);
        BlockId snowGround = FarGround.Natural(frozen, Gentle, Height, CellMetres);
        Check.That(dryGround == BlockId.DryGrass && lushGround == BlockId.Grass && snowGround == BlockId.Snow,
            $"far ground by climate: dry {dryGround}, lush {lushGround}, frozen {snowGround}");

        string Map(BlockId block) => FarPalette.Layers[FarPalette.Layer(block)];
        Check.That(Map(BlockId.Grass) == "sage-ground" && Map(BlockId.Stone) == "ochre-rock" && Map(BlockId.Sand) == "dune-sand"
            && Map(BlockId.Snow) == "frost-stone" && Map(BlockId.Gravel) == "frost-stone" && Map(BlockId.DryGrass) == "dry-meadow"
            && Map(BlockId.TrodEarth) == "trodden-earth" && Map(BlockId.Paving) == "paving",
            "each far ground draws its walking ground's map: meadow, rock, sand, frost, dry meadow, trodden earth, paving");
        Check.That(FarPalette.Layer(BlockId.BurntGround) == FarPalette.MeadowLayer
            && FarPalette.Layer(BlockId.SproutingGround) == FarPalette.MeadowLayer,
            "burnt and sprouting fire scars stay ordinary meadow ground on the far field (#10296, #10400)");
        Check.That(FarPalette.Layers.Length == FarPalette.IceLayer + 1 && FarPalette.Layers[FarPalette.IceLayer] == FarShore.IceMap
            && FarPalette.Layers[FarPalette.RipeLayer] == FarPalette.RipeMap,
            "the palette ends with the ripe crops and ice (liquid water is the water channel's, #11496)");
        Check.That(FarPalette.Layers.Length <= HeightfieldTileSamples.MaxTerrainLayers && FarPalette.Layers.Distinct().Count() == FarPalette.Layers.Length,
            $"the palette's {FarPalette.Layers.Length} distinct layers fit a heightfield material ({HeightfieldTileSamples.MaxTerrainLayers})");
        Manifest();
        Fields();

        // Meadow with snow on one side, dry meadow beside it and along the snow's end, a town's earth and paving within the dry meadow and a ripe field:
        // each vertex's weights as the sampler gives them.
        int?[,] grid = new int?[Side, Side];
        for (int z = 0; z < Side; z++)
        for (int x = 0; x < Side; x++)
            grid[x, z] = FarPalette.Layer(x < 12 ? snowGround
                : x >= 14 && x < 22 && z >= 10 && z < 30 ? x < 17 ? BlockId.TrodEarth : x < 19 ? BlockId.Paving : dryGround
                : (x >= 24 && z >= 10 && z < 30) || z < 6 ? dryGround : lushGround);
        for (int z = 32; z < 38; z++)
        for (int x = 26; x < 34; x++)
            grid[x, z] = FarPalette.RipeLayer;
        int? At(int x, int z) => x < 0 || z < 0 || x >= Side || z >= Side ? null : grid[x, z];

        int[] weighed = new int[FarPalette.Layers.Length];
        int unnormal = 0, stray = 0, missing = 0, snowAndDry = 0;
        for (int z = 0; z < Side; z++)
        for (int x = 0; x < Side; x++)
        {
            int vx = x, vz = z;
            float[] weights = FarPalette.Weights((dx, dz) => At(vx + dx, vz + dz), Reach);
            if (Math.Abs(weights.Sum() - 1f) > WeightTolerance) unnormal++;
            HashSet<int> near = [];
            for (int dz = -Reach; dz <= Reach; dz++)
            for (int dx = -Reach; dx <= Reach; dx++)
                if (At(x + dx, z + dz) is int layer) near.Add(layer);
            for (int layer = 0; layer < weights.Length; layer++)
            {
                if (weights[layer] > 0) weighed[layer]++;
                if (weights[layer] > 0 && !near.Contains(layer)) stray++;
                if (weights[layer] <= 0 && near.Contains(layer)) missing++;
            }

            if (weights[FarPalette.FrostLayer] > 0 && weights[FarPalette.DryMeadowLayer] > 0) snowAndDry++;
        }

        Check.That(unnormal == 0 && stray == 0 && missing == 0,
            $"every vertex weighs exactly the grounds within its reach, summing to one ({unnormal} unnormalised, {stray} stray, {missing} missing)");
        int[] expected = [FarPalette.MeadowLayer, FarPalette.FrostLayer, FarPalette.DryMeadowLayer, FarPalette.EarthLayer, FarPalette.PavingLayer, FarPalette.RipeLayer];
        Check.That(expected.All(layer => weighed[layer] > 0), "the patch weighs meadow, frost, dry meadow, trodden earth, paving and ripe crops each in its own layer");
        Check.That(snowAndDry > 0, "where frost meets dry meadow the vertices weigh both");
        Console.WriteLine("Far ground: " + string.Join(", ", expected.Select(layer => $"{FarPalette.Layers[layer]} {weighed[layer]}"))
            + $" vertices; frost and dry meadow blend at {snowAndDry} (the old sets drew one as rock or meadow there).");
    }

    /// <summary>Every palette map is in the walking ground's set, which the far field's ground materials load.</summary>
    private static void Manifest()
    {
        string? root = AppContext.BaseDirectory;
        while (root is not null && !File.Exists(Path.Combine(root, GroundManifest))) root = Path.GetDirectoryName(root);
        Check.That(root is not null, "the ground manifest is found");
        if (root is null) return;
        using JsonDocument manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, GroundManifest)));
        HashSet<string> ids = [.. manifest.RootElement.EnumerateArray().Select(item => item.GetProperty("id").GetString()!)];
        string[] absent = [.. FarPalette.Layers.Where(name => !ids.Contains(name))];
        Check.That(absent.Length == 0, $"every far palette map is in the ground set ({string.Join(", ", absent)} are not)");
    }

    /// <summary>
    /// A field's look from afar follows its crop's phase (#11428): tilled earth where nothing hides it, green where the crop
    /// grows, gold where it is ripe or cut; and in summer, with the late sowing a season behind, the fields show all three.
    /// </summary>
    private static void Fields()
    {
        Check.That(FarPalette.Field(CropKind.Grain, CropPhase.Green) == FarPalette.MeadowLayer
            && FarPalette.Field(CropKind.Grain, CropPhase.Ripe) == FarPalette.RipeLayer
            && FarPalette.Field(CropKind.Grain, CropPhase.Stubble) == FarPalette.RipeLayer
            && FarPalette.Field(CropKind.Grain, CropPhase.Sown) == FarPalette.EarthLayer
            && FarPalette.Field(CropKind.Grain, CropPhase.Bare) == FarPalette.EarthLayer,
            "grain from afar: earth sown and bare, green growing, gold ripe and in stubble");
        Check.That(FarPalette.Field(CropKind.Hay, CropPhase.Green) == FarPalette.MeadowLayer
            && FarPalette.Field(CropKind.Hay, CropPhase.Bare) == FarPalette.MeadowLayer
            && FarPalette.Field(CropKind.Hay, CropPhase.Ripe) == FarPalette.RipeLayer
            && FarPalette.Field(CropKind.Hay, CropPhase.Sown) == FarPalette.RipeLayer,
            "hay from afar: green growing and bare (its grass), gold ripe and cut");
        Check.That(Enum.GetValues<CropPhase>().All(phase => FarPalette.Field(CropKind.Roots, phase) == FarPalette.EarthLayer
            && FarPalette.Field(CropKind.Fallow, phase) == FarPalette.EarthLayer), "root rows and fallow draw their earth from afar");
        foreach (FarmSeason season in (FarmSeason[])[FarmSeason.EarlySummer, FarmSeason.LateSummer])
        {
            HashSet<int> looks = [.. Enum.GetValues<CropKind>().SelectMany(crop => Enumerable.Range(0, FarmCalendar.Sowings)
                .Select(sowing => FarPalette.Field(crop, FarmCalendar.Phase(crop, season, sowing))))];
            Check.That(looks.SetEquals([FarPalette.EarthLayer, FarPalette.MeadowLayer, FarPalette.RipeLayer]),
                $"in {season} the fields show earth, green and gold from afar");
        }
    }
}
