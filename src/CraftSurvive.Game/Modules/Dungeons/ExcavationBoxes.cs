using System.Numerics;
using CraftSurvive.Game.Modules.Content;
using CraftSurvive.Game.Modules.WorldGen;

namespace CraftSurvive.Game.Modules.Dungeons;

/// <summary>
/// Builds an excavation's boxes (#11286) from its plan (<see cref="Excavations"/>), in the walking session's cave boxes, as a
/// buried tower's tiers are built (<see cref="TowerTiers"/>): the structure holds only what it made (its portal, passage, hall,
/// fill and buildings) and everywhere else passes through to the ground (<see cref="CaveInterior.PassThrough"/>).
/// <list type="bullet">
/// <item><b>The approach box:</b> the diggers' portal at the wall's foot, a dressed frame of cut stone with a timber lintel
/// and a threshold, dressed in their bronze (#11397: clad posts, a stepped lintel, bracket torches and the raised sluice
/// gate, as kit pieces), two cut steps up to it with a ramp of washed-out spoil banked beside them, and the dug passage
/// behind it, five metres square with a rounded roof and timber props, climbing by cut steps to the old ground; their sluice channel down
/// the middle of its floor, out over the threshold and the steps.</item>
/// <item><b>The hall box:</b> a broad vault the diggers' jets cut out of the burial fill at the old ground, its floor the city's
/// paving, its walls and roof the fill's earth and gravel beds, scalloped and fluted where the water cut them, pillars of fill
/// left standing, the sluice channel's head by the way in and the diggers' cold hearth beside it, their gear left behind (#11397:
/// torch standards by the way in, valve stands by the channel, a dead monitor aimed at the wall it cut); and the Ancient
/// buildings standing in it, built from the ruin kit, the far one still half in the fill.</item>
/// <item><b>The spoil box:</b> out in the canyon before the portal, the fan of fill the water carried out, spread over the
/// canyon's floor in low braided bars of sand and gravel, a trench cut through its head to the portal's steps.</item>
/// </list>
/// The diggers mined with water (#11327; wiki: Wandering Years, The diggers): they washed the fill away rather than carry it.
/// </summary>
internal static class ExcavationBoxes
{
    private const int Cell = ModuleCanvas.CellSize, Storey = ModuleCanvas.StoreyHeight;
    private const int SizeX = CavePlacement.SizeX, SizeY = CavePlacement.SizeY, SizeZ = CavePlacement.SizeZ;

    /// <summary>The passage runs along the box's middle across.</summary>
    private const int Middle = SizeZ / 2;

    /// <summary>The portal: its opening's width and height, the frame's thickness, and how far it stands out of the wall.</summary>
    private const int PortalWidth = 7, PortalHeight = 7, FrameThickness = 2, FrameDepth = 4;

    /// <summary>The passage's level run inside the portal before its steps begin, and the level run at its top before the hall.</summary>
    private const int PassageLevelIn = 8, PassageLevelTop = 8;

    /// <summary>Timber props stand this far apart along the passage, and along the hall's edge.</summary>
    private const int PropSpacing = 8;

    /// <summary>The hall's dug edge wanders this far in and out.</summary>
    private const double HallWander = 3.0;

    /// <summary>The hall's walls stand at least this tall before its vault curves over.</summary>
    private const int HallWallHeight = 6;

    /// <summary>The fill's gravel beds: one voxel of gravel every this many in its earth.</summary>
    private const int FillBedEvery = 7;

    /// <summary>The vault rises at least this far clear over a building's roof.</summary>
    private const int ClearOverBuilding = 3;

    /// <summary>
    /// The water-cut hall's walls (#11327): this many scallops round its edge, each cut this far (least to most) between the
    /// ribs where two meet, the ribs standing this share of a scallop's depth proud of the edge's mean line.
    /// </summary>
    private const int Scallops = 48;
    private const double ScallopLeast = 1.0, ScallopMost = 2.5, ScallopRib = 0.6;

    /// <summary>The sluice channel runs a metre to the side of the passage's middle line.</summary>
    private const int ChannelZ = Middle - 1;

    /// <summary>The sluice channel's head runs this far into the hall from its way in.</summary>
    private const int ChannelIntoHall = 2 * Cell;

    /// <summary>The portal's two cut steps down to the canyon's floor run this far out from its frame.</summary>
    private const int StepsOut = 4;

    /// <summary>
    /// The ramp of washed-out spoil up to the portal's threshold (#11385): no steeper than this (rise over run), its voxels'
    /// densities their distance from its surface this many voxels either side of it, and never quite on it.
    /// </summary>
    private const float RampSlope = 0.6f, RampLeastDensity = 0.001f;

    private const int RampReach = 2;

    /// <summary>
    /// The spoil fan (#11327): it spreads this far from the foot of the portal's steps, this far either side of straight out
    /// (radians), and lies up to this thick over the canyon's floor at its head.
    /// </summary>
    private const double FanRadius = 36, FanSpread = 1.2, FanThickness = 4;

    /// <summary>The trench cut through the fan's head to the portal's steps: this wide each side at the steps, closing over this run.</summary>
    private const double TrenchHalf = 4, TrenchRun = 20;

    /// <summary>
    /// The fan's braided channels: about this many across its spread, wandering this far (radians) as they run out, each this
    /// wide (a share of the sine's swing), from this far out (inside it, the trench carries the water).
    /// </summary>
    private const double Braids = 9, BraidWander = 0.35, BraidWidth = 0.22, BraidsFrom = 10;

    /// <summary>The diggers' hearth: a ring of stones about a burnt floor, this far in from the hall's near edge.</summary>
    private const int HearthIn = 10, HearthOff = 8, HearthRadius = 2;

    /// <summary>The relic beside a building's doorway: this far out from its wall, and this far aside of the doorway (clear of its barricade's stacks and fallen stones).</summary>
    private const float DoorRelicOut = 2f, DoorRelicAside = 3f;

    /// <summary>
    /// The storeys whose roundels the diggers pried out (#11399): what they could reach from the hall's floor by ladder or
    /// scaffold. Higher up the inserts are whole.
    /// </summary>
    private const int RobbedStoreys = 1;

    /// <summary>
    /// The diggers' gear in the hall (#11397): a torch standard this far in from the way in, this far either side of the
    /// passage's middle; a valve stand this far to the side of the sluice channel at each of these runs in from the way in;
    /// a dead monitor this far back from the dug wall it is aimed at, kept this far from a building, a doorway's front, the
    /// way in and the hearth, its footprint (back to front along its aim, and either side) clear to this height.
    /// </summary>
    private const float TorchIn = 3f, TorchAside = 4f, ValveAside = 1.5f;

    private static readonly float[] ValvesIn = [6.5f, 13.5f];
    private const float MonitorBack = 7f, MonitorClearOfBuildings = 3f, MonitorClearOfDoors = 7f, MonitorClearOfWayIn = 12f, MonitorClearOfHearth = 6f;
    private const float MonitorFootBack = 4.2f, MonitorFootFront = 3.8f, MonitorFootAside = 1.6f;
    private const int MonitorClearHeight = 3, MonitorAims = 24;

    /// <summary>A building's doorway onto the hall, as the kit's joins are: two wide and three tall.</summary>
    private const int DoorHalf = 1, DoorHeight = 3;

    /// <summary>
    /// A box's voxels and which of them the structure holds (the rest pass through), with its layout for dressing, and its voxels
    /// before the kit drew its walls as pieces (what a walk check reads: the kit's pieces collide where its walls stood).
    /// </summary>
    internal sealed record Built(DungeonCandidate Candidate, bool[] Authored, bool[] Ancient, string Readout, DungeonVolume Voxels)
    {
        /// <summary>The ramp's surface (box-local height) over each of its columns, x fastest, NaN off it; null where none.</summary>
        internal float[]? Ramp { get; init; }
    }

    /// <summary>A box made ready for the walking session: prepared as a cave is, its unheld voxels passing through to the ground.</summary>
    /// <param name="preKit">
    /// Its voxels before the kit drew its walls and floors as pieces (the census's walk in stands on voxels alone, and the pieces
    /// collide where those voxels stood), rather than the drawn ones the walking session admits beside the pieces.
    /// </param>
    internal static UndergroundCave Prepare(CanyonStructure structure, int box, CavePlacement placement, Func<double, double, double> ground, bool preKit = false)
    {
        Built built = Build(structure, box, ground);
        DungeonCandidate candidate = preKit ? built.Candidate with { Layout = built.Candidate.Layout with { KitDrawn = null }, Walkable = built.Voxels } : built.Candidate;
        // Preserve exact generated Ancient build provenance: Ancient buildings' Stone + DungeonSurfaces.RuinMasonry
        // (Brick/Cobblestone/Planks-slot slabs) stay Unbreakable even after CaveMaterials.Underground remaps them to
        // Rubble/CaveLimestone, while modern diggers' Cobblestone portals, Brick monitor plinths, timber Planks caps,
        // and fill stay diggable (#11289 R11289-2, R11289-3, R11289-5).
        UndergroundCave cave = UnderCaves.Prepare(candidate, placement,
            isAncientMasonry: (i, j, k, block) => built.Ancient[(((k * SizeY) + j) * SizeX) + i]
                && (block == BlockId.Stone || DungeonSurfaces.RuinMasonry(block)));
        ushort[] materials = cave.Interior.Materials;
        for (int at = 0; at < materials.Length; at++)
        {
            if (!built.Authored[at]) materials[at] = CaveInterior.PassThrough;
        }

        if (built.Ramp is float[] ramp) SmoothRamp(ramp, cave.Interior);
        return cave;
    }

    /// <summary>
    /// The ramp drawn as a slope, not steps (#11385): its voxels and the air over it take their distance from its surface as
    /// their density, as the overworld's ground does. A box's voxels otherwise keep the face-centred density that draws each
    /// block's faces, and a metre's step of those is a wall to a body.
    /// </summary>
    private static void SmoothRamp(float[] ramp, CaveInterior interior)
    {
        for (int z = 0; z < SizeZ; z++)
        for (int x = 0; x < SizeX; x++)
        {
            float surface = ramp[(z * SizeX) + x];
            if (float.IsNaN(surface)) continue;
            for (int y = Math.Max(0, (int)MathF.Floor(surface) - RampReach); y <= (int)MathF.Floor(surface) + RampReach && y < SizeY; y++)
            {
                int at = interior.Index(x, y, z);
                if (interior.Materials[at] == CaveInterior.PassThrough) continue;
                interior.Densities[at] = MathF.Max(MathF.Abs(y + 0.5f - surface), RampLeastDensity);
            }
        }
    }

    /// <summary>One of an excavation's boxes: its voxels, modules and kit. The spoil fan is laid over the walked ground.</summary>
    internal static Built Build(CanyonStructure structure, int box, Func<double, double, double> ground)
    {
        ExcavationPlan plan = structure.Excavation ?? throw new InvalidOperationException($"{structure.Id} is not an excavation.");
        StructureBoxPlan boxPlan = structure.Boxes[box];
        ulong seed = CavePlacement.Mix(structure.Site.Seed ^ ((ulong)(box + 1) * 0x9E37_79B9_7F4A_7C15UL));
        Canvas canvas = new(seed);
        return boxPlan.Role switch
        {
            StructureBoxRole.Approach => Approach(structure, boxPlan, canvas, ground),
            StructureBoxRole.Spoil => Spoil(structure, boxPlan, canvas, ground),
            _ => Hall(structure, plan, canvas),
        };
    }

    /// <summary>The volume a box is built in, and which voxels it has authored.</summary>
    private sealed class Canvas(ulong seed)
    {
        internal DungeonVolume Volume { get; } = new(CavePlacement.BoxChunksX, CavePlacement.BoxChunksY, CavePlacement.BoxChunksZ, BlockId.Stone);
        internal bool[] Authored { get; } = new bool[SizeX * SizeY * SizeZ];
        internal bool[] Ancient { get; } = new bool[SizeX * SizeY * SizeZ];
        internal DungeonRandom Random { get; } = new(seed);
        internal ulong Seed => seed;

        internal static bool Inside(int x, int y, int z) => x >= 0 && x < SizeX && y >= 0 && y < SizeY && z >= 0 && z < SizeZ;

        internal bool IsAuthored(int x, int y, int z) => Inside(x, y, z) && Authored[(((z * SizeY) + y) * SizeX) + x];

        internal BlockId At(int x, int y, int z) => Volume.At(x, y, z);

        internal void Set(int x, int y, int z, BlockId block, bool ancient = false)
        {
            if (!Inside(x, y, z)) return;
            int at = (((z * SizeY) + y) * SizeX) + x;
            Authored[at] = true;
            Ancient[at] = ancient;
            Volume.Set(x, y, z, block);
        }

        internal void Fill(int x0, int y0, int z0, int x1, int y1, int z1, BlockId block)
        {
            for (int z = Math.Max(0, z0); z <= Math.Min(SizeZ - 1, z1); z++)
            for (int y = Math.Max(0, y0); y <= Math.Min(SizeY - 1, y1); y++)
            for (int x = Math.Max(0, x0); x <= Math.Min(SizeX - 1, x1); x++)
            {
                Set(x, y, z, block);
            }
        }

        /// <summary>Wraps every authored air voxel's unauthored neighbours in a shell: the structure's own wall against the ground.</summary>
        internal void Shell(Func<int, int, int, BlockId> material)
        {
            List<(int, int, int)> shell = [];
            for (int z = 0; z < SizeZ; z++)
            for (int y = 0; y < SizeY; y++)
            for (int x = 0; x < SizeX; x++)
            {
                if (!IsAuthored(x, y, z) || At(x, y, z) != BlockId.Air) continue;
                foreach ((int dx, int dy, int dz) in Neighbours)
                {
                    int nx = x + dx, ny = y + dy, nz = z + dz;
                    if (Inside(nx, ny, nz) && !IsAuthored(nx, ny, nz)) shell.Add((nx, ny, nz));
                }
            }

            foreach ((int x, int y, int z) in shell)
            {
                if (!IsAuthored(x, y, z)) Set(x, y, z, material(x, y, z));
            }
        }

        private static readonly (int, int, int)[] Neighbours = [(1, 0, 0), (-1, 0, 0), (0, 1, 0), (0, -1, 0), (0, 0, 1), (0, 0, -1)];
    }

    /// <summary>The approach: the portal at the wall's foot and the passage climbing behind it to the old ground.</summary>
    private static Built Approach(CanyonStructure structure, StructureBoxPlan box, Canvas canvas, Func<double, double, double> ground)
    {
        CanyonStructureSite site = structure.Site;
        int foot = Excavations.ApproachOutsideMetres, floor0 = Excavations.PortalFloorLocal, rise = site.Rise;
        int half = Excavations.PassageWidth / 2;
        int z0 = Middle - half, z1 = Middle + half;
        int climbFrom = foot + PassageLevelIn, climbTo = SizeX - PassageLevelTop;
        int FloorAt(int x) => x <= climbFrom ? floor0 : x >= climbTo ? floor0 + rise
            : floor0 + (int)Math.Floor(rise * (x - climbFrom) / (double)(climbTo - climbFrom));

        // The passage: five square, its roof's upper corners rounded off, from just outside the portal to the box's far face.
        for (int x = foot - FrameDepth; x < SizeX; x++)
        {
            int f = FloorAt(x);
            canvas.Fill(x, f, z0, x, f + Excavations.PassageHeight - 2, z1, BlockId.Air);
            canvas.Fill(x, f + Excavations.PassageHeight - 1, z0 + 1, x, f + Excavations.PassageHeight - 1, z1 - 1, BlockId.Air);
            // Its floor: the cut steps of the rock, a voxel under each tread.
            canvas.Fill(x, f - 1, z0, x, f - 1, z1, BlockId.Cobblestone);
        }

        // Props: a log post at each side and a plank cap across, every few metres past the portal.
        for (int x = foot + FrameDepth + PropSpacing; x < SizeX - 2; x += PropSpacing)
        {
            int f = FloorAt(x);
            canvas.Fill(x, f, z0, x, f + Excavations.PassageHeight - 2, z0, BlockId.Log);
            canvas.Fill(x, f, z1, x, f + Excavations.PassageHeight - 2, z1, BlockId.Log);
            canvas.Fill(x, f + Excavations.PassageHeight - 2, z0 + 1, x, f + Excavations.PassageHeight - 2, z1 - 1, BlockId.Planks);
        }

        // The passage's rock: cut stone against the ground, inside the wall only (out in the canyon's air the frame stands alone).
        canvas.Shell((x, y, z) => x < foot + FrameDepth ? BlockId.Air : BlockId.Stone);
        for (int z = 0; z < SizeZ; z++)
        for (int y = 0; y < SizeY; y++)
        for (int x = 0; x < foot + FrameDepth; x++)
        {
            // The shell's placeholder air outside the wall passes through again: only the frame stands out there.
            if (canvas.IsAuthored(x, y, z) && canvas.At(x, y, z) == BlockId.Air && (z < z0 || z > z1 || y < floor0 - 1 || y > floor0 + Excavations.PassageHeight))
            {
                canvas.Authored[(((z * SizeY) + y) * SizeX) + x] = false;
                canvas.Volume.Set(x, y, z, BlockId.Stone);
            }
        }

        // The portal: a dressed frame about a squared opening, a timber lintel, a threshold slab and two cut steps up to it on
        // the sluice channel's side; the spoil ramp (LayRamp) is banked up to it on the other.
        int pz0 = Middle - (PortalWidth / 2), pz1 = Middle + (PortalWidth / 2);
        int fx0 = foot - FrameDepth, fx1 = foot - 1;
        canvas.Fill(fx0, floor0 - 1, pz0 - FrameThickness, fx1, floor0 + PortalHeight + FrameThickness - 1, pz1 + FrameThickness, BlockId.Cobblestone);
        canvas.Fill(fx0, floor0, pz0, fx1 + 1, floor0 + PortalHeight - 1, pz1, BlockId.Air);
        canvas.Fill(fx0, floor0 + PortalHeight - 1, pz0, fx1, floor0 + PortalHeight - 1, pz1, BlockId.Log);
        canvas.Fill(fx0, floor0 - 1, pz0, fx1 + 1, floor0 - 1, pz1, BlockId.Cobblestone);
        int stepsTo = Middle + Excavations.RampAcrossFrom - 1;
        canvas.Fill(fx0 - (StepsOut / 2), floor0 - 2, pz0, fx0 - 1, floor0 - 2, stepsTo, BlockId.Cobblestone);
        canvas.Fill(fx0 - StepsOut, floor0 - 3, pz0, fx0 - (StepsOut / 2) - 1, floor0 - 3, stepsTo, BlockId.Cobblestone);

        // The sluice channel (#11327): a groove of dressed stone down the middle of the floor, from the passage's top out over
        // the threshold and down the steps, stepping with them, kerbed either side; the fill's slurry ran out down it.
        for (int x = fx0 - StepsOut; x < SizeX; x++)
        {
            int floorTop = x < fx0 - (StepsOut / 2) ? floor0 - 3 : x < fx0 ? floor0 - 2 : FloorAt(x) - 1;
            Channel(canvas, x, floorTop);
        }

        // The head of the spoil fan, before the portal; the rest lies in the spoil box.
        LayFan(structure, box, canvas, ground);
        float[] ramp = LayRamp(structure, box, canvas, ground, fx0, Middle + Excavations.RampAcrossFrom, Middle + Excavations.RampAcrossTo);

        Vector3 portal = new(foot - FrameDepth - 1, floor0, Middle + 0.5f);
        Vector3 top = new(SizeX - 1, floor0 + rise, Middle + 0.5f);
        // The diggers' dress over the portal (#11397), on the frame's outer face over the threshold's middle, facing out (-x).
        KitPlacement dress = new(KitPiece.DiggerPortal, new Vector3(fx0, floor0, Middle + 0.5f), MathF.PI / 2, Vector2.One, Vector2.Zero);
        DungeonLayout layout = new($"{structure.Id}-approach", canvas.Volume, portal, top, [])
        {
            Kit = [dress, dress with { Piece = KitPiece.DiggerPortalGlow }],
        };
        string readout = $"{structure.Id} approach: portal at the wall's foot in the diggers' bronze dress, passage climbing {rise} m to the old ground";
        return Finish(canvas, layout, readout) with { Ramp = ramp };
    }

    /// <summary>
    /// The ramp up to the portal's threshold (#11385): the spoil the water carried out, banked against the wall's foot beside
    /// the cut steps, from the canyon's floor up to the threshold, no steeper than <see cref="RampSlope"/>, and drawn as a slope
    /// (<see cref="SmoothRamp"/>): the steps' metre risers, on the smooth ground, are too steep for a body to walk. Bedded as
    /// the fan is, and the air over it the box's own. Returns its surface over each column it covers.
    /// </summary>
    private static float[] LayRamp(CanyonStructure structure, StructureBoxPlan box, Canvas canvas, Func<double, double, double> ground, int fx0, int pz0, int pz1)
    {
        float[] ramp = new float[SizeX * SizeZ];
        Array.Fill(ramp, float.NaN);
        int threshold = Excavations.PortalFloorLocal;
        for (int z = pz0; z <= pz1; z++)
        for (int x = fx0 - 1; x >= 0; x--)
        {
            // Over its whole run to the box's face, and on the canyon's floor where that stands over it, so its own voxels
            // draw the way in from the floor to the threshold (the walked floor can lie a metre off the ground it is laid on).
            Vector3 world = structure.Site.ToWorld(x + box.OffsetIn + 0.5, 0, z + box.OffsetAcross + 0.5);
            float floor = (float)ground(world.X, world.Z) - box.BaseY;
            float surface = Math.Min(threshold, Math.Max(threshold - (RampSlope * (fx0 - x - 0.5f)), floor));
            ramp[(z * SizeX) + x] = surface;
            int top = (int)MathF.Round(surface);
            for (int y = top - 1 - RampReach; y < top; y++) canvas.Set(x, y, z, y % 3 == 0 ? BlockId.Gravel : BlockId.Sand);
            for (int y = top; y <= top + RampReach; y++) canvas.Set(x, y, z, BlockId.Air);
        }

        return ramp;
    }

    /// <summary>The hall: dug out of the fill at the old ground, its buildings standing in it.</summary>
    private static Built Hall(CanyonStructure structure, ExcavationPlan plan, Canvas canvas)
    {
        int floor = Excavations.HallFloorLocal;
        int reach = plan.HallReach;
        double cx = reach / 2.0, rx = (reach / 2.0) + 2, cz = Middle, rz = Middle - 4;
        double wanderA = canvas.Random.Unit() * Math.PI * 2, wanderB = canvas.Random.Unit() * Math.PI * 2;
        double[] scallops = new double[Scallops];
        for (int k = 0; k < Scallops; k++) scallops[k] = ScallopLeast + (canvas.Random.Unit() * (ScallopMost - ScallopLeast));

        // The water's cut in the edge, metres outward: a scallop hollowed between each pair of ribs, its depth its own.
        double Scallop(double angle)
        {
            double u = (angle + Math.PI) / (2 * Math.PI) * Scallops;
            int k = (int)Math.Floor(u) % Scallops;
            return scallops[k] * (Math.Sin(Math.PI * (u - Math.Floor(u))) - ScallopRib);
        }

        // How far out toward the hall's edge a column lies (0 at its middle, 1 at its dug edge), its edge wandering a little.
        double Edge(double x, double z)
        {
            double angle = Math.Atan2(z - cz, x - cx);
            double wander = 1 + (HallWander / rz * (Math.Sin((3 * angle) + wanderA) + (0.5 * Math.Sin((7 * angle) + wanderB)))) + (Scallop(angle) / rz);
            double u = Math.Abs(x - cx) / (rx * wander), v = Math.Abs(z - cz) / (rz * wander);
            return Math.Pow(Math.Pow(u, 4) + Math.Pow(v, 4), 0.25);
        }

        int Ceiling(double s) => floor + Math.Max(HallWallHeight, (int)Math.Round(plan.HallHeight * Math.Sqrt(Math.Max(0, 1 - Math.Pow(s, 6)))));

        // The vault dug out of the fill, over the city's paving.
        int[,] roof = new int[SizeX, SizeZ];
        for (int z = 0; z < SizeZ; z++)
        for (int x = 0; x < SizeX; x++)
        {
            double s = Edge(x + 0.5, z + 0.5);
            roof[x, z] = s <= 1 ? Ceiling(s) : -1;
        }

        // Raised over the buildings, so their roofs stand clear (the diggers dug round their tops).
        foreach (ExcavatedBuilding b in plan.Buildings)
        {
            int top = SlabY(b.Storeys) + ClearOverBuilding;
            for (int z = (b.CellZ * Cell) - 2; z < ((b.CellZ + b.Depth) * Cell) + 2; z++)
            for (int x = (b.CellX * Cell) - 2; x < Math.Min(reach, ((b.CellX + b.Width) * Cell) + 2); x++)
            {
                if (x >= 0 && x < SizeX && z >= 0 && z < SizeZ && roof[x, z] >= 0) roof[x, z] = Math.Max(roof[x, z], top);
            }
        }

        // The arrival: the passage's last metres in from the box's near face, level with the hall's floor.
        int half = Excavations.PassageWidth / 2;
        for (int x = 0; x < Cell; x++)
        for (int z = Middle - half; z <= Middle + half; z++)
        {
            roof[x, z] = Math.Max(roof[x, z], floor + Excavations.PassageHeight - 1);
        }

        for (int z = 0; z < SizeZ; z++)
        for (int x = 0; x < SizeX; x++)
        {
            if (roof[x, z] < 0) continue;
            canvas.Fill(x, floor, z, x, Math.Min(SizeY - 2, roof[x, z]), z, BlockId.Air);
            // The hall's floor is the buried Ancient city's paving (overwritten below where diggers cut a sluice or hearth).
            canvas.Set(x, floor - 1, z, BlockId.Cobblestone, ancient: true);
        }

        // Pillars of fill left standing, flared at foot and head.
        foreach (FillPillar pillar in plan.Pillars)
        {
            for (int z = (int)(pillar.Z - pillar.Radius - 3); z <= pillar.Z + pillar.Radius + 3; z++)
            for (int x = (int)(pillar.X - pillar.Radius - 3); x <= pillar.X + pillar.Radius + 3; x++)
            {
                if (x < 0 || x >= SizeX || z < 0 || z >= SizeZ || roof[x, z] < 0) continue;
                double d = Math.Sqrt(((x + 0.5 - pillar.X) * (x + 0.5 - pillar.X)) + ((z + 0.5 - pillar.Z) * (z + 0.5 - pillar.Z)));
                for (int y = floor; y <= roof[x, z]; y++)
                {
                    double flare = Math.Max(0, 2.5 - Math.Min(y - floor, roof[x, z] - y)) * 1.2;
                    if (d <= pillar.Radius + flare) canvas.Set(x, y, z, Fill(y));
                }
            }
        }

        // The sluice channel's head, in from the way in (the fill went out down it as slurry: no spoil is left in the hall), and
        // the diggers' cold hearth beside it.
        for (int x = 0; x < ChannelIntoHall; x++) Channel(canvas, x, floor - 1);

        for (int z = Middle + HearthOff - HearthRadius - 1; z <= Middle + HearthOff + HearthRadius + 1; z++)
        for (int x = HearthIn - HearthRadius - 1; x <= HearthIn + HearthRadius + 1; x++)
        {
            double d = Math.Sqrt(((x - HearthIn) * (x - HearthIn)) + ((z - Middle - HearthOff) * (z - Middle - HearthOff)));
            if (d <= HearthRadius) canvas.Set(x, floor - 1, z, BlockId.BurntGround);
            else if (d <= HearthRadius + 1) canvas.Set(x, floor, z, BlockId.Cobblestone);
        }

        // The buildings, from the ruin kit.
        List<PlacedModule> placed = [];
        List<(int X, int Z, int Face)> doors = [];
        PlacedModule? vault = null;
        foreach (ExcavatedBuilding b in plan.Buildings)
        {
            (List<PlacedModule> modules, (int X, int Z, int Face)? door, PlacedModule? v) = BuildingModules(b, canvas.Random);
            placed.AddRange(modules);
            if (door is { } d) doors.Add(d);
            vault ??= v;
        }

        List<(int X, int Y, int Z, ModuleFace Face, SocketKind Kind)> joins = Joins(placed);
        (DungeonVolume building, IReadOnlyList<Vector3> lights, _) = ModularDungeon.StampRuin(placed, joins,
            CavePlacement.BoxChunksX, CavePlacement.BoxChunksY, CavePlacement.BoxChunksZ, canvas.Random);
        foreach (PlacedModule module in placed)
        {
            foreach ((int mx, int my, int mz) in module.Cells())
            {
                for (int z = mz * Cell; z < (mz + 1) * Cell; z++)
                for (int y = SlabY(my); y < SlabY(my) + Storey; y++)
                for (int x = mx * Cell; x < (mx + 1) * Cell; x++)
                {
                    BlockId cellBlock = building.At(x, y, z);
                    canvas.Set(x, y, z, cellBlock, ancient: cellBlock == BlockId.Stone || DungeonSurfaces.RuinMasonry(cellBlock));
                }
            }
        }

        // Each building's doorway onto the hall, through its outer wall on the ground storey.
        foreach ((int dxCell, int dzCell, int face) in doors)
        {
            (int sx, int sz) = face switch { 0 => (1, 0), 1 => (-1, 0), 2 => (0, 1), _ => (0, -1) };
            int centreX = (dxCell * Cell) + (Cell / 2), centreZ = (dzCell * Cell) + (Cell / 2), walked = Walked(0);
            for (int through = (Cell / 2) - 2; through <= (Cell / 2) + 1; through++)
            for (int across = -DoorHalf; across < DoorHalf; across++)
            {
                int x = sx != 0 ? centreX + (sx > 0 ? through : -through - 1) : centreX + across;
                int z = sz != 0 ? centreZ + (sz > 0 ? through : -through - 1) : centreZ + across;
                if (!Canvas.Inside(x, walked, z)) continue;
                canvas.Set(x, walked - 1, z, BlockId.Cobblestone, ancient: true);
                for (int y = walked; y < walked + DoorHeight; y++) canvas.Set(x, y, z, BlockId.Air);
            }
        }

        // The hall's own walls and roof: the burial fill's earth in beds of gravel, against the ground.
        canvas.Shell((x, y, z) => Fill(y));

        (IReadOnlyList<KitPlacement> kit, DungeonVolume drawn, IReadOnlyList<Vector3> relics) = DungeonKit.Fit(canvas.Volume, placed, lights, canvas.Seed);
        DungeonMoisture moisture = DungeonMoisture.Compute(canvas.Volume, placed, canvas.Seed);
        kit = [.. kit.Select(p => p with { Wet = moisture.At(DungeonKit.Probe(p)) })];
        // A relic still burning on the hall's floor beside each building's doorway: the hall's only light but the lantern's.
        List<KitPlacement> withRelics = [.. kit];
        // Its lights come first: a cave lights only its first few relics, and these are what show the hall.
        List<Vector3> hallRelics = [];
        foreach ((int dxCell, int dzCell, int face) in doors)
        {
            (int sx, int sz) = face switch { 0 => (1, 0), 1 => (-1, 0), 2 => (0, 1), _ => (0, -1) };
            float out_ = (Cell / 2f) + DoorRelicOut;
            // Beside the doorway, not in it: aside along the wall.
            Vector3 at = new((dxCell * Cell) + (Cell / 2f) + (sx * out_) + (sz * DoorRelicAside), SlabY(0), (dzCell * Cell) + (Cell / 2f) + (sz * out_) + (sx * DoorRelicAside));
            float turn = MathF.Atan2(-sx, -sz);
            withRelics.Add(new KitPlacement(KitPiece.Relic, at, turn, Vector2.One, Vector2.Zero));
            withRelics.Add(new KitPlacement(KitPiece.RelicGlow, at, turn, Vector2.One, Vector2.Zero));
            hallRelics.Add(at + new Vector3(0f, DungeonKit.GlowHeight, 0f));
        }

        // The diggers' last stand (#11399): a barricade across each doorway onto the hall, broken open from inside, its stones
        // fallen out into the hall; and the roundels they could reach on the ground storey pried out of their walls.
        foreach ((int dxCell, int dzCell, int face) in doors)
        {
            (int sx, int sz) = face switch { 0 => (1, 0), 1 => (-1, 0), 2 => (0, 1), _ => (0, -1) };
            Vector3 at = new((dxCell * Cell) + (Cell / 2f) + (sx * Cell / 2f), Walked(0), (dzCell * Cell) + (Cell / 2f) + (sz * Cell / 2f));
            withRelics.Add(new KitPlacement(KitPiece.DiggerBarricade, at, MathF.Atan2(-sx, -sz), Vector2.One, Vector2.Zero));
        }

        int robbed = 0;
        for (int i = 0; i < withRelics.Count; i++)
        {
            if (withRelics[i].Piece == KitPiece.WallRoundel && withRelics[i].Origin.Y < SlabY(RobbedStoreys))
            {
                withRelics[i] = withRelics[i] with { Piece = KitPiece.WallRoundelRobbed, Lit = false };
                robbed++;
            }
        }

        kit = withRelics;
        relics = [.. hallRelics, .. relics];
        Vector3 arrival = new(2f, floor, Middle + 0.5f);
        (int mxDoor, int mzDoor, int faceDoor) = doors.Count > 0 ? doors[0] : (2, Middle / Cell, 1);
        (int ox, int oz) = faceDoor switch { 0 => (1, 0), 1 => (-1, 0), 2 => (0, 1), _ => (0, -1) };
        Vector3 mouth = new((mxDoor * Cell) + (Cell / 2f) + (ox * Cell), floor, (mzDoor * Cell) + (Cell / 2f) + (oz * Cell));
        RuinSize size = plan.Buildings.Count >= 3 ? RuinSize.Large : RuinSize.Wing;
        (List<KitPlacement> works, bool monitor) = DiggerWorks(canvas, plan, doors, floor, (x, z) => x >= 0 && x < SizeX && z >= 0 && z < SizeZ && roof[x, z] >= 0);
        DungeonLayout layout = new($"{structure.Id}-hall", drawn, arrival, mouth, lights)
        {
            Kit = [.. kit, .. works],
            KitDrawn = drawn,
            Relics = relics,
            Modules = placed,
            Moisture = moisture,
            MossCards = KitMoss.Cards(kit, canvas.Seed),
            Drips = DungeonDrips.Marks(canvas.Volume, moisture, kit, canvas.Seed),
            RuinSize = size,
            RuinMouth = mouth,
            RuinVault = vault,
            RuinDoorways = ModularDungeon.Doorways(joins),
        };
        string readout = $"{structure.Id} hall: {plan.HallHeight} m vault, {plan.Buildings.Count} buildings ({placed.Count} modules, {kit.Count} kit pieces), {plan.Pillars.Count} pillars, {works.Count(w => w.Piece == KitPiece.DiggerTorchStandard)} torch standards, {works.Count(w => w.Piece == KitPiece.DiggerValveStand)} valve stands, {(monitor ? "a dead monitor" : "no monitor")}, {doors.Count} broken barricades, {robbed} robbed roundels, ruin life {size}";
        return Finish(canvas, layout, readout, placed, vault);
    }

    /// <summary>
    /// The gear the diggers left in the hall (#11397): torch standards either side of the way in, valve stands beside the
    /// sluice channel where their pipe crossed the floor, and a dead monitor aimed at the scalloped wall its jet cut, at the
    /// first spot round the hall (from an angle the seed picks) clear of the buildings, their doorways, the way in and the
    /// hearth. Each stands only on clear floor; whether the monitor found a place.
    /// </summary>
    private static (List<KitPlacement> Works, bool Monitor) DiggerWorks(Canvas canvas, ExcavationPlan plan, IReadOnlyList<(int X, int Z, int Face)> doors, int floor,
        Func<int, int, bool> dug)
    {
        List<KitPlacement> works = [];
        // Whether the floor is clear over a turned rectangle of the hall: solid underfoot and air to a height over every column.
        bool Clear(Vector2 at, Vector2 along, float back, float front, float aside, int height)
        {
            Vector2 across = new(-along.Y, along.X);
            for (float t = -back; t <= front; t += 0.5f)
            for (float u = -aside; u <= aside; u += 0.5f)
            {
                Vector2 p = at + (along * t) + (across * u);
                int x = (int)MathF.Floor(p.X), z = (int)MathF.Floor(p.Y);
                if (!Canvas.Inside(x, floor, z) || !dug(x, z) || canvas.At(x, floor - 1, z) == BlockId.Air) return false;
                for (int y = floor; y < floor + height; y++)
                {
                    if (canvas.At(x, y, z) != BlockId.Air) return false;
                }
            }

            return true;
        }

        foreach (float side in new[] { -1f, 1f })
        {
            Vector2 at = new(TorchIn, Middle + 0.5f + (side * TorchAside));
            if (!Clear(at, Vector2.UnitX, 0.5f, 0.5f, 0.5f, MonitorClearHeight)) continue;
            Vector3 foot = new(at.X, floor, at.Y);
            works.Add(new KitPlacement(KitPiece.DiggerTorchStandard, foot, 0f, Vector2.One, Vector2.Zero));
            works.Add(new KitPlacement(KitPiece.DiggerTorchGlow, foot, 0f, Vector2.One, Vector2.Zero));
        }

        foreach (float valveIn in ValvesIn)
        {
            // Its pipe runs along x, beside the channel on the side away from the way's middle.
            Vector2 at = new(valveIn, ChannelZ + 0.5f - ValveAside);
            if (!Clear(at, Vector2.UnitX, 1f, 1f, 0.4f, 2)) continue;
            works.Add(new KitPlacement(KitPiece.DiggerValveStand, new Vector3(at.X, floor, at.Y), 0f, Vector2.One, Vector2.Zero));
        }

        Vector2 centre = new(plan.HallReach / 2f, Middle + 0.5f), wayIn = new(0f, Middle + 0.5f), hearth = new(HearthIn, Middle + HearthOff);
        int first = (int)(CavePlacement.Mix(canvas.Seed ^ 0x3D15_70A5UL) % MonitorAims);
        for (int k = 0; k < MonitorAims; k++)
        {
            float angle = 2f * MathF.PI * ((first + k) % MonitorAims) / MonitorAims;
            Vector2 aim = new(MathF.Cos(angle), MathF.Sin(angle));
            // Out from the hall's middle to its dug wall.
            float reach = 0f;
            while (reach < SizeX && dug((int)MathF.Floor(centre.X + (aim.X * reach)), (int)MathF.Floor(centre.Y + (aim.Y * reach)))) reach += 0.5f;
            Vector2 at = centre + (aim * (reach - MonitorBack));
            if (reach <= MonitorBack + MonitorFootBack || Vector2.Distance(at, wayIn) < MonitorClearOfWayIn || Vector2.Distance(at, hearth) < MonitorClearOfHearth)
            {
                continue;
            }

            bool nearBuilding = plan.Buildings.Any(b => at.X > (b.CellX * Cell) - MonitorClearOfBuildings - MonitorFootFront
                && at.X < ((b.CellX + b.Width) * Cell) + MonitorClearOfBuildings + MonitorFootFront
                && at.Y > (b.CellZ * Cell) - MonitorClearOfBuildings - MonitorFootFront
                && at.Y < ((b.CellZ + b.Depth) * Cell) + MonitorClearOfBuildings + MonitorFootFront);
            bool nearDoor = doors.Any(d =>
            {
                (int sx, int sz) = d.Face switch { 0 => (1, 0), 1 => (-1, 0), 2 => (0, 1), _ => (0, -1) };
                Vector2 front = new((d.X * Cell) + (Cell / 2f) + (sx * Cell), (d.Z * Cell) + (Cell / 2f) + (sz * Cell));
                return Vector2.Distance(at, front) < MonitorClearOfDoors;
            });
            if (nearBuilding || nearDoor || !Clear(at, aim, MonitorFootBack, MonitorFootFront, MonitorFootAside, MonitorClearHeight)) continue;
            works.Add(new KitPlacement(KitPiece.DiggerMonitor, new Vector3(at.X, floor, at.Y), MathF.Atan2(-aim.X, -aim.Y), Vector2.One, Vector2.Zero));
            return (works, true);
        }

        return (works, false);
    }

    /// <summary>
    /// The sluice channel across one column of a floor whose top voxel is at a height: a groove with a dressed stone bed and
    /// kerbs, a metre to one side of the floor's middle line, so the way along the middle (where the passage and hall are
    /// arrived at) stays level.
    /// </summary>
    private static void Channel(Canvas canvas, int x, int top)
    {
        canvas.Set(x, top, ChannelZ, BlockId.Air);
        canvas.Set(x, top - 1, ChannelZ, BlockId.Stone);
        canvas.Set(x, top, ChannelZ - 1, BlockId.Stone);
        canvas.Set(x, top, ChannelZ + 1, BlockId.Stone);
    }

    /// <summary>The spoil box (#11327): the fan of washed-out fill over the canyon's floor before the portal.</summary>
    private static Built Spoil(CanyonStructure structure, StructureBoxPlan box, Canvas canvas, Func<double, double, double> ground)
    {
        int columns = LayFan(structure, box, canvas, ground);
        CanyonStructureSite site = structure.Site;
        float head = site.FootY - box.BaseY;
        Vector3 apex = new(SizeX - 1, head, Middle + 0.5f);
        KitPlacement? monitor = structure.Water is DiggerWaterWorks works ? FloorMonitor(structure, works, box, canvas, ground) : null;
        DungeonLayout layout = new($"{structure.Id}-spoil", canvas.Volume, apex, apex, [])
        {
            Kit = monitor is KitPlacement m ? [m] : [],
        };
        string readout = $"{structure.Id} spoil: fan over {columns} columns of the canyon's floor"
            + (monitor is null ? "" : ", a dead monitor on its plinth aimed at the wall");
        return Finish(canvas, layout, readout);
    }

    /// <summary>The floor monitor stands this far out before the portal's steps and this far aside of its line (#11398).</summary>
    private const int FloorMonitorOut = 20, FloorMonitorAside = 15;

    /// <summary>It is aimed at the wall this far aside of the portal's line.</summary>
    private const int FloorMonitorAimAside = 30;

    /// <summary>Its plinth reaches this far either side of it and this far before and behind it (its hose lies behind), a metre over the floor at least.</summary>
    private const float PlinthAside = 1.8f, PlinthFront = 1.4f, PlinthBack = 4.2f;

    /// <summary>
    /// The dead monitor on the canyon's floor where the diggers brought their water down (#11398): out before the portal on the
    /// side away from the flume's broken end, aimed at the wall beside the portal, on a plinth of dressed stone laid on the floor
    /// and the spoil over it. Null where its plinth would leave the box.
    /// </summary>
    private static KitPlacement? FloorMonitor(CanyonStructure structure, DiggerWaterWorks works, StructureBoxPlan box, Canvas canvas, Func<double, double, double> ground)
    {
        CanyonStructureSite site = structure.Site;
        Vector3 end = works.Flume[^1].From;
        double endAcross = ((end.X - site.OriginX) * site.Across.X) + ((end.Z - site.OriginZ) * site.Across.Z);
        int side = endAcross >= 0 ? -1 : 1;
        float t = -FrameDepth - StepsOut - FloorMonitorOut, a = side * FloorMonitorAside;
        Vector2 aim = Vector2.Normalize(new Vector2(0 - t, (side * FloorMonitorAimAside) - a));
        Vector2 back = -aim, aside = new(-aim.Y, aim.X);
        float cx = t - box.OffsetIn, cz = a - box.OffsetAcross;
        // The plinth's columns: those whose middles lie in its turned footprint.
        List<(int X, int Z)> footprint = [];
        int reach = (int)MathF.Ceiling(PlinthBack + PlinthAside);
        int highest = int.MinValue;
        for (int x = (int)cx - reach; x <= (int)cx + reach; x++)
        for (int z = (int)cz - reach; z <= (int)cz + reach; z++)
        {
            Vector2 d = new(x + 0.5f - cx, z + 0.5f - cz);
            float along = Vector2.Dot(d, back), across = Vector2.Dot(d, aside);
            if (along < -PlinthFront || along > PlinthBack || Math.Abs(across) > PlinthAside) continue;
            if (x < 0 || x >= SizeX || z < 0 || z >= SizeZ) return null;
            footprint.Add((x, z));
            Vector3 w = site.ToWorld(x + box.OffsetIn + 0.5, 0, z + box.OffsetAcross + 0.5);
            int surface = (int)Math.Round(ground(w.X, w.Z)) - box.BaseY;
            for (int y = SizeY - 1; y > surface; y--)
            {
                if (canvas.At(x, y - 1, z) != BlockId.Air && canvas.IsAuthored(x, y - 1, z))
                {
                    surface = y;
                    break;
                }
            }

            highest = Math.Max(highest, surface);
        }

        int top = highest + 1;
        if (top >= SizeY - 4) return null;
        foreach ((int x, int z) in footprint)
        {
            Vector3 w = site.ToWorld(x + box.OffsetIn + 0.5, 0, z + box.OffsetAcross + 0.5);
            for (int y = (int)Math.Round(ground(w.X, w.Z)) - box.BaseY - 1; y < top; y++) canvas.Set(x, y, z, BlockId.Brick);
        }

        return new KitPlacement(KitPiece.DiggerMonitor, new Vector3(cx, top, cz), MathF.Atan2(-aim.X, -aim.Y), Vector2.One, Vector2.Zero);
    }

    /// <summary>
    /// Lays the spoil fan's columns that fall in a box, and returns how many it raised. The fan is worked out whole, in the
    /// structure's frame, so the approach box and the spoil box lay the same fan where they meet:
    /// <list type="bullet">
    /// <item>From the foot of the portal's steps it spreads out over the canyon's floor, thickest at its head and thinning to
    /// nothing at its rim and sides, following the floor's own shape.</item>
    /// <item>A trench is cut through its head to the steps, so the way in stays open, and braided channels a metre deep wander
    /// across it further out, floored with gravel between bars of sand.</item>
    /// <item>It rises no more than a metre over two: a metre's step on the smooth ground draws as a slope too steep to walk
    /// (#11385), so each step has a level column above it, and its rim and the trench's sides are walked, never climbed.</item>
    /// </list>
    /// </summary>
    private static int LayFan(CanyonStructure structure, StructureBoxPlan box, Canvas canvas, Func<double, double, double> ground)
    {
        CanyonStructureSite site = structure.Site;
        int apexIn = -FrameDepth - StepsOut, reach = (int)Math.Ceiling(FanRadius);
        // The fan's columns in the frame: in from apexIn - reach to apexIn - 1, across from -reach to reach - 1, and a ring
        // of the bare floor about them.
        int tFrom = apexIn - reach - 1, vFrom = -reach - 1, nt = reach + 2, nv = (2 * reach) + 2;
        int[,] floorAt = new int[nt, nv], top = new int[nt, nv];
        bool[,] braid = new bool[nt, nv];
        double phase = CavePlacement.Mix(site.Seed ^ 0xB4A1_D5UL) % 6283 / 1000.0;
        for (int i = 0; i < nt; i++)
        for (int j = 0; j < nv; j++)
        {
            double t = tFrom + i + 0.5, v = vFrom + j + 0.5;
            Vector3 world = site.ToWorld(t, 0, v);
            floorAt[i, j] = (int)Math.Round(ground(world.X, world.Z));
            top[i, j] = floorAt[i, j];
            double outward = apexIn - t, r = Math.Sqrt((outward * outward) + (v * v)), angle = Math.Atan2(v, outward);
            if (outward <= 0 || r > FanRadius || Math.Abs(angle) > FanSpread) continue;
            // The trench through its head: no fill over the floor there.
            if (Math.Abs(v) < TrenchHalf * (1 - (outward / TrenchRun))) continue;
            double thickness = FanThickness * (1 - (r / FanRadius)) * (1 - Math.Pow(angle / FanSpread, 2));
            braid[i, j] = r > BraidsFrom && Math.Abs(Math.Sin((Braids / (2 * FanSpread) * Math.PI * angle) + (BraidWander * Math.Sin((r * 0.25) + phase) * Math.PI))) < BraidWidth;
            int raised = (int)Math.Round(thickness) - (braid[i, j] ? 1 : 0);
            if (raised > 0) top[i, j] += raised;
        }

        // Walked, never climbed: each column at most a metre over its neighbours and over the columns two away, never under
        // its floor.
        int At(int i, int j) => i < 0 || i >= nt || j < 0 || j >= nv ? int.MaxValue - 1 : top[i, j];
        for (bool changed = true; changed;)
        {
            changed = false;
            for (int i = 1; i < nt - 1; i++)
            for (int j = 1; j < nv - 1; j++)
            {
                int lowest = Math.Min(Math.Min(At(i - 1, j), At(i + 1, j)), Math.Min(At(i, j - 1), At(i, j + 1)));
                lowest = Math.Min(lowest, Math.Min(Math.Min(At(i - 2, j), At(i + 2, j)), Math.Min(At(i, j - 2), At(i, j + 2))));
                int most = Math.Max(floorAt[i, j], lowest + 1);
                if (top[i, j] > most) { top[i, j] = most; changed = true; }
            }
        }

        int columns = 0;
        for (int i = 1; i < nt - 1; i++)
        for (int j = 1; j < nv - 1; j++)
        {
            if (top[i, j] <= floorAt[i, j]) continue;
            int x = tFrom + i - box.OffsetIn, z = vFrom + j - box.OffsetAcross;
            if (x < 0 || x >= SizeX || z < 0 || z >= SizeZ) continue;
            columns++;
            // Bedded as the water laid it: sand with a bed of gravel every third metre, gravel on a braid's floor; a metre into
            // the floor, so no seam shows under it.
            for (int y = floorAt[i, j] - 1; y < top[i, j]; y++)
            {
                BlockId bed = (y == top[i, j] - 1 && braid[i, j]) || y % 3 == 0 ? BlockId.Gravel : BlockId.Sand;
                canvas.Set(x, y - box.BaseY, z, bed);
            }
        }

        return columns;
    }

    /// <summary>A storey's slab and its walked floor, box-local voxels (the kit's, as a tower's tiers lay them).</summary>
    internal static int SlabY(int storey) => (storey * Storey) + ModularDungeon.BaseY;

    internal static int Walked(int storey) => SlabY(storey) + 1;

    /// <summary>The fill's material at a height: earth, with a bed of gravel every few metres.</summary>
    private static BlockId Fill(int y) => y % FillBedEvery == 3 ? BlockId.Gravel : BlockId.Dirt;

    /// <summary>How many draws of a building's stairs, door and vault are tried before it settles for fewer storeys or no vault.</summary>
    private const int BuildingDraws = 24;

    /// <summary>
    /// A building's modules: a room in every cell of every storey but where a stair stands (one per storey change, checked
    /// against the kit's sockets so both its doors open into the building), the vault on the ground storey where it holds one,
    /// and its doorway onto the hall. Drawn again until every cell of it is reached from the doorway through the kit's joins:
    /// in a building two cells deep a stair or the vault can otherwise wall a storey in two.
    /// </summary>
    internal static (List<PlacedModule> Modules, (int X, int Z, int Face)? Door, PlacedModule? Vault) BuildingModules(ExcavatedBuilding b, DungeonRandom random)
    {
        for (int draw = 0; draw < BuildingDraws * 3; draw++)
        {
            // After a run of draws, settle for no vault, then for one storey fewer.
            int storeys = draw < BuildingDraws * 2 ? b.Storeys : Math.Max(1, b.Storeys - 1);
            bool vault = b.Vault && draw < BuildingDraws;
            if (Draw(b, storeys, vault, random) is { } drawn && Connected(drawn.Modules, drawn.Door)) return drawn;
        }

        // A last resort that always connects: one storey of rooms, the door on its near side.
        return Draw(b, 1, false, random) ?? ([], null, null);
    }

    private static (List<PlacedModule> Modules, (int X, int Z, int Face)? Door, PlacedModule? Vault)? Draw(ExcavatedBuilding b, int storeys, bool withVault, DungeonRandom random)
    {
        bool In(int x, int z) => x >= b.CellX && x < b.CellX + b.Width && z >= b.CellZ && z < b.CellZ + b.Depth;
        List<(int X, int Z, int Turns)> stairs = [];
        for (int s = 0; s < storeys - 1; s++)
        {
            List<(int X, int Z, int Turns)> options = [];
            for (int x = b.CellX; x < b.CellX + b.Width; x++)
            for (int z = b.CellZ; z < b.CellZ + b.Depth; z++)
            for (int t = 0; t < 4; t++)
            {
                if (stairs.Any(o => Math.Abs(o.X - x) + Math.Abs(o.Z - z) <= 1)) continue;
                PlacedModule stair = new(DungeonModules.Stair, t, x, s, z);
                if (stair.Sockets().All(k => In(k.X + ModularDungeon.Step(k.Face).X, k.Z + ModularDungeon.Step(k.Face).Z))) options.Add((x, z, t));
            }

            if (options.Count == 0) return null;
            stairs.Add(options[random.Range(0, options.Count - 1)]);
        }

        List<PlacedModule> modules = [];
        HashSet<(int, int, int)> taken = [];
        for (int s = 0; s < stairs.Count; s++)
        {
            PlacedModule stair = new(DungeonModules.Stair, stairs[s].Turns, stairs[s].X, s, stairs[s].Z);
            modules.Add(stair);
            foreach ((int, int, int) c in stair.Cells()) taken.Add(c);
        }

        // The door: a ground-storey cell on the outer wall toward the hall's way in (-x), else a side; never the half-dug one's back.
        List<(int X, int Z, int Face)> doors = [];
        for (int z = b.CellZ; z < b.CellZ + b.Depth; z++) doors.Add((b.CellX, z, 1));
        for (int x = b.CellX; x < b.CellX + b.Width && !b.HalfDug; x++)
        {
            doors.Add((x, b.CellZ, 3));
            doors.Add((x, b.CellZ + b.Depth - 1, 2));
        }

        doors.RemoveAll(d => taken.Contains((d.X, 0, d.Z)));
        if (doors.Count == 0) return null;
        // The near side first: a door on it whenever one is free.
        List<(int X, int Z, int Face)> near = [.. doors.Where(d => d.Face == 1)];
        (int X, int Z, int Face) door = near.Count > 0 ? near[random.Range(0, near.Count - 1)] : doors[random.Range(0, doors.Count - 1)];

        // The vault: a ground-storey cell whose one door opens into a room of the building, not the door's cell.
        PlacedModule? vault = null;
        if (withVault)
        {
            List<PlacedModule> options = [];
            for (int x = b.CellX; x < b.CellX + b.Width; x++)
            for (int z = b.CellZ; z < b.CellZ + b.Depth; z++)
            for (int t = 0; t < 4; t++)
            {
                if (taken.Contains((x, 0, z)) || (door.X == x && door.Z == z)) continue;
                PlacedModule candidate = new(DungeonModules.Vault, t, x, 0, z);
                (int X, int Y, int Z, ModuleFace Face, SocketKind Kind) socket = candidate.Sockets().Single();
                (int sx, int sz) = ModularDungeon.Step(socket.Face);
                int nx = x + sx, nz = z + sz;
                if (In(nx, nz) && !taken.Contains((nx, 0, nz))) options.Add(candidate);
            }

            if (options.Count == 0) return null;
            vault = options[random.Range(0, options.Count - 1)];
            modules.Add(vault);
            foreach ((int, int, int) c in vault.Cells()) taken.Add(c);
        }

        for (int s = 0; s < storeys; s++)
        for (int x = b.CellX; x < b.CellX + b.Width; x++)
        for (int z = b.CellZ; z < b.CellZ + b.Depth; z++)
        {
            if (taken.Contains((x, s, z))) continue;
            modules.Add(new PlacedModule(DungeonModules.Room, 0, x, s, z));
        }

        return (modules, door, vault);
    }

    /// <summary>Whether every cell of a building's modules is reached from its doorway's cell through the kit's joins and its modules' own cells.</summary>
    private static bool Connected(List<PlacedModule> modules, (int X, int Z, int Face)? door)
    {
        if (door is not { } d) return false;
        Dictionary<(int, int, int), PlacedModule> at = [];
        foreach (PlacedModule m in modules)
        {
            foreach ((int, int, int) c in m.Cells()) at[c] = m;
        }

        HashSet<(int X, int Y, int Z, ModuleFace Face)> sockets = [.. modules.SelectMany(m => m.Sockets()).Select(k => (k.X, k.Y, k.Z, k.Face))];
        HashSet<(int, int, int)> seen = [(d.X, 0, d.Z)];
        Queue<(int X, int Y, int Z)> open = new([(d.X, 0, d.Z)]);
        while (open.Count > 0)
        {
            (int x, int y, int z) = open.Dequeue();
            if (!at.TryGetValue((x, y, z), out PlacedModule? module)) continue;
            List<(int, int, int)> next = [.. module.Cells()];
            foreach (ModuleFace face in new[] { ModuleFace.North, ModuleFace.East, ModuleFace.South, ModuleFace.West })
            {
                (int sx, int sz) = ModularDungeon.Step(face);
                if (sockets.Contains((x, y, z, face)) && sockets.Contains((x + sx, y, z + sz, ModularDungeon.Opposite(face)))) next.Add((x + sx, y, z + sz));
            }

            foreach ((int, int, int) c in next)
            {
                if (at.ContainsKey(c) && seen.Add(c)) open.Enqueue(c);
            }
        }

        return at.Keys.All(seen.Contains);
    }

    /// <summary>Every pair of placed sockets that face each other across a cell boundary (as <see cref="TowerTiers"/> joins its modules).</summary>
    internal static List<(int X, int Y, int Z, ModuleFace Face, SocketKind Kind)> Joins(IReadOnlyList<PlacedModule> placed)
    {
        List<(int X, int Y, int Z, ModuleFace Face, SocketKind Kind)> joins = [];
        HashSet<(int X, int Y, int Z, ModuleFace Face, SocketKind Kind)> sockets = [.. placed.SelectMany(module => module.Sockets())];
        foreach (var socket in sockets.OrderBy(s => (s.Y, s.Z, s.X, s.Face)))
        {
            (int dx, int dz) = ModularDungeon.Step(socket.Face);
            var facing = (socket.X + dx, socket.Y, socket.Z + dz, ModularDungeon.Opposite(socket.Face), socket.Kind);
            if (socket.Face is ModuleFace.North or ModuleFace.East && sockets.Contains(facing)) joins.Add(socket);
        }

        return joins;
    }

    private static Built Finish(Canvas canvas, DungeonLayout layout, string readout, IReadOnlyList<PlacedModule>? placed = null, PlacedModule? vault = null)
    {
        DungeonCell arrival = new((int)layout.Arrival.X, (int)layout.Arrival.Y, (int)layout.Arrival.Z);
        IReadOnlyList<PlacedModule> modules = placed ?? [];
        DungeonPlan plan = new(canvas.Seed, 0, DungeonMix.Balanced, 1, arrival, arrival,
            [.. modules.Select(m => ModularDungeon.Floor(m, 0, 0))], vault is PlacedModule v ? ModularDungeon.Floor(v, 0, 0) : arrival);
        DungeonVolume drawn = layout.KitDrawn ?? canvas.Volume;
        return new Built(new DungeonCandidate(0, canvas.Seed, layout, plan, new DungeonVerdict(true, readout, 0), drawn), canvas.Authored, canvas.Ancient, readout, canvas.Volume);
    }
}
