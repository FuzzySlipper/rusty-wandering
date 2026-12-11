using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.Json;
using CraftSurvive.Game.Modules.WorldGen;
using Rusty.Engine;

namespace CraftSurvive.Game.Modules.Towns;

/// <summary>One side of a block, in the block's own frame: north is -Z, east +X, south +Z, west -X.</summary>
internal enum BlockSide { North, East, South, West }

/// <summary>What a block's side meets: a street that joins a neighbour, an open side, its water, or a canyon's rim.</summary>
internal enum BlockEdge { Street, Open, Water, Rim }

/// <summary>What one 2 m ground tile of a block is: a lane (#11423) is trodden earth that people walk, joined to the street.</summary>
internal enum BlockTile { Street, Yard, Garden, Grass, Terrain, Water, Lane }

/// <summary>A building slot: where a building of a type stands, the footprint it may fill, the kit buildings that may
/// fill it, and the service it offers, if any. A building with a room takes an interior block of its service's trade (#11406). A
/// <see cref="Water"/> slot (a mill's, #11487) stands at its block's water: its footprint may cover water tiles and reach out over
/// the water side by up to <see cref="TownBlock.WaterBuildingMetres"/>.</summary>
internal sealed record BlockBuilding(string Slot, string Type, Vector2 At, float Yaw, Vector2 Footprint, string[] Fill, string? Service,
    bool Water = false);

/// <summary>A kit piece placed loose in a block. <see cref="Attached"/> marks a piece meant to touch another (a pier on
/// its quay wall), which the overlap check lets through. <see cref="Pier"/> marks a pier, which a town fits to its water (#10004).</summary>
internal sealed record BlockPiece(string Piece, Vector2 At, float Yaw, bool Attached, bool Pier = false);

/// <summary>A point a block names: an arrival, a counter, a lamp or a camera, standing at its level and facing a yaw.</summary>
internal sealed record BlockMarker(string Kind, Vector2 At, float Yaw);

/// <summary>
/// A town block (#11401; den-wiki wandering-years/towns-and-explorers, "Town blocks"): an authored square of town that
/// any town may use, Daggerfall-style. The format is documented in <c>authoring/tools/towns/README.md</c>, "Town blocks".
/// <see cref="Settlements"/> are the settlement types a plan may lay it in (#11452): a village has a library of its own.
/// </summary>
internal sealed record TownBlock(string Key, string Role, int Wide, int Deep, IReadOnlyDictionary<BlockSide, BlockEdge> Edges,
    BlockTile[,] Ground, BlockBuilding[] Buildings, BlockPiece[] Pieces, BlockMarker[] Markers)
{
    /// <summary>The settlement types a block is laid in when its file names none: the ports and river towns.</summary>
    internal static readonly SettlementKind[] TownKinds = [SettlementKind.Port, SettlementKind.Town];

    /// <summary>The settlement types a plan may lay this block in (#11452).</summary>
    internal SettlementKind[] Settlements { get; init; } = TownKinds;

    /// <summary>Whether a plan for a settlement type may lay this block.</summary>
    internal bool Suits(SettlementKind kind) => Settlements.Contains(kind);

    /// <summary>
    /// The block this one swaps with (#11407; den-wiki wandering-years/town-development, "How a town visibly changes"): a block
    /// authored only to replace that one as its town grows or declines, never laid by the rules. Its <see cref="SlotSignature"/> is
    /// that block's.
    /// </summary>
    internal string? SwapOf { get; init; }

    /// <summary>
    /// What a block shares with every block it may swap with (#11407): its sides, its ground tiles, and each building slot's name,
    /// place, turn, footprint, service and whether it stands at the water. A swap keeps all of these, so the plan stays sound, the
    /// walked ground under the town is the same, and every slot keeps its service; what a swap changes is a slot's type and the
    /// buildings that fill it, and the block's loose pieces. Turned and flipped variants compare as they are laid.
    /// </summary>
    internal string SlotSignature
    {
        get
        {
            StringBuilder text = new();
            foreach (BlockSide side in Enum.GetValues<BlockSide>()) text.Append(Edges[side]).Append(',');
            for (int row = 0; row < Ground.GetLength(0); row++)
            {
                text.Append('/');
                for (int column = 0; column < Ground.GetLength(1); column++) text.Append(Letter(Ground[row, column]));
            }

            foreach (BlockBuilding building in Buildings.OrderBy(building => building.Slot, StringComparer.Ordinal))
                text.Append(CultureInfo.InvariantCulture,
                    $"|{building.Slot}:{building.At.X:F2},{building.At.Y:F2}:{building.Yaw:F0}:{building.Footprint.X:F2}x{building.Footprint.Y:F2}:{building.Service}:{building.Water}");
            return text.ToString();
        }
    }

    /// <summary>A block's side (m): four cells of the dungeon lattice's 8 m, on the 1 m voxel grid.</summary>
    internal const float Metres = 32;

    /// <summary>A ground tile's side (m).</summary>
    internal const float TileMetres = 2;

    /// <summary>Ground tiles along one block's side.</summary>
    internal const int Tiles = 16;

    /// <summary>The largest footprint, in blocks, along either side.</summary>
    internal const int MaximumBlocks = 2;

    /// <summary>The tiles a street socket occupies along each block's length of a side: the two either side of its middle.</summary>
    internal static readonly int[] SocketTiles = [7, 8];

    /// <summary>Positions snap to this (m).</summary>
    internal const float Snap = .5f;

    /// <summary>Yaws are whole multiples of this (degrees).</summary>
    internal const float YawStep = 15;

    /// <summary>How far in front of a building slot's footprint its door's street tile is looked for (m).</summary>
    internal const float DoorStep = 1;

    /// <summary>How far a kit building may stand past its slot's footprint (m), for eaves and steps.</summary>
    internal const float FootprintSlack = .25f;

    /// <summary>How far a water slot's building may stand out over its block's water side (m, #11487): a mill on its footing.</summary>
    internal const float WaterBuildingMetres = 3;

    /// <summary>The building slot type a mill fills (#11487).</summary>
    internal const string MillType = "mill";

    /// <summary>The type of a slot where a building is still to be raised (#11407), filled by a kit building lot (<see cref="KitPiece.Lot"/>).</summary>
    internal const string LotType = "lot";

    /// <summary>Two placements overlap when their footprints share more than this (m²).</summary>
    internal const float OverlapArea = .05f;

    /// <summary>The marker kinds a block may name.</summary>
    internal const string CounterMarker = "counter";
    internal static readonly string[] MarkerKinds = ["arrival", CounterMarker, "lamp", "camera"];

    internal const string Directory = TownContent.Root + "blocks/";

    internal float Width => Wide * Metres;

    internal float Depth => Deep * Metres;

    /// <summary>The tile at a point in the block's frame, or none outside it.</summary>
    internal BlockTile? TileAt(Vector2 point)
    {
        int column = (int)MathF.Floor(point.X / TileMetres), row = (int)MathF.Floor(point.Y / TileMetres);
        return column < 0 || row < 0 || column >= Ground.GetLength(1) || row >= Ground.GetLength(0) ? null : Ground[row, column];
    }

    /// <summary>A point of a placement's own frame (glTF: x across, z toward its front) in the block's frame.</summary>
    internal static Vector2 Place(Vector2 at, float yawDegrees, Vector2 local)
    {
        float yaw = yawDegrees * MathF.PI / 180, cos = MathF.Cos(yaw), sin = MathF.Sin(yaw);
        return at + new Vector2((local.X * cos) + (local.Y * sin), (-local.X * sin) + (local.Y * cos));
    }

    /// <summary>The block-frame corners of a placement's footprint (a local box from min to max, x and z).</summary>
    internal static Vector2[] Corners(Vector2 at, float yaw, Vector2 min, Vector2 max) =>
        [Place(at, yaw, min), Place(at, yaw, new(max.X, min.Y)), Place(at, yaw, max), Place(at, yaw, new(min.X, max.Y))];

    /// <summary>
    /// This block turned and flipped (#11403): <paramref name="flip"/> first mirrors it north to south, then it turns by
    /// <paramref name="turn"/> degrees (a multiple of 90) about its middle as a yaw does, so a turn of 90 brings its south side to
    /// the east. Its pieces keep their own handedness: each is moved and turned, never mirrored. A square block only; the identity
    /// is the block itself.
    /// </summary>
    internal TownBlock Turned(int turn, bool flip)
    {
        int quarter = (((turn / 90) % 4) + 4) % 4;
        if (quarter == 0 && !flip) return this;
        if (Wide != Deep) throw new InvalidOperationException($"Town block '{Key}' is {Wide}x{Deep}; only a square block turns.");
        float side = Width, middle = side / 2;
        Vector2 Moved(Vector2 at)
        {
            if (flip) at = new(at.X, side - at.Y);
            Vector2 d = at - new Vector2(middle);
            for (int q = 0; q < quarter; q++) d = new(d.Y, -d.X);
            return new Vector2(middle) + d;
        }

        // A flip keeps a piece's front facing the mirrored way (its mesh is never mirrored, so its +X then runs back); a pier,
        // symmetric about its length, instead keeps its length mirrored, so it still reaches out over the water (#10004).
        float Yaw(float yaw, bool pier = false)
        {
            float turned = (flip ? (pier ? -yaw : 180 - yaw) : yaw) + (quarter * 90);
            return ((turned % 360) + 360) % 360;
        }

        BlockSide Side(BlockSide from)
        {
            BlockSide to = flip ? from switch { BlockSide.North => BlockSide.South, BlockSide.South => BlockSide.North, _ => from } : from;
            // A quarter turn as a yaw: south to east, east to north, north to west, west to south.
            for (int q = 0; q < quarter; q++)
                to = to switch { BlockSide.South => BlockSide.East, BlockSide.East => BlockSide.North, BlockSide.North => BlockSide.West, _ => BlockSide.South };
            return to;
        }

        int tiles = Ground.GetLength(0);
        BlockTile[,] ground = new BlockTile[tiles, tiles];
        for (int row = 0; row < tiles; row++)
            for (int column = 0; column < tiles; column++)
            {
                Vector2 to = Moved(new((column + .5f) * TileMetres, (row + .5f) * TileMetres));
                ground[(int)MathF.Floor(to.Y / TileMetres), (int)MathF.Floor(to.X / TileMetres)] = Ground[row, column];
            }

        return this with
        {
            Key = Variant(Key, quarter * 90, flip),
            Edges = Edges.ToDictionary(edge => Side(edge.Key), edge => edge.Value),
            Ground = ground,
            Buildings = [.. Buildings.Select(building => building with { At = Moved(building.At), Yaw = Yaw(building.Yaw) })],
            Pieces = [.. Pieces.Select(piece => piece with { At = Moved(piece.At), Yaw = Yaw(piece.Yaw, piece.Pier) })],
            Markers = [.. Markers.Select(marker => marker with { At = Moved(marker.At), Yaw = Yaw(marker.Yaw) })],
        };
    }

    /// <summary>A turned block's key: the block's own, then <c>@</c> its turn in degrees and <c>f</c> when flipped (<c>houses@90f</c>).</summary>
    internal static string Variant(string key, int turn, bool flip) => turn == 0 && !flip ? key : $"{key}@{turn}{(flip ? "f" : "")}";

    /// <summary>The tiles of a side's border row, in order: west to east along north and south, north to south along east and west.</summary>
    internal IEnumerable<(int Row, int Column)> Border(BlockSide side)
    {
        int rows = Ground.GetLength(0), columns = Ground.GetLength(1);
        return side switch
        {
            BlockSide.North => Enumerable.Range(0, columns).Select(column => (0, column)),
            BlockSide.South => Enumerable.Range(0, columns).Select(column => (rows - 1, column)),
            BlockSide.West => Enumerable.Range(0, rows).Select(row => (row, 0)),
            _ => Enumerable.Range(0, rows).Select(row => (row, columns - 1)),
        };
    }

    /// <summary>The socket tiles of a side: two at the middle of each block's length of it.</summary>
    internal IEnumerable<(int Row, int Column)> Sockets(BlockSide side) =>
        Border(side).Where((_, index) => SocketTiles.Contains(index % Tiles));

    /// <summary>Reads every block in <c>towns/blocks/</c>; a malformed block fails the read.</summary>
    internal static Dictionary<string, TownBlock> ReadAll(ProductContent content) =>
        content.ReadDirectory(Directory, false)
            .Where(file => file.RelativePath.EndsWith(".json", StringComparison.Ordinal))
            .Select(file => Read(file.RelativePath, content.ReadText(file.RelativePath)))
            .ToDictionary(block => block.Key);

    internal static TownBlock Read(string path, string json)
    {
        using JsonDocument document = JsonDocument.Parse(json);
        JsonElement root = document.RootElement;
        string key = root.GetProperty("key").GetString()!;
        if (!path.EndsWith("/" + key + ".json", StringComparison.Ordinal))
            throw new InvalidDataException($"Town block '{key}' must be stored as {key}.json, not {path}.");
        JsonElement size = root.GetProperty("size");
        int wide = size[0].GetInt32(), deep = size[1].GetInt32();
        if (wide is < 1 or > MaximumBlocks || deep is < 1 or > MaximumBlocks)
            throw new InvalidDataException($"Town block '{key}' is {wide}x{deep} blocks; a block is 1 or {MaximumBlocks} along each side.");
        Dictionary<BlockSide, BlockEdge> edges = Enum.GetValues<BlockSide>().ToDictionary(side => side,
            side => Parse<BlockEdge>(key, root.GetProperty("edges").GetProperty(Name(side)).GetString()!));
        string[] rows = [.. root.GetProperty("ground").EnumerateArray().Select(row => row.GetString()!)];
        if (rows.Length != deep * Tiles || rows.Any(row => row.Length != wide * Tiles))
            throw new InvalidDataException($"Town block '{key}' needs {deep * Tiles} ground rows of {wide * Tiles} tiles.");
        BlockTile[,] ground = new BlockTile[rows.Length, wide * Tiles];
        for (int row = 0; row < rows.Length; row++)
            for (int column = 0; column < rows[row].Length; column++)
                ground[row, column] = Tile(key, rows[row][column]);
        return new(key, root.GetProperty("role").GetString()!, wide, deep, edges, ground,
            [.. Array(root, "buildings").Select(building => new BlockBuilding(building.GetProperty("slot").GetString()!,
                building.GetProperty("type").GetString()!, Point(building.GetProperty("at")), Number(building, "yaw"),
                Point(building.GetProperty("footprint")), [.. building.GetProperty("fill").EnumerateArray().Select(fill => fill.GetString()!)],
                building.TryGetProperty("service", out JsonElement service) ? service.GetString() : null,
                building.TryGetProperty("water", out JsonElement water) && water.GetBoolean()))],
            [.. Array(root, "pieces").Select(piece => new BlockPiece(piece.GetProperty("piece").GetString()!, Point(piece.GetProperty("at")),
                Number(piece, "yaw"), piece.TryGetProperty("attached", out JsonElement attached) && attached.GetBoolean(),
                piece.TryGetProperty("pier", out JsonElement pier) && pier.GetBoolean()))],
            [.. Array(root, "markers").Select(marker => new BlockMarker(marker.GetProperty("kind").GetString()!, Point(marker.GetProperty("at")),
                Number(marker, "yaw")))])
        {
            Settlements = root.TryGetProperty("settlements", out JsonElement kinds)
                ? [.. kinds.EnumerateArray().Select(kind => Parse<SettlementKind>(key, kind.GetString()!))]
                : TownKinds,
            SwapOf = root.TryGetProperty("swaps", out JsonElement swaps) ? swaps.GetString() : null,
        };
    }

    /// <summary>
    /// Everything wrong with this block against the kit and the services: the block validator (#11401). Each problem
    /// names the block and what is wrong, so a fault has an address.
    /// </summary>
    internal IReadOnlyList<string> Problems(IReadOnlyDictionary<string, KitPiece> kit, ICollection<string> services,
        IReadOnlyDictionary<string, TownInterior>? interiors = null)
    {
        List<string> problems = [];
        void Problem(string text) => problems.Add($"{Key}: {text}");

        foreach (BlockSide side in Enum.GetValues<BlockSide>())
        {
            BlockTile[] border = [.. Border(side).Select(tile => Ground[tile.Row, tile.Column])];
            BlockTile[] sockets = [.. Sockets(side).Select(tile => Ground[tile.Row, tile.Column])];
            switch (Edges[side])
            {
                // A village's ways are trodden lanes (#11452): a street side may join its neighbour on a lane, all street or all lane.
                case BlockEdge.Street when !(sockets.All(tile => tile == BlockTile.Street) || sockets.All(tile => tile == BlockTile.Lane)):
                    Problem($"its {Name(side)} side is a street but its socket tiles are not all street, or all lane");
                    break;
                case BlockEdge.Open when sockets.Any(tile => tile is BlockTile.Street or BlockTile.Lane):
                    Problem($"its {Name(side)} side is open but a street or lane reaches a socket tile, which would join a neighbour");
                    break;
                case BlockEdge.Water when border.Any(tile => tile != BlockTile.Water):
                    Problem($"its {Name(side)} side is water but its border row is not all water");
                    break;
                case BlockEdge.Rim when border.Any(tile => tile is not BlockTile.Terrain and not BlockTile.Grass):
                    Problem($"its {Name(side)} side is a rim but its border row is not left as ground");
                    break;
            }
        }

        if (Edges.Values.Contains(BlockEdge.Street)) CheckStreetsJoin(Problem);

        List<(string Name, Vector2[] Corners, bool Attached, bool Building)> placed = [];
        HashSet<(int Row, int Column)> doorTiles = [];
        foreach (BlockBuilding building in Buildings)
        {
            string name = $"building slot '{building.Slot}'";
            CheckPlacement(name, building.At, building.Yaw, Problem);
            Vector2 half = building.Footprint / 2;
            Vector2[] footprint = Corners(building.At, building.Yaw, -half, half);
            if (building.Water && !Edges.Values.Contains(BlockEdge.Water)) Problem($"{name} stands at the water, but the block has no water side");
            if (!Inside(footprint, building.Water ? Reach(WaterBuildingMetres) : Vector4.Zero))
                Problem(building.Water ? $"{name}'s footprint leaves the block other than out over its water" : $"{name}'s footprint leaves the block");
            if (Covered(footprint).Any(tile => Ground[tile.Row, tile.Column] is BlockTile.Street or BlockTile.Lane || (!building.Water && Ground[tile.Row, tile.Column] == BlockTile.Water)))
                Problem(building.Water ? $"{name}'s footprint covers street or lane tiles" : $"{name}'s footprint covers street, lane or water tiles");
            if (building.Service is string service && !services.Contains(service)) Problem($"{name} offers unknown service '{service}'");
            if (building.Fill.Length == 0) Problem($"{name} names no building to fill it");
            foreach (string fill in building.Fill)
            {
                if (!kit.TryGetValue(fill, out KitPiece? piece) || piece.Kind != "building")
                {
                    Problem($"{name} is filled by '{fill}', which is not a kit building");
                    continue;
                }

                if (piece.Min.X < -half.X - FootprintSlack || piece.Max.X > half.X + FootprintSlack
                    || piece.Min.Z < -half.Y - FootprintSlack || piece.Max.Z > half.Y + FootprintSlack)
                    Problem($"{name}: '{fill}' does not fit its {building.Footprint.X} x {building.Footprint.Y} m footprint");
                if ((building.Type == LotType) != piece.Lot)
                    Problem(piece.Lot ? $"{name}: '{fill}' is a building lot, which fills only a lot slot" : $"{name}: '{fill}' is a building, which a lot slot leaves unbuilt");
                if (piece.Entrance is Vector3 entrance)
                {
                    Vector2 step = Place(building.At, building.Yaw, new(entrance.X, half.Y + DoorStep));
                    if (TileAt(step) is not (BlockTile.Street or BlockTile.Lane)) Problem($"{name}: the door of '{fill}' does not open onto a street or lane tile");
                    else doorTiles.Add(Cell(step));
                }

                if (piece.Keeper is Vector3 keeper && TileAt(Place(building.At, building.Yaw, new(keeper.X, keeper.Z))) is null or BlockTile.Water)
                    Problem($"{name}: the keeper of '{fill}' does not stand on the block's ground");

                // A mill's wheel (#11487) turns out in the stream, past the block's water side; a mill stands in a water slot.
                if (piece.Wheel is KitWheel wheel)
                {
                    Vector2 axle = Place(building.At, building.Yaw, new(wheel.Axle.X, wheel.Axle.Z));
                    if (!building.Water) Problem($"{name}: '{fill}' is a mill, which stands in a water slot");
                    else if (Inside([axle], Vector4.Zero) || !Inside([axle], Reach(WaterBuildingMetres + wheel.Radius)))
                        Problem($"{name}: the wheel of '{fill}' does not turn out over the block's water");
                }

                // A shop is two draws (#11406): the building, then an interior of its trade that fits the building's room.
                if (building.Service is string trade && piece.Space is not null && interiors is not null
                    && !interiors.Values.Any(interior => interior.Trade == trade && interior.Fits(piece)))
                    Problem($"{name}: no {trade} interior fits the room of '{fill}'");
            }

            placed.Add((name, footprint, false, true));
        }

        foreach (BlockPiece piece in Pieces)
        {
            string name = $"piece '{piece.Piece}' at ({piece.At.X}, {piece.At.Y})";
            CheckPlacement(name, piece.At, piece.Yaw, Problem);
            if (!kit.TryGetValue(piece.Piece, out KitPiece? kitPiece))
            {
                Problem($"{name} is not in the kit");
                continue;
            }

            if (kitPiece.Kind == "building") Problem($"{name} is a building, which stands in a building slot");
            Vector2[] corners = Corners(piece.At, piece.Yaw, new(kitPiece.Min.X, kitPiece.Min.Z), new(kitPiece.Max.X, kitPiece.Max.Z));
            if (!Inside(corners, Reach())) Problem($"{name} leaves the block other than out over its water");
            HashSet<(int Row, int Column)> touched = [.. Touched(corners)];
            foreach ((int Row, int Column) tile in touched)
            {
                if (IsSocket(tile)) Problem($"{name} blocks a street socket");
                if (doorTiles.Contains(tile)) Problem($"{name} stands in front of a door");
            }

            // Streets and lanes stay clear to walk (R11401-1, #11423); a piece attached to the quay (a pier, a crane) is part of its
            // edge, not on its way.
            if (!piece.Attached && touched.Any(tile => Ground[tile.Row, tile.Column] is BlockTile.Street or BlockTile.Lane))
                Problem($"{name} stands on the street or a lane");

            placed.Add((name, corners, piece.Attached, false));
        }

        for (int first = 0; first < placed.Count; first++)
            for (int second = first + 1; second < placed.Count; second++)
                if (!(placed[first].Attached || placed[second].Attached) && Overlap(placed[first].Corners, placed[second].Corners) > OverlapArea)
                    Problem($"{placed[first].Name} and {placed[second].Name} overlap, so their faces would fight");

        foreach (BlockMarker marker in Markers)
        {
            string name = $"{marker.Kind} marker at ({marker.At.X}, {marker.At.Y})";
            CheckPlacement(name, marker.At, marker.Yaw, Problem);
            if (!MarkerKinds.Contains(marker.Kind)) Problem($"{name} is not one of {string.Join(", ", MarkerKinds)}");
            if (TileAt(marker.At) is null or BlockTile.Water) Problem($"{name} is not on the block's walkable ground");
            if (placed.Where(item => item.Building).Any(item => Contains(item.Corners, marker.At)))
                Problem($"{name} stands inside a building");
            if (marker.Kind == CounterMarker && TileAt(Place(marker.At, marker.Yaw, new(0, DoorStep))) != BlockTile.Street)
                Problem($"{name} does not face a street tile");
        }

        return problems;
    }

    /// <summary>Every street tile is reached from a street socket, so no paving is stranded, and every lane from the street or a lane socket.</summary>
    private void CheckStreetsJoin(Action<string> problem)
    {
        int rows = Ground.GetLength(0), columns = Ground.GetLength(1);
        bool[,] reached = new bool[rows, columns];
        Queue<(int Row, int Column)> open = new(Enum.GetValues<BlockSide>().Where(side => Edges[side] == BlockEdge.Street)
            .SelectMany(Sockets).Where(tile => Ground[tile.Row, tile.Column] == BlockTile.Street));
        foreach ((int row, int column) in open) reached[row, column] = true;
        while (open.TryDequeue(out (int Row, int Column) tile))
            foreach ((int row, int column) in new[] { (tile.Row - 1, tile.Column), (tile.Row + 1, tile.Column), (tile.Row, tile.Column - 1), (tile.Row, tile.Column + 1) })
                if (row >= 0 && column >= 0 && row < rows && column < columns && !reached[row, column] && Ground[row, column] == BlockTile.Street)
                {
                    reached[row, column] = true;
                    open.Enqueue((row, column));
                }

        int stranded = 0;
        for (int row = 0; row < rows; row++)
            for (int column = 0; column < columns; column++)
                if (Ground[row, column] == BlockTile.Street && !reached[row, column]) stranded++;
        if (stranded > 0) problem($"{stranded} street tiles are not joined to any street socket");

        // Lanes (#11423) lead off the joined street, or from a lane's own socket (#11452): each is reached from them through lanes.
        for (int row = 0; row < rows; row++)
            for (int column = 0; column < columns; column++)
                if (reached[row, column]) open.Enqueue((row, column));
        foreach ((int row, int column) in Enum.GetValues<BlockSide>().Where(side => Edges[side] == BlockEdge.Street).SelectMany(Sockets)
            .Where(tile => Ground[tile.Row, tile.Column] == BlockTile.Lane && !reached[tile.Row, tile.Column]))
        {
            reached[row, column] = true;
            open.Enqueue((row, column));
        }
        while (open.TryDequeue(out (int Row, int Column) tile))
            foreach ((int row, int column) in new[] { (tile.Row - 1, tile.Column), (tile.Row + 1, tile.Column), (tile.Row, tile.Column - 1), (tile.Row, tile.Column + 1) })
                if (row >= 0 && column >= 0 && row < rows && column < columns && !reached[row, column] && Ground[row, column] == BlockTile.Lane)
                {
                    reached[row, column] = true;
                    open.Enqueue((row, column));
                }

        int lost = 0;
        for (int row = 0; row < rows; row++)
            for (int column = 0; column < columns; column++)
                if (Ground[row, column] == BlockTile.Lane && !reached[row, column]) lost++;
        if (lost > 0) problem($"{lost} lane tiles are not joined to the street");
    }

    private bool IsSocket((int Row, int Column) tile) =>
        Enum.GetValues<BlockSide>().Where(side => Edges[side] == BlockEdge.Street).SelectMany(Sockets).Contains(tile);

    /// <summary>How far past each side a piece may reach: out over a water side only, by default by the length of a pier.</summary>
    private Vector4 Reach(float length = 12)
    {
        float Out(BlockSide side) => Edges[side] == BlockEdge.Water ? length : 0;
        return new(Out(BlockSide.West), Out(BlockSide.North), Out(BlockSide.East), Out(BlockSide.South));
    }

    private bool Inside(Vector2[] corners, Vector4 reach) => corners.All(corner =>
        corner.X >= -reach.X - Tolerance && corner.Y >= -reach.Y - Tolerance
        && corner.X <= Width + reach.Z + Tolerance && corner.Y <= Depth + reach.W + Tolerance);

    private const float Tolerance = .01f;

    private static void CheckPlacement(string name, Vector2 at, float yaw, Action<string> problem)
    {
        if (!OnSnap(at.X) || !OnSnap(at.Y)) problem($"{name} is not on the {Snap} m snap");
        if (MathF.Abs(MathF.IEEERemainder(yaw, YawStep)) > Tolerance) problem($"{name}'s yaw {yaw} is not a multiple of {YawStep} degrees");
    }

    private static bool OnSnap(float value) => MathF.Abs(MathF.IEEERemainder(value, Snap)) < Tolerance;

    private static (int Row, int Column) Cell(Vector2 point) => ((int)MathF.Floor(point.Y / TileMetres), (int)MathF.Floor(point.X / TileMetres));

    /// <summary>The block's tiles whose centres a convex footprint covers.</summary>
    private IEnumerable<(int Row, int Column)> Covered(Vector2[] corners)
    {
        for (int row = 0; row < Ground.GetLength(0); row++)
            for (int column = 0; column < Ground.GetLength(1); column++)
                if (Contains(corners, new((column + .5f) * TileMetres, (row + .5f) * TileMetres)))
                    yield return (row, column);
    }

    /// <summary>The block's tiles a convex footprint shares more than a sliver of.</summary>
    private IEnumerable<(int Row, int Column)> Touched(Vector2[] corners)
    {
        for (int row = 0; row < Ground.GetLength(0); row++)
            for (int column = 0; column < Ground.GetLength(1); column++)
            {
                Vector2 min = new(column * TileMetres, row * TileMetres), max = min + new Vector2(TileMetres);
                if (Overlap(corners, [min, new(max.X, min.Y), max, new(min.X, max.Y)]) > OverlapArea) yield return (row, column);
            }
    }

    /// <summary>Whether a point lies inside a convex polygon, either winding.</summary>
    private static bool Contains(Vector2[] polygon, Vector2 point)
    {
        int sign = 0;
        for (int index = 0; index < polygon.Length; index++)
        {
            Vector2 a = polygon[index], b = polygon[(index + 1) % polygon.Length];
            float cross = ((b.X - a.X) * (point.Y - a.Y)) - ((b.Y - a.Y) * (point.X - a.X));
            if (MathF.Abs(cross) < 1e-6f) continue;
            int side = MathF.Sign(cross);
            if (sign == 0) sign = side;
            else if (side != sign) return false;
        }

        return true;
    }

    /// <summary>The area two convex footprints share (Sutherland–Hodgman clip of one by the other).</summary>
    internal static float Overlap(Vector2[] subject, Vector2[] clip)
    {
        List<Vector2> output = [.. subject];
        float winding = MathF.Sign(Area(clip));
        for (int edge = 0; edge < clip.Length && output.Count > 0; edge++)
        {
            Vector2 a = clip[edge], b = clip[(edge + 1) % clip.Length];
            float Side(Vector2 p) => winding * (((b.X - a.X) * (p.Y - a.Y)) - ((b.Y - a.Y) * (p.X - a.X)));
            List<Vector2> input = output;
            output = [];
            for (int index = 0; index < input.Count; index++)
            {
                Vector2 current = input[index], previous = input[(index + input.Count - 1) % input.Count];
                float now = Side(current), before = Side(previous);
                if (now >= 0)
                {
                    if (before < 0) output.Add(Vector2.Lerp(previous, current, before / (before - now)));
                    output.Add(current);
                }
                else if (before >= 0)
                {
                    output.Add(Vector2.Lerp(previous, current, before / (before - now)));
                }
            }
        }

        return output.Count < 3 ? 0 : MathF.Abs(Area([.. output]));
    }

    private static float Area(Vector2[] polygon)
    {
        float sum = 0;
        for (int index = 0; index < polygon.Length; index++)
        {
            Vector2 a = polygon[index], b = polygon[(index + 1) % polygon.Length];
            sum += (a.X * b.Y) - (b.X * a.Y);
        }

        return sum / 2;
    }

    private static string Name(BlockSide side) => side.ToString().ToLowerInvariant();

    private static T Parse<T>(string key, string value) where T : struct, Enum =>
        Enum.TryParse(value, ignoreCase: true, out T parsed) && Enum.IsDefined(parsed)
            ? parsed
            : throw new InvalidDataException($"Town block '{key}' names '{value}', which is not a {typeof(T).Name}.");

    /// <summary>The ground letters: S street, L lane, Y yard, G garden, R grass, T terrain (the natural ground shows), W water.</summary>
    /// <summary>A ground tile's letter in a block file (#11404): the census and craft.town.probe print it.</summary>
    internal static char Letter(BlockTile tile) => tile switch
    {
        BlockTile.Street => 'S',
        BlockTile.Lane => 'L',
        BlockTile.Yard => 'Y',
        BlockTile.Garden => 'G',
        BlockTile.Grass => 'R',
        BlockTile.Terrain => 'T',
        _ => 'W',
    };

    private static BlockTile Tile(string key, char letter) => letter switch
    {
        'S' => BlockTile.Street,
        'L' => BlockTile.Lane,
        'Y' => BlockTile.Yard,
        'G' => BlockTile.Garden,
        'R' => BlockTile.Grass,
        'T' => BlockTile.Terrain,
        'W' => BlockTile.Water,
        _ => throw new InvalidDataException($"Town block '{key}' has ground letter '{letter}'; use S, L, Y, G, R, T or W."),
    };

    private static IEnumerable<JsonElement> Array(JsonElement root, string name) =>
        root.TryGetProperty(name, out JsonElement values) ? values.EnumerateArray() : [];

    private static float Number(JsonElement element, string name) =>
        element.TryGetProperty(name, out JsonElement value) ? value.GetSingle() : 0;

    private static Vector2 Point(JsonElement value) => new(value[0].GetSingle(), value[1].GetSingle());
}
