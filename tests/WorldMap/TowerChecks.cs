using CraftSurvive.Game.Modules.Content;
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
        Check.That(TowerLayout.Cell == ModuleCanvas.CellSize && TowerInteriors.StoreyBaseMetres == TowerTiers.Walked(0),
            "the tower's layout is on the ruin kit's lattice, its storeys walked on the kit's floors");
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

    /// <summary>
    /// The tiers as the walking session builds them (#11254), for the golden continent's tower with the most kinds of tier: each
    /// tier's stair walked from its lowest storey to its highest and back; each stair between tiers walked up and down across
    /// the two tiers stacked; each shaft open, or plugged, across the seam as the plan links it; each drop open down; the
    /// mountain left wherever the tower is not; the ground floor's vault and sealed gate; the crown's breach to the summit.
    /// </summary>
    internal static void Tiers()
    {
        TerrainConfiguration configuration = new(Seed, MapScale.DefaultContinentalSize);
        WorldMap map = WorldMapGenerator.Generate(configuration);
        IReadOnlyList<TowerInterior> towers = TowerInteriors.Plan(map, null);
        TowerInterior tower = towers.OrderByDescending(t => t.Tiers.Select(x => x.State).Distinct().Count()).ThenByDescending(t => t.Links.Count(l => l.Kind == TowerLinkKind.Drop)).First();
        int size = CavePlacement.SizeY, middle = TowerLayout.Cell / 2;
        long began = System.Diagnostics.Stopwatch.GetTimestamp();
        TowerTiers.Built[] built = [.. tower.Tiers.Select(t => TowerTiers.Build(tower, t.Index))];
        Console.WriteLine($"{tower.Id}: {built.Length} tiers built in {System.Diagnostics.Stopwatch.GetElapsedTime(began).TotalMilliseconds:F0} ms; {string.Join("; ", built.Where((b, k) => k == 0 || k == built.Length - 1 || tower.Tiers[k].State is TowerTierState.Collapsed).Take(4).Select(b => b.Readout))}");
        Check.That(built.Length == tower.Tiers.Count, $"{tower.Id}'s {tower.Tiers.Count} tiers are built ({string.Join(", ", tower.Tiers.Select(t => t.State).Distinct())})");

        static bool Authored(TowerTiers.Built b, int x, int y, int z) => b.Authored[(((z * CavePlacement.SizeY) + y) * CavePlacement.SizeX) + x];
        static BlockId At(TowerTiers.Built b, int x, int y, int z) => b.Candidate.Walkable.At(x, y, z);
        static (int X, int Z) Mid((int X, int Z) cell) => ((cell.X * TowerLayout.Cell) + (TowerLayout.Cell / 2), (cell.Z * TowerLayout.Cell) + (TowerLayout.Cell / 2));

        Check.That(built.All(b => !Authored(b, 0, 10, 0) && !Authored(b, CavePlacement.SizeX - 1, 30, CavePlacement.SizeZ - 1) && Authored(b, Mid(TowerLayout.Ring[0]).X, TowerTiers.Walked(0), Mid(TowerLayout.Ring[0]).Z)),
            "each tier holds its own footprint and leaves the mountain everywhere else in its box");

        int walked = 0, failedWalks = 0;
        foreach (TowerTier tier in tower.Tiers.Where(t => t.StairStands && t.State != TowerTierState.Collapsed && t.State != TowerTierState.Choked))
        {
            int lo = tier.Role == TowerTierRole.Ground ? tower.GroundStorey : 0;
            int hi = tier.Role == TowerTierRole.Crown ? Math.Clamp(tier.FloorsStanding, 1, TowerInteriors.StoreysPerTier) - 1 : TowerInteriors.StoreysPerTier - 1;
            if (hi <= lo) continue;
            DungeonVolume volume = built[tier.Index].Candidate.Walkable;
            (int sx, int sz) = Mid(TowerLayout.Ring[1]);
            DungeonCell from = new(sx, TowerTiers.Walked(lo), sz), to = new(sx, TowerTiers.Walked(hi), sz);
            bool up = DungeonWalk.Reachable(volume, from).Contains(to), down = DungeonWalk.Reachable(volume, to).Contains(from);
            walked++;
            if (!up || !down)
            {
                failedWalks++;
                Check.That(false, $"{tower.Id} tier {tier.Index} ({tier.Role}, {tier.State}): its stair walks from storey {lo} to {hi} (up {up}, down {down})");
            }
        }

        Check.That(walked > 0 && failedWalks == 0, $"{tower.Id}: every tier's stair walks from its lowest storey to its highest and back ({walked} tiers)");

        int stairs = 0, failedStairs = 0;
        foreach (TowerLink link in tower.Links.Where(l => l.Kind == TowerLinkKind.Stair))
        {
            DungeonVolume stacked = new(CavePlacement.BoxChunksX, CavePlacement.BoxChunksY * 2, CavePlacement.BoxChunksZ, BlockId.Stone);
            foreach ((TowerTiers.Built b, int shift) in new[] { (built[link.Lower], 0), (built[link.Upper], size) })
            {
                for (int z = 0; z < CavePlacement.SizeZ; z++)
                for (int y = 0; y < size; y++)
                for (int x = 0; x < CavePlacement.SizeX; x++)
                {
                    if (Authored(b, x, y, z)) stacked.Set(x, y + shift, z, At(b, x, y, z));
                }
            }

            (int ax, int az) = Mid((5, 7));
            (int bx, int bz) = Mid((6, 5));
            DungeonCell top = new(ax, TowerTiers.Walked(TowerInteriors.StoreysPerTier - 1), az), next = new(bx, size + TowerTiers.Walked(0), bz);
            bool up = DungeonWalk.Reachable(stacked, top).Contains(next), down = DungeonWalk.Reachable(stacked, next).Contains(top);
            stairs++;
            if (!up || !down)
            {
                failedStairs++;
                Check.That(false, $"{tower.Id}: the stair from tier {link.Lower} up into tier {link.Upper} walks (up {up}, down {down})");
            }
        }

        Check.That(stairs > 0 && failedStairs == 0, $"{tower.Id}: every stair between tiers walks up and down across the seam ({stairs})");

        bool shafts = true;
        for (int k = 1; k < tower.Tiers.Count; k++)
        {
            for (int s = 0; s < TowerLayout.ShaftCells.Length; s++)
            {
                (int x, int z) = Mid(TowerLayout.ShaftCells[s]);
                bool linked = tower.Links.Any(l => l.Upper == k && l.Kind == TowerLinkKind.Shaft && l.Shaft == s);
                bool open = At(built[k], x, 0, z) == BlockId.Air && At(built[k - 1], x, size - 1, z) == BlockId.Air;
                shafts &= linked == open;
            }
        }

        Check.That(shafts, $"{tower.Id}: each lift shaft is open across a seam exactly where the plan links it, plugged where it is jammed");
        (int wx, int wz) = Mid(TowerLayout.StairOdd);
        Check.That(tower.Links.Where(l => l.Kind == TowerLinkKind.Drop).All(l => At(built[l.Upper], wx, 0, wz) == BlockId.Air && At(built[l.Lower], wx, size - 1, wz) == BlockId.Air),
            $"{tower.Id}: each drop's well is open down into the collapsed tier below ({tower.Links.Count(l => l.Kind == TowerLinkKind.Drop)})");

        TowerTiers.Built ground = built[0];
        (int gx, int gz) = TowerLayout.GateCell(tower.Gate.Face);
        (int ox, int oz) = PlannedCaves.Outward(tower.Gate.Face);
        int wallX = (gx * TowerLayout.Cell) + middle + (ox * middle) - (ox > 0 ? 1 : 0), wallZ = (gz * TowerLayout.Cell) + middle + (oz * middle) - (oz > 0 ? 1 : 0);
        int floor = TowerTiers.Walked(tower.GroundStorey);
        Check.That(ground.Candidate.Layout.RuinVault is not null && At(ground, wallX, floor, wallZ) == BlockId.Air && At(ground, wallX + ox, floor, wallZ + oz) == BlockId.Stone,
            $"{tower.Id}'s ground floor holds the cache's vault and the gate's doorway, sealed behind ({tower.Gate.Face})");
        (int cx, int cz) = Mid((4, 6));
        Check.That(At(built[^1], cx, size - 1, cz) == BlockId.Air && Authored(built[^1], cx, size - 1, cz), $"{tower.Id}'s crown is breached up through the summit");
        Check.That(built.All(b => b.Candidate.Layout.RuinSize is not null && b.Candidate.Layout.RuinMouth is not null && b.Candidate.Layout.Kit.Count > 0),
            $"each tier is a ruin to its life and dressed by the kit ({built.Sum(b => b.Candidate.Layout.Kit.Count)} kit pieces in {built.Length} tiers)");
    }
}
