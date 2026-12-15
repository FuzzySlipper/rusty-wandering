using System.Numerics;
using System.Runtime.CompilerServices;
using CraftSurvive.Game.Modules.Content;
using CraftSurvive.Game.Modules.WorldGen;

namespace CraftSurvive.Game.Modules.Dungeons;

/// <summary>
/// Builds a ripped-through megastructure (#11287) from its plan (<see cref="Megastructures"/>): the whole building once, in one
/// volume over all its boxes, so its halls and doorways cross box faces as they please, then sliced into the walking session's
/// boxes. Each space's cells are kit rooms with the walls (and, for a tall space, the slabs) between them opened; galleries
/// look over their atrium across parapets; the kinds' own furniture (bridges, basins, tiered floors, half-cell rooms) is laid in;
/// collapse is laid over that. Then the canyon's cut: whatever stood in the canyon's air is gone, the masonry about the torn face
/// is weathered to flowstone and broken edges, the fill has slumped into the rooms the face opens, and a talus of the building's
/// fallen half climbs from the canyon's floor to its lowest torn storey. The building holds only its own voxels and the talus;
/// everywhere else in its boxes passes through to the ground.
/// </summary>
internal static class MegastructureBoxes
{
    private const int Cell = ModuleCanvas.CellSize, Storey = ModuleCanvas.StoreyHeight;
    private const int Box = CavePlacement.SizeX, BoxY = CavePlacement.SizeY;

    /// <summary>The masonry within this far of the torn face (under the ground) is weathered.</summary>
    private const float WeatherBand = 2.5f;

    /// <summary>Of the weathered masonry, this share becomes flowstone crust; the rest breaks back to the ground's own rock.</summary>
    private const double FlowstoneShare = 0.6;

    /// <summary>
    /// The fill slumped into a torn-open room: a metre of earth over its floor this far in from the face, then in patches (this
    /// share of the floor) as far as this. One voxel deep so it is always a single step: a mound would wall rooms off sideways,
    /// its crest changing row to row with the face.
    /// </summary>
    private const int SlumpSolid = 3, SlumpReach = 8;
    private const double SlumpPatchShare = 0.35;

    /// <summary>The torn way in: half its width, its height and how far it tears on through the rooms behind the face.</summary>
    private const int WayHalf = 2, WayHeight = 4, WayDepth = 14;

    /// <summary>
    /// The talus: how steeply it falls from the sill (rise a metre; about 36 degrees, walked a voxel at a step), and how much
    /// faster outward than along the wall (none: a cone, so it is walked straight up from the canyon's floor).
    /// </summary>
    private const float TalusSlope = 0.72f, TalusOutward = 1.0f;

    /// <summary>
    /// The lane up the talus to the way in (#11385): it climbs no steeper than this (rise over run; the controller walks 50
    /// degrees on a smooth slope), its densities are set this many voxels either side of its surface, and never under this.
    /// </summary>
    private const float LaneSlope = 0.6f, LaneLeastDensity = 0.001f;
    private const int LaneSmoothReach = 2;

    /// <summary>A tall space's parapet over its void, one voxel high.</summary>
    private const int ParapetHeight = 1;

    /// <summary>A bridge across an atrium: this many voxels wide.</summary>
    private const int BridgeHalfWidth = 2;

    /// <summary>
    /// An earth tongue: this high against the wall it burst, falling this much a metre in, so it stays within three metres of
    /// the wall (clear of the room's doorways in its other walls) and is walked over a voxel at a step.
    /// </summary>
    private const float TongueHeight = 3.2f, TongueFall = 0.9f;

    /// <summary>A fallen roof's cone: its height and radius.</summary>
    private const float ConeHeight = 5f, ConeRadius = 7f;

    /// <summary>A module's own light is kept as a relic in one cell of this many (so a building of hundreds of rooms is not lit everywhere).</summary>
    private const int RelicEvery = 5;

    /// <summary>A socket hall's recesses: their first along a wall, width, spacing, sill over the floor and height, voxels.</summary>
    private const int SocketFirst = 1, SocketWidth = 2, SocketPitch = 3, SocketSill = 1, SocketHeight = 3;

    /// <summary>A lecture hall's floor rises a step every this many voxels toward its back, at most this many steps.</summary>
    private const int LectureStep = 5, LectureMostSteps = 2;

    /// <summary>A box's voxels, which of them the building holds, its layout for dressing and its voxels before the kit drew.</summary>
    internal sealed record Built(DungeonCandidate Candidate, bool[] Authored, string Readout, DungeonVolume Voxels);

    /// <summary>
    /// The whole building before slicing: its volume and what it holds, its modules, doorways and lights in the whole's lattice,
    /// the ground's height over each of its columns, where the canyon opens it (the sill's voxel row and the talus's foot), and
    /// the lane's surface up the talus over each of its columns (NaN off it).
    /// </summary>
    internal sealed record Whole(DungeonVolume Volume, bool[] Authored, IReadOnlyList<PlacedModule> Modules,
        IReadOnlyList<(int X, int Y, int Z, ModuleFace Face, SocketKind Kind)> Joins, IReadOnlyList<Vector3> Lights, PlacedModule? Vault,
        float[] Ground, int SillY, (int X, int Z) Opening, (int X, int Z) TalusFoot, int TornCells, float[] Lane)
    {
        internal int SizeX => Volume.SizeX;
        internal int SizeZ => Volume.SizeZ;

        internal int Index(int x, int y, int z) => (((z * BoxY) + y) * SizeX) + x;
    }

    private static readonly ConditionalWeakTable<CanyonStructure, Lazy<Whole>> Wholes = [];

    /// <summary>The whole building, built once per structure (on the first of its boxes asked for).</summary>
    internal static Whole WholeOf(CanyonStructure structure, Func<double, double, double> ground) =>
        Wholes.GetValue(structure, s => new Lazy<Whole>(() => BuildWhole(s, ground), LazyThreadSafetyMode.ExecutionAndPublication)).Value;

    /// <summary>A box made ready for the walking session: prepared as a cave is, its unheld voxels passing through to the ground.</summary>
    /// <param name="preKit">
    /// Its voxels before the kit drew its walls and floors as pieces (the census's walk in stands on voxels alone, and the pieces
    /// collide where those voxels stood), rather than the drawn ones the walking session admits beside the pieces.
    /// </param>
    internal static UndergroundCave Prepare(CanyonStructure structure, int box, CavePlacement placement, Func<double, double, double> ground, bool preKit = false)
    {
        Built built = Build(structure, box, ground);
        DungeonCandidate candidate = preKit ? built.Candidate with { Layout = built.Candidate.Layout with { KitDrawn = null }, Walkable = built.Voxels } : built.Candidate;
        // Structural megastructure masonry (Stone plus DungeonSurfaces.RuinMasonry: Brick/Cobblestone/Planks-slot slabs) stays
        // Unbreakable; loose approach Rubble/Gravel/Sand/Dirt remains diggable (#11289 R11289-2, R11289-3, R11289-5).
        UndergroundCave cave = UnderCaves.Prepare(candidate, placement,
            isAncientMasonry: (i, j, k, block) => built.Authored[(((k * BoxY) + j) * Box) + i]
                && (block == BlockId.Stone || DungeonSurfaces.RuinMasonry(block)));
        ushort[] materials = cave.Interior.Materials;
        for (int at = 0; at < materials.Length; at++)
        {
            if (!built.Authored[at]) materials[at] = CaveInterior.PassThrough;
        }

        SmoothLane(structure, box, cave.Interior, ground);
        return cave;
    }

    /// <summary>
    /// The lane up the talus drawn as a slope, not steps (#11385): its voxels take their distance from the lane's surface as
    /// their density, as the overworld's ground does, so the walking session reconstructs a ramp a body walks. A box's voxels
    /// otherwise keep the face-centred density that draws each block's faces, and a metre's step of those is a wall to a body.
    /// </summary>
    private static void SmoothLane(CanyonStructure structure, int box, CaveInterior interior, Func<double, double, double> ground)
    {
        Whole whole = WholeOf(structure, ground);
        int boxesAcross = structure.Megastructure!.CellsAcross / Megastructures.BoxCells;
        int ox = box / boxesAcross * Box, oz = box % boxesAcross * Box;
        for (int z = 0; z < Box; z++)
        for (int x = 0; x < Box; x++)
        {
            int wx = ox + x, wz = oz + z;
            if (wx >= whole.SizeX || wz >= whole.SizeZ) continue;
            float surface = whole.Lane[(wz * whole.SizeX) + wx];
            if (float.IsNaN(surface)) continue;
            for (int y = Math.Max(0, (int)MathF.Floor(surface) - LaneSmoothReach); y <= (int)MathF.Floor(surface) + LaneSmoothReach && y < BoxY; y++)
            {
                int at = interior.Index(x, y, z);
                if (interior.Materials[at] == CaveInterior.PassThrough)
                {
                    // The open air over the lane outside the face is the box's own here: the overworld's would measure its
                    // distance from the canyon's floor, and the ramp would draw with a crease where the two meet.
                    if (y + 0.5f <= surface) continue;
                    interior.Materials[at] = (ushort)BlockId.Air;
                }

                interior.Densities[at] = MathF.Max(MathF.Abs(y + 0.5f - surface), LaneLeastDensity);
            }
        }
    }

    /// <summary>One box of the building: its slice of the whole, its modules, kit and life.</summary>
    internal static Built Build(CanyonStructure structure, int box, Func<double, double, double> ground)
    {
        MegastructurePlan plan = structure.Megastructure ?? throw new InvalidOperationException($"{structure.Id} is not a megastructure.");
        Whole whole = WholeOf(structure, ground);
        int boxesAcross = plan.CellsAcross / Megastructures.BoxCells;
        int bi = box / boxesAcross, bj = box % boxesAcross;
        int ox = bi * Box, oz = bj * Box, oc = bi * Megastructures.BoxCells, ocz = bj * Megastructures.BoxCells;
        ulong seed = CavePlacement.Mix(structure.Site.Seed ^ ((ulong)(box + 1) * 0x9E37_79B9_7F4A_7C15UL));
        DungeonVolume volume = new(CavePlacement.BoxChunksX, CavePlacement.BoxChunksY, CavePlacement.BoxChunksZ, BlockId.Stone);
        bool[] authored = new bool[Box * BoxY * Box];
        for (int z = 0; z < Box; z++)
        for (int y = 0; y < BoxY; y++)
        for (int x = 0; x < Box; x++)
        {
            int at = whole.Index(ox + x, y, oz + z);
            if (!whole.Authored[at]) continue;
            authored[(((z * BoxY) + y) * Box) + x] = true;
            volume.Set(x, y, z, whole.Volume.At(ox + x, y, oz + z));
        }

        bool InBox(int cx, int cz) => cx >= oc && cx < oc + Megastructures.BoxCells && cz >= ocz && cz < ocz + Megastructures.BoxCells;
        List<PlacedModule> modules = [.. whole.Modules.Where(m => InBox(m.X, m.Z)).Select(m => m with { X = m.X - oc, Z = m.Z - ocz })];
        PlacedModule? vault = whole.Vault is PlacedModule v && InBox(v.X, v.Z) ? v with { X = v.X - oc, Z = v.Z - ocz } : null;
        List<Vector3> lights = [.. whole.Lights.Where(l => l.X >= ox && l.X < ox + Box && l.Z >= oz && l.Z < oz + Box).Select(l => l - new Vector3(ox, 0, oz))];
        var joins = whole.Joins.Where(j => InBox(j.X, j.Z)).Select(j => (j.X - oc, j.Y, j.Z - ocz, j.Face, j.Kind)).ToList();

        (IReadOnlyList<KitPlacement> kit, DungeonVolume drawn, IReadOnlyList<Vector3> relics) = DungeonKit.Fit(volume, modules, lights, seed);
        DungeonMoisture moisture = DungeonMoisture.Compute(volume, modules, seed);
        kit = [.. kit.Select(p => p with { Wet = moisture.At(DungeonKit.Probe(p)) })];

        // A way in for the box's life and readouts: a corridor's floor in it, else its first room's.
        MegaSpace? corridor = plan.Spaces.FirstOrDefault(s => s.Kind is SpaceKind.Corridor or SpaceKind.Gallery && s.Cells.Any(c => InBox(c.I, c.J)));
        (int S, int I, int J) at0 = corridor?.Cells.First(c => InBox(c.I, c.J)) ?? plan.Spaces.SelectMany(s => s.Cells).FirstOrDefault(c => InBox(c.I, c.J));
        Vector3 mouth = new(((at0.I - oc) * Cell) + (Cell / 2f), Walked(at0.S), ((at0.J - ocz) * Cell) + (Cell / 2f));
        RuinSize size = vault is not null ? RuinSize.Large : RuinSize.Wing;
        DungeonLayout layout = new($"{structure.Id}-{box}", drawn, mouth, mouth + new Vector3(0.5f, 0f, 0f), lights)
        {
            Kit = kit,
            KitDrawn = drawn,
            Relics = relics,
            Modules = modules,
            Moisture = moisture,
            MossCards = KitMoss.Cards(kit, seed),
            Drips = DungeonDrips.Marks(volume, moisture, kit, seed),
            RuinSize = size,
            RuinMouth = mouth,
            RuinVault = vault,
            RuinDoorways = ModularDungeon.Doorways(joins),
        };
        DungeonCell arrival = new((int)mouth.X, (int)mouth.Y, (int)mouth.Z);
        DungeonPlan dungeonPlan = new(seed, 0, DungeonMix.Balanced, plan.Storeys, arrival, arrival,
            [.. modules.Select(m => ModularDungeon.Floor(m, 0, 0))], vault is PlacedModule pv ? ModularDungeon.Floor(pv, 0, 0) : arrival);
        string readout = $"{structure.Id} box {box}: {plan.Kind}, {modules.Count} modules, {kit.Count} kit pieces, ruin life {size}";
        return new Built(new DungeonCandidate(0, seed, layout, dungeonPlan, new DungeonVerdict(true, readout, 0), drawn), authored, readout, volume);
    }

    internal static int SlabY(int storey) => (storey * Storey) + ModularDungeon.BaseY;

    internal static int Walked(int storey) => SlabY(storey) + 1;

    private static readonly (int Face, int DI, int DJ)[] Faces = [(0, 1, 0), (1, -1, 0), (2, 0, 1), (3, 0, -1)];

    private static Whole BuildWhole(CanyonStructure structure, Func<double, double, double> ground)
    {
        MegastructurePlan plan = structure.Megastructure!;
        CanyonStructureSite site = structure.Site;
        int sizeX = plan.CellsIn * Cell, sizeZ = plan.CellsAcross * Cell;
        int baseY = structure.Boxes[0].BaseY;
        DungeonRandom random = new(CavePlacement.Mix(site.Seed ^ 0x3E6A_57A0UL));
        DungeonVolume volume = new(sizeX / 16, CavePlacement.BoxChunksY, sizeZ / 16, BlockId.Stone);
        bool[] authored = new bool[sizeX * BoxY * sizeZ];
        int Index(int x, int y, int z) => (((z * BoxY) + y) * sizeX) + x;
        bool Inside(int x, int y, int z) => x >= 0 && x < sizeX && y >= 0 && y < BoxY && z >= 0 && z < sizeZ;
        void Set(int x, int y, int z, BlockId block)
        {
            if (!Inside(x, y, z)) return;
            authored[Index(x, y, z)] = true;
            volume.Set(x, y, z, block);
        }

        // Which space each cell is in.
        Dictionary<(int S, int I, int J), MegaSpace> spaceAt = [];
        foreach (MegaSpace space in plan.Spaces)
        {
            foreach (var c in space.Cells) spaceAt[c] = space;
        }

        // The modules: a room in every cell of a space (the vault's its own), a flight in every stair's cell.
        List<PlacedModule> modules = [];
        PlacedModule? vaultModule = null;
        foreach (((int s, int i, int j), MegaSpace space) in spaceAt)
        {
            if (space.Kind == SpaceKind.Vault)
            {
                for (int t = 0; t < 4 && vaultModule is null; t++)
                {
                    PlacedModule candidate = new(DungeonModules.Vault, t, i, s, j);
                    var socket = candidate.Sockets().Single();
                    if ((int)FaceOf(socket.Face) == plan.VaultCell.Face) vaultModule = candidate;
                }

                if (vaultModule is not null)
                {
                    modules.Add(vaultModule);
                    continue;
                }
            }

            modules.Add(new PlacedModule(DungeonModules.Room, 0, i, s, j));
        }

        List<(int X, int Y, int Z, ModuleFace Face, SocketKind Kind)> joins = [];
        foreach (MegaStair stair in plan.Stairs)
        {
            for (int t = 0; t < 4; t++)
            {
                PlacedModule flight = new(DungeonModules.Stair, t, stair.I, stair.S, stair.J);
                var sockets = flight.Sockets().ToList();
                bool fits = sockets.All(k =>
                {
                    (int di, int dj) = ModularDungeon.Step(k.Face);
                    return k.Y == stair.S ? (k.X + di, k.Z + dj) == (stair.FromI, stair.FromJ) : (k.X + di, k.Z + dj) == (stair.ToI, stair.ToJ);
                });
                if (!fits) continue;
                modules.Add(flight);
                joins.AddRange(sockets.Select(k => JoinOf(k.X, k.Y, k.Z, FaceOf(k.Face))));
                break;
            }
        }

        foreach (MegaDoor door in plan.Doors) joins.Add(JoinOf(door.I, door.S, door.J, (Face)door.Face));
        List<(int X, int Y, int Z, ModuleFace Face, SocketKind Kind)> distinctJoins = [.. joins.Distinct()];

        (DungeonVolume stamped, IReadOnlyList<Vector3> moduleLights, _) = ModularDungeon.StampRuin(modules, distinctJoins, sizeX / 16, CavePlacement.BoxChunksY, sizeZ / 16, random);
        foreach (PlacedModule module in modules)
        {
            foreach ((int mx, int my, int mz) in module.Cells())
            {
                for (int z = mz * Cell; z < (mz + 1) * Cell; z++)
                for (int y = SlabY(my); y < SlabY(my) + Storey; y++)
                for (int x = mx * Cell; x < (mx + 1) * Cell; x++)
                {
                    Set(x, y, z, stamped.At(x, y, z));
                }
            }
        }

        // Each space one room: the walls between its cells opened (pilasters kept as columns but in a clear span), and a tall
        // space's slabs between its storeys.
        foreach (MegaSpace space in plan.Spaces)
        {
            if (space.Kind is SpaceKind.SmallRooms or SpaceKind.Vault) continue;
            bool clear = space.Kind is SpaceKind.Atrium or SpaceKind.Gym or SpaceKind.Lightwell or SpaceKind.Court;
            HashSet<(int S, int I, int J)> cells = [.. space.Cells];
            foreach ((int s, int i, int j) in space.Cells)
            {
                for (int lz = 0; lz < Cell; lz++)
                for (int ly = 0; ly < Storey; ly++)
                for (int lx = 0; lx < Cell; lx++)
                {
                    if (Opened(cells, s, i, j, lx, ly, lz, clear)) Set((i * Cell) + lx, SlabY(s) + ly, (j * Cell) + lz, BlockId.Air);
                }
            }
        }

        // Small rooms: a cell's own doorway to its neighbour in the run, and a partition across its middle with a door in it.
        foreach (MegaSpace space in plan.Spaces.Where(s => s.Kind == SpaceKind.SmallRooms))
        {
            HashSet<(int S, int I, int J)> cells = [.. space.Cells];
            foreach ((int s, int i, int j) in space.Cells)
            {
                if (cells.Contains((s, i + 1, j))) Doorway(Set, s, i, j, 0);
                if (cells.Contains((s, i, j + 1))) Doorway(Set, s, i, j, 2);
                int px = (i * Cell) + (Cell / 2);
                for (int z = (j * Cell) + 1; z < (j * Cell) + Cell - 1; z++)
                for (int y = Walked(s); y < SlabY(s) + Storey - 1; y++)
                {
                    bool gap = z >= (j * Cell) + 3 && z <= (j * Cell) + 4 && y < Walked(s) + 3;
                    Set(px, y, z, gap ? BlockId.Air : BlockId.Brick);
                }
            }
        }

        // Galleries and corridors over a tall space: parapets above its floor, open at it.
        foreach (MegaSpace tall in plan.Spaces.Where(s => s.Tall))
        {
            HashSet<(int S, int I, int J)> cells = [.. tall.Cells];
            foreach ((int s, int i, int j) in tall.Cells)
            {
                foreach ((int face, int di, int dj) in Faces)
                {
                    if (!spaceAt.TryGetValue((s, i + di, j + dj), out MegaSpace? next) || next == tall || next.Kind is not (SpaceKind.Gallery or SpaceKind.Corridor)) continue;
                    int from = s == tall.Floor ? Walked(s) : Walked(s) + ParapetHeight;
                    Wall(Set, s, i, j, face, from, SlabY(s) + Storey - 2, BlockId.Air);
                }
            }
        }

        // Bridges across a market hall's atrium.
        MegaSpace? atrium = plan.Spaces.FirstOrDefault(s => s.Kind == SpaceKind.Atrium);
        if (atrium is not null)
        {
            int j0 = atrium.Cells.Min(c => c.J), j1 = atrium.Cells.Max(c => c.J);
            foreach ((int s, int i) in plan.Bridges)
            {
                int mid = (i * Cell) + (Cell / 2);
                for (int z = (j0 * Cell) - 1; z <= (j1 * Cell) + Cell; z++)
                for (int x = mid - BridgeHalfWidth; x <= mid + BridgeHalfWidth - 1; x++)
                {
                    Set(x, SlabY(s), z, BlockId.Cobblestone);
                    for (int y = Walked(s); y < Walked(s) + 3; y++) Set(x, y, z, BlockId.Air);
                }
            }
        }

        // The kinds' furniture: basins sunk in the plant halls' floors, a lecture hall's tiered floor.
        foreach (MegaSpace space in plan.Spaces)
        {
            if (space.Kind == SpaceKind.Plant)
            {
                foreach ((int s, int i, int j) in space.Cells)
                {
                    for (int lz = 2; lz <= 5; lz++)
                    for (int lx = 2; lx <= 5; lx++)
                    {
                        bool rim = lx == 2 || lx == 5 || lz == 2 || lz == 5;
                        Set((i * Cell) + lx, rim ? Walked(s) : SlabY(s), (j * Cell) + lz, rim ? BlockId.Cobblestone : BlockId.Air);
                        if (!rim) Set((i * Cell) + lx, SlabY(s) - 1, (j * Cell) + lz, BlockId.Cobblestone);
                    }
                }
            }
            else if (space.Kind == SpaceKind.SocketHall)
            {
                // Rows of rounded fitted recesses in its outer walls, empty: something was seated in each.
                HashSet<(int S, int I, int J)> cells = [.. space.Cells];
                foreach ((int s, int i, int j) in space.Cells)
                {
                    foreach ((int face, int di, int dj) in Faces)
                    {
                        if (cells.Contains((s, i + di, j + dj))) continue;
                        for (int k = SocketFirst; k + SocketWidth <= Cell - SocketFirst; k += SocketPitch)
                        for (int dk = 0; dk < SocketWidth; dk++)
                        for (int y = Walked(s) + SocketSill; y < Walked(s) + SocketSill + SocketHeight; y++)
                        {
                            // The recess: a voxel into the wall, its corners left (rounded at its ends).
                            bool corner = (dk == 0 || dk == SocketWidth - 1) && (y == Walked(s) + SocketSill || y == Walked(s) + SocketSill + SocketHeight - 1);
                            if (corner) continue;
                            (int x, int z) = face switch
                            {
                                0 => ((i * Cell) + Cell - 1, (j * Cell) + k + dk),
                                1 => (i * Cell, (j * Cell) + k + dk),
                                2 => ((i * Cell) + k + dk, (j * Cell) + Cell - 1),
                                _ => ((i * Cell) + k + dk, j * Cell),
                            };
                            if (volume.At(x, y, z) != BlockId.Air) Set(x, y, z, BlockId.Air);
                        }
                    }
                }
            }
            else if (space.Kind == SpaceKind.Lecture)
            {
                int x0 = space.Cells.Min(c => c.I) * Cell;
                foreach ((int s, int i, int j) in space.Cells)
                {
                    for (int lz = 1; lz < Cell - 1; lz++)
                    for (int lx = 1; lx < Cell - 1; lx++)
                    {
                        int x = (i * Cell) + lx, steps = Math.Min(LectureMostSteps, (x - x0) / LectureStep);
                        for (int k = 0; k < steps; k++) Set(x, Walked(s) + k, (j * Cell) + lz, BlockId.Cobblestone);
                    }
                }
            }
        }

        // Collapse.
        foreach (MegaDamage damage in plan.Damage)
        {
            foreach ((int s, int i, int j) in damage.Cells)
            {
                int x0 = i * Cell, z0 = j * Cell;
                switch (damage.Kind)
                {
                    case MegaDamageKind.EarthTongue:
                    {
                        // The outer wall burst on its face, the fill a wedge from it across the room.
                        Wall(Set, s, i, j, damage.Face, Walked(s), SlabY(s) + Storey - 2, BlockId.Dirt);
                        for (int lz = 0; lz < Cell; lz++)
                        for (int lx = 0; lx < Cell; lx++)
                        {
                            int d = damage.Face switch { 0 => Cell - 1 - lx, 1 => lx, 2 => Cell - 1 - lz, _ => lz };
                            float height = TongueHeight - (TongueFall * d);
                            for (int y = Walked(s); y < Walked(s) + height && y < SlabY(s) + Storey - 1; y++)
                            {
                                if (volume.At(x0 + lx, y, z0 + lz) == BlockId.Air) Set(x0 + lx, y, z0 + lz, (lx + lz) % 4 == 0 ? BlockId.Gravel : BlockId.Dirt);
                            }
                        }

                        break;
                    }

                    case MegaDamageKind.Pancaked:
                        for (int lz = 1; lz < Cell - 1; lz++)
                        for (int lx = 1; lx < Cell - 1; lx++)
                        {
                            if (volume.At(x0 + lx, Walked(s), z0 + lz) == BlockId.Air) Set(x0 + lx, Walked(s), z0 + lz, BlockId.Rubble);
                            if (random.Chance(0.5)) Set(x0 + lx, SlabY(s) + Storey - 2, z0 + lz, BlockId.Rubble);
                        }

                        break;

                    case MegaDamageKind.Choke:
                        for (int lz = 0; lz < Cell; lz++)
                        for (int ly = 1; ly < Storey - 1; ly++)
                        for (int lx = 0; lx < Cell; lx++)
                        {
                            if (volume.At(x0 + lx, SlabY(s) + ly, z0 + lz) == BlockId.Air) Set(x0 + lx, SlabY(s) + ly, z0 + lz, BlockId.Dirt);
                        }

                        break;

                    case MegaDamageKind.FallenRoof:
                    {
                        // The roof over the cell gone; the fill come down as a cone on the tall space's floor below.
                        MegaSpace tall = spaceAt[(s, i, j)];
                        for (int lz = 1; lz < Cell - 1; lz++)
                        for (int lx = 1; lx < Cell - 1; lx++)
                        for (int y = SlabY(s) + Storey - 1; y < BoxY; y++)
                        {
                            Set(x0 + lx, y, z0 + lz, BlockId.Dirt);
                        }

                        float cx = x0 + (Cell / 2f), cz = z0 + (Cell / 2f);
                        int floor = Walked(tall.Floor);
                        for (int z = (int)(cz - ConeRadius); z <= cz + ConeRadius; z++)
                        for (int x = (int)(cx - ConeRadius); x <= cx + ConeRadius; x++)
                        {
                            float d = MathF.Sqrt(((x + 0.5f - cx) * (x + 0.5f - cx)) + ((z + 0.5f - cz) * (z + 0.5f - cz)));
                            float h = ConeHeight * (1 - (d / ConeRadius));
                            for (int y = floor; y < floor + h; y++)
                            {
                                if (Inside(x, y, z) && volume.At(x, y, z) == BlockId.Air && authored[Index(x, y, z)]) Set(x, y, z, (x + y + z) % 3 == 0 ? BlockId.Rubble : BlockId.Dirt);
                            }
                        }

                        break;
                    }
                }
            }
        }

        // The ground over every column of the whole, where the canyon cut it.
        float[] groundAt = new float[sizeX * sizeZ];
        for (int z = 0; z < sizeZ; z++)
        for (int x = 0; x < sizeX; x++)
        {
            Vector3 world = site.ToWorld(plan.FrontIn + x + 0.5, 0, plan.AcrossStart + z + 0.5);
            groundAt[(z * sizeX) + x] = (float)ground(world.X, world.Z) - baseY;
        }

        // Where the wall stands at each height of each row across: the first column in from the canyon whose ground is over it.
        int[,] faceAt = new int[sizeZ, BoxY];
        for (int z = 0; z < sizeZ; z++)
        for (int y = 0; y < BoxY; y++)
        {
            faceAt[z, y] = sizeX;
            for (int x = 0; x < sizeX; x++)
            {
                if (groundAt[(z * sizeX) + x] > y + 0.5f) { faceAt[z, y] = x; break; }
            }
        }

        // The cut: what stood in the canyon's air is gone; the masonry just in from the face is weathered, to flowstone crust or
        // broken back to the ground's own rock, so the face is worn rather than raw.
        HashSet<(int S, int I, int J)> tornCells = [];
        for (int z = 0; z < sizeZ; z++)
        for (int y = 0; y < BoxY; y++)
        for (int x = 0; x < sizeX; x++)
        {
            int at = Index(x, y, z);
            if (!authored[at]) continue;
            int d = x - faceAt[z, y];
            if (d < 0 || groundAt[(z * sizeX) + x] <= y + 0.5f)
            {
                authored[at] = false;
                volume.Set(x, y, z, BlockId.Stone);
                int s = (y - ModularDungeon.BaseY) / Storey;
                if (s >= 0 && s < plan.Storeys) tornCells.Add((s, x / Cell, z / Cell));
            }
            else if (d < WeatherBand && volume.At(x, y, z) != BlockId.Air)
            {
                if (Hash(x, y, z, site.Seed) < FlowstoneShare) volume.Set(x, y, z, BlockId.Flowstone);
                else authored[at] = false;
            }
        }

        int torn = tornCells.Count;

        // The way in: the plan's entry cell, torn on through from the face.
        int sillStorey = plan.Entry.S;
        int sill = Walked(plan.Entry.S), openZ = (plan.Entry.J * Cell) + (Cell / 2), openX = faceAt[openZ, sill];
        if (openX >= sizeX) sill = -1;
        if (sill >= 0)
        {
            // On through the ragged rooms to the middle of the entry cell, the first standing whole.
            int wayEnd = Math.Max(openX + WayDepth, (plan.Entry.I * Cell) + (Cell / 2));
            for (int z = openZ - WayHalf; z <= openZ + WayHalf; z++)
            for (int x = openX - 1; x < wayEnd; x++)
            {
                if (!authored[Index(x, sill - 1, z)] || volume.At(x, sill - 1, z) == BlockId.Air) Set(x, sill - 1, z, BlockId.Rubble);
                for (int y = sill; y < sill + WayHeight; y++) Set(x, y, z, BlockId.Air);
            }
        }

        // The fill slumped into each torn-open room: a low mound just in from the face, walked over, but never across the way in.
        for (int s = 0; s < plan.Storeys; s++)
        for (int z = 0; z < sizeZ; z++)
        {
            int w = Walked(s);
            int face = faceAt[z, w];
            if (face <= 0 || face >= sizeX) continue;
            if (s == sillStorey && Math.Abs(z - openZ) <= WayHalf + 1) continue;
            for (int x = face; x < sizeX && x < face + SlumpReach; x++)
            {
                // A metre of earth on the floor, thinning to patches further in: always a single step, never a wall.
                if (x - face >= SlumpSolid && Hash(x, w, z, site.Seed ^ 0x5107U) > SlumpPatchShare) continue;
                int at = Index(x, w, z);
                if (authored[at] && volume.At(x, w, z) == BlockId.Air) Set(x, w, z, (x + z) % 5 == 0 ? BlockId.Gravel : BlockId.Dirt);
            }
        }

        // The talus: the building's fallen half, grown over, from the canyon's floor up to the way in along the wall's foot.
        (int X, int Z) foot = (Math.Max(0, openX - 3), openZ);
        float[] lane = new float[sizeX * sizeZ];
        Array.Fill(lane, float.NaN);
        if (sill >= 0)
        {
            float lowest = float.PositiveInfinity;
            for (int z = 0; z < sizeZ; z++)
            for (int x = 0; x < openX && x < sizeX; x++)
            {
                float g = groundAt[(z * sizeX) + x];
                float along = z - openZ, outward = (openX - x) * TalusOutward;
                float h = sill - (TalusSlope * MathF.Sqrt((along * along) + (outward * outward)));
                if (h > 0)
                {
                    // Into the canyon's air and the torn rooms' air alike: the talus meets the way in at its floor.
                    for (int y = 0; y < h && y < BoxY; y++)
                    {
                        int at = Index(x, y, z);
                        bool open = authored[at] ? volume.At(x, y, z) == BlockId.Air : y + 0.5f > g;
                        if (!open) continue;
                        Set(x, y, z, Hash(x, y, z, site.Seed ^ 0x7A1U) < 0.3 ? BlockId.Gravel : Hash(x, y, z, site.Seed) < 0.5 ? BlockId.Rubble : BlockId.Dirt);
                    }
                }

                // Its foot: the lowest canyon floor beside the way in that the talus reaches down to.
                if (MathF.Abs(along) <= WayHalf && g < lowest && h - g < 1.5f) { lowest = g; foot = (x, z); }
            }

            // A lane up it, as wide as the way in, of rubble alone (#11385): a smooth ramp from the canyon's floor at the boxes'
            // front to the sill (its densities set in SmoothLane), no steeper than LaneSlope. Where the canyon before the face is
            // too short for that, it climbs on into the torn storey over the fallen floor of the one under it. Whatever of the
            // torn rooms or the talus stands in it is buried under it or broken away over it, and its tread is rubble. It is one
            // plane across its width, from the floor along the front on average: a lane that tilts across as the floor does turns
            // a body walking up it aside into its walls.
            int wayEnd = Math.Min(sizeX, openX + WayDepth);
            int laneFrom = Math.Max(0, openZ - WayHalf), laneTo = Math.Min(sizeZ - 1, openZ + WayHalf);
            float front = 0f;
            for (int z = laneFrom; z <= laneTo; z++) front += groundAt[z * sizeX] / (laneTo - laneFrom + 1);
            for (int z = laneFrom; z <= laneTo; z++)
            {
                int rampEnd = Math.Clamp((int)MathF.Ceiling((sill - front) / LaneSlope), openX, wayEnd - WayHalf);
                for (int x = 0; x < rampEnd; x++)
                {
                    float g = groundAt[(z * sizeX) + x];
                    float surface = front + ((sill - front) * (x + 0.5f) / rampEnd);
                    lane[(z * sizeX) + x] = surface;
                    int laneTop = (int)MathF.Round(surface);
                    // Outside, down to the canyon's floor; inside, down to the floor of the storey under the sill; and wherever
                    // the wall's foot or the building stands over the lane, cut down to it. Under its tread, as deep as its
                    // densities reach, it is rubble whatever stood there (the canyon's floor, the wall's bedded rock), so no other
                    // field than the ramp's meets its surface.
                    int bed = laneTop - 1 - LaneSmoothReach;
                    int from = Math.Max(0, Math.Min(bed, x < openX ? (int)MathF.Floor(g) : sill - Storey));
                    for (int y = from; y < sill + WayHeight && y < BoxY; y++)
                    {
                        bool held = authored[Index(x, y, z)];
                        if (y >= bed && y < laneTop) Set(x, y, z, BlockId.Rubble);
                        else if (y < laneTop) { if (y + 0.5f > g || held) Set(x, y, z, BlockId.Rubble); }
                        else if (held || y + 0.5f <= g) Set(x, y, z, BlockId.Air);
                    }
                }
            }
        }

        // Its relics: one module light in a few, so a building of hundreds of rooms is not lit everywhere.
        List<Vector3> lights = [.. moduleLights.Where(l => Hash((int)l.X, (int)l.Y, (int)l.Z, site.Seed ^ 0x11E7U) < 1.0 / RelicEvery)];
        return new Whole(volume, authored, modules, distinctJoins, lights, vaultModule, groundAt, sill, (openX, openZ), foot, torn, lane);
    }

    /// <summary>Whether a voxel of a space's cell opens onto the rest of the space: between its cells, but its outer walls kept.</summary>
    private static bool Opened(HashSet<(int S, int I, int J)> cells, int s, int i, int j, int lx, int ly, int lz, bool clear)
    {
        // Which neighbours this voxel lies against: -1, 0 or +1 along each axis.
        int ax = lx == 0 ? -1 : lx == Cell - 1 ? 1 : 0, az = lz == 0 ? -1 : lz == Cell - 1 ? 1 : 0;
        int ay = ly == 0 ? -1 : ly == Storey - 1 ? 1 : 0;
        if (ax == 0 && az == 0 && ay == 0) return false;
        // A column at a corner stays (a pilaster) but in a clear span.
        if (ax != 0 && az != 0 && !clear) return false;
        for (int dx = Math.Min(0, ax); dx <= Math.Max(0, ax); dx++)
        for (int dz = Math.Min(0, az); dz <= Math.Max(0, az); dz++)
        for (int dy = Math.Min(0, ay); dy <= Math.Max(0, ay); dy++)
        {
            if (!cells.Contains((s + dy, i + dx, j + dz))) return false;
        }

        // The floor of a tall space's lowest storey stays, as does a single storey's slab and ceiling.
        return true;
    }

    private enum Face { PlusI, MinusI, PlusJ, MinusJ }

    private static Face FaceOf(ModuleFace face) => face switch
    {
        ModuleFace.East => Face.PlusI,
        ModuleFace.West => Face.MinusI,
        ModuleFace.North => Face.PlusJ,
        _ => Face.MinusJ,
    };

    /// <summary>A doorway as the kit's join on the cell whose north or east side it is.</summary>
    private static (int X, int Y, int Z, ModuleFace Face, SocketKind Kind) JoinOf(int i, int s, int j, Face face) => face switch
    {
        Face.PlusI => (i, s, j, ModuleFace.East, SocketKind.Door),
        Face.MinusI => (i - 1, s, j, ModuleFace.East, SocketKind.Door),
        Face.PlusJ => (i, s, j, ModuleFace.North, SocketKind.Door),
        _ => (i, s, j - 1, ModuleFace.North, SocketKind.Door),
    };

    /// <summary>A cell's wall on a face (and its neighbour's, back to back) set to a block over a height range, between its corners.</summary>
    private static void Wall(Action<int, int, int, BlockId> set, int s, int i, int j, int face, int y0, int y1, BlockId block)
    {
        for (int k = 1; k < Cell - 1; k++)
        for (int y = y0; y <= y1; y++)
        {
            switch (face)
            {
                case 0: set((i * Cell) + Cell - 1, y, (j * Cell) + k, block); set((i + 1) * Cell, y, (j * Cell) + k, block); break;
                case 1: set(i * Cell, y, (j * Cell) + k, block); set((i * Cell) - 1, y, (j * Cell) + k, block); break;
                case 2: set((i * Cell) + k, y, (j * Cell) + Cell - 1, block); set((i * Cell) + k, y, (j + 1) * Cell, block); break;
                default: set((i * Cell) + k, y, j * Cell, block); set((i * Cell) + k, y, (j * Cell) - 1, block); break;
            }
        }
    }

    /// <summary>A doorway two wide and three tall through a cell's wall on a face and its neighbour's.</summary>
    private static void Doorway(Action<int, int, int, BlockId> set, int s, int i, int j, int face)
    {
        for (int k = (Cell / 2) - 1; k <= Cell / 2; k++)
        for (int y = Walked(s); y < Walked(s) + 3; y++)
        {
            if (face == 0) { set((i * Cell) + Cell - 1, y, (j * Cell) + k, BlockId.Air); set((i + 1) * Cell, y, (j * Cell) + k, BlockId.Air); }
            else { set((i * Cell) + k, y, (j * Cell) + Cell - 1, BlockId.Air); set((i * Cell) + k, y, (j + 1) * Cell, BlockId.Air); }
        }
    }

    /// <summary>A voxel's deterministic draw in [0, 1).</summary>
    private static double Hash(int x, int y, int z, ulong seed) =>
        (CavePlacement.Mix(seed ^ ((ulong)(uint)x * 0x9E37_79B9UL) ^ ((ulong)(uint)y << 21) ^ ((ulong)(uint)z << 42)) >> 11) * (1.0 / (1UL << 53));
}
