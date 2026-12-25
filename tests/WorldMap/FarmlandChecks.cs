using CraftSurvive.Game.Modules.Content;
using CraftSurvive.Game.Modules.Terrain;
using CraftSurvive.Game.Modules.WorldGen;
using CraftSurvive.Game.Tests;
using RustyWorlds.Land;
using VegetationRecord = Rusty.Engine.VegetationRecord;
using VegetationTileRequest = Rusty.Engine.VegetationTileRequest;
using Lake = CraftSurvive.Game.Modules.WorldGen.Lake;

/// <summary>
/// The farmland (#11428) on a generated continent, read against the land rather than the farmland's own arrays: which settlements
/// farm comes from their kind (every river town, village, hamlet and farmstead; no trading post or hold); fields lie only on land
/// good enough to farm - above the water, off the rivers' channels, not too steep, cold or dry - the floodplain's often as water
/// meadow, mown for hay - and each within its band's
/// reach of its settlement's seat; the fields keep to gentler land than the country about them; nearly every farmed settlement
/// has some fields; a point's band reads the same as its node's; and the farmland is laid the same way every time.
/// </summary>
internal static class FarmlandChecks
{
    /// <summary>At least this share of the farmed settlements have some fields of their own.</summary>
    private const double LeastWithFields = 0.9;

    /// <summary>Every river town and village has at least this many lattice nodes farmed (each 250 m square).</summary>
    private const int LeastTownNodes = 8;

    /// <summary>The walked fields are read about one town on a lattice this many metres apart, this far each way from its seat.</summary>
    private const double WalkedStepMetres = 18, WalkedHalfMetres = 1800;

    /// <summary>How finely a hinterland's lanes are read when an earlier place is passed over (m).</summary>
    private const double PassedOverStepMetres = 6;

    /// <summary>Of the open columns of a ploughed field, at least this share are tilled earth (the rest are a trail's or a structure's).</summary>
    private const double LeastTilledShare = 0.98;

    /// <summary>At least this share of the floodplain's fields about the town are hay (the design asks half).</summary>
    private const double LeastMeadowHay = 0.35;

    /// <summary>At most this many of the crop field's tiles that a trail crosses a field in are sampled (each takes a few tens of ms).</summary>
    private const int TrailTiles = 8;

    internal static void Continent(WorldMap map)
    {
        ContinentDesign design = ContinentDesign.For(map.Configuration.Size)!;
        DesignFarmland? farmDesign = design.Settlements?.Farmland;
        Check.That(farmDesign is not null, "the continent's design asks for farmland");
        if (farmDesign is null || Farmland.For(map) is not Farmland farmland) return;
        MapDrainage drainage = MapRegions.For(map).Drainage;
        MapGrid grid = farmland.Grid;
        Settlement[] all = [.. SettledLand.Standing(map)];

        // Who farms: the settlements' own decision (#11482), so a change to where settlements stand flows through.
        HashSet<string> farmed = [.. farmland.Hinterlands.Select(h => h.Settlement.Key)];
        foreach (SettlementKind kind in new[] { SettlementKind.Town, SettlementKind.Village, SettlementKind.Hamlet, SettlementKind.Farmstead })
            Check.That(all.Where(s => s.Kind == kind).All(s => farmed.Contains(s.Key)), $"every {kind} farms the land about it");
        Check.That(all.Where(s => s.Kind is SettlementKind.TradingPost or SettlementKind.Hold).All(s => !farmed.Contains(s.Key)), "no trading post or hold farms");
        Check.That(all.All(s => farmed.Contains(s.Key) == (s.Farmed && farmDesign.Of(s.Kind) is not null)), "a settlement farms just where it was placed as farmed");

        // Fields only on suitable ground, within their bands; scrub within the scrub's reach.
        int[] offsets = grid.Offsets();
        int fields = 0, unsuitable = 0, outOfBand = 0;
        double fieldSlope = 0, reachSlope = 0;
        int reachNodes = 0;
        HashSet<int> channels = [.. drainage.Network.Reaches.Where(r => r.Class >= Navigability.Canoe).SelectMany(r => r.Nodes)];
        string? firstUnsuitable = null, firstOutOfBand = null;
        foreach ((int node, FarmCell cell) in farmland.Cells.OrderBy(pair => pair.Key))
        {
            FarmBand band = farmland.BandAt(node);
            double x = grid.X(node), z = grid.Z(node), elevation = drainage.ElevationAt(node), steepest = 0;
            int column = node % grid.Side, row = node / grid.Side;
            for (int k = 0; k < offsets.Length; k++)
            {
                int other = node + offsets[k];
                if (other < 0 || other >= grid.Count || Math.Abs((other % grid.Side) - column) > 1 || Math.Abs((other / grid.Side) - row) > 1) continue;
                steepest = Math.Max(steepest, Math.Abs(drainage.ElevationAt(other) - elevation) / (MapGrid.StepLengths[k] * grid.Spacing));
            }

            reachSlope += steepest;
            reachNodes++;
            if (band == FarmBand.None) continue;
            Hinterland owner = farmland.OwnerAt(node)!;
            double straight = Math.Sqrt(((x - owner.Settlement.X) * (x - owner.Settlement.X)) + ((z - owner.Settlement.Z) * (z - owner.Settlement.Z)));
            double reach = band switch { FarmBand.Close => owner.CloseMetres, FarmBand.Infield => owner.InfieldMetres, FarmBand.Outfield => owner.OutfieldMetres, _ => owner.ScrubMetres };
            if (straight > reach + 1)
            {
                outOfBand++;
                firstOutOfBand ??= $"{band} at ({x:F0}, {z:F0}) {straight:F0} m from {owner.Settlement.Name}, past its {reach:F0} m";
            }

            if (!Farmland.Farmed(band) || band == FarmBand.Close) continue;
            fields++;
            fieldSlope += steepest;
            MapSample climate = map.Sample(x, z);
            bool suitable = elevation >= GenerationConstants.WaterLevel + 0.5 && cell.Meadow == drainage.Network.OnFloodPlain(node) && !channels.Contains(node)
                && steepest < farmDesign.SteepGrade && climate.Moisture > farmDesign.DryMoisture && climate.Temperature > farmDesign.ColdTemperature
                && !(map.LakeAt(x, z) is Lake lake && elevation < lake.Level)
                && !design.BeyondFrontier(x / map.Radius, z / map.Radius) && !design.InNeck(x / map.Radius, z / map.Radius);
            if (!suitable)
            {
                unsuitable++;
                firstUnsuitable ??= $"{band} at ({x:F0}, {z:F0}): {elevation:F0} m, grade {steepest:F3}, moisture {climate.Moisture:F2}, temperature {climate.Temperature:F2}";
            }
        }

        Console.WriteLine($"farmland: {farmland.Hinterlands.Count} hinterlands, {fields} field nodes of {reachNodes} within reach; field grade {fieldSlope / Math.Max(1, fields):F4}, all within reach {reachSlope / Math.Max(1, reachNodes):F4}");
        Check.That(fields > 0, "the continent has fields");
        Check.That(unsuitable == 0, $"fields lie only on dry, gentle, mild enough land off the rivers' channels, the floodplain's often as meadow ({unsuitable} do not{(firstUnsuitable is null ? "" : $"; first {firstUnsuitable}")})");
        Check.That(outOfBand == 0, $"every field and scrub lies within its band's reach of its seat ({outOfBand} do not{(firstOutOfBand is null ? "" : $"; first {firstOutOfBand}")})");
        Check.That(fieldSlope / Math.Max(1, fields) < reachSlope / Math.Max(1, reachNodes), "the fields keep to gentler land than the country within reach: they follow the valleys and flats");

        // Nearly every farmed settlement has fields; every river town and village has a good few.
        int[,] tally = farmland.Tally();
        int Fields(Hinterland h) => tally[h.Index, (int)FarmBand.Infield] + tally[h.Index, (int)FarmBand.Outfield];
        int withFields = farmland.Hinterlands.Count(h => Fields(h) > 0);
        Check.That(withFields >= LeastWithFields * farmland.Hinterlands.Count, $"nearly every farmed settlement has fields ({withFields} of {farmland.Hinterlands.Count})");
        Hinterland[] bare = [.. farmland.Hinterlands.Where(h => h.Settlement.Kind is SettlementKind.Town or SettlementKind.Village && Fields(h) < LeastTownNodes)];
        Check.That(bare.Length == 0, $"every river town and village has at least {LeastTownNodes} field nodes ({string.Join(", ", bare.Select(h => $"{h.Settlement.Name} {Fields(h)}"))})");
        // The outfields reach further than the infields: the countryside-scale fields lie out beyond the smaller ones.
        Check.That(farmland.Hinterlands.Where(h => h.Settlement.Kind is SettlementKind.Town or SettlementKind.Village).All(h => tally[h.Index, (int)FarmBand.Outfield] >= tally[h.Index, (int)FarmBand.Infield]),
            "every river town's and village's outfield is at least as large as its infield");

        // A point's band reads the same as its node's.
        int[] nodes = [.. farmland.Cells.Keys.Order().Where((_, i) => i % 97 == 0)];
        Check.That(nodes.All(node => farmland.At(grid.X(node), grid.Z(node)).Band == farmland.BandAt(node)), "a point at a node reads that node's band");

        // Laid the same way every time.
        Farmland again = Farmland.Lay(map, design, drainage, all)!;
        Check.That(again.Cells.Count == farmland.Cells.Count && farmland.Cells.All(pair => again.Cells.TryGetValue(pair.Key, out FarmCell cell) && cell == pair.Value)
            && again.Hinterlands.Select(h => h.Settlement.Key).SequenceEqual(farmland.Hinterlands.Select(h => h.Settlement.Key)), "the farmland is laid the same way every time");

        PassedOver(map, design, drainage, all, farmland);
    }

    /// <summary>
    /// A walked place passed over as unfit leaves every other hinterland's lanes as they were (#11514 review, generator 107): a
    /// hinterland's index, which seeds its lanes' wander, is its place among the farmed places whether or not any of them stands, so
    /// it is known before they are seated. The first walked farmed place is passed over, and the last hinterland's lanes are read
    /// about its seat with and without it.
    /// </summary>
    private static void PassedOver(WorldMap map, ContinentDesign design, MapDrainage drainage, Settlement[] all, Farmland farmland)
    {
        Hinterland? first = farmland.Hinterlands.FirstOrDefault(h => h.Settlement.Walked);
        Hinterland last = farmland.Hinterlands[^1];
        Check.That(first is not null && first != last, "the continent has a walked farmed place before its last hinterland");
        if (first is null || first == last) return;
        Settlement[] passed = [.. all.Select(s => s.Key == first.Settlement.Key
            ? s with { Ground = s.Ground with { Grid = s.Ground.Grid with { Fit = TownFit.Steep } } } : s)];
        Farmland without = Farmland.Lay(map, design, drainage, passed)!;
        Check.That(without.Hinterlands.All(h => h.Settlement.Key != first.Settlement.Key), $"a place passed over ({first.Settlement.Name}) farms no hinterland");
        Hinterland? kept = without.Hinterlands.FirstOrDefault(h => h.Settlement.Key == last.Settlement.Key);
        Check.That(kept?.Index == last.Index, $"{last.Settlement.Name} keeps its index ({last.Index}) with {first.Settlement.Name} passed over ({kept?.Index})");
        if (kept is null) return;

        TerrainRecipe recipe = map.Configuration.CreateRecipe(EngineTerrainDraws.Shared, map);
        double Ground(double x, double z) => recipe.ContinuousHeightAt((long)Math.Floor(x), (long)Math.Floor(z));
        FarmFields alongside = new(farmland, recipe.Configuration.Seed, Ground, recipe.Geography, map.Sample);
        FarmFields passedFields = new(without, recipe.Configuration.Seed, Ground, recipe.Geography, map.Sample);
        int onLane = 0, differ = 0;
        double cx = last.Settlement.X, cz = last.Settlement.Z, reach = last.OutfieldMetres;
        for (double z = cz - reach; z <= cz + reach; z += PassedOverStepMetres)
        for (double x = cx - reach; x <= cx + reach; x += PassedOverStepMetres)
        {
            bool lane = alongside.OnLane(last, x, z);
            if (lane) onLane++;
            if (passedFields.OnLane(kept, x, z) != lane) differ++;
        }

        Console.WriteLine($"passed over: {first.Settlement.Name}; {last.Settlement.Name}'s lanes {onLane} points, {differ} differ");
        Check.That(onLane > 0 && differ == 0, $"{last.Settlement.Name}'s lanes lie the same with an earlier place passed over ({onLane} points on a lane, {differ} differ)");
    }

    /// <summary>
    /// The fields on foot (#11428), about the river town with the most fields: the land a point reads as a field, headland or lane
    /// lies in its hinterland's farmed bands (lanes also in its close band); ploughed fields (grain, root crops, fallow) and lanes
    /// are tilled to earth, and hay meadows and headlands stay grass; no tree stands on a field, headland or lane; the infield's
    /// fields are smaller than the outfield's; every crop grows somewhere; and the fields are cut the same way every time.
    /// </summary>
    internal static void Walked(WorldMap map)
    {
        if (Farmland.For(map) is not Farmland farmland) return;
        TerrainRecipe recipe = map.Configuration.CreateRecipe(EngineTerrainDraws.Shared, map);
        Check.That(recipe.Fields is not null, "the walked ground cuts the farmland into fields");
        if (recipe.Fields is not FarmFields fields) return;
        int[,] tally = farmland.Tally();
        Hinterland town = farmland.Hinterlands.Where(h => h.Settlement.Kind == SettlementKind.Town)
            .OrderByDescending(h => tally[h.Index, (int)FarmBand.Infield] + tally[h.Index, (int)FarmBand.Outfield]).First();
        double cx = town.Settlement.X, cz = town.Settlement.Z;

        BlockId? OpenTop(long x, long z)
        {
            TerrainColumn column = recipe.ColumnAt(x, z);
            MapSample here = column.Geography;
            if (column.Surface <= column.WaterTop || column.Slope > GenerationConstants.TopsoilSlopeMaximum || WorldMap.Frozen(here) || Soils.DeepDesert(here)
                || here.Rock >= TerrainRecipe.ExposedRockThreshold || here.CanyonWall > 0 || here.RuinLayer > 0 || recipe.TownTop(x, z, here) is not null) return null;
            return (BlockId)recipe.MaterialAt(new VoxelAddress(x, column.Surface, z), column);
        }

        int meadows = 0, ploughedMeadows = 0;
        int read = 0, outOfBand = 0, ploughed = 0, tilled = 0, grassy = 0, grassyTilled = 0, lanes = 0;
        int[] crops = new int[Enum.GetValues<CropKind>().Length];
        Dictionary<ulong, FieldParcel> parcels = [];
        FarmFields again = new(farmland, recipe.Configuration.Seed, (x, z) => recipe.ContinuousHeightAt((long)Math.Floor(x), (long)Math.Floor(z)), recipe.Geography, map.Sample);
        int differ = 0, kindInDiffers = 0;
        // The crop tiles in which a settlement trail crosses a field, the fields' own lanes aside.
        SortedSet<(long X, long Z)> trailTiles = [];
        // Each point is a column's middle, where the topsoil reads the fields.
        for (double rz = cz - WalkedHalfMetres; rz <= cz + WalkedHalfMetres; rz += WalkedStepMetres)
        for (double rx = cx - WalkedHalfMetres; rx <= cx + WalkedHalfMetres; rx += WalkedStepMetres)
        {
            double x = Math.Floor(rx) + 0.5, z = Math.Floor(rz) + 0.5;
            (FarmGroundKind kind, FieldParcel? parcel) = fields.At(x, z);
            if (again.At(x, z) != (kind, parcel)) differ++;
            if (parcel is FieldParcel known && fields.KindIn(known, x, z) != kind) kindInDiffers++;
            if (kind == FarmGroundKind.None) continue;
            read++;
            FarmBand band = farmland.At(x, z).Band;
            if (!(Farmland.Farmed(band) || (kind == FarmGroundKind.Lane && band != FarmBand.None))) outOfBand++;
            if (kind == FarmGroundKind.Lane) lanes++;
            if (parcel is FieldParcel field)
            {
                if (parcels.TryAdd(field.Id, field))
                {
                    (double mx, double mz) = fields.Unwarp(field.CentreX, field.CentreZ);
                    if (farmland.MeadowAt(mx, mz))
                    {
                        meadows++;
                        if (field.Crop != CropKind.Hay) ploughedMeadows++;
                    }
                }

                if (kind == FarmGroundKind.Field) crops[(int)field.Crop]++;
            }

            long column = (long)Math.Floor(x), row = (long)Math.Floor(z);
            if (kind == FarmGroundKind.Field && recipe.OnTrail(column, row))
                trailTiles.Add(((long)Math.Floor(x / CropPlanting.TileMetres), (long)Math.Floor(z / CropPlanting.TileMetres)));
            if (recipe.OnTrail(column, row) || OpenTop(column, row) is not BlockId top) continue;
            if (kind == FarmGroundKind.Lane || (kind == FarmGroundKind.Field && parcel!.Value.Crop != CropKind.Hay))
            {
                ploughed++;
                if (top == BlockId.TrodEarth) tilled++;
            }
            else
            {
                grassy++;
                if (top == BlockId.TrodEarth) grassyTilled++;
            }
        }

        List<TerrainTree> trees = [];
        recipe.TreesIn((long)(cx - (WalkedHalfMetres / 2)), (long)(cz - (WalkedHalfMetres / 2)), (long)(cx + (WalkedHalfMetres / 2)), (long)(cz + (WalkedHalfMetres / 2)), trees);
        // A trunk's column is read at its corner, as the trees are decided.
        int treesOnFields = trees.Count(tree => fields.At(tree.X, tree.Z).Kind != FarmGroundKind.None);
        double Mean(FarmBand band) => parcels.Values.Where(p => p.Band == band).Select(p => p.Width * p.Depth).DefaultIfEmpty(double.NaN).Average();
        double infield = Mean(FarmBand.Infield), outfield = Mean(FarmBand.Outfield);
        Console.WriteLine(FormattableString.Invariant(
            $"fields about {town.Settlement.Name}: {read} farmland points, {parcels.Count} fields (infield {infield:F0} m², outfield {outfield:F0} m²), crops {string.Join(", ", Enum.GetValues<CropKind>().Select(c => $"{c} {crops[(int)c]}"))}; {lanes} lane points, {meadows} water meadows; {tilled} of {ploughed} ploughed open columns tilled, {grassyTilled} of {grassy} meadow and headland; {treesOnFields} of {trees.Count} trees on farmland"));
        Check.That(read > 0 && outOfBand == 0, $"the walked fields and lanes lie in their hinterland's farmed bands ({outOfBand} of {read} do not)");
        Check.That(ploughed > 0 && tilled >= LeastTilledShare * ploughed, $"ploughed fields and lanes are tilled to earth ({tilled} of {ploughed})");
        Check.That(grassy > 0 && grassyTilled == 0, $"hay meadows and headlands stay grass ({grassyTilled} of {grassy} tilled)");
        Check.That(treesOnFields == 0, $"no tree stands on a field, headland or lane ({treesOnFields})");
        Check.That(infield < outfield, FormattableString.Invariant($"the infield's fields ({infield:F0} m²) are smaller than the outfield's ({outfield:F0} m²)"));
        Check.That(crops.All(count => count > 0), "every crop grows in some field");
        Check.That(lanes > 0, "field lanes lead out from the town");
        double hayShare = meadows == 0 ? 1 : 1 - (ploughedMeadows / (double)meadows);
        Check.That(meadows == 0 || hayShare >= LeastMeadowHay, FormattableString.Invariant($"a good share of the floodplain's fields are water meadow, mown for hay ({hayShare:P0} of {meadows})"));
        Check.That(differ == 0, $"the fields are cut the same way every time ({differ} points differ)");
        Check.That(kindInDiffers == 0, $"a point read in its known field reads as the country's cut reads it ({kindInDiffers} differ)");

        // Where a trail crosses a field, the crop field's records keep off the trodden way and still grow beside it.
        int trailTilesRead = 0, onTrail = 0, beside = 0;
        double cellSize = CropPlanting.TileMetres / CropPlanting.TileCells;
        foreach ((long tx, long tz) in trailTiles.Take(TrailTiles))
        {
            VegetationTileRequest tile = new(CropPlanting.TileCells, tx, tz, 0, tx * CropPlanting.TileMetres, tz * CropPlanting.TileMetres, cellSize);
            trailTilesRead++;
            foreach (VegetationRecord record in CropPlanting.On(recipe, fields, tile))
            {
                long column = (long)Math.Floor(tile.OriginX + record.Position.X), row = (long)Math.Floor(tile.OriginZ + record.Position.Z);
                if (recipe.OnTrail(column, row)) onTrail++;
                else beside++;
            }
        }

        Console.WriteLine($"trails across fields about {town.Settlement.Name}: {trailTiles.Count} crop tiles, {trailTilesRead} sampled: {beside} crops beside the trails, {onTrail} on them");
        Check.That(trailTilesRead > 0, "a settlement trail crosses a field about the town");
        Check.That(onTrail == 0, $"no crop grows on a settlement trail that crosses a field ({onTrail})");
        Check.That(beside > 0, $"crops still grow beside a trail that crosses a field ({beside})");
    }

    /// <summary>Boundary tiles read about the town, each side (#11483).</summary>
    private const int PieceTilesHalf = 12;

    /// <summary>A gate's hanging post stands within this of a lane (m); a field piece on its field.</summary>
    private const double GateNearLaneMetres = 2.5;

    /// <summary>
    /// The fields' kit pieces on foot (#11483), about the river town with the most fields: a gate hangs beside a lane where it breaks
    /// a boundary, on no lane itself; hayricks stand only on hay meadows and scarecrows only on grain fields, each on its own field's
    /// ground; the town's fields are bounded only as its rule says; a walled place, where the continent has one, lays wall runs; and
    /// the tiles read the same every time.
    /// </summary>
    internal static void Pieces(WorldMap map)
    {
        if (Farmland.For(map) is not Farmland farmland) return;
        TerrainRecipe recipe = map.Configuration.CreateRecipe(EngineTerrainDraws.Shared, map);
        if (recipe.Fields is not FarmFields fields) return;
        int[,] tally = farmland.Tally();
        Hinterland town = farmland.Hinterlands.Where(h => h.Settlement.Kind == SettlementKind.Town)
            .OrderByDescending(h => tally[h.Index, (int)FarmBand.Infield] + tally[h.Index, (int)FarmBand.Outfield]).First();
        FieldPieceKeys keys = new(100, 101, 102);
        long cx = (long)Math.Floor(town.Settlement.X / CropBounds.TileMetres), cz = (long)Math.Floor(town.Settlement.Z / CropBounds.TileMetres);
        double cell = CropBounds.TileMetres / CropBounds.TileCells;
        FieldBoundary rule = fields.BoundaryOf(town);
        int walls = 0, otherBounds = 0, gates = 0, gatesOnLane = 0, gatesAway = 0, ricks = 0, scarecrows = 0, misplaced = 0, differ = 0;
        for (long tz = cz - PieceTilesHalf; tz <= cz + PieceTilesHalf; tz++)
        for (long tx = cx - PieceTilesHalf; tx <= cx + PieceTilesHalf; tx++)
        {
            VegetationTileRequest tile = new(CropBounds.TileCells, tx, tz, 0, tx * CropBounds.TileMetres, tz * CropBounds.TileMetres, cell);
            List<VegetationRecord> records = CropBounds.On(recipe, fields, tile, keys);
            if (tx == cx && tz == cz && !CropBounds.On(recipe, fields, tile, keys).SequenceEqual(records)) differ++;
            foreach (VegetationRecord record in records)
            {
                double x = tile.OriginX + record.Position.X, z = tile.OriginZ + record.Position.Z;
                (FarmGroundKind kind, FieldParcel? parcel) = fields.At(x, z);
                if (record.Layer is (uint)FieldBoundary.Hedge or (uint)FieldBoundary.Wall or (uint)FieldBoundary.Wattle)
                {
                    if (record.Layer != (uint)rule) otherBounds++;
                }
                else if (record.Layer == keys.Gate)
                {
                    gates++;
                    if (kind == FarmGroundKind.Lane) gatesOnLane++;
                    bool near = false;
                    for (double a = 0; a < Math.Tau && !near; a += Math.PI / 8)
                        near = fields.At(x + (GateNearLaneMetres * Math.Cos(a)), z + (GateNearLaneMetres * Math.Sin(a))).Kind == FarmGroundKind.Lane;
                    if (!near) gatesAway++;
                }
                else if (record.Layer == keys.Rick)
                {
                    ricks++;
                    if (kind != FarmGroundKind.Field || parcel?.Crop != CropKind.Hay) misplaced++;
                }
                else if (record.Layer == keys.Scarecrow)
                {
                    scarecrows++;
                    if (kind != FarmGroundKind.Field || parcel?.Crop != CropKind.Grain) misplaced++;
                }
            }
        }

        // A walled place's fields, where the continent has one: its tiles about its seat lay wall runs.
        if (farmland.Hinterlands.FirstOrDefault(h => fields.BoundaryOf(h) == FieldBoundary.Wall && tally[h.Index, (int)FarmBand.Infield] + tally[h.Index, (int)FarmBand.Outfield] > 0) is Hinterland walled)
        {
            long wx = (long)Math.Floor(walled.Settlement.X / CropBounds.TileMetres), wz = (long)Math.Floor(walled.Settlement.Z / CropBounds.TileMetres);
            for (long tz = wz - PieceTilesHalf; tz <= wz + PieceTilesHalf; tz++)
            for (long tx = wx - PieceTilesHalf; tx <= wx + PieceTilesHalf; tx++)
            {
                VegetationTileRequest tile = new(CropBounds.TileCells, tx, tz, 0, tx * CropBounds.TileMetres, tz * CropBounds.TileMetres, cell);
                walls += CropBounds.On(recipe, fields, tile, keys).Count(record => record.Layer == (uint)FieldBoundary.Wall);
            }

            Console.WriteLine($"walled fields about {walled.Settlement.Name}: {walls} wall runs");
            Check.That(walls > 0, $"{walled.Settlement.Name}'s fields are walled in dry stone ({walls} runs)");
        }
        else
        {
            Console.WriteLine("no walled place on this continent");
        }

        Console.WriteLine($"field pieces about {town.Settlement.Name} ({rule}): {otherBounds} pieces of another boundary, {gates} gates ({gatesOnLane} on a lane, {gatesAway} away from one), {ricks} hayricks, {scarecrows} scarecrows ({misplaced} off their fields)");
        Check.That(otherBounds == 0, $"{town.Settlement.Name}'s fields are bounded only by its {rule} ({otherBounds} other pieces)");
        Check.That(gates > 0 && gatesOnLane == 0 && gatesAway == 0, $"a gate hangs beside a lane where it breaks a boundary, never on the lane ({gates} gates, {gatesOnLane} on, {gatesAway} away)");
        Check.That(ricks > 0 && scarecrows > 0 && misplaced == 0, $"hayricks stand on hay meadows and scarecrows on grain fields ({ricks}, {scarecrows}, {misplaced} misplaced)");
        Check.That(differ == 0, "the field pieces are laid the same every time");
        Check.That(FarmCalendar.Ricks(FarmSeason.LateSummer) && FarmCalendar.Ricks(FarmSeason.Autumn) && !FarmCalendar.Ricks(FarmSeason.Spring) && !FarmCalendar.Ricks(FarmSeason.EarlySummer),
            "the hay stands in ricks from the late-summer mowing through the autumn");
    }
}
