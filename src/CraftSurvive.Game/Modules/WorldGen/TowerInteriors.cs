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

    /// <summary>A fall down a failed stair well onto the fallen floors below: one way.</summary>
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
/// The one-way gate on the ground floor (#11254): in the outer wall on <see cref="Face"/>, worked from inside only, open for good
/// once worked. Beyond it lies the way into the underworld: the nearest natural cave box (<see cref="TargetSystemId"/>) at the
/// ground floor's height, <see cref="TargetDistance"/> metres away (none within <see cref="TowerInteriors.GateSearchMetres"/>).
/// </summary>
internal sealed record TowerGate(double X, double Y, double Z, UndergroundFace Face, string? TargetSystemId, int TargetBox, double TargetX,
    double TargetY, double TargetZ, double TargetDistance);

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

    internal double CentreX => OriginX + (TowerInteriors.ColumnMetres * 0.5);

    internal double CentreZ => OriginZ + (TowerInteriors.ColumnMetres * 0.5);

    /// <summary>How far the descent drops, crown's summit to ground floor.</summary>
    internal double DescentMetres => SummitY - GroundFloorY;

    /// <summary>How far the ground floor lies below the land about the mountain.</summary>
    internal double BuriedMetres => LandY - GroundFloorY;
}

/// <summary>
/// What the walk check found of a tower's descent (#11254): whether the ground floor is reached from the crown by the walker's ways,
/// whether every tier is, and whether the way back up needs the gate (a one-way drop on every way down).
/// </summary>
internal sealed record TowerWalk(bool GroundReached, int TiersReached, int Drops, int ShaftCrossings, int StairCrossings, bool ClimbsBack)
{
    /// <summary>Walkable by the rules: the ground floor reached, every tier on the way, and a drop only where the gate leads back.</summary>
    internal bool Passes(TowerInterior tower) =>
        GroundReached && TiersReached == tower.Tiers.Count && (ClimbsBack || tower.Gate.TargetSystemId is not null);
}

/// <summary>
/// Plans the buried ancient towers' interiors on the crowns #11255 placed (#11254). Pure and Engine-free: it reads the continent
/// map, a caller's ground function (the walked ground in the game and the authoring tools; the continent's smooth ground when
/// none is given) and the natural underground plan for the gate's target. Deterministic per world seed and tower.
/// </summary>
internal static class TowerInteriors
{
    /// <summary>A tier is one walking-session cave box tall, and the column one box across, so a tier can be generated as a box.</summary>
    internal const double TierMetres = CavePlacement.SizeY, ColumnMetres = CavePlacement.SizeX;

    /// <summary>The ruin kit's storey (<c>ModuleCanvas.StoreyHeight</c>): a tier's floors stand this far apart.</summary>
    internal const double StoreyMetres = 6;

    /// <summary>The ruin kit's lowest storey stands this far above its volume's floor (<c>ModularDungeon.BaseY</c>, one 0.5 m voxel).</summary>
    internal const double StoreyBaseMetres = 0.5;

    /// <summary>Storeys in a tier: as many as the kit fits in a box (storeys 0 to 9 in a 64 m box).</summary>
    internal const int StoreysPerTier = 10;

    /// <summary>The ground floor lies this far below the land about the mountain (Patch: "50-100ft").</summary>
    internal const double BuriedLeastMetres = 15, BuriedMostMetres = 30;

    /// <summary>The land about the mountain is read on a ring at the peak's base radius, at this many points.</summary>
    private const int LandRingPoints = 32;

    /// <summary>A tall hall every this many tiers, counted down from the crown.</summary>
    internal const int LobbyEvery = 8;

    /// <summary>The tower's lift shafts, at box-local (U, V): two dead lifts either side of the stair core.</summary>
    internal static readonly (double U, double V)[] Shafts = [(28, 48), (68, 48)];

    /// <summary>The stair core's well, box-local: the middle of the column.</summary>
    internal const double StairU = 48, StairV = 48;

    /// <summary>The chances a storeys tier is breached, collapsed or choked, at the crown and at the ground floor (between, by depth).</summary>
    private const double BreachedAtTop = 0.15, BreachedAtFoot = 0.35;
    private const double CollapsedAtTop = 0.06, CollapsedAtFoot = 0.12;
    private const double ChokedAtTop = 0.04, ChokedAtFoot = 0.10;

    /// <summary>A shaft is jammed (its car stuck, or fill in it) in a tier this often, so it can't be followed down past it.</summary>
    private const double ShaftJammed = 0.12;

    /// <summary>How much fill a breached, collapsed and choked tier holds (share of its volume), least and most.</summary>
    private static readonly (double Least, double Most) BreachedFill = (0.1, 0.35), CollapsedFill = (0.2, 0.5), ChokedFill = (0.15, 0.3);

    /// <summary>How far the gate's target is looked for: the nearest natural cave box at the ground floor's height.</summary>
    internal const double GateSearchMetres = 30_000;

    /// <summary>A target box spans the ground floor when it holds this far above it (a body's height, the way through at the floor).</summary>
    private const double GateHeadroomMetres = 8;

    private static readonly ConditionalWeakTable<WorldMap, IReadOnlyList<TowerInterior>> Planned = [];

    /// <summary>The world's towers on its continent's smooth ground, planned once per map (the game and tools pass their walked ground to <see cref="Plan"/>).</summary>
    internal static IReadOnlyList<TowerInterior> For(WorldMap map) => Planned.GetValue(map, static m => Plan(m, null, null));

    /// <summary>
    /// Plans every tower on a map: <paramref name="groundAt"/> gives the summit's ground (the continent's smooth ground when null);
    /// <paramref name="underground"/> the natural systems the gate looks for its target among (none when null).
    /// </summary>
    internal static IReadOnlyList<TowerInterior> Plan(WorldMap map, Func<double, double, double>? groundAt, UndergroundPlanner? underground)
    {
        Func<double, double, double> ground = groundAt ?? ((x, z) => map.Sample(x, z).Elevation);
        return [.. AncientTowers.Crowns(map).Select(crown => PlanTower(map, crown, ground, underground))];
    }

    internal static TowerInterior PlanTower(WorldMap map, AncientTowerCrown crown, Func<double, double, double> ground, UndergroundPlanner? underground)
    {
        ulong seed = CavePlacement.Mix(map.Configuration.Seed ^ (0x70E3_A11C_1E57_0000UL + (ulong)crown.Index));
        Random random = new((int)(seed & 0x7FFF_FFFF));
        double originX = Snap(crown.X - (ColumnMetres * 0.5)), originZ = Snap(crown.Z - (ColumnMetres * 0.5));
        double centreX = originX + (ColumnMetres * 0.5), centreZ = originZ + (ColumnMetres * 0.5);
        double summit = ground(centreX, centreZ);
        double land = LandAbout(map, crown);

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
        UndergroundFace gateFace;
        (string? Id, int Box, double X, double Y, double Z, double D) target = Target(underground, centreX, centreZ, groundFloor);
        gateFace = target.Id is null ? UndergroundFace.PosX : FaceToward(target.X - centreX, target.Z - centreZ);
        (int gx, int gz) = PlannedCaves.Outward(gateFace);
        TowerGate gate = new(centreX + (gx * ColumnMetres * 0.5), groundFloor, centreZ + (gz * ColumnMetres * 0.5), gateFace, target.Id, target.Box,
            target.X, target.Y, target.Z, target.D);
        TowerCache cache = new(centreX, groundFloor, centreZ, CacheRarity.Highest, CavePlacement.Mix(seed ^ 0xCAC4E));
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

            // A failed stair well drops onto the fallen floors below.
            if (!stair && (upper.State == TowerTierState.Collapsed || lower.State == TowerTierState.Collapsed))
            {
                links.Add(new TowerLink(k, TowerLinkKind.Drop, -1, StairU, StairV));
            }

            // Never a tier with no way down: a choked stair and both shafts jammed opens the nearer shaft.
            if (!links.Any(l => l.Upper == k)) links.Add(new TowerLink(k, TowerLinkKind.Shaft, 0, Shafts[0].U, Shafts[0].V));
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

    private static (string? Id, int Box, double X, double Y, double Z, double D) Target(UndergroundPlanner? underground, double x, double z, double floor)
    {
        if (underground is null) return (null, -1, 0, 0, 0, 0);
        (string? Id, int Box, double X, double Y, double Z, double D) best = (null, -1, 0, 0, 0, double.MaxValue);
        foreach (UndergroundSite site in underground.SitesNear(x, z, GateSearchMetres).OrderBy(s => s.Id, StringComparer.Ordinal))
        {
            if (underground.SystemAt(site) is not UndergroundSystem system) continue;
            foreach (UndergroundBox box in system.Boxes)
            {
                if (box.OriginY > floor || box.TopY < floor + GateHeadroomMetres) continue;
                double bx = box.OriginX + (CavePlacement.SizeX * 0.5), bz = box.OriginZ + (CavePlacement.SizeZ * 0.5);
                double d = Math.Sqrt(((bx - x) * (bx - x)) + ((bz - z) * (bz - z)));
                if (d <= GateSearchMetres && d < best.D) best = (system.Id, box.Index, bx, floor, bz, d);
            }
        }

        return best.Id is null ? (null, -1, 0, 0, 0, 0) : best;
    }

    private static UndergroundFace FaceToward(double dx, double dz) =>
        Math.Abs(dx) >= Math.Abs(dz) ? (dx >= 0 ? UndergroundFace.PosX : UndergroundFace.NegX) : (dz >= 0 ? UndergroundFace.PosZ : UndergroundFace.NegZ);

    /// <summary>The land about a tower's mountain: the median continent ground on a ring at its peak's base radius.</summary>
    internal static double LandAbout(WorldMap map, AncientTowerCrown crown)
    {
        double[] ring = new double[LandRingPoints];
        for (int k = 0; k < LandRingPoints; k++)
        {
            double a = k * Math.PI * 2 / LandRingPoints;
            ring[k] = map.Sample(crown.X + (Math.Cos(a) * crown.BaseRadiusMetres), crown.Z + (Math.Sin(a) * crown.BaseRadiusMetres)).Elevation;
        }

        Array.Sort(ring);
        return (ring[(LandRingPoints / 2) - 1] + ring[LandRingPoints / 2]) * 0.5;
    }

    private static double Snap(double metres) => Math.Floor(metres / TerrainConstants.ChunkEdgeLength) * TerrainConstants.ChunkEdgeLength;

    private static double Lerp(double a, double b, double t) => a + ((b - a) * t);

    private static double Between(Random random, (double Least, double Most) range) => range.Least + (random.NextDouble() * (range.Most - range.Least));
}
