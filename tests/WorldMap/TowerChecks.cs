using CraftSurvive.Game.Modules.Dungeons;
using CraftSurvive.Game.Modules.Terrain;
using CraftSurvive.Game.Modules.WorldGen;
using CraftSurvive.Game.Tests;

/// <summary>
/// The buried ancient towers' interiors (#11254; wiki Combat and delving, "Buried ancient towers are a vertical underground"):
/// a column of cave boxes on each crown from the summit to a ground floor 15-30 m below the land about the mountain, walkable
/// down by stairs, shafts and drops, with a drop only where the gate leads back, a cache and a gate on the ground floor.
/// </summary>
internal static class TowerChecks
{
    private const ulong Seed = 19;

    /// <summary>The tower's tiers are the walking session's cave boxes and the ruin kit's storeys, so a tier can be built as a box from the kit.</summary>
    internal static void Rules()
    {
        Check.That(TowerInteriors.TierMetres == CavePlacement.SizeY && TowerInteriors.ColumnMetres == CavePlacement.SizeX && CavePlacement.SizeX == CavePlacement.SizeZ,
            "a tier is one cave box: the column is a box across and a tier a box tall");
        Check.That(TowerInteriors.StoreyMetres == ModuleCanvas.StoreyHeight, "a tier's floors stand at the ruin kit's storeys");
        Check.That(TowerInteriors.StoreyBaseMetres + ((TowerInteriors.StoreysPerTier - 1) * TowerInteriors.StoreyMetres) + TowerInteriors.StoreyMetres <= TowerInteriors.TierMetres,
            "a tier's storeys fit in its box");
        Check.That(Enum.GetNames<TowerLife>().SequenceEqual(Enum.GetNames<RuinSize>()), "a tier's ruin life uses the ruin life roster's sizes");
    }

    internal static void Continent()
    {
        TerrainConfiguration configuration = new(Seed, MapScale.DefaultContinentalSize);
        WorldMap map = WorldMapGenerator.Generate(configuration);
        UndergroundPlanner underground = new(map, UndergroundPlan.Preset(PlannedUnderground.Level));
        IReadOnlyList<TowerInterior> towers = TowerInteriors.Plan(map, null);
        Check.That(towers.Count == AncientTowers.Crowns(map).Count && towers.Count > 0, $"every crown has its interior ({towers.Count})");
        Check.That(ReferenceEquals(TowerInteriors.For(map), TowerInteriors.For(map)), "a map's towers are planned once");
        IReadOnlyList<TowerInterior> again = TowerInteriors.Plan(map, null);
        foreach (TowerInterior tower in towers)
        {
            TowerInterior twin = again[tower.Crown.Index];
            Check.That(twin.Tiers.SequenceEqual(tower.Tiers) && twin.Links.SequenceEqual(tower.Links) && twin.Gate == tower.Gate && twin.Cache == tower.Cache,
                $"{tower.Id} is planned the same every time");
            double dx = tower.CentreX - tower.Crown.X, dz = tower.CentreZ - tower.Crown.Z;
            Check.That(Math.Abs(dx) <= TowerInteriors.ColumnMetres * 0.5 && Math.Abs(dz) <= TowerInteriors.ColumnMetres * 0.5, $"{tower.Id}'s column stands on its crown");
            Check.That(tower.BuriedMetres >= TowerInteriors.BuriedLeastMetres && tower.BuriedMetres <= TowerInteriors.BuriedMostMetres,
                $"{tower.Id}'s ground floor lies 15-30 m below the land about it ({tower.BuriedMetres:F1} m)");
            Check.That(tower.Tiers[0].Role == TowerTierRole.Ground && tower.Tiers[^1].Role == TowerTierRole.Crown
                && tower.GroundFloorY >= tower.Tiers[0].OriginY && tower.GroundFloorY < tower.Tiers[0].TopY && tower.Tiers[^1].TopY >= tower.SummitY,
                $"{tower.Id} runs from its ground floor's tier up through the summit");
            bool stacked = true;
            for (int k = 0; k < tower.Tiers.Count; k++)
            {
                stacked &= tower.Tiers[k].Index == k && tower.Tiers[k].OriginY == tower.Tiers[0].OriginY + (k * TowerInteriors.TierMetres)
                    && tower.Tiers[k].OriginY % TerrainConstants.ChunkEdgeLength == 0;
            }

            Check.That(stacked && tower.OriginX % TerrainConstants.ChunkEdgeLength == 0 && tower.OriginZ % TerrainConstants.ChunkEdgeLength == 0,
                $"{tower.Id}'s tiers stack box on box, chunk-aligned");
            TowerWalk walk = TowerInteriors.Walk(tower);
            Check.That(walk.Passes(tower), $"{tower.Id} is walked down from the crown to the ground floor ({walk})");
            Check.That(walk.ClimbsBack && Enumerable.Range(1, tower.Tiers.Count - 1).All(k => tower.Links.Any(l => l.Upper == k && l.TwoWay)),
                $"{tower.Id} climbs back from the ground floor to the crown: every tier has a way that climbs beside any drop");
            Check.That(tower.Gate.Sealed && tower.Gate.Y == tower.GroundFloorY && tower.Cache.Y == tower.GroundFloorY && tower.Cache.Rarity == CacheRarity.Highest,
                $"{tower.Id}'s ground floor holds its cache and its sealed gate on {tower.Gate.Face}");
            Check.That(TowerInteriors.NaturalBoxesInColumn(tower, underground) == 0, $"{tower.Id}'s column holds no natural cave box");
        }

        // The walk check refuses a stack whose only way down a tier is a drop: the gate is sealed, so nothing leads back.
        TowerInterior first = towers[0];
        TowerInterior stranded = first with
        {
            Links = [.. first.Links.Where(l => l.Upper != 1), new TowerLink(1, TowerLinkKind.Drop, -1, TowerInteriors.StairU, TowerInteriors.StairV)],
        };
        Check.That(!TowerInteriors.Walk(stranded).Passes(stranded), "a one-way drop with no way that climbs beside it fails the walk");
        TowerInterior cut = first with { Links = [.. first.Links.Where(l => l.Upper != 2)] };
        Check.That(!TowerInteriors.Walk(cut).Passes(cut), "a tier with no way down fails the walk");
    }
}
