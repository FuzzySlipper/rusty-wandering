using System.Runtime.CompilerServices;
using CraftSurvive.Game.Modules.Terrain;

namespace CraftSurvive.Game.Modules.WorldGen;

/// <summary>What became of one tier of a buried ancient tower (#11254).</summary>
internal enum TowerTierState : byte
{
    /// <summary>The exposed crown: the tower's skeletal top standing out of the summit, open to the sky.</summary>
    Skeletal,

    /// <summary>Its floors and stair stand; the earth stays outside its walls.</summary>
    Intact,

    /// <summary>An outer wall failed on one face and the earth fill has spilled in across its lower floors; the stair still stands.</summary>
    Breached,

    /// <summary>Its floors failed and fell: the stair is gone, and the way down is a lift shaft or the drop onto the fallen floors.</summary>
    Collapsed,

    /// <summary>Earth fill choked its stair core: the way down is a lift shaft.</summary>
    Choked,
}

/// <summary>What a tier is for in the descent (#11254).</summary>
internal enum TowerTierRole : byte
{
    /// <summary>The summit's tier: the way in, through the crown.</summary>
    Crown,

    /// <summary>An ordinary tier of floors.</summary>
    Storeys,

    /// <summary>A tall hall the Ancients put every so often (a sky lobby): a landmark and a larger home for ruin life.</summary>
    Lobby,

    /// <summary>The ground floor's tier: the cache and the gate.</summary>
    Ground,
}

/// <summary>How much ruin life a tier holds, as the ruin life roster's sizes (<c>RuinSize</c>: shell, wing, large).</summary>
internal enum TowerLife : byte
{
    Shell,
    Wing,
    Large,
}

/// <summary>How the descent crosses from one tier down to the next.</summary>
internal enum TowerLinkKind : byte
{
    /// <summary>The stair core runs on through both tiers: walked either way.</summary>
    Stair,

    /// <summary>A dead lift shaft, climbed down or up by its maintenance rungs with rest ledges.</summary>
    Shaft,

    /// <summary>A fall down the stair well onto the fallen floors of a collapsed tier below: one way.</summary>
    Drop,
}

/// <summary>One tier: a whole cave box of the tower's column (<see cref="CavePlacement"/>'s size), its floors at the kit's storeys.</summary>
/// <param name="Index">0 is the ground floor's tier, counting up to the crown.</param>
/// <param name="OriginY">The box's floor in world metres (chunk-aligned).</param>
/// <param name="FloorsStanding">How many of its storeys' floors still stand.</param>
/// <param name="FillShare">How much of its volume the earth fill has taken, 0 to 1.</param>
/// <param name="BreachFace">The face its earth came in by (Breached), else null.</param>
internal sealed record TowerTier(int Index, double OriginY, TowerTierRole Role, TowerTierState State, TowerLife Life, int FloorsStanding,
    double FillShare, UndergroundFace? BreachFace)
{
    internal double TopY => OriginY + TowerInteriors.TierMetres;

    /// <summary>Whether its stair core runs through it.</summary>
    internal bool StairStands => State is TowerTierState.Intact or TowerTierState.Breached or TowerTierState.Skeletal;
}

/// <summary>A way from tier <paramref name="Upper"/> down to the tier below it (<c>Upper - 1</c>), at box-local (U, V).</summary>
/// <param name="Shaft">Which lift shaft, for a shaft link; -1 otherwise.</param>
internal sealed record TowerLink(int Upper, TowerLinkKind Kind, int Shaft, double U, double V)
{
    internal int Lower => Upper - 1;

    /// <summary>Whether it can be climbed back up.</summary>
    internal bool TwoWay => Kind != TowerLinkKind.Drop;
}

/// <summary>
/// The procedural loot cache on the ground floor (#11254; Patch 2026-11-29): a sealed Ancient container, not a chest, marked with
/// the highest rarity. What it holds is the loot system's, still to be decided; this is where it stands and what tier it carries.
/// </summary>
internal sealed record TowerCache(double X, double Y, double Z, CacheRarity Rarity, ulong Seed);

/// <summary>A loot cache's rarity. Only the top tier is named: the scale below it belongs to the loot system, still to be designed.</summary>
internal enum CacheRarity : byte
{
    /// <summary>The highest rarity and quality of loot (Patch: tower caches "would be marked with the highest rarity/quality").</summary>
    Highest,
}

/// <summary>
/// The gate on the ground floor (#11254): in the outer wall on <see cref="Face"/>, facing the mountain's lowest flank. It is to be
/// worked from inside only and lead one way into the underworld, but the underworld it opens onto is not built yet (#11260), so
/// it stands <b>sealed</b> (Patch 2026-11-29): a blank shell with nothing behind it.
/// </summary>
internal sealed record TowerGate(double X, double Y, double Z, UndergroundFace Face)
{
    /// <summary>Whether the gate leads anywhere: never, until the underworld (#11260) gives it somewhere to open onto.</summary>
    internal bool Sealed => true;
}

/// <summary>
/// A buried ancient tower's interior (#11254; design: wiki Combat and delving, "Buried ancient towers are a vertical underground"):
/// a column of cave boxes from the crown on the summit down to the ground floor, 15-30 m below the land about the mountain,
/// with the ways down between them, the cache and the gate.
/// </summary>
/// <param name="OriginX">The column's corner (chunk-aligned), its boxes <see cref="CavePlacement.SizeX"/> by <see cref="CavePlacement.SizeZ"/>.</param>
/// <param name="SummitY">The ground at the column's middle: where the crown stands out of the mountain.</param>
/// <param name="LandY">The land about the mountain: the median ground on a ring at the peak's base radius.</param>
/// <param name="GroundFloorY">The ground floor, the storey of tier 0 that stands 15-30 m below <paramref name="LandY"/>.</param>
/// <param name="Tiers">Bottom (the ground floor's) to top (the crown's).</param>
/// <param name="Links">The ways down, top first.</param>
internal sealed record TowerInterior(AncientTowerCrown Crown, ulong Seed, double OriginX, double OriginZ, double SummitY, double LandY, double GroundFloorY,
    IReadOnlyList<TowerTier> Tiers, IReadOnlyList<TowerLink> Links, TowerCache Cache, TowerGate Gate)
{
    internal string Id => $"tower:{Crown.Index}";

    /// <summary>The ground floor's storey in tier 0 (its walked floor is <see cref="GroundFloorY"/>).</summary>
    internal int GroundStorey => (int)Math.Round((GroundFloorY - Tiers[0].OriginY - TowerInteriors.StoreyBaseMetres) / TowerInteriors.StoreyMetres);

    internal double CentreX => OriginX + (TowerInteriors.ColumnMetres * 0.5);

    internal double CentreZ => OriginZ + (TowerInteriors.ColumnMetres * 0.5);

    /// <summary>How far the descent drops, crown's summit to ground floor.</summary>
    internal double DescentMetres => SummitY - GroundFloorY;

    /// <summary>How far the ground floor lies below the land about the mountain.</summary>
    internal double BuriedMetres => LandY - GroundFloorY;
}

/// <summary>
/// Where things stand in a tier, on the ruin kit's lattice of 8 m cells (<c>ModuleCanvas.CellSize</c>; a box is 12 by 12 cells
/// and ten storeys, #11254): the stair core of two cells in the middle, a ring of rooms about it, a lift shaft off the ring
/// either side, the gate in the ring's outer wall and the cache's vault in the core on the ground floor. Pure numbers, shared
/// by the plan and the tier's builder.
/// </summary>
internal static class TowerLayout
{
    /// <summary>A lattice cell's width, in metres (the ruin kit's).</summary>
    internal const int Cell = 8;

    /// <summary>
    /// The stair core: a flight on the even storeys (in from the ring cell south of it, out to the one north of it a storey up)
    /// and one on the odd storeys beside it, turned (in from the north, out to the south). Between tiers, the odd flight's cell
    /// holds the winding stair from the top storey of the tier below to the lowest of the tier above.
    /// </summary>
    internal static readonly (int X, int Z) StairEven = (5, 6), StairOdd = (6, 6);

    /// <summary>The ring of rooms about the core, in order round it.</summary>
    internal static readonly (int X, int Z)[] Ring = [(4, 5), (5, 5), (6, 5), (7, 5), (7, 6), (7, 7), (6, 7), (5, 7), (4, 7), (4, 6)];

    /// <summary>The ring cells the stairs and shafts open into: a breach's fill never takes them.</summary>
    internal static readonly (int X, int Z)[] Kept = [(5, 5), (6, 5), (5, 7), (6, 7), (4, 5), (7, 6)];

    /// <summary>The lift shafts' cells, and the ring cell each opens into on every storey.</summary>
    internal static readonly (int X, int Z)[] ShaftCells = [(3, 5), (8, 6)], ShaftDoors = [(4, 5), (7, 6)];

    /// <summary>The ring cell whose outer wall holds the gate on a face.</summary>
    internal static (int X, int Z) GateCell(UndergroundFace face) => face switch
    {
        UndergroundFace.PosX => (7, 7),
        UndergroundFace.NegX => (4, 7),
        UndergroundFace.PosZ => (5, 7),
        _ => (6, 5),
    };

    /// <summary>
    /// The core cell the ground floor's vault (the cache) stands in: the one the stair leaving the ground floor does not take
    /// (the even flight leaves an even storey, the odd flight an odd one).
    /// </summary>
    internal static (int X, int Z) VaultCell(int groundStorey) => groundStorey % 2 == 0 ? StairOdd : StairEven;

    /// <summary>A cell's middle, box-local metres.</summary>
    internal static (double U, double V) Middle((int X, int Z) cell) => ((cell.X * Cell) + (Cell * 0.5), (cell.Z * Cell) + (Cell * 0.5));
}

/// <summary>
/// What the walk check found of a tower's descent (#11254): whether the ground floor is reached from the crown by the walker's ways,
/// whether every tier is, and whether the way back up needs the gate (a one-way drop on every way down).
/// </summary>
internal sealed record TowerWalk(bool GroundReached, int TiersReached, int Drops, int ShaftCrossings, int StairCrossings, bool ClimbsBack)
{
    /// <summary>
    /// Walkable by the rules: the ground floor reached, every tier on the way, and the crown reached again from the ground floor
    /// (the gate is sealed, so a drop is only ever a shortcut beside a way that climbs).
    /// </summary>
    internal bool Passes(TowerInterior tower) =>
        GroundReached && TiersReached == tower.Tiers.Count && (ClimbsBack || !tower.Gate.Sealed);
}

/// <summary>
/// Plans the buried ancient towers' interiors on the crowns #11255 placed (#11254). Pure and Engine-free: it reads the continent
/// map and a caller's ground function (the walked ground in the game and the authoring tools; the continent's smooth ground when
/// none is given). Deterministic per world seed and tower.
/// </summary>
internal static class TowerInteriors
{
    /// <summary>A tier is one walking-session cave box tall, and the column one box across, so a tier can be generated as a box.</summary>
    internal const double TierMetres = CavePlacement.SizeY, ColumnMetres = CavePlacement.SizeX;

    /// <summary>The ruin kit's storey (<c>ModuleCanvas.StoreyHeight</c>): a tier's floors stand this far apart.</summary>
    internal const double StoreyMetres = 6;

    /// <summary>
    /// The ruin kit's lowest storey is walked this far above its box's floor: its slab stands on the box's solid lowest layer
    /// (<c>ModularDungeon.BaseY</c>, one 1 m voxel) and is walked on the voxel row over it.
    /// </summary>
    internal const double StoreyBaseMetres = 2;

    /// <summary>Storeys in a tier: as many as the kit fits in a box (storeys 0 to 9 in a 64 m box).</summary>
    internal const int StoreysPerTier = 10;

    /// <summary>The ground floor lies this far below the land about the mountain (Patch: "50-100ft").</summary>
    internal const double BuriedLeastMetres = 15, BuriedMostMetres = 30;

    /// <summary>The land about the mountain is read on a ring at the peak's base radius, at this many points.</summary>
    private const int LandRingPoints = 32;

    /// <summary>A tall hall every this many tiers, counted down from the crown.</summary>
    internal const int LobbyEvery = 8;

    /// <summary>The tower's lift shafts, at box-local (U, V): two dead lifts either side of the stair core (<see cref="TowerLayout.ShaftCells"/>).</summary>
    internal static readonly (double U, double V)[] Shafts = [.. TowerLayout.ShaftCells.Select(TowerLayout.Middle)];

    /// <summary>The stair core's well, box-local: the middle of its two cells (<see cref="TowerLayout.StairEven"/>, <see cref="TowerLayout.StairOdd"/>).</summary>
    internal const double StairU = 6 * TowerLayout.Cell, StairV = (6 * TowerLayout.Cell) + (TowerLayout.Cell / 2);

    /// <summary>The chances a storeys tier is breached, collapsed or choked, at the crown and at the ground floor (between, by depth).</summary>
    private const double BreachedAtTop = 0.15, BreachedAtFoot = 0.35;
    private const double CollapsedAtTop = 0.06, CollapsedAtFoot = 0.12;
    private const double ChokedAtTop = 0.04, ChokedAtFoot = 0.10;

    /// <summary>A shaft is jammed (its car stuck, or fill in it) in a tier this often, so it can't be followed down past it.</summary>
    private const double ShaftJammed = 0.12;

    /// <summary>How much fill a breached, collapsed and choked tier holds (share of its volume), least and most.</summary>
    private static readonly (double Least, double Most) BreachedFill = (0.1, 0.35), CollapsedFill = (0.2, 0.5), ChokedFill = (0.15, 0.3);

    private static readonly ConditionalWeakTable<WorldMap, IReadOnlyList<TowerInterior>> Planned = [];

    /// <summary>The world's towers on its continent's smooth ground, planned once per map (the game and tools pass their walked ground to <see cref="Plan"/>).</summary>
    internal static IReadOnlyList<TowerInterior> For(WorldMap map) => Planned.GetValue(map, static m => Plan(m, null));

    /// <summary>Plans every tower on a map: <paramref name="groundAt"/> gives the summit's ground (the continent's smooth ground when null).</summary>
    internal static IReadOnlyList<TowerInterior> Plan(WorldMap map, Func<double, double, double>? groundAt)
    {
        Func<double, double, double> ground = groundAt ?? ((x, z) => map.Sample(x, z).Elevation);
        return [.. AncientTowers.Crowns(map).Select(crown => PlanTower(map, crown, ground))];
    }

    internal static TowerInterior PlanTower(WorldMap map, AncientTowerCrown crown, Func<double, double, double> ground)
    {
        ulong seed = CavePlacement.Mix(map.Configuration.Seed ^ (0x70E3_A11C_1E57_0000UL + (ulong)crown.Index));
        Random random = new((int)(seed & 0x7FFF_FFFF));
        double originX = Snap(crown.X - (ColumnMetres * 0.5)), originZ = Snap(crown.Z - (ColumnMetres * 0.5));
        double centreX = originX + (ColumnMetres * 0.5), centreZ = originZ + (ColumnMetres * 0.5);
        double summit = ground(centreX, centreZ);
        (double land, double lowX, double lowZ) = LandAbout(map, crown);

        // The ground floor: tier 0's storey nearest the tower's drawn depth, 15-30 m below the land. The depth is drawn half a
        // storey inside the band, so the storey grid's rounding keeps it in the band.
        double buried = BuriedLeastMetres + (StoreyMetres * 0.5) + (random.NextDouble() * (BuriedMostMetres - BuriedLeastMetres - StoreyMetres));
        double floorAt = land - buried;
        double tier0 = Snap(floorAt - StoreyBaseMetres - (StoreyMetres * 0.5));
        int storey = (int)Math.Round((floorAt - tier0 - StoreyBaseMetres) / StoreyMetres);
        double groundFloor = tier0 + StoreyBaseMetres + (storey * StoreyMetres);

        int count = Math.Max(2, (int)Math.Ceiling((summit - tier0) / TierMetres));
        List<TowerTier> tiers = new(count);
        for (int k = 0; k < count; k++)
        {
            double originY = tier0 + (k * TierMetres);
            bool crownTier = k == count - 1;
            double depth = (double)(count - 1 - k) / Math.Max(1, count - 1);
            TowerTierRole role = k == 0 ? TowerTierRole.Ground : crownTier ? TowerTierRole.Crown
                : (count - 1 - k) % LobbyEvery == 0 ? TowerTierRole.Lobby : TowerTierRole.Storeys;
            TowerTierState state = role switch
            {
                TowerTierRole.Crown => TowerTierState.Skeletal,
                TowerTierRole.Ground or TowerTierRole.Lobby => TowerTierState.Intact,
                _ => DrawState(random, 1 - depth),
            };
            double fill = state switch
            {
                TowerTierState.Breached => Between(random, BreachedFill),
                TowerTierState.Collapsed => Between(random, CollapsedFill),
                TowerTierState.Choked => Between(random, ChokedFill),
                _ => 0,
            };
            UndergroundFace? face = state == TowerTierState.Breached ? (UndergroundFace)random.Next(4) : null;
            int standing = state switch
            {
                TowerTierState.Collapsed => random.Next(1, 4),
                TowerTierState.Breached => StoreysPerTier - random.Next(1, 4),
                TowerTierState.Skeletal => Math.Clamp((int)((summit - originY) / StoreyMetres), 1, StoreysPerTier),
                _ => StoreysPerTier,
            };
            TowerLife life = role == TowerTierRole.Lobby || role == TowerTierRole.Ground ? TowerLife.Large
                : state is TowerTierState.Collapsed or TowerTierState.Skeletal ? TowerLife.Shell : TowerLife.Wing;
            tiers.Add(new TowerTier(k, originY, role, state, life, standing, fill, face));
        }

        List<TowerLink> links = Links(tiers, random);
        // The gate faces the mountain's lowest flank, the way an underworld passage would most likely run out (#11260).
        UndergroundFace gateFace = FaceToward(lowX - crown.X, lowZ - crown.Z);
        (int gx, int gz) = PlannedCaves.Outward(gateFace);
        (int gateX, int gateZ) = TowerLayout.GateCell(gateFace);
        (double gateU, double gateV) = TowerLayout.Middle((gateX, gateZ));
        TowerGate gate = new(originX + gateU + (gx * TowerLayout.Cell * 0.5), groundFloor, originZ + gateV + (gz * TowerLayout.Cell * 0.5), gateFace);
        (double cacheU, double cacheV) = TowerLayout.Middle(TowerLayout.VaultCell(storey));
        TowerCache cache = new(originX + cacheU, groundFloor, originZ + cacheV, CacheRarity.Highest, CavePlacement.Mix(seed ^ 0xCAC4E));
        return new TowerInterior(crown, seed, originX, originZ, summit, land, groundFloor, tiers, links, cache, gate);
    }

    /// <summary>
    /// The walk check (#11254): a search from the crown down by the tower's ways (stairs and shafts either way, drops down only),
    /// counting what the cheapest way down crosses, and whether the crown is reached again from the ground floor without a drop.
    /// </summary>
    internal static TowerWalk Walk(TowerInterior tower)
    {
        int top = tower.Tiers.Count - 1;
        bool[] reached = new bool[tower.Tiers.Count];
        // Least drops (then least shafts) to reach each tier from the crown, by a 0-1 search over the stack.
        (int Drops, int Shafts, int Stairs)[] best = Enumerable.Repeat((int.MaxValue, int.MaxValue, int.MaxValue), tower.Tiers.Count).ToArray();
        best[top] = (0, 0, 0);
        reached[top] = true;
        for (int k = top; k > 0; k--)
        {
            if (!reached[k]) continue;
            foreach (TowerLink link in tower.Links.Where(l => l.Upper == k))
            {
                (int d, int s, int t) = best[k];
                (int, int, int) via = link.Kind switch
                {
                    TowerLinkKind.Drop => (d + 1, s, t),
                    TowerLinkKind.Shaft => (d, s + 1, t),
                    _ => (d, s, t + 1),
                };
                if (Less(via, best[link.Lower])) best[link.Lower] = via;
                reached[link.Lower] = true;
            }
        }

        // Back up: two-way links only.
        bool climbs = true;
        for (int k = 1; k <= top && climbs; k++)
        {
            climbs = tower.Links.Any(l => l.Upper == k && l.TwoWay);
        }

        (int drops, int shafts, int stairs) = reached[0] ? best[0] : (0, 0, 0);
        return new TowerWalk(reached[0], reached.Count(r => r), drops, shafts, stairs, climbs);
    }

    private static bool Less((int, int, int) a, (int, int, int) b) => a.CompareTo(b) < 0;

    private static List<TowerLink> Links(List<TowerTier> tiers, Random random)
    {
        List<TowerLink> links = [];
        // Each shaft is open down from a tier unless jammed there; a jam closes that crossing only.
        for (int k = tiers.Count - 1; k > 0; k--)
        {
            TowerTier upper = tiers[k], lower = tiers[k - 1];
            bool stair = upper.StairStands && lower.StairStands;
            if (stair) links.Add(new TowerLink(k, TowerLinkKind.Stair, -1, StairU, StairV));
            for (int s = 0; s < Shafts.Length; s++)
            {
                if (random.NextDouble() >= ShaftJammed) links.Add(new TowerLink(k, TowerLinkKind.Shaft, s, Shafts[s].U, Shafts[s].V));
            }

            // A stair well over a collapsed tier drops onto its fallen floors.
            if (!stair && lower.State == TowerTierState.Collapsed)
            {
                links.Add(new TowerLink(k, TowerLinkKind.Drop, -1, StairU, StairV));
            }

            // Never a tier without a way that climbs: the gate is sealed, so where the stair is gone and both shafts jammed (a
            // drop the only way down, or none) the nearer shaft stays open.
            if (!links.Any(l => l.Upper == k && l.TwoWay)) links.Add(new TowerLink(k, TowerLinkKind.Shaft, 0, Shafts[0].U, Shafts[0].V));
        }

        return links;
    }

    private static TowerTierState DrawState(Random random, double depth)
    {
        double roll = random.NextDouble();
        double collapsed = Lerp(CollapsedAtTop, CollapsedAtFoot, depth), choked = Lerp(ChokedAtTop, ChokedAtFoot, depth), breached = Lerp(BreachedAtTop, BreachedAtFoot, depth);
        if (roll < collapsed) return TowerTierState.Collapsed;
        if (roll < collapsed + choked) return TowerTierState.Choked;
        return roll < collapsed + choked + breached ? TowerTierState.Breached : TowerTierState.Intact;
    }

    /// <summary>Natural cave boxes that reach into a tower's column: none may (the tower's interior is its own).</summary>
    internal static int NaturalBoxesInColumn(TowerInterior tower, UndergroundPlanner underground)
    {
        int found = 0;
        double x0 = tower.OriginX, x1 = tower.OriginX + TowerInteriors.ColumnMetres, z0 = tower.OriginZ, z1 = tower.OriginZ + TowerInteriors.ColumnMetres;
        double y0 = tower.Tiers[0].OriginY, y1 = tower.Tiers[^1].TopY;
        foreach (UndergroundSite site in underground.SitesNear(tower.CentreX, tower.CentreZ, UndergroundPlan.ReachMetres(underground.Coarseness) + TowerInteriors.ColumnMetres))
        {
            if (underground.SystemAt(site) is not UndergroundSystem system) continue;
            found += system.Boxes.Count(b => b.OriginX < x1 && b.OriginX + (b.ChunksX * 16) > x0 && b.OriginZ < z1 && b.OriginZ + (b.ChunksZ * 16) > z0
                && b.OriginY < y1 && b.TopY > y0);
        }

        return found;
    }

    private static UndergroundFace FaceToward(double dx, double dz) =>
        Math.Abs(dx) >= Math.Abs(dz) ? (dx >= 0 ? UndergroundFace.PosX : UndergroundFace.NegX) : (dz >= 0 ? UndergroundFace.PosZ : UndergroundFace.NegZ);

    /// <summary>
    /// The land about a tower's mountain: the median continent ground on a ring at its peak's base radius, and the ring's lowest
    /// point (the mountain's lowest flank).
    /// </summary>
    internal static (double Land, double LowX, double LowZ) LandAbout(WorldMap map, AncientTowerCrown crown)
    {
        double[] ring = new double[LandRingPoints];
        (double Y, double X, double Z) low = (double.MaxValue, crown.X, crown.Z);
        for (int k = 0; k < LandRingPoints; k++)
        {
            double a = k * Math.PI * 2 / LandRingPoints;
            double x = crown.X + (Math.Cos(a) * crown.BaseRadiusMetres), z = crown.Z + (Math.Sin(a) * crown.BaseRadiusMetres);
            ring[k] = map.Sample(x, z).Elevation;
            if (ring[k] < low.Y) low = (ring[k], x, z);
        }

        Array.Sort(ring);
        return ((ring[(LandRingPoints / 2) - 1] + ring[LandRingPoints / 2]) * 0.5, low.X, low.Z);
    }

    private static double Snap(double metres) => Math.Floor(metres / TerrainConstants.ChunkEdgeLength) * TerrainConstants.ChunkEdgeLength;

    private static double Lerp(double a, double b, double t) => a + ((b - a) * t);

    private static double Between(Random random, (double Least, double Most) range) => range.Least + (random.NextDouble() * (range.Most - range.Least));
}
