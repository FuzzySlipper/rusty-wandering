namespace CraftSurvive.Game.Modules.WorldGen;

/// <summary>
/// An Ancient building standing in an excavation's hall (#11286), on the ruin kit's lattice of the hall's box: its footprint in
/// cells (<see cref="CellX"/>, <see cref="CellZ"/> its corner, <see cref="Width"/> along the frame's +x, <see cref="Depth"/> across),
/// its storeys, and whether the diggers left it half dug, its back still in the fill.
/// </summary>
/// <param name="Vault">Whether its ground storey holds the hall's vault (one building in each hall).</param>
internal sealed record ExcavatedBuilding(int CellX, int CellZ, int Width, int Depth, int Storeys, bool HalfDug, bool Vault);

/// <summary>A pillar of fill the diggers left standing to hold up the hall's roof: its middle on the hall box's floor and its radius.</summary>
internal readonly record struct FillPillar(double X, double Z, double Radius);

/// <summary>
/// An excavation's plan (#11286; design proposal on board thread den-01M8TAX5V9E0EWK14H9MJ618KK): the made portal at the wall's
/// foot and the dug passage climbing to the old ground in the approach box, then the great hall dug out of the burial fill at
/// the old ground in the hall box, with the Ancient buildings it uncovered standing in it, and the fan of washed-out spoil over
/// the canyon's floor before the portal in the spoil box. Its diggers are gone (wiki: Wandering Years, The diggers): they mined
/// with water (#11327), so their sluice channel, the water-cut hall, their spoil fan, portal and cold hearth remain.
/// </summary>
/// <param name="HallHeight">The hall's vault at its highest, over the old ground.</param>
/// <param name="HallReach">How far into the hall box the dug hall reaches along the frame's +x (its far wall).</param>
internal sealed record ExcavationPlan(int HallHeight, int HallReach, IReadOnlyList<ExcavatedBuilding> Buildings, IReadOnlyList<FillPillar> Pillars);

/// <summary>Lays out an excavation at a site (#11286). Pure and Engine-free; deterministic per site.</summary>
internal static class Excavations
{
    /// <summary>The approach box starts this far out in the canyon's air before the wall's foot.</summary>
    internal const int ApproachOutsideMetres = 12;

    /// <summary>The portal's floor stands this high in the approach box.</summary>
    internal const int PortalFloorLocal = 4;

    /// <summary>
    /// The ramp of washed-out spoil banked up to the portal's threshold beside its cut steps (#11385): over the columns this far
    /// across from the passage's middle one (the steps and the sluice channel take the other side), so a body walks in up it.
    /// </summary>
    internal const int RampAcrossFrom = 1, RampAcrossTo = 3;

    /// <summary>
    /// The spoil box's floor stands this far under the wall's foot (#11327): the canyon's floor before the portal falls away
    /// toward its river, and the fan of washed-out spoil lies on it.
    /// </summary>
    internal const int SpoilFloorUnderFoot = 40;

    /// <summary>The most the passage climbs to the old ground (an excavation goes where the old ground is low on the wall).</summary>
    internal const int MostRiseMetres = 50;

    /// <summary>The hall box's floor stands this far under the old ground: the kit's lowest walked storey is the old ground.</summary>
    internal const int HallFloorLocal = 2;

    /// <summary>The fill kept over the hall's vault everywhere.</summary>
    internal const int HallRoofMetres = 12;

    /// <summary>The hall's vault is at least this tall (three storeys of building and headroom) and at most this.</summary>
    internal const int HallLeastHeight = 20, HallMostHeight = 36;

    /// <summary>The passage's own size: dug, regular, a body and a load wide.</summary>
    internal const int PassageWidth = 5, PassageHeight = 5;

    /// <summary>Rock kept over the passage everywhere past the portal.</summary>
    internal const int PassageCoverMetres = 3;

    /// <summary>The ground is read on this grid over the hall's footprint.</summary>
    private const int GroundStep = 8;

    /// <summary>The kit's lattice in the hall box.</summary>
    private const int Cell = 8, Cells = CavePlacement.SizeX / Cell;

    /// <summary>How many buildings a hall holds.</summary>
    internal const int LeastBuildings = 2, MostBuildings = 4;

    /// <summary>A building's footprints, in cells along and across (at least three one way, for its stair).</summary>
    private static readonly (int W, int D)[] Footprints = [(3, 2), (2, 3), (3, 3), (4, 3), (3, 4), (4, 2)];

    /// <summary>The hall's cells kept clear: the arrival from the passage (the lowest cells along +x, about the middle across).</summary>
    private const int ArrivalCells = 2;

    /// <summary>How many fill pillars a hall keeps.</summary>
    private const int LeastPillars = 3, MostPillars = 6;
    private const double PillarLeastRadius = 2.5, PillarMostRadius = 4.5;

    private const int PlacementTries = 60;

    /// <summary>
    /// The excavation's boxes and plan at a site, or null where it does not fit: the old ground too high on the wall, too little
    /// fill over the hall, or the passage coming out of the rock before the hall. Its boxes are the approach, the hall and last
    /// the spoil fan's, out in the canyon before the approach (a placer may leave the spoil box off where it meets another).
    /// </summary>
    internal static (IReadOnlyList<StructureBoxPlan> Boxes, ExcavationPlan Plan)? Lay(CanyonStructureSite site, Func<double, double, double> ground)
    {
        int rise = site.Rise;
        if (rise < 0 || rise > MostRiseMetres) return null;
        int half = CavePlacement.SizeZ / 2;
        StructureBoxPlan approach = new(0, StructureBoxRole.Approach, -ApproachOutsideMetres, -half, site.FootY - PortalFloorLocal);
        int hallIn = CavePlacement.SizeX - ApproachOutsideMetres;
        StructureBoxPlan hall = new(1, StructureBoxRole.Hall, hallIn, -half, site.OldGroundY - HallFloorLocal);
        StructureBoxPlan spoil = new(2, StructureBoxRole.Spoil, -ApproachOutsideMetres - CavePlacement.SizeX, -half, site.FootY - SpoilFloorUnderFoot);

        // The passage keeps its cover past the portal: it climbs evenly from the portal's floor to the old ground.
        for (int t = PassageCoverMetres + PassageWidth; t < hallIn; t += 2)
        {
            double floor = site.FootY + (rise * Math.Clamp((t - PassageWidth) / (double)(hallIn - PassageWidth - Cell), 0, 1));
            Vector3Like at = At(site, t, 0);
            if (ground(at.X, at.Z) < floor + PassageHeight + PassageCoverMetres) return null;
        }

        // The hall: as tall as the fill over its footprint allows.
        double lowest = double.PositiveInfinity;
        for (int u = 0; u <= CavePlacement.SizeX; u += GroundStep)
        for (int v = -half; v <= half; v += GroundStep)
        {
            Vector3Like at = At(site, hallIn + u, v);
            lowest = Math.Min(lowest, ground(at.X, at.Z));
        }

        int height = (int)Math.Min(HallMostHeight, Math.Floor(lowest - site.OldGroundY - HallRoofMetres));
        height = Math.Min(height, CavePlacement.SizeY - HallFloorLocal - HallRoofMetres / 2);
        if (height < HallLeastHeight) return null;

        DungeonRandomLike random = new(site.Seed);
        int storeysMost = Math.Clamp((height - 6) / 6, 2, 3);
        List<ExcavatedBuilding> buildings = [];
        bool[,] taken = new bool[Cells, Cells];
        // The arrival lane: from the passage across the hall's near cells, kept as street.
        for (int x = 0; x < ArrivalCells; x++)
        for (int z = (Cells / 2) - 1; z <= Cells / 2; z++)
        {
            taken[x, z] = true;
        }

        int want = random.Range(LeastBuildings, MostBuildings + 1);
        // The half-dug building first: against the hall's far wall, its back cells in the fill.
        int hallReach = (Cells - 1) * Cell;
        for (int i = 0; i < PlacementTries && buildings.Count < want; i++)
        {
            bool halfDug = buildings.Count == 0;
            (int w, int d) = Footprints[random.Range(0, Footprints.Length)];
            int cx = halfDug ? Cells - w : random.Range(ArrivalCells, Cells - w);
            int cz = random.Range(1, Cells - d);
            if (!Free(taken, cx, cz, w, d)) continue;
            int storeys = random.Range(2, storeysMost + 1);
            bool vault = buildings.Count == 1;
            buildings.Add(new ExcavatedBuilding(cx, cz, w, d, storeys, halfDug, vault));
            if (halfDug) hallReach = (cx * Cell) + (w * Cell / 2);
            for (int x = cx - 1; x <= cx + w; x++)
            for (int z = cz - 1; z <= cz + d; z++)
            {
                if (x >= 0 && x < Cells && z >= 0 && z < Cells) taken[x, z] = true;
            }
        }

        if (buildings.Count < LeastBuildings) return null;

        // Pillars of fill on the streets, clear of the buildings and the arrival lane.
        List<FillPillar> pillars = [];
        int pillarsWanted = random.Range(LeastPillars, MostPillars + 1);
        for (int i = 0; i < PlacementTries && pillars.Count < pillarsWanted; i++)
        {
            double r = PillarLeastRadius + (random.Unit() * (PillarMostRadius - PillarLeastRadius));
            double px = (ArrivalCells * Cell) + r + (random.Unit() * (hallReach - (ArrivalCells * Cell) - (2 * r)));
            double pz = Cell + r + (random.Unit() * ((Cells - 2) * Cell - (2 * r)));
            if (buildings.Any(b => px + r > (b.CellX * Cell) - 2 && px - r < ((b.CellX + b.Width) * Cell) + 2
                && pz + r > (b.CellZ * Cell) - 2 && pz - r < ((b.CellZ + b.Depth) * Cell) + 2)) continue;
            if (pillars.Any(p => Math.Sqrt(((p.X - px) * (p.X - px)) + ((p.Z - pz) * (p.Z - pz))) < p.Radius + r + Cell)) continue;
            pillars.Add(new FillPillar(Math.Round(px, 1), Math.Round(pz, 1), Math.Round(r, 1)));
        }

        return ([approach, hall, spoil], new ExcavationPlan(height, hallReach, buildings, pillars));
    }

    private static bool Free(bool[,] taken, int cx, int cz, int w, int d)
    {
        if (cx < 0 || cz < 0 || cx + w > Cells || cz + d > Cells) return false;
        for (int x = cx; x < cx + w; x++)
        for (int z = cz; z < cz + d; z++)
        {
            if (taken[x, z]) return false;
        }

        return true;
    }

    private readonly record struct Vector3Like(double X, double Z);

    private static Vector3Like At(CanyonStructureSite site, double inward, double across) =>
        new(site.OriginX + (site.InX * inward) + (site.Across.X * across), site.OriginZ + (site.InZ * inward) + (site.Across.Z * across));

    /// <summary>A small deterministic draw (splitmix), so the plan needs nothing of the Engine.</summary>
    private sealed class DungeonRandomLike(ulong seed)
    {
        private ulong state = seed;

        private ulong Next()
        {
            state += 0x9E37_79B9_7F4A_7C15UL;
            return CavePlacement.Mix(state);
        }

        internal int Range(int low, int high) => high <= low ? low : low + (int)(Next() % (ulong)(high - low));

        internal double Unit() => (Next() >> 11) * (1.0 / (1UL << 53));
    }
}
