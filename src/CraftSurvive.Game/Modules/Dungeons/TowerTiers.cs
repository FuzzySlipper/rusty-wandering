using System.Numerics;
using CraftSurvive.Game.Modules.Content;
using CraftSurvive.Game.Modules.Terrain;
using CraftSurvive.Game.Modules.WorldGen;

namespace CraftSurvive.Game.Modules.Dungeons;

/// <summary>
/// Builds one tier of a buried ancient tower (#11254) from its plan (<see cref="TowerInteriors"/>), in the walking session's
/// cave box, from the ruin kit: a ring of rooms on each storey about a stair core (the kit's stair flights), the ground floor's
/// vault (the cache) and its sealed gate, two lift shafts off the ring, a winding stair from each tier's top storey to the next
/// tier's lowest, and what became of the tier (a breach's earth, a choked core, a collapse's heap under its last floors).
/// The tower holds only its own masonry: everywhere else in the box passes through to the mountain
/// (<see cref="CaveInterior.PassThrough"/>), and the crown's breach opens it to the summit.
/// </summary>
internal static class TowerTiers
{
    private const int Cell = ModuleCanvas.CellSize, Storey = ModuleCanvas.StoreyHeight;
    private const int SizeX = CavePlacement.SizeX, SizeY = CavePlacement.SizeY, SizeZ = CavePlacement.SizeZ;
    private const int TopStorey = TowerInteriors.StoreysPerTier - 1;

    /// <summary>A lift shaft's open well stands this far in from its cell's sides (a 4 m well in an 8 m cell).</summary>
    private const int ShaftInset = 2;

    /// <summary>A doorway the tower cuts itself: as the kit's joins are (<c>ModularDungeon.Open</c>), two wide and three tall.</summary>
    private const int DoorHalf = 1, DoorHeight = 3;

    /// <summary>The winding stair between tiers: its steps, the headroom over each tread and the corbel under it.</summary>
    private const int SpiralSteps = 18, SpiralHeadroom = 4, SpiralCorbel = 2;

    /// <summary>The winding stair's walk round its cell (cell-local tread middles, anticlockwise from above), and where it starts and ends.</summary>
    private static readonly (int X, int Z)[] SpiralRing = [(2, 5), (3, 5), (4, 5), (5, 5), (5, 4), (5, 3), (5, 2), (4, 2), (3, 2), (2, 2), (2, 3), (2, 4)];
    private const int SpiralStart = 2;

    /// <summary>
    /// The rest between tiers in a lift shaft: a niche whose floor stands midway between a tier's top storey and the next
    /// tier's lowest (10 m apart), so no climb between rests is longer than a storey and a bit.
    /// </summary>
    internal static int SeamRestFeet => (Walked(TopStorey) + Walked(0) + SizeY) / 2;

    /// <summary>The ring cell the crown's breach opens down into, from the summit.</summary>
    private static readonly (int X, int Z) CrownBreach = (4, 6);

    /// <summary>The ring cells a breach's earth fills on each face (never those the stairs and shafts open into).</summary>
    private static (int X, int Z)[] BreachFill(UndergroundFace face) => face switch
    {
        UndergroundFace.PosX => [(7, 7)],
        UndergroundFace.NegX => [(4, 6), (4, 7)],
        UndergroundFace.PosZ => [(4, 7), (7, 7)],
        _ => [(7, 5)],
    };

    /// <summary>A sky lobby's second storey is open over its first, except where the stairs land on it.</summary>
    private const int LobbyOpenStorey = 1;
    private static readonly (int X, int Z)[] LobbyBalcony = [(5, 7), (6, 7)];

    /// <summary>A storey's slab, its walked floor and its ceiling, box-local voxels (the kit's: <c>ModularDungeon.BaseY</c>).</summary>
    internal static int SlabY(int storey) => (storey * Storey) + ModularDungeon.BaseY;

    internal static int Walked(int storey) => SlabY(storey) + 1;

    internal static int CeilingY(int storey) => SlabY(storey) + Storey - 1;

    /// <summary>A tier's voxels and which of them the tower holds (the rest pass through), and its layout for dressing.</summary>
    internal sealed record Built(DungeonCandidate Candidate, bool[] Authored, string Readout);

    /// <summary>A tier made ready for the walking session: prepared as a cave is, its unheld voxels passing through to the mountain.</summary>
    /// <param name="gateLeadsOut">Whether the tower has an underway (#11260): its gate's shell then has the way out behind it.</param>
    internal static UndergroundCave Prepare(TowerInterior tower, int index, CavePlacement placement, bool gateLeadsOut = false)
    {
        Built built = Build(tower, index, gateLeadsOut);
        UndergroundCave cave = UnderCaves.Prepare(built.Candidate, placement,
            isAncientMasonry: (i, j, k, block) => built.Authored[(((k * SizeY) + j) * SizeX) + i]
                && (block == BlockId.Stone || DungeonSurfaces.RuinMasonry(block)));
        ushort[] materials = cave.Interior.Materials;
        for (int at = 0; at < materials.Length; at++)
        {
            if (!built.Authored[at]) materials[at] = CaveInterior.PassThrough;
        }

        return cave;
    }

    /// <summary>One tier's voxels, modules and kit.</summary>
    internal static Built Build(TowerInterior tower, int index, bool gateLeadsOut = false)
    {
        TowerTier tier = tower.Tiers[index];
        ulong seed = CavePlacement.Mix(tower.Seed ^ ((ulong)(index + 1) * 0x9E37_79B9_7F4A_7C15UL));
        DungeonRandom random = new(seed);
        bool Linked(int upper, TowerLinkKind kind, int shaft = -1) =>
            tower.Links.Any(l => l.Upper == upper && l.Kind == kind && (shaft < 0 || l.Shaft == shaft));
        bool stairDown = Linked(index, TowerLinkKind.Stair), stairUp = Linked(index + 1, TowerLinkKind.Stair);
        bool dropDown = Linked(index, TowerLinkKind.Drop), dropIn = Linked(index + 1, TowerLinkKind.Drop);
        int lo = tier.Role == TowerTierRole.Ground ? tower.GroundStorey : 0;
        int hi = tier.Role == TowerTierRole.Crown ? Math.Clamp(tier.FloorsStanding, 1, TowerInteriors.StoreysPerTier) - 1 : TopStorey;
        lo = Math.Min(lo, hi);

        DungeonVolume volume = new(CavePlacement.BoxChunksX, CavePlacement.BoxChunksY, CavePlacement.BoxChunksZ, BlockId.Stone);
        bool[] authored = new bool[SizeX * SizeY * SizeZ];
        void Author(int x0, int y0, int z0, int x1, int y1, int z1)
        {
            for (int z = Math.Max(0, z0); z <= Math.Min(SizeZ - 1, z1); z++)
            for (int y = Math.Max(0, y0); y <= Math.Min(SizeY - 1, y1); y++)
            for (int x = Math.Max(0, x0); x <= Math.Min(SizeX - 1, x1); x++)
            {
                authored[(((z * SizeY) + y) * SizeX) + x] = true;
            }
        }

        void Fill(int x0, int y0, int z0, int x1, int y1, int z1, BlockId block)
        {
            if (x0 > x1 || y0 > y1 || z0 > z1) return;
            Author(x0, y0, z0, x1, y1, z1);
            volume.Fill(new DungeonCell(Math.Max(0, x0), Math.Max(0, y0), Math.Max(0, z0)),
                new DungeonCell(Math.Min(SizeX - 1, x1), Math.Min(SizeY - 1, y1), Math.Min(SizeZ - 1, z1)), block);
        }

        // Inside a cell's walls (the kit's walls are its outermost voxels).
        void Inside((int X, int Z) cell, int y0, int y1, BlockId block) =>
            Fill((cell.X * Cell) + 1, y0, (cell.Z * Cell) + 1, (cell.X * Cell) + Cell - 2, y1, (cell.Z * Cell) + Cell - 2, block);

        // The tower's mass: its footprint from the box's floor to the top (the crown's to a roof over its last storey), stone
        // until its rooms are laid in it.
        int massTop = tier.Role == TowerTierRole.Crown ? CeilingY(hi) + 1 : SizeY - 1;
        (int X, int Z)[] footprint = [.. TowerLayout.Ring, TowerLayout.StairEven, TowerLayout.StairOdd, .. TowerLayout.ShaftCells];
        foreach ((int cx, int cz) in footprint)
        {
            Author(cx * Cell, 0, cz * Cell, (cx * Cell) + Cell - 1, massTop, (cz * Cell) + Cell - 1);
        }

        // What became of it: which storeys keep their rooms, where the earth came in, and a collapse's heap.
        bool collapsed = tier.State == TowerTierState.Collapsed, choked = tier.State == TowerTierState.Choked;
        int standingFrom = collapsed ? Math.Max(lo + 1, hi - Math.Clamp(tier.FloorsStanding, 1, hi - lo) + 1) : lo;
        int heapStorey = collapsed ? Math.Clamp(lo + (int)Math.Round(tier.FillShare * (standingFrom - lo)), lo, standingFrom - 1) : lo;
        HashSet<(int X, int Z)> breachCells = tier.State == TowerTierState.Breached && tier.BreachFace is UndergroundFace face ? [.. BreachFill(face)] : [];
        int breachBelow = lo + (TowerInteriors.StoreysPerTier - tier.FloorsStanding);
        bool stairs = tier.StairStands && !collapsed && !choked;

        List<PlacedModule> placed = [];
        HashSet<(int X, int Y, int Z)> taken = [];
        void Place(DungeonModuleShape shape, int turns, (int X, int Z) cell, int storey)
        {
            PlacedModule module = new(shape, turns, cell.X, storey, cell.Z);
            if (module.Cells().Any(taken.Contains)) return;
            placed.Add(module);
            foreach ((int, int, int) c in module.Cells()) taken.Add(c);
        }

        PlacedModule? vault = null;
        if (tier.Role == TowerTierRole.Ground)
        {
            Place(DungeonModules.Vault, 0, TowerLayout.VaultCell(lo), lo);
            vault = placed[^1];
        }

        for (int s = lo; s <= hi; s++)
        {
            if (stairs && s < hi)
            {
                if (s % 2 == 0) Place(DungeonModules.Stair, 0, TowerLayout.StairEven, s);
                else Place(DungeonModules.Stair, 2, TowerLayout.StairOdd, s);
            }

            if (s < standingFrom) continue;
            foreach ((int X, int Z) cell in TowerLayout.Ring)
            {
                if (s < breachBelow && breachCells.Contains(cell)) continue;
                Place(DungeonModules.Room, 0, cell, s);
            }

            if (collapsed || choked) continue;
            foreach ((int X, int Z) core in new[] { TowerLayout.StairEven, TowerLayout.StairOdd })
            {
                // The odd flight's cell holds the winding stair between tiers on the top and lowest storeys, and the drop's
                // hole on the lowest over a collapsed tier.
                bool spiral = core == TowerLayout.StairOdd && ((s == TopStorey && stairUp) || (s == 0 && stairDown));
                bool hole = core == TowerLayout.StairOdd && s == 0 && dropDown;
                if (!spiral && !hole) Place(DungeonModules.Room, 0, core, s);
            }
        }

        // The modules stamped and joined wherever two sockets face each other.
        List<(int X, int Y, int Z, ModuleFace Face, SocketKind Kind)> joins = Joins(placed);
        (DungeonVolume building, IReadOnlyList<Vector3> lights, _) = ModularDungeon.StampRuin(placed, joins,
            CavePlacement.BoxChunksX, CavePlacement.BoxChunksY, CavePlacement.BoxChunksZ, random);
        foreach (PlacedModule module in placed)
        {
            foreach ((int cx, int cy, int cz) in module.Cells())
            {
                for (int z = cz * Cell; z < (cz + 1) * Cell; z++)
                for (int y = SlabY(cy); y < SlabY(cy) + Storey; y++)
                for (int x = cx * Cell; x < (cx + 1) * Cell; x++)
                {
                    volume.Set(x, y, z, building.At(x, y, z));
                }
            }
        }

        // A breach's earth across its lower storeys; a choked core's earth the tier's height.
        foreach ((int X, int Z) cell in breachCells)
        {
            Inside(cell, SlabY(lo), CeilingY(Math.Min(hi, breachBelow - 1)), BlockId.Dirt);
        }

        if (choked)
        {
            Inside(TowerLayout.StairEven, SlabY(lo), CeilingY(hi), BlockId.Dirt);
            Inside(TowerLayout.StairOdd, SlabY(lo), CeilingY(hi), BlockId.Dirt);
        }

        // A collapse: its fallen floors a heap to the heap storey's floor, open over it to its last standing floors, and its
        // core open from the heap up through them (to the tier above, when that one's well drops into it).
        if (collapsed)
        {
            (int X, int Z)[] fallen = [.. TowerLayout.Ring, TowerLayout.StairEven, TowerLayout.StairOdd];
            foreach ((int X, int Z) cell in fallen)
            {
                Inside(cell, 1, SlabY(heapStorey), BlockId.Gravel);
                Inside(cell, Walked(heapStorey), SlabY(standingFrom) - 1, BlockId.Air);
            }

            // The ring's cells over the heap are one hall: their walls fell with the floors.
            int x0 = TowerLayout.Ring.Min(c => c.X) * Cell, x1 = (TowerLayout.Ring.Max(c => c.X) * Cell) + Cell - 1;
            int z0 = TowerLayout.Ring.Min(c => c.Z) * Cell, z1 = (TowerLayout.Ring.Max(c => c.Z) * Cell) + Cell - 1;
            Fill(x0 + 1, Walked(heapStorey), z0 + 1, x1 - 1, SlabY(standingFrom) - 1, z1 - 1, BlockId.Air);
            int wellTop = dropIn ? SizeY - 1 : CeilingY(hi);
            Inside(TowerLayout.StairEven, Walked(heapStorey), wellTop, BlockId.Air);
            Inside(TowerLayout.StairOdd, Walked(heapStorey), wellTop, BlockId.Air);
        }

        // A sky lobby: its second storey open over its first, but for the stairs' landings.
        if (tier.Role == TowerTierRole.Lobby && LobbyOpenStorey <= hi)
        {
            foreach ((int X, int Z) cell in TowerLayout.Ring.Where(c => !LobbyBalcony.Contains(c)))
            {
                Inside(cell, CeilingY(LobbyOpenStorey - 1), SlabY(LobbyOpenStorey), BlockId.Air);
            }
        }

        // The lift shafts: a well the tier's height, plugged where it is jammed, a doorway onto the ring on each storey that stands.
        for (int shaft = 0; shaft < TowerLayout.ShaftCells.Length; shaft++)
        {
            (int sx, int sz) = TowerLayout.ShaftCells[shaft];
            int bottom = Linked(index, TowerLinkKind.Shaft, shaft) ? 0 : Walked(lo);
            int top = Linked(index + 1, TowerLinkKind.Shaft, shaft) ? SizeY - 1 : CeilingY(hi) - 1;
            Fill((sx * Cell) + ShaftInset, bottom, (sz * Cell) + ShaftInset, (sx * Cell) + Cell - 1 - ShaftInset, top, (sz * Cell) + Cell - 1 - ShaftInset, BlockId.Air);
            int doorsFrom = collapsed ? heapStorey : lo;
            for (int s = doorsFrom; s <= hi; s++)
            {
                if (collapsed && s > heapStorey && s < standingFrom) continue;
                Door(volume, Author, TowerLayout.ShaftCells[shaft], TowerLayout.ShaftDoors[shaft], s);
                Landing(volume, Author, shaft, s);
            }

            Rungs(volume, Author, index, shaft, lo, hi, top == SizeY - 1, Linked(index, TowerLinkKind.Shaft, shaft), bottom, top);
        }

        // The winding stair between tiers, in the odd flight's cell: up from this tier's top storey, or on from the one below.
        if (stairUp) Spiral(volume, Author, 0);
        if (stairDown) Spiral(volume, Author, SizeY);

        // The well over a collapsed tier below: the odd flight's cell on the lowest storey, open down through the box's floor.
        if (dropDown)
        {
            int from = collapsed ? Walked(heapStorey) : CeilingY(lo) - 1;
            Inside(TowerLayout.StairOdd, 0, from, BlockId.Air);
            if (!collapsed) Door(volume, Author, TowerLayout.StairOdd, (TowerLayout.StairOdd.X, TowerLayout.StairOdd.Z + 1), lo);
        }

        // The crown's breach: from its last storey up through the summit.
        if (tier.Role == TowerTierRole.Crown)
        {
            Inside(CrownBreach, CeilingY(hi), SizeY - 1, BlockId.Air);
        }

        // The ground floor's gate: a doorway in the ring's outer wall with the shell behind it, and behind that, where the tower
        // has an underway, the way out to it (#11260); the shell opens from inside only (TowerGates).
        if (tier.Role == TowerTierRole.Ground)
        {
            Gate(volume, Author, tower.Gate.Face, lo, gateLeadsOut);
        }

        (IReadOnlyList<KitPlacement> kit, DungeonVolume drawn, IReadOnlyList<Vector3> relics) = DungeonKit.Fit(volume, placed, lights, seed);
        DungeonMoisture moisture = DungeonMoisture.Compute(volume, placed, seed);
        kit = [.. kit.Select(p => p with { Wet = moisture.At(DungeonKit.Probe(p)) })];
        if (tier.Role == TowerTierRole.Ground)
        {
            // The cache: a sealed Ancient container in the vault's middle, its seal toward the vault's door (#11254).
            Vector3 cache = CacheOrigin(tower);
            kit = [.. kit, new KitPlacement(KitPiece.TowerCache, cache, 0f, Vector2.One, Vector2.Zero),
                new KitPlacement(KitPiece.TowerCacheSeal, cache, 0f, Vector2.One, Vector2.Zero)];
        }
        (int mx, int mz) = TowerLayout.Ring[1];
        int mouthStorey = collapsed ? heapStorey : lo;
        Vector3 mouth = new((mx * Cell) + (Cell / 2f), Walked(mouthStorey), (mz * Cell) + (Cell / 2f));
        RuinSize size = tier.Life switch { TowerLife.Shell => RuinSize.Shell, TowerLife.Wing => RuinSize.Wing, _ => RuinSize.Large };
        DungeonLayout layout = new($"tower-{tower.Crown.Index}-{index}", drawn, mouth, mouth + new Vector3(0.5f, 0f, 0f), lights)
        {
            Kit = kit,
            KitDrawn = drawn,
            Relics = relics,
            Modules = placed,
            Moisture = moisture,
            // Moss where the kit is dampest; none of the cave ruins' vines, ivy and mounds, which grow from a cave's light and
            // water and would bury a sealed tower's masonry.
            MossCards = KitMoss.Cards(kit, seed),
            Drips = DungeonDrips.Marks(volume, moisture, kit, seed),
            RuinSize = size,
            RuinMouth = mouth,
            RuinVault = vault,
            RuinDoorways = ModularDungeon.Doorways(joins),
        };
        DungeonCell arrival = new((int)mouth.X, (int)mouth.Y, (int)mouth.Z);
        DungeonPlan plan = new(seed, 0, DungeonMix.Balanced, hi - lo + 1, arrival, arrival,
            [.. placed.Select(m => ModularDungeon.Floor(m, 0, 0))], vault is PlacedModule v ? ModularDungeon.Floor(v, 0, 0) : arrival);
        string readout = $"{tower.Id} tier {index} ({tier.Role}, {tier.State}): storeys {lo}-{hi}, {placed.Count} modules, {kit.Count} kit pieces";
        return new Built(new DungeonCandidate(0, seed, layout, plan, new DungeonVerdict(true, readout, 0), drawn), authored, readout);
    }

    /// <summary>
    /// Where the cache's kit piece stands in the ground floor's tier (layout metres: its vault cell's middle, at the bottom of
    /// the ground floor's slab, the kit's frame), which is the plan's cache (<see cref="TowerInterior.Cache"/>) less the box's corner.
    /// </summary>
    internal static Vector3 CacheOrigin(TowerInterior tower)
    {
        (int vx, int vz) = TowerLayout.VaultCell(tower.GroundStorey);
        return new Vector3((vx * Cell) + (Cell / 2f), SlabY(tower.GroundStorey), (vz * Cell) + (Cell / 2f));
    }

    /// <summary>
    /// A shaft's maintenance rungs (#11254): a stone stack 2 m square in the corner of its well by the ring's doorway, with a
    /// notch for a body on every storey and at every seam between tiers. Climbing is a vertical rail up the face in front,
    /// stepping onto its top (<c>PlayerClimb</c>), and a rest is only on the ground (<c>PlayerStamina</c>), so each notch is the
    /// top of the face climbed from the one below: the notches go round the stack's four columns, one column a rest, each
    /// column open from its notch's floor up past the next notch's head. Rests stand a storey apart, 6 m (5 m about a seam),
    /// within a starting body's bar of stamina; on every storey with a doorway, that storey's notch reaches its sill by the
    /// doorway's <see cref="Landing(int)"/>.
    /// </summary>
    private static void Rungs(DungeonVolume volume, Action<int, int, int, int, int, int> author, int tier, int shaft, int lo, int hi,
        bool up, bool down, int bottom, int top)
    {
        (int X, int Z)[] stack = Chimney(shaft);
        foreach ((int x, int z) in stack)
        {
            author(x, bottom, z, x, top, z);
            volume.Fill(new DungeonCell(x, bottom, z), new DungeonCell(x, top, z), BlockId.Stone);
        }

        void Window(int rest, int feet, int nextFeet)
        {
            (int x, int z) = stack[rest % stack.Length];
            int from = Math.Max(0, feet), to = Math.Min(SizeY - 1, nextFeet + 1);
            if (from > to) return;
            volume.Fill(new DungeonCell(x, from, z), new DungeonCell(x, to, z), BlockId.Air);
        }

        for (int s = lo; s <= hi; s++)
        {
            int next = s < hi ? Walked(s + 1) : s == TopStorey && up ? SeamRestFeet : Walked(s) + 1;
            Window(Rest(tier, s), Walked(s), next);
        }

        // The seam's rest, from the top storey's on into the tier above; the tier above carves its part over its own floor.
        if (up)
        {
            Window(Rest(tier, TowerInteriors.StoreysPerTier), SeamRestFeet, Walked(0) + SizeY);
        }

        if (down)
        {
            Window(Rest(tier - 1, TowerInteriors.StoreysPerTier), SeamRestFeet - SizeY, Walked(0));
        }
    }

    /// <summary>A rest's place in a shaft's round of notches: eleven a tier (its ten storeys and its seam), counted from the ground floor's tier.</summary>
    private static int Rest(int tier, int storey) => (tier * (TowerInteriors.StoreysPerTier + 1)) + storey;

    /// <summary>
    /// A shaft's rung stack, box-local cells in the order its notches go round: the first two by the doorway's side of the
    /// well (the second beside the doorway's sill), the last two across the well from it.
    /// </summary>
    internal static (int X, int Z)[] Chimney(int shaft) =>
        [ShaftLocal(shaft, 4, 4), ShaftLocal(shaft, 5, 4), ShaftLocal(shaft, 5, 5), ShaftLocal(shaft, 4, 5)];

    /// <summary>
    /// The landing by a shaft's doorway on a storey (#11254), box-local cells: whichever of the rung stack's columns holds
    /// that storey's notch, a way from it onto the doorway's sill. The column beside the sill steps straight onto it; the
    /// stack's inner column onto a ledge of two stones along the doorway's wall in the well (<c>Ledge</c>, their tops at the
    /// storey's floor); its two far columns into a passage cut in the shaft cell's walls behind the stack and round onto the sill
    /// (<c>Passage</c>, the doorway's height). A collapse keeps doorways only on its heap and its last floors, so without these
    /// a climber whose notch there stands in the wrong column could not leave the shaft.
    /// </summary>
    internal static ((int X, int Z)[] Ledge, (int X, int Z)[] Passage) Landing(int shaft) =>
        ([ShaftLocal(shaft, 4, 3), ShaftLocal(shaft, 5, 3)],
         [ShaftLocal(shaft, 4, 6), ShaftLocal(shaft, 5, 6), ShaftLocal(shaft, 6, 6), ShaftLocal(shaft, 6, 5)]);

    /// <summary>
    /// A box-local cell in a shaft's cell: <paramref name="toward"/> runs to its doorway (5 the well's last, 6 the wall the
    /// doorway goes through), <paramref name="across"/> along the doorway's wall (the doorway at 3-4).
    /// </summary>
    private static (int X, int Z) ShaftLocal(int shaft, int toward, int across)
    {
        (int sx, int sz) = TowerLayout.ShaftCells[shaft];
        (int dx, int dz) = (Math.Sign(TowerLayout.ShaftDoors[shaft].X - sx), Math.Sign(TowerLayout.ShaftDoors[shaft].Z - sz));
        return dx != 0
            ? ((sx * Cell) + (dx > 0 ? toward : Cell - 1 - toward), (sz * Cell) + across)
            : ((sx * Cell) + across, (sz * Cell) + (dz > 0 ? toward : Cell - 1 - toward));
    }

    /// <summary>Lays a shaft's <see cref="Landing(int)"/> on a storey: the ledge's stones under its floor, the passage cut to the doorway's height.</summary>
    private static void Landing(DungeonVolume volume, Action<int, int, int, int, int, int> author, int shaft, int storey)
    {
        int floor = Walked(storey);
        ((int X, int Z)[] ledge, (int X, int Z)[] passage) = Landing(shaft);
        foreach ((int x, int z) in ledge)
        {
            author(x, floor - 1, z, x, floor - 1, z);
            volume.Set(x, floor - 1, z, BlockId.Cobblestone);
        }

        foreach ((int x, int z) in passage)
        {
            author(x, floor - 1, z, x, floor + DoorHeight - 1, z);
            if (volume.At(x, floor - 1, z) == BlockId.Air) volume.Set(x, floor - 1, z, BlockId.Cobblestone);
            for (int y = floor; y < floor + DoorHeight; y++) volume.Set(x, y, z, BlockId.Air);
        }
    }

    /// <summary>Every pair of placed sockets that face each other across a cell boundary, as the kit's hand-placed dungeons join them.</summary>
    private static List<(int X, int Y, int Z, ModuleFace Face, SocketKind Kind)> Joins(IReadOnlyList<PlacedModule> placed)
    {
        List<(int X, int Y, int Z, ModuleFace Face, SocketKind Kind)> joins = [];
        HashSet<(int X, int Y, int Z, ModuleFace Face, SocketKind Kind)> sockets = [.. placed.SelectMany(module => module.Sockets())];
        foreach (var socket in sockets.OrderBy(s => (s.Y, s.Z, s.X, s.Face)))
        {
            (int dx, int dz) = ModularDungeon.Step(socket.Face);
            var facing = (socket.X + dx, socket.Y, socket.Z + dz, ModularDungeon.Opposite(socket.Face), socket.Kind);
            if (socket.Face is ModuleFace.North or ModuleFace.East && sockets.Contains(facing))
            {
                joins.Add(socket);
            }
        }

        return joins;
    }

    /// <summary>
    /// A doorway from one cell into its neighbour on a storey, through the wall between (the stone of a shaft's cell and the
    /// room's wall), two wide and three tall at the storey's walked floor, with floor under it.
    /// </summary>
    private static void Door(DungeonVolume volume, Action<int, int, int, int, int, int> author, (int X, int Z) from, (int X, int Z) into, int storey)
    {
        int dx = Math.Sign(into.X - from.X), dz = Math.Sign(into.Z - from.Z);
        int floor = Walked(storey);
        int centreX = (from.X * Cell) + (Cell / 2), centreZ = (from.Z * Cell) + (Cell / 2);
        // From the well's (or room's) inside edge to the far side of the neighbour's wall.
        int near = (Cell / 2) - ShaftInset, far = (Cell / 2) + 1;
        for (int through = near; through <= far; through++)
        for (int across = -DoorHalf; across < DoorHalf; across++)
        {
            int x = dx != 0 ? centreX + (dx > 0 ? through : -through - 1) : centreX + across;
            int z = dz != 0 ? centreZ + (dz > 0 ? through : -through - 1) : centreZ + across;
            author(x, floor - 1, z, x, floor + DoorHeight - 1, z);
            if (volume.At(x, floor - 1, z) == BlockId.Air) volume.Set(x, floor - 1, z, BlockId.Cobblestone);
            for (int y = floor; y < floor + DoorHeight; y++) volume.Set(x, y, z, BlockId.Air);
        }
    }

    /// <summary>
    /// The winding stair from a tier's top storey to the next tier's lowest, in the odd flight's cell, laid as the kit lays a
    /// ledge (corbels, then headroom, then treads). <paramref name="shift"/> is how far this box's floor stands above the lower
    /// tier's: 0 laying the lower part, a box's height laying the upper.
    /// </summary>
    private static void Spiral(DungeonVolume volume, Action<int, int, int, int, int, int> author, int shift)
    {
        (int cx, int cz) = TowerLayout.StairOdd;
        int ox = cx * Cell, oz = cz * Cell;
        int foot = Walked(TopStorey), head = Walked(0) + SizeY;
        int rises = head - foot;
        (int X, int Feet, int Z)[] steps = [.. Enumerable.Range(0, SpiralSteps + 1).Select(i =>
        {
            (int x, int z) = SpiralRing[(SpiralStart + i) % SpiralRing.Length];
            return (ox + x, foot + (int)Math.Round(i * rises / (double)SpiralSteps), oz + z);
        })];

        void Set(int x, int y, int z, BlockId block)
        {
            int local = y - shift;
            if (local < 0 || local >= SizeY) return;
            author(x, local, z, x, local, z);
            volume.Set(x, local, z, block);
        }

        void Box(int x0, int y0, int z0, int x1, int y1, int z1, BlockId block)
        {
            for (int y = y0; y <= y1; y++)
            for (int z = z0; z <= z1; z++)
            for (int x = x0; x <= x1; x++)
            {
                Set(x, y, z, block);
            }
        }

        Box(ox + 1, foot, oz + 1, ox + Cell - 2, head + SpiralHeadroom - 1, oz + Cell - 2, BlockId.Air);
        foreach ((int x, int feet, int z) in steps) Box(x - 1, feet - 1 - SpiralCorbel, z - 1, x + 1, feet - 1, z + 1, BlockId.Stone);
        foreach ((int x, int feet, int z) in steps) Box(x - 1, feet, z - 1, x + 1, feet + SpiralHeadroom - 1, z + 1, BlockId.Air);
        foreach ((int x, int feet, int z) in steps) Box(x - 1, feet - 1, z - 1, x + 1, feet - 1, z + 1, DungeonModules.LedgeTread);

        // In from the ring cell north of it on the lower tier's top storey; out to the one south of it on the upper's lowest.
        int doorX = ox + (Cell / 2);
        if (shift == 0)
        {
            Box(doorX - DoorHalf, foot, oz + Cell - 1, doorX + DoorHalf - 1, foot + DoorHeight - 1, oz + Cell, BlockId.Air);
        }
        else
        {
            Box(doorX - DoorHalf, head, oz - 1, doorX + DoorHalf - 1, head + DoorHeight - 1, oz, BlockId.Air);
        }
    }

    /// <summary>
    /// The gate on the ground floor: a doorway in the outer wall of its ring cell on the gate's face, with the sealed shell
    /// behind it (the tower's own stone, which the underworld of #11260 is to open).
    /// </summary>
    private static void Gate(DungeonVolume volume, Action<int, int, int, int, int, int> author, UndergroundFace face, int storey, bool leadsOut)
    {
        (int dx, int dz) = PlannedCaves.Outward(face);
        int floor = Walked(storey);
        foreach ((int x, int z) in GateDoorway(face))
        {
            int bx = x + dx, bz = z + dz;
            author(Math.Min(x, bx), floor - 1, Math.Min(z, bz), Math.Max(x, bx), floor + DoorHeight, Math.Max(z, bz));
            for (int y = floor; y < floor + DoorHeight; y++)
            {
                volume.Set(x, y, z, BlockId.Air);
                volume.Set(bx, y, bz, BlockId.Stone);
            }

            // Behind the shell, the way out to the column's face, where the underway meets it (#11260): the shell stands between
            // it and the ground floor until it is opened from inside, so the tower is entered only from its crown.
            if (!leadsOut) continue;
            for (int cx2 = bx + dx, cz2 = bz + dz; cx2 >= 0 && cz2 >= 0 && cx2 < volume.SizeX && cz2 < volume.SizeZ; cx2 += dx, cz2 += dz)
            {
                // The tower's own, its masonry lining a cell about the passage: the mountain's rock does not pass through here.
                author(cx2 - Math.Abs(dz), floor - 1, cz2 - Math.Abs(dx), cx2 + Math.Abs(dz), floor + DoorHeight, cz2 + Math.Abs(dx));
                for (int y = floor; y < floor + DoorHeight; y++)
                {
                    volume.Set(cx2, y, cz2, BlockId.Air);
                }
            }
        }
    }

    /// <summary>The gate's doorway in the ring's outer wall: its cells across, on the wall's inner face, in the tier's frame.</summary>
    private static IEnumerable<(int X, int Z)> GateDoorway(UndergroundFace face)
    {
        (int cx, int cz) = TowerLayout.GateCell(face);
        (int dx, int dz) = PlannedCaves.Outward(face);
        int centreX = (cx * Cell) + (Cell / 2), centreZ = (cz * Cell) + (Cell / 2);
        int wallX = dx > 0 ? (cx * Cell) + Cell - 1 : dx < 0 ? cx * Cell : 0;
        int wallZ = dz > 0 ? (cz * Cell) + Cell - 1 : dz < 0 ? cz * Cell : 0;
        for (int across = -DoorHalf; across < DoorHalf; across++)
        {
            yield return (dx != 0 ? wallX : centreX + across, dz != 0 ? wallZ : centreZ + across);
        }
    }

    /// <summary>
    /// The gate's shell (#11260): the cells sealing its doorway, in the ground floor tier's frame (add the column's corner and the
    /// tier's floor for the world's), and the plane between the tower and outside: a point inside has its outward coordinate
    /// below <c>Plane</c> along <c>Outward</c>.
    /// </summary>
    internal static (IReadOnlyList<(int X, int Y, int Z)> Cells, (int X, int Z) Outward, int Plane) GateShell(TowerInterior tower)
    {
        UndergroundFace face = tower.Gate.Face;
        (int dx, int dz) = PlannedCaves.Outward(face);
        int floor = Walked(tower.GroundStorey);
        List<(int, int, int)> cells = [];
        int plane = 0;
        foreach ((int x, int z) in GateDoorway(face))
        {
            for (int y = floor; y < floor + DoorHeight; y++)
            {
                cells.Add((x + dx, y, z + dz));
            }

            plane = (dx * (x + dx)) + (dz * (z + dz));
        }

        return (cells, (dx, dz), plane);
    }
}
