using System.Globalization;
using System.Numerics;
using CraftSurvive.Game.Modules.WorldGen;

namespace CraftSurvive.Game.Modules.Towns;

/// <summary>
/// Where a town's frame stands in the world: its seat and pad height, and the facing toward its water (frame +X); +Z runs across
/// the town, the way its plan's rows run (#11403). A plan lays its blocks turned and flipped, so the frame itself never mirrors.
/// </summary>
internal readonly record struct TownFrame(double X, double Y, double Z, double FacingX, double FacingZ)
{
    /// <summary>A point in the town's frame, in world metres.</summary>
    internal (double X, double Y, double Z) World(Vector3 local) =>
        (X + (local.X * FacingX) - (local.Z * FacingZ), Y + local.Y, Z + (local.X * FacingZ) + (local.Z * FacingX));

    /// <summary>A direction in the town's frame, in the world.</summary>
    internal Vector3 Direction(Vector3 local) =>
        new((float)((local.X * FacingX) - (local.Z * FacingZ)), local.Y, (float)((local.X * FacingZ) + (local.Z * FacingX)));

    /// <summary>Where a pier of a length ends, in the town's frame: out along its own +X from where it stands.</summary>
    internal static Vector3 PierEnd(Vector3 at, float yawDegrees, float length)
    {
        double yaw = yawDegrees * Math.PI / 180;
        return at + new Vector3((float)(length * Math.Cos(yaw)), 0, (float)(-length * Math.Sin(yaw)));
    }

    /// <summary>A piece's turn about +Y in the world, from its yaw (degrees) in the town's frame.</summary>
    internal Quaternion Turn(float yawDegrees)
    {
        // The frame's +X is the world's (FacingX, FacingZ): a turn of atan2(-FacingZ, FacingX) about +Y.
        double frameYaw = Math.Atan2(-FacingZ, FacingX);
        return Quaternion.CreateFromAxisAngle(Vector3.UnitY, (float)(frameYaw + (yawDegrees * Math.PI / 180)));
    }
}

/// <summary>
/// One settlement's town (#9895, #11403): its plan of blocks and stable identity choices (palette, names, the people who keep its
/// services, which kit building fills each slot), drawn from the settlement's key, so a revisit, a restored save and another session
/// all find the same place. Weather and visit order never reroll it.
/// </summary>
/// <para>
/// <see cref="Pieces"/> are the plan's buildings and loose pieces in the town's frame: each block's buildings filled as the plan drew
/// them, and its piers fitted to the water it measured (#10004), slid along the waterfront until their far end stands over water deep
/// enough to tie up at, and dropped where no slide within reach finds it, never left on land. A town is walked like anywhere else
/// (#11405): the traveller comes in on its arrival street and talks to a keeper at their door or counter.
/// </para>
internal sealed record TownSite(Settlement Settlement, TownPlan Plan, TownFrame Frame, string Palette,
    IReadOnlyDictionary<string, string> ServiceNames, IReadOnlyDictionary<string, TownPerson> Keepers, IReadOnlyList<TownPiece> Pieces)
{
    /// <summary>The least water (m) under a pier's far end: enough to tie a canoe or a boat up at.</summary>
    internal const double PierDepthMetres = 0.6;

    /// <summary>How far a pier may slide either way along the waterfront (m), and the step it is tried at.</summary>
    internal const float PierSlideMetres = 6, PierSlideStep = 1;

    /// <summary>The least water (m) under a mill's axle for its wheel to turn in (#11487); in less it stands still.</summary>
    internal const double WheelWaterMetres = TownGround.WheelWaterMetres;

    /// <summary>How far outside the arrival street's socket (m) a journey or a new game stands the traveller.</summary>
    internal const float ArrivalOutsideMetres = 3;

    private const ulong HashBasis = 0xCBF29CE484222325UL, HashPrime = 0x100000001B3UL;
    private const ulong MixGolden = 0x9E3779B97F4A7C15UL, MixFirst = 0xBF58476D1CE4E5B9UL, MixSecond = 0x94D049BB133111EBUL;

    internal string Key => Settlement.Key;
    internal string Name => Settlement.Name;
    internal bool Port => Settlement.Kind == SettlementKind.Port;

    /// <summary>Where a map journey and a new game stand the traveller: on land, just outside the street they come in on.</summary>
    internal (double X, double Z) Arrival
    {
        get
        {
            TownGround ground = Settlement.Ground;
            float across = Plan.Arrival == BlockSide.North ? -ArrivalOutsideMetres : TownBlock.Metres + ArrivalOutsideMetres;
            Vector2 at = TownPlanner.InFrame(ground, Plan.ArrivalColumn, Plan.ArrivalRow, new(TownBlock.Metres / 2, across));
            return ground.World(at.X, at.Y);
        }
    }

    /// <summary>The reproducible choices, for readouts and tests.</summary>
    internal string Recipe => $"{Plan.Source}/{Palette}";

    /// <summary>Its wealth and fortune, and how many of its buildings are kept, worn and neglected (#11486), for readouts.</summary>
    internal string Means => $"{Plan.Wealth}/{Plan.Fortune}/" + string.Join(",", Enum.GetValues<Upkeep>()
        .Select(upkeep => $"{upkeep}:{Plan.Upkeeps.Values.Count(value => value == upkeep)}"));

    /// <summary>Whether a point lies on the town's grid, the land side of its waterfront: in the town, for its sounds.</summary>
    internal bool Holds(double x, double z) => Settlement.Ground.InYard(x, z);

    /// <summary>How far a point is from the grid's edge on its land side (m); 0 on it.</summary>
    internal double FromEdge(double x, double z)
    {
        (double along, double across) = Settlement.Ground.Local(x, z);
        return Settlement.Ground.Outside(along, across);
    }

    /// <summary>
    /// A settlement's town, none where no plan is laid for it (the mountain hold). <paramref name="depthAt"/> gives the water's depth
    /// over the walked ground at a world point (m, none or negative on land); without it piers stand where their block puts them.
    /// <paramref name="swaps"/> are its development (#11407), laid over the plan the rules laid (<see cref="TownDevelopment.Developed"/>).
    /// </summary>
    internal static TownSite? For(Settlement settlement, TownContent content, Func<double, double, double> groundAt,
        Func<double, double, double>? depthAt = null, IReadOnlyList<TownSwap>? swaps = null)
    {
        if (TownPlanner.For(settlement, content) is not TownPlan laid) return null;
        ulong identity = Hash(settlement.Key);
        TownPlan plan = TownDevelopment.Developed(laid, swaps ?? [], content, TownPlanner.Hash(settlement.Key));
        string[] palettes = [.. content.Palettes.Keys.Order(StringComparer.Ordinal)];
        TownGround ground = settlement.Ground;
        TownFrame frame = new(ground.X, ground.Height, ground.Z, ground.FacingX, ground.FacingZ);
        List<TownPiece> pieces = [];
        foreach ((int column, int row, PlanCell cell) in plan.All())
        {
            TownBlock block = content.Variants[cell.Variant];
            foreach (BlockBuilding building in block.Buildings)
            {
                string fill = plan.Fills[(column, row, building.Slot)];
                Vector2 at = TownPlanner.InFrame(ground, column, row, building.At);
                StoodWheel? wheel = content.Kit[fill].Wheel is KitWheel mill
                    ? FitWheel(mill, ground, ground.Grid.Level(column, row), new(at.X, 0, at.Y), building.Yaw, frame, depthAt)
                    : null;
                pieces.Add(new(fill, new(at.X, 0, at.Y), building.Yaw, building.Service,
                    Upkeep: plan.Upkeeps.GetValueOrDefault((column, row, building.Slot)), Wheel: wheel));
                if (plan.Interiors.TryGetValue((column, row, building.Slot), out string? key))
                    pieces.AddRange(Furnished(content.Kit[fill], content.Interiors[key], new(at.X, 0, at.Y), building.Yaw));
            }

            foreach (BlockPiece loose in block.Pieces)
            {
                Vector2 at = TownPlanner.InFrame(ground, column, row, loose.At);
                TownPiece placed = new(loose.Piece, new(at.X, 0, at.Y), loose.Yaw, null, loose.Pier);
                TownPiece? stood = loose.Pier && depthAt is not null ? FitPier(placed, content.Kit[loose.Piece], frame, depthAt) : placed;
                if (stood is not null) pieces.Add(stood);
            }
        }

        Dictionary<string, string> names = [];
        Dictionary<string, TownPerson> keepers = [];
        foreach (string service in pieces.Select(piece => piece.Service).OfType<string>().Distinct())
        {
            ServiceDefinition definition = content.Services[service];
            string[] choices = definition.Names.TryGetValue(settlement.Kind, out string[]? named) ? named : definition.Names.Values.First();
            names[service] = Draw(choices, identity, service + ".name");
            keepers[service] = Draw(content.People[service], identity, service + ".keeper");
        }

        return new(settlement, plan, frame, Draw(palettes, identity, "palette"), names, keepers, pieces);
    }

    /// <summary>
    /// An interior's fittings standing in a building's room (#11406), in the town's frame: each moved from the room's frame into the
    /// building's, then turned and moved as the building stands, on the room's floor.
    /// </summary>
    internal static IEnumerable<TownPiece> Furnished(KitPiece building, TownInterior interior, Vector3 at, float yaw)
    {
        if (building.Space is not KitBox room) yield break;
        foreach (InteriorPiece piece in interior.Pieces)
        {
            Vector3 local = TownInterior.InBuilding(room, new(piece.At.X, 0, piece.At.Y));
            Vector2 placed = TownBlock.Place(new(at.X, at.Z), yaw, new(local.X, local.Z));
            yield return new(piece.Piece, new(placed.X, at.Y + local.Y, placed.Y), yaw + piece.Yaw, null);
        }
    }

    /// <summary>
    /// A pier fitted to its water: where it stands, or slid the least distance along the waterfront (its frame's z) that brings its
    /// far end over <see cref="PierDepthMetres"/> of water; none where no slide within <see cref="PierSlideMetres"/> does.
    /// </summary>
    internal static TownPiece? FitPier(TownPiece pier, KitPiece kit, TownFrame frame, Func<double, double, double> depthAt)
    {
        for (float slide = 0; slide <= PierSlideMetres; slide += PierSlideStep)
            foreach (float across in slide == 0 ? [0f] : new[] { slide, -slide })
            {
                Vector3 at = pier.At + new Vector3(0, 0, across);
                (double x, _, double z) = frame.World(TownFrame.PierEnd(at, pier.Yaw, kit.Max.X));
                if (depthAt(x, z) >= PierDepthMetres) return pier with { At = at };
            }

        return null;
    }

    /// <summary>
    /// A mill's wheel stood at its town's water (#11487): its axle the wheel's radius less its dip over the water the town's ground was
    /// levelled against, in the frame of a building standing on a block at <paramref name="level"/>; turning where the water under its
    /// axle is at least <see cref="WheelWaterMetres"/> deep (without <paramref name="depthAt"/>, wherever the town has water). An inland
    /// place has no water for it, so it stands still where the kit built it.
    /// </summary>
    internal static StoodWheel FitWheel(KitWheel wheel, TownGround ground, double level, Vector3 at, float yaw, TownFrame frame,
        Func<double, double, double>? depthAt)
    {
        if (ground.Inland) return new(wheel.Axle.Y, false);
        double water = ground.Height - TownGround.QuayMetres - level;
        Vector2 axle = TownBlock.Place(new(at.X, at.Z), yaw, new(wheel.Axle.X, wheel.Axle.Z));
        (double x, _, double z) = frame.World(new(axle.X, 0, axle.Y));
        if (depthAt is null) return new((float)(water + wheel.Radius - wheel.Dip), true);
        double depth = depthAt(x, z);
        return new((float)(water + wheel.Radius - wheel.Dip), depth >= WheelWaterMetres) { Water = (x, z, depth) };
    }

    /// <summary>Its mill, if it keeps one (#11487): the mill's piece and whether its wheel turns, for readouts.</summary>
    internal string Mill => Pieces.FirstOrDefault(piece => piece.Wheel is not null) is TownPiece mill
        ? $"{mill.Piece}/{(mill.Wheel!.Turns ? "turning" : "still")}" + (mill.Wheel.Water is var (x, z, depth)
            ? string.Create(CultureInfo.InvariantCulture, $"@{x:F0},{z:F0}/{depth:F2}m") : "")
        : "none";

    /// <summary>
    /// The plan row by row across the town, each cell from land to water as its block (turned and flipped) and level (#11404): what
    /// golden-seed towns and craft.town.blocks print.
    /// </summary>
    internal IEnumerable<string> BlockRows()
    {
        TownGrid grid = Settlement.Ground.Grid;
        for (int row = 0; row < Plan.Rows; row++)
        {
            int across = row;
            yield return string.Create(CultureInfo.InvariantCulture, $"row {row}: ") + string.Join(" | ", Enumerable.Range(0, Plan.Columns).Select(column =>
                string.Create(CultureInfo.InvariantCulture, $"{Plan.At(column, across).Variant} @{grid.Level(column, across):F0}")));
        }
    }

    /// <summary>
    /// What a point of the town is (#11404), none off its grid: the block it falls in, its level, and the 2 m ground tile there with the
    /// tile's place in the block (column toward the water, row across).
    /// </summary>
    internal (int Column, int Row, PlanCell Cell, double Level, int TileX, int TileZ, BlockTile Tile)? Probe(double x, double z, TownContent content)
    {
        TownGround ground = Settlement.Ground;
        (double along, double across) = ground.Local(x, z);
        if (ground.Block(along, across) is not (int column, int row)) return null;
        PlanCell cell = Plan.At(column, row);
        BlockTile[,] tiles = content.Variants[cell.Variant].Ground;
        int tileX = Math.Clamp((int)Math.Floor((along - ground.Landward - (column * TownGround.BlockMetres)) / TownGround.SurfaceTileMetres), 0, tiles.GetLength(1) - 1);
        int tileZ = Math.Clamp((int)Math.Floor((across - ground.Grid.AcrossMin - (row * TownGround.BlockMetres)) / TownGround.SurfaceTileMetres), 0, tiles.GetLength(0) - 1);
        return (column, row, cell, ground.Grid.Level(column, row), tileX, tileZ, tiles[tileZ, tileX]);
    }

    internal string Describe => string.Create(CultureInfo.InvariantCulture,
        $"{Key}|{Settlement.Kind}|{Frame.X:F0},{Frame.Z:F0}|ground={Frame.Y:F1}|facing={Frame.FacingX:F2},{Frame.FacingZ:F2}|{Recipe}|{Means}|mill={Mill}");

    /// <summary>
    /// A stable cosmetic draw, not System.HashCode (which varies by process): FNV-1a keys mixed by
    /// SplitMix64's finaliser, so each purpose's draw is independent of the others for the same town.
    /// </summary>
    private static T Draw<T>(IReadOnlyList<T> choices, ulong identity, string purpose)
    {
        ulong mixed = unchecked(identity + (Hash(purpose) * MixGolden));
        mixed = unchecked((mixed ^ (mixed >> 30)) * MixFirst);
        mixed = unchecked((mixed ^ (mixed >> 27)) * MixSecond);
        mixed ^= mixed >> 31;
        return choices[(int)(mixed % (ulong)choices.Count)];
    }

    private static ulong Hash(string text)
    {
        ulong hash = HashBasis;
        foreach (char c in text) hash = unchecked((hash ^ c) * HashPrime);
        return hash;
    }
}
