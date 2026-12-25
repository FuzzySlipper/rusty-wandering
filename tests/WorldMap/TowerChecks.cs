using CraftSurvive.Game.Modules.Content;
using System.Numerics;
using CraftSurvive.Game.Modules.Dungeons;
using CraftSurvive.Game.Modules.Player;
using CraftSurvive.Game.Modules.Rpg;
using CraftSurvive.Game.Modules.Terrain;
using CraftSurvive.Game.Modules.WorldGen;
using CraftSurvive.Game.Tests;

/// <summary>
/// The buried ancient towers' interiors (#11254; wiki Combat and delving, "Buried ancient towers are a vertical underground"):
/// a column of cave boxes on each crown from the summit to a ground floor 15-30 m below the land about the mountain, walkable
/// down by stairs, shafts and drops and back up by stairs and shafts (the gate is sealed), a cache and a gate on the ground floor.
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

    internal static void Continent(WorldMap map)
    {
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
            Check.That(tower.Gate.Y == tower.GroundFloorY && tower.Cache.Y == tower.GroundFloorY && tower.Cache.Rarity == CacheRarity.Highest,
                $"{tower.Id}'s ground floor holds its cache and its gate on {tower.Gate.Face}");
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
    internal static void Tiers(WorldMap map)
    {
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
                (int x, int z) = ((TowerLayout.ShaftCells[s].X * TowerLayout.Cell) + 2, (TowerLayout.ShaftCells[s].Z * TowerLayout.Cell) + 2);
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
        // The gate's shell (#11260): masonry in both builds; behind it rock where the tower has no underway, and the way out to
        // the column's face where it has one; inside lies on the doorway's side of the shell, the way out outside it.
        (IReadOnlyList<(int X, int Y, int Z)> shell, (int X, int Z) outward, _) = TowerTiers.GateShell(tower);
        TowerTiers.Built leadsOut = TowerTiers.Build(tower, 0, gateLeadsOut: true);
        Check.That(shell.Count > 0 && shell.All(c => At(ground, c.X, c.Y, c.Z) == BlockId.Stone && At(leadsOut, c.X, c.Y, c.Z) == BlockId.Stone),
            $"{tower.Id}'s gate shell is masonry whether or not the tower has an underway ({shell.Count} cells)");
        static bool InBox(int x, int z) => x >= 0 && z >= 0 && x < CavePlacement.SizeX && z < CavePlacement.SizeZ;
        IEnumerable<(int X, int Y, int Z)> Behind((int X, int Y, int Z) c)
        {
            for (int x = c.X + outward.X, z = c.Z + outward.Z; InBox(x, z); x += outward.X, z += outward.Z) yield return (x, c.Y, z);
        }

        (int X, int Y, int Z)[] behind = [.. shell.SelectMany(Behind)];
        Check.That(behind.Length > 0 && behind.All(c => At(leadsOut, c.X, c.Y, c.Z) == BlockId.Air && Authored(leadsOut, c.X, c.Y, c.Z)) && shell.All(c => At(ground, c.X + outward.X, c.Y, c.Z + outward.Z) == BlockId.Stone),
            $"{tower.Id}'s gate has the way out behind its shell to the column's face only where it leads out ({behind.Length} cells)");
        Vector3 World((int X, int Y, int Z) c) => new((float)(Math.Floor(tower.OriginX) + c.X + 0.5), (float)(Math.Floor(tower.Tiers[0].OriginY) + c.Y + 0.5),
            (float)(Math.Floor(tower.OriginZ) + c.Z + 0.5));
        (int X, int Y, int Z) doorway = (shell[0].X - outward.X, shell[0].Y, shell[0].Z - outward.Z);
        Check.That(TowerGates.Inside(tower, World(doorway)) && !TowerGates.Inside(tower, World(shell[0])) && !TowerGates.Inside(tower, World(behind[0]))
            && !TowerGates.Inside(tower, World(doorway) + new Vector3(0, CavePlacement.SizeY, 0)),
            $"{tower.Id}: the doorway is inside the tower, the shell and the way out behind it outside, and the tier above not the ground floor");

        // Material hardness (#11289): sealed gate shell and Ancient tower masonry resist all tools from outside,
        // while ordinary breach earth/gravel remains diggable.
        PlannedUnderground planned = new(map, (x, z) => map.Sample(x, z).Elevation);
        CaveUnderground caves = new(() => planned);
        PlannedUnderground.PlacedTower placedTower = planned.Towers.First(t => t.Tower.Crown.Index == tower.Crown.Index);
        UndergroundCave groundPrepared = TowerTiers.Prepare(tower, 0, placedTower.Tiers[0], gateLeadsOut: false);
        caves.Admit(placedTower.Tiers[0], groundPrepared.Interior);
        Vector3 actorFeet = World(behind[0]);
        TowerGates gates = new(() => planned, () => actorFeet);
        VoxelAddress gateCell = new((long)Math.Floor(tower.OriginX) + shell[0].X, (long)Math.Floor(tower.Tiers[0].OriginY) + shell[0].Y,
            (long)Math.Floor(tower.OriginZ) + shell[0].Z);
        ushort preparedGateMat = groundPrepared.Interior.Materials[groundPrepared.Interior.Index(shell[0].X, shell[0].Y, shell[0].Z)];
        CellHardness? outsideGate = gates.HardnessOverride(gateCell, preparedGateMat, caves);
        Check.That(outsideGate is { Hardness: var gh, IsAncientMasonry: true, Label: "Ancient tower gate" } && double.IsPositiveInfinity(gh),
            $"{tower.Id}: sealed gate shell ({(BlockId)preparedGateMat}) reads Unbreakable Ancient tower gate from outside ({outsideGate})");
        HashSet<(int X, int Y, int Z)> shellSet = [.. shell];
        (int X, int Y, int Z)? nonGateWall = null;
        for (int z = 0; z < CavePlacement.SizeZ && nonGateWall is null; z++)
        for (int x = 0; x < CavePlacement.SizeX && nonGateWall is null; x++)
        {
            if (!shellSet.Contains((x, floor, z)) && Authored(ground, x, floor, z) && At(ground, x, floor, z) == BlockId.Stone)
                nonGateWall = (x, floor, z);
        }

        Check.That(nonGateWall is not null, $"{tower.Id}: ground tier has non-gate structural stone masonry");
        if (nonGateWall is (int twx, int twy, int twz))
        {
            VoxelAddress towerWallCell = new((long)Math.Floor(tower.OriginX) + twx, (long)Math.Floor(tower.Tiers[0].OriginY) + twy,
                (long)Math.Floor(tower.OriginZ) + twz);
            ushort preparedWallMat = groundPrepared.Interior.Materials[groundPrepared.Interior.Index(twx, twy, twz)];
            CellHardness? towerWall = gates.HardnessOverride(towerWallCell, preparedWallMat, caves);
            Check.That(towerWall is { Hardness: var wh, IsAncientMasonry: true, Label: "Ancient tower masonry" } && double.IsPositiveInfinity(wh),
                $"{tower.Id}: structural tower masonry ({(BlockId)preparedWallMat}) reads Unbreakable Ancient tower masonry ({towerWall})");
            Check.That(gates.HardnessOverride(towerWallCell, (ushort)BlockId.Dirt, caves) is null
                && gates.HardnessOverride(towerWallCell, (ushort)BlockId.CaveMud, caves) is null
                && gates.HardnessOverride(towerWallCell, (ushort)BlockId.Gravel, caves) is null,
                $"{tower.Id}: soft breach earth, cave mud, and gravel are never overridden to Ancient masonry");
        }
        // Tower gate shell is ALWAYS unbreakable to dig (even from inside); it opens ONLY via Use (KeyE / controller X) from inside an underway tower (#11308, #12727).
        bool outsideMatched = gates.TryUseGate(gateCell, out IReadOnlyList<TerrainVoxelEdit> outsideEdits, out string outsideMsg);
        Check.That(outsideMatched && outsideEdits.Count == 0 && outsideMsg == TowerGates.OutsideGateRefusal,
            $"{tower.Id}: Use on tower gate from outside refuses cleanly (matched={outsideMatched}, edits={outsideEdits.Count}, msg={outsideMsg})");
        actorFeet = World(doorway);
        bool hasUnderway = planned.Underway(placedTower).Way is not null;
        CellHardness? insideGate = gates.HardnessOverride(gateCell, preparedGateMat, caves);
        Check.That(insideGate is { IsAncientMasonry: true } && double.IsPositiveInfinity(insideGate.Value.Hardness),
            $"{tower.Id}: gate shell stays unbreakable to dig even from inside ({insideGate})");
        Check.That(gates.Unyielding([new TerrainVoxelEdit(gateCell, TerrainConstants.EmptyMaterial)]) == gateCell,
            $"{tower.Id}: digging at gate shell from inside is refused by Unyielding (#11308, #12727)");
        bool insideMatched = gates.TryUseGate(gateCell, out IReadOnlyList<TerrainVoxelEdit> insideEdits, out string insideMsg);
        Check.That(insideMatched && (hasUnderway ? insideEdits.Count > 0 && insideMsg == TowerGates.GateOpenedMessage : insideEdits.Count == 0 && insideMsg == TowerGates.OutsideGateRefusal),
            $"{tower.Id}: Use from inside opens the whole gate shell only when the tower has an underway (underway={hasUnderway}, edits={insideEdits.Count}, msg={insideMsg})");
        (int cx, int cz) = Mid((4, 6));
        Check.That(At(built[^1], cx, size - 1, cz) == BlockId.Air && Authored(built[^1], cx, size - 1, cz), $"{tower.Id}'s crown is breached up through the summit");
        // The cache (#11254): one sealed Ancient container in the ground floor's vault, where the plan puts it, its seal with it.
        IReadOnlyList<KitPlacement> groundKit = ground.Candidate.Layout.Kit;
        KitPlacement[] caches = [.. groundKit.Where(k => k.Piece == KitPiece.TowerCache)], seals = [.. groundKit.Where(k => k.Piece == KitPiece.TowerCacheSeal)];
        Vector3 cacheAt = caches.Length == 1 ? caches[0].Origin : new Vector3(float.NaN);
        PlacedModule? vaultModule = ground.Candidate.Layout.RuinVault;
        Check.That(caches.Length == 1 && seals.Length == 1 && seals[0].Origin == cacheAt
            && Math.Abs(tower.OriginX + cacheAt.X - tower.Cache.X) < 1e-3 && Math.Abs(tower.OriginZ + cacheAt.Z - tower.Cache.Z) < 1e-3
            && Math.Abs(tower.Tiers[0].OriginY + cacheAt.Y + 1 - tower.Cache.Y) < 1e-3 && tower.Cache.Rarity == CacheRarity.Highest
            && vaultModule is not null && (int)(cacheAt.X / TowerLayout.Cell) == vaultModule.X && (int)(cacheAt.Z / TowerLayout.Cell) == vaultModule.Z,
            $"{tower.Id}'s ground floor holds its cache, a sealed Ancient container of the highest rarity, in the vault where the plan puts it ({tower.Cache.X:F1}, {tower.Cache.Y:F1}, {tower.Cache.Z:F1})");
        Check.That(built.Skip(1).All(b => b.Candidate.Layout.Kit.All(k => k.Piece is not (KitPiece.TowerCache or KitPiece.TowerCacheSeal))),
            $"{tower.Id} has its cache on the ground floor only");
        string kitManifest = File.ReadAllText(Path.Combine(Repository(), "content/game/models/dungeon-kit/kit.json"));
        Check.That(new[] { KitPiece.TowerCache, KitPiece.TowerCacheSeal }.All(piece => kitManifest.Contains($"\"name\": \"{DungeonKit.Name(piece)}\"", StringComparison.Ordinal)
            && File.Exists(Path.Combine(Repository(), $"content/game/models/dungeon-kit/{DungeonKit.Name(piece)}.prop-mesh.json"))),
            "the kit draws the cache and its seal from its manifest");

        ShaftsClimb(tower, built);

        Check.That(built.All(b => b.Candidate.Layout.RuinSize is not null && b.Candidate.Layout.RuinMouth is not null && b.Candidate.Layout.Kit.Count > 0),
            $"each tier is a ruin to its life and dressed by the kit ({built.Sum(b => b.Candidate.Layout.Kit.Count)} kit pieces in {built.Length} tiers)");
    }

    /// <summary>
    /// The way back up through the tiers whose stairs are gone (#11254 R11254-2): every run of collapsed and choked tiers,
    /// stacked with the tier below and the tier above it, is climbed from the lower tier's top storey to the upper tier's
    /// lowest, and back down, by a body that walks, falls (no fall hurts) and climbs any face at most a full stamina bar
    /// between rests (<see cref="PlayerStamina.ClimbReachMetres"/>, a starting character's), stepping off onto any floor it
    /// reaches. A shaft blocked partway, or a stretch of it with no rest within a bar's reach, must fail the climb.
    /// </summary>
    private static void ShaftsClimb(TowerInterior tower, TowerTiers.Built[] built)
    {
        int reach = (int)Math.Floor(PlayerStamina.ClimbReachMetres(CharacterRules.Derive(CharacterAttributes.Starting, CharacterRules.MinimumLevel).MaximumStamina));
        int size = CavePlacement.SizeY;
        bool Failed(TowerTier t) => t.State is TowerTierState.Collapsed or TowerTierState.Choked;
        List<(int From, int To)> runs = [];
        for (int k = 0; k < tower.Tiers.Count; k++)
        {
            if (!Failed(tower.Tiers[k])) continue;
            int end = k;
            while (end + 1 < tower.Tiers.Count && Failed(tower.Tiers[end + 1])) end++;
            runs.Add((Math.Max(0, k - 1), Math.Min(tower.Tiers.Count - 1, end + 1)));
            k = end;
        }

        int climbed = 0;
        (DungeonVolume Volume, DungeonCell Low, DungeonCell High, int From)? sample = null;
        foreach ((int from, int to) in runs)
        {
            (DungeonVolume stacked, DungeonCell low, DungeonCell high) = Stack(built, from, to);
            bool up = Climb(stacked, low, reach).Contains(high), down = Climb(stacked, high, reach).Contains(low);
            climbed++;
            Check.That(up && down, $"{tower.Id}: tiers {from + 1}-{to - 1} ({string.Join(", ", tower.Tiers.Skip(from + 1).Take(to - from - 1).Select(t => t.State))}) are climbed through, from tier {from} up to tier {to} (up {up}) and back down (down {down})");
            if (sample is null && tower.Tiers[from + 1].State == TowerTierState.Choked) sample = (stacked, low, high, from);
        }

        Check.That(climbed > 0, $"{tower.Id}: every run of collapsed and choked tiers is climbed through ({climbed} runs, a rest every {reach} m at most)");

        // The negative cases, on the first run through a choked tier: both shafts blocked partway up it, or their rests and
        // doorways gone over a stretch longer than a bar's reach, and the way up fails.
        if (sample is (DungeonVolume volume, DungeonCell low2, DungeonCell high2, int first))
        {
            int middle = size + (size / 2);
            DungeonVolume blocked = Copy(volume), unrested = Copy(volume);
            for (int shaft = 0; shaft < TowerLayout.ShaftCells.Length; shaft++)
            {
                (int sx, int sz) = TowerLayout.ShaftCells[shaft];
                int x0 = sx * TowerLayout.Cell, z0 = sz * TowerLayout.Cell;
                blocked.Fill(new DungeonCell(x0, middle, z0), new DungeonCell(x0 + TowerLayout.Cell - 1, middle + 1, z0 + TowerLayout.Cell - 1), BlockId.Stone);
                // The rung stack's notches filled over two and a half storeys: its faces stand on, with no rest on them.
                foreach ((int x, int z) in TowerTiers.Chimney(shaft))
                {
                    unrested.Fill(new DungeonCell(x, middle - 7, z), new DungeonCell(x, middle + 8, z), BlockId.Stone);
                }

                // And the landings by its doorways over that stretch, which are rests too: the ledges gone, the passages filled.
                ((int X, int Z)[] ledge, (int X, int Z)[] passage) = TowerTiers.Landing(shaft);
                foreach ((int x, int z) in ledge) unrested.Fill(new DungeonCell(x, middle - 7, z), new DungeonCell(x, middle + 8, z), BlockId.Air);
                foreach ((int x, int z) in passage) unrested.Fill(new DungeonCell(x, middle - 7, z), new DungeonCell(x, middle + 8, z), BlockId.Stone);
            }

            Check.That(!Climb(blocked, low2, reach).Contains(high2), $"{tower.Id}: shafts blocked partway up choked tier {first + 1} cut the way up");
            Check.That(!Climb(unrested, low2, reach).Contains(high2), $"{tower.Id}: shafts with no rest over a stretch longer than a bar's reach ({reach} m) cut the way up");
        }

        ShaftChange(tower, reach);
    }

    /// <summary>
    /// A change of shaft inside a collapsed tier (#11254; generator 60's tower:1, tiers 65-66): the way up comes in by one shaft
    /// and leaves by the other, so the climber steps out of the first onto the tier's heap through its doorway there and walks
    /// to the second. A collapse keeps doorways only on its heap and its last standing floors, and the rung stack's notches go
    /// round its four columns a storey each, so every column must reach the doorway: the pattern is laid on four tiers at four
    /// heights in the column (the heap storey's notch in each column once), each way round the two shafts.
    /// </summary>
    private static void ShaftChange(TowerInterior tower, int reach)
    {
        const int Run = 4;
        int first = Enumerable.Range(1, tower.Tiers.Count - Run - 4).FirstOrDefault(k => tower.Tiers.Skip(k).Take(Run + 3).All(t => t.Role == TowerTierRole.Storeys));
        if (first == 0)
        {
            Check.That(false, $"{tower.Id} has seven storey tiers in a row to lay a shaft change on");
            return;
        }

        static TowerTier As(TowerTier t, TowerTierState state, int standing, double fill) =>
            t with { State = state, FloorsStanding = standing, FillShare = fill, BreachFace = null };
        static TowerLink Shaft(int upper, int shaft) => new(upper, TowerLinkKind.Shaft, shaft, TowerInteriors.Shafts[shaft].U, TowerInteriors.Shafts[shaft].V);
        int passed = 0, runs = 0;
        List<string> failed = [];
        for (int phase = 0; phase < Run; phase++)
        for (int other = 0; other < 2; other++)
        {
            int k = first + phase, entry = other, exit = 1 - other;
            TowerTier[] tiers = [.. tower.Tiers];
            tiers[k] = As(tiers[k], TowerTierState.Intact, TowerInteriors.StoreysPerTier, 0);
            tiers[k + 1] = As(tiers[k + 1], TowerTierState.Choked, TowerInteriors.StoreysPerTier, 0.26);
            tiers[k + 2] = As(tiers[k + 2], TowerTierState.Collapsed, 1, 0.22);
            tiers[k + 3] = As(tiers[k + 3], TowerTierState.Intact, TowerInteriors.StoreysPerTier, 0);
            TowerInterior laid = tower with
            {
                Tiers = tiers,
                Links = [.. tower.Links.Where(l => l.Upper < k + 1 || l.Upper > k + 3), Shaft(k + 1, exit), Shaft(k + 2, entry), Shaft(k + 3, exit),
                    new TowerLink(k + 3, TowerLinkKind.Drop, -1, TowerInteriors.StairU, TowerInteriors.StairV)],
            };
            TowerTiers.Built[] built = [.. Enumerable.Range(k, Run).Select(i => TowerTiers.Build(laid, i))];
            (DungeonVolume stacked, DungeonCell low, DungeonCell high) = Stack(built, 0, Run - 1);
            bool up = Climb(stacked, low, reach).Contains(high), down = Climb(stacked, high, reach).Contains(low);
            runs++;
            if (up && down) passed++;
            else failed.Add($"tiers {k}-{k + 3} in by shaft {entry} out by {exit} (up {up}, down {down})");
        }

        Check.That(passed == runs, $"{tower.Id}: a change of shaft inside a collapsed tier over a choked one is climbed up and back down, whichever rung column holds the heap's notch ({passed}/{runs}{(failed.Count > 0 ? "; " + string.Join("; ", failed) : "")})");
    }

    /// <summary>Tiers <paramref name="from"/> to <paramref name="to"/> stacked in one volume, with the ring room's spot on the lowest one's top storey and on the highest one's lowest.</summary>
    private static (DungeonVolume Stacked, DungeonCell Low, DungeonCell High) Stack(IReadOnlyList<TowerTiers.Built> built, int from, int to)
    {
        int size = CavePlacement.SizeY;
        DungeonVolume stacked = new(CavePlacement.BoxChunksX, CavePlacement.BoxChunksY * (to - from + 1), CavePlacement.BoxChunksZ, BlockId.Stone);
        for (int t = from; t <= to; t++)
        {
            TowerTiers.Built b = built[t];
            for (int z = 0; z < CavePlacement.SizeZ; z++)
            for (int y = 0; y < size; y++)
            for (int x = 0; x < CavePlacement.SizeX; x++)
            {
                if (b.Authored[(((z * size) + y) * CavePlacement.SizeX) + x]) stacked.Set(x, y + ((t - from) * size), z, b.Candidate.Walkable.At(x, y, z));
            }
        }

        (int rx, int rz) = ((TowerLayout.Ring[1].X * TowerLayout.Cell) + (TowerLayout.Cell / 2), (TowerLayout.Ring[1].Z * TowerLayout.Cell) + (TowerLayout.Cell / 2));
        return (stacked, new DungeonCell(rx, TowerTiers.Walked(TowerInteriors.StoreysPerTier - 1), rz), new DungeonCell(rx, ((to - from) * size) + TowerTiers.Walked(0), rz));
    }

    private static DungeonVolume Copy(DungeonVolume volume)
    {
        DungeonVolume copy = new(volume.ChunksX, volume.ChunksY, volume.ChunksZ, BlockId.Air);
        for (int z = 0; z < volume.SizeZ; z++)
        for (int y = 0; y < volume.SizeY; y++)
        for (int x = 0; x < volume.SizeX; x++)
        {
            copy.Set(x, y, z, volume.At(x, y, z));
        }

        return copy;
    }

    /// <summary>
    /// Where a body gets from a standing place: walking (level, a step up, a short step down), falling off any edge to what
    /// is below, and climbing as the game climbs (<c>PlayerClimb</c>): a vertical rail up the face in front, from the feet to
    /// the top of the face's run, stepping forward onto its top, at most <paramref name="reach"/> cells (a bar of stamina,
    /// which comes back only standing); and back down any such rail.
    /// </summary>
    private static HashSet<DungeonCell> Climb(DungeonVolume volume, DungeonCell start, int reach)
    {
        bool Air(int x, int y, int z) => volume.Contains(x, y, z) && volume.At(x, y, z) == BlockId.Air;
        bool Solid(int x, int y, int z) => volume.Contains(x, y, z) && volume.At(x, y, z) != BlockId.Air;
        bool Stand(int x, int y, int z) => DungeonWalk.Standable(volume, x, y, z);
        (int X, int Z)[] around = [(1, 0), (-1, 0), (0, 1), (0, -1)];
        HashSet<DungeonCell> seen = [start];
        Queue<DungeonCell> queue = new([start]);
        void Reach(int x, int y, int z)
        {
            if (seen.Add(new DungeonCell(x, y, z))) queue.Enqueue(new DungeonCell(x, y, z));
        }

        List<DungeonCell> UpFrom(DungeonCell c)
        {
            List<DungeonCell> tops = [];
            foreach ((int dx, int dz) in around)
            {
                int wx = c.X + dx, wz = c.Z + dz;
                if (!Solid(wx, c.Y + 1, wz)) continue;
                int top = c.Y + 1;
                while (top + 1 <= c.Y + PlayerClimb.MaximumRailCells && Solid(wx, top + 1, wz)) top++;
                int feet = top + 1;
                if (feet - c.Y > reach) continue;
                bool clear = true;
                for (int y = c.Y; y <= feet + 1 && clear; y++) clear = Air(c.X, y, c.Z);
                if (clear && Stand(wx, feet, wz)) tops.Add(new DungeonCell(wx, feet, wz));
            }

            return tops;
        }

        while (queue.Count > 0)
        {
            DungeonCell c = queue.Dequeue();
            foreach ((int dx, int dz) in around)
            {
                int nx = c.X + dx, nz = c.Z + dz;
                for (int dy = 1; dy >= -3; dy--)
                {
                    int ny = c.Y + dy, over = Math.Max(c.Y, ny);
                    if (Stand(nx, ny, nz) && Air(nx, over, nz) && Air(nx, over + 1, nz) && (dy < 1 || Air(c.X, c.Y + 2, c.Z)))
                    {
                        Reach(nx, ny, nz);
                        break;
                    }
                }

                if (Air(nx, c.Y, nz) && Air(nx, c.Y + 1, nz) && !Stand(nx, c.Y, nz))
                {
                    int y = c.Y - 1;
                    while (y > 0 && Air(nx, y, nz) && !Stand(nx, y, nz)) y--;
                    if (Stand(nx, y, nz)) Reach(nx, y, nz);
                }
            }

            // Up a face: the rail in front of a standing body, from its feet to the top of the face's run, stepping onto the top;
            // at most a bar's reach between rests, the body's own column clear to its head the whole way (PlayerClimb).
            foreach (DungeonCell above in UpFrom(c)) Reach(above.X, above.Y, above.Z);

            // Down the same rails: from a standing place, back down any rail whose top it is.
            foreach ((int dx, int dz) in around)
            {
                for (int h = 1; h <= reach; h++)
                {
                    DungeonCell below = new(c.X - dx, c.Y - h, c.Z - dz);
                    if (Stand(below.X, below.Y, below.Z) && UpFrom(below).Contains(c)) Reach(below.X, below.Y, below.Z);
                }
            }
        }

        return seen;
    }

    private static string Repository()
    {
        DirectoryInfo? at = new(AppContext.BaseDirectory);
        while (at is not null && !File.Exists(Path.Combine(at.FullName, "Directory.Build.props"))) at = at.Parent;
        while (at is not null && !Directory.Exists(Path.Combine(at.FullName, "content", "game"))) at = at.Parent;
        return at?.FullName ?? throw new DirectoryNotFoundException("the repository root above the test");
    }
}
