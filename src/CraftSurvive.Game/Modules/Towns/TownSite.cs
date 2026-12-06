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
/// enough to tie up at, and dropped where no slide within reach finds it, never left on land. <see cref="View"/> is the composed
/// overview, framed on the town's services from over the water on the arrival side, until walking in retires it (#11405).
/// </para>
internal sealed record TownSite(Settlement Settlement, TownPlan Plan, TownFrame Frame, string Palette,
    IReadOnlyDictionary<string, string> ServiceNames, IReadOnlyDictionary<string, TownPerson> Keepers, IReadOnlyList<TownPiece> Pieces, TownView View)
{
    /// <summary>The least water (m) under a pier's far end: enough to tie a canoe or a boat up at.</summary>
    internal const double PierDepthMetres = 0.6;

    /// <summary>How far a pier may slide either way along the waterfront (m), and the step it is tried at.</summary>
    internal const float PierSlideMetres = 6, PierSlideStep = 1;

    /// <summary>How near the grid's edge (m) the traveller is offered entry.</summary>
    internal const double DoorstepMetres = 6;

    /// <summary>How near the arrival point (m) the traveller is offered entry: a journey or a new game stands them there.</summary>
    internal const double ArrivalReachMetres = 4;

    /// <summary>How far outside the arrival street's socket (m) the traveller stands to enter, and stands on leaving.</summary>
    internal const float ArrivalOutsideMetres = 3;

    /// <summary>A service's close view, from its building's entrance (m in the building's frame): the eye to one side in front, the focus on its door.</summary>
    private static readonly Vector3 CloseEye = new(3.8f, 2.6f, 9.4f), CloseFocus = new(0, 2.1f, -1.4f);

    /// <summary>The close view's vertical field of view (degrees).</summary>
    private const double CloseFieldOfView = 31.4;

    /// <summary>
    /// The overview's vertical field of view (degrees); half the width (degrees) its services and a margin (m) about them fill, on a
    /// wide screen; the nearest and farthest (m) its eye stands from them, well within a visit's selection reach; how steeply it
    /// looks down (rise a metre out) and the height (m) it looks at.
    /// </summary>
    private const double OverviewFieldOfView = 30, OverviewHalfWidth = 24, OverviewMarginMetres = 6, OverviewNearest = 30, OverviewFarthest = 75;
    private const double OverviewRise = .6, OverviewFocusMetres = 2.5;

    /// <summary>
    /// The overview eye's lean toward the arrival side, on top of its bearing square to the line between the services on their
    /// water side, so the two stand side by side in the view and never one behind the other.
    /// </summary>
    private const float OverviewArrival = .35f;

    private const ulong HashBasis = 0xCBF29CE484222325UL, HashPrime = 0x100000001B3UL;
    private const ulong MixGolden = 0x9E3779B97F4A7C15UL, MixFirst = 0xBF58476D1CE4E5B9UL, MixSecond = 0x94D049BB133111EBUL;

    internal string Key => Settlement.Key;
    internal string Name => Settlement.Name;
    internal bool Port => Settlement.Kind == SettlementKind.Port;

    /// <summary>Where the traveller stands to enter, and stands on leaving: on land, just outside the street they come in on.</summary>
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

    /// <summary>Whether a point lies on the town's grid, where the traveller is held at its edge until walking in (#11405).</summary>
    internal bool Holds(double x, double z) => Settlement.Ground.InYard(x, z);

    /// <summary>
    /// Whether the traveller at a point is offered entry: at the doorstep, close to the grid's edge,
    /// or at the arrival point, where a journey, a new game or leaving the town stands them.
    /// </summary>
    internal bool Welcomes(double x, double z)
    {
        (double ax, double az) = Arrival;
        return !Holds(x, z) && (FromEdge(x, z) <= DoorstepMetres
            || ((x - ax) * (x - ax)) + ((z - az) * (z - az)) <= ArrivalReachMetres * ArrivalReachMetres);
    }

    /// <summary>How far a point is from the grid's edge on its land side (m); 0 on it.</summary>
    internal double FromEdge(double x, double z)
    {
        (double along, double across) = Settlement.Ground.Local(x, z);
        return Settlement.Ground.Outside(along, across);
    }

    /// <summary>
    /// A settlement's town, none where no plan is laid for it (the mountain hold). <paramref name="depthAt"/> gives the water's depth
    /// over the walked ground at a world point (m, none or negative on land); without it piers stand where their block puts them.
    /// </summary>
    internal static TownSite? For(Settlement settlement, TownContent content, Func<double, double, double> groundAt,
        Func<double, double, double>? depthAt = null)
    {
        if (TownPlanner.For(settlement, content) is not TownPlan plan) return null;
        ulong identity = Hash(settlement.Key);
        string[] palettes = [.. content.Palettes.Keys.Order(StringComparer.Ordinal)];
        TownGround ground = settlement.Ground;
        TownFrame frame = new(ground.X, ground.Height, ground.Z, ground.FacingX, ground.FacingZ);
        double seat = ground.NearestLevel(ground.X, ground.Z);
        List<TownPiece> pieces = [];
        foreach ((int column, int row, PlanCell cell) in plan.All())
        {
            TownBlock block = content.Variants[cell.Variant];
            foreach (BlockBuilding building in block.Buildings)
            {
                string fill = plan.Fills[(column, row, building.Slot)];
                Vector2 at = TownPlanner.InFrame(ground, column, row, building.At);
                pieces.Add(new(fill, new(at.X, 0, at.Y), building.Yaw, building.Service,
                    building.Service is null ? null : Close(content.Kit[fill], at, building.Yaw, Rise(at))));
            }

            foreach (BlockPiece loose in block.Pieces)
            {
                Vector2 at = TownPlanner.InFrame(ground, column, row, loose.At);
                TownPiece placed = new(loose.Piece, new(at.X, 0, at.Y), loose.Yaw, null, null, loose.Pier);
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

        return new(settlement, plan, frame, Draw(palettes, identity, "palette"), names, keepers, pieces, Overview(plan, pieces, Rise));

        // How far a point of the frame's block stands over the seat's (m): the views are drawn from the seat's pad.
        double Rise(Vector2 at)
        {
            (double x, double z) = ground.World(at.X, at.Y);
            return ground.NearestLevel(x, z) - seat;
        }
    }

    /// <summary>A service building's close view, in the town's frame: in front of its entrance, to one side, looking at the door.</summary>
    private static TownView Close(KitPiece building, Vector2 at, float yawDegrees, double rise)
    {
        Vector3 entrance = (building.Entrance ?? Vector3.Zero) with { Y = 0 };
        Quaternion turn = Quaternion.CreateFromAxisAngle(Vector3.UnitY, yawDegrees * MathF.PI / 180);
        Vector3 origin = new(at.X, (float)rise, at.Y);
        return new(origin + Vector3.Transform(entrance + CloseEye, turn), origin + Vector3.Transform(entrance + CloseFocus, turn), CloseFieldOfView);
    }

    /// <summary>
    /// The composed overview (#9895), in the town's frame: the town's services seen from over the water on its arrival side, far
    /// enough that their spread and a margin fill the view's width.
    /// </summary>
    private static TownView Overview(TownPlan plan, IReadOnlyList<TownPiece> pieces, Func<Vector2, double> rise)
    {
        Vector2[] services = [.. pieces.Where(piece => piece.Service is not null).Select(piece => new Vector2(piece.At.X, piece.At.Z))];
        Vector2 middle = services.Aggregate(Vector2.Zero, (sum, at) => sum + at) / services.Length;
        double spread = services.Max(at => Vector2.Distance(at, middle)) + OverviewMarginMetres;
        double distance = Math.Clamp(spread / Math.Tan(OverviewHalfWidth * Math.PI / 180), OverviewNearest, OverviewFarthest);
        Vector2 apart = services[^1] - services[0];
        Vector2 square = apart.LengthSquared() > 1 ? Vector2.Normalize(new(apart.Y, -apart.X)) : Vector2.UnitX;
        if (square.X < 0) square = -square;
        Vector2 bearing = Vector2.Normalize(square + new Vector2(0, plan.Arrival == BlockSide.North ? -OverviewArrival : OverviewArrival));
        Vector2 eye = middle + (bearing * (float)distance);
        float floor = (float)rise(middle);
        return new(new(eye.X, floor + (float)(distance * OverviewRise), eye.Y), new(middle.X, floor + (float)OverviewFocusMetres, middle.Y), OverviewFieldOfView);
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
        $"{Key}|{Settlement.Kind}|{Frame.X:F0},{Frame.Z:F0}|ground={Frame.Y:F1}|facing={Frame.FacingX:F2},{Frame.FacingZ:F2}|{Recipe}");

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
