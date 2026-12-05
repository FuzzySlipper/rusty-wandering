using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using CraftSurvive.Game.Modules.Towns;
using CraftSurvive.Game.Modules.World;
using CraftSurvive.Game.Modules.WorldGen;
using CraftSurvive.Game.Tests;
using Rusty.Engine;
using Rusty.Engine.Interaction;
using Rusty.Engine.Testing;

const double Step = 1d / 60;
const float Tolerance = .001f;
const double PadHeight = 10;
byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

string directory = Path.Combine(AppContext.BaseDirectory, "Content");
Dictionary<string, ReadOnlyMemory<byte>> files = Directory.GetFiles(directory, "*", SearchOption.AllDirectories)
    .ToDictionary(file => Path.GetRelativePath(directory, file).Replace('\\', '/'), file => (ReadOnlyMemory<byte>)File.ReadAllBytes(file));
ProductContent content = new(files.Select(file => new ProductContentFile(Encoding.UTF8.GetBytes(file.Key), file.Value)).ToArray());
TownContent towns = TownContent.Read(content);

// Synthetic seated settlements: a port facing +X and a river town facing an arbitrary bearing.
static Settlement Seated(string name, SettlementKind kind, double x, double z, double bearing) =>
    new(name, kind, x, z, 0, SettlementReason.Mouth, 1) { Ground = new(x, z, Math.Cos(bearing), Math.Sin(bearing), PadHeight) };
static double Flat(double x, double z) => PadHeight;
TownSite[] sites = [.. new[] { Seated("Brackwater", SettlementKind.Port, 120, -40, 0), Seated("Two Waters", SettlementKind.Town, 30_000, 8_000, 2.2) }
    .Select(settlement => TownSite.For(settlement, towns, Flat)!)];

Check.Section("town content is complete and every reference resolves", () =>
{
    Check.That(towns.Layouts.Length == 2 && towns.LayoutFor(SettlementKind.Port)?.Key == "port" && towns.LayoutFor(SettlementKind.Town)?.Key == "landing",
        "a port and a river town each have their layout");
    Check.That(towns.LayoutFor(SettlementKind.Hold) is null, "the mountain hold has no town layout yet");
    foreach (KitPiece piece in towns.Kit.Values)
    {
        foreach (string mesh in new[] { piece.Mesh }.Concat(piece.Sign is KitSign sign ? [sign.Mesh] : []))
        {
            Check.That(files.TryGetValue(mesh, out ReadOnlyMemory<byte> glb), $"{piece.Key}: {mesh} is staged content");
            foreach (string uri in ImageUris(glb.Span))
                Check.That(files.ContainsKey(Path.GetDirectoryName(mesh)!.Replace('\\', '/') + "/" + uri), $"{piece.Key}: its texture {uri} is shared content");
        }

        Check.That(piece.Max.X > piece.Min.X && piece.Max.Y > piece.Min.Y && piece.Max.Z > piece.Min.Z, $"{piece.Key} has real bounds");
    }

    foreach ((string palette, IReadOnlyDictionary<string, Color> tints) in towns.Palettes)
        foreach (string material in tints.Keys)
            Check.That(towns.Kit.Values.Any(piece => piece.Materials.Contains(material)), $"palette {palette} tints a material the kit uses ({material})");
    Check.That(towns.Kit.Values.Where(piece => piece.Kind == "building").All(piece => piece.Entrance is not null && piece.Sign is not null),
        "every building has an entrance and a hanging sign");
    Check.Equal(towns.Kit.Count + towns.Kit.Values.Count(piece => piece.Sign is not null), files.Keys.Count(file => file.EndsWith(".glb", StringComparison.Ordinal)),
        "the kit stages exactly its own pieces; nothing from the old composed stage remains");
});

Check.Section("a town's piers reach its water (#10004)", () =>
{
    // Piers: a mirrored town still reaches out over its water, slides along the waterfront to deep water, or is dropped.
    TownLayout landing = towns.LayoutFor(SettlementKind.Town)!;
    LayoutPiece pier = landing.Pieces.Single(piece => piece.Pier);
    KitPiece kit = towns.Kit[pier.Piece];
    Settlement seated = Seated("Pierside", SettlementKind.Town, 0, 0, 0);
    TownFrame plain = new(0, PadHeight, 0, 1, 0, false), mirrored = plain with { Mirrored = true };
    foreach (TownFrame frame in new[] { plain, mirrored })
    {
        Vector3 reach = Vector3.Transform(Vector3.UnitX, frame.TurnAlong(pier.Yaw));
        Check.That(reach.X > .99f, $"a {(frame.Mirrored ? "mirrored" : "plain")} town's pier reaches out toward the water");
        (double ex, _, _) = frame.World(TownFrame.PierEnd(pier.At, pier.Yaw, kit.Max.X));
        Check.That(ex > TownGround.Waterfront + TownGround.ShoreFade, $"a {(frame.Mirrored ? "mirrored" : "plain")} town's pier ends out over the water");
    }

    double Deep(double x, double z) => x > TownGround.Waterfront ? 3 : -1;
    Check.That(TownSite.FitPier(pier, kit, mirrored, Deep) == pier, "a pier over deep water stands where its layout puts it");
    // Only a channel off to one side along the waterfront is deep enough: the pier slides the least way to it.
    double Channel(double x, double z) => x > TownGround.Waterfront && z > pier.At.Z + 3.5 ? 2 : .2;
    Check.That(TownSite.FitPier(pier, kit, plain, Channel) is LayoutPiece slid && Math.Abs(slid.At.Z - pier.At.Z - 4) < 1e-6,
        "a pier slides along the waterfront to the nearest water deep enough");
    Check.That(TownSite.FitPier(pier, kit, plain, (x, z) => .2) is null, "a pier with no deep water within its slide is dropped");
    TownSite dry = TownSite.For(seated, towns, Flat, (x, z) => -1)!;
    Check.That(!dry.Pieces.Any(piece => piece.Pier) && dry.Pieces.Count == landing.Pieces.Length - 1, "a town on dry ground stands no pier, and keeps the rest");
    Check.That(TownSite.For(seated, towns, Flat)!.Pieces.SequenceEqual(landing.Pieces), "without a water reading a town stands its layout as it is");
});

Check.Section("an authored quay block stands its water edge on the measured shore, its piers fitted to the water (#10004)", () =>
{
    TownBlock[] quays = [.. towns.Blocks.Values.Where(block => block.Edges.Values.Contains(BlockEdge.Water))];
    Check.That(quays.Any(block => block.Key == "landing-quay") && quays.All(block => block.Pieces.Any(piece => piece.Pier)), "the quay blocks carry their piers");
    // Every side a water edge might be on: the block turns that side onto the waterfront, the measured shore's line.
    foreach (TownBlock quay in quays)
        foreach (BlockSide side in Enum.GetValues<BlockSide>())
        {
            TownBlock turned = quay with { Edges = Enum.GetValues<BlockSide>().ToDictionary(s => s, s => s == side ? BlockEdge.Water : BlockEdge.Street) };
            BlockPlacement placed = BlockPlacement.OnWaterfront(turned, 5)!;
            Vector2[] corners = [placed.ToFrame(new(0, 0)), placed.ToFrame(new(quay.Width, 0)), placed.ToFrame(new(quay.Width, quay.Depth)), placed.ToFrame(new(0, quay.Depth))];
            Vector2[] waterSide = [.. turned.Border(side).Select(tile => placed.ToFrame(new((tile.Column + .5f) * TownBlock.TileMetres, (tile.Row + .5f) * TownBlock.TileMetres)))];
            Check.That(waterSide.All(point => Math.Abs(point.X - (TownGround.Waterfront - (TownBlock.TileMetres / 2))) < 1e-3)
                && corners.All(corner => corner.X <= TownGround.Waterfront + 1e-3) && Math.Abs(corners.Average(corner => corner.Y) - 5) < 1e-3,
                $"{quay.Key} with its water to the {side}: that edge lies on the waterfront, the block on the land side, its middle where asked");
        }

    BlockPlacement landing = BlockPlacement.OnWaterfront(towns.Blocks["landing-quay"], 0)!;
    BlockPiece pier = landing.Block.Pieces.Single(piece => piece.Pier);
    KitPiece kit = towns.Kit[pier.Piece];
    double Deep(double x, double z) => x > TownGround.Waterfront ? 3 : -1;
    TownFrame plain = new(0, PadHeight, 0, 1, 0, false), mirrored = plain with { Mirrored = true };
    foreach (TownFrame frame in new[] { plain, mirrored })
    {
        LayoutPiece stood = landing.Pieces(towns.Kit, frame, Deep).Single(piece => piece.Pier);
        (double ex, _, double ez) = frame.World(TownFrame.PierEnd(stood.At, stood.Yaw, kit.Max.X));
        Check.That(Deep(ex, ez) >= TownSite.PierDepthMetres && Math.Abs(stood.At.X - landing.ToFrame(pier.At).X) < 1e-4,
            $"landing-quay's pier on a {(frame.Mirrored ? "mirrored" : "plain")} town stands on the quay and ends over the water");
    }

    float home = landing.ToFrame(pier.At).Y;
    double Channel(double x, double z) => x > TownGround.Waterfront && z > home + 2.5 ? 2 : .2;
    Check.That(landing.Pieces(towns.Kit, plain, Channel).Single(piece => piece.Pier).At.Z is float slid && Math.Abs(slid - home - 3) < 1e-4,
        "landing-quay's pier slides along the waterfront to the nearest deep enough water");
    IReadOnlyList<LayoutPiece> dry = landing.Pieces(towns.Kit, plain, (x, z) => .2);
    Check.That(!dry.Any(piece => piece.Pier) && dry.Count == landing.Block.Pieces.Length - 1, "landing-quay on a shore too shallow drops its pier and keeps the rest");
    Check.That(landing.Pieces(towns.Kit, plain, null).Select(piece => piece.Piece).SequenceEqual(landing.Block.Pieces.Select(piece => piece.Piece)),
        "without a water reading a quay block stands every piece where it puts it");
    Check.That(BlockPlacement.OnWaterfront(towns.Blocks["houses"], 0) is null, "a block without a water edge is not stood on the waterfront");
});

Check.Section("a town's blocks each stand on their own ground's level, a metre apart at most, with an edge at each step (#11402)", () =>
{
    // A town at the origin facing +X (its water past x = 12), on the stand-in grid: two columns toward the water, two rows across.
    TownGround Town() => TownGround.Stood(SettlementKind.Town, 0, 0, 1, 0, 9.2);
    const double Surface = 8;
    Check.Equal(TownGround.BlockMetres, (double)TownBlock.Metres, "the ground's block is the product's town block");

    TownGround flat = TownGround.Levelled(Town(), (_, _) => 10.4, Surface);
    Check.That(flat.Grid.Fit == TownFit.Level && flat.Grid.Levels.All(level => level == 10), "a flat site's blocks all stand on its ground, rounded to a metre");
    Check.That(!flat.Steps().Any() && !TownEdges.For(flat).Any(), "a level town has no steps and no edges");
    Check.That(TownGround.Levelled(Town(), (_, _) => 4, Surface).Grid.Levels.All(level => level == 9),
        "a block over ground under the water stands a metre over the water at least, rounded up");

    // Rising 6 cm a metre inland: the landward column's mean is 12.2 m, the waterside's 10.2 m; evened, a metre apart.
    double Ramp(double x, double z) => 10 - (.06 * x);
    TownGround ramp = TownGround.Levelled(Town(), Ramp, Surface);
    Check.That(ramp.Grid is { Fit: TownFit.Level, Columns: 2, Rows: 2 } && ramp.Grid.Level(0, 0) == 11 && ramp.Grid.Level(0, 1) == 11
        && ramp.Grid.Level(1, 0) == 10 && ramp.Grid.Level(1, 1) == 10, $"a sloping site's higher block comes down to a metre over its neighbour ({string.Join(",", ramp.Grid.Levels)})");
    Check.That(ramp.LevelAt(-30, -5) == 11 && ramp.LevelAt(5, 20) == 10 && ramp.LevelAt(20, 0) is null, "a point's block and level, none past the waterfront");
    Check.That(ramp.Level(40, -30, -5) == 11 && ramp.Level(40, 5, 20) == 10, "the ground on a block is held to its level");

    // The pad meets the apron without a step and eases out to the natural ground; it never reaches the water past the waterfront.
    // Ten metres over the landward block, the apron's steepest metre rises under a metre; over its first metre from the pad it rises a little.
    const double Hill = 21, EdgeMetres = 1;
    double last = ramp.Level(Hill, ramp.Landward, 0), worst = 0, atEdge = 0;
    for (double x = ramp.Landward - 1; x >= ramp.Landward - TownGround.ApronMetres - 1; x--)
    {
        double here = ramp.Level(Hill, x, 0);
        worst = Math.Max(worst, Math.Abs(here - last));
        if (ramp.Landward - x <= EdgeMetres) atEdge = Math.Max(atEdge, Math.Abs(here - last));
        last = here;
    }

    Check.That(atEdge < .25 && worst <= TownGround.StepMetres && last == Hill,
        $"the apron eases from the pad to the natural ground without a step (steepest metre {worst:F2} m, {atEdge:F2} m at the pad's edge)");
    Check.Equal(0d, ramp.Weight(TownGround.Waterfront + TownGround.ShoreFade + .5, 0), "the pad leaves the water past the waterfront alone");

    // Each step carries walls its whole length, broken by steps at its street join, every piece turned toward the lower block.
    TownStep[] steps = [.. ramp.Steps()];
    TownEdgePiece[] edges = [.. TownEdges.For(ramp)];
    Check.That(steps.Length == 2 && steps.All(step => !step.Along && step.High == 11 && step.Low == 10), "the ramp steps once a row, between its two columns");
    Check.Equal(steps.Length * 3, edges.Length, "a step takes two walls and its steps");
    Check.Equal(TownEdges.WallMetres, (double)(towns.Kit[TownEdges.Wall].Max.Z - towns.Kit[TownEdges.Wall].Min.Z), "a wall piece is as long as the wall either side of a join");
    Check.That(towns.Kit[TownEdges.Steps].Max.Z - towns.Kit[TownEdges.Steps].Min.Z >= TownEdges.StepsMetres, "the steps fill the join");
    foreach (TownEdgePiece edge in edges)
    {
        double yaw = edge.Yaw * Math.PI / 180;
        // The piece's own +X in the frame: a turn about +Y (x' = cos, z' = -sin).
        (double toAlong, double toAcross) = (Math.Cos(yaw), -Math.Sin(yaw));
        Check.That(ramp.LevelAt(edge.Along + (2 * toAlong), edge.Across + (2 * toAcross)) == 10 && ramp.LevelAt(edge.Along - (2 * toAlong), edge.Across - (2 * toAcross)) == 11
            && edge.Level == 11, $"{edge.Piece} at ({edge.Along:F0}, {edge.Across:F0}) stands on the upper block, turned toward the lower");
    }

    // Across: a site that slopes across the frame steps between its rows, and the edges turn to face across.
    TownGround across = TownGround.Levelled(Town(), (x, z) => 10 + (.04 * z), Surface);
    // The waterfront's blocks share one level, so the rows step on the landward column only.
    TownStep[] rowSteps = [.. across.Steps().Where(step => step.Along)];
    Check.That(rowSteps.Length == 1 && rowSteps[0].FromAlong == across.Landward
        && TownEdges.For(across).Where(edge => edge.Along < across.Landward + TownGround.BlockMetres).All(edge => edge.Yaw is 90 or 270),
        "a step between rows runs along the frame");
    foreach (TownStep step in rowSteps)
    {
        double[] covered = [.. TownEdges.For(across).Where(e => Math.Abs(e.Across - step.FromAcross) < 1e-9 && e.Along >= step.FromAlong && e.Along <= step.ToAlong)
            .Select(e => e.Along - step.FromAlong)];
        Check.That(covered.Order().SequenceEqual([TownEdges.WallMetres / 2, TownGround.BlockMetres / 2, TownGround.BlockMetres - (TownEdges.WallMetres / 2)]),
            "a step's walls and steps cover it end to end");
    }

    // Too steep: twenty centimetres a metre drops the landward column; across as steeply, nothing is left to drop.
    TownGround steep = TownGround.Levelled(Town(), (x, z) => 10 - (.2 * x), Surface);
    Check.That(steep.Grid is { Fit: TownFit.Dropped, Columns: 1, Rows: 2 } && steep.Landward == TownGround.Waterfront - TownGround.BlockMetres,
        "a site too steep toward its water drops its landward column");
    TownGround port = TownGround.Levelled(TownGround.Stood(SettlementKind.Port, 0, 0, 1, 0, 9.2), (x, z) => 10 + (.25 * Math.Max(z, 16)), Surface);
    Check.That(port.Grid is { Fit: TownFit.Dropped, Rows: 2 } && port.Grid.AcrossMin == -48 && port.Grid.Levels.Max() - port.Grid.Levels.Min() <= TownGround.SteepMetres,
        $"a port too steep across drops the row on its steep side (rows from {port.Grid.AcrossMin:F0}, levels {string.Join(",", port.Grid.Levels)})");
    Check.That(TownGround.Levelled(Town(), (x, z) => 10 + (.3 * z), Surface).Grid.Fit == TownFit.Steep, "a site too steep for its least grid is passed over");
});

Check.Section("a town's buildings, doors and keepers stand on their block's ground, wherever its seat falls (#11402, R11402-2, R11402-3)", () =>
{
    const double Surface = 8, Top = 1;
    // The walked ground as the game reads it: the pad's level at a terrain column's corner, its top face a metre up.
    static Func<double, double, double> Walked(TownGround ground, Func<double, double, double> natural) =>
        (x, z) => ground.Level(natural(Math.Floor(x), Math.Floor(z)), Math.Floor(x), Math.Floor(z)) + Top;

    // R11402-3: a seat a fraction off the line between two rows at 9 and 10 m draws the town where its blocks are, not a metre off.
    TownGround split = TownGround.Stood(SettlementKind.Town, .25, .25, 1, 0, 9.2);
    split = split with { Grid = split.Grid with { Levels = [9, 10, 9, 10], Fit = TownFit.Level } };
    Check.Equal(Top, TownStanding.Drawn(split, Walked(split, (_, _) => 0)), "a seat on a row's step draws its blocks where the walked ground stands");

    // R11402-2: ground a metre higher on one side of the seat's line than the other. The waterfront's blocks, which the composed
    // town stands across, share one level; the landward ones keep their own and step between them.
    static double Sided(double x, double z) => z < 0 ? 9 : 10;
    foreach (SettlementKind kind in new[] { SettlementKind.Town, SettlementKind.Port })
    {
        TownGround ground = TownGround.Levelled(TownGround.Stood(kind, .25, .25, 1, 0, 9.2), Sided, Surface);
        int last = ground.Grid.Columns - 1;
        Check.That(Enumerable.Range(0, ground.Grid.Rows).All(row => ground.Grid.Level(last, row) == ground.Grid.Level(last, 0)),
            $"a {kind}'s waterfront blocks share one level ({string.Join(",", ground.Grid.Levels)})");
        Check.That(ground.Steps().Any(), $"a {kind}'s landward blocks keep their own levels and step between them");
        Settlement settlement = new("Sided", kind, .25, .25, 0, SettlementReason.Mouth, 1) { Ground = ground };
        TownSite site = TownSite.For(settlement, towns, Walked(ground, Sided))!;
        foreach (TownSite standing in new[] { site with { Frame = site.Frame with { Mirrored = false } }, site with { Frame = site.Frame with { Mirrored = true } } })
        {
            IReadOnlyList<string> problems = TownStanding.Problems(standing, towns.Kit, Walked(ground, Sided));
            Check.That(problems.Count == 0, problems.Count == 0
                ? $"a {kind}{(standing.Frame.Mirrored ? ", mirrored," : "")} stands its buildings on one block, its doors and keepers on the ground"
                : string.Join("; ", problems));
        }
    }

    // The validator sees what it guards: the reviewer's grid, its waterfront rows a metre apart, buries the landing's inn keeper.
    TownSite stepped = TownSite.For(new Settlement("Stepped", SettlementKind.Town, .25, .25, 0, SettlementReason.Mouth, 1) { Ground = split }, towns,
        Walked(split, (_, _) => 0))! with { Frame = new(.25, 9.2, .25, 1, 0, false) };
    Check.That(TownStanding.Problems(stepped, towns.Kit, Walked(split, (_, _) => 0)).Any(problem => problem.Contains("keeper stands -1.00 m", StringComparison.Ordinal)),
        "a keeper a step above its building's floor is reported");
});

Check.Section("every town block passes the block validator (#11401)", () =>
{
    Check.That(towns.Blocks.Count >= 7, "the first blocks, cut from the port and landing layouts, are read");
    foreach (string role in new[] { "inn", "provisioner", "quay", "market", "houses" })
        Check.That(towns.Blocks.Values.Any(block => block.Role == role), $"a block plays the role '{role}'");
    foreach (TownBlock block in towns.Blocks.Values)
    {
        IReadOnlyList<string> problems = block.Problems(towns.Kit, [.. towns.Services.Keys]);
        Check.That(problems.Count == 0, problems.Count == 0 ? $"{block.Key} is a sound block" : string.Join("; ", problems));
        Check.That(block.Ground.GetLength(0) == block.Deep * TownBlock.Tiles && block.Ground.GetLength(1) == block.Wide * TownBlock.Tiles,
            $"{block.Key} has {TownBlock.Tiles} ground tiles of {TownBlock.TileMetres} m a block side");
    }

    Check.That(TownBlock.Metres == TownBlock.Tiles * TownBlock.TileMetres, "a block's tiles span it exactly");
    Check.That(TownBlock.Metres % 8 == 0, "a block is whole cells of the dungeon lattice's 8 m");
});

Check.Section("the block validator names what is wrong and where (#11401)", () =>
{
    string source = Encoding.UTF8.GetString(files[TownBlock.Directory + "inn-yard.json"].Span);
    IReadOnlyList<string> Broken(Action<JsonObject> change)
    {
        JsonObject block = JsonNode.Parse(source)!.AsObject();
        change(block);
        return TownBlock.Read(TownBlock.Directory + "inn-yard.json", block.ToJsonString()).Problems(towns.Kit, [.. towns.Services.Keys]);
    }

    bool Says(IReadOnlyList<string> problems, string words) => problems.Any(problem => problem.StartsWith("inn-yard: ", StringComparison.Ordinal) && problem.Contains(words, StringComparison.Ordinal));
    static JsonArray Ground(JsonObject block, Func<int, string, string> row) =>
        [.. block["ground"]!.AsArray().Select((node, index) => (JsonNode)row(index, node!.GetValue<string>()))];

    Check.That(Says(Broken(block => block["edges"]!["west"] = "street"), "west side is a street but its socket tiles"), "a street side without street at its sockets");
    Check.That(Says(Broken(block => block["edges"]!["north"] = "water"), "north side is water"), "a water side that is not water");
    Check.That(Says(Broken(block => block["ground"] = Ground(block, (row, text) => row == 0 ? "SSSSSSSSSSSSSSSS" : text)), "open but a street reaches a socket"),
        "an open side a street runs into");
    Check.That(Says(Broken(block => block["ground"] = Ground(block, (row, text) => row == 3 ? text[..14] + "SS" : text)), "not joined to any street socket"),
        "stranded paving");
    Check.That(Says(Broken(block => block["buildings"]![0]!["at"] = new JsonArray(6, 4)), "does not open onto a street tile"),
        "a door that opens onto the yard");
    Check.That(Says(Broken(block => block["buildings"]![0]!["footprint"] = new JsonArray(8, 8)), "does not fit its"),
        "a building larger than its slot");
    Check.That(Says(Broken(block => block["buildings"]![0]!["at"] = new JsonArray(28, 9)), "footprint leaves the block"),
        "a slot hanging off the block");
    Check.That(Says(Broken(block => block["buildings"]![0]!["at"] = new JsonArray(6, 12)), "footprint covers street"),
        "a building on the street");
    Check.That(Says(Broken(block => block["buildings"]![0]!["fill"] = new JsonArray("barrel")), "not a kit building"),
        "a slot filled by a barrel");
    Check.That(Says(Broken(block => block["pieces"]![0]!["at"] = new JsonArray(6, 7)), "overlap, so their faces would fight"),
        "a barrel inside the inn");
    Check.That(Says(Broken(block => block["pieces"]![0]!["at"] = new JsonArray(31.5, 15)), "blocks a street socket"),
        "a barrel in the east socket");
    Check.That(Says(Broken(block => block["pieces"]![0]!["at"] = new JsonArray(6, 15)), "stands in front of a door"),
        "a barrel in the inn's doorway");
    // An interior street tile, neither a socket nor a doorway (R11401-1); attached to the quay, a piece is part of its edge.
    Check.That(Says(Broken(block => block["pieces"]![0]!["at"] = new JsonArray(20, 16)), "stands on the street"), "a loose piece on an interior street");
    Check.That(!Says(Broken(block => { block["pieces"]![0]!["at"] = new JsonArray(20, 16); block["pieces"]![0]!["attached"] = true; }), "stands on the street"),
        "an attached piece may stand on the street");
    Check.That(Says(Broken(block => block["pieces"]![0]!["at"] = new JsonArray(33, 5)), "leaves the block other than out over its water"),
        "a barrel off the block's land side");
    Check.That(Says(Broken(block => block["pieces"]![0]!["at"] = new JsonArray(13.2, 5)), "0.5 m snap"), "a piece off the snap");
    Check.That(Says(Broken(block => block["pieces"]![0]!["yaw"] = 7), "not a multiple of 15"), "a yaw off the step");
    Check.That(Says(Broken(block => block["markers"]![0]!["at"] = new JsonArray(6, 9)), "stands inside a building"),
        "a lamp inside the inn");
    Check.That(Says(Broken(block => block["markers"]![0]!["kind"] = "spawn"), "is not one of"), "an unknown marker kind");
    Check.That(Says(Broken(block => { block["markers"]![0]!["kind"] = "counter"; block["markers"]![0]!["yaw"] = 180; }), "does not face a street tile"),
        "a counter must face a street tile");
    Check.That(!Says(Broken(block => block["markers"]![0]!["kind"] = "counter"), "does not face a street tile"),
        "a counter facing the street passes");
    Check.Throws<InvalidDataException>(() => TownBlock.Read(TownBlock.Directory + "inn-yard.json", source.Replace("\"YYYY", "\"XYYY", StringComparison.Ordinal)),
        "an unknown ground letter fails the read");
    Check.Throws<InvalidDataException>(() => TownBlock.Read(TownBlock.Directory + "other.json", source), "a block stored under another name fails the read");
});

Check.Section("keepers' busts are parts rigs the Engine poses in the dialogue frame (#10027)", () =>
{
    TownPortrait[] portraits = [.. towns.People.Values.SelectMany(people => people).Select(person => person.Portrait).OfType<TownPortrait>()];
    Check.That(portraits.Length >= 2, "the innkeeper and a provisioner have portraits");
    foreach (TownPortrait portrait in portraits)
    {
        JsonElement root = StagedRig(portrait.Rig, [portrait.Rest, portrait.Talk]);
        // The frame is a square of whole texels from the rig's origin, so its edges fall on the texel grid the Engine draws.
        Check.That(new[] { portrait.FrameMinimum.X, portrait.FrameMinimum.Y, portrait.FrameUnits }.All(units => units % portrait.TexelUnits == 0),
            $"{portrait.Rig}'s frame lies on whole texels");
        Check.That(portrait.FrameUnits / portrait.TexelUnits == 127, $"{portrait.Rig}'s frame is 127 texels, 3 screen pixels a texel in the 381-pixel window");
        Check.That(root.GetProperty("slots")[0].GetProperty("name").GetString() == "ground", $"{portrait.Rig} draws its ground first, under the window");
    }

    Check.That(Math.Abs(TownModule.TalkSeconds("Yes.") - 1.2) < 1e-9 && Math.Abs(TownModule.TalkSeconds(new string('a', 400)) - 6) < 1e-9,
        "a short line still moves the mouth, and a long one stops before the reader is done");
    Check.That(Math.Abs(TownModule.TalkSeconds(new string('a', 45)) - 3) < 1e-9, "a line talks for about the time it takes to say");
    Check.That(!files.Keys.Any(file => file.StartsWith("towns/portraits/", StringComparison.Ordinal)), "no baked portrait loops are staged");
});

Check.Section("keepers stand at their doors as parts rigs the Engine poses (#10027)", () =>
{
    const double StepTolerance = 1e-3;
    TownFigure[] figures = [.. towns.People.Values.SelectMany(people => people).Select(person => person.Figure).OfType<TownFigure>()];
    Check.That(figures.Length >= 2, "the innkeeper and a provisioner stand at their doors");
    foreach (TownFigure figure in figures)
    {
        JsonElement root = StagedRig(figure.Rig, [figure.Clip]);
        // Drawn smooth and cut into 2-pixel screen blocks (rusty-engine #10716): 3 was too coarse for a figure about
        // 320 pixels tall in the inn's close view (/data/rusty-craftsurvive-old/docs/evidence/human-look/screen-pixel).
        Check.That(figure.PixelGrid == 2, $"{figure.Rig} draws on a 2-pixel screen grid");
        Check.That(figure.Palette.Length > 0, $"{figure.Rig} names the palette its blocks take");
        double seconds = root.GetProperty("animations").EnumerateArray()
            .First(clip => clip.GetProperty("name").GetString() == figure.Clip).GetProperty("duration").GetDouble();
        double steps = seconds * figure.PoseRate;
        // The exported duration carries float noise (8.000005 s), well under a thousandth of a step.
        Check.That(figure.PoseRate > 0 && Math.Abs(steps - Math.Round(steps)) < StepTolerance,
            $"{figure.Rig}'s {figure.Clip} steps a whole number of poses round its loop, so the wrap holds a pose like the rest");
    }

    foreach (string service in towns.Services.Keys)
        Check.That(towns.Layouts.SelectMany(layout => layout.Pieces).Where(piece => piece.Service == service)
            .All(piece => towns.Kit[piece.Piece].Keeper is not null), $"every {service} building has a spot for its keeper");
});

Check.Section("layouts stand on their pad, land side, with the arrival view outside the bubble", () =>
{
    // The composed layouts' flat disc about the seat (#9895), until town plans of blocks replace them (#11403).
    const float LayoutMetres = 24;
    foreach (TownLayout layout in towns.Layouts)
    {
        foreach (LayoutPiece placed in layout.Pieces)
        {
            KitPiece piece = towns.Kit[placed.Piece];
            Quaternion turn = Quaternion.CreateFromAxisAngle(Vector3.UnitY, placed.Yaw * MathF.PI / 180);
            Vector3[] corners = [.. Enumerable.Range(0, 8).Select(i => placed.At + Vector3.Transform(new Vector3(
                (i & 1) == 0 ? piece.Min.X : piece.Max.X, 0, (i & 4) == 0 ? piece.Min.Z : piece.Max.Z), turn))];
            Check.That(corners.All(c => new Vector2(c.X, c.Z).Length() <= LayoutMetres), $"{layout.Key}: {placed.Piece} stands on the flat pad");
            if (piece.Kind == "building")
            {
                Check.That(corners.All(c => c.X < TownGround.Waterfront), $"{layout.Key}: {placed.Piece} stands on the land side of the waterfront");
                Check.That(corners.All(c => new Vector2(c.X, c.Z).Length() < TownSite.BubbleMetres), $"{layout.Key}: {placed.Piece} is inside the bubble, never walked to");
            }
        }

        Check.That(layout.Paving.All(p => p.Length() <= LayoutMetres && p.X <= TownGround.Waterfront), $"{layout.Key}: the courtyard lies on the flat pad");
        Check.That(layout.Arrival.Length() > TownSite.BubbleMetres && layout.Arrival.X < TownGround.Waterfront - TownGround.ShoreFade,
            $"{layout.Key}: the traveller arrives outside the bubble, on land");
        Check.That(Vector2.Distance(layout.Arrival, new(layout.View.Eye.X, layout.View.Eye.Z)) < TownSite.DoorstepMetres * 2,
            $"{layout.Key}: the composed view stands beside where the traveller arrives");
        Check.Equal(2, layout.Pieces.Count(p => p.Service is not null), $"{layout.Key}: an inn and a provisioner can be entered");
    }
});

Check.Section("a town's identity, frame and bubble", () =>
{
    foreach (TownSite site in sites)
    {
        TownSite again = TownSite.For(site.Settlement, towns, Flat)!;
        Check.Equal(site.Recipe, again.Recipe, $"{site.Name}: the same settlement draws the same town");
        Check.That(site.ServiceNames.SequenceEqual(again.ServiceNames) && site.Keepers.SequenceEqual(again.Keepers), $"{site.Name}: names and keepers are stable");
        Check.That(towns.Services["inn"].Names[site.Settlement.Kind].Contains(site.ServiceNames["inn"]), $"{site.Name}: the inn's name suits a {site.Settlement.Kind}");
        Check.That(site.Holds(site.Frame.X, site.Frame.Z), $"{site.Name}: its seat is inside the bubble");
        (double ax, double az) = site.Arrival;
        Check.That(!site.Holds(ax, az), $"{site.Name}: the arrival point is outside the bubble");
        Check.That(site.Welcomes(ax, az), $"{site.Name}: a journey, a new game or leaving stands the traveller where entry is offered");
        (double ox, _, double oz) = site.Frame.World(new(-(float)(TownSite.BubbleMetres + TownSite.DoorstepMetres + 20), 0, 0));
        Check.That(!site.Welcomes(ox, oz), $"{site.Name}: well beyond the doorstep, nothing is offered");
        (double ex, _, double ez) = site.Frame.World(new(-(float)(TownSite.BubbleMetres + (TownSite.DoorstepMetres / 2)), 0, 0));
        Check.That(site.Welcomes(ex, ez), $"{site.Name}: walking up to the edge from inland offers entry");
        Check.That(!site.Welcomes(site.Frame.X, site.Frame.Z), $"{site.Name}: no offer is made from inside the bubble");
        (double wx, _, double wz) = site.Frame.World(new((float)TownGround.Waterfront + 6, 0, 0));
        Check.That(!site.Holds(wx, wz), $"{site.Name}: the water beside the quay is open to a swimmer or a boat");
        (double fx, _, double fz) = site.Frame.World(Vector3.UnitX);
        Check.That(Math.Abs(fx - site.Frame.X - site.Frame.FacingX) < 1e-6 && Math.Abs(fz - site.Frame.Z - site.Frame.FacingZ) < 1e-6,
            $"{site.Name}: the frame's +X faces the water");
        Vector3 front = Vector3.Transform(Vector3.UnitZ, site.Frame.Turn(0));
        Vector3 across = site.Frame.Direction(Vector3.UnitZ);
        Check.That(Vector3.Distance(front, across) < Tolerance, $"{site.Name}: a piece at yaw 0 faces the arrival view");
    }

    TownSite port = sites[0];
    TownSite mirrored = port with { Frame = port.Frame with { Mirrored = true } };
    (double px, _, double pz) = port.Frame.World(new(3, 0, 5));
    (double mx, _, double mz) = mirrored.Frame.World(new(3, 0, -5));
    Check.That(Math.Abs(px - mx) < 1e-9 && Math.Abs(pz - mz) < 1e-9, "a mirrored town places its layout across the water's line, not its meshes");
    Vector3 mirroredFront = Vector3.Transform(Vector3.UnitZ, mirrored.Frame.Turn(0));
    Check.That(Vector3.Distance(mirroredFront, mirrored.Frame.Direction(Vector3.UnitZ)) < Tolerance, "a mirrored town's pieces still face its arrival view");

    TownGround ground = port.Settlement.Ground;
    Check.Equal(1d, ground.Weight(ground.X, ground.Z), "the pad is flat at its seat");
    Check.Equal(0d, ground.Weight(ground.X - ground.ReachMetres - 1, ground.Z), "the pad leaves the land beyond its reach alone");
    Check.Equal(0d, ground.Weight(ground.X + TownGround.Waterfront + TownGround.ShoreFade + .5, ground.Z), "the pad leaves the water beside the quay alone");
    Check.Equal(PadHeight, ground.Level(55, ground.X - 3, ground.Z + 4), "ground on the pad is held to its level");
});

Check.Section("entry follows the expedition: walking, where the traveller stands; on the map, where the party stands still", () =>
{
    TownSite port = sites[0];
    (double ax, double az) = port.Arrival;
    (double fx, _, double fz) = port.Frame.World(new(-300, 0, 300));
    Check.Equal(port.Key, TownEntry.Offered(sites, false, (ax, az), null, false)?.Key, "walking up to the arrival point offers the town");
    Check.Equal(port.Key, TownEntry.Offered(sites, true, (ax, az), (ax, az), false)?.Key, "opening the map at the town offers it");
    Check.Equal(port.Key, TownEntry.Offered(sites, true, (fx, fz), (ax, az), false)?.Key, "a journey that stopped at the town offers it");
    Check.That(TownEntry.Offered(sites, true, (ax, az), (ax, az), true) is null, "setting out withdraws the offer at once");
    Check.That(TownEntry.Offered(sites, true, (ax, az), (fx, fz), true) is null, "a party travelling on is offered nothing");
    Check.That(TownEntry.Offered(sites, true, (ax, az), (fx, fz), false) is null,
        "a party stopped beyond the town is offered nothing, though the walking player's last position is still at it");
    Check.Equal(port.Key, TownEntry.Offered(sites, false, (ax, az), (fx, fz), false)?.Key, "walking again, the traveller's own position decides");
});

Check.Section("services come from data and answer to the visit's conditions", () =>
{
    TownSite port = sites[0], landing = sites[1];
    TownServices portInn = new(towns, port);
    TownConditions wetNight = new(true, true, true), dryDay = new(false, false, false), portDay = new(false, false, true);
    portInn.Record("inn", portInn.Offered("inn", "news", wetNight)!, wetNight, null);
    Check.That(portInn.Describe("inn", wetNight, _ => null).Text.Contains("quay", StringComparison.Ordinal), "a wet night at a port hears the harbour's news, not the ferry's");
    TownServices landingInn = new(towns, landing);
    landingInn.Record("inn", landingInn.Offered("inn", "news", dryDay)!, dryDay, null);
    Check.That(landingInn.Describe("inn", dryDay, _ => null).Text.Contains("ferry", StringComparison.Ordinal), "a river town talks of its ferry");
    Check.That(portInn.Offered("inn", "room", wetNight) is not null && portInn.Offered("inn", "room", portDay) is null, "a room for the night is offered at night");
    Check.That(portInn.Offered("inn", "fireside", portDay) is not null && portInn.Offered("inn", "fireside", wetNight) is null, "by day the inn offers a rest by the fire");
    ServiceChoice meal = portInn.Offered("inn", "meal", portDay)!;
    Check.Equal("", portInn.Unavailable("inn", meal, _ => null), "a meal is available");
    portInn.Record("inn", meal, portDay, new(true, "Food 20% → 60%"));
    Check.Equal(meal.Spent, portInn.Unavailable("inn", meal, _ => null), "a meal taken is spent for the visit");
    TownServiceUiFacts facts = portInn.Describe("inn", portDay, _ => null);
    Check.That(facts.Outcome == "Food 20% → 60%" && facts.Speaker == port.Keepers["inn"].Name, "the outcome and the keeper are published");
    Check.That(facts.Choices.Split(';').All(row => row.Split('|').Length == 6), "every choice row carries its six fields");
    Check.That(!facts.Text.Contains('{') && !facts.Choices.Contains('{'), "every placeholder is filled");
    TownServices provisioner = new(towns, port);
    ServiceChoice rations = provisioner.Offered("provisioner", "rations", portDay)!;
    Check.Equal(rations.Full, provisioner.Unavailable("provisioner", rations, choice => choice.Full), "the product's own reason (a full pack) is shown");
    portInn.Reset();
    Check.Equal("", portInn.Unavailable("inn", meal, _ => null), "a new visit offers the meal again");
});

using EngineTestHost host = EngineTestHost.Create(new EngineTestHostOptions { Content = files });
host.Call(engine =>
{
    WorldFrame frame = new();
    TownSite port = sites[0];

    Check.Section("a town stands in the world near the traveller and retires cleanly", () =>
    {
        PresentationReadout baseline = engine.Graphics.ReadPresentation();
        uint emitters = engine.Presentation.Read().ActiveEmitters;
        TownPresence presence = new(engine, content, towns, frame, Flat);
        presence.Follow(sites, port.Frame.X + 5_000, port.Frame.Z);
        Check.That(presence.Site is null, "a town far away is not drawn");
        for (int pass = 0; pass < 2; pass++)
        {
            presence.Follow(sites, port.Frame.X + 60, port.Frame.Z);
            Check.Equal(port.Key, presence.Site?.Key, "the nearest town within reach stands");
            int lamps = port.Layout.Pieces.Sum(piece => towns.Kit[piece.Piece].Lamps.Length) + towns.Kit[port.Landmark].Lamps.Length;
            int chimneys = port.Layout.Pieces.Sum(piece => towns.Kit[piece.Piece].Chimneys.Length);
            Check.Equal(lamps, presence.Lights, "every lamp is lit");
            Check.Equal(emitters + (uint)chimneys, engine.Presentation.Read().ActiveEmitters, "every chimney smokes, once");
            Check.Equal(2, presence.Services.Count, "the inn and the provisioner can be selected");
            AppearanceFact[] facts = presence.Facts;
            Check.That(facts.Select(fact => fact.ObjectId).Distinct().Count() == facts.Length, "each drawn piece has its own id");
            Check.That(facts.Length >= port.Layout.Pieces.Length + 1 + 2, "pieces, landmark, signs and the paving are drawn");
            engine.Graphics.PublishSnapshot(facts);
            presence.Advance(.5);
            Check.That(!presence.Facts.SequenceEqual(facts), "the hanging signs swing");
            presence.Follow(sites, port.Frame.X + 5_000, port.Frame.Z);
            engine.Graphics.PublishSnapshot(ReadOnlySpan<AppearanceFact>.Empty);
            presence.AfterAppearanceSnapshot();
            Check.That(presence.Site is null && presence.Lights == 0, "leaving the town's reach withdraws it");
            Check.Equal(emitters, engine.Presentation.Read().ActiveEmitters, "its smoke stops");
        }

        presence.Dispose();
        Check.Equal(baseline, engine.Graphics.ReadPresentation(), "standing a town twice and disposing leaves nothing behind");
    });

    Check.Section("a visit selects, converses, applies and leaves", () =>
    {
        TownUiFacts latest = default;
        TownPresence presence = new(engine, content, towns, frame, Flat);
        TownModule town = new(engine, towns, facts => latest = facts);
        presence.Follow(sites, port.Frame.X + 60, port.Frame.Z);
        Check.That(!town.Enter(sites[1], presence, new(false, false, false), frame, 1000), "a town that does not stand in the world cannot be entered");
        uint voices = engine.Audio.Read().ActiveVoices;
        InteractionTarget? earlier = null;
        for (int visit = 0; visit < 2; visit++)
        {
            Check.That(town.Enter(port, presence, new(false, false, true), frame, 1000), "the standing town opens");
            engine.Graphics.PublishSnapshot(presence.Facts);
            for (int i = 0; i < 120; i++) town.Present(Step);
            Check.That(town.OutdoorGain < Tolerance, "arrival completes the outdoor crossfade");
            Check.Equal(voices + 4, engine.Audio.Read().ActiveVoices, "one soundscape owns its four voices");
            Check.That(latest.Open && latest.Title == port.Name && latest.Anchors.Contains("inn|") && latest.Anchors.Contains("provisioner|"),
                "the town and both entrances are published");
            if (earlier is InteractionTarget old)
                Check.That(!town.Interactions.UseTarget(old).Performed, "a target from an earlier visit cannot select in a new one");
            earlier = town.ReadInteraction().Candidates.Span[0].Target;
            ulong id = ulong.Parse(latest.Visit, CultureInfo.InvariantCulture);
            foreach (string anchor in latest.Anchors.Split(';'))
            {
                string[] fields = anchor.Split('|');
                Check.Equal("1", fields[5], $"{fields[0]}'s entrance is in view");
                Vector2 label = new(float.Parse(fields[3], CultureInfo.InvariantCulture), float.Parse(fields[4], CultureInfo.InvariantCulture));
                town.Click(label - new Vector2(0, .03f));
                Check.Equal(fields[0], town.Selected?.Service, $"clicking just under {fields[0]}'s label selects it");
                for (int i = 0; i < 240; i++) town.Advance(Step);
                Check.Equal(Vector2.Zero, town.CameraOffset, "reading settles the camera");
                town.Back();
            }

            town.Select("inn");
            Check.That(latest.Service is TownServiceUiFacts inn && inn.Speaker == port.Keepers["inn"].Name, "the inn's keeper speaks");
            Check.That(town.Choose("inn", "news", id) is null && latest.Service!.Value.Text.Length > 0, "talk only replies");
            Check.That(town.Choose("provisioner", "rations", id) is null, "a different counter cannot accept a hidden action");
            Check.That(town.Choose("inn", "meal", id + 1) is null, "a delayed choice from another visit is refused");
            TownServiceRequest? meal = town.Choose("inn", "meal", id);
            Check.That(meal is { Choice.Action: "meal" }, "a meal is handed to the product to apply");
            town.Record(meal!.Value, new(true, "Food 20% → 60%"), new(false, false, true));
            Check.Equal("Food 20% → 60%", latest.Service!.Value.Outcome, "the product's outcome is shown");
            Check.That(town.Choose("inn", "meal", id) is null, "a meal taken is not offered twice");
            town.Back();
            Check.That(town.Open && town.Selected is null, "Back never departs");
            town.Leave();
            Check.That(!latest.Open, "leaving publishes a closed view");
            for (int i = 0; i < 180; i++) town.Present(Step);
            Check.Equal(voices, engine.Audio.Read().ActiveVoices, "departure releases the soundscape after fading");
            Check.Equal(1f, town.OutdoorGain, "the outdoors regains its sound");
        }

        town.Offer(port.Name);
        Check.Equal(port.Name, latest.Prompt, "the doorstep offers entry by name");
        presence.Follow(sites, port.Frame.X + 5_000, port.Frame.Z);
        engine.Graphics.PublishSnapshot(ReadOnlySpan<AppearanceFact>.Empty);
        presence.AfterAppearanceSnapshot();
        town.Dispose();
        presence.Dispose();
    });
});

return Check.Finish("towns");

static string[] ImageUris(ReadOnlySpan<byte> glb)
{
    int length = BitConverter.ToInt32(glb[12..16]);
    using JsonDocument document = JsonDocument.Parse(glb.Slice(20, length).ToArray());
    return document.RootElement.TryGetProperty("images", out JsonElement images)
        ? [.. images.EnumerateArray().Select(image => image.GetProperty("uri").GetString()!)]
        : [];
}

// A staged rig-c model the Engine reads, with these clips, its pages staged PNGs beside it.
JsonElement StagedRig(string rig, string[] clips)
{
    Check.That(files.TryGetValue(rig, out ReadOnlyMemory<byte> model), $"{rig} is staged");
    JsonElement root = JsonDocument.Parse(model).RootElement;
    Check.That(root.GetProperty("spec").GetString() == "rigc-compiled/3", $"{rig} is a rig-c model the Engine reads");
    foreach (string clip in clips)
        Check.That(root.GetProperty("animations").EnumerateArray().Any(entry => entry.GetProperty("name").GetString() == clip), $"{rig} has its clip '{clip}'");
    string folder = rig[..(rig.LastIndexOf('/') + 1)];
    // The Engine finds each region on a page, read from the file beside the model under the page's name.
    foreach (JsonElement named in root.GetProperty("pages").EnumerateArray())
        Check.That(files.TryGetValue(folder + named.GetProperty("name").GetString(), out ReadOnlyMemory<byte> page) && page.Span[..8].SequenceEqual(Png),
            $"{rig} page {named.GetProperty("name").GetString()} is a staged PNG beside it");
    string[] regions = [.. root.GetProperty("pages").EnumerateArray().SelectMany(named => named.GetProperty("regions").EnumerateArray())
        .Select(region => region.GetProperty("name").GetString()!)];
    foreach (JsonProperty slot in root.GetProperty("skins")[0].GetProperty("attachments").EnumerateObject())
        foreach (JsonProperty attachment in slot.Value.EnumerateObject())
            if (attachment.Value.GetProperty("kind").GetString() == "region")
                Check.That(regions.Contains(attachment.Name), $"{rig} region {attachment.Name} is on a page");
    return root;
}
