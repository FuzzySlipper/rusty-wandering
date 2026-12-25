namespace CraftSurvive.Game.Modules.WorldGen;

/// <summary>What a ripped-through megastructure was (#11287; Patch's own examples: a mall, a hospital, a campus). Append only.</summary>
internal enum MegastructureKind : byte
{
    /// <summary>A market hall: a long atrium with galleries round it on every storey, small units along them, anchor halls at its end.</summary>
    MarketHall,

    /// <summary>A house of healing: double-loaded corridors, long wards and small rooms, a lightwell court, plant rooms below.</summary>
    HouseOfHealing,

    /// <summary>A college: wings of rooms round enclosed great halls, a gymnasium-scale hall, tiered lecture halls and stack halls.</summary>
    College,

    /// <summary>
    /// A ward house (Patch, 2026-12-02: "something strangely martial (not straightforward base/barracks)"): built to hold
    /// something in or keep something out. A proving court two storeys tall overlooked from a gallery, rings of passages about it
    /// meeting only through offset socket halls (rows of empty fitted recesses), standing niches along the outer ring.
    /// </summary>
    WardHouse,
}

/// <summary>What a space in a megastructure is: it sets how its cells are joined and dressed. Append only.</summary>
internal enum SpaceKind : byte
{
    Room,
    Corridor,
    Gallery,
    Unit,
    Ward,
    SmallRooms,
    Hall,
    Atrium,
    Lightwell,
    Gym,
    Lecture,
    Stacks,
    Plant,
    Landing,
    Vault,
    Court,
    SocketHall,
    Niche,
}

/// <summary>
/// A space of a megastructure (#11287): cells of the structure's lattice (storey, along in, across) joined into one room. Cells of
/// one space on one storey are one floor (their walls between opened); a space over several storeys is one volume (its slabs
/// between opened too), its floor its lowest storey's.
/// </summary>
internal sealed record MegaSpace(int Id, SpaceKind Kind, IReadOnlyList<(int S, int I, int J)> Cells)
{
    /// <summary>Whether it rises through more than one storey (an atrium, a lightwell, a gym, a stack hall).</summary>
    internal bool Tall => Cells.Select(c => c.S).Distinct().Count() > 1;

    internal int Floor => Cells.Min(c => c.S);
}

/// <summary>A doorway between two cells side by side on a storey, the first's face toward the second (0 +i, 1 -i, 2 +j, 3 -j).</summary>
internal readonly record struct MegaDoor(int S, int I, int J, int Face);

/// <summary>A stair from storey <paramref name="S"/> to the next, standing in a cell, its lower end at (<paramref name="FromI"/>, <paramref name="FromJ"/>) and upper at (<paramref name="ToI"/>, <paramref name="ToJ"/>).</summary>
internal readonly record struct MegaStair(int S, int I, int J, int FromI, int FromJ, int ToI, int ToJ);

/// <summary>What became of part of a megastructure (#11287's collapse). Append only.</summary>
internal enum MegaDamageKind : byte
{
    /// <summary>The fill came through an outer wall: a slope of earth across part of a room.</summary>
    EarthTongue,

    /// <summary>A storey's ceiling came down onto it: rubble on its floor and a sagging ceiling, a stooping gap between.</summary>
    Pancaked,

    /// <summary>A passage closed by the fill, forcing the way round.</summary>
    Choke,

    /// <summary>A tall space's roof gave way: a cone of fill and slabs on its floor under the hole.</summary>
    FallenRoof,
}

/// <summary>One damage: its kind and the cells it takes; for an earth tongue, the outer face it came through.</summary>
internal sealed record MegaDamage(MegaDamageKind Kind, IReadOnlyList<(int S, int I, int J)> Cells, int Face = -1);

/// <summary>
/// A ripped-through megastructure's plan (#11287; design proposal on board thread den-01M8TAX5V9E0EWK14H9MJ618KK): one large
/// Ancient building buried whole, on a lattice of the ruin kit's 8 m cells and 6 m storeys spanning its boxes (<see cref="CellsIn"/>
/// along the frame's +x, <see cref="CellsAcross"/> across), its spaces, doorways and stairs, its vault, what collapsed, and where
/// the canyon tore it open.
/// </summary>
/// <param name="GroundStorey">The storey on the old ground; those under it are its basements.</param>
/// <param name="FrontIn">The lattice's first cell row starts this far in from the wall's foot (negative: out in the canyon's air).</param>
/// <param name="Bridges">Market hall: bridges across the atrium, as (storey, row along in).</param>
/// <param name="TornSillY">The lowest storey the canyon opens over its floor on the gate's line: its walked floor, world metres.</param>
/// <param name="TornFaceIn">Where the wall stands at that storey's floor on the gate's line, metres in from the wall's foot.</param>
/// <param name="Entry">The cell the torn way in opens into, on the lowest storey the canyon opens over its floor.</param>
/// <param name="Ragged">Cells whose front the canyon took: built and open to the canyon, but no way of the building runs through them.</param>
/// <param name="AcrossStart">The lattice's first cell column starts this far across the frame (its middle need not be the gate's line).</param>
internal sealed record MegastructurePlan(MegastructureKind Kind, int CellsIn, int CellsAcross, int Storeys, int GroundStorey, int FrontIn,
    IReadOnlyList<MegaSpace> Spaces, IReadOnlyList<MegaDoor> Doors, IReadOnlyList<MegaStair> Stairs, (int S, int I, int J, int Face) VaultCell,
    IReadOnlyList<MegaDamage> Damage, IReadOnlyList<(int S, int I)> Bridges, int TornSillY = 0, double TornFaceIn = 0, int AcrossStart = 0,
    (int S, int I, int J) Entry = default, IReadOnlySet<(int S, int I, int J)>? Ragged = null)
{
    /// <summary>The share of the building's cells some damage took.</summary>
    internal double DamagedShare => Spaces.Sum(s => s.Cells.Count) == 0 ? 0
        : Damage.SelectMany(d => d.Cells).Distinct().Count() / (double)Spaces.Sum(s => s.Cells.Count);
}

/// <summary>Lays out a megastructure at a site (#11287). Pure and Engine-free; deterministic per site.</summary>
internal static class Megastructures
{
    /// <summary>How many kinds a megastructure is one of: they take turns, city by city and slot by slot.</summary>
    private const int Kinds = 4;

    /// <summary>A lattice cell's width and a storey's height, metres (the ruin kit's).</summary>
    internal const int Cell = 8, Storey = 6;

    /// <summary>Cells across a box.</summary>
    internal const int BoxCells = CavePlacement.SizeX / Cell;

    /// <summary>The building's basements under the old ground at least; it has undercrofts down to the canyon's floor.</summary>
    internal const int BasementStoreys = 2;

    /// <summary>The most storeys a building's boxes hold (a box is 64 m tall).</summary>
    internal const int MostStoreys = (CavePlacement.SizeY - 4) / Storey;

    /// <summary>Storeys above the old ground: as many as the fill over it allows, between these.</summary>
    internal const int LeastUpper = 2, MostUpper = 4;

    /// <summary>The fill kept over the building's roof.</summary>
    internal const int RoofCoverMetres = 6;

    /// <summary>The lattice's first row starts this far out in the canyon's air before the wall's foot (the canyon took the rest).</summary>
    internal const int FrontOutsideMetres = 8;

    /// <summary>A building is this many boxes deep along in, and this many across, at most (2 to 4 boxes in all).</summary>
    /// <summary>The ground behind the wall is read on this grid, past this far in (the torn front apart).</summary>
    private const int GroundStep = 8, BehindWallMetres = 40;

    /// <summary>A cell is ragged when the wall stands less than this far behind its front edge (or its neighbours' across).</summary>
    private const int RaggedMargin = 2;

    /// <summary>The share of the building's cells collapse may touch, about.</summary>
    internal const double DamageShare = 0.25;

    /// <summary>
    /// The megastructure's boxes and plan at a site, or null where it does not fit: its torn storeys out of the talus's reach, or
    /// too little fill over it for two storeys above the old ground.
    /// </summary>
    /// <param name="slot">Which of its city's structures it would be: the kinds take turns over cities and slots, so a world holds each.</param>
    internal static (IReadOnlyList<StructureBoxPlan> Boxes, MegastructurePlan Plan)? Lay(CanyonStructureSite site, Func<double, double, double> ground, int slot = 0)
    {
        // Undercrofts down to the canyon's floor: the canyon cut the building to its lowest storeys, so its lowest torn storey
        // stands on the floor and the cut shows it whole, storey over storey.
        if (site.Rise < 0) return null;
        int basements = Math.Max(BasementStoreys, (int)Math.Ceiling(site.Rise / (double)Storey));
        if (basements + LeastUpper > MostStoreys) return null;
        Rng random = new(site.Seed);
        MegastructureKind kind = (MegastructureKind)(((site.City * CanyonStructures.MostPerCity) + slot) % Kinds);

        // The largest footprint the fill holds two storeys over the old ground in, its middle on the gate's line or half a box
        // to either side (a ruin city's other canyons cut the ground about most gates).
        foreach ((int boxesIn, int boxesAcross) in Footprints)
        {
            int cellsIn = boxesIn * BoxCells, cellsAcross = boxesAcross * BoxCells;
            int width = cellsAcross * Cell;
            foreach (int quarters in Shifts)
            {
                int acrossStart = (-width / 2) + (quarters * width / 4);
                double lowest = double.PositiveInfinity;
                for (int u = BehindWallMetres; u <= cellsIn * Cell - FrontOutsideMetres; u += GroundStep)
                for (int v = acrossStart; v <= acrossStart + width; v += GroundStep)
                {
                    System.Numerics.Vector3 at = site.ToWorld(u, 0, v);
                    lowest = Math.Min(lowest, ground(at.X, at.Z));
                }

                int upper = (int)Math.Floor((lowest - site.OldGroundY - RoofCoverMetres) / Storey);
                if (upper < LeastUpper) continue;
                upper = Math.Min(Math.Min(upper, MostUpper), MostStoreys - basements);
                if (Laid(site, ground, random, kind, basements, upper, boxesIn, boxesAcross, acrossStart) is { } laid) return laid;
            }
        }

        return null;
    }

    /// <summary>
    /// The footprints tried, largest first (boxes along in, boxes across), and the shifts of their middle across the gate's line,
    /// in quarters of their width (the gate's line stays a quarter in from either side).
    /// </summary>
    private static readonly (int In, int Across)[] Footprints = [(2, 2), (2, 1), (1, 2), (1, 1)];
    private static readonly int[] Shifts = [0, -1, 1];

    private static (IReadOnlyList<StructureBoxPlan> Boxes, MegastructurePlan Plan)? Laid(CanyonStructureSite site, Func<double, double, double> ground, Rng random,
        MegastructureKind kind, int basements, int upper, int boxesIn, int boxesAcross, int acrossStart)
    {
        int cellsIn = boxesIn * BoxCells, cellsAcross = boxesAcross * BoxCells;
        int storeys = basements + upper;
        int baseY = site.OldGroundY - (basements * Storey) - (1 + 1);
        List<StructureBoxPlan> boxes = [];
        for (int bi = 0; bi < boxesIn; bi++)
        for (int bj = 0; bj < boxesAcross; bj++)
        {
            boxes.Add(new StructureBoxPlan(boxes.Count, StructureBoxRole.Building, -FrontOutsideMetres + (bi * CavePlacement.SizeX), acrossStart + (bj * CavePlacement.SizeZ), baseY));
        }

        // Where the wall stands at each storey's floor in each column of cells across: the canyon took the cells in front of it.
        int sizeX = cellsIn * Cell;
        int[,] faceAt = new int[storeys, cellsAcross];
        float[,] profile = new float[cellsAcross, sizeX];
        for (int j = 0; j < cellsAcross; j++)
        {
            for (int x = 0; x < sizeX; x++)
            {
                System.Numerics.Vector3 at = site.ToWorld(-FrontOutsideMetres + x + 0.5, 0, acrossStart + (j * Cell) + (Cell / 2.0));
                profile[j, x] = (float)ground(at.X, at.Z);
            }

            for (int st = 0; st < storeys; st++)
            {
                int walked = baseY + 2 + (st * Storey);
                faceAt[st, j] = sizeX;
                for (int x = 0; x < sizeX; x++)
                {
                    if (profile[j, x] > walked + 0.5f) { faceAt[st, j] = x; break; }
                }
            }
        }

        // Torn: the canyon took the cell's middle, so it is not built. Ragged: it took the cell's front, the rest stands open to
        // the canyon; built, but the building's ways never run through it (its floor may be gone at its doorways).
        bool[,,] torn = new bool[storeys, cellsIn, cellsAcross], ragged = new bool[storeys, cellsIn, cellsAcross];
        for (int st = 0; st < storeys; st++)
        for (int i = 0; i < cellsIn; i++)
        for (int j = 0; j < cellsAcross; j++)
        {
            torn[st, i, j] = (i * Cell) + (Cell / 2) < faceAt[st, j];
            ragged[st, i, j] = !torn[st, i, j] && (i * Cell) - RaggedMargin < Math.Max(faceAt[st, Math.Max(0, j - 1)], Math.Max(faceAt[st, j], faceAt[st, Math.Min(cellsAcross - 1, j + 1)]));
        }

        // The way in: on the lowest storey whose floor stands over the wall's foot, the column of cells nearest the gate's line
        // whose face stands over the canyon's floor (a drop in front of it), at its first cell standing.
        int sillStorey = Math.Max(0, (int)Math.Ceiling((site.FootY + 1 - (baseY + 2)) / (double)Storey));
        int gateJ = Math.Clamp(-acrossStart / Cell, 0, cellsAcross - 1);
        (int S, int I, int J)? entry = null;
        for (int st = sillStorey; st < storeys && entry is null; st++)
        {
            int walked = baseY + 2 + (st * Storey);
            foreach (int j in Enumerable.Range(0, cellsAcross).OrderBy(j => Math.Abs(j - gateJ)))
            {
                int face = faceAt[st, j];
                if (face <= 2 || face >= sizeX - Cell || profile[j, face - 2] > walked - 1) continue;
                // The first cell whole behind the face (not ragged).
                int first = Enumerable.Range(0, cellsIn).FirstOrDefault(i => !torn[st, i, j] && !ragged[st, i, j], cellsIn);
                entry = (st, first, j);
                break;
            }
        }

        if (entry is not (int es, int ei, int ej) || ei >= cellsIn) return null;
        int sillY = baseY + 2 + (es * Storey);
        double faceIn = faceAt[es, ej] - FrontOutsideMetres;

        Grammar grammar = new(kind, cellsIn, cellsAcross, storeys, basements, random, torn, ragged, (es, ei, ej));
        grammar.Lay();
        HashSet<(int S, int I, int J)> raggedCells = [];
        for (int st = 0; st < storeys; st++)
        for (int i = 0; i < cellsIn; i++)
        for (int j = 0; j < cellsAcross; j++)
        {
            if (ragged[st, i, j]) raggedCells.Add((st, i, j));
        }

        return (boxes, grammar.Finish(-FrontOutsideMetres) with
        {
            TornSillY = sillY, TornFaceIn = faceIn, AcrossStart = acrossStart, Entry = (es, ei, ej), Ragged = raggedCells,
        });
    }

    /// <summary>The cells of a building's lattice and what each belongs to, as its kind's grammar lays it out.</summary>
    private sealed class Grammar(MegastructureKind kind, int cellsIn, int cellsAcross, int storeys, int groundStorey, Rng random, bool[,,] torn,
        bool[,,] ragged, (int S, int I, int J) entry)
    {
        private readonly int[,,] owner = Filled(storeys, cellsIn, cellsAcross, torn);
        private readonly List<(SpaceKind Kind, List<(int S, int I, int J)> Cells)> spaces = [];
        private readonly HashSet<MegaDoor> doors = [];
        private readonly List<MegaStair> stairs = [];
        private readonly List<(int S, int I)> bridges = [];
        private readonly List<MegaDamage> damage = [];
        private (int S, int I, int J, int Face) vault;
        private int Jc => cellsAcross / 2;

        /// <summary>Every cell free (-1), but those the canyon took (-3).</summary>
        private static int[,,] Filled(int s, int i, int j, bool[,,] torn)
        {
            int[,,] grid = new int[s, i, j];
            for (int a = 0; a < s; a++)
            for (int b = 0; b < i; b++)
            for (int c = 0; c < j; c++)
            {
                grid[a, b, c] = torn[a, b, c] ? -3 : -1;
            }

            return grid;
        }

        private bool In(int s, int i, int j) => s >= 0 && s < storeys && i >= 0 && i < cellsIn && j >= 0 && j < cellsAcross;

        private bool Free(int s, int i, int j) => In(s, i, j) && owner[s, i, j] == -1;

        private bool Ragged(int s, int i, int j) => In(s, i, j) && ragged[s, i, j];

        /// <summary>A new space of the free cells in a box of the lattice (storeys and cells inclusive); its id, or -1 with none free.</summary>
        private int Space(SpaceKind kind, int s0, int s1, int i0, int i1, int j0, int j1)
        {
            List<(int S, int I, int J)> cells = [];
            for (int s = s0; s <= s1; s++)
            for (int i = i0; i <= i1; i++)
            for (int j = j0; j <= j1; j++)
            {
                if (Free(s, i, j)) cells.Add((s, i, j));
            }

            if (cells.Count == 0) return -1;
            int id = spaces.Count;
            spaces.Add((kind, cells));
            foreach ((int s, int i, int j) in cells) owner[s, i, j] = id;
            return id;
        }

        internal void Lay()
        {
            Cores();
            switch (kind)
            {
                case MegastructureKind.MarketHall: MarketHall(); break;
                case MegastructureKind.HouseOfHealing: HouseOfHealing(); break;
                case MegastructureKind.WardHouse: WardHouse(); break;
                default: College(); break;
            }

            Basements();
            // Whatever is left: rooms, two cells where they pair, single cells else.
            for (int s = 0; s < storeys; s++)
            for (int i = 0; i < cellsIn; i++)
            for (int j = 0; j < cellsAcross; j++)
            {
                if (!Free(s, i, j)) continue;
                bool pair = random.Unit() < 0.5 && Free(s, i, j + 1);
                Space(SpaceKind.Room, s, s, i, i, j, pair ? j + 1 : j);
            }

            Split();
            Vault();
            Connect();
            Collapse();
        }

        /// <summary>
        /// Splits every space broken in pieces (a stair core laid across a gallery's run, say) into one space a piece: cells side by
        /// side on a storey, or one over another in a tall space, are one piece.
        /// </summary>
        private void Split()
        {
            int count = spaces.Count;
            for (int id = 0; id < count; id++)
            {
                HashSet<(int S, int I, int J)> cells = [.. spaces[id].Cells];
                List<List<(int S, int I, int J)>> pieces = [];
                HashSet<(int S, int I, int J)> seen = [];
                foreach (var start in spaces[id].Cells)
                {
                    if (!seen.Add(start)) continue;
                    List<(int S, int I, int J)> piece = [start];
                    Queue<(int S, int I, int J)> open = new([start]);
                    while (open.Count > 0)
                    {
                        var c = open.Dequeue();
                        foreach (var n in new[] { (c.S, c.I + 1, c.J), (c.S, c.I - 1, c.J), (c.S, c.I, c.J + 1), (c.S, c.I, c.J - 1), (c.S + 1, c.I, c.J), (c.S - 1, c.I, c.J) })
                        {
                            if (cells.Contains(n) && seen.Add(n)) { piece.Add(n); open.Enqueue(n); }
                        }
                    }

                    pieces.Add(piece);
                }

                if (pieces.Count < 2) continue;
                spaces[id] = (spaces[id].Kind, pieces[0]);
                for (int p = 1; p < pieces.Count; p++)
                {
                    int next = spaces.Count;
                    spaces.Add((spaces[id].Kind, pieces[p]));
                    foreach ((int s, int i, int j) in pieces[p]) owner[s, i, j] = next;
                }
            }
        }

        /// <summary>
        /// A stair core in each box: two cells side by side, each holding the flight of every other storey change, with a landing
        /// either side shared by both flights on every storey, so the core climbs the whole building.
        /// </summary>
        private void Cores()
        {
            for (int bi = 0; bi < cellsIn / BoxCells; bi++)
            for (int bj = 0; bj < cellsAcross / BoxCells; bj++)
            {
                // At the box's back corner on the side away from the building's middle, clear of the atrium and corridors.
                int i0 = (bi * BoxCells) + BoxCells - 3, j0 = bj * BoxCells == 0 && cellsAcross > BoxCells ? 1 : (bj * BoxCells) + BoxCells - 4;
                if (cellsAcross == BoxCells) j0 = 1;
                bool clear = true;
                for (int s = 0; s < storeys; s++)
                for (int i = i0; i <= i0 + 1; i++)
                for (int j = j0; j <= j0 + 2; j++)
                {
                    clear &= Free(s, i, j);
                }

                if (!clear) continue;
                for (int s = 0; s < storeys; s++)
                {
                    Space(SpaceKind.Landing, s, s, i0, i0 + 1, j0, j0);
                    Space(SpaceKind.Landing, s, s, i0, i0 + 1, j0 + 2, j0 + 2);
                }

                for (int s = 0; s < storeys - 1; s++)
                {
                    // Even changes in the first column, rising +j; odd in the second, rising -j.
                    int i = s % 2 == 0 ? i0 : i0 + 1;
                    (int fromJ, int toJ) = s % 2 == 0 ? (j0, j0 + 2) : (j0 + 2, j0);
                    stairs.Add(new MegaStair(s, i, j0 + 1, i, fromJ, i, toJ));
                    owner[s, i, j0 + 1] = owner[s + 1, i, j0 + 1] = -2;
                }

                // A storey's middle cells no flight takes are store rooms off the landings.
                for (int s = 0; s < storeys; s++)
                for (int i = i0; i <= i0 + 1; i++)
                {
                    if (Free(s, i, j0 + 1)) Space(SpaceKind.Room, s, s, i, i, j0 + 1, j0 + 1);
                }
            }
        }

        /// <summary>A market hall: the atrium spine, galleries, bridges, units and service corridors, anchor halls at the back.</summary>
        private void MarketHall()
        {
            int last = cellsIn - 1, anchorFrom = cellsIn - 4;
            int a0 = Jc - 2, a1 = Jc + 1;
            Space(SpaceKind.Atrium, groundStorey, storeys - 1, 1, anchorFrom - 1, a0, a1);
            for (int s = groundStorey; s < storeys; s++)
            {
                Space(SpaceKind.Gallery, s, s, 1, anchorFrom - 1, a0 - 1, a0 - 1);
                Space(SpaceKind.Gallery, s, s, 1, anchorFrom - 1, a1 + 1, a1 + 1);
                // Units: one or two cells along, two deep, each opening on its gallery.
                foreach ((int u0, int u1, int face) in new[] { (a0 - 3, a0 - 2, 2), (a1 + 2, a1 + 3, 3) })
                {
                    for (int i = 1; i < anchorFrom;)
                    {
                        int length = random.Unit() < 0.5 ? 2 : 1;
                        int id = Space(SpaceKind.Unit, s, s, i, Math.Min(anchorFrom - 1, i + length - 1), u0, u1);
                        if (id >= 0) doors.Add(new MegaDoor(s, i, face == 2 ? u1 : u0, face));
                        i += length;
                    }
                }

                Space(SpaceKind.Corridor, s, s, 1, anchorFrom - 1, a0 - 4, a0 - 4);
                Space(SpaceKind.Corridor, s, s, 1, anchorFrom - 1, a1 + 4, a1 + 4);
            }

            // Bridges across the atrium on the upper storeys, one a box.
            for (int s = groundStorey + 1; s < storeys; s++)
            for (int i = BoxCells / 2; i < anchorFrom; i += BoxCells)
            {
                bridges.Add((s, i));
            }

            // Anchor halls at the back: two storeys tall across the building's middle.
            Space(SpaceKind.Hall, groundStorey, Math.Min(storeys - 1, groundStorey + 1), anchorFrom, last - 1, a0 - 2, a1 + 2);
        }

        /// <summary>A house of healing: corridors along and across, wards and small rooms off them, a lightwell court a box.</summary>
        private void HouseOfHealing()
        {
            for (int bi = 0; bi < cellsIn / BoxCells; bi++)
            {
                int i0 = bi * BoxCells;
                // The lightwell: two by two through every storey above the basements, open at its floor on the ground storey.
                Space(SpaceKind.Lightwell, groundStorey, storeys - 1, i0 + 4, i0 + 5, Jc + 2, Jc + 3);
            }

            for (int s = groundStorey; s < storeys; s++)
            {
                Space(SpaceKind.Corridor, s, s, 0, cellsIn - 1, Jc, Jc);
                for (int i = BoxCells / 2; i < cellsIn; i += BoxCells) Space(SpaceKind.Corridor, s, s, i, i, 0, cellsAcross - 1);
                // Wards: three cells along each side of the corridor; small rooms where a ward will not fit.
                foreach (int j in new[] { Jc - 1, Jc + 1 })
                {
                    for (int i = 0; i < cellsIn;)
                    {
                        if (!Free(s, i, j)) { i++; continue; }
                        int run = 0;
                        while (run < 3 && Free(s, i + run, j)) run++;
                        SpaceKind k = run == 3 ? SpaceKind.Ward : SpaceKind.SmallRooms;
                        int id = Space(k, s, s, i, i + run - 1, j, j);
                        if (id >= 0) doors.Add(new MegaDoor(s, i + (run / 2), j, j < Jc ? 2 : 3));
                        i += run;
                    }
                }

                // Small rooms in pairs further out, each its own, off the cross corridors where they meet them.
                for (int i = 0; i < cellsIn; i++)
                for (int j = 0; j < cellsAcross; j++)
                {
                    if (Free(s, i, j) && (j == Jc - 2 || j == Jc + 2 || j == Jc - 3 || j == Jc + 4)) Space(SpaceKind.SmallRooms, s, s, i, i, j, j);
                }
            }
        }

        /// <summary>
        /// A ward house: per box a proving court two storeys tall, an inner ring about it (its upper storey the watchers' gallery
        /// over the court), a socket hall either end, an outer ring and standing niches along the building's sides. The rings meet
        /// only through the socket halls, each by doorways at opposite corners, so the way to the court is a chicane.
        /// </summary>
        private void WardHouse()
        {
            int top = Math.Min(storeys - 1, groundStorey + 1);
            for (int bi = 0; bi < cellsIn / BoxCells; bi++)
            {
                int i0 = bi * BoxCells;
                Space(SpaceKind.Court, groundStorey, top, i0 + 4, i0 + 7, Jc - 2, Jc + 1);
                for (int s = groundStorey; s < storeys; s++)
                {
                    Space(SpaceKind.Corridor, s, s, i0 + 3, i0 + 8, Jc - 3, Jc + 2);
                    int near = Space(SpaceKind.SocketHall, s, s, i0 + 1, i0 + 2, Jc - 3, Jc + 2);
                    int far = Space(SpaceKind.SocketHall, s, s, i0 + 9, i0 + 10, Jc - 3, Jc + 2);
                    // Into each socket hall from one ring at one corner, out to the other ring at the opposite corner.
                    if (near >= 0)
                    {
                        doors.Add(new MegaDoor(s, i0 + 2, Jc + 2, 0));
                        doors.Add(new MegaDoor(s, i0 + 1, Jc - 3, 1));
                    }

                    if (far >= 0)
                    {
                        doors.Add(new MegaDoor(s, i0 + 9, Jc - 3, 1));
                        doors.Add(new MegaDoor(s, i0 + 10, Jc + 2, 0));
                    }

                    // The outer ring: the box's first and last rows and a column either side of the socket halls.
                    Space(SpaceKind.Corridor, s, s, i0, i0, Jc - 4, Jc + 3);
                    Space(SpaceKind.Corridor, s, s, i0 + 11, i0 + 11, Jc - 4, Jc + 3);
                    Space(SpaceKind.Corridor, s, s, i0, i0 + 11, Jc - 4, Jc - 4);
                    Space(SpaceKind.Corridor, s, s, i0, i0 + 11, Jc + 3, Jc + 3);
                    // Standing niches facing the outer ring from outside it.
                    for (int i = i0 + 1; i < i0 + 11; i++)
                    {
                        if (Space(SpaceKind.Niche, s, s, i, i, Jc - 5, Jc - 5) >= 0) doors.Add(new MegaDoor(s, i, Jc - 5, 2));
                        if (Space(SpaceKind.Niche, s, s, i, i, Jc + 4, Jc + 4) >= 0) doors.Add(new MegaDoor(s, i, Jc + 4, 3));
                    }
                }
            }
        }

        /// <summary>A college: per box a great hall two storeys tall in a ring corridor; a gym in one; lecture and stack halls.</summary>
        private void College()
        {
            int boxesIn = cellsIn / BoxCells;
            int gymBox = random.Range(0, boxesIn);
            for (int bi = 0; bi < boxesIn; bi++)
            {
                int i0 = bi * BoxCells;
                int top = Math.Min(storeys - 1, groundStorey + 1);
                if (bi == gymBox)
                {
                    Space(SpaceKind.Gym, groundStorey, top, i0 + 3, i0 + 7, Jc - 1, Jc + 1);
                }
                else
                {
                    Space(SpaceKind.Hall, groundStorey, top, i0 + 3, i0 + 6, Jc - 2, Jc + 1);
                }

                // The ring corridor about it on every storey above the basements.
                for (int s = groundStorey; s < storeys; s++)
                {
                    Space(SpaceKind.Corridor, s, s, i0 + 2, i0 + 8, Jc - 3, Jc + 2);
                }

                // A lecture hall and a stack hall off the ring, on the ground storey and the one over it.
                Space(SpaceKind.Lecture, groundStorey, groundStorey, i0 + 0, i0 + 1, Jc - 2, Jc);
                Space(SpaceKind.Stacks, groundStorey, top, i0 + 9, i0 + 10, Jc - 2, Jc + 1);
            }

            // The wings' corridors along the building on every storey, out from the rings.
            for (int s = groundStorey; s < storeys; s++)
            {
                Space(SpaceKind.Corridor, s, s, 0, cellsIn - 1, Jc - 4, Jc - 4);
                Space(SpaceKind.Corridor, s, s, 0, cellsIn - 1, Jc + 3, Jc + 3);
            }
        }

        /// <summary>The basements: a corridor along and across each box, plant halls with their basins, store rooms.</summary>
        private void Basements()
        {
            for (int s = 0; s < groundStorey; s++)
            {
                Space(SpaceKind.Corridor, s, s, 0, cellsIn - 1, Jc, Jc);
                for (int i = BoxCells / 2; i < cellsIn; i += BoxCells) Space(SpaceKind.Corridor, s, s, i, i, 0, cellsAcross - 1);
                for (int bi = 0; bi < cellsIn / BoxCells; bi++)
                {
                    int i0 = bi * BoxCells;
                    Space(SpaceKind.Plant, s, s, i0 + 1, i0 + 4, Jc + 1, Jc + 3);
                    Space(SpaceKind.Plant, s, s, i0 + 7, i0 + 9, Jc - 3, Jc - 1);
                }
            }
        }

        /// <summary>The vault: a single cell off a corridor on the ground storey of the deepest box, its door toward it.</summary>
        private void Vault()
        {
            for (int i = cellsIn - 1; i >= cellsIn - BoxCells; i--)
            for (int j = 0; j < cellsAcross; j++)
            {
                int id = owner[groundStorey, i, j];
                if (id < 0 || spaces[id].Kind != SpaceKind.Room || spaces[id].Cells.Count != 1) continue;
                foreach ((int face, int di, int dj) in new[] { (0, 1, 0), (1, -1, 0), (2, 0, 1), (3, 0, -1) })
                {
                    if (!In(groundStorey, i + di, j + dj)) continue;
                    int next = owner[groundStorey, i + di, j + dj];
                    if (next >= 0 && spaces[next].Kind is SpaceKind.Corridor or SpaceKind.Gallery)
                    {
                        spaces[id] = (SpaceKind.Vault, spaces[id].Cells);
                        vault = (groundStorey, i, j, face);
                        doors.Add(new MegaDoor(groundStorey, i, j, face));
                        return;
                    }
                }
            }
        }

        private static readonly (int Face, int DI, int DJ)[] Faces = [(0, 1, 0), (1, -1, 0), (2, 0, 1), (3, 0, -1)];

        /// <summary>
        /// Joins every space to the building from its way in (where the canyon tore it open): a space with no way in gets a doorway to a
        /// neighbouring space already reached, corridors and galleries first, until every space is reached or none can be.
        /// </summary>
        private void Connect()
        {
            bool changed = true;
            while (changed)
            {
                changed = false;
                HashSet<int> reached = Reached(null);
                for (int id = 0; id < spaces.Count; id++)
                {
                    if (reached.Contains(id) || spaces[id].Kind == SpaceKind.Vault) continue;
                    MegaDoor? best = null;
                    int bestRank = int.MaxValue;
                    foreach ((int s, int i, int j) in spaces[id].Cells)
                    {
                        // A tall space opens from its floor only.
                        if (s != spaces[id].Cells.Min(c => c.S)) continue;
                        if (Ragged(s, i, j)) continue;
                        foreach ((int face, int di, int dj) in Faces)
                        {
                            if (!In(s, i + di, j + dj) || Ragged(s, i + di, j + dj)) continue;
                            int next = owner[s, i + di, j + dj];
                            if (next < 0 || next == id || !reached.Contains(next) || spaces[next].Kind == SpaceKind.Vault) continue;
                            if (spaces[next].Cells.Min(c => c.S) != s && spaces[next].Kind is not (SpaceKind.Corridor or SpaceKind.Gallery or SpaceKind.Landing or SpaceKind.Room)) continue;
                            int rank = spaces[next].Kind is SpaceKind.Corridor or SpaceKind.Gallery ? 0 : spaces[next].Kind == SpaceKind.Landing ? 1 : 2;
                            if (rank < bestRank) { bestRank = rank; best = new MegaDoor(s, i, j, face); }
                        }
                    }

                    if (best is MegaDoor door)
                    {
                        doors.Add(door);
                        changed = true;
                        break;
                    }
                }
            }
        }

        /// <summary>
        /// The spaces reached from the way in's space (where the canyon tears the building open) through the
        /// doorways and stairs, a cell left out (a choke being tried) counting as closed.
        /// </summary>
        private HashSet<int> Reached(HashSet<(int S, int I, int J)>? closed)
        {
            HashSet<int> reached = [];
            Queue<int> open = new();
            if (In(entry.S, entry.I, entry.J) && owner[entry.S, entry.I, entry.J] is int first && first >= 0 && reached.Add(first)) open.Enqueue(first);

            Dictionary<int, List<int>> links = [];
            void Link(int a, int b)
            {
                if (a < 0 || b < 0) return;
                (links.TryGetValue(a, out List<int>? la) ? la : links[a] = []).Add(b);
                (links.TryGetValue(b, out List<int>? lb) ? lb : links[b] = []).Add(a);
            }

            foreach (MegaDoor d in doors)
            {
                (int _, int di, int dj) = Faces[d.Face];
                if (closed is not null && (closed.Contains((d.S, d.I, d.J)) || closed.Contains((d.S, d.I + di, d.J + dj)))) continue;
                if (Ragged(d.S, d.I, d.J) || Ragged(d.S, d.I + di, d.J + dj)) continue;
                if (In(d.S, d.I + di, d.J + dj)) Link(owner[d.S, d.I, d.J], owner[d.S, d.I + di, d.J + dj]);
            }

            foreach (MegaStair st in stairs)
            {
                if (!Ragged(st.S, st.FromI, st.FromJ) && !Ragged(st.S + 1, st.ToI, st.ToJ)) Link(owner[st.S, st.FromI, st.FromJ], owner[st.S + 1, st.ToI, st.ToJ]);
            }
            while (open.Count > 0)
            {
                int id = open.Dequeue();
                if (!links.TryGetValue(id, out List<int>? next)) continue;
                foreach (int n in next)
                {
                    if (reached.Add(n)) open.Enqueue(n);
                }
            }

            return reached;
        }

        /// <summary>
        /// About a quarter of the building damaged: earth tongues through its outer walls, pancaked ceilings, chokes where the way
        /// can go round (each checked against the reach), and a fallen roof in each tall space's share.
        /// </summary>
        private void Collapse()
        {
            int total = spaces.Sum(s => s.Cells.Count);
            int budget = (int)(total * DamageShare);
            HashSet<(int S, int I, int J)> taken = [];
            HashSet<int> before = Reached(null);
            int tries = 0;
            while (taken.Count < budget && tries++ < 400)
            {
                double draw = random.Unit();
                if (draw < 0.4)
                {
                    // An earth tongue: a cell on an outer wall (not the torn front) and its neighbour in from it.
                    int s = random.Range(0, storeys);
                    int side = random.Range(0, 3);
                    (int i, int j, int face) = side switch
                    {
                        0 => (cellsIn - 1, random.Range(0, cellsAcross), 0),
                        1 => (random.Range(1, cellsIn), 0, 3),
                        _ => (random.Range(1, cellsIn), cellsAcross - 1, 2),
                    };
                    if (owner[s, i, j] < 0 || taken.Contains((s, i, j)) || Kept(owner[s, i, j])) continue;
                    damage.Add(new MegaDamage(MegaDamageKind.EarthTongue, [(s, i, j)], face));
                    taken.Add((s, i, j));
                }
                else if (draw < 0.75)
                {
                    // A pancaked ceiling over a few cells of one storey above the lowest.
                    int s = random.Range(1, storeys);
                    int i = random.Range(1, cellsIn - 2), j = random.Range(0, cellsAcross - 2);
                    List<(int S, int I, int J)> cells = [];
                    for (int di = 0; di < 2; di++)
                    for (int dj = 0; dj < 2; dj++)
                    {
                        int id = owner[s, i + di, j + dj];
                        if (id >= 0 && !Kept(id) && !Tall(id) && !taken.Contains((s, i + di, j + dj))) cells.Add((s, i + di, j + dj));
                    }

                    if (cells.Count == 0) continue;
                    damage.Add(new MegaDamage(MegaDamageKind.Pancaked, cells));
                    foreach (var c in cells) taken.Add(c);
                }
                else if (draw < 0.95)
                {
                    // A choke: a corridor cell closed, where everything is still reached without it.
                    int s = random.Range(0, storeys), i = random.Range(1, cellsIn), j = random.Range(0, cellsAcross);
                    int id = owner[s, i, j];
                    if (id < 0 || spaces[id].Kind is not (SpaceKind.Corridor or SpaceKind.Gallery) || taken.Contains((s, i, j))) continue;
                    if (doors.Any(d => d.S == s && d.I == i && d.J == j) || doors.Any(d => d.S == s && d.I + Faces[d.Face].DI == i && d.J + Faces[d.Face].DJ == j)) continue;
                    if (stairs.Any(st => (st.S == s && st.FromI == i && st.FromJ == j) || (st.S + 1 == s && st.ToI == i && st.ToJ == j))) continue;
                    // The corridor split by the choke must still be one: each part reached from the front.
                    if (!SplitStillReached(s, i, j, before)) continue;
                    damage.Add(new MegaDamage(MegaDamageKind.Choke, [(s, i, j)]));
                    taken.Add((s, i, j));
                }
                else
                {
                    // A fallen roof in a tall space: its top storey's middle cells.
                    List<int> tall = [.. Enumerable.Range(0, spaces.Count).Where(Tall)];
                    if (tall.Count == 0) continue;
                    int id = tall[random.Range(0, tall.Count)];
                    int top = spaces[id].Cells.Max(c => c.S);
                    List<(int S, int I, int J)> roof = [.. spaces[id].Cells.Where(c => c.S == top)];
                    (int S, int I, int J) middle = roof[roof.Count / 2];
                    if (damage.Any(d => d.Kind == MegaDamageKind.FallenRoof && d.Cells.Contains(middle))) continue;
                    damage.Add(new MegaDamage(MegaDamageKind.FallenRoof, [middle]));
                    taken.Add(middle);
                }
            }
        }

        /// <summary>Spaces collapse never takes: the vault (the cache's room) and the stairs' landings (the way between storeys).</summary>
        private bool Kept(int id) => spaces[id].Kind is SpaceKind.Vault or SpaceKind.Landing;

        private bool Tall(int id) => spaces[id].Cells.Select(c => c.S).Distinct().Count() > 1;

        /// <summary>
        /// Whether a corridor cell can be closed: the cells of its corridor on either side of it each still reach the rest. A
        /// corridor is one space, so the check splits it at the cell: each part must touch another reached space by a doorway,
        /// a stair or a landing on its own.
        /// </summary>
        private bool SplitStillReached(int s, int i, int j, HashSet<int> before)
        {
            int id = owner[s, i, j];
            List<(int S, int I, int J)> rest = [.. spaces[id].Cells.Where(c => c != (s, i, j))];
            // The parts: cells joined side by side within the corridor, the closed cell left out.
            List<HashSet<(int S, int I, int J)>> parts = [];
            HashSet<(int S, int I, int J)> seen = [];
            foreach (var start in rest)
            {
                if (!seen.Add(start)) continue;
                HashSet<(int S, int I, int J)> part = [start];
                Queue<(int S, int I, int J)> open = new([start]);
                while (open.Count > 0)
                {
                    var c = open.Dequeue();
                    foreach ((int _, int di, int dj) in Faces)
                    {
                        var n = (c.S, c.I + di, c.J + dj);
                        if (rest.Contains(n) && seen.Add(n)) { part.Add(n); open.Enqueue(n); }
                    }
                }

                parts.Add(part);
            }

            // How many ways each space has (doorways and stair ends): a doorway into a space with no other way on (the vault, a
            // single room) is no way out of the part.
            Dictionary<int, int> ways = [];
            foreach (MegaDoor d in doors)
            {
                foreach ((int ds, int di, int dj) in new[] { (d.S, d.I, d.J), (d.S, d.I + Faces[d.Face].DI, d.J + Faces[d.Face].DJ) })
                {
                    if (In(ds, di, dj) && owner[ds, di, dj] >= 0) ways[owner[ds, di, dj]] = ways.GetValueOrDefault(owner[ds, di, dj]) + 1;
                }
            }

            bool OnwardDoor(MegaDoor d, HashSet<(int S, int I, int J)> part)
            {
                (int S, int I, int J) a = (d.S, d.I, d.J), b = (d.S, d.I + Faces[d.Face].DI, d.J + Faces[d.Face].DJ);
                (int S, int I, int J)? other = part.Contains(a) ? b : part.Contains(b) ? a : null;
                return other is (int os, int oi, int oj) && In(os, oi, oj) && owner[os, oi, oj] is int n && n >= 0 && n != id
                    && spaces[n].Kind != SpaceKind.Vault && ways.GetValueOrDefault(n) >= 2;
            }

            // Each part must have a way out of its own: a doorway on to another space, a stair's end, or the way in.
            foreach (HashSet<(int S, int I, int J)> part in parts)
            {
                bool way = part.Any(c => c == entry)
                    || doors.Any(d => OnwardDoor(d, part))
                    || stairs.Any(st => part.Contains((st.S, st.FromI, st.FromJ)) || part.Contains((st.S + 1, st.ToI, st.ToJ)));
                if (!way) return false;
            }

            return true;
        }

        internal MegastructurePlan Finish(int frontIn) => new(kind, cellsIn, cellsAcross, storeys, groundStorey, frontIn,
            [.. spaces.Select((s, id) => new MegaSpace(id, s.Kind, s.Cells))], [.. doors.OrderBy(d => (d.S, d.I, d.J, d.Face))], stairs, vault, damage, bridges);
    }

    /// <summary>A small deterministic draw (splitmix), so the plan needs nothing of the Engine.</summary>
    private sealed class Rng(ulong seed)
    {
        private ulong state = seed;

        private ulong Next()
        {
            state += 0x9E37_79B9_7F4A_7C15UL;
            return CavePlacement.Mix(state);
        }

        /// <summary>A whole number from low up to, not including, high.</summary>
        internal int Range(int low, int high) => high <= low ? low : low + (int)(Next() % (ulong)(high - low));

        internal double Unit() => (Next() >> 11) * (1.0 / (1UL << 53));
    }
}
