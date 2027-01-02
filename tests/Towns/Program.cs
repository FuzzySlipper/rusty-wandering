using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using CraftSurvive.Game.Modules.Inventory;
using CraftSurvive.Game.Modules.Quests;
using CraftSurvive.Game.Modules.Sky;
using CraftSurvive.Game.Modules.Towns;
using CraftSurvive.Game.Modules.Trading;
using CraftSurvive.Game.Modules.World;
using CraftSurvive.Game.Modules.WorldGen;
using CraftSurvive.Game.Tests;
using Rusty.Engine;
using Rusty.Engine.Interaction;
using Rusty.Engine.Testing;
using RustyWorlds.Days;
using RustyWorlds.Noticing;
using RustyWorlds.Questing;
using RustyWorlds.Residents;
using RustyWorlds.Trading;
using WorldsBuilding = RustyWorlds.Towns.Building;

const double Step = 1d / 60;
const float Tolerance = .001f;
const double PadHeight = 10;
byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

string directory = Path.Combine(AppContext.BaseDirectory, "Content");
Dictionary<string, ReadOnlyMemory<byte>> files = Directory.GetFiles(directory, "*", SearchOption.AllDirectories)
    .ToDictionary(file => Path.GetRelativePath(directory, file).Replace('\\', '/'), file => (ReadOnlyMemory<byte>)File.ReadAllBytes(file));
ProductContent content = new(files.Select(file => new ProductContentFile(Encoding.UTF8.GetBytes(file.Key), file.Value)).ToArray());
TownContent towns = TownContent.Read(content);

// Synthetic seated settlements on the grid drawn for them: a port facing +X and a river town facing an arbitrary bearing. A port
// is the capital, which keeps the hand-laid plan (#11452), unless it is one of the further ports. One beside water has a wheel's
// water all along its waterfront (#11487), as measured on deep water.
static Settlement Seated(string name, SettlementKind kind, double x, double z, double bearing, bool capital = true, bool inland = false)
{
    Settlement settlement = new(name, kind, x, z, 0, SettlementReason.Mouth, 1) { Capital = capital && kind == SettlementKind.Port, Walked = true };
    return settlement with
    {
        Ground = TownGround.Stood(kind, settlement.Key, x, z, Math.Cos(bearing), Math.Sin(bearing), PadHeight) with { Inland = inland, WheelWater = inland ? 0 : ulong.MaxValue },
    };
}
static double Flat(double x, double z) => PadHeight;
static bool Throws(Action action)
{
    try { action(); return false; }
    catch (InvalidOperationException) { return true; }
}
TownSite[] sites = [.. new[] { Seated("Brackwater", SettlementKind.Port, 120, -40, 0), Seated("Two Waters", SettlementKind.Town, 30_000, 8_000, 2.2) }
    .Select(settlement => TownSite.For(settlement, towns, Flat)!)];

Check.Section("town content is complete and every reference resolves", () =>
{
    Check.That(towns.HandLaid.Count(plan => plan.For.Contains(SettlementKind.Port)) == 1, "the start port is hand-laid");
    Check.That(sites.Length == 2 && sites.All(site => site is not null), "a port and a river town each get a plan");
    Check.That(TownSite.For(Seated("Highhold", SettlementKind.Hold, 0, 0, 0), towns, Flat) is null, "the mountain hold has no town plan yet");
    Check.That(!files.Keys.Any(file => file.StartsWith("towns/layouts/", StringComparison.Ordinal)), "no composed layout is staged (#11403)");
    foreach (KitPiece piece in towns.Kit.Values)
    {
        foreach (string mesh in new[] { piece.Mesh }.Concat(piece.Sign is KitSign sign ? [sign.Mesh] : [])
            .Concat(piece.Wear?.Values.Select(wear => wear.Mesh) ?? []))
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
    Check.That(towns.Kit.Values.Where(piece => piece.Kind == "building" && !piece.Lot).All(piece => piece.Entrance is not null && piece.Keeper is not null),
        "every building has an entrance and a place for its keeper; a building lot has neither (#11407)");
    Check.That(towns.Kit.Values.Where(piece => piece.Kind == "building" && piece.Key.StartsWith("inn-", StringComparison.Ordinal)).All(piece => piece.Sign is not null && piece.Space is not null),
        "every inn hangs a sign and has a room");
    Check.That(towns.Kit.Values.Where(piece => piece.Counter).All(piece => piece.Entrance is not null && piece.Keeper is not null && piece.Space is not null),
        "every market stall has a counter to stand at, a keeper behind it and a room for its interior (#11406)");
    Check.Equal(towns.Kit.Count + towns.Kit.Values.Count(piece => piece.Sign is not null) + towns.Kit.Values.Sum(piece => piece.Wear?.Count ?? 0)
        + (2 * towns.Kit.Values.Count(piece => piece.Wheel is not null)),
        files.Keys.Count(file => file.EndsWith(".glb", StringComparison.Ordinal)),
        "the kit stages exactly its own pieces, signs, wear overlays (#11486) and mill wheels and pits (#11487); nothing from the old composed stage remains");
});

Check.Section("a town's piers reach its water, slide along it to deep water or are dropped (#10004)", () =>
{
    // Every quay block, turned and flipped as a plan lays it on the waterfront, reaches its piers out over the water.
    // A mill's quay (#11487) has its mill at the water instead.
    TownBlock[] quays = [.. towns.Variants.Values.Where(block => block.Role == TownPlanner.Quay && !TownPlanner.Mill(block))];
    Check.That(quays.Length >= 3 && quays.All(block => block.Pieces.Any(piece => piece.Pier)), $"the quay blocks carry their piers ({quays.Length} quay variants)");
    TownFrame frame = new(0, PadHeight, 0, 1, 0);
    foreach (TownBlock quay in quays)
        foreach (BlockPiece pier in quay.Pieces.Where(piece => piece.Pier))
        {
            Vector3 reach = Vector3.Transform(Vector3.UnitX, frame.Turn(pier.Yaw));
            Check.That(reach.X > .99f, $"{quay.Key}'s {pier.Piece} reaches out toward the water (yaw {pier.Yaw})");
        }

    Settlement seated = Seated("Pierside", SettlementKind.Town, 0, 0, 0);
    TownSite site = TownSite.For(seated, towns, Flat)!;
    TownPiece[] piers = [.. site.Pieces.Where(piece => piece.Pier)];
    Check.That(piers.Length >= site.Plan.Rows - 1, $"a river town's quays stand their piers ({piers.Length} on {site.Plan.Rows} quays)");
    foreach (TownPiece pier in piers)
    {
        (double ex, _, _) = frame.World(TownFrame.PierEnd(pier.At, pier.Yaw, towns.Kit[pier.Piece].Max.X));
        Check.That(ex > TownGround.Waterfront + TownGround.ShoreFade, $"{pier.Piece} at {pier.At.Z:F0} across ends out over the water");
    }

    TownPiece first = piers[0];
    KitPiece kit = towns.Kit[first.Piece];
    double Deep(double x, double z) => x > TownGround.Waterfront ? 3 : -1;
    Check.That(TownSite.FitPier(first, kit, frame, Deep) == first, "a pier over deep water stands where its block puts it");
    // Only a channel off to one side along the waterfront is deep enough: the pier slides the least way to it.
    double Channel(double x, double z) => x > TownGround.Waterfront && z > first.At.Z + 3.5 ? 2 : .2;
    Check.That(TownSite.FitPier(first, kit, frame, Channel) is TownPiece slid && Math.Abs(slid.At.Z - first.At.Z - 4) < 1e-6,
        "a pier slides along the waterfront to the nearest water deep enough");
    Check.That(TownSite.FitPier(first, kit, frame, (x, z) => .2) is null, "a pier with no deep water within its slide is dropped");
    TownSite dry = TownSite.For(seated, towns, Flat, (x, z) => -1)!;
    Check.That(!dry.Pieces.Any(piece => piece.Pier) && dry.Pieces.Count == site.Pieces.Count - piers.Length, "a town on dry ground stands no pier, and keeps the rest");
});

Check.Section("a town's blocks each stand on their own ground's level, a metre apart at most, with an edge at each step (#11402)", () =>
{
    // A town at the origin facing +X (its water past x = 12), on the least grid: two columns toward the water, two rows across.
    static TownGround Grid(int columns, int rows) => new(0, 0, 1, 0, 9.2) { Grid = TownGround.Unlevelled(columns, rows, 9.2) };
    TownGround Town() => Grid(2, 2);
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
    // Each block keeps its own level (#11403): the rows step on every column, the waterfront's too.
    TownStep[] rowSteps = [.. across.Steps().Where(step => step.Along)];
    Check.That(rowSteps.Length == 2 && rowSteps.Select(step => step.FromAlong).Order().SequenceEqual([across.Landward, across.Landward + TownGround.BlockMetres])
        && TownEdges.For(across).All(edge => edge.Yaw is 90 or 270),
        $"a step between rows runs along the frame, on every column ({string.Join(",", across.Grid.Levels)})");
    foreach (TownStep step in rowSteps)
    {
        double[] covered = [.. TownEdges.For(across).Where(e => Math.Abs(e.Across - step.FromAcross) < 1e-9 && e.Along >= step.FromAlong && e.Along <= step.ToAlong)
            .Select(e => e.Along - step.FromAlong)];
        Check.That(covered.Order().SequenceEqual([TownEdges.WallMetres / 2, TownGround.BlockMetres / 2, TownGround.BlockMetres - (TownEdges.WallMetres / 2)]),
            "a step's walls and steps cover it end to end");
    }

    // Too steep: six centimetres a metre over three columns drops the landward one; a town keeps two, a land column for its
    // services (#11403), so twenty centimetres a metre over two stands, its landward blocks cut down to a step over the waterfront's;
    // across as steeply, nothing is left to drop.
    TownGround steep = TownGround.Levelled(Grid(3, 2), (x, z) => 10 - (.06 * x), Surface);
    Check.That(steep.Grid is { Fit: TownFit.Dropped, Columns: 2, Rows: 2 } && steep.Landward == TownGround.Waterfront - (2 * TownGround.BlockMetres),
        $"a site too steep toward its water drops its landward column ({steep.Grid.Columns}x{steep.Grid.Rows} {steep.Grid.Fit})");
    TownGround cut = TownGround.Levelled(Town(), (x, z) => 10 - (.2 * x), Surface);
    Check.That(cut.Grid is { Fit: TownFit.Level, Columns: 2, Rows: 2 } && cut.Grid.Level(0, 0) - cut.Grid.Level(1, 0) == TownGround.StepMetres,
        $"a site steep toward its water keeps its two columns, the landward cut down to a step over the waterfront ({string.Join(",", cut.Grid.Levels)})");
    TownGround port = TownGround.Levelled(Grid(2, 3), (x, z) => 10 + (.25 * Math.Max(z, 16)), Surface);
    Check.That(port.Grid is { Fit: TownFit.Dropped, Rows: 2 } && port.Grid.AcrossMin == -48 && port.Grid.Levels.Max() - port.Grid.Levels.Min() <= TownGround.SteepMetres,
        $"a port too steep across drops the row on its steep side (rows from {port.Grid.AcrossMin:F0}, levels {string.Join(",", port.Grid.Levels)})");
    Check.That(TownGround.Levelled(Town(), (x, z) => 10 + (.3 * z), Surface).Grid.Fit == TownFit.Steep, "a site too steep for its least grid is passed over");

    // Water across the grid (#11452): a stream 12 m up beside a flat site (its blocks at 10 m) on the rows past z = 20 floods the
    // last row, which is dropped; one standing under the pad's level is built over; one over every block of the least grid
    // passes the site over. Dry, the water changes nothing.
    static double Stream(double x, double z, double surface) => z > 20 && z < 24 ? surface : double.NegativeInfinity;
    TownGround crossed = TownGround.Levelled(Grid(2, 3), (_, _) => 10.4, Surface, TownGround.LeastBlocks, (x, z) => Stream(x, z, 12));
    Check.That(crossed.Grid is { Fit: TownFit.Dropped, Columns: 2, Rows: 2 } && crossed.Grid.AcrossMin == -48,
        $"a stream over a row of the pad drops that row ({crossed.Grid.Columns}x{crossed.Grid.Rows} from {crossed.Grid.AcrossMin:F0}, {crossed.Grid.Fit})");
    Check.That(TownGround.Levelled(Grid(2, 3), (_, _) => 10.4, Surface, TownGround.LeastBlocks, (x, z) => Stream(x, z, 9)).Grid is { Fit: TownFit.Level, Rows: 3 },
        "water standing under the pad's level is built over");
    Check.That(TownGround.Levelled(Town(), (_, _) => 10.4, Surface, TownGround.LeastBlocks, (_, _) => 12).Grid.Fit == TownFit.Wet,
        "a site with water over its least grid is passed over");
    Check.That(TownGround.Levelled(Grid(2, 3), Ramp, Surface, TownGround.LeastBlocks, (_, _) => double.NegativeInfinity).Grid.Levels
        .SequenceEqual(TownGround.Levelled(Grid(2, 3), Ramp, Surface).Grid.Levels), "dry ground levels as it did without water");
});

Check.Section("a town's grid size is drawn from its key: the port's fixed, a river town's two or three blocks a side (#11403)", () =>
{
    Check.Equal((TownGround.PortColumns, TownGround.PortRows), TownGround.Sized(SettlementKind.Port, "town:Brackwater"), "the port is the size of its hand-laid plan");
    HandLaidPlan laid = towns.HandLaid.Single(plan => plan.For.Contains(SettlementKind.Port));
    Check.Equal((laid.Columns, laid.Rows), (TownGround.PortColumns, TownGround.PortRows), "the hand-laid port fills the port's grid");
    HashSet<(int, int)> sizes = [];
    foreach (string name in new[] { "Wending", "Two Waters", "Millbrook", "Otterholt", "Fernford", "Ashby", "Coldwell", "Harrowmere", "Stonebridge", "Elmstead" })
    {
        (int columns, int rows) size = TownGround.Sized(SettlementKind.Town, Settlement.KeyFor(name));
        Check.That(size.columns is >= TownGround.LeastBlocks and <= TownGround.MostBlocks && size.rows is >= TownGround.LeastBlocks and <= TownGround.MostBlocks
            && size == TownGround.Sized(SettlementKind.Town, Settlement.KeyFor(name)), $"{name} is {size.columns}x{size.rows}, the same each time");
        Check.Equal(size, (Seated(name, SettlementKind.Town, 0, 0, 0).Ground.Grid.Columns, Seated(name, SettlementKind.Town, 0, 0, 0).Ground.Grid.Rows),
            $"{name} stands on the grid drawn for it");
        sizes.Add(size);
    }

    Check.That(sizes.Count >= 3, $"river towns differ in size ({string.Join(", ", sizes.Select(size => $"{size.Item1}x{size.Item2}"))})");
});

Check.Section("a town's buildings, doors and keepers stand on their block's ground, wherever its seat falls (#11402, R11402-2, R11402-3)", () =>
{
    const double Surface = 8, Top = 1;
    // The walked ground as the game reads it: the pad's level at a terrain column's corner, its top face a metre up.
    static Func<double, double, double> Walked(TownGround ground, Func<double, double, double> natural) =>
        (x, z) => ground.Level(natural(Math.Floor(x), Math.Floor(z)), Math.Floor(x), Math.Floor(z)) + Top;

    // R11402-3: a seat a fraction off the line between two rows at 9 and 10 m draws the town where its blocks are, not a metre off.
    TownGround split = new TownGround(.25, .25, 1, 0, 9.2) with { Grid = new(2, 2, -TownGround.BlockMetres, [9, 10, 9, 10], TownFit.Level) };
    Check.Equal(Top, TownStanding.Drawn(split, Walked(split, (_, _) => 0)), "a seat on a row's step draws its blocks where the walked ground stands");

    // R11402-2: ground a metre higher on one side of the seat's line than the other. Every block keeps its own level (#11403), the
    // waterfront's too, and the plan stands each block's buildings, doors and keepers on it.
    static double Sided(double x, double z) => z < 0 ? 9 : 10;
    foreach ((string name, SettlementKind kind) in new[] { ("Sided", SettlementKind.Town), ("Wending", SettlementKind.Town), ("Brackwater", SettlementKind.Port),
        ("Hawkridge", SettlementKind.Village) })
    {
        Settlement settlement = new(name, kind, .25, .25, 0, SettlementReason.Mouth, 1) { Capital = kind == SettlementKind.Port };
        int least = kind == SettlementKind.Village ? TownGround.LeastVillageBlocks : TownGround.LeastBlocks;
        TownGround ground = TownGround.Levelled(TownGround.Stood(kind, settlement.Key, .25, .25, 1, 0, 9.2), Sided, Surface, least);
        int last = ground.Grid.Columns - 1;
        if (ground.Grid.Rows > 1)
            Check.That(Enumerable.Range(0, ground.Grid.Rows).Select(row => ground.Grid.Level(last, row)).Distinct().Count() == 2,
                $"{name}'s waterfront blocks keep their own levels either side of the line ({string.Join(",", ground.Grid.Levels)})");
        settlement = settlement with { Ground = ground };
        TownSite site = TownSite.For(settlement, towns, Walked(ground, Sided))!;
        IReadOnlyList<string> problems = TownStanding.Problems(site, towns.Kit, Walked(ground, Sided));
        Check.That(problems.Count == 0, problems.Count == 0
            ? $"{name} ({kind}, {ground.Grid.Columns}x{ground.Grid.Rows}) stands its buildings on one block, its doors and keepers on the ground"
            : string.Join("; ", problems));

        // The validator sees what it guards: a service's block a metre over the ground the game walks puts its keeper off it.
        TownPiece inn = site.Pieces.First(piece => piece.Service is "inn" or "provisioner");
        (double ix, double iz) = ground.World(inn.At.X, inn.At.Z);
        (int column, int row) = ground.Block(ground.Local(ix, iz).Along, ground.Local(ix, iz).Across)!.Value;
        double[] raised = [.. ground.Grid.Levels];
        raised[(column * ground.Grid.Rows) + row] += 1;
        TownSite lifted = site with { Settlement = settlement with { Ground = ground with { Grid = ground.Grid with { Levels = raised } } } };
        // The town is drawn from its seat's block, so a service on that block rises with all of it: a one-block village's always does.
        if (ground.Block(ground.Local(ground.X, ground.Z).Along, ground.Local(ground.X, ground.Z).Across) == (column, row)) continue;
        Check.That(TownStanding.Problems(lifted, towns.Kit, Walked(ground, Sided)).Any(problem => problem.Contains("keeper stands", StringComparison.Ordinal)),
            $"{name}: a keeper a step off the ground under it is reported");
    }
});

Check.Section("every grid a river town may have gets a plan by the role rules, the same plan for the same town (#11403)", () =>
{
    Check.That(towns.Variants.Count > towns.Blocks.Count, $"the library lays turned and flipped blocks ({towns.Variants.Count} variants of {towns.Blocks.Count} blocks)");
    Dictionary<(int, int), int> distinct = [];
    foreach ((int columns, int rows) in new[] { (2, 2), (2, 3), (3, 2), (3, 3) })
    {
        HashSet<string> plans = [];
        int failed = 0;
        foreach (string name in new[] { "Wending", "Two Waters", "Millbrook", "Otterholt", "Fernford" })
        {
            Settlement settlement = new(name, SettlementKind.Town, 0, 0, 0, SettlementReason.Mouth, 1)
            {
                Ground = new TownGround(0, 0, 1, 0, 10) { Grid = TownGround.Unlevelled(columns, rows, 10) },
            };
            TownPlan? plan = TownPlanner.For(settlement, towns);
            if (plan is null) { failed++; continue; }
            plans.Add(plan.Describe);
            IReadOnlyList<string> problems = [.. TownPlanner.Problems(plan, towns), .. TownPlanner.RoleProblems(plan, towns)];
            Check.That(problems.Count == 0, problems.Count == 0 ? $"{name} on {columns}x{rows}: {plan.Describe}" : string.Join("; ", problems));
            Check.Equal(plan.Describe, TownPlanner.For(settlement, towns)!.Describe, $"{name} on {columns}x{rows} lays the same plan again");
        }

        Check.That(failed == 0, $"every town on a {columns}x{rows} grid gets a plan ({failed} without)");
        distinct[(columns, rows)] = plans.Count;
    }

    Check.That(distinct.Values.All(count => count >= 3), $"towns of one size differ ({string.Join(", ", distinct.Select(d => $"{d.Key.Item1}x{d.Key.Item2}: {d.Value} plans of 5"))})");
});

Check.Section("the hand-laid port plan keeps the rules and is cut to the grid its ground kept (#11403)", () =>
{
    HandLaidPlan port = towns.HandLaid.Single(plan => plan.For.Contains(SettlementKind.Port));
    foreach ((int columns, int rows, int first) in new[] { (port.Columns, port.Rows, 0), (port.Columns - 1, port.Rows, 0), (port.Columns, port.Rows - 1, 0), (port.Columns, port.Rows - 1, 1) })
    {
        TownGrid full = TownGround.Unlevelled(port.Columns, port.Rows, 10);
        TownGrid grid = TownGround.Unlevelled(columns, rows, 10) with { AcrossMin = full.AcrossMin + (first * TownGround.BlockMetres) };
        Settlement settlement = new("Brackwater", SettlementKind.Port, 0, 0, 0, SettlementReason.Mouth, 1) { Capital = true, Ground = new TownGround(0, 0, 1, 0, 10) { Grid = grid } };
        TownPlan? plan = TownPlanner.For(settlement, towns);
        Check.That(plan is not null, $"the port on {columns}x{rows} from row {first} gets a plan");
        if (plan is null) continue;
        IReadOnlyList<string> problems = TownPlanner.Problems(plan, towns);
        Check.That(problems.Count == 0, problems.Count == 0 ? $"the port on {columns}x{rows} from row {first}: {plan.Source} {plan.Describe}" : string.Join("; ", problems));
        if (columns == port.Columns && rows == port.Rows)
            Check.Equal(port.Key, plan.Source, "the whole port grid stands its hand-laid plan");
    }

    Check.That(port.Capital, "the hand-laid port plan is the capital's");
});

Check.Section("a further port takes the port plan as laid or mirrored, drawn from its key, with buildings of its own (#11452)", () =>
{
    HashSet<string> sources = [];
    TownPlan capital = TownPlanner.For(Seated("Brackwater", SettlementKind.Port, 0, 0, 0), towns)!;
    foreach (string name in new[] { "Saltmouth", "Seagate", "Gullhaven", "Westreach" })
        foreach ((int columns, int rows) in name == "Saltmouth"
            ? new[] { (TownGround.PortColumns, TownGround.PortRows), (TownGround.PortColumns - 1, TownGround.PortRows), (TownGround.PortColumns, TownGround.PortRows - 1) }
            : new[] { (TownGround.PortColumns, TownGround.PortRows) })
        {
            Settlement settlement = new(name, SettlementKind.Port, 0, 0, 0, SettlementReason.Mouth, 1) { Ground = new TownGround(0, 0, 1, 0, 10) { Grid = TownGround.Unlevelled(columns, rows, 10) } };
            TownPlan? plan = TownPlanner.For(settlement, towns);
            Check.That(plan is not null, $"{name} on {columns}x{rows} gets a plan");
            if (plan is null) continue;
            IReadOnlyList<string> problems = TownPlanner.Problems(plan, towns);
            Check.That(problems.Count == 0, problems.Count == 0 ? $"{name} on {columns}x{rows}: {plan.Source} {plan.Describe}" : string.Join("; ", problems));
            sources.Add(plan.Source);
            if (columns == TownGround.PortColumns && rows == TownGround.PortRows && plan.Source == capital.Source)
                Check.That(!plan.Fills.SequenceEqual(capital.Fills), $"{name} draws buildings of its own");
        }

    // A cut a plan's rules refuse falls back to the role rules, as the capital's does.
    Check.That(sources.IsSupersetOf(["port", "port" + HandLaidPlan.MirroredSuffix]), $"further ports stand the port plan as laid and mirrored ({string.Join(", ", sources)})");
});

Check.Section("every grid a village may have gets a plan from the village library, by water or inland, the same plan for the same village (#11452)", () =>
{
    string[] names = ["Hawkridge", "Marsh Gibbon", "Sedgewick", "Wickham", "Kettlewell", "Dunmore", "Holloway", "Oakhurst", "Thornbury", "Brookend", "Ashby", "Netherby"];
    foreach (string name in names)
    {
        (int columns, int rows) size = TownGround.Sized(SettlementKind.Village, "village:" + name);
        Check.That(size.columns is >= TownGround.LeastVillageBlocks and <= TownGround.MostVillageBlocks && size.rows is >= TownGround.LeastVillageBlocks and <= TownGround.MostVillageBlocks,
            $"{name} is {size.columns}x{size.rows} blocks");
    }

    int markets = 0, marketless = 0;
    foreach (bool inland in new[] { false, true })
        foreach ((int columns, int rows) in new[] { (1, 1), (1, 2), (2, 1), (2, 2) })
        {
            int failed = 0;
            HashSet<string> plans = [];
            foreach (string name in names)
            {
                Settlement settlement = new(name, SettlementKind.Village, 0, 0, 0, SettlementReason.StreamMeeting, 1)
                {
                    Ground = new TownGround(0, 0, 1, 0, 10) { Grid = TownGround.Unlevelled(columns, rows, 10), Inland = inland },
                };
                TownPlan? plan = TownPlanner.For(settlement, towns);
                if (plan is null) { failed++; continue; }
                plans.Add(plan.Describe);
                IReadOnlyList<string> problems = [.. TownPlanner.Problems(plan, towns), .. TownPlanner.RoleProblems(plan, towns)];
                Check.That(problems.Count == 0, problems.Count == 0 ? $"{name} on {columns}x{rows}{(inland ? " inland" : "")}: {plan.Describe}" : string.Join("; ", problems));
                Check.Equal(plan.Describe, TownPlanner.For(settlement, towns)!.Describe, $"{name} on {columns}x{rows} lays the same plan again");
                // A plan is remembered by whether it stands inland too: asked the other way round, in either order, the village lays its own.
                Check.Equal(inland, plan.Inland, $"{name} on {columns}x{rows}{(inland ? " inland" : "")} lays a plan for where it stands");
                Settlement opposite = settlement with { Ground = settlement.Ground with { Inland = !inland } };
                Check.Equal(!inland, TownPlanner.For(opposite, towns)?.Inland ?? !inland, $"{name} on {columns}x{rows}{(inland ? "" : " inland")} asked after is laid for where it stands");
                TownBlock[] blocks = [.. plan.All().Select(cell => towns.Variants[cell.Cell.Variant])];
                Check.That(blocks.All(block => block.Suits(SettlementKind.Village) && !block.Suits(SettlementKind.Town)), $"{name}: every block is a village block");
                bool market = blocks.Any(block => block.Role == TownPlanner.Market);
                if (columns * rows >= TownPlanner.VillageMarketFromCells) { if (market) markets++; else marketless++; }
                // Paving only where a market stands (#11452): a village's ways are trodden lanes.
                Check.That(market || blocks.All(block => !block.Ground.Cast<BlockTile>().Contains(BlockTile.Street)), $"{name}: paved only in a market");
                Check.That(plan.Fills.Values.All(fill => towns.Kit[fill].Suits(SettlementKind.Village)), $"{name}: every building is built for a village");
                if (!inland)
                    Check.That(Enumerable.Range(0, rows).All(row => blocks[((columns - 1) * rows) + row].Edges[BlockSide.East] != BlockEdge.Street),
                        $"{name}: no lane runs into its water");
            }

            Check.That(failed == 0, $"every village on a {columns}x{rows} grid{(inland ? " inland" : "")} gets a plan ({failed} without)");
            Check.That(columns * rows == 1 || plans.Count >= 3, $"villages of {columns}x{rows} differ ({plans.Count} plans of {names.Length})");
        }

    Check.That(markets > 0 && marketless > 0, $"some villages of four blocks have a market and some have none ({markets} with, {marketless} without)");
});

Check.Section("a hamlet, a farmstead and a trading post get plans of their own blocks, by water or inland, the same plan again (#11453)", () =>
{
    string[] names = ["Hawkridge", "Sedgewick", "Kettlewell", "Holloway", "Thornbury", "Ashby", "Netherby", "Fenwick"];
    foreach (string name in names)
    {
        Check.Equal((1, 1), TownGround.Sized(SettlementKind.Farmstead, "farmstead:" + name), $"the farmstead {name} is one block");
        Check.Equal((1, 1), TownGround.Sized(SettlementKind.TradingPost, "post:" + name), $"the trading post {name} is one block");
        (int columns, int rows) hamlet = TownGround.Sized(SettlementKind.Hamlet, "hamlet:" + name);
        Check.That(hamlet.columns * hamlet.rows is >= 2 and <= 4 && hamlet.columns <= 2 && hamlet.rows <= 2,
            $"the hamlet {name} is {hamlet.columns}x{hamlet.rows}: two to four farmsteads");
    }

    (SettlementKind Kind, (int, int)[] Grids)[] kinds =
    [
        (SettlementKind.Farmstead, [(1, 1)]),
        (SettlementKind.TradingPost, [(1, 1)]),
        (SettlementKind.Hamlet, [(1, 1), (1, 2), (2, 1), (2, 2)]),
    ];
    foreach ((SettlementKind kind, (int, int)[] grids) in kinds)
        foreach (bool inland in new[] { false, true })
            foreach ((int columns, int rows) in grids)
            {
                int failed = 0;
                HashSet<string> plans = [];
                foreach (string name in names)
                {
                    Settlement settlement = new(name, kind, 0, 0, 0, SettlementReason.StreamMeeting, 1)
                    {
                        Ground = new TownGround(0, 0, 1, 0, 10) { Grid = TownGround.Unlevelled(columns, rows, 10), Inland = inland },
                    };
                    TownPlan? plan = TownPlanner.For(settlement, towns);
                    if (plan is null) { failed++; continue; }
                    plans.Add(plan.Describe);
                    string at = $"the {kind} {name} on {columns}x{rows}{(inland ? " inland" : "")}";
                    IReadOnlyList<string> problems = [.. TownPlanner.Problems(plan, towns), .. TownPlanner.RoleProblems(plan, towns)];
                    Check.That(problems.Count == 0, problems.Count == 0 ? $"{at}: {plan.Describe}" : string.Join("; ", problems));
                    Check.Equal(plan.Describe, TownPlanner.For(settlement, towns)!.Describe, $"{at} lays the same plan again");
                    TownBlock[] blocks = [.. plan.All().Select(cell => towns.Variants[cell.Cell.Variant])];
                    Check.That(blocks.All(block => block.Suits(kind) && !block.Suits(SettlementKind.Town) && !block.Suits(SettlementKind.Village)),
                        $"{at}: every block is one of its own");
                    Check.That(plan.Fills.Values.All(fill => towns.Kit[fill].Suits(kind)), $"{at}: every building is built for a {kind}");
                    int traders = blocks.Sum(block => block.Buildings.Count(building => building.Service == TownPlanner.Provisioner));
                    Check.That(kind == SettlementKind.TradingPost ? traders == 1 : traders == 0, $"{at}: keeps {traders} traders");
                    if (kind != SettlementKind.TradingPost)
                        Check.That(blocks.All(block => block.Buildings.Any(building => building.Type == "house") && block.Buildings.Any(building => building.Type == "barn")),
                            $"{at}: every block is a farmstead, a house and a barn");
                    else
                        Check.That(blocks.All(block => block.Pieces.Count(piece => piece.Piece == "palisade") >= 30), $"{at}: the post stands in its palisade");
                    if (!inland)
                        Check.That(Enumerable.Range(0, rows).All(row => blocks[((columns - 1) * rows) + row].Edges[BlockSide.East] != BlockEdge.Street),
                            $"{at}: no lane runs into its water");
                }

                Check.That(failed == 0, $"every {kind} on a {columns}x{rows} grid{(inland ? " inland" : "")} gets a plan ({failed} without)");
                Check.That(kind == SettlementKind.TradingPost || columns * rows > 1 || plans.Count >= 2, $"{kind}s of {columns}x{rows} differ ({plans.Count} plans of {names.Length})");
            }
});

Check.Section("a town grows by swapping a block for one with the same building slots, and a revisit finds it as it was swapped (#11407)", () =>
{
    // Slot signatures: a swap block keeps its block's sides, ground and slots in every turn and flip; a slot's service, place or the
    // ground under a block parts them.
    TownBlock[] swapping = [.. towns.Blocks.Values.Where(block => block.SwapOf is not null)];
    Check.That(swapping.Length >= 3, $"the library has blocks to swap in ({swapping.Length})");
    foreach (TownBlock block in swapping)
    {
        TownBlock of = towns.Blocks[block.SwapOf!];
        Check.Equal(of.SlotSignature, block.SlotSignature, $"{block.Key} keeps the slots, sides and ground of {of.Key}");
        Check.That(block.Buildings.Any(building => building.Type == "lot") && block.Buildings.Zip(of.Buildings).Any(pair => pair.First.Type != pair.Second.Type),
            $"{block.Key} has a building lot where {of.Key} has a building");
        foreach (int turn in new[] { 0, 90, 180, 270 })
            foreach (bool flip in new[] { false, true })
            {
                string variant = TownBlock.Variant(block.Key, turn, flip), from = TownBlock.Variant(of.Key, turn, flip);
                if (!towns.Variants.ContainsKey(variant)) continue;
                Check.That(towns.SwapGroups.TryGetValue(from, out string[]? group) && group.Contains(variant), $"{from} swaps with {variant}");
                Check.That(towns.SwapGroups[variant].Contains(from), $"{variant} swaps back with {from}");
            }
    }

    foreach ((string variant, string[] group) in towns.SwapGroups)
        foreach (string other in group)
            Check.Equal(towns.Variants[variant].SlotSignature, towns.Variants[other].SlotSignature, $"{variant} and {other} share a signature");
    TownBlock houses = towns.Blocks["houses"];
    Check.That(houses.Turned(90, false).SlotSignature != houses.SlotSignature, "a turned block is a signature of its own: its sides and slots moved");
    Check.That((houses with { Buildings = [houses.Buildings[0] with { Service = TownPlanner.Inn }, .. houses.Buildings[1..]] }).SlotSignature != houses.SlotSignature,
        "a slot that keeps a service is no swap for one that keeps none");
    Check.That((houses with { Buildings = [houses.Buildings[0] with { At = houses.Buildings[0].At + Vector2.UnitX }, .. houses.Buildings[1..]] }).SlotSignature != houses.SlotSignature,
        "a slot moved a metre is no swap");
    BlockTile[,] ground = (BlockTile[,])houses.Ground.Clone();
    ground[0, 0] = BlockTile.Yard;
    Check.That((houses with { Ground = ground }).SlotSignature != houses.SlotSignature, "a block with other ground tiles is no swap: the walked ground stays as laid");

    // The rules never lay a swap block: a town is laid as it was before any swap.
    Settlement[] places =
    [
        .. sites.Select(site => site.Settlement),
        .. new[] { "Hawkridge", "Sedgewick", "Kettlewell", "Holloway", "Thornbury", "Ashby" }.SelectMany(name => new[]
        {
            Seated(name, SettlementKind.Town, 2_000, 300, 1.1),
            new Settlement(name, SettlementKind.Village, 0, 0, 0, SettlementReason.StreamMeeting, 1) { Ground = new TownGround(0, 0, 1, 0, 10) { Grid = TownGround.Unlevelled(2, 2, 10), Inland = true } },
            new Settlement(name, SettlementKind.Hamlet, 0, 0, 0, SettlementReason.StreamMeeting, 1) { Ground = new TownGround(0, 0, 1, 0, 10) { Grid = TownGround.Unlevelled(2, 1, 10), Inland = true } },
            new Settlement(name, SettlementKind.Farmstead, 0, 0, 0, SettlementReason.StreamMeeting, 1) { Ground = new TownGround(0, 0, 1, 0, 10) { Grid = TownGround.Unlevelled(1, 1, 10), Inland = true } },
        }),
    ];
    int swappable = 0;
    HashSet<SettlementKind> grown = [];
    TownContent again = TownContent.Read(content);
    foreach (Settlement place in places)
    {
        if (TownPlanner.For(place, towns) is not TownPlan laid) continue;
        Check.That(laid.All().All(cell => towns.Variants[cell.Cell.Variant].SwapOf is null) && laid.Swaps.Count == 0, $"{place.Key}: the rules lay no swap block");
        ulong identity = TownPlanner.Hash(place.Key);
        foreach ((int column, int row, PlanCell cell) in laid.All())
            foreach (string choice in TownDevelopment.Choices(laid, towns, column, row))
            {
                swappable++;
                string at = $"{place.Key} cell {column},{row}: {cell.Variant} to {choice}";
                TownSwap swap = new(column, row, choice, 12);
                Check.That(TownDevelopment.Refused(laid, towns, swap) is null, $"{at} is a swap");
                TownPlan grownPlan = TownDevelopment.Developed(laid, [swap], towns, identity);
                Check.Equal(choice, grownPlan.At(column, row).Variant, $"{at}: the cell is laid with the swap");
                Check.That(grownPlan.Swaps.Count == 1 && grownPlan.Swaps[0] == swap, $"{at}: the plan keeps the swap and its day");
                IReadOnlyList<string> problems = [.. TownPlanner.Problems(grownPlan, towns), .. TownPlanner.RoleProblems(grownPlan, towns)];
                Check.That(problems.Count == 0, problems.Count == 0 ? $"{at} keeps the town sound" : string.Join("; ", problems));
                Check.That(TownPlanner.SurfacesOf(grownPlan, towns).SequenceEqual(TownPlanner.SurfacesOf(laid, towns)), $"{at}: the ground tiles the terrain lays are the same");
                Check.That(laid.All().Where(other => (other.Column, other.Row) != (column, row)).All(other =>
                    towns.Variants[other.Cell.Variant].Buildings.All(building => grownPlan.Fills[(other.Column, other.Row, building.Slot)] == laid.Fills[(other.Column, other.Row, building.Slot)])),
                    $"{at}: every other cell's buildings stand as they were");
                TownBlock from = towns.Variants[cell.Variant], to = towns.Variants[choice];
                foreach (BlockBuilding building in to.Buildings)
                {
                    string fill = grownPlan.Fills[(column, row, building.Slot)];
                    Check.That(building.Fill.Contains(fill), $"{at}: slot {building.Slot} is filled from its own list ({fill})");
                    if (from.Buildings.First(other => other.Slot == building.Slot) is { } was && was.Type == building.Type)
                        Check.Equal(laid.Fills[(column, row, building.Slot)], fill, $"{at}: slot {building.Slot} keeps its {was.Type}");
                }

                // A revisit, a restored save or another session lay the same town from the same key and swaps.
                again.Plans.Clear();
                Settlement revisited = place with { };
                TownPlan revisit = TownDevelopment.Developed(TownPlanner.For(revisited, again)!, [swap], again, identity);
                Check.Equal(grownPlan.Describe, revisit.Describe, $"{at}: a revisit finds the same blocks");
                Check.That(grownPlan.Fills.OrderBy(fill => fill.Key).SequenceEqual(revisit.Fills.OrderBy(fill => fill.Key)), $"{at}: a revisit finds the same buildings");
                // Swapped back, the town is the one the rules laid.
                TownPlan back = TownDevelopment.Developed(laid, [swap, new TownSwap(column, row, cell.Variant, 20)], towns, identity);
                Check.That(back.Describe == laid.Describe && back.Fills.OrderBy(fill => fill.Key).SequenceEqual(laid.Fills.OrderBy(fill => fill.Key)) && back.Swaps.Count == 0,
                    $"{at}: swapped back, the town is as the rules laid it");
                grown.Add(place.Kind);
            }

        // A block from another group, or a cell off the grid, is refused, and laying it leaves the plan as it was.
        TownSwap stray = new(0, 0, "market-square", 3), off = new(laid.Columns, 0, laid.At(0, 0).Variant, 3);
        if (!TownDevelopment.Choices(laid, towns, 0, 0).Contains(stray.Variant))
            Check.That(TownDevelopment.Refused(laid, towns, stray) is not null && TownDevelopment.Developed(laid, [stray], towns, identity) == laid,
                $"{place.Key}: market-square does not swap into {laid.At(0, 0).Variant}");
        Check.That(TownDevelopment.Refused(laid, towns, off) is not null, $"{place.Key}: a cell off the grid is refused");
    }

    Check.That(swappable >= 10, $"towns of several kinds have cells to swap ({swappable})");
    Check.That(grown.Contains(SettlementKind.Town) && grown.Contains(SettlementKind.Village) && (grown.Contains(SettlementKind.Hamlet) || grown.Contains(SettlementKind.Farmstead)),
        $"a town, a village and a farm each grow a lot ({string.Join(", ", grown)})");

    // A swapped town stands its lot where its house stood, on the same frame, and a site laid without swaps is the town as laid.
    (TownSite town, int c, int r, string lot) = places.Where(place => place.Kind == SettlementKind.Town).Select(place => TownSite.For(place, towns, Flat)).OfType<TownSite>()
        .SelectMany(site => site.Plan.All().SelectMany(cell => TownDevelopment.Choices(site.Plan, towns, cell.Column, cell.Row)
            .Where(choice => towns.Variants[choice].Buildings.Any(building => building.Type == TownBlock.LotType))
            .Select(choice => (site, cell.Column, cell.Row, choice))))
        .First();
    TownSite swapped = TownSite.For(town.Settlement, towns, Flat, null, [new TownSwap(c, r, lot, 5)])!;
    Check.That(swapped.Frame == town.Frame && swapped.Palette == town.Palette, $"{town.Key}: the swapped town stands on its frame in its palette");
    Check.That(swapped.Pieces.Count(piece => piece.Piece == "building-lot") == 1 + town.Pieces.Count(piece => piece.Piece == "building-lot"), $"{town.Key}: the lot stands in the swapped cell");
    Check.That(TownSite.For(town.Settlement, towns, Flat, null, [])!.Pieces.SequenceEqual(town.Pieces), $"{town.Key}: no swaps lay the town as it was");

    // The development saves and restores as it was made.
    SaveIdentity identityOfWorld = new(1, 77);
    TownDevelopmentCodec codec = new(identityOfWorld);
    StoredSwap[] saved = [new(TownPlanner.Hash("town:A"), 0, 1, TownPlanner.Hash("houses-lot"), 90, true, 40), new(TownPlanner.Hash("town:A"), 1, 0, TownPlanner.Hash("houses"), 0, false, 41)];
    saved = [.. saved.OrderBy(swap => (swap.Town, swap.Column, swap.Row))];
    Check.That(codec.Decode(codec.Encode(saved)).SequenceEqual(saved), "the development round-trips through its save");
    Check.That(Throws(() => codec.Encode([saved[0], saved[0]])), "a cell swapped twice is no save");
    Check.That(Throws(() => codec.Encode([saved[0] with { Turn = 45 }])), "a block turned other than by quarters is no save");
});

Check.Section("the town's buildings are built from parameters, each for the settlement types its palette set suits (#11468)", () =>
{
    KitPiece[] generated = [.. towns.Kit.Values.Where(piece => piece.Kind == "building")];
    Check.That(generated.All(piece => piece.Settlements is { Length: > 0 }), "every building names the settlement types it is built for");
    foreach (string design in new[] { "cottage", "town-house", "inn", "shop", "booth" })
        Check.That(generated.Count(piece => piece.Key.StartsWith(design + "-", StringComparison.Ordinal)) >= 2, $"the {design} is built in at least two palette sets");
    Check.That(generated.Count(piece => piece.Counter && piece.Key.StartsWith("shop-", StringComparison.Ordinal)) >= 2, "a house with a counter bay is a shop, in two sets or more");
    // A town of each planned type draws every slot from buildings built for it, never the fallback to every fill.
    foreach (TownBlock block in towns.Blocks.Values)
        foreach (SettlementKind kind in block.Settlements)
            foreach (BlockBuilding slot in block.Buildings)
                Check.That(slot.Fill.Any(fill => towns.Kit[fill].Suits(kind)), $"{block.Key}/{slot.Slot}: some fill is built for a {kind}");
    Check.That(!towns.Kit.Values.Where(piece => piece.Key.StartsWith("town-house-", StringComparison.Ordinal)).Any(piece => piece.Suits(SettlementKind.Village) || piece.Suits(SettlementKind.Hamlet)),
        "no town house stands in a village or a hamlet");
});

Check.Section("a design is built in several variants within a set, and a town draws next-door slots apart (#11488)", () =>
{
    // Variant 1 keeps the key <design>-<set>; later variants add -<n> and differ in front, footprint, chimney, props or finish.
    KitPiece[] generated = [.. towns.Kit.Values.Where(piece => piece.Kind == "building")];
    foreach ((string design, int count) in new[] { ("cottage", 3), ("town-house", 2), ("shop", 2) })
        foreach (KitPiece first in generated.Where(piece => piece.Key.StartsWith(design + "-", StringComparison.Ordinal) && !char.IsDigit(piece.Key[^1])))
        {
            for (int n = 2; n <= count; n++)
            {
                KitPiece? later = towns.Kit.GetValueOrDefault($"{first.Key}-{n}");
                Check.That(later is not null, $"{first.Key} has a variant {n}");
                if (later is null) continue;
                bool differs = later.Min != first.Min || later.Max != first.Max || later.Entrance != first.Entrance || !later.Materials.SequenceEqual(first.Materials);
                Check.That(differs && later.Mesh != first.Mesh, $"{later.Key} is its own building, not a copy of {first.Key}");
                Check.That(later.Settlements!.SequenceEqual(first.Settlements!), $"{later.Key} suits what {first.Key} suits");
            }
        }

    // Every slot that lists a design's first variant lists its later ones too.
    foreach (TownBlock block in towns.Blocks.Values)
        foreach (BlockBuilding slot in block.Buildings)
            foreach (string fill in slot.Fill.Where(fill => towns.Kit.ContainsKey(fill + "-2")))
                Check.That(slot.Fill.Contains(fill + "-2"), $"{block.Key}/{slot.Slot}: lists {fill}'s variants");

    // Next door: two slots whose middles stand closer than NextDoorMetres never get the same building while another is suited.
    Settlement[] more = [.. new[] { "Ashford", "Millbrook", "Kelpmouth", "Low Crossing", "Fenwick", "Harrow End" }
        .Select((name, i) => Seated(name, i % 2 == 0 ? SettlementKind.Town : SettlementKind.Port, 4_000 * (i + 1), -3_000 * i, 0.7 * i))];
    TownContent fresh = TownContent.Read(content);
    int pairs = 0;
    foreach (TownSite site in sites.Concat(more.Select(settlement => TownSite.For(settlement, towns, Flat)!)))
    {
        TownPlan plan = site.Plan;
        List<(Vector2 At, string Fill, string[] Suited, string Name)> slots = [];
        foreach ((int column, int row, PlanCell cell) in plan.All())
            foreach (BlockBuilding building in towns.Variants[cell.Variant].Buildings)
                slots.Add((new Vector2(column, row) * TownBlock.Metres + building.At, plan.Fills[(column, row, building.Slot)],
                    TownPlanner.Worthy(TownPlanner.Suited(building, towns, site.Settlement.Kind), towns, TownWealth.At(plan.Wealth, towns.Variants[cell.Variant])),
                    $"{column},{row}/{building.Slot}"));
        for (int a = 0; a < slots.Count; a++)
            for (int b = a + 1; b < slots.Count; b++)
            {
                if (Vector2.Distance(slots[a].At, slots[b].At) >= TownPlanner.NextDoorMetres) continue;
                pairs++;
                Check.That(slots[a].Fill != slots[b].Fill || slots[b].Suited.Length == 1,
                    $"{site.Name}: next-door slots {slots[a].Name} and {slots[b].Name} stand different buildings ({slots[a].Fill}, {slots[b].Fill})");
            }

        // A fresh read has its own plan cache, so this plan is drawn again from scratch rather than read back.
        TownPlan again = TownSite.For(site.Settlement, fresh, Flat)!.Plan;
        Check.That(!ReferenceEquals(again, plan), $"{site.Name}: the second plan is drawn afresh, not taken from the first read's cache");
        Check.That(plan.Fills.OrderBy(fill => fill.Key).SequenceEqual(again.Fills.OrderBy(fill => fill.Key)),
            $"{site.Name}: the same town draws the same buildings");
    }

    Check.That(pairs >= 20, $"the towns checked have next-door slots to compare ({pairs})");
});

Check.Section("a town draws its buildings by its wealth, and each building's upkeep by its fortune (#11486)", () =>
{
    KitPiece[] generated = [.. towns.Kit.Values.Where(piece => piece.Kind == "building" && piece.Settlements is not null && !piece.Lot)];
    foreach (KitPiece piece in generated)
    {
        Check.That(piece.Wealths is { Length: > 0 }, $"{piece.Key} names the wealth its set is built for");
        Check.That(piece.Wear is { } wear && wear.ContainsKey(Upkeep.Worn) && wear.ContainsKey(Upkeep.Neglected) && !wear.ContainsKey(Upkeep.Kept)
            && wear[Upkeep.Worn].Mesh != wear[Upkeep.Neglected].Mesh, $"{piece.Key} has its own worn and neglected overlays, and none kept");
    }

    // The same design in the same set at two upkeep levels; and one design built for more than one wealth.
    Check.That(generated.Any(piece => piece.Key == "cottage-limewash-shakes" && piece.Wear!.Count == 2), "a cottage in one set shows two levels of upkeep over the same building");
    Check.That(Enum.GetValues<Wealth>().All(wealth => generated.Any(piece => piece.Key.StartsWith("cottage-", StringComparison.Ordinal) && piece.WealthFrom(wealth) == 0)
        || wealth == Wealth.Rich), "cottages are built modest and comfortable");
    Check.That(Enum.GetValues<Wealth>().All(wealth => generated.Any(piece => piece.WealthFrom(wealth) == 0)), "the kit builds for every wealth");

    // Wealth by type and site: the capital rich and thriving, a trading post modest; a centre a step above its edges.
    Settlement capital = Seated("Brackwater", SettlementKind.Port, 120, -40, 0);
    ulong Key(Settlement settlement) => TownPlanner.Hash(settlement.Key);
    Check.Equal(Wealth.Rich, TownWealth.Of(capital, Key(capital)), "the capital is rich");
    Check.Equal(Fortune.Thriving, TownWealth.FortuneOf(capital, Key(capital)), "the capital thrives");
    Settlement post = new("Far Post", SettlementKind.TradingPost, 0, 0, 0, SettlementReason.HeadPastTowns, 1);
    Check.Equal(Wealth.Modest, TownWealth.Of(post, Key(post)), "a trading post is modest");
    TownBlock market = towns.Blocks.Values.First(block => block.Role == TownPlanner.Market);
    TownBlock houses = towns.Blocks.Values.First(block => block.Role == TownPlanner.Houses);
    Check.Equal(Wealth.Comfortable, TownWealth.At(Wealth.Modest, market), "a market stands a step above its town");
    Check.Equal(Wealth.Rich, TownWealth.At(Wealth.Rich, market), "a rich town's market is rich");
    Check.Equal(Wealth.Modest, TownWealth.At(Wealth.Modest, houses), "a houses block stands at its town's wealth");
    Check.That(TownWealth.UpkeepOf(Fortune.Declining, 0.5) > TownWealth.UpkeepOf(Fortune.Thriving, 0.5)
        && TownWealth.UpkeepOf(Fortune.Thriving, 0.99) == Upkeep.Neglected && TownWealth.UpkeepOf(Fortune.Declining, 0.01) == Upkeep.Kept,
        "a building's care sets its upkeep against its town's fortune: the same care is kept longer in a thriving town");

    // Many towns of every type and site: each slot filled from the fills suited to its settlement and built nearest its block's wealth,
    // the same again on a fresh read, with every wealth, fortune and upkeep drawn somewhere.
    SettlementReason[] reasons = [SettlementReason.Mouth, SettlementReason.Confluence, SettlementReason.BoatHead, SettlementReason.CanoeHead, SettlementReason.LakeOutlet];
    Settlement[] many = [.. Enumerable.Range(0, 24).Select(i => Seated($"Wealth Test {i}", i == 0 ? SettlementKind.Port : i <= 5 ? SettlementKind.Town : SettlementKind.Village,
        5_000 * (i + 1), -2_000 * i, 0.4 * i, capital: false) with { Reason = reasons[i % reasons.Length] })];
    TownContent fresh = TownContent.Read(content);
    HashSet<Wealth> wealths = [];
    HashSet<Fortune> fortunes = [];
    Dictionary<Fortune, List<Upkeep>> upkeeps = [];
    int checkedFresh = 0;
    foreach (TownSite site in many.Select(settlement => TownSite.For(settlement, towns, Flat)).OfType<TownSite>().Prepend(sites[0]))
    {
        TownPlan plan = site.Plan;
        wealths.Add(plan.Wealth);
        fortunes.Add(plan.Fortune);
        foreach ((int column, int row, PlanCell cell) in plan.All())
        {
            TownBlock block = towns.Variants[cell.Variant];
            Wealth wealth = TownWealth.At(plan.Wealth, block);
            foreach (BlockBuilding building in block.Buildings)
            {
                (int, int, string) slot = (column, row, building.Slot);
                string[] suited = TownPlanner.Suited(building, towns, site.Settlement.Kind);
                Check.That(plan.Fills.TryGetValue(slot, out string? fill) && suited.Contains(fill), $"{site.Name}: slot {column},{row}/{building.Slot} is filled from its suited fills");
                Check.Equal(suited.Min(other => towns.Kit[other].WealthFrom(wealth)), towns.Kit[plan.Fills[slot]].WealthFrom(wealth),
                    $"{site.Name}: slot {column},{row}/{building.Slot} stands a building built nearest its block's wealth ({wealth})");
                Check.That(plan.Upkeeps.TryGetValue(slot, out Upkeep upkeep), $"{site.Name}: slot {column},{row}/{building.Slot} has an upkeep");
                (upkeeps.TryGetValue(plan.Fortune, out List<Upkeep>? list) ? list : upkeeps[plan.Fortune] = []).Add(upkeep);
            }
        }

        foreach (TownPiece piece in site.Pieces.Where(piece => towns.Kit[piece.Piece].Kind == "building"))
            Check.That(piece.Upkeep == Upkeep.Kept || towns.Kit[piece.Piece].Wear?.ContainsKey(piece.Upkeep) == true,
                $"{site.Name}: {piece.Piece} stands under a wear overlay it has");
        if (checkedFresh++ < 3)
        {
            TownPlan again = TownSite.For(site.Settlement, fresh, Flat)!.Plan;
            Check.That(!ReferenceEquals(again, plan) && again.Wealth == plan.Wealth && again.Fortune == plan.Fortune
                && plan.Upkeeps.OrderBy(entry => entry.Key).SequenceEqual(again.Upkeeps.OrderBy(entry => entry.Key))
                && plan.Fills.OrderBy(entry => entry.Key).SequenceEqual(again.Fills.OrderBy(entry => entry.Key)),
                $"{site.Name}: a plan drawn afresh has the same wealth, fortune, buildings and upkeep");
        }
    }

    Check.That(wealths.Count == 3, $"the towns checked are drawn at every wealth ({string.Join(", ", wealths)})");
    Check.That(fortunes.Count == 3, $"the towns checked are drawn at every fortune ({string.Join(", ", fortunes)})");
    Check.That(Enum.GetValues<Upkeep>().All(upkeep => upkeeps.Values.Any(list => list.Contains(upkeep))), "buildings are drawn kept, worn and neglected");
    double Shabby(Fortune fortune) => upkeeps[fortune].Count(upkeep => upkeep != Upkeep.Kept) / (double)upkeeps[fortune].Count;
    Check.That(Shabby(Fortune.Declining) > Shabby(Fortune.Steady) && Shabby(Fortune.Steady) > Shabby(Fortune.Thriving),
        $"a declining town's buildings are shabbier than a steady one's, and a steady one's than a thriving one's " +
        $"({Shabby(Fortune.Declining):F2}, {Shabby(Fortune.Steady):F2}, {Shabby(Fortune.Thriving):F2})");
});

Check.Section("every town block passes the block validator (#11401)", () =>
{
    Check.That(towns.Blocks.Count >= 7, "the first blocks, cut from the port and landing layouts, are read");
    foreach (string role in new[] { "inn", "provisioner", "quay", "market", "houses", "civic" })
        Check.That(towns.Blocks.Values.Any(block => block.Role == role && block.Suits(SettlementKind.Town)), $"a town block plays the role '{role}'");
    foreach (string role in new[] { "inn", "provisioner", "market", "houses", TownPlanner.Yard })
        Check.That(towns.Blocks.Values.Any(block => block.Role == role && block.Suits(SettlementKind.Village)), $"a village block plays the role '{role}' (#11452)");
    Check.That(towns.Blocks.ContainsKey("reckoning-house") && towns.Blocks.ContainsKey("civic-hall"),
        "civic/office expansion blocks (reckoning-house, civic-hall) are loaded and validated (#11642)");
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

Check.Section("interior blocks pass their validator and stand clear in every building whose room they fit (#11406)", () =>
{
    foreach (string trade in new[] { "provisioner", "butcher", "goods", "inn" })
        Check.That(towns.Interiors.Values.Any(interior => interior.Trade == trade), $"a {trade} interior is authored");
    KitPiece[] rooms = [.. towns.Kit.Values.Where(piece => piece.Space is not null)];
    Check.That(rooms.Count(piece => piece.Counter) >= 3 && rooms.Any(piece => piece.Kind == "building" && piece.Key.StartsWith("inn-", StringComparison.Ordinal)), "the counter shops and the inns have rooms");
    foreach (TownInterior interior in towns.Interiors.Values)
    {
        IReadOnlyList<string> problems = interior.Problems(towns.Kit, [.. towns.Services.Keys]);
        Check.That(problems.Count == 0, problems.Count == 0 ? $"{interior.Key} is a sound interior" : string.Join("; ", problems));
        KitPiece[] fits = [.. rooms.Where(interior.Fits)];
        Check.That(fits.Length > 0, $"{interior.Key} fits some building's room");
        foreach (KitPiece building in fits)
        {
            IReadOnlyList<string> clear = interior.ProblemsIn(building, towns.Kit);
            Check.That(clear.Count == 0, clear.Count == 0 ? $"{interior.Key} stands clear of what {building.Key} keeps clear" : string.Join("; ", clear));
        }
    }

    foreach (KitPiece stall in rooms.Where(piece => piece.Counter))
    {
        KitBox room = stall.Space!.Value;
        Vector3 keeper = stall.Keeper!.Value;
        Check.That(keeper.X >= room.Min.X && keeper.X <= room.Max.X && keeper.Z >= room.Min.Z && keeper.Z <= room.Max.Z && stall.Entrance!.Value.Z > room.Max.Z + 0.5f,
            $"{stall.Key}: its keeper stands in its room behind the counter, and the customer before the counter");
        Check.That(stall.Clear.Any(box => keeper.X > box.Min.X && keeper.X < box.Max.X && keeper.Z > box.Min.Z && keeper.Z < box.Max.Z), $"{stall.Key}: its keeper's place is kept clear");
        Check.That(stall.Sign is null, $"{stall.Key}: a stall shows its trade behind its counter, not on a hanging sign");
    }

    // The validator names an interior that leaves its room, pieces that fight, a piece in the keeper's place and a missing trade.
    TownInterior pantry = towns.Interiors["provisioner-pantry"];
    TownInterior broken = pantry with
    {
        Pieces = [.. pantry.Pieces, new InteriorPiece("crates", new(pantry.Space.X / 2, 0.4f), 0), new InteriorPiece("sacks", pantry.Pieces[0].At, 0)],
    };
    string[] said = [.. broken.Problems(towns.Kit, [.. towns.Services.Keys])];
    Check.That(said.Any(problem => problem.Contains("leaves its", StringComparison.Ordinal)), "an interior piece out past its room is named");
    Check.That(said.Any(problem => problem.Contains("overlap", StringComparison.Ordinal)), "interior pieces that overlap are named");
    KitPiece booth = towns.Kit["booth-grey-slate"];
    float keeperDepth = booth.Keeper!.Value.Z - booth.Space!.Value.Min.Z;
    TownInterior forward = pantry with { Space = pantry.Space with { Z = 4 }, Pieces = [new InteriorPiece("crates", new(0, keeperDepth), 0)] };
    Check.That(forward.ProblemsIn(booth, towns.Kit).Any(problem => problem.Contains("keeps clear", StringComparison.Ordinal)),
        "an interior piece standing in the keeper's place behind the counter is named");
    Dictionary<string, TownInterior> noButcher = towns.Interiors.Where(entry => entry.Value.Trade != "butcher").ToDictionary();
    Check.That(towns.Blocks["market-square"].Problems(towns.Kit, [.. towns.Services.Keys], noButcher).Any(problem => problem.Contains("no butcher interior fits", StringComparison.Ordinal)),
        "a stall slot whose trade has no interior to fill its room is named");
});

Check.Section("the port keeps three counter shops, each a building and an interior drawn for its trade (#11406)", () =>
{
    TownSite port = sites[0];
    TownPlan plan = port.Plan;
    List<(string Trade, string Building, string Interior)> shops = [];
    foreach ((int column, int row, PlanCell cell) in plan.All())
        foreach (BlockBuilding building in towns.Variants[cell.Variant].Buildings)
        {
            string fill = plan.Fills[(column, row, building.Slot)];
            if (!towns.Kit[fill].Counter) continue;
            Check.That(plan.Interiors.TryGetValue((column, row, building.Slot), out string? interior), $"the port's {building.Service} stall has its interior drawn");
            Check.That(interior is not null && towns.Interiors[interior].Trade == building.Service && towns.Interiors[interior].Fits(towns.Kit[fill]),
                $"the port's {building.Service} interior is of its trade and fits its {fill}");
            shops.Add((building.Service!, fill, interior ?? ""));
        }

    Check.That(shops.Count >= 3, $"the port has at least three counter shops ({shops.Count})");
    Check.Equal(shops.Count, shops.Select(shop => (shop.Building, shop.Interior)).Distinct().Count(), "each counter shop is its own building and interior pair");
    Check.Equal(plan.Interiors, TownSite.For(port.Settlement, towns, Flat)!.Plan.Interiors, "the same town draws the same interiors");
    // Each interior's fittings stand in the port's pieces, inside their building's room.
    foreach ((int column, int row, PlanCell cell) in plan.All())
        foreach (BlockBuilding building in towns.Variants[cell.Variant].Buildings)
        {
            if (!plan.Interiors.TryGetValue((column, row, building.Slot), out string? key)) continue;
            KitPiece kit = towns.Kit[plan.Fills[(column, row, building.Slot)]];
            KitBox room = kit.Space!.Value;
            Vector2 at = TownPlanner.InFrame(port.Settlement.Ground, column, row, building.At);
            TownPiece stood = port.Pieces.Single(piece => piece.Service == building.Service);
            foreach (InteriorPiece fitting in towns.Interiors[key].Pieces)
            {
                TownPiece placed = port.Pieces.Single(piece => piece.Piece == fitting.Piece && Vector2.Distance(new(piece.At.X, piece.At.Z),
                    TownBlock.Place(at, building.Yaw, new(((room.Min.X + room.Max.X) / 2) + fitting.At.X, room.Min.Z + fitting.At.Y))) < Tolerance);
                Check.That(Math.Abs(placed.At.Y - room.Min.Y) < Tolerance && Math.Abs(placed.Yaw - (building.Yaw + fitting.Yaw)) < Tolerance && placed.Service is null,
                    $"{key}: {fitting.Piece} stands on {kit.Key}'s floor, turned with it");
                float reach = new Vector2(Math.Max(-room.Min.X, room.Max.X), Math.Max(-room.Min.Z, room.Max.Z)).Length();
                Check.That(Vector2.Distance(new(placed.At.X, placed.At.Z), new(stood.At.X, stood.At.Z)) <= reach + Tolerance, $"{key}: {fitting.Piece} stands inside {kit.Key}");
            }
        }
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
    Check.That(Says(Broken(block => block["ground"] = Ground(block, (row, text) => row == 0 ? "SSSSSSSSSSSSSSSS" : text)), "open but a street or lane reaches a socket"),
        "an open side a street runs into");
    Check.That(Says(Broken(block => block["ground"] = Ground(block, (row, text) => row == 3 ? text[..14] + "SS" : text)), "not joined to any street socket"),
        "stranded paving");
    Check.That(Says(Broken(block => block["buildings"]![0]!["at"] = new JsonArray(6, 4)), "does not open onto a street or lane tile"),
        "a door that opens onto the yard");
    Check.That(Says(Broken(block => block["ground"] = Ground(block, (row, text) => row == 3 ? text[..14] + "LL" : text)), "lane tiles are not joined to the street"),
        "a lane off the street");
    Check.That(Broken(block => block["ground"] = Ground(block, (row, text) => row == 10 ? "LLLLLLL" + text[7..] : text)).Count == 0,
        "a lane that leads off the street is sound");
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

Check.Section("service speech timing, keeper spots, and retirement of legacy towns/people.json (#11642)", () =>
{
    Check.That(!files.ContainsKey("towns/people.json"), "legacy placeholder towns/people.json is retired (#11642)");
    Check.That(Math.Abs(TownModule.TalkSeconds("Yes.") - 1.2) < 1e-9 && Math.Abs(TownModule.TalkSeconds(new string('a', 400)) - 6) < 1e-9,
        "a short line still moves the mouth, and a long one stops before the reader is done");
    Check.That(Math.Abs(TownModule.TalkSeconds(new string('a', 45)) - 3) < 1e-9, "a line talks for about the time it takes to say");
    Check.That(!files.Keys.Any(file => file.StartsWith("towns/portraits/", StringComparison.Ordinal)), "no baked portrait loops are staged");
    foreach (string service in towns.Services.Keys)
        Check.That(towns.Blocks.Values.SelectMany(block => block.Buildings).Where(building => building.Service == service)
            .All(building => building.Fill.All(fill => towns.Kit[fill].Keeper is not null)), $"every {service} building has a spot for its keeper");
});

// Towns of every size the rules lay, and the port, as they stand on flat ground.
TownSite[] planned = [.. new[] { "Brackwater" }.Select(name => Seated(name, SettlementKind.Port, 0, 0, .4))
    .Concat(new[] { "Wending", "Two Waters", "Millbrook", "Otterholt", "Fernford", "Ashby" }.Select(name => Seated(name, SettlementKind.Town, 0, 0, -1.3)))
    .Concat([Seated("Saltmouth", SettlementKind.Port, 0, 0, 2.1, capital: false)])
    .Concat(new[] { "Hawkridge", "Kettlewell", "Thornbury", "Brookend" }.Select(name => Seated(name, SettlementKind.Village, 0, 0, .9)))
    .Concat([Seated("Netherby", SettlementKind.Village, 0, 0, -2.4, inland: true)])
    .Select(settlement => TownSite.For(settlement, towns, Flat)!)];

Check.Section("a river town keeps a bank mill on its waterfront and a village beside its water may keep a race mill, each wheel at its water (#11487)", () =>
{
    // The kit: each mill built in the palette sets its settlement types share, its wheel and pit apart from it.
    KitPiece[] mills = [.. towns.Kit.Values.Where(piece => piece.Wheel is not null)];
    KitPiece[] bank = [.. mills.Where(piece => piece.Key.StartsWith("bank-mill-", StringComparison.Ordinal))];
    KitPiece[] race = [.. mills.Where(piece => piece.Key.StartsWith("race-mill-", StringComparison.Ordinal))];
    Check.That(bank.Length >= 2 && bank.All(piece => piece.Suits(SettlementKind.Town) && !piece.Suits(SettlementKind.Village)), $"the bank mill is built in {bank.Length} sets, for river towns");
    Check.That(race.Length >= 2 && race.All(piece => piece.Suits(SettlementKind.Village) && !piece.Suits(SettlementKind.Town)), $"the race mill is built in {race.Length} sets, for villages");
    foreach (KitPiece mill in mills)
    {
        KitWheel wheel = mill.Wheel!;
        Check.That(wheel.Mesh != mill.Mesh && wheel.PitMesh != wheel.Mesh && wheel.Radius > 1 && wheel.Dip > 0 && wheel.Spin != 0,
            $"{mill.Key}'s wheel turns apart from the building, over its own pit");
        Check.That(wheel.Axle.Z < mill.Min.Z + .5f && MathF.Abs(wheel.Axis.Z) > .99f, $"{mill.Key}'s wheel hangs beside its back wall, its axle square to it");
        Check.That(mill.Entrance is not null && mill.Keeper is not null && mill.Space is null, $"{mill.Key} has a door and a place for a keeper, and no room");
    }

    // Blocks: a mill stands in a water slot, its wheel out over the water, on every variant the rules lay.
    TownBlock[] millBlocks = [.. towns.Variants.Values.Where(TownPlanner.Mill)];
    Check.That(millBlocks.Any(block => block.Role == TownPlanner.Quay && block.Suits(SettlementKind.Town)) && millBlocks.Any(block => block.Role == TownPlanner.Yard && block.Suits(SettlementKind.Village)),
        "a river town's mill stands on a quay and a village's in its working yard");
    Check.That(millBlocks.All(block => block.Edges[BlockSide.East] == BlockEdge.Water && block.Buildings.Where(building => building.Type == TownBlock.MillType).All(building => building.Water)),
        "every mill block keeps its water to the east and its mill in a water slot");
    TownBlock dry = towns.Blocks["mill-quay"] with { Buildings = [.. towns.Blocks["mill-quay"].Buildings.Select(building => building with { Water = false })] };
    Check.That(dry.Problems(towns.Kit, [.. towns.Services.Keys]).Any(problem => problem.Contains("stands in a water slot", StringComparison.Ordinal)),
        "a mill in an ordinary slot is named by the validator");
    TownBlock backward = towns.Blocks["mill-quay"] with { Buildings = [.. towns.Blocks["mill-quay"].Buildings.Select(building => building with { Yaw = 90 })] };
    Check.That(backward.Problems(towns.Kit, [.. towns.Services.Keys]).Any(problem => problem.Contains("does not turn out over the block's water", StringComparison.Ordinal)),
        "a mill turned with its wheel to the land is named by the validator");

    // Where the rules lay one: every river town, on its waterfront; a village only beside its water; never a port or a place inland.
    foreach (TownSite site in planned)
    {
        TownPlan plan = site.Plan;
        (int Column, int Row)[] at = [.. plan.All().Where(cell => TownPlanner.Mill(towns.Variants[cell.Cell.Variant])).Select(cell => (cell.Column, cell.Row))];
        Check.That(at.Length <= 1 && at.All(cell => cell.Column == plan.Columns - 1), $"{site.Name}: at most one mill, on the waterfront ({at.Length})");
        if (site.Settlement.Kind == SettlementKind.Town) Check.Equal(1, at.Length, $"{site.Name}: a river town keeps its mill");
        if (site.Settlement.Kind == SettlementKind.Port || plan.Inland) Check.Equal(0, at.Length, $"{site.Name}: a {(plan.Inland ? "place inland" : "port")} keeps no mill");
        if (at.Length == 0) continue;
        TownPiece mill = site.Pieces.Single(piece => piece.Wheel is not null);
        KitWheel wheel = towns.Kit[mill.Piece].Wheel!;
        double water = site.Settlement.Ground.Height - TownGround.QuayMetres - site.Settlement.Ground.Grid.Level(at[0].Column, at[0].Row);
        Check.That(Math.Abs(mill.Wheel!.Height - wheel.Radius + wheel.Dip - water) < 1e-4 && mill.Wheel.Turns,
            $"{site.Name}: {mill.Piece}'s lowest float dips {wheel.Dip} m into the water {-water:F1} m under its block, and turns");
        Check.That(site.Mill.StartsWith(mill.Piece, StringComparison.Ordinal), $"{site.Name}: its readout names its mill ({site.Mill})");
    }

    Check.That(planned.Count(site => site.Settlement.Kind == SettlementKind.Village && site.Mill != "none") >= 1
        && planned.Count(site => site.Settlement.Kind == SettlementKind.Village && site.Mill == "none") >= 1,
        "some villages beside their water keep a mill and some do not");
    Check.That(sites[1].Mill != "none", $"{sites[1].Name}, walked below, keeps a mill ({sites[1].Mill})");
    foreach (SettlementKind kind in new[] { SettlementKind.Port, SettlementKind.Hamlet, SettlementKind.TradingPost })
        Check.That(!TownPlanner.WantsMill(sites[1].Plan with { Kind = kind }, 0), $"a {kind} is laid with no mill");
    Check.That(!TownPlanner.WantsMill(sites[1].Plan with { Inland = true }, 0), "a place inland is laid with no mill");
    Check.That(!TownPlanner.WantsMill(sites[1].Plan with { WheelWater = 0 }, 0), "a place with no water deep enough for a wheel is laid with no mill");

    // The wheel's water is measured where the wheel turns: every mill block's axle stands that far past its block's water edge.
    foreach (TownBlock block in millBlocks)
        foreach (BlockBuilding building in block.Buildings.Where(building => building.Type == TownBlock.MillType))
            foreach (KitWheel wheel in building.Fill.Select(fill => towns.Kit[fill].Wheel!))
            {
                Vector2 axle = TownBlock.Place(building.At, building.Yaw, new(wheel.Axle.X, wheel.Axle.Z));
                Check.That(Math.Abs(axle.X - TownBlock.Metres - TownGround.WheelReachMetres) < 1, $"{block.Key}: its wheel turns {axle.X - TownBlock.Metres:F1} m past its water edge, where its water is measured");
            }

    // The planner lays a mill only where its wheel's water was measured (#11487 review): none on a waterfront with none, and where
    // water stands under one tile only, the mill stands its wheel over that tile or is not laid.
    TownSite river = planned.First(site => site.Settlement.Kind == SettlementKind.Town);
    Settlement dryBank = river.Settlement with { Ground = river.Settlement.Ground with { WheelWater = 0 } };
    TownSite? unwatered = TownSite.For(dryBank, towns, Flat);
    Check.That(unwatered is not null && unwatered.Mill == "none" && TownPlanner.Problems(unwatered.Plan, towns).Count == 0, $"{river.Name}: on a bank with no water for a wheel it is laid, with no mill ({unwatered?.Mill})");
    (int Column, int Row) millCell = river.Plan.All().Where(cell => TownPlanner.Mill(towns.Variants[cell.Cell.Variant])).Select(cell => (cell.Column, cell.Row)).Single();
    TownBlock millBlock = towns.Variants[river.Plan.At(millCell.Column, millCell.Row).Variant];
    BlockBuilding millSlot = millBlock.Buildings.Single(building => building.Type == TownBlock.MillType);
    KitWheel millWheel = towns.Kit[millSlot.Fill[0]].Wheel!;
    int tile = (int)(TownBlock.Place(millSlot.At, millSlot.Yaw, new(millWheel.Axle.X, millWheel.Axle.Z)).Y / TownGround.SurfaceTileMetres);
    ulong one = 1UL << ((millCell.Row * TownGround.BlockTiles) + tile);
    TownSite narrow = TownSite.For(river.Settlement with { Ground = river.Settlement.Ground with { WheelWater = one } }, towns, Flat)!;
    Check.That(narrow.Plan.All().Where(cell => TownPlanner.Mill(towns.Variants[cell.Cell.Variant])).All(cell => TownPlanner.WheelFits(narrow.Plan, towns, towns.Variants[cell.Cell.Variant], cell.Row))
        && narrow.Mill != "none", $"{river.Name}: with water under one tile of its waterfront, its mill stands its wheel there ({narrow.Mill})");
    Check.That(TownPlanner.Problems(river.Plan with { WheelWater = 0 }, towns).Any(problem => problem.Contains("no water was measured", StringComparison.Ordinal)),
        "a plan whose mill stands over no measured water is named a problem");

    // A wheel finds its water: it turns over deep enough water, stands still over too little, and an inland place leaves it as built.
    TownSite town = planned.First(site => site.Settlement.Kind == SettlementKind.Town);
    TownPiece stood = town.Pieces.Single(piece => piece.Wheel is not null);
    KitWheel built = towns.Kit[stood.Piece].Wheel!;
    TownGround ground = town.Settlement.Ground;
    Check.That(TownSite.FitWheel(built, ground, PadHeight, stood.At, stood.Yaw, town.Frame, (x, z) => TownSite.WheelWaterMetres).Turns, "a wheel turns over just enough water");
    Check.That(!TownSite.FitWheel(built, ground, PadHeight, stood.At, stood.Yaw, town.Frame, (x, z) => TownSite.WheelWaterMetres / 2).Turns, "a wheel stands still over too little");
    Check.That(TownSite.FitWheel(built, ground, PadHeight - 2, stood.At, stood.Yaw, town.Frame, null).Height
        - TownSite.FitWheel(built, ground, PadHeight, stood.At, stood.Yaw, town.Frame, null).Height is > 1.99f and < 2.01f,
        "a mill on a block two metres lower stands its wheel two metres higher in its own frame");
    StoodWheel inland = TownSite.FitWheel(built, ground with { Inland = true }, PadHeight, stood.At, stood.Yaw, town.Frame, null);
    Check.That(!inland.Turns && inland.Height == built.Axle.Y, "an inland place has no water for a wheel");
    // Over a river drawn past the waterfront, the wheel's axle stands over it and turns.
    TownSite overRiver = TownSite.For(town.Settlement, towns, Flat, (x, z) => town.Frame.FacingX * (x - town.Frame.X) + town.Frame.FacingZ * (z - town.Frame.Z) > TownGround.Waterfront ? 1.5 : -1)!;
    Check.That(overRiver.Pieces.Single(piece => piece.Wheel is not null).Wheel!.Turns, $"{town.Name}: the wheel stands past the waterfront, over the river");

    // The walked ground cuts a pit under each wheel, so the river is deep enough there (Patch: turn every wheel).
    TownGround laid = TownPlanner.Laid(towns)(town.Settlement)!.Value;
    Check.That(laid.Wheels is { Length: 1 }, $"{town.Name}: its laid ground knows its one mill's wheel ({laid.Wheels?.Length ?? 0})");
    if (laid.Wheels is [TownWheel pit])
    {
        Vector2 axleAt = TownBlock.Place(new(stood.At.X, stood.At.Z), stood.Yaw, new(built.Axle.X, built.Axle.Z));
        (double ax, _, double az) = town.Frame.World(new(axleAt.X, 0, axleAt.Y));
        (double pitX, double pitZ) = laid.World(pit.Along, pit.Across);
        Check.That(Math.Abs(ax - pitX) < .01 && Math.Abs(az - pitZ) < .01, $"{town.Name}: its pit lies under the stood wheel's axle ({pitX:F1},{pitZ:F1} against {ax:F1},{az:F1})");
        const double River = 5;
        Check.That(Math.Abs(laid.Pit(River - .1, pitX, pitZ, River) - (River - TownGround.PitMetres)) < 1e-9, "a shallow bed under a wheel is cut down below the water");
        Check.That(River - laid.Pit(River - .1, pitX, pitZ, River) >= TownSite.WheelWaterMetres, "the pit is deep enough for the wheel to turn");
        Check.That(laid.Pit(River - 2, pitX, pitZ, River) == River - 2, "a deep bed under a wheel is left as it is");
        Check.That(laid.Pit(River + 3, pitX, pitZ, River) == River + 3, "dry ground well above the water is not cut");
        (double farX, double farZ) = laid.World(pit.Along + 20, pit.Across);
        Check.That(laid.Pit(River - .1, farX, farZ, River) == River - .1, "the bed away from the wheel is left as it is");
        Check.That((ground with { Wheels = null }).Pit(River - .1, pitX, pitZ, River) == River - .1, "a town without a mill cuts no pit");
    }
});

Check.Section("a point of a town probes to the block, level and ground tile the plan lays there, and its rows read land to water (#11404)", () =>
{
    foreach (TownSite site in planned)
    {
        TownGround ground = site.Settlement.Ground;
        int wrong = 0, tiles = 0;
        foreach ((int column, int row, PlanCell cell) in site.Plan.All())
        {
            BlockTile[,] laid = towns.Variants[cell.Variant].Ground;
            for (int x = 0; x < TownBlock.Tiles; x++)
                for (int z = 0; z < TownBlock.Tiles; z++)
                {
                    tiles++;
                    Vector2 local = TownPlanner.InFrame(ground, column, row, new((x + .5f) * (float)TownGround.SurfaceTileMetres, (z + .5f) * (float)TownGround.SurfaceTileMetres));
                    (double wx, double wz) = ground.World(local.X, local.Y);
                    if (site.Probe(wx, wz, towns) is not { } at || at.Column != column || at.Row != row || at.TileX != x || at.TileZ != z || at.Tile != laid[z, x]
                        || at.Level != ground.Grid.Level(column, row)) wrong++;
                }
        }

        Check.Equal(0, wrong, $"{site.Name}: every one of {tiles} tiles probes to its own block and tile");
        (double ox, double oz) = ground.World(ground.Landward - 1, ground.Grid.AcrossMin + 1);
        Check.That(site.Probe(ox, oz, towns) is null, $"{site.Name}: a point off the grid probes to nothing");
        string[] rows = [.. site.BlockRows()];
        Check.Equal(site.Plan.Rows, rows.Length, $"{site.Name}: a row a line");
        Check.That(rows.Select((line, row) => line.Split(" | ").Length == site.Plan.Columns && line.Contains(site.Plan.At(0, row).Variant, StringComparison.Ordinal)).All(ok => ok),
            $"{site.Name}: each row lists its columns from land to water");
    }

    TownGrid stepped = new(2, 2, 0, [4, 5, 3, 4], TownFit.Level);
    Check.Equal(1.0, stepped.LargestStep, "the largest step is read between neighbours (1 m), not across the grid's diagonal (2 m)");
});

Check.Section("a plan stands its buildings on its grid, land side, and the traveller arrives outside it on its street (#11403)", () =>
{
    foreach (TownSite site in planned)
    {
        TownGround ground = site.Settlement.Ground;
        foreach (TownPiece placed in site.Pieces.Where(piece => towns.Kit[piece.Piece].Kind == "building"))
        {
            KitPiece piece = towns.Kit[placed.Piece];
            Quaternion turn = Quaternion.CreateFromAxisAngle(Vector3.UnitY, placed.Yaw * MathF.PI / 180);
            Vector3[] corners = [.. Enumerable.Range(0, 4).Select(i => placed.At + Vector3.Transform(new Vector3(
                (i & 1) == 0 ? piece.Min.X : piece.Max.X, 0, (i & 2) == 0 ? piece.Min.Z : piece.Max.Z), turn))];
            // A mill (#11487) stands out over the water on its footing, by no more than a water slot reaches.
            float beyond = piece.Wheel is null ? 0 : TownBlock.WaterBuildingMetres;
            Check.That(corners.All(c => c.X > ground.Landward && c.X < TownGround.Waterfront + beyond && c.Z > ground.Grid.AcrossMin && c.Z < ground.AcrossMax),
                $"{site.Name}: {placed.Piece} stands on the grid, on the land side of the waterfront{(beyond > 0 ? " or out over its water by its footing" : "")}");
        }

        string[] kept = [.. site.Pieces.Select(piece => piece.Service).OfType<string>().Order(StringComparer.Ordinal)];
        bool market = site.Plan.All().Any(cell => towns.Variants[cell.Cell.Variant].Role == TownPlanner.Market);
        if (site.Plan.Village)
            Check.That(kept.Count(service => service is "inn" or "provisioner") is 1 or 2 && kept.Distinct().Count() == kept.Length
                && kept.Contains("butcher") == market && kept.Contains("goods") == market,
                $"{site.Name}: a village keeps an inn or a provisioner or both, and a market's butcher and goods shops ({string.Join(",", kept)}, #11452)");
        else
            Check.Equal(market ? "butcher,goods,inn,provisioner" : "inn,provisioner", string.Join(",", kept),
                $"{site.Name}: an inn and a provisioner are kept, and a market's butcher and goods stalls (#11406)");
        (double ax, double az) = site.Arrival;
        (double along, double across) = ground.Local(ax, az);
        Check.That(!site.Holds(ax, az) && along > ground.Landward && along < TownGround.Waterfront - TownGround.ShoreFade
            && Math.Abs(ground.Outside(along, across) - TownSite.ArrivalOutsideMetres) < 1e-6,
            $"{site.Name}: the traveller arrives on land just outside the grid, from the {site.Plan.Arrival}");
    }
});

Check.Section("each block's ground tiles are its plan's surfaces, on its block's level (#11403)", () =>
{
    foreach (TownSite site in planned.Take(3))
    {
        Settlement settlement = site.Settlement;
        TownGround ground = TownPlanner.Laid(towns)(settlement)!.Value;
        int paved = 0, wrong = 0, offLevel = 0;
        foreach ((int column, int row, PlanCell cell) in site.Plan.All())
        {
            TownBlock block = towns.Variants[cell.Variant];
            for (int x = 0; x < TownBlock.Tiles; x++)
                for (int z = 0; z < TownBlock.Tiles; z++)
                {
                    Vector2 middle = TownPlanner.InFrame(ground, column, row, new((x + .5f) * TownBlock.TileMetres, (z + .5f) * TownBlock.TileMetres));
                    (double wx, double wz) = ground.World(middle.X, middle.Y);
                    TownSurface? laid = ground.SurfaceAt(wx, wz);
                    TownSurface expected = block.Ground[z, x] switch
                    {
                        BlockTile.Street => TownSurface.Paving,
                        BlockTile.Lane or BlockTile.Yard or BlockTile.Garden => TownSurface.Earth,
                        BlockTile.Grass => TownSurface.Grass,
                        _ => TownSurface.Natural,
                    };
                    if (laid != expected) wrong++;
                    if (laid == TownSurface.Paving) paved++;
                    if (ground.LevelAt(wx, wz) != ground.Grid.Level(column, row)) offLevel++;
                }
        }

        Check.That(wrong == 0 && offLevel == 0 && paved > 0, $"{site.Name}: {paved} street tiles paved, {wrong} tiles laid wrong, {offLevel} off their block's level");
        Check.That(ground.SurfaceAt(ground.X - ground.ReachMetres, ground.Z) is null, $"{site.Name}: off the grid the plan lays nothing");
    }

    Check.That(new TownGround(0, 0, 1, 0, 10).SurfaceAt(0, 0) == TownSurface.Earth, "a grid no plan laid is trodden earth");
});

Check.Section("a town's identity, frame and grid", () =>
{
    foreach (TownSite site in sites)
    {
        TownSite again = TownSite.For(site.Settlement, towns, Flat)!;
        Check.Equal(site.Recipe, again.Recipe, $"{site.Name}: the same settlement draws the same town");
        Check.Equal(site.Plan.Describe, again.Plan.Describe, $"{site.Name}: the same settlement lays the same plan");
        Check.That(site.ServiceNames.SequenceEqual(again.ServiceNames), $"{site.Name}: service names are stable");
        Check.That(towns.Services["inn"].Names[site.Settlement.Kind].Contains(site.ServiceNames["inn"]), $"{site.Name}: the inn's name suits a {site.Settlement.Kind}");
        Check.That(site.Holds(site.Frame.X, site.Frame.Z), $"{site.Name}: its seat is on the grid");
        (double ax, double az) = site.Arrival;
        Check.That(!site.Holds(ax, az), $"{site.Name}: a journey or a new game stands the traveller just off the grid");
        (double wx, _, double wz) = site.Frame.World(new((float)TownGround.Waterfront + 6, 0, 0));
        Check.That(!site.Holds(wx, wz), $"{site.Name}: the water beside the quay is open to a swimmer or a boat");
        (double fx, _, double fz) = site.Frame.World(Vector3.UnitX);
        Check.That(Math.Abs(fx - site.Frame.X - site.Frame.FacingX) < 1e-6 && Math.Abs(fz - site.Frame.Z - site.Frame.FacingZ) < 1e-6,
            $"{site.Name}: the frame's +X faces the water");
        Vector3 front = Vector3.Transform(Vector3.UnitZ, site.Frame.Turn(0));
        Check.That(Vector3.Distance(front, site.Frame.Direction(Vector3.UnitZ)) < Tolerance, $"{site.Name}: a piece at yaw 0 faces the frame's +Z, across the town");
    }

    TownGround ground = sites[0].Settlement.Ground;
    Check.Equal(1d, ground.Weight(ground.X, ground.Z), "the pad is flat at its seat");
    Check.Equal(0d, ground.Weight(ground.X - ground.ReachMetres - 1, ground.Z), "the pad leaves the land beyond its reach alone");
    Check.Equal(0d, ground.Weight(ground.X + TownGround.Waterfront + TownGround.ShoreFade + .5, ground.Z), "the pad leaves the water beside the quay alone");
    Check.Equal(PadHeight, ground.Level(55, ground.X - 3, ground.Z + 4), "ground on the pad is held to its level");
});

Check.Section("a kit mesh collides as its drawn triangles (#11405)", () =>
{
    foreach (KitPiece piece in towns.Kit.Values)
    {
        (Vector3[] vertices, Triangle[] triangles) = TownCollision.Read(files[piece.Mesh].Span, piece.Mesh);
        Check.That(triangles.Length > 0 && triangles.All(t => t.A < vertices.Length && t.B < vertices.Length && t.C < vertices.Length),
            $"{piece.Key}: {triangles.Length} triangles, each naming its own vertices");
        Vector3 low = vertices.Aggregate(Vector3.Min), high = vertices.Aggregate(Vector3.Max);
        Check.That(Vector3.Distance(low, piece.Min) < .01f && Vector3.Distance(high, piece.Max) < .01f, $"{piece.Key}: the collision fills the kit's own bounds");
    }
});

Check.Section("a building's room stands inside its walls and under its ceiling (#11468)", () =>
{
    // An interior is placed from its room's back (TownInterior.InBuilding), so a room that reaches into a wall or under a
    // joist puts its shelves and goods in them. Read the drawn triangles, not the declared boxes: no wall, partition,
    // ceiling or joist (a face with an edge of half a metre or more; a hanging lantern is smaller) crosses the room.
    const float Inset = .01f, Surface = .5f;
    foreach (KitPiece building in towns.Kit.Values.Where(piece => piece.Space is not null))
    {
        KitBox room = building.Space!.Value;
        Vector3 low = room.Min + new Vector3(Inset), high = room.Max - new Vector3(Inset);
        (Vector3[] vertices, Triangle[] triangles) = TownCollision.Read(files[building.Mesh].Span, building.Mesh);
        string[] crossing = [.. triangles
            .Select(t => (A: vertices[t.A], B: vertices[t.B], C: vertices[t.C]))
            .Where(t => MathF.Max(Vector3.Distance(t.A, t.B), MathF.Max(Vector3.Distance(t.B, t.C), Vector3.Distance(t.C, t.A))) >= Surface)
            .Where(t => TriangleMeetsBox(t.A, t.B, t.C, low, high))
            .Select(t => $"{Vector3.Min(t.A, Vector3.Min(t.B, t.C))}..{Vector3.Max(t.A, Vector3.Max(t.B, t.C))}")
            .Distinct()
            .Take(3)];
        Check.That(crossing.Length == 0, $"{building.Key}: no wall or ceiling crosses its room {room.Min}..{room.Max}"
            + (crossing.Length == 0 ? "" : $" (crossed by {string.Join(", ", crossing)})"));
    }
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
    Check.That(facts.Outcome == "Food 20% → 60%" && facts.Speaker == towns.Services["inn"].Role, "the outcome and the service role fallback speaker are published without towns/people.json");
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
        TownPresence presence = new(engine, towns, frame, Flat);
        presence.Follow(sites, port.Frame.X + 5_000, port.Frame.Z);
        Check.That(presence.Site is null, "a town far away is not drawn");
        for (int pass = 0; pass < 2; pass++)
        {
            presence.Follow(sites, port.Frame.X + 60, port.Frame.Z);
            Check.Equal(port.Key, presence.Site?.Key, "the nearest town within reach stands");
            int lamps = port.Pieces.Sum(piece => towns.Kit[piece.Piece].Lamps.Length);
            int chimneys = port.Pieces.Sum(piece => towns.Kit[piece.Piece].Chimneys.Length);
            Check.Equal(lamps, presence.Lights, "every lamp is lit");
            Check.Equal(emitters + (uint)chimneys, engine.Presentation.Read().ActiveEmitters, "every chimney smokes, once");
            Check.Equal(port.Pieces.Count(piece => piece.Service is not null), presence.Services.Count, "every service can be talked to: the inn, the provisioner and the market's stalls");
            AppearanceFact[] facts = presence.Facts;
            Check.That(facts.Select(fact => fact.ObjectId).Distinct().Count() == facts.Length, "each drawn piece has its own id");
            Check.That(facts.Length >= port.Pieces.Count + port.Pieces.Count(piece => towns.Kit[piece.Piece].Sign is not null), "the plan's pieces and the services' signs are drawn");
            engine.Graphics.PublishSnapshot(facts);
            presence.Advance(.5);
            Check.That(!presence.Facts.SequenceEqual(facts), "the hanging signs swing");
            // Rebasing moves chimney emitters in place without discarding living smoke (#12604).
            frame.Commit(frame.Origin.X + 1024, frame.Origin.Y, frame.Origin.Z);
            Check.Equal(lamps, presence.Lights, "every lamp stays lit across a rebase");
            Check.Equal(emitters + (uint)chimneys, engine.Presentation.Read().ActiveEmitters, "every chimney stays smoking across a rebase");
            presence.Follow(sites, port.Frame.X + 5_000, port.Frame.Z);
            engine.Graphics.PublishSnapshot(ReadOnlySpan<AppearanceFact>.Empty);
            presence.AfterAppearanceSnapshot();
            Check.That(presence.Site is null && presence.Lights == 0, "leaving the town's reach withdraws it");
            Check.Equal(emitters, engine.Presentation.Read().ActiveEmitters, "its smoke stops");
        }

        presence.Dispose();
        // A disposed TownPresence has unsubscribed from WorldFrame.Rebased.
        frame.Commit(0, 0, 0);
        Check.Equal(baseline, engine.Graphics.ReadPresentation(), "standing a town twice and disposing leaves nothing behind");
    });

    Check.Section("a town's pieces collide as drawn, and its streets, doors, keepers and arrival stay walkable (#11405)", () =>
    {
        foreach (TownSite site in sites)
        {
            TownPresence presence = new(engine, towns, frame, Flat);
            presence.Follow(sites, site.Frame.X + 1, site.Frame.Z);
            using SpatialSession session = engine.Spatial.CreateSession(new SpatialSessionConfig(1, 16, VoxelSurfaceMode.GreedyCubes));
            // The pad's ground, then the standing pieces as the walking world composes them, about the seat at the pad's height.
            Vector3 origin = new((float)site.Frame.X, (float)PadHeight, (float)site.Frame.Z);
            const float Reach = 220;
            List<StaticMeshAsset> assets = [new(1, 0, 4, 0, 2)];
            List<Vector3> vertices = [new(-Reach, 0, -Reach), new(Reach, 0, -Reach), new(Reach, 0, Reach), new(-Reach, 0, Reach)];
            List<Triangle> triangles = [new(0, 2, 1), new(0, 3, 2)];
            List<StaticMeshInstance> instances = [new(1, 1, new Transform(Vector3.Zero, Quaternion.Identity, Vector3.One))];
            new TownCollision(content).Add(presence.Solids, assets, vertices, triangles, instances);
            Check.Equal(presence.Solids.Count + 1, instances.Count, $"{site.Name}: every standing piece collides");
            for (int i = 1; i < instances.Count; i++)
                instances[i] = instances[i] with { Transform = instances[i].Transform with { Translation = instances[i].Transform.Translation - origin } };
            engine.Spatial.ReplaceCollision(new CollisionReplaceRequest(session, assets.ToArray(), vertices.ToArray(), triangles.ToArray(), instances.ToArray()));

            Vector3 Local((double X, double Y, double Z) world) => new((float)(world.X - origin.X), 0, (float)(world.Z - origin.Z));
            (double ax, double az) = site.Arrival;
            Vector3 arrival = Local((ax, PadHeight, az));
            float minX = arrival.X, maxX = arrival.X, minZ = arrival.Z, maxZ = arrival.Z;
            for (int i = 1; i < instances.Count; i++)
            {
                Vector3 p = instances[i].Transform.Translation;
                minX = MathF.Min(minX, p.X); maxX = MathF.Max(maxX, p.X);
                minZ = MathF.Min(minZ, p.Z); maxZ = MathF.Max(maxZ, p.Z);
            }
            const float NavMargin = 20f;
            CollisionNavigationConfig defaults = engine.Spatial.DefaultCollisionNavigationConfig();
            CollisionNavigationConfig navigation = defaults with
            {
                GridId = 1, CellSize = 1, ChunkSize = 16, MaximumCells = 400_000,
                Character = defaults.Character with { Shape = defaults.Character.Shape with { Radius = 0.3f, StandingHeight = 1.8f } },
            };
            engine.Spatial.ReplaceCollisionNavigation(new CollisionNavigationReplaceRequest(session,
                new Vector3(MathF.Floor(minX - NavMargin), -2, MathF.Floor(minZ - NavMargin)),
                new Vector3(MathF.Ceiling(maxX + NavMargin), 6, MathF.Ceiling(maxZ + NavMargin)), navigation));
            bool Walkable(Vector3 at) => engine.Spatial.ExplainCollisionNavigationColumn(new CollisionNavigationColumnRequest(session,
                (long)Math.Floor(at.X), (long)Math.Floor(at.Z), navigation.GridId)).Samples.ToArray()
                .Any(sample => sample.Outcome == CollisionNavigationSampleOutcome.Support && sample.StandingY < 1.2f);

            Check.That(Walkable(arrival), $"{site.Name}: the arrival point is walkable");
            foreach (PlacedService service in presence.Services)
            {
                Vector3 door = Local(service.Entrance);
                Vector3 middle = Local(((service.Min.X + service.Max.X) / 2, 0, (service.Min.Z + service.Max.Z) / 2));
                Vector3 outward = Vector3.Normalize(door - middle);
                Vector3 keeper = service.Keeper is { } spot ? Local(spot) : door + outward;
                Vector3 doorstep = keeper + (outward * 2);
                Check.That(Walkable(doorstep), $"{site.Name}: the ground before {service.Name}'s door is walkable");
                NavigationStepResult route = engine.Spatial.EvaluateNavigationStep(new NavigationStepRequest(session, arrival, doorstep, 400f, 400_000U));
                Check.Equal(NavigationPathOutcome.Reached, route.Outcome, $"{site.Name}: the streets lead from the arrival to {service.Name}'s door");
                SpatialHit above = engine.Spatial.CastRay(new SpatialRaycastRequest(session, keeper + new Vector3(0, 2.2f, 0), -Vector3.UnitY, 3,
                    new(uint.MaxValue, uint.MaxValue), ReadOnlyMemory<SpatialEntityCollider>.Empty, ReadOnlyMemory<ulong>.Empty, ReadOnlyMemory<SpatialEntityCollider>.Empty));
                Check.That(above.Present && above.Point.Y > 1.5f && above.Point.Y < 2f, $"{site.Name}: {towns.Services[service.Service].Role} stands solid at {service.Name}'s door, walked up to and not through ({above.Point.Y:F2} m)");
                SpatialHit inward = engine.Spatial.CastRay(new SpatialRaycastRequest(session, doorstep + new Vector3(0, 1, 0), -outward, 8,
                    new(uint.MaxValue, uint.MaxValue), ReadOnlyMemory<SpatialEntityCollider>.Empty, ReadOnlyMemory<ulong>.Empty, ReadOnlyMemory<SpatialEntityCollider>.Empty));
                float doorway = Vector3.Dot(doorstep - inward.Point, outward) - Vector3.Dot(doorstep - door, outward);
                Check.That(inward.Present && doorway < 1, $"{site.Name}: {service.Name}'s doorway is closed, or its counter stands before its keeper (#11406) ({doorway:F2} m past the door)");
            }

            // A mill (#11487) is walked up to from the street, its door closed; it stands out over its water, which is not walked.
            foreach (StoodPiece mill in TownStanding.Pieces(site, towns.Kit, TownStanding.Drawn(site.Settlement.Ground, Flat)).Where(piece => piece.Kit.Wheel is not null))
            {
                Vector3 door = Local(mill.At(mill.Kit.Entrance!.Value));
                Vector3 outward = Vector3.Normalize(Local(mill.At(mill.Kit.Entrance.Value + Vector3.UnitZ)) - door);
                Vector3 doorstep = Local(mill.At(mill.Kit.Keeper!.Value)) + (outward * 2);
                Check.That(Walkable(doorstep), $"{site.Name}: the ground before {mill.Kit.Key}'s door is walkable");
                NavigationStepResult route = engine.Spatial.EvaluateNavigationStep(new NavigationStepRequest(session, arrival, doorstep, 400f, 400_000U));
                Check.Equal(NavigationPathOutcome.Reached, route.Outcome, $"{site.Name}: the streets lead from the arrival to {mill.Kit.Key}'s door");
                SpatialHit inward = engine.Spatial.CastRay(new SpatialRaycastRequest(session, doorstep + new Vector3(0, 1, 0), -outward, 8,
                    new(uint.MaxValue, uint.MaxValue), ReadOnlyMemory<SpatialEntityCollider>.Empty, ReadOnlyMemory<ulong>.Empty, ReadOnlyMemory<SpatialEntityCollider>.Empty));
                float doorway = Vector3.Dot(doorstep - inward.Point, outward) - Vector3.Dot(doorstep - door, outward);
                Check.That(inward.Present && doorway < 1, $"{site.Name}: {mill.Kit.Key}'s doorway is closed ({doorway:F2} m past the door)");
            }

            presence.Dispose();
        }
    });

    Check.Section("walking up to a keeper offers them, the use key talks, Back walks on (#11405)", () =>
    {
        TownUiFacts latest = default;
        TownPresence presence = new(engine, towns, frame, Flat);
        TownModule town = new(engine, towns, facts => latest = facts) { ConditionsNow = site => new(false, false, site.Port) };
        presence.Follow(sites, port.Frame.X + 1, port.Frame.Z);
        town.Stand(presence, frame);
        Check.Equal(port.Key, town.Site?.Key, "the standing town is the one talked in");
        uint voices = engine.Audio.Read().ActiveVoices;
        for (int i = 0; i < 120; i++) town.Present(Step, inTown: true);
        Check.That(town.OutdoorGain < Tolerance, "walking into the town brings up its soundscape");
        Check.Equal(voices + 3, engine.Audio.Read().ActiveVoices, "one soundscape owns its three ambient voices");

        Vector3 Local((double X, double Y, double Z) world) => frame.ToLocal(world.X, world.Y, world.Z);
        (Vector3 Eye, Vector3 Forward) Facing(PlacedService service, float metres)
        {
            Vector3 door = Local(service.Entrance), middle = Local(((service.Min.X + service.Max.X) / 2, service.Entrance.Y, (service.Min.Z + service.Max.Z) / 2));
            Vector3 outward = Vector3.Normalize((door - middle) with { Y = 0 });
            Vector3 keeper = Local(service.Keeper!.Value) + new Vector3(0, 1.5f, 0);
            Vector3 eye = keeper + (outward * metres) + new Vector3(0, .1f, 0);
            return (eye, Vector3.Normalize(keeper - eye));
        }

        InteractionTarget? earlier = null;
        ulong lastVisit = 0;
        foreach (PlacedService service in presence.Services)
        {
            string keeper = towns.Services[service.Service].Role;
            (Vector3 far, Vector3 farLook) = Facing(service, 8);
            town.Aim(far, farLook);
            Check.That(town.Focused == "" && latest.Prompt == "", $"{keeper} is not offered from 8 m away");
            (Vector3 eye, Vector3 look) = Facing(service, 2);
            town.Aim(eye, -look);
            Check.That(town.Focused == "", $"{keeper} is not offered to a traveller looking away");
            town.Aim(eye, look);
            Check.Equal(service.Service, town.Focused, $"facing {keeper} within reach focuses them");
            Check.Equal($"{keeper} at {service.Name}", latest.Prompt, $"the prompt names {keeper} and where they keep");
            earlier ??= town.ReadInteraction().Candidates.Span[0].Target;
            Check.That(town.Talk() && town.Open && latest.Open && town.Selected?.Service == service.Service, $"the use key talks to {keeper}");
            Check.That(latest.Service is TownServiceUiFacts said && said.Speaker == keeper && latest.Prompt == "", $"{keeper} speaks; nothing else is offered meanwhile");
            ulong id = ulong.Parse(latest.Visit, CultureInfo.InvariantCulture);
            Check.That(id > lastVisit, "each conversation has its own identity");
            lastVisit = id;
            town.Aim(eye, look);
            Check.That(!town.Talk(), "a conversation does not open twice");
            town.Back();
            Check.That(!town.Open && !latest.Open, "Back ends the conversation; the traveller walks on");
            town.Aim(eye, look);
            Check.Equal(service.Service, town.Focused, $"{keeper} is offered again");
        }

        PlacedService inn = presence.Services.First(s => s.Service == "inn");
        (Vector3 at, Vector3 toward) = Facing(inn, 2);
        town.Aim(at, toward);
        Check.That(town.Talk(), "talking to the inn's keeper");
        ulong visit = ulong.Parse(latest.Visit, CultureInfo.InvariantCulture);
        Check.That(town.Choose("inn", "news", visit) is null && latest.Service!.Value.Text.Length > 0, "talk only replies");
        Check.That(town.Choose("provisioner", "rations", visit) is null, "a different counter cannot accept a hidden action");
        Check.That(town.Choose("inn", "meal", visit - 1) is null, "a delayed choice from an earlier conversation is refused");
        TownServiceRequest? meal = town.Choose("inn", "meal", visit);
        Check.That(meal is { Choice.Action: "meal" }, "a meal is handed to the product to apply");
        town.Record(meal!.Value, new(true, "Food 20% → 60%"), new(false, false, true));
        Check.Equal("Food 20% → 60%", latest.Service!.Value.Outcome, "the product's outcome is shown");
        Check.That(town.Choose("inn", "meal", visit) is null, "a meal taken is not offered twice");
        town.Back();
        town.Aim(at, toward);
        town.Talk();
        Check.That(town.Choose("inn", "meal", ulong.Parse(latest.Visit, CultureInfo.InvariantCulture)) is null, "nor in the next conversation in the same stay");
        town.Back();

        presence.Follow(sites, port.Frame.X + 5_000, port.Frame.Z);
        town.Stand(presence, frame);
        town.Aim(at, toward);
        Check.That(town.Site is null && town.Focused == "" && !town.Interactions.UseTarget(earlier!.Value).Performed,
            "a town left behind offers nothing, and a target from it cannot be talked to");
        presence.Follow(sites, port.Frame.X + 1, port.Frame.Z);
        town.Stand(presence, frame);
        town.Aim(at, toward);
        Check.That(town.Talk() && town.Choose("inn", "meal", ulong.Parse(latest.Visit, CultureInfo.InvariantCulture)) is not null,
            "coming back to the town, its keepers serve again");
        town.Back();

        // Live shop attendance gates ReadInteraction, UseInteraction, Select, Aim candidates, and LeaveCounters
        // while keeping attended services and keeper-less doors independently usable (#13114 R13114-1).
        PlacedService prov = presence.Services.First(s => s.Service == "provisioner");
        (Vector3 provEye, Vector3 provLook) = Facing(prov, 2);
        town.Aim(provEye, provLook);
        InteractionTarget provDayTarget = town.ReadInteraction().Candidates.ToArray().Single(c => c.Target.Id == prov.Id).Target;
        bool provAttended = false;
        town.IsServiceAttended = (_, svc) => svc != "provisioner" || provAttended;
        presence.LeaveCounters(svc => svc == "provisioner" && !provAttended);

        town.Aim(provEye, provLook);
        Check.Equal("", town.Focused, "unattended provisioner is not focused (#13114 R13114-1)");
        Check.Equal("", latest.Prompt, "unattended provisioner publishes no named prompt (#13114 R13114-1)");
        Check.That(!town.ReadInteraction().Candidates.ToArray().Any(c => c.Target.Id == prov.Id),
            "ReadInteraction omits unattended provisioner (#13114 R13114-1)");
        List<InteractionCandidate> aimList = [];
        town.CollectAimCandidates(new Vector3((float)prov.Keeper!.Value.X, (float)prov.Keeper.Value.Y + 1.5f, (float)prov.Keeper.Value.Z), aimList);
        Check.That(!aimList.Any(c => (c.Target.Id & 0xFFFF_FFFFUL) == prov.Id),
            "CollectAimCandidates omits unattended provisioner (#13114 R13114-1)");
        Check.That(!town.Talk() && !town.Select("provisioner") && !town.UseInteraction(provDayTarget).Performed,
            "Talk, Select, and stale UseInteraction all refuse unattended provisioner (#13114 R13114-1)");
        Check.That(!presence.Solids.Any(s => s.Keeper == "provisioner"),
            "LeaveCounters removes solid keeper box for unattended provisioner (#13114 R13114-1)");

        // Meanwhile another attended service (inn) stays independently usable!
        town.Aim(at, toward);
        Check.Equal("inn", town.Focused, "attended inn remains focusable while provisioner is unattended (#13114 R13114-1)");
        Check.That(town.Talk() && town.Open, "attended inn remains talkable while provisioner is unattended (#13114 R13114-1)");
        town.Back();

        // Restoring provisioner attendance restores focus, solids, and conversation cleanly.
        provAttended = true;
        presence.LeaveCounters(svc => svc == "provisioner" && !provAttended);
        town.Aim(provEye, provLook);
        Check.Equal("provisioner", town.Focused, "attended provisioner is focusable again (#13114 R13114-1)");
        Check.That(presence.Solids.Any(s => s.Keeper == "provisioner"),
            "LeaveCounters restores solid keeper box when provisioner attends (#13114 R13114-1)");
        Check.That(town.Talk() && town.Open && town.Selected?.Service == "provisioner",
            "attended provisioner opens conversation cleanly (#13114 R13114-1)");
        town.Back();
        town.IsServiceAttended = null;

        for (int i = 0; i < 180; i++) town.Present(Step, inTown: false);
        Check.Equal(voices, engine.Audio.Read().ActiveVoices, "walking out releases the soundscape after fading");
        Check.Equal(1f, town.OutdoorGain, "the outdoors regains its sound");

        presence.Follow(sites, port.Frame.X + 5_000, port.Frame.Z);
        engine.Graphics.PublishSnapshot(ReadOnlySpan<AppearanceFact>.Empty);
        presence.AfterAppearanceSnapshot();
        town.Dispose();
        presence.Dispose();
    });
});

Check.Section("culture: the catalog reads, and towns draw Lee-wide, valleys their own, institutions austere (#11565)", () =>
{
    string catalogJson = Encoding.UTF8.GetString(files["culture/catalog.json"].Span);
    TownCulture culture = TownCulture.Read(catalogJson);
    Check.That(culture.LeeWide.Count >= 18 && culture.Regional.Count >= 24,
        $"the expanded catalog has broad Lee-wide ({culture.LeeWide.Count}) and regional ({culture.Regional.Count}) coverage (#11728)");
    Check.That(culture.Austere.Count >= 3,
        $"multiple austere Lee-wide traditions stand for the institutions (got {culture.Austere.Count}, #11728)");
    foreach (string tag in TownCulture.Affinities)
    {
        int matching = culture.Regional.Count(t => t.Affinities.Contains(tag, StringComparer.Ordinal));
        Check.That(matching >= 2, $"regional folkways cover '{tag}' valleys with at least 2 traditions (got {matching}, #11728)");
    }

    // A river network: 0 -> 1 -> 2 (trunk) -> 3 (trunk, the mouth); 4 -> 2. A valley runs to the trunk it meets.
    int[] down = [1, 2, 3, -1, 2];
    double[] catchment = [10, 300, 5_000, 9_000, 20];
    string Valley(int reach) => TownCulture.Valley(reach, r => down[r], r => catchment[r], r => $"reach:{r}", down.Length, 1_000, 2_000);
    Check.That(Valley(0) == "reach:1" && Valley(1) == "reach:1", "a tributary's settlements share the valley where it meets the trunk");
    Check.That(Valley(4) == "reach:4", "another tributary is another valley");
    Check.That(Valley(2) == "reach:2", "a trunk reach is its own stretch");
    Check.That(Valley(-1) == TownCulture.Valley(-1, r => -1, r => 0, r => "", 0, 31_000, 1), "a settlement with no reach takes its square of the map");

    CultureTradition[] given = culture.VarietiesOf("reach:1");
    Check.That(given.Length == TownCulture.VarietiesPerValley && given.Distinct().Count() == given.Length && given.All(t => t.Scope == CultureScope.Regional),
        "a valley is given distinct regional traditions");
    Check.That(given.SequenceEqual(culture.VarietiesOf("reach:1")), "the same valley is given the same traditions");
    Check.That(Enumerable.Range(0, 400).Select(k => culture.VarietiesOf($"reach:{k}")[0].Id).Distinct().Count() >= culture.Regional.Count - 1,
        "valleys are given the catalog's range, not one favourite");

    double LeeWideShare(SettlementKind kind, CultureBuilding building)
    {
        const int Slots = 4_000;
        return Enumerable.Range(0, Slots).Count(k => culture.Draw(kind, $"reach:{k % 40}", $"block:{k / 8}", $"slot:{kind}:{building}:{k}", building).Scope == CultureScope.LeeWide)
            / (double)Slots;
    }

    double port = LeeWideShare(SettlementKind.Port, CultureBuilding.Home), hamlet = LeeWideShare(SettlementKind.Hamlet, CultureBuilding.Home);
    Check.That(port > 0.75, $"a port is dominated by Lee-wide traditions ({port:P0})");
    Check.That(hamlet is > 0.05 and < 0.3, $"a hamlet draws mostly its valley's, with a steady Lee-wide pull ({hamlet:P0})");
    Check.That(LeeWideShare(SettlementKind.Village, CultureBuilding.Shop) < LeeWideShare(SettlementKind.Village, CultureBuilding.Home),
        "a village shop carries its valley's fetishes more than a village home does");
    Check.That(Enumerable.Range(0, 200).All(k => culture.Draw(SettlementKind.Village, $"reach:{k}", "block", $"office:{k}", CultureBuilding.Institutional).Austere),
        "an institutional building shows an austere Lee-wide tradition, even in a village");
    Check.That(culture.Draw(SettlementKind.Town, "reach:3", "block:a", "slot:a", CultureBuilding.Home) == culture.Draw(SettlementKind.Town, "reach:3", "block:a", "slot:a", CultureBuilding.Home),
        "a slot draws the same tradition every visit");

    // Ports group: a block's slots agree more often than slots across blocks.
    int sameInBlock = Enumerable.Range(0, 400).Count(k => culture.Draw(SettlementKind.Port, "v", $"block:{k}", $"a{k}", CultureBuilding.Home) == culture.Draw(SettlementKind.Port, "v", $"block:{k}", $"b{k}", CultureBuilding.Home));
    int sameAcross = Enumerable.Range(0, 400).Count(k => culture.Draw(SettlementKind.Port, "v", $"block:{k}", $"a{k}", CultureBuilding.Home) == culture.Draw(SettlementKind.Port, "v", $"block:{k + 1000}", $"b{k}", CultureBuilding.Home));
    Check.That(sameInBlock > sameAcross, $"a port's block keeps a neighbourhood tradition ({sameInBlock} alike in a block, {sameAcross} across)");

    static bool Refused(string json, string says)
    {
        try { TownCulture.Read(json); return false; }
        catch (InvalidDataException error) { return error.Message.Contains(says, StringComparison.Ordinal); }
    }

    JsonObject Catalog() => JsonNode.Parse(catalogJson)!.AsObject();
    JsonObject edited = Catalog();
    edited["traditions"]!["ford-bells"]!["scope"] = "valley";
    Check.That(Refused(edited.ToJsonString(), "scope is 'valley'"), "an unknown scope is refused");
    edited = Catalog();
    edited["traditions"]!["ford-bells"]!["austere"] = true;
    Check.That(Refused(edited.ToJsonString(), "only a Lee-wide tradition is austere"), "a regional tradition is never austere");
    edited = Catalog();
    foreach (var entry in edited["traditions"]!.AsObject())
        entry.Value!["austere"] = false;
    Check.That(Refused(edited.ToJsonString(), "No Lee-wide tradition is austere"), "a catalog keeps an austere tradition for the institutions");
    edited = Catalog();
    edited["traditions"]!["foul-lamps"]!["grouping"] = 1.5;
    Check.That(Refused(edited.ToJsonString(), "grouping is 1.5"), "grouping runs from 0 to 1");
    edited = Catalog();
    edited["traditions"]!["foul-lamps"]!["slogans"] = new JsonArray();
    Check.That(Refused(edited.ToJsonString(), "needs at least one of slogans"), "a tradition has a slogan to paint");
    edited = Catalog();
    edited["traditions"]!["Foul Lamps"] = edited["traditions"]!["foul-lamps"]!.DeepClone();
    Check.That(Refused(edited.ToJsonString(), "is no tradition id"), "an id is a slug");

    // Linked art (#11565 review): optional asset ids beside the descriptions; a draft with none still reads.
    Check.That(culture.All.Any(t => t.Art == CultureArt.None), "a draft with no art linked reads");
    edited = Catalog();
    edited["traditions"]!["cairn-counters"]!["waysideArt"] = "models/places/cairn";
    edited["traditions"]!["cairn-counters"]!["emblemArt"] = "";
    CultureTradition linked = TownCulture.Read(edited.ToJsonString()).All.Single(t => t.Id == "cairn-counters");
    Check.That(linked.Art.Wayside == "models/places/cairn" && linked.Art.Emblem.Length == 0, "a linked wayside marker reads, and an emptied link is no link");
    foreach (string bad in (string[])["../models/cairn", "/models/places/cairn", "cairn", "Models/Places/Cairn"])
    {
        edited = Catalog();
        edited["traditions"]!["cairn-counters"]!["altarArt"] = bad;
        Check.That(Refused(edited.ToJsonString(), $"altarArt is '{bad}'"), $"a linked piece is an asset id, not '{bad}'");
    }

    // Geography/climate affinities (#11726): regional folkways fit their valley's landscape, and unknown/duplicate tags are refused.
    ValleyGeography wetForest = ValleyGeography.Wet | ValleyGeography.River;
    ValleyGeography calmSouthCoast = ValleyGeography.Coastal | ValleyGeography.Wet | ValleyGeography.River;
    ValleyGeography dryInterior = ValleyGeography.Dry | ValleyGeography.Frontier;
    ValleyGeography keldValley = ValleyGeography.Keld | ValleyGeography.River | ValleyGeography.Wet;

    Check.That(Enumerable.Range(0, 200).All(k => culture.VarietiesOf($"wet:{k}", wetForest).All(t => t.Id is not ("salt-saints" or "old-mother-keld" or "crow-wardens"))),
        "rainy forest valley away from the Keld and frontier never draws salt-saints, old-mother-keld, or crow-wardens");
    Check.That(Enumerable.Range(0, 200).All(k => culture.VarietiesOf($"south-coast:{k}", calmSouthCoast).All(t => t.Id is not ("crow-wardens" or "salt-saints" or "old-mother-keld"))),
        "calm south coast never draws crow-wardens, salt-saints, or old-mother-keld");
    Check.That(Enumerable.Range(0, 200).Any(k => culture.VarietiesOf($"dry:{k}", dryInterior).Any(t => t.Id == "salt-saints")),
        "dry valleys draw salt-saints");
    Check.That(Enumerable.Range(0, 200).Any(k => culture.VarietiesOf($"keld:{k}", keldValley).Any(t => t.Id == "old-mother-keld")),
        "Keld valleys draw old-mother-keld");
    Check.That(Enumerable.Range(0, 200).Any(k => culture.VarietiesOf($"frontier:{k}", ValleyGeography.Frontier | ValleyGeography.Upland).Any(t => t.Id == "crow-wardens")),
        "frontier upland valleys draw crow-wardens");
    Check.That(culture.VarietiesOf("dry-only:1", ValleyGeography.Dry).Length == TownCulture.VarietiesPerValley,
        "a valley with exact affinity matches still receives VarietiesPerValley distinct regional traditions");

    edited = Catalog();
    edited["traditions"]!["salt-saints"]!["affinities"] = new JsonArray("desert");
    Check.That(Refused(edited.ToJsonString(), "unknown tag 'desert'"), "an unknown geography affinity tag is refused");
    edited = Catalog();
    edited["traditions"]!["salt-saints"]!["affinities"] = new JsonArray("dry", "dry");
    Check.That(Refused(edited.ToJsonString(), "lists 'dry' more than once"), "duplicate geography affinity tags are refused");
    // Malformed non-array or non-string affinities must fail rather than silently collapsing to empty (#11726 R11726-4).
    edited = Catalog();
    edited["traditions"]!["salt-saints"]!["affinities"] = "dry";
    Check.That(Refused(edited.ToJsonString(), "affinities must be a JSON array"), "string affinities is refused");
    edited = Catalog();
    edited["traditions"]!["salt-saints"]!["affinities"] = 42;
    Check.That(Refused(edited.ToJsonString(), "affinities must be a JSON array"), "numeric affinities is refused");
    edited = Catalog();
    edited["traditions"]!["salt-saints"]!["affinities"] = null;
    Check.That(Refused(edited.ToJsonString(), "affinities must be a JSON array"), "null affinities is refused");
    edited = Catalog();
    edited["traditions"]!["salt-saints"]!["affinities"] = new JsonArray(123);
    Check.That(Refused(edited.ToJsonString(), "affinities entries must be strings"), "non-string affinity entry is refused");
    edited = Catalog();
    edited["traditions"]!["salt-saints"]!["affinities"] = new JsonArray();
    Check.That(TownCulture.Read(edited.ToJsonString()).All.Single(t => t.Id == "salt-saints").Affinities.Length == 0,
        "empty affinities array remains valid");
    edited = Catalog();
    edited["traditions"]!["salt-saints"]!.AsObject().Remove("affinities");
    Check.That(TownCulture.Read(edited.ToJsonString()).All.Single(t => t.Id == "salt-saints").Affinities.Length == 0,
        "omitted affinities remains valid");

    // Architectural palette selection respects the settlement's valley shading (#11726 R11726-2).
    foreach (string sh in ValleyRegion.ConcreteShadings)
    {
        string[] eligible = towns.PalettesFor(sh);
        Check.That(eligible.Length > 0, $"palettes.json defines eligible architectural treatments for '{sh}'");
        Settlement sample = Seated($"Sample-{sh}", SettlementKind.Town, 0, 0, 0) with { Shading = sh };
        TownSite shadedSite = TownSite.For(sample, towns, Flat)!;
        Check.That(eligible.Contains(shadedSite.Palette),
            $"TownSite palette '{shadedSite.Palette}' for '{sh}' settlement must be one of [{string.Join(", ", eligible)}]");
    }

    Settlement samePlace = Seated("Santa Clara", SettlementKind.Town, 0, 0, 0);
    TownSite asEnglish = TownSite.For(samePlace with { Shading = "english" }, towns, Flat)!;
    TownSite asFrench = TownSite.For(samePlace with { Shading = "french" }, towns, Flat)!;
    TownSite asSpanish = TownSite.For(samePlace with { Shading = "spanish" }, towns, Flat)!;
    Check.That(asEnglish.Palette != asFrench.Palette && asEnglish.Palette != asSpanish.Palette && asFrench.Palette != asSpanish.Palette,
        $"english ({asEnglish.Palette}), french ({asFrench.Palette}), and spanish ({asSpanish.Palette}) shadings produce distinct architectural treatments");
});

Check.Section("small and medium river towns (2x2, 2x3, 3x2, 3x3) always include residential housing (#11708)", () =>
{
    string[] townNames = ["Stonebridge", "Santa Clara", "Providence", "Alder Reach", "Paso Verde", "Wending", "Two Waters", "Millbrook", "Otterholt", "Fernford"];
    foreach ((int columns, int rows) in new[] { (2, 2), (2, 3), (3, 2), (3, 3) })
    {
        int land = (columns - 1) * rows;
        foreach (string name in townNames)
        {
            Settlement settlement = new(name, SettlementKind.Town, 0, 0, 0, SettlementReason.Mouth, 1)
            {
                Ground = new TownGround(0, 0, 1, 0, 10) { Grid = TownGround.Unlevelled(columns, rows, 10), WheelWater = ulong.MaxValue },
            };
            TownPlan? plan = TownPlanner.For(settlement, towns);
            Check.That(plan is not null, $"{name} on {columns}x{rows} lays a valid plan");
            if (plan is null) continue;

            TownBlock[] blocks = [.. plan.All().Select(cell => towns.Variants[cell.Cell.Variant])];
            int houseSlots = blocks.Sum(block => block.Buildings.Count(building => building.Type == "house"));
            int houseBlocks = blocks.Count(block => block.Role == TownPlanner.Houses);
            Check.That(houseSlots >= 4, $"{name} on {columns}x{rows} must include at least 4 house slots (got {houseSlots}: {plan.Describe})");
            if (land >= TownPlanner.TownHousesFromCells)
                Check.That(houseBlocks >= 1, $"{name} on {columns}x{rows} ({land} land cells) must include at least one dedicated houses block ({plan.Describe})");
            Check.Equal(0, TownPlanner.Problems(plan, towns).Count, $"{name} on {columns}x{rows} passes TownPlanner.Problems");
            Check.Equal(0, TownPlanner.RoleProblems(plan, towns).Count, $"{name} on {columns}x{rows} passes TownPlanner.RoleProblems");
        }
    }

    // TownPlanner.Problems rejects a 3x2 plan with no dedicated houses block on >= 4 land cells.
    TownPlan bad3x2 = new("bad3x2", 3, 2,
    [
        PlanCell.Parse("garden-corner"), PlanCell.Parse("reckoning-house"),
        PlanCell.Parse("inn-yard"), PlanCell.Parse("provisioner-cross"),
        PlanCell.Parse("landing-quay"), PlanCell.Parse("landing-quay"),
    ], BlockSide.South, 1, new Dictionary<(int, int, string), string>()) { Kind = SettlementKind.Town };
    Check.That(TownPlanner.Problems(bad3x2, towns).Any(p => p.Contains("no residential houses block", StringComparison.Ordinal)),
        "TownPlanner.Problems flags a >=4-land-cell town without a dedicated houses block");

    // TownPlanner.Problems rejects a 2x2 town plan with fewer than TownLeastHouses house slots.
    TownPlan bad2x2 = new("bad2x2", 2, 2,
    [
        PlanCell.Parse("market-square"), PlanCell.Parse("reckoning-house"),
        PlanCell.Parse("landing-quay"), PlanCell.Parse("landing-quay"),
    ], BlockSide.South, 0, new Dictionary<(int, int, string), string>()) { Kind = SettlementKind.Town };
    Check.That(TownPlanner.Problems(bad2x2, towns).Any(p => p.Contains("house slots, fewer than", StringComparison.Ordinal)),
        "TownPlanner.Problems flags a town plan with fewer than TownLeastHouses house slots");
});

Check.Section("Institutional classification, village quay signal house, and river-town forecasting offices (#11727)", () =>
{
    bool hasVillageSignal = towns.Blocks.TryGetValue("village-signal-house", out TownBlock? villageSignal);
    bool hasVillageSignalStore = towns.Blocks.TryGetValue("village-signal-store", out TownBlock? villageSignalStore);
    bool hasVillageSignalInn = towns.Blocks.TryGetValue("village-signal-inn", out TownBlock? villageSignalInn);
    bool hasQuaySignal = towns.Blocks.TryGetValue("quay-signal-house", out TownBlock? quaySignal);
    Check.That(hasVillageSignal && hasVillageSignalStore && hasVillageSignalInn && hasQuaySignal,
        "village-signal-house, village-signal-store, village-signal-inn, and quay-signal-house blocks must be loaded in TownContent");
    Check.Equal(0, villageSignal!.Problems(towns.Kit, [.. towns.Services.Keys], towns.Interiors).Count,
        "village-signal-house must pass TownBlock.Problems cleanly");
    Check.Equal(0, villageSignalStore!.Problems(towns.Kit, [.. towns.Services.Keys], towns.Interiors).Count,
        "village-signal-store must pass TownBlock.Problems cleanly");
    Check.Equal(0, villageSignalInn!.Problems(towns.Kit, [.. towns.Services.Keys], towns.Interiors).Count,
        "village-signal-inn must pass TownBlock.Problems cleanly");
    Check.Equal(0, quaySignal!.Problems(towns.Kit, [.. towns.Services.Keys], towns.Interiors).Count,
        "quay-signal-house must pass TownBlock.Problems cleanly");
    Check.That(villageSignal.Suits(SettlementKind.Village) && !villageSignal.Suits(SettlementKind.Town)
        && villageSignalStore.Suits(SettlementKind.Village) && !villageSignalStore.Suits(SettlementKind.Town)
        && villageSignalInn.Suits(SettlementKind.Village) && !villageSignalInn.Suits(SettlementKind.Town),
        "village signal-house blocks suit only Village");
    Check.That(quaySignal.Suits(SettlementKind.Town) && !quaySignal.Suits(SettlementKind.Port) && !quaySignal.Suits(SettlementKind.Village),
        "quay-signal-house suits only Town");

    // TownCulture.Classify distinguishes institutional offices, shops/services, and homes.
    BlockBuilding signalOffice = villageSignal.Buildings.Single(b => b.Slot == "signal-house");
    BlockBuilding villageHouse = villageSignal.Buildings.Single(b => b.Slot == "house-southeast");
    BlockBuilding reckoningOffice = towns.Blocks["reckoning-house"].Buildings.Single(b => b.Slot == "reckoning-house");
    BlockBuilding harbourOffice = towns.Blocks["reckoning-house"].Buildings.Single(b => b.Slot == "harbour-office");
    BlockBuilding villageShop = towns.Blocks["village-store"].Buildings.Single(b => b.Slot == "provisioner");
    Check.Equal(CultureBuilding.Institutional, TownCulture.Classify(signalOffice), "signal-house classifies as Institutional");
    Check.Equal(CultureBuilding.Institutional, TownCulture.Classify(reckoningOffice), "reckoning-house classifies as Institutional");
    Check.Equal(CultureBuilding.Institutional, TownCulture.Classify(harbourOffice), "harbour-office classifies as Institutional");
    Check.Equal(CultureBuilding.Shop, TownCulture.Classify(villageShop), "village-store provisioner classifies as Shop");
    Check.Equal(CultureBuilding.Home, TownCulture.Classify(villageHouse), "village cottage classifies as Home");

    // Every river town grid lays a Reckoning office (quay-signal-house or reckoning-house), and at most one.
    foreach ((int columns, int rows) in new[] { (2, 2), (2, 3), (3, 2), (3, 3) })
    {
        foreach (string name in new[] { "Wending", "Two Waters", "Millbrook", "Otterholt" })
        {
            Settlement settlement = new(name, SettlementKind.Town, 0, 0, 0, SettlementReason.Mouth, 1)
            {
                Ground = new TownGround(0, 0, 1, 0, 10) { Grid = TownGround.Unlevelled(columns, rows, 10) },
            };
            TownPlan plan = TownPlanner.For(settlement, towns)!;
            int offices = plan.All().Count(cell => TownPlanner.ReckoningOffice(towns.Variants[cell.Cell.Variant]));
            Check.Equal(1, offices, $"river town {name} ({columns}x{rows}) lays exactly one Reckoning office ({plan.Describe})");
        }
    }

    // Every 4-block village (riverside and crossroads) lays a village signal house beside village shops.
    foreach (bool inland in new[] { false, true })
    {
        foreach (string name in new[] { "Hawkridge", "Marsh Gibbon", "Kettlewell", "Brookend" })
        {
            Settlement settlement = new(name, SettlementKind.Village, 0, 0, 0, SettlementReason.StreamMeeting, 1)
            {
                Ground = new TownGround(0, 0, 1, 0, 10) { Grid = TownGround.Unlevelled(2, 2, 10), Inland = inland },
            };
            TownPlan plan = TownPlanner.For(settlement, towns)!;
            int offices = plan.All().Count(cell => TownPlanner.ReckoningOffice(towns.Variants[cell.Cell.Variant]));
            Check.Equal(1, offices, $"2x2 village {name}{(inland ? " (inland)" : "")} lays a signal house ({plan.Describe})");
        }
    }

    // Compact 1x1, 1x2, and 2x1 Crossroads villages (e.g. Belle Rive on seed 19, R11727-1) also get a staffed signal-house slot while retaining their required service.
    foreach ((int columns, int rows) in new[] { (1, 1), (1, 2), (2, 1) })
    {
        Settlement belleRive = new("Belle Rive", SettlementKind.Village, 0, 0, -1, SettlementReason.Crossroads, 1)
        {
            Ground = new TownGround(0, 0, 1, 0, 10) { Grid = TownGround.Unlevelled(columns, rows, 10), Inland = true },
        };
        TownPlan plan = TownPlanner.For(belleRive, towns)!;
        Check.That(plan is not null, $"Crossroads village Belle Rive on {columns}x{rows} must get a plan");
        int offices = plan!.All().Count(cell => TownPlanner.ReckoningOffice(towns.Variants[cell.Cell.Variant]));
        int services = plan.All().Sum(cell => towns.Variants[cell.Cell.Variant].Buildings.Count(b => b.Service is "inn" or "provisioner"));
        Check.Equal(1, offices, $"Crossroads village Belle Rive ({columns}x{rows}) must lay a signal-house office ({plan.Describe})");
        Check.That(services >= 1, $"Crossroads village Belle Rive ({columns}x{rows}) must retain its required service ({plan.Describe})");
        Check.Equal(0, TownPlanner.Problems(plan, towns).Count, $"Belle Rive ({columns}x{rows}) passes TownPlanner.Problems");
        Check.Equal(0, TownPlanner.RoleProblems(plan, towns).Count, $"Belle Rive ({columns}x{rows}) passes TownPlanner.RoleProblems");
    }

    // A 2x2 riverside village that draws a mill (e.g. Loma Roja, R11727-6) must keep its mill on its measured wet row AND lay a signal house together.
    ulong row0Wet = (1UL << TownGround.BlockTiles) - 1UL;
    Settlement lomaRoja = new("Loma Roja", SettlementKind.Village, 0, 0, 1, SettlementReason.StreamMeeting, 1)
    {
        Ground = new TownGround(0, 0, 1, 0, 10) { Grid = TownGround.Unlevelled(2, 2, 10), Inland = false, WheelWater = row0Wet },
    };
    TownPlan lomaPlan = TownPlanner.For(lomaRoja, towns)!;
    Check.That(lomaPlan is not null, "Loma Roja (2x2 riverside village with wet row 0) must get a plan");
    int lomaOffices = lomaPlan!.All().Count(cell => TownPlanner.ReckoningOffice(towns.Variants[cell.Cell.Variant]));
    var lomaMillCells = lomaPlan.All().Where(cell => TownPlanner.Mill(towns.Variants[cell.Cell.Variant])).ToArray();
    Check.Equal(1, lomaOffices, $"Loma Roja must lay a signal house alongside its mill ({lomaPlan.Describe})");
    Check.Equal(1, lomaMillCells.Length, $"Loma Roja must retain its rural mill when signal house and mill fit together ({lomaPlan.Describe})");
    Check.Equal(0, lomaMillCells[0].Row, $"Loma Roja mill must stay on measured wet row 0 ({lomaPlan.Describe})");
    Check.That((TownPlanner.WheelMaskOf(lomaPlan, towns) & ~row0Wet) == 0,
        "TownPlanner.WheelMaskOf must match only measured wet row 0 tiles");

    // TownPlanner.Problems flags duplicate Reckoning offices.
    TownPlan dupOffices = new("dup-offices", 2, 2,
    [
        PlanCell.Parse("village-signal-house"), PlanCell.Parse("village-signal-house"),
        PlanCell.Parse("village-store"), PlanCell.Parse("village-yard"),
    ], BlockSide.South, 0, new Dictionary<(int, int, string), string>()) { Kind = SettlementKind.Village };
    Check.That(TownPlanner.Problems(dupOffices, towns).Any(p => p.Contains("Reckoning offices", StringComparison.Ordinal)),
        "TownPlanner.Problems rejects duplicate Reckoning offices");
});

Check.Section("goods and trade: Pricing, BackAndForth zero-arbitrage, Money change, empty till + swap, Ownership, Flows, allotments, and persistence (#13113)", () =>
{
    // 1. BackAndForth verifies zero buy-then-sell arbitrage across every catalog item, settlement kind, wealth, fortune, and shop service.
    string[] shopServices = [TradeCatalog.ProvisionerService, TradeCatalog.ButcherService, TradeCatalog.GoodsService];
    SettlementKind[] kinds = [SettlementKind.Port, SettlementKind.Town, SettlementKind.Village, SettlementKind.TradingPost];
    int combinationsChecked = 0;
    foreach (SettlementKind kind in kinds)
    {
        foreach (Wealth wealth in Enum.GetValues<Wealth>())
        {
            foreach (Fortune fortune in Enum.GetValues<Fortune>())
            {
                foreach (string service in shopServices)
                {
                    IReadOnlyList<Earns<CatalogItem>> exploits = BackAndForth.Of(
                        ItemCatalog.All,
                        (item, qty) => TradeCatalog.BuyPrice(item, qty, kind, wealth, fortune, service).Total,
                        (item, qty) => TradeCatalog.SellPrice(item, qty, kind, wealth, fortune, service).Total,
                        10);
                    Check.Equal(0, exploits.Count,
                        $"no buy-then-sell arbitrage in {kind}/{wealth}/{fortune}/{service}" + (exploits.Count > 0 ? $" (found {exploits[0].What.Id} x{exploits[0].Many})" : ""));
                    combinationsChecked++;
                }
            }
        }
    }
    Check.Equal(kinds.Length * 3 * 3 * shopServices.Length, combinationsChecked, "checked all 108 settlement/wealth/fortune/service pricing matrices");

    // 2. Price parts add up to Total exactly for buy and sell.
    foreach (CatalogItem sample in new[] { ItemCatalog.Torch, ItemCatalog.Ration, ItemCatalog.Coat, ItemCatalog.FlintlockPistol })
    {
        Price buy = TradeCatalog.BuyPrice(sample, 3, sites[0], TradeCatalog.GoodsService);
        Price sell = TradeCatalog.SellPrice(sample, 3, sites[0], TradeCatalog.GoodsService);
        Check.Equal((long)buy.Total, buy.Parts.Sum(p => p.Amount), $"buy price parts sum exactly to Total for {sample.Id} ({buy})");
        Check.Equal((long)sell.Total, sell.Parts.Sum(p => p.Amount), $"sell price parts sum exactly to Total for {sample.Id} ({sell})");
        Check.That(buy.Total > sell.Total, $"buy price ({buy.Total}) strictly exceeds sell price ({sell.Total}) for {sample.Id}");
    }

    // 3. TownServices exposes repeatable "trade" choice on provisioner, butcher, and goods without retiring free allotments.
    TownConditions portDay = new(false, false, true);
    foreach (string svc in shopServices)
    {
        TownServices svcDialogue = new(towns, sites[0]);
        ServiceChoice? tradeChoice = svcDialogue.Offered(svc, "trade", portDay);
        Check.That(tradeChoice is { Action: TownServices.Trade }, $"{svc} offers 'trade' counter choice");
        svcDialogue.Record(svc, tradeChoice!, portDay, new(true, ""));
        Check.Equal("", svcDialogue.Unavailable(svc, tradeChoice!, _ => null), $"{svc} 'trade' choice stays repeatable (never marked spent)");
    }

    // 4. Full live RustyWorlds.Trading + Handling.Dealing + Ownership + Flows + Save/Load proof over real Holdings & ProductStore.
    string tradeDir = Directory.CreateTempSubdirectory("craft-trade-").FullName;
    try
    {
        SaveIdentity id = new(1, 0x13113UL);
        TownSite port = sites[0];
        double nowHours = 8.0d; // Day 1, 08:00 (after 06:00 restock)

        using (EngineTestHost tradeHost = EngineTestHost.Create(new EngineTestHostOptions { Content = files, PersistenceRoot = tradeDir }))
        {
            tradeHost.Call(engine =>
            {
                using ProductStore saves = new(engine);
                Holdings holdings = new(engine, saves, id);
                using WanderingTradeModule trade = new(engine, saves, id, holdings, () => nowHours);
                holdings.Start();
                trade.Start();

                Check.Equal(FrontierCurrency.StartingPurseCopper, trade.PurseCopper, "new expedition starts with starting frontier purse");
                Check.Equal(0, trade.ActiveShopCount, "unopened shops are created lazily (0 active at start)");

                // Exact-change payment: player holds 1 crown (100 copper); buying 1 ration at port provisioner returns exact silver+copper change.
                trade.SetPurseCoins(crowns: 1UL, silvers: 0UL, coppers: 0UL);
                Check.That(trade.TryGetShopInfo(port, TradeCatalog.ProvisionerService, out ShopCounterInfo beforeBuy), "port provisioner opens cleanly");
                ulong tillBefore = beforeBuy.TillCopper;
                int rationsBefore = beforeBuy.Items.First(i => i.Item == ItemCatalog.Ration).Count;
                Price rationPrice = TradeCatalog.BuyPrice(ItemCatalog.Ration, 2, port, TradeCatalog.ProvisionerService);

                TradeOutcome bought = trade.Buy(port, TradeCatalog.ProvisionerService, ItemCatalog.Ration, 2);
                Check.That(bought.Succeeded && bought.Moved == 2, $"buying 2 rations with 1 crown succeeds with change ({bought.Message})");
                Check.Equal(100UL - rationPrice.Total, trade.PurseCopper, "purse reflects exact net deduction after change");
                Check.Equal(0UL, trade.PurseCoins.Crowns, "1 crown coin left the purse");
                Check.That(trade.PurseCoins.Silvers > 0 || trade.PurseCoins.Coppers > 0, "exact silver/copper change came back from the till");
                Check.That(trade.TryGetShopInfo(port, TradeCatalog.ProvisionerService, out ShopCounterInfo afterBuy), "shop readable after buy");
                Check.Equal(tillBefore + rationPrice.Total, afterBuy.TillCopper, "till gained exact purchase price");
                Check.Equal(rationsBefore - 2, afterBuy.Items.First(i => i.Item == ItemCatalog.Ration).Count, "shelf stock dropped by 2");
                Check.Equal(2, holdings.Held().Where(s => s.Item == ItemCatalog.Ration).Sum(s => s.Count), "player pack received 2 rations");

                // Unpaid.NotEnough and Unpaid.NoChange refuse cleanly with zero mutations.
                trade.SetPurseCoins(0UL, 0UL, 1UL);
                ulong tillSnapshot = afterBuy.TillCopper;
                TradeOutcome tooPoor = trade.Buy(port, TradeCatalog.ProvisionerService, ItemCatalog.Ration, 1);
                Check.That(!tooPoor.Succeeded && tooPoor.Message.Contains("need", StringComparison.OrdinalIgnoreCase),
                    $"insufficient coins refused cleanly ({tooPoor.Message})");
                Check.Equal(1UL, trade.PurseCopper, "refused purchase left purse untouched");

                // 1 crown against a till holding only crowns (no silver/copper change) -> Unpaid.NoChange.
                trade.SetPurseCoins(1UL, 0UL, 0UL);
                trade.SetShopTillCoins(port, TradeCatalog.ProvisionerService, 2UL, 0UL, 0UL);
                TradeOutcome noChange = trade.Buy(port, TradeCatalog.ProvisionerService, ItemCatalog.Ration, 1);
                Check.That(!noChange.Succeeded && noChange.Message.Contains("change", StringComparison.OrdinalIgnoreCase),
                    $"exact-change impossibility returns Unpaid.NoChange ({noChange.Message})");
                Check.Equal(100UL, trade.PurseCopper, "no-change refusal left purse untouched");

                // Keeper away refuses via Deal.Asks with zero state mutation.
                trade.SetShopTillCoins(port, TradeCatalog.ProvisionerService, 1UL, 5UL, 10UL);
                TradeOutcome closed = trade.Buy(port, TradeCatalog.ProvisionerService, ItemCatalog.Ration, 1, keeperAtCounter: () => false);
                Check.That(!closed.Succeeded && closed.Message.Contains("Nobody", StringComparison.OrdinalIgnoreCase),
                    $"unattended counter refused via Deal.Asks ({closed.Message})");
                Check.Equal(100UL, trade.PurseCopper, "unattended counter refusal left purse untouched");

                // Empty till refuses selling for coins, while Swap still works!
                trade.SetShopTillCoins(port, TradeCatalog.ProvisionerService, 0UL, 0UL, 0UL);
                TradeOutcome emptyTillSell = trade.Sell(port, TradeCatalog.ProvisionerService, ItemCatalog.Ration, 1);
                Check.That(!emptyTillSell.Succeeded && emptyTillSell.Message.Contains("empty", StringComparison.OrdinalIgnoreCase),
                    $"empty till refuses cash sale ({emptyTillSell.Message})");

                // Give player 2 hides to barter/swap for 1 oil (buy oil > sell 1 hide, player pays small coin difference into empty till).
                holdings.Change(edit => { holdings.Add(edit, ItemCatalog.Hide, 4); return null; });
                trade.SetPurseCoins(0UL, 2UL, 10UL); // 30 copper
                Price buyOil = TradeCatalog.BuyPrice(ItemCatalog.Oil, 1, port, TradeCatalog.ProvisionerService);
                Price offerHide = TradeCatalog.SellPrice(ItemCatalog.Hide, 1, port, TradeCatalog.ProvisionerService);
                Check.That(buyOil.Total >= offerHide.Total, "oil buy price covers 1 hide offer so empty till owes no coin");
                TradeOutcome swapped = trade.Swap(port, TradeCatalog.ProvisionerService, ItemCatalog.Oil, 1, ItemCatalog.Hide, 1);
                Check.That(swapped.Succeeded, $"swap succeeds even when shop till started empty ({swapped.Message})");
                Check.Equal(1, holdings.Held().Where(s => s.Item == ItemCatalog.Oil).Sum(s => s.Count), "player received oil from swap");
                Check.Equal(3, holdings.Held().Where(s => s.Item == ItemCatalog.Hide).Sum(s => s.Count), "player gave 1 hide in swap");

                // Full-pack swap (carry 120/120): buying refuses for carry limit, swapping equal/heavier item for lighter item succeeds atomically!
                // Pack currently holds: Pickaxe(3) + Hammer(2) + 2 Ration(2) + 1 Oil(1) + 3 Hide(3) = 11 carry; fill to 120 with Meat(109).
                int loadNow = (int)holdings.PackLoad;
                int filler = (int)ItemCatalog.CarryLimit - loadNow;
                holdings.Change(edit => { holdings.Add(edit, ItemCatalog.Meat, filler); return null; });
                Check.Equal(ItemCatalog.CarryLimit, holdings.PackLoad, "pack is at exact 120/120 carry limit");

                TradeOutcome fullBuy = trade.Buy(port, TradeCatalog.ProvisionerService, ItemCatalog.Ration, 1);
                Check.That(!fullBuy.Succeeded && fullBuy.Message.Contains("heavy", StringComparison.OrdinalIgnoreCase),
                    $"buying while at 120/120 carry limit refuses cleanly ({fullBuy.Message})");

                // Swap 1 Hide (carry 1) for 1 Ration (carry 1) while at 120/120 carry limit!
                trade.SetShopTillCoins(port, TradeCatalog.ProvisionerService, 1UL, 5UL, 10UL);
                TradeOutcome fullSwap = trade.Swap(port, TradeCatalog.ProvisionerService, ItemCatalog.Ration, 1, ItemCatalog.Hide, 1);
                Check.That(fullSwap.Succeeded, $"full-pack 120/120 swap succeeds in one atomic Deal ({fullSwap.Message})");
                Check.Equal(ItemCatalog.CarryLimit, holdings.PackLoad, "carry load stays at 120/120 after equal-weight swap");

                // Clear meat filler so we have clean room for Ownership & Flows tests.
                holdings.Change(edit => { holdings.Use(edit, ItemCatalog.Meat, filler); return null; });

                // Ownership / Belongs: stealing marks stack "not yours", separates from honest stack, and keeper refuses to buy or swap it!
                TradeOutcome stolen = trade.Steal(port, TradeCatalog.GoodsService, ItemCatalog.Bandage, 2);
                Check.That(stolen.Succeeded, $"stealing bandages from goods counter succeeds ({stolen.Message})");
                Check.That(trade.StolenPackSlotCount() >= 1, "stolen stack is tracked as not yours in Holdings.Marks");
                int stolenSlot = holdings.Held().First(s => s.Item == ItemCatalog.Bandage && trade.IsPackSlotNotYours(s.Slot)).Slot;

                TradeOutcome fenceRefused = trade.Sell(port, TradeCatalog.GoodsService, ItemCatalog.Bandage, 1, sourcePackSlot: stolenSlot);
                Check.That(!fenceRefused.Succeeded && fenceRefused.Message.Contains("not yours", StringComparison.OrdinalIgnoreCase)
                    || fenceRefused.Message.Contains("aren't yours", StringComparison.OrdinalIgnoreCase),
                    $"shop refuses to buy stolen goods ({fenceRefused.Message})");

                TradeOutcome swapStolenRefused = trade.Swap(port, TradeCatalog.GoodsService, ItemCatalog.Torch, 1, ItemCatalog.Bandage, 1, offerPackSlot: stolenSlot);
                Check.That(!swapStolenRefused.Succeeded, $"shop refuses stolen goods in swap ({swapStolenRefused.Message})");

                // Free town road allotment routes through Dealing (AsFarAsItFits = true) and respects reserved hotbar slots.
                holdings.ReservedHotbarSlots = () => new HashSet<int> { 0, 1, 2 };
                int granted = trade.GrantFreeAllotment(ItemCatalog.Torch, 3);
                Check.Equal(3, granted, "free town road allotment grants 3 torches via Deal");
                int torchSlot = holdings.Held().First(s => s.Item == ItemCatalog.Torch).Slot;
                Check.That(torchSlot >= 3, $"free allotment FillOrder respected reserved hotbar slots 0..2 (landed in slot {torchSlot})");

                // Sell a Claw (not in provisioner's base stock) so we verify daily restock keeps player-sold items!
                holdings.Change(edit => { holdings.Add(edit, ItemCatalog.Claw, 2); return null; });
                TradeOutcome soldClaws = trade.Sell(port, TradeCatalog.ProvisionerService, ItemCatalog.Claw, 2);
                Check.That(soldClaws.Succeeded, $"selling 2 claws to provisioner succeeds ({soldClaws.Message})");

                // Drain till to 0 and advance clock past next morning 06:00 (Day 2, 07:00 = 31.0h): Flows restocks base items + min till while preserving sold Claws!
                trade.SetShopTillCoins(port, TradeCatalog.ProvisionerService, 0UL, 0UL, 0UL);
                nowHours = 31.0d;
                trade.SettleFlows(nowHours);
                Check.That(trade.TryGetShopInfo(port, TradeCatalog.ProvisionerService, out ShopCounterInfo restocked), "shop readable after daily restock");
                int targetRations = TradeCatalog.BaseStock(TradeCatalog.ProvisionerService, port.Settlement.Kind, port.Plan.Wealth)
                    .First(line => line.Item == ItemCatalog.Ration).TargetCount;
                Check.Equal(targetRations, restocked.Items.First(i => i.Item == ItemCatalog.Ration).Count, "daily Flow topped rations back up to target stock");
                Check.Equal(2, restocked.Items.First(i => i.Item == ItemCatalog.Claw).Count, "daily Flow preserved player-sold claws on the shelf");
                Check.That(restocked.TillCopper >= TradeCatalog.MinimumDailyTillCopper(port.Settlement.Kind, port.Plan.Wealth, port.Plan.Fortune),
                    $"daily Flow restored minimum till float ({restocked.TillCopper} copper)");

                // Save both Holdings and Trade state cleanly via SaveIfUnsaved (proving mark-only moves dirty Trade, #13113 R13113-1 & R13113-2).
                // 1) Steal a second item (Hat), wear it carrying its ownership mark, and stow 1 stolen bandage on the sled alongside 1 honest bandage!
                TradeOutcome stolenHat = trade.Steal(port, TradeCatalog.GoodsService, ItemCatalog.Hat, 1);
                Check.That(stolenHat.Succeeded, $"stealing waxed field hat succeeds ({stolenHat.Message})");
                int stolenHatSlot = holdings.Held().First(s => s.Item == ItemCatalog.Hat && trade.IsPackSlotNotYours(s.Slot)).Slot;
                RustyWorlds.Containers.Mark hatMark = holdings.Marks.Of(new RustyWorlds.Containers.StackPlace(holdings.Pack.Owner, InventorySlots.Stack(stolenHatSlot)));
                Check.That(!trade.Unsaved, "trade.Unsaved is false right after steal saved cleanly (R13113-1)");

                // Equip stolen hat into Holdings.Worn carrying its mark (mirrors InventoryModule.Equip) -> dirties trade.Unsaved!
                holdings.Change(edit => { holdings.Take(edit, new SlotChange(stolenHatSlot, ItemCatalog.Hat, 1)); return null; });
                holdings.Marks.Set(new RustyWorlds.Containers.StackPlace(holdings.Pack.Owner, InventorySlots.Stack(stolenHatSlot)), RustyWorlds.Containers.Mark.None);
                holdings.Wear(EquipmentSlot.Head, ItemCatalog.Hat);
                holdings.SetWornMark(EquipmentSlot.Head, hatMark);
                Check.That(trade.IsWornSlotNotYours(EquipmentSlot.Head), "equipped stolen hat retains its ownership mark on Holdings.Worn (R13113-2)");
                Check.That(trade.Unsaved, "moving ownership mark to worn gear marks WanderingTradeModule.Unsaved (R13113-1)");

                // Stow 1 of the 2 stolen bandages onto the sled via ContainerEdit.MoveStack alongside 1 honest bandage!
                holdings.Change(edit =>
                {
                    edit.Add(holdings.Sled, ItemCatalog.Bandage.DefinitionId, 1UL, RustyWorlds.Containers.WhenFull.RefuseAll);
                    edit.MoveStack(holdings.Pack, holdings.Sled, InventorySlots.Stack(stolenSlot), 1UL, RustyWorlds.Containers.WhenFull.RefuseAll);
                    return null;
                });
                Check.That(trade.Unsaved, "stowing stolen bandage on sled keeps WanderingTradeModule.Unsaved (R13113-1, R13113-2)");

                // Move remaining stolen bandage to a different empty pack slot and save ONLY via SaveIfUnsaved (NO SaveNow)!
                int movedStolenDest = Enumerable.Range(0, InventorySlots.Count).First(i => !holdings.Held().Any(s => s.Slot == i));
                RustyWorlds.Containers.Mark bandageMark = holdings.Marks.Of(new RustyWorlds.Containers.StackPlace(holdings.Pack.Owner, InventorySlots.Stack(stolenSlot)));
                holdings.Change(edit =>
                {
                    edit.Rearrange(holdings.Pack, InventorySlots.Stack(stolenSlot), InventorySlots.Stack(movedStolenDest), 1UL, swaps: true);
                    return null;
                });
                Check.That(holdings.Marks.Of(new RustyWorlds.Containers.StackPlace(holdings.Pack.Owner, InventorySlots.Stack(movedStolenDest))) == bandageMark,
                    "MoveStack carries bandage mark to movedStolenDest");
                Check.That(holdings.SaveIfUnsaved() && trade.SaveIfUnsaved(),
                    "Holdings.SaveIfUnsaved and WanderingTradeModule.SaveIfUnsaved persist moved pack, worn, and sled marks (R13113-1, R13113-2)");
                Check.That(!trade.Unsaved, "trade.Unsaved clears after SaveIfUnsaved writes updated marks");
            });
        }

        // Reload in a brand-new host/store: purse, moved stolen pack mark, worn gear mark, sled mark, shop stock, till, and flows all survive!
        using (EngineTestHost reloadHost = EngineTestHost.Create(new EngineTestHostOptions { Content = files, PersistenceRoot = tradeDir }))
        {
            reloadHost.Call(engine =>
            {
                using ProductStore saves = new(engine);
                Holdings holdings = new(engine, saves, id);
                using WanderingTradeModule trade = new(engine, saves, id, holdings, () => nowHours);
                holdings.Start();
                trade.Start();

                Check.That(trade.Readout().Contains("restore=restored", StringComparison.OrdinalIgnoreCase), $"trade state restored cleanly ({trade.Readout()})");
                Check.That(trade.StolenPackSlotCount() >= 1, "moved stolen pack slot mark survived SaveIfUnsaved + reload (R13113-1)");
                int stolenSlot = holdings.Held().First(s => s.Item == ItemCatalog.Bandage && trade.IsPackSlotNotYours(s.Slot)).Slot;
                Check.That(!trade.Sell(port, TradeCatalog.GoodsService, ItemCatalog.Bandage, 1, sourcePackSlot: stolenSlot).Succeeded,
                    "reloaded moved stolen bandage remains unsellable (R13113-1)");
                Check.That(trade.IsWornSlotNotYours(EquipmentSlot.Head),
                    "reloaded worn stolen hat retains its ownership mark (R13113-2)");
                Check.Equal(2, holdings.OnSled(ItemCatalog.Bandage), "reloaded sled still holds 1 honest + 1 stolen bandage");
                int unstowed = holdings.Unstow(ItemCatalog.Bandage, 2);
                Check.Equal(2, unstowed, "unstowing both bandages from sled succeeds");
                int stolenAfterUnstow = holdings.Held().Where(s => s.Item == ItemCatalog.Bandage && trade.IsPackSlotNotYours(s.Slot)).Sum(s => s.Count);
                int honestAfterUnstow = holdings.Held().Where(s => s.Item == ItemCatalog.Bandage && !trade.IsPackSlotNotYours(s.Slot)).Sum(s => s.Count);
                Check.Equal(2, stolenAfterUnstow, "sled stolen bandage stayed marked not yours after save/reload/unstow (R13113-2)");
                Check.Equal(1, honestAfterUnstow, "sled honest bandage stayed honest and separate from stolen stack (R13113-2)");
                Check.That(trade.TryGetShopInfo(port, TradeCatalog.ProvisionerService, out ShopCounterInfo reloadedShop), "reloaded shop opens cleanly");
                Check.Equal(2, reloadedShop.Items.First(i => i.Item == ItemCatalog.Claw).Count, "player-sold claws on shelf survived save/reload");
                Check.That(reloadedShop.TillCopper >= TradeCatalog.MinimumDailyTillCopper(port.Settlement.Kind, port.Plan.Wealth, port.Plan.Fortune),
                    "restocked till coins survived save/reload");
            });
        }
    }
    finally
    {
        try { Directory.Delete(tradeDir, recursive: true); } catch { }
    }
});

Check.Section("WanderingTownTalk (TalkView/TalkPage) and WanderingWordsLog (TextLog/WordsPage) preserve topic order, asked marks, rule-9 safety, and incremental speech history (#13195)", () =>
{
    using EngineTestHost host = EngineTestHost.Create(new EngineTestHostOptions { Content = files });
    host.Call(engine =>
    {
        TownSite port = sites[0];
        WorldFrame frame = new();
        using ProductUiPublisher ui = new(engine);
        using TownPresence presence = new(engine, towns, frame, Flat);
        presence.Follow([port], port.Frame.X + 1, port.Frame.Z);

        using TownModule town = new(engine, towns, ui.PublishTown)
        {
            ConditionsNow = site => new(false, false, site.Port),
            HasPortrait = true,
        };
        using WanderingWordsLog wordsLog = new(ui, town);
        WanderingTownTalk townTalk = new(
            town,
            applyService: req => new TownServiceOutcome(true, $"Completed {req.Choice.Key}"),
            conditionsNow: site => new(false, false, site.Port));

        town.Stand(presence, frame);
        PlacedService inn = presence.Services.First(s => s.Service == "inn");
        Vector3 innDoor = frame.ToLocal(inn.Entrance.X, inn.Entrance.Y, inn.Entrance.Z);
        Vector3 innMid = frame.ToLocal((inn.Min.X + inn.Max.X) / 2, inn.Entrance.Y, (inn.Min.Z + inn.Max.Z) / 2);
        Vector3 innOut = Vector3.Normalize((innDoor - innMid) with { Y = 0 });
        Vector3 innKeeper = frame.ToLocal(inn.Keeper!.Value.X, inn.Keeper.Value.Y, inn.Keeper.Value.Z) + new Vector3(0, 1.5f, 0);
        Vector3 innEye = innKeeper + (innOut * 2f) + new Vector3(0, 0.1f, 0);
        town.Aim(innEye, Vector3.Normalize(innKeeper - innEye));
        Check.That(town.Talk() && town.Open, "inn conversation opens for TalkView/WordsPage test (#13195)");

        static int ReadArrayCount(UiValue value, string propertyName)
        {
            ReadOnlySpan<StructuredValueNode> nodes = value.Nodes.Span;
            ReadOnlySpan<byte> utf8 = value.Utf8.Span;
            for (int i = 0; i < nodes.Length; i++)
            {
                StructuredValueNode node = nodes[i];
                if (node.Kind == StructuredValueKind.Array && node.KeyLen > 0)
                {
                    string key = Encoding.UTF8.GetString(utf8.Slice((int)node.KeyOffset, (int)node.KeyLen));
                    if (string.Equals(key, propertyName, StringComparison.Ordinal))
                        return (int)node.ChildCount;
                }
            }
            return -1;
        }

        static ProductInputEvent TalkPayload(object data) => new()
        {
            Kind = InputEventKind.DirectProductPayload,
            ValueKind = InputValueKind.ProductPayload,
            Intent = Encoding.UTF8.GetBytes("worlds.talk"),
            PayloadContract = Encoding.UTF8.GetBytes("worlds.talk.v1"),
            PayloadData = JsonSerializer.SerializeToUtf8Bytes(data),
        };

        static ProductInputEvent WordsPayload(object data) => new()
        {
            Kind = InputEventKind.DirectProductPayload,
            ValueKind = InputValueKind.ProductPayload,
            Intent = Encoding.UTF8.GetBytes("worlds.words"),
            PayloadContract = Encoding.UTF8.GetBytes("worlds.words.v1"),
            PayloadData = JsonSerializer.SerializeToUtf8Bytes(data),
        };

        // 1. TalkPage writes numbered topics in stable order, and WordsLog captures greeting as Speech.
        UiValue initialTalkValue;
        {
            Rusty.Engine.UiValueBuilder b = new();
            uint root = townTalk.Write(b);
            initialTalkValue = b.Build(root);
        }
        Check.That(townTalk.View.IsOpen && townTalk.View.Topics.Count >= 2, "TalkView opens with town topics (#13195)");
        string[] initialOrder = [.. townTalk.View.Topics.Select(t => t.Id)];
        string firstId = townTalk.View.Topics[0].Id;
        string firstWords = townTalk.View.Topics[0].Words;
        Check.Equal(townTalk.View.Topics.Count, ReadArrayCount(initialTalkValue, "topics"), "TalkPage publishes all town topics (#13195)");
        Check.That(Encoding.UTF8.GetString(initialTalkValue.Utf8.Span).Contains(firstWords, StringComparison.Ordinal),
            "TalkPage publishes first topic label (#13195)");
        Check.That(wordsLog.Log.Count >= 1 && wordsLog.Log.Read()[0].Kind == RustyWorlds.Playing.TextKind.Speech,
            "WanderingWordsLog records opening keeper greeting as Speech (#13195)");

        // 2. Rule-9 stale label mismatch is refused without mutating asked state.
        Check.That(townTalk.HandleInput([TalkPayload(new { act = "choose", who = townTalk.View.Who, line = 0, id = firstId, words = "Wrong label" })]),
            "TalkPage handles stale choose request (#13195)");
        Check.That(townTalk.LastSaid.Length > 0 && !townTalk.View.Topics[0].Asked,
            "TalkPage refuses rule-9 mismatch without marking topic asked (#13195)");

        // 3. Valid choose marks topic Asked=true, keeps exact topic order, and appends reply to WordsLog without overwriting greeting.
        Check.That(townTalk.HandleInput([TalkPayload(new { act = "choose", who = townTalk.View.Who, line = 0, id = firstId, words = firstWords })]),
            "TalkPage handles valid topic choice (#13195)");
        Check.That(townTalk.View.Topics.Select(t => t.Id).SequenceEqual(initialOrder),
            "TalkView keeps topic order stable after answering (non-jumping, #13195)");
        Check.That(townTalk.View.Topics[0].Asked, "chosen topic is marked Asked=true (#13195)");
        Check.That(wordsLog.Log.Count >= 2, "WanderingWordsLog preserves greeting AND subsequent reply in order (#13195)");

        // 4. WordsPage incremental delta ack: first Write sends entries; after `have`, next Write sends empty entries array!
        UiValue firstWordsValue;
        {
            Rusty.Engine.UiValueBuilder b = new();
            uint root = wordsLog.Write(b);
            firstWordsValue = b.Build(root);
        }
        Check.That(ReadArrayCount(firstWordsValue, "entries") >= 2, "WordsPage emits speech entries before ack (#13195)");
        Check.That(wordsLog.HandleInput([WordsPayload(new { act = "have", generation = wordsLog.Log.Generation, last = wordsLog.Log.Last, offerSeq = 0 })]),
            "WordsPage accepts have acknowledgement (#13195)");
        UiValue afterAckValue;
        {
            Rusty.Engine.UiValueBuilder b = new();
            uint root = wordsLog.Write(b);
            afterAckValue = b.Build(root);
        }
        Check.Equal(0, ReadArrayCount(afterAckValue, "entries"),
            "WordsPage sends empty entries array after page acknowledges last entry (#13195)");

        // 5. TalkPage act=back closes both TalkView and TownModule cleanly.
        Check.That(townTalk.HandleInput([TalkPayload(new { act = "back" })]), "TalkPage handles act=back (#13195)");
        Check.That(!town.Open && !townTalk.View.IsOpen, "TalkPage act=back closes conversation cleanly (#13195)");

        // 6. Default TalkPage numeric labels stay fixed 1..N (unaffected by hotbar rebinding, #13195 R13195-4).
        static string? ReadFirstString(UiValue value, string propertyName)
        {
            ReadOnlySpan<StructuredValueNode> nodes = value.Nodes.Span;
            ReadOnlySpan<byte> utf8 = value.Utf8.Span;
            for (int i = 0; i < nodes.Length; i++)
            {
                StructuredValueNode node = nodes[i];
                if (node.Kind == StructuredValueKind.String && node.KeyLen > 0)
                {
                    string key = Encoding.UTF8.GetString(utf8.Slice((int)node.KeyOffset, (int)node.KeyLen));
                    if (string.Equals(key, propertyName, StringComparison.Ordinal))
                        return Encoding.UTF8.GetString(utf8.Slice((int)node.TextOffset, (int)node.TextLen));
                }
            }
            return null;
        }
        static double? ReadFirstNumber(UiValue value, string propertyName)
        {
            ReadOnlySpan<StructuredValueNode> nodes = value.Nodes.Span;
            ReadOnlySpan<byte> utf8 = value.Utf8.Span;
            for (int i = 0; i < nodes.Length; i++)
            {
                StructuredValueNode node = nodes[i];
                if (node.Kind == StructuredValueKind.Number && node.KeyLen > 0)
                {
                    string key = Encoding.UTF8.GetString(utf8.Slice((int)node.KeyOffset, (int)node.KeyLen));
                    if (string.Equals(key, propertyName, StringComparison.Ordinal))
                        return node.NumberValue;
                }
            }
            return null;
        }
        Check.Equal("1", ReadFirstString(initialTalkValue, "label"),
            "TalkPage defaults first topic badge to 1 (#13195 R13195-4)");

        // 7. ResetForWorld after a full 64+ entry World 1 batch bumps TextLog.Generation so World 2 greetings & replies never stall (#13195 R13195-2).
        int genBeforeReset = wordsLog.Log.Generation;
        for (int i = 0; i < 70; i++)
            wordsLog.Add(RustyWorlds.Playing.TextKind.Notice, $"World 1 notice {i + 1}");
        UiValue fullBatchValue;
        {
            Rusty.Engine.UiValueBuilder b = new();
            uint root = wordsLog.Write(b);
            fullBatchValue = b.Build(root);
        }
        Check.Equal(64, ReadArrayCount(fullBatchValue, "entries"), "World 1 emits a full 64-entry WordsPage batch (#13195 R13195-2)");
        Check.That(wordsLog.HandleInput([WordsPayload(new { act = "have", generation = genBeforeReset, last = wordsLog.Log.Last, offerSeq = 0 })]),
            "World 1 acknowledges full batch (#13195 R13195-2)");

        wordsLog.ResetForWorld(town);
        Check.That(wordsLog.Log.Generation > genBeforeReset && wordsLog.Log.Count == 0,
            "ResetForWorld increments TextLog.Generation and empties kept entries (#13195 R13195-2)");
        int world2Gen = wordsLog.Log.Generation;

        long world2GreetingNum = wordsLog.Add(RustyWorlds.Playing.TextKind.Speech, "Fresh coast greeting.", speaker: "Mara");
        UiValue world2First;
        {
            Rusty.Engine.UiValueBuilder b = new();
            uint root = wordsLog.Write(b);
            world2First = b.Build(root);
        }
        Check.Equal((double)world2Gen, ReadFirstNumber(world2First, "generation"),
            "World 2 WordsPage emits the bumped TextLog.Generation (#13195 R13195-2)");
        Check.Equal(1, ReadArrayCount(world2First, "entries"),
            "World 2 streams its first greeting immediately (#13195 R13195-2)");
        Check.That(Encoding.UTF8.GetString(world2First.Utf8.Span).Contains("Fresh coast greeting.", StringComparison.Ordinal),
            "World 2 payload contains the new greeting text (#13195 R13195-2)");
        Check.That(wordsLog.HandleInput([WordsPayload(new { act = "have", generation = world2Gen, last = world2GreetingNum, offerSeq = 0 })]),
            "World 2 first greeting is acknowledged on new generation (#13195 R13195-2)");

        wordsLog.Add(RustyWorlds.Playing.TextKind.Speech, "Second world follow-up.", speaker: "Mara");
        UiValue world2Second;
        {
            Rusty.Engine.UiValueBuilder b = new();
            uint root = wordsLog.Write(b);
            world2Second = b.Build(root);
        }
        Check.Equal(1, ReadArrayCount(world2Second, "entries"),
            "World 2 streams subsequent reply cleanly after acknowledging greeting (#13195 R13195-2)");

        // DetachTown (Return to Title) also increments generation cleanly without resetting to 0.
        wordsLog.DetachTown();
        Check.That(wordsLog.Log.Generation > world2Gen && wordsLog.Log.Count == 0,
            "DetachTown increments generation and clears entries on unload (#13195 R13195-2)");
    });
});

Check.Section("Event-driven frontier ask (SilentSignalPost) flows through TownModule, WanderingTownTalk, Holdings.Histories, Knowledge, and QuestsModule (#13247, #13265)", () =>
{
    string tempDir = Directory.CreateTempSubdirectory("craft-towns-quests-").FullName;
    try
    {
    TownSite originPort = sites[0];
    TownSite upriverTown = sites[1];
    double worldSeconds = WorldClock.Start.Seconds;
    SaveIdentity saveId = new(1, 0x13247UL);
    const string OriginAskerHolder = "person:margot-port-lee";

    using (EngineTestHost host = EngineTestHost.Create(new EngineTestHostOptions { Content = files, PersistenceRoot = tempDir }))
    {
    host.Call(engine =>
    {
        using ProductStore store = new(engine);
        using ProductUiPublisher ui = new(engine);
        Holdings holdings = new(engine, store, saveId);
        holdings.Start();
        using WanderingTradeModule trade = new(engine, store, saveId, holdings, () => worldSeconds / (WorldClock.DaySeconds / 24d));
        trade.Start();
        trade.SetPurseCoins(crowns: 2UL, silvers: 0UL, coppers: 0UL);

        using QuestsModule quests = new(engine, store, saveId, holdings, () => worldSeconds, ui)
        {
            Trade = trade,
            ResolveFrontierRoute = () => (originPort.Key, originPort.Name, upriverTown.Key, upriverTown.Name),
            ResolveKeeperName = (_, _) => "Margot Thibodeau",
            ResolveAskerHolder = (_, _) => OriginAskerHolder,
        };
        // Mirror CraftSurviveProduct's production InventoryModule refresh -> synchronous NotifyItemMoved callback loop (#13247 R13247-5).
        string SnapshotPackSlots() => string.Join(";", holdings.Held().Select(s =>
            $"{s.Slot}|{s.Item.Id}|{holdings.FollowedNameOfSlot(s.Slot) ?? s.Item.Name}|{s.Count}"));
        string publishedPackSlots = SnapshotPackSlots();
        int synchronousItemMovedCallbacks = 0;
        quests.OnInventoryMutated = () =>
        {
            string nowSlots = SnapshotPackSlots();
            if (!string.Equals(publishedPackSlots, nowSlots, StringComparison.Ordinal))
            {
                publishedPackSlots = nowSlots;
                synchronousItemMovedCallbacks++;
                quests.NotifyItemMoved();
            }
        };
        quests.Start();

        Check.Equal(0, quests.CheckKinds().Count, "QuestKind.Check passes with zero faults on Wandering's frontier ask");

        WorldFrame frame = new();
        using TownPresence presence = new(engine, towns, frame, Flat);
        using TownModule town = new(engine, towns, ui.PublishTown)
        {
            KeeperName = (site, _) => site.Key == originPort.Key ? "Margot Thibodeau" : "Elias Crowe",
            ExtraTopics = quests.BuildTownTopics,
        };
        town.OnOpened += quests.OnTownTalkOpened;
        town.OnClosed += quests.OnTownTalkClosed;

        WanderingTownTalk talk = new(town, _ => new TownServiceOutcome(true, ""), _ => new TownConditions(false, false, true));

        bool OpenInn(TownSite target)
        {
            presence.Follow([originPort, upriverTown], target.Frame.X + 1, target.Frame.Z);
            town.Stand(presence, frame);
            PlacedService inn = presence.Services.First(s => s.Service == "inn");
            Vector3 innDoor = frame.ToLocal(inn.Entrance.X, inn.Entrance.Y, inn.Entrance.Z);
            Vector3 innMid = frame.ToLocal((inn.Min.X + inn.Max.X) / 2, inn.Entrance.Y, (inn.Min.Z + inn.Max.Z) / 2);
            Vector3 innOut = Vector3.Normalize((innDoor - innMid) with { Y = 0 });
            Vector3 innKeeper = frame.ToLocal(inn.Keeper!.Value.X, inn.Keeper.Value.Y, inn.Keeper.Value.Z) + new Vector3(0, 1.5f, 0);
            Vector3 innEye = innKeeper + (innOut * 2f) + new Vector3(0, 0.1f, 0);
            town.Aim(innEye, Vector3.Normalize(innKeeper - innEye));
            return town.Talk() && town.Open;
        }

        // 0. Wait.Of scoping: talking at the destination town before visiting origin port does NOT trigger WordReachesYou!
        Quest ask = quests.Quests.All.Single();
        Check.That(OpenInn(upriverTown), "opened inn conversation at destination town first");
        Check.That(!ask.Has(SilentSignalPost.WordReachesYou) && ask.Asker is null,
            "Wait.Of keeps word-reaches-you unoffered when talking in another town (#13265)");
        town.Back();

        // 1. Walk up to origin port inn and talk: OnOpened triggers word-reaches-you and native QuestStep.Offers sets Asker/AskedAt!
        Check.That(OpenInn(originPort), "opened inn conversation at origin port");
        Check.That(ask.Has(SilentSignalPost.WordReachesYou), "talking to origin inn keeper triggers word-reaches-you");
        Check.Equal(OriginAskerHolder, ask.Asker, "native QuestStep.Offers names asker in Knowledge terms (#13265)");
        Check.That(ask.AskedAt is double askedAt && Math.Abs(askedAt - worldSeconds) < 1e-6, "native Quest.AskedAt recorded (#13265)");
        Check.Equal(QuestAnswer.None, ask.Answer, "native Quest.Answer starts at None (#13265)");
        Check.That(!ask.IsKnown, "native Quest.IsKnown starts false (#13265)");
        Check.That(town.CurrentChoices.Any(c => c.Key == QuestsModule.TopicAccept)
            && town.CurrentChoices.Any(c => c.Key == QuestsModule.TopicLater)
            && town.CurrentChoices.Any(c => c.Key == QuestsModule.TopicDecline),
            "origin keeper offers accept, think later, and decline topics");
        talk.Sync();
        Check.That(talk.View.Topics.Any(t => t.Id == QuestsModule.TopicAccept),
            "WanderingTownTalk projects dynamic frontier ask topic into TalkView");

        // 2. Native Quests.Answers transition: Later -> Yes -> GivenBack -> Yes!
        worldSeconds += 30d;
        string? laterReply = town.AskTopic(QuestsModule.TopicLater, _ => new(true, ""), _ => new(false, false, true), out string? laterRefusal, out _);
        Check.That(laterReply is not null && laterRefusal is null && ask.IsOpen && !ask.Has(SilentSignalPost.Accepted),
            "choosing Later leaves ask open to accept later");
        Check.Equal(QuestAnswer.Later, ask.Answer, "native Quest.Answer records Later (#13265)");
        Check.That(ask.AnsweredAt is double laterAt && Math.Abs(laterAt - worldSeconds) < 1e-6, "native Quest.AnsweredAt records Later moment (#13265)");
        Check.That(!town.CurrentChoices.Any(c => c.Key == QuestsModule.TopicLater)
            && town.CurrentChoices.Any(c => c.Key == QuestsModule.TopicAccept)
            && town.CurrentChoices.Any(c => c.Key == QuestsModule.TopicDecline),
            "after Later, TopicLater is hidden while TopicAccept and TopicDecline stay available");

        // 3. Accepting gives the named Histories-followed Reckoning House sealed dispatch and records a calm field note.
        worldSeconds += 30d;
        string? acceptReply = town.AskTopic(QuestsModule.TopicAccept, _ => new(true, ""), _ => new(false, false, true), out string? acceptRefusal, out _);
        Check.That(acceptReply is not null && acceptRefusal is null && ask.Has(SilentSignalPost.Accepted),
            "accepting frontier ask advances to Accepted");
        Check.Equal(QuestAnswer.Yes, ask.Answer, "native Quest.Answer records Yes (#13265)");
        Check.That(quests.Quests.Answers(ask, QuestAnswer.No, worldSeconds) is string noAfterYes
            && noAfterYes.Contains("give it back", StringComparison.OrdinalIgnoreCase),
            "native Quests.Answers refuses No after Yes (must give it back first, #13265)");
        string firstDispatchName = quests.AskOf(ask.Name)!.DispatchName;
        Check.That(holdings.CarriesFollowed(firstDispatchName, includeSled: false),
            "accepting places named Histories-followed sealed dispatch into player pack");
        Check.That(quests.JournalNotesSnapshot().Count == 1 && !quests.JournalNotesSnapshot()[0].Settled,
            "Journal records one plain-prose unsettled field note");

        // 3b. Give it back (Yes -> GivenBack) with synchronous inventory refresh callback: answer ends nothing, returns tube cleanly!
        worldSeconds += 30d;
        int movedCallbacksBeforeGiveBack = synchronousItemMovedCallbacks;
        string? gbReply = town.AskTopic(QuestsModule.TopicGiveBack, _ => new(true, ""), _ => new(false, false, true), out string? gbRefusal, out _);
        Check.That(gbReply is not null && gbRefusal is null, "returning dispatch in pack succeeds");
        Check.That(synchronousItemMovedCallbacks > movedCallbacksBeforeGiveBack,
            "returning dispatch invoked production inventory refresh + synchronous NotifyItemMoved callback (#13247 R13247-5)");
        Check.That(ask.IsOpen && ask.End is null && ask.Answer == QuestAnswer.GivenBack,
            "GivenBack keeps ask open with native QuestAnswer.GivenBack (an answer ends nothing, #13265)");
        RustyWorlds.Containers.History? firstHistory = holdings.Histories.Of(firstDispatchName);
        Check.That(!holdings.CarriesFollowed(firstDispatchName)
            && firstHistory is { IsOver: true, Last.What: "returned" }
            && firstHistory.Lines.Count(l => l.IsEnd) == 1,
            "GivenBack ends first dispatch cleanly with exactly one 'returned' history end");
        Check.That(town.CurrentChoices.Any(c => c.Key == QuestsModule.TopicAccept),
            "after GivenBack, origin keeper still offers TopicAccept so traveller can reconsider (#13265)");

        // 3c. Re-accept (GivenBack -> Yes): reissues a fresh followed dispatch while keeping first tube's returned history intact!
        worldSeconds += 30d;
        string? reacceptReply = town.AskTopic(QuestsModule.TopicAccept, _ => new(true, ""), _ => new(false, false, true), out string? reacceptRefusal, out _);
        Check.That(reacceptReply is not null && reacceptRefusal is null && ask.IsOpen && ask.Answer == QuestAnswer.Yes,
            "GivenBack -> Yes succeeds natively on the same open ask (#13265)");
        string dispatchName = quests.AskOf(ask.Name)!.DispatchName;
        Check.That(!string.Equals(dispatchName, firstDispatchName, StringComparison.Ordinal)
            && holdings.CarriesFollowed(dispatchName, includeSled: false),
            $"re-accepting after GivenBack issues a fresh followed dispatch ('{dispatchName}' != '{firstDispatchName}', #13265)");
        Check.That(holdings.Histories.Of(firstDispatchName) is { IsOver: true, Last.What: "returned" },
            "earlier returned dispatch provenance remains intact after reissue");
        town.Back();

        // 4. Ordinary unrelated trade + NotifyItemMoved() must NOT wake dispatch waits (#13265 R13265-1);
        //    selling the actual dispatch does NOT end the ask as dispatch-lost and destination keeper refuses delivery until retrieved!
        long tellsBeforeUnrelatedTrade = quests.ItemMovedTellCount;
        long evalsBeforeUnrelatedTrade = quests.DispatchWaitEvaluationCount;
        Check.That(trade.Buy(originPort, TradeCatalog.ProvisionerService, ItemCatalog.Ration, 1).Succeeded,
            "bought unrelated unfollowed ration at town provisioner counter");
        quests.NotifyItemMoved();
        Check.Equal(tellsBeforeUnrelatedTrade, quests.ItemMovedTellCount,
            "unrelated town trade + parameterless NotifyItemMoved emits zero ItemMoved tells (#13265 R13265-1)");
        Check.Equal(evalsBeforeUnrelatedTrade, quests.DispatchWaitEvaluationCount,
            "unrelated town trade leaves SilentSignalPost dispatch waits asleep (#13265 R13265-1)");

        int dispatchSlot = holdings.Held().Single(s => holdings.FollowedNameOfSlot(s.Slot) == dispatchName).Slot;
        Check.That(trade.Sell(originPort, TradeCatalog.GoodsService, ItemCatalog.MapCase, 1, sourcePackSlot: dispatchSlot).Succeeded,
            "sold dispatch to town goods counter");
        quests.NotifyItemMoved();
        Check.Equal(tellsBeforeUnrelatedTrade + 1, quests.ItemMovedTellCount,
            "selling the actual dispatch triggers one scoped ItemMoved tell via history diff (#13265 R13265-1)");
        Check.That(ask.IsOpen && !ask.Has(SilentSignalPost.DispatchLost),
            "selling dispatch to a shop keeps frontier ask open (not dispatch-lost)");

        Check.That(OpenInn(upriverTown), "opened conversation at upriver destination town");
        OfferedTownChoice blockedDeliver = town.CurrentChoices.Single(c => c.Key == QuestsModule.TopicDeliver);
        Check.That(blockedDeliver.Reason.Contains("not carrying", StringComparison.OrdinalIgnoreCase),
            $"destination keeper explains why dispatch cannot be handed over ({blockedDeliver.Reason})");
        town.Back();

        // 5. Buy dispatch back, deliver at upriver settlement BEFORE deadline, then let almanac-press pass -> ask stays open ("What counts is when it was done")!
        Check.That(trade.Buy(originPort, TradeCatalog.GoodsService, ItemCatalog.MapCase, 1, preferredFollowedName: dispatchName).Succeeded,
            "bought sealed dispatch back from shop");
        Check.That(OpenInn(upriverTown), "reopened destination town inn");
        string? deliverReply = town.AskTopic(QuestsModule.TopicDeliver, _ => new(true, ""), _ => new(false, false, false), out string? deliverRefusal, out _);
        Check.That(deliverReply is not null && deliverRefusal is null && ask.Has(SilentSignalPost.DispatchDelivered),
            "handing over sealed dispatch at destination completes dispatch-delivered");
        Check.That(!holdings.CarriesFollowed(dispatchName) && holdings.Histories.Of(dispatchName) is { IsOver: true, Last.What: "delivered" },
            "followed dispatch history ended cleanly as 'delivered'");
        Check.That(!ask.IsKnown
            && quests.Knowledge.GoesBy(SilentSignalPost.PlayerHolderId, ask.Name, worldSeconds).Goes?.Account.What == SilentSignalPost.WordDeliveredWhat
            && quests.Knowledge.GoesBy(OriginAskerHolder, ask.Name, worldSeconds).Goes is null,
            "after delivery, player knows firsthand in Knowledge while asker does NOT know yet (IsKnown=false, #13265)");
        town.Back();

        // Advance clock past almanac press deadline AFTER on-time delivery: ask must NOT expire as almanac-printed!
        double pastDeadline = quests.AskOf(ask.Name)!.DeadlineSeconds + 600d;
        worldSeconds = pastDeadline;
        quests.SyncClockJump(worldSeconds);
        Check.That(ask.IsOpen && ask.End is null,
            "almanac-press passing after on-time delivery does NOT expire the ask (What counts is when it was done)");

        // 6. Return to origin port and report word home -> Knowledge records How.Told -> native Quest.IsKnown becomes true -> settles with stipend!
        ulong purseBefore = trade.PurseCopper;
        Check.That(OpenInn(originPort), "returned to origin port inn");
        string? reportReply = town.AskTopic(QuestsModule.TopicReport, _ => new(true, ""), _ => new(false, false, true), out string? reportRefusal, out _);
        Check.That(reportReply is not null && reportRefusal is null && ask.End == SilentSignalPost.EndSettled,
            $"reporting word home settles the frontier ask (end={ask.End ?? "open"})");
        Check.That(ask.IsKnown
            && quests.Knowledge.GoesBy(OriginAskerHolder, ask.Name, worldSeconds).Goes is { How: How.Told, From: SilentSignalPost.PlayerHolderId } heard
            && heard.Account.What == SilentSignalPost.WordDeliveredWhat,
            "reporting word home records secondhand knowledge on asker and flips native Quest.IsKnown=true (#13265)");
        Check.Equal(purseBefore + SilentSignalPost.StipendCopper, trade.PurseCopper,
            "settling grants Reckoning House courier stipend");
        Check.That(quests.JournalNotesSnapshot().Single().Settled,
            "Journal field note is marked settled");
        town.Back();

        // 7. Native No branch: turning down leaves ask open (an answer ends nothing), allows reconsidering OR settles as declined at almanac-press!
        holdings.Provenance.ClearHistories();
        quests.Restart();
        Check.That(OpenInn(originPort), "opened inn for native No check (#13265)");
        Quest noAsk = quests.Quests.All.Single();
        string? declineReply = town.AskTopic(QuestsModule.TopicDecline, _ => new(true, ""), _ => new(false, false, true), out string? declineRefusal, out _);
        Check.That(declineReply is not null && declineRefusal is null && noAsk.IsOpen && noAsk.End is null && noAsk.Answer == QuestAnswer.No,
            "declining records native QuestAnswer.No and leaves ask open until almanac-press (#13265)");
        Check.That(town.CurrentChoices.Any(c => c.Key == QuestsModule.TopicAccept)
            && !town.CurrentChoices.Any(c => c.Key == QuestsModule.TopicDecline)
            && !town.CurrentChoices.Any(c => c.Key == QuestsModule.TopicLater),
            "after No, player can still reconsider via TopicAccept before press closes (#13265)");
        town.Back();
        double noDeadline = quests.AskOf(noAsk.Name)!.DeadlineSeconds;
        worldSeconds = noDeadline + 60d;
        quests.SyncClockJump(worldSeconds);
        Check.Equal(SilentSignalPost.EndDeclined, noAsk.End, "declined ask settles cleanly as declined when almanac goes to press (#13265)");
        Check.That(quests.JournalNotesSnapshot().Single().Settled, "declined Journal note settles at almanac-press");

        // 7b. R13247-4: GiveBack availability & retrieval check (sold / sled / chest refused without mutating Quest.Answer=Yes; retrieval enables GivenBack -> almanac-press settles EndGivenBack)!
        holdings.Provenance.ClearHistories();
        quests.Restart();
        publishedPackSlots = SnapshotPackSlots();
        Check.That(OpenInn(originPort), "opened inn for give-back availability & retrieval check (#13247 R13247-4)");
        town.AskTopic(QuestsModule.TopicAccept, _ => new(true, ""), _ => new(false, false, true), out _, out _);
        Quest giveBackAsk = quests.Quests.All.Single();
        string giveBackDispatch = quests.AskOf(giveBackAsk.Name)!.DispatchName;
        Check.That(holdings.CarriesFollowed(giveBackDispatch, includeSled: false), "dispatch received in pack before give-back");

        // Capture the live GiveBack topic delegate while carrying the dispatch so we can also test stale execution after selling!
        TownExtraTopic staleGiveBackTopic = quests.BuildTownTopics(originPort, "inn").Single(t => t.Key == QuestsModule.TopicGiveBack);
        Check.Equal("", staleGiveBackTopic.Reason, "GiveBack topic is available while carrying dispatch in pack");
        town.Back();

        // R13247-4a: Sell dispatch to Goods counter -> origin inn keeper MUST refuse return and leave ask open & Quest.Answer=Yes!
        int gbSlot = holdings.Held().Single(s => holdings.FollowedNameOfSlot(s.Slot) == giveBackDispatch).Slot;
        Check.That(trade.Sell(originPort, TradeCatalog.GoodsService, ItemCatalog.MapCase, 1, sourcePackSlot: gbSlot).Succeeded,
            "sold dispatch before attempting Return at origin inn");
        Check.That(OpenInn(originPort), "reopened origin inn while dispatch is sold on shop counter");
        OfferedTownChoice blockedReturnSold = town.CurrentChoices.Single(c => c.Key == QuestsModule.TopicGiveBack);
        Check.That(blockedReturnSold.Reason.Contains("not carrying", StringComparison.OrdinalIgnoreCase),
            $"origin keeper disables Return while dispatch is sold ({blockedReturnSold.Reason})");
        string? soldReturnReply = town.AskTopic(QuestsModule.TopicGiveBack, _ => new(true, ""), _ => new(false, false, true), out string? soldReturnRefusal, out _);
        Check.That(soldReturnReply is null && !string.IsNullOrEmpty(soldReturnRefusal),
            "AskTopic refuses Return while dispatch is sold");
        Check.That(giveBackAsk.IsOpen && giveBackAsk.End is null && giveBackAsk.Answer == QuestAnswer.Yes,
            "refused Return while sold leaves frontier ask open with native Answer=Yes");
        Check.That(holdings.Histories.Of(giveBackDispatch) is { IsOver: false },
            "refused Return while sold keeps dispatch history alive on the counter");

        // Even invoking a stale captured GiveBack topic directly after selling MUST refuse without mutating native Answer!
        TownExtraTopicOutcome staleOutcome = staleGiveBackTopic.Run();
        Check.That(!staleOutcome.Done && giveBackAsk.IsOpen && giveBackAsk.End is null
            && giveBackAsk.Answer == QuestAnswer.Yes
            && holdings.Histories.Of(giveBackDispatch) is { IsOver: false },
            "stale direct AnswerAsk(GivenBack) while dispatch is sold refuses and leaves ask open & dispatch unended");
        town.Back();

        // R13247-4b: Buy dispatch back and stow on sled -> origin keeper still refuses until brought in pack!
        Check.That(trade.Buy(originPort, TradeCatalog.GoodsService, ItemCatalog.MapCase, 1, preferredFollowedName: giveBackDispatch).Succeeded,
            "bought dispatch back from goods counter");
        int gbSlotAfterBuy = holdings.Held().Single(s => holdings.FollowedNameOfSlot(s.Slot) == giveBackDispatch).Slot;
        Check.Equal(null, holdings.Change(edit =>
            edit.MoveStack(holdings.Pack, holdings.Sled, InventorySlots.Stack(gbSlotAfterBuy), 1UL, RustyWorlds.Containers.WhenFull.RefuseAll).Moved == 1UL ? null : "sled full",
            new RustyWorlds.Containers.Cause(RustyWorlds.Containers.Became.PutIn, holdings.Provenance.PlayerActor)),
            "stowed dispatch onto sled");
        Check.That(OpenInn(originPort), "opened origin inn while dispatch is stowed on sled");
        OfferedTownChoice blockedReturnSled = town.CurrentChoices.Single(c => c.Key == QuestsModule.TopicGiveBack);
        Check.That(blockedReturnSled.Reason.Contains("sled", StringComparison.OrdinalIgnoreCase),
            $"origin keeper explains dispatch is on sled ({blockedReturnSled.Reason})");
        string? sledReturnReply = town.AskTopic(QuestsModule.TopicGiveBack, _ => new(true, ""), _ => new(false, false, true), out string? sledReturnRefusal, out _);
        Check.That(sledReturnReply is null && !string.IsNullOrEmpty(sledReturnRefusal) && giveBackAsk.IsOpen && giveBackAsk.Answer == QuestAnswer.Yes,
            "AskTopic refuses Return while dispatch is stowed on sled and leaves ask open with Answer=Yes");
        town.Back();

        // R13247-4c: Unstow from sled, stash in a world chest -> origin keeper still refuses and leaves ask open!
        Check.Equal(1, holdings.Unstow(ItemCatalog.MapCase, 1), "retrieved dispatch from sled back into pack");
        int gbSlotForChest = holdings.Held().Single(s => holdings.FollowedNameOfSlot(s.Slot) == giveBackDispatch).Slot;
        RustyWorlds.Containers.Container stashChest = new(new Rusty.Engine.Entities.EntityId(0xE_9400UL));
        holdings.Provenance.RegisterContainer(
            "chest:town:r4",
            stashChest,
            "placed chest",
            new RustyWorlds.Actors.Spot(HoldingsProvenance.OverworldPlace, Vector3.Zero),
            FollowedBindingLocation.WorldContainer);
        Check.Equal(null, holdings.Change(edit =>
            edit.MoveStack(holdings.Pack, stashChest, InventorySlots.Stack(gbSlotForChest), 1UL, RustyWorlds.Containers.WhenFull.RefuseAll).Moved == 1UL ? null : "chest full",
            new RustyWorlds.Containers.Cause(RustyWorlds.Containers.Became.PutIn, holdings.Provenance.PlayerActor)),
            "stashed dispatch in placed chest");
        Check.That(OpenInn(originPort), "opened origin inn while dispatch is stashed in chest");
        Check.That(town.CurrentChoices.Single(c => c.Key == QuestsModule.TopicGiveBack).Reason.Contains("not carrying", StringComparison.OrdinalIgnoreCase),
            "origin keeper disables Return while dispatch is stashed in chest");
        string? chestReturnReply = town.AskTopic(QuestsModule.TopicGiveBack, _ => new(true, ""), _ => new(false, false, true), out string? chestReturnRefusal, out _);
        Check.That(chestReturnReply is null && !string.IsNullOrEmpty(chestReturnRefusal) && giveBackAsk.IsOpen
            && giveBackAsk.Answer == QuestAnswer.Yes
            && holdings.Histories.Of(giveBackDispatch) is { IsOver: false },
            "AskTopic refuses Return while stashed in chest, leaving ask open and dispatch intact");
        town.Back();

        // R13247-4d: Retrieve dispatch from chest into pack -> Return succeeds with EXACTLY ONE 'returned' history end and stays open in GivenBack;
        // save right while GivenBack is open, then verify save/reload parity and re-accept/expiry!
        Check.Equal(null, holdings.Change(edit =>
            edit.Move(stashChest, holdings.Pack, ItemCatalog.MapCase.DefinitionId, 1UL, RustyWorlds.Containers.WhenFull.RefuseAll).Moved == 1UL ? null : "pack full",
            new RustyWorlds.Containers.Cause(RustyWorlds.Containers.Became.Taken, holdings.Provenance.PlayerActor)),
            "retrieved dispatch from chest back into pack");
        holdings.Provenance.RetireContainer("chest:town:r4", stashChest);
        Check.That(holdings.CarriesFollowed(giveBackDispatch, includeSled: false), "dispatch carried in pack after retrieval");
        Check.That(OpenInn(originPort), "opened origin inn with dispatch back in pack");
        Check.Equal("", town.CurrentChoices.Single(c => c.Key == QuestsModule.TopicGiveBack).Reason,
            "Return topic is enabled again once dispatch is retrieved into pack");
        publishedPackSlots = SnapshotPackSlots();
        int movedCallbacksBeforeRetrievedReturn = synchronousItemMovedCallbacks;
        string? returnReply = town.AskTopic(QuestsModule.TopicGiveBack, _ => new(true, ""), _ => new(false, false, true), out string? returnRefusal, out _);
        Check.That(returnReply is not null && returnRefusal is null, "Return succeeds after retrieval");
        Check.That(synchronousItemMovedCallbacks > movedCallbacksBeforeRetrievedReturn,
            "retrieved Return invoked production inventory refresh + synchronous NotifyItemMoved callback");
        Check.That(giveBackAsk.IsOpen && giveBackAsk.End is null && giveBackAsk.Answer == QuestAnswer.GivenBack,
            "retrieval + return transitions to native GivenBack without closing ask as dispatch-lost (#13265)");
        var retrievedReturnNote = quests.JournalNotesSnapshot().Single();
        Check.That(!retrievedReturnNote.Settled
            && retrievedReturnNote.Body.Contains("Handed back", StringComparison.Ordinal)
            && !retrievedReturnNote.Body.Contains("before reaching", StringComparison.Ordinal),
            $"retrieval + return records handback journal note ({retrievedReturnNote.Body})");
        RustyWorlds.Containers.History? returnedHistory = holdings.Histories.Of(giveBackDispatch);
        Check.That(!holdings.CarriesFollowed(giveBackDispatch)
            && returnedHistory is { IsOver: true, Last.What: "returned" }
            && returnedHistory.Lines.Count(l => l.IsEnd) == 1
            && returnedHistory.Lines.Count(l => l.What == "returned") == 1,
            "retrieval + return records exactly one 'returned' history end and removes dispatch from pack");
        town.Back();

        Check.Equal(0, quests.Warnings.Count, $"zero quest faults/warnings ({string.Join(" | ", quests.Warnings)})");
        Check.That(holdings.SaveIfUnsaved() && quests.SaveNow(), "saved GivenBack ask and returned dispatch provenance (#13265)");
        return true;
    });
    }

    // 8. Reload GivenBack ask into a brand-new host: native Asker/Answer=GivenBack survive cleanly, pack stays empty of returned tube,
    //    and letting almanac-press pass settles EndGivenBack cleanly!
    using (EngineTestHost reloadHost = EngineTestHost.Create(new EngineTestHostOptions { Content = files, PersistenceRoot = tempDir }))
    {
    reloadHost.Call(engine =>
    {
        using ProductStore store = new(engine);
        using ProductUiPublisher ui = new(engine);
        Holdings holdings = new(engine, store, saveId);
        holdings.Start();
        using QuestsModule quests = new(engine, store, saveId, holdings, () => worldSeconds, ui)
        {
            ResolveFrontierRoute = () => (originPort.Key, originPort.Name, upriverTown.Key, upriverTown.Name),
            ResolveKeeperName = (_, _) => "Margot Thibodeau",
            ResolveAskerHolder = (_, _) => OriginAskerHolder,
        };
        quests.Start();

        Quest restored = quests.Quests.All.Single();
        Check.That(restored.IsOpen && restored.Asker == OriginAskerHolder && restored.Answer == QuestAnswer.GivenBack && restored.AnsweredAt is not null,
            "reloaded GivenBack ask preserves native Asker, Answer, and AnsweredAt (#13265)");
        Check.That(quests.BuildTownTopics(originPort, "inn").Any(t => t.Key == QuestsModule.TopicAccept),
            "reloaded GivenBack ask still offers TopicAccept before almanac-press (#13265)");

        double gbDeadline = quests.AskOf(restored.Name)!.DeadlineSeconds;
        worldSeconds = gbDeadline + 60d;
        quests.SyncClockJump(worldSeconds);
        Check.Equal(SilentSignalPost.EndGivenBack, restored.End,
            "reloaded GivenBack ask settles cleanly as given-back at almanac-press (#13265)");
        Check.That(quests.JournalNotesSnapshot().Single().Settled, "settled Journal note recorded after deadline");
        return true;
    });
    }
    }
    finally
    {
        try { Directory.Delete(tempDir, recursive: true); } catch { }
    }
});

Check.Section("WanderingTradeModule IOwnerRules: owned shop/house goods minded, keepers InTrust via IsOf, public props & paid inn beds unminded (#13273)", () =>
{
    string tempDir = Path.Combine(Path.GetTempPath(), $"rw-towns-owner-rules-{Guid.NewGuid():N}");
    Directory.CreateDirectory(tempDir);
    try
    {
        SaveIdentity saveId = new(Seed: 0x13273UL, GeneratorVersion: 1);
        using EngineTestHost host = EngineTestHost.Create(new EngineTestHostOptions { Content = files, PersistenceRoot = tempDir });
        host.Call(engine =>
        {
            using ProductStore store = new(engine);
            Holdings holdings = new(engine, store, saveId);
            holdings.Start();
            using WanderingTradeModule trade = new(engine, store, saveId, holdings, () => 10d);
            trade.Start();

            using Rusty.Engine.Entities.EntityStore entityStore = new();
            entityStore.Register(Rusty.Engine.Entities.EngineComponentTypes.Transform);
            Rusty.Engine.Entities.Actor playerBody = new(entityStore, entityStore.Create());
            Rusty.Engine.Entities.Actor thingActor = new(entityStore, entityStore.Create());
            RustyWorlds.Actors.ActorId worldPlayer = new(9001UL);
            RustyWorlds.Actors.ActorId keeper = new(9002UL);
            RustyWorlds.Actors.ActorId resident = new(9003UL);
            trade.BindWorldPlayer(worldPlayer);

            const string townKey = "town:Port Lee";
            string shopGroup = WanderingTradeModule.ShopKeyFor(townKey, TradeCatalog.ProvisionerService);
            string houseGroup = WanderingTradeModule.HouseholdGroupFor(townKey, "house-4");
            string innBedGroup = WanderingTradeModule.InnBedGroupFor(townKey);
            string publicGroup = WanderingTradeModule.PublicGroupFor(townKey);

            trade.RegisterGroupMember(keeper, shopGroup);
            trade.BindGroupMembershipResolver((who, group) => who == resident && string.Equals(group, houseGroup, StringComparison.Ordinal));

            RustyWorlds.Handling.Verb takeVerb = new("take", "Takes it.");
            RustyWorlds.Handling.Verb liftVerb = new("lift", "Lifts it.");
            RustyWorlds.Handling.Verb inspectVerb = new("inspect", "Looks inside.");
            RustyWorlds.Handling.Verb openVerb = new("open", "Opens it.");
            RustyWorlds.Handling.Verb putVerb = new("put", "Puts in.");
            RustyWorlds.Handling.Verb giveVerb = new("give", "Gives back.");
            RustyWorlds.Handling.Verb sleepVerb = new("sleep", "Sleeps.");

            RustyWorlds.Handling.Asking Ask(RustyWorlds.Actors.ActorId who, string thingId) =>
                new(who, playerBody, new RustyWorlds.Handling.Usable(
                    thingId,
                    thingActor,
                    new RustyWorlds.Handling.Placed(Vector3.Zero, 0f,
                        new RustyWorlds.Handling.Shape(new RustyWorlds.Handling.Extent(-Vector3.One, Vector3.One)))));

            // 1. Owned shop stall: take is Leave.No (minded), lift/inspect/put/give are Leave.Free; keeper gets Leave.InTrust via IsOf.
            Check.Equal(RustyWorlds.Containers.Leave.No, trade.May(Ask(worldPlayer, "stall:1"), takeVerb, RustyWorlds.Containers.Owner.Of(shopGroup)),
                "taking from owned shop stall is Leave.No (minded)");
            Check.Equal(RustyWorlds.Containers.Leave.Free, trade.May(Ask(worldPlayer, "crate:1"), liftVerb, RustyWorlds.Containers.Owner.Of(shopGroup)),
                "lifting owned loose crate stays Leave.Free (non-theft until CheckCarriedOff)");
            Check.Equal(RustyWorlds.Containers.Leave.Free, trade.May(Ask(worldPlayer, "stall:1"), inspectVerb, RustyWorlds.Containers.Owner.Of(shopGroup)),
                "inspecting owned shop stall stays Leave.Free");
            Check.Equal(RustyWorlds.Containers.Leave.Free, trade.May(Ask(worldPlayer, "stall:1"), putVerb, RustyWorlds.Containers.Owner.Of(shopGroup)),
                "putting goods back into owned shop stall stays Leave.Free");
            Check.Equal(RustyWorlds.Containers.Leave.Free, trade.May(Ask(worldPlayer, "keeper:1"), giveVerb, RustyWorlds.Containers.Owner.Of(shopGroup)),
                "giving goods back to keeper stays Leave.Free");
            Check.That(trade.IsOf(keeper, shopGroup), "keeper belongs to shopGroup via IsOf");
            Check.Equal(RustyWorlds.Containers.Leave.InTrust, trade.May(Ask(keeper, "stall:1"), takeVerb, RustyWorlds.Containers.Owner.Of(shopGroup)),
                "keeper taking from own shop stall gets Leave.InTrust");

            // 2. Private house: inspect/open/take are Leave.No for outsider, Leave.InTrust for household resident via resolver.
            Check.Equal(RustyWorlds.Containers.Leave.No, trade.May(Ask(worldPlayer, "chest:house"), inspectVerb, RustyWorlds.Containers.Owner.Of(houseGroup)),
                "inspecting private house container is Leave.No");
            Check.Equal(RustyWorlds.Containers.Leave.No, trade.May(Ask(worldPlayer, "door:house"), openVerb, RustyWorlds.Containers.Owner.Of(houseGroup)),
                "opening private house door is Leave.No");
            Check.That(trade.IsOf(resident, houseGroup), "resident belongs to houseGroup via membership resolver");
            Check.Equal(RustyWorlds.Containers.Leave.InTrust, trade.May(Ask(resident, "chest:house"), takeVerb, RustyWorlds.Containers.Owner.Of(houseGroup)),
                "resident taking from own household gets Leave.InTrust");

            // 3. Public town props (wells, public boards, town commons) stay unminded (Leave.Free).
            Check.Equal(RustyWorlds.Containers.Leave.Free, trade.May(Ask(worldPlayer, "well:port-lee"), takeVerb, RustyWorlds.Containers.Owner.Of(shopGroup)),
                "town well stays Leave.Free even if tagged with a group");
            Check.Equal(RustyWorlds.Containers.Leave.Free, trade.May(Ask(worldPlayer, "board:port-lee"), inspectVerb, RustyWorlds.Containers.Owner.Of(houseGroup)),
                "public town board stays Leave.Free");
            Check.Equal(RustyWorlds.Containers.Leave.Free, trade.May(Ask(worldPlayer, "bench:square"), takeVerb, RustyWorlds.Containers.Owner.Of(publicGroup)),
                "public town group stays Leave.Free");

            // 4. Paid inn bed toggles from Leave.No (unpaid) to Leave.Free (paid) and back on revoke.
            Check.Equal(RustyWorlds.Containers.Leave.No, trade.May(Ask(worldPlayer, "bed:inn-1"), sleepVerb, RustyWorlds.Containers.Owner.Of(innBedGroup)),
                "unpaid inn bed is Leave.No");
            trade.RecordPaidInnAccess(townKey, worldPlayer);
            Check.That(trade.HasPaidInnAccess(townKey, worldPlayer), "paid inn access recorded");
            Check.Equal(RustyWorlds.Containers.Leave.Free, trade.May(Ask(worldPlayer, "bed:inn-1"), sleepVerb, RustyWorlds.Containers.Owner.Of(innBedGroup)),
                "paid inn bed becomes Leave.Free");
            trade.RevokePaidInnAccess(townKey, worldPlayer);
            Check.Equal(RustyWorlds.Containers.Leave.No, trade.May(Ask(worldPlayer, "bed:inn-1"), sleepVerb, RustyWorlds.Containers.Owner.Of(innBedGroup)),
                "revoked inn bed returns to Leave.No");

            // 5. Steal wording helper via IOwnerRules.Say.
            string stealLine = trade.Say(takeVerb, "Take everything", "the provisioner's", minded: true);
            Check.That(stealLine.StartsWith("Steal", StringComparison.Ordinal) && stealLine.Contains("the provisioner's", StringComparison.Ordinal),
                $"minded take renders Steal wording (got '{stealLine}')");
            return true;
        });
    }
    finally
    {
        try { Directory.Delete(tempDir, recursive: true); } catch { }
    }
});

Check.Section("Living-world OpeningHours, DayOverrides, and shop closed vs open access (#13422)", () =>
{
    // 1. Daytime shops (07:30-18:00) and inns (10:30-23:30) on WorldClock.DaySeconds.
    double AtHour(long day, double hour) => (day + (hour / 24.0)) * WorldClock.DaySeconds;

    Check.That(!TownOpeningHours.IsServiceOpen(TownOpeningHours.ProvisionerService, AtHour(2, 6.0), null, out _, out _),
        "provisioner is closed at 06:00 (#13422)");
    Check.Equal("Closed — opens at 07:30.", TownOpeningHours.DescribeClosed(TownOpeningHours.ProvisionerService, AtHour(2, 6.0)),
        "closed shop formats next opening time via OpeningHours.FormatTime (#13422)");
    Check.That(TownOpeningHours.IsServiceOpen(TownOpeningHours.ProvisionerService, AtHour(2, 7.5), null, out _, out _),
        "provisioner opens at 07:30 (#13422)");
    Check.That(TownOpeningHours.IsServiceOpen(TownOpeningHours.ProvisionerService, AtHour(2, 17.9), null, out _, out _),
        "provisioner remains open before 18:00 (#13422)");
    Check.That(!TownOpeningHours.IsServiceOpen(TownOpeningHours.ProvisionerService, AtHour(2, 18.0), null, out _, out _),
        "provisioner closes at 18:00 (#13422)");

    Check.That(!TownOpeningHours.IsServiceOpen(TownOpeningHours.InnService, AtHour(2, 9.0), null, out _, out _),
        "inn is closed at 09:00 (#13422)");
    Check.That(TownOpeningHours.IsServiceOpen(TownOpeningHours.InnService, AtHour(2, 22.0), null, out _, out _),
        "inn is open at 22:00 (#13422)");
    Check.Equal("Closed — opens at 10:30.", TownOpeningHours.DescribeClosed(TownOpeningHours.InnService, AtHour(2, 9.0)),
        "closed inn reports 10:30 opening (#13422)");

    // 2. Composable DayOverrides: holiday all-day closure, intraday curfew, and overnight tavern wrap-around!
    DayOverrides overrides = new(
        new DayOverride(
            "harvest-holiday",
            hoursFor: (service, _, day) => day == 5 && service == TownOpeningHours.ProvisionerService
                ? new HoursOverride(OpeningHours.Closed(WorldClock.DaySeconds), "Closed for Harvest Day.")
                : null),
        new DayOverride(
            "festival-tavern",
            hoursFor: (service, _, day) => day is 5 or 6 && service == TownOpeningHours.InnService
                ? new HoursOverride(TownOpeningHours.FromMinutes(18 * 60, 2 * 60))
                : null));

    Check.Equal("Closed for Harvest Day.", TownOpeningHours.DescribeClosed(TownOpeningHours.ProvisionerService, AtHour(5, 11.0), overrides),
        "DayOverride holiday closes shop all day with custom reason (#13422)");
    Check.That(TownOpeningHours.IsServiceOpen(TownOpeningHours.InnService, AtHour(5, 23.5), overrides, out OpeningHours nightInn, out _)
        && nightInn.WrapsOvernight
        && TownOpeningHours.IsServiceOpen(TownOpeningHours.InnService, AtHour(6, 1.5), overrides, out _, out _)
        && !TownOpeningHours.IsServiceOpen(TownOpeningHours.InnService, AtHour(6, 2.0), overrides, out _, out _),
        "overnight OpeningHours override stays open across midnight 18:00..02:00 and closes at 02:00 (#13422)");

    // 3. TownModule & WanderingTradeModule surface OpeningHours closure messages vs open-hours absence!
    TownSite portSite = TownSite.For(Seated("Port Lee", SettlementKind.Port, -183_800, 133_400, 0), towns, Flat)!;
    string tempDir = Path.Combine(Path.GetTempPath(), $"rw-town-hours-{Guid.NewGuid():N}");
    Directory.CreateDirectory(tempDir);
    try
    {
        using EngineTestHost host = EngineTestHost.Create(new EngineTestHostOptions { Content = files, PersistenceRoot = tempDir });
        host.Call(engine =>
        {
            using ProductStore store = new(engine);
            SaveIdentity id = new(1, 0x13422UL);
            Holdings holdings = new(engine, store, id);
            holdings.Start();
            double clockHours = 6.0;
            using WanderingTradeModule trade = new(engine, store, id, holdings, () => clockHours);
            trade.Start();

            double atClosed = AtHour(2, 6.0);
            TradeOutcome closedBuy = trade.Buy(
                portSite,
                TradeCatalog.ProvisionerService,
                ItemCatalog.Ration,
                1,
                keeperAtCounter: () => false,
                closedReason: () => TownOpeningHours.DescribeClosed(TownOpeningHours.ProvisionerService, atClosed));
            Check.That(!closedBuy.Succeeded && closedBuy.Message == "Closed — opens at 07:30.",
                $"Buy refused during closed hours surfaces OpeningHours message (got '{closedBuy.Message}', #13422)");

            // Attended-but-closed counter (e.g., +10m keeper shift jitter at 18:05 after 18:00 close, #13422 R13422-1):
            // Buy, Sell, and Swap must all refuse with the OpeningHours reason even when keeperAtCounter returns true!
            trade.SetPurseCoins(crowns: 5UL, silvers: 0UL, coppers: 0UL);
            holdings.Change(edit => { holdings.Add(edit, ItemCatalog.Ration, 2); return null; });
            double atAttendedClosed = AtHour(2, 18.0 + (5.0 / 60.0));
            Func<string?> attendedClosedReason = () => TownOpeningHours.DescribeClosed(TownOpeningHours.ProvisionerService, atAttendedClosed);
            TradeOutcome attendedClosedBuy = trade.Buy(
                portSite,
                TradeCatalog.ProvisionerService,
                ItemCatalog.Ration,
                1,
                keeperAtCounter: () => true,
                closedReason: attendedClosedReason);
            Check.That(!attendedClosedBuy.Succeeded && attendedClosedBuy.Message == "Closed — opens at 07:30.",
                $"Buy refused at attended-but-closed counter at 18:05 (got '{attendedClosedBuy.Message}', #13422 R13422-1)");

            TradeOutcome attendedClosedSell = trade.Sell(
                portSite,
                TradeCatalog.ProvisionerService,
                ItemCatalog.Ration,
                1,
                keeperAtCounter: () => true,
                closedReason: attendedClosedReason);
            Check.That(!attendedClosedSell.Succeeded && attendedClosedSell.Message == "Closed — opens at 07:30.",
                $"Sell refused at attended-but-closed counter at 18:05 (got '{attendedClosedSell.Message}', #13422 R13422-1)");

            TradeOutcome attendedClosedSwap = trade.Swap(
                portSite,
                TradeCatalog.ProvisionerService,
                ItemCatalog.Ration,
                1,
                ItemCatalog.Ration,
                1,
                keeperAtCounter: () => true,
                closedReason: attendedClosedReason);
            Check.That(!attendedClosedSwap.Succeeded && attendedClosedSwap.Message == "Closed — opens at 07:30.",
                $"Swap refused at attended-but-closed counter at 18:05 (got '{attendedClosedSwap.Message}', #13422 R13422-1)");

            // Ongoing trade closing transition inside Deal.Asks: pre-check sees open, Deal.Asks sees 18:05 closed -> refuses atomically!
            int closedChecks = 0;
            TradeOutcome midDealCloseBuy = trade.Buy(
                portSite,
                TradeCatalog.ProvisionerService,
                ItemCatalog.Ration,
                1,
                keeperAtCounter: () => true,
                closedReason: () => ++closedChecks == 1
                    ? null
                    : TownOpeningHours.DescribeClosed(TownOpeningHours.ProvisionerService, atAttendedClosed));
            Check.That(!midDealCloseBuy.Succeeded && midDealCloseBuy.Message == "Closed — opens at 07:30." && closedChecks >= 2,
                $"Ongoing Buy Deal.Asks refuses if shop closes mid-transaction while keeper still present (got '{midDealCloseBuy.Message}', checks={closedChecks}, #13422 R13422-1)");

            double atOpen = AtHour(2, 11.0);
            TradeOutcome absentBuy = trade.Buy(
                portSite,
                TradeCatalog.ProvisionerService,
                ItemCatalog.Ration,
                1,
                keeperAtCounter: () => false,
                closedReason: () => TownOpeningHours.DescribeClosed(TownOpeningHours.ProvisionerService, atOpen));
            Check.That(!absentBuy.Succeeded && absentBuy.Message == "Nobody is at the counter just now.",
                $"Buy refused during open hours with absent keeper keeps absent message (got '{absentBuy.Message}', #13422)");

            TradeOutcome holidayBuy = trade.Buy(
                portSite,
                TradeCatalog.ProvisionerService,
                ItemCatalog.Ration,
                1,
                keeperAtCounter: () => true,
                closedReason: () => TownOpeningHours.DescribeClosed(TownOpeningHours.ProvisionerService, AtHour(5, 11.0), overrides));
            Check.That(!holidayBuy.Succeeded && holidayBuy.Message == "Closed for Harvest Day.",
                $"Buy refused under Harvest Day override even while attended surfaces override message (got '{holidayBuy.Message}', #13422 R13422-1)");

            // TownModule: attended-but-closed counter is excluded from interaction candidates, cannot be Selected/Used,
            // AND an already-open conversation closes & refuses on live closing transition (17:59 -> 18:05, #13422 R13422-1)!
            WorldFrame frame = new();
            frame.Commit((long)portSite.Frame.X, (long)PadHeight, (long)portSite.Frame.Z);
            using TownPresence presence = new(engine, towns, frame, Flat);
            presence.Follow([portSite], portSite.Frame.X, portSite.Frame.Z);
            double moduleClockSeconds = AtHour(2, 18.0 + (5.0 / 60.0));
            bool moduleUseOverrides = false;
            using TownModule module = new(engine, towns, _ => { })
            {
                IsServiceAttended = (_, _) => true,
                ServiceClosedReason = (_, svc) => TownOpeningHours.DescribeClosed(svc, moduleClockSeconds, moduleUseOverrides ? overrides : null),
            };
            module.Stand(presence, frame);
            PlacedService prov = presence.Services.First(s => s.Service == TradeCatalog.ProvisionerService);
            (double px, double py, double pz) = prov.Keeper ?? prov.Entrance;
            Vector3 keeperLocal = frame.ToLocal(px, py, pz) + (Vector3.UnitY * 1.5f);
            module.Aim(keeperLocal + new Vector3(0f, 0f, 1.5f), -Vector3.UnitZ);

            Check.That(module.ReadInteraction().Candidates.Span.ToArray().All(c => c.Target.Id != prov.Id),
                "TownModule.ReadInteraction omits attended-but-closed provisioner at 18:05 (#13422 R13422-1)");
            Check.That(!module.Select(TradeCatalog.ProvisionerService),
                "TownModule.Select refuses attended-but-closed provisioner at 18:05 (#13422 R13422-1)");
            InteractionActionResult closedTalk = module.UseInteraction(new InteractionTarget(prov.Id, 1));
            Check.That(!closedTalk.Performed && closedTalk.Message == "Closed — opens at 07:30.",
                $"TownModule.UseInteraction refuses attended-but-closed counter at 18:05 (got '{closedTalk.Message}', #13422 R13422-1)");

            // Live closing transition in TownModule: open at 17:59, then advance clock to 18:05 while keeper still attending!
            moduleClockSeconds = AtHour(2, 17.0 + (59.0 / 60.0));
            InteractionActionResult openedBeforeClose = module.UseInteraction(new InteractionTarget(prov.Id, 1));
            Check.That(openedBeforeClose.Performed && module.Open,
                "TownModule.UseInteraction opens attended provisioner at 17:59 (#13422 R13422-1)");
            moduleClockSeconds = AtHour(2, 18.0 + (5.0 / 60.0));
            string? afterCloseReply = module.AskTopic(
                "trade",
                _ => new TownServiceOutcome(true, "opened"),
                _ => new TownConditions(false, false, true),
                out string? afterCloseRefusal,
                out bool afterCloseEnded);
            Check.That(afterCloseReply is null && afterCloseEnded && !module.Open && afterCloseRefusal == "Closed — opens at 07:30.",
                $"TownModule.AskTopic closes & refuses ongoing conversation after 18:00 closing transition (refusal='{afterCloseRefusal}', ended={afterCloseEnded}, open={module.Open}, #13422 R13422-1)");

            // Verify Choose also refuses & closes on live closing transition!
            moduleClockSeconds = AtHour(2, 17.0 + (59.0 / 60.0));
            Check.That(module.UseInteraction(new InteractionTarget(prov.Id, 1)).Performed && module.Open,
                "TownModule re-opens at 17:59 for Choose closing-transition check (#13422 R13422-1)");
            ulong openVisit = module.Visit;
            moduleClockSeconds = AtHour(2, 18.0 + (5.0 / 60.0));
            TownServiceRequest? closedChoose = module.Choose(TradeCatalog.ProvisionerService, "trade", openVisit);
            Check.That(closedChoose is null && !module.Open,
                "TownModule.Choose refuses & closes ongoing conversation after 18:00 closing transition (#13422 R13422-1)");

            // DayOverride holiday also refuses attended counter with override message!
            moduleUseOverrides = true;
            moduleClockSeconds = AtHour(5, 11.0);
            InteractionActionResult holidayTalk = module.UseInteraction(new InteractionTarget(prov.Id, 1));
            Check.That(!holidayTalk.Performed && holidayTalk.Message == "Closed for Harvest Day.",
                $"TownModule.UseInteraction reports Harvest Day override closure even while attended (got '{holidayTalk.Message}', #13422 R13422-1)");
        });
    }
    finally
    {
        try { Directory.Delete(tempDir, recursive: true); } catch { }
    }
});

Check.Section("TownWorkplaces + WorkplaceMatcher bind residents onto real Wandering settlement Buildings (#13442)", () =>
{
    // Build a minimal valid WardrobeCatalog covering Wandering's core town trades to test TownWorkplaces.BuildBuildings + WorkplaceMatcher directly in the Towns lane.
    Dictionary<string, FrameSpec> frames = new(StringComparer.Ordinal)
    {
        ["m"] = new(1.74f, [new("average", "Average")], 161, 189, AllowsBeard: true),
    };
    Dictionary<string, FaceSpec> faces = new(StringComparer.Ordinal)
    {
        ["m_face"] = new("m", "#d8b094", ["short"], ["brown"]),
    };
    Dictionary<string, CutSpec> cuts = new(StringComparer.Ordinal)
    {
        ["coat"] = new("m", "Coat", "m_face"),
    };
    Dictionary<string, DressSetSpec> sets = new(StringComparer.Ordinal)
    {
        ["english"] = new("english", "English", "english", new Dictionary<string, RoleRecipe>(StringComparer.Ordinal)
        {
            ["worker"] = new("Worker", ["coat"], ["none"], ["slate"]),
        }),
    };
    Dictionary<string, string[]> singleSlot = new(StringComparer.Ordinal) { ["m"] = ["worker"] };
    TradeRecipe MakeTrade(string key) => new(
        Key: key,
        Label: key,
        Guard: false,
        RoleSlotsByFrame: singleSlot,
        WorkplaceGood: TownWorkplaces.GoodKeyForRole(key),
        PreferredBuildingKinds: TownWorkplaces.PreferredBuildingKindsForRole(key),
        NeedsWorkplace: TownWorkplaces.GoodKeyForRole(key) is not null);

    Dictionary<string, TradeRecipe> trades = new(StringComparer.Ordinal)
    {
        ["innkeeper"] = MakeTrade("innkeeper"),
        ["provisioner"] = MakeTrade("provisioner"),
        ["butcher"] = MakeTrade("butcher"),
        ["dry-goods-keeper"] = MakeTrade("dry-goods-keeper"),
        ["millwright"] = MakeTrade("millwright"),
        ["dockhand"] = MakeTrade("dockhand"),
        ["trader"] = MakeTrade("trader"),
        ["reckoner"] = MakeTrade("reckoner"),
        ["townsfolk"] = MakeTrade("townsfolk"),
    };
    NamePoolSpec names = new(["Hollis", "Bram", "Caleb", "Gideon", "Hugh", "Silas"], ["Mara", "Clara", "Ruth"], ["Alder", "Barrow", "Caldwell", "Dunn", "Fletcher", "Garrett"]);
    WardrobeCatalog catalog = new(
        Frames: frames,
        Faces: faces,
        Cuts: cuts,
        Hats: new Dictionary<string, HatSpec>(StringComparer.Ordinal),
        Inks: new Dictionary<string, string>(StringComparer.Ordinal) { ["brown"] = "#5a3d2b" },
        Colours: new Dictionary<string, string[]>(StringComparer.Ordinal) { ["slate"] = ["#3a4652", "#5a6775", "#1f262e"] },
        Eyes: ["hazel"],
        BodyWeights: new Dictionary<string, int>(StringComparer.Ordinal) { ["average"] = 10 },
        Grooming: new Dictionary<string, int>(StringComparer.Ordinal) { ["none"] = 10 },
        Sets: sets,
        Trades: trades,
        Names: new Dictionary<string, NamePoolSpec>(StringComparer.Ordinal) { ["default"] = names, ["english"] = names });

    // 1. Port Lee: inn, provisioner, butcher, dry-goods, reckoning-house, and quay all bind with zero unplaced workers.
    TownSite portSite = TownSite.For(Seated("Port Lee", SettlementKind.Port, -183_800, 133_400, 0), towns, Flat)!;
    IReadOnlyList<WorldsBuilding> portBuildings = TownWorkplaces.BuildBuildings(portSite.Plan, towns);
    Check.That(portBuildings.Count >= 6, $"Port Lee produces workplace Buildings (got {portBuildings.Count})");

    PlacePeopleSpec portSpec = new("port-lee", 19UL, "english", Named:
    [
        new PlaceResidentSpec("p-inn", "innkeeper", HomeKind: "service.inn"),
        new PlaceResidentSpec("p-prov", "provisioner", HomeKind: "shop.provisioner"),
        new PlaceResidentSpec("p-butcher", "butcher", HomeKind: "shop.butcher"),
        new PlaceResidentSpec("p-goods", "dry-goods-keeper", HomeKind: "shop.goods"),
        new PlaceResidentSpec("p-dock", "dockhand"),
        new PlaceResidentSpec("p-reck", "reckoner", HomeKind: "office.reckoning-house"),
        new PlaceResidentSpec("p-folk", "townsfolk"),
    ]);
    IReadOnlyList<DrawnPerson> portCrew = PlacePeopleGenerator.Generate(catalog, portSpec);
    WorkplaceReport portReport = TownWorkplaces.Match(portCrew, catalog, portBuildings);
    Check.That(portReport.AllPlaced && portReport.Assigned.Count == 6 && portReport.Unplaced.Count == 0,
        $"Port Lee places all 6 specialists cleanly (assigned={portReport.Assigned.Count}, unplaced={string.Join("; ", portReport.Unplaced.Select(u => u.Reason))})");
    Check.Equal("service.inn", portReport.Assigned.Single(a => a.PersonId == "p-inn").BuildingKind, "innkeeper bound to service.inn");
    Check.Equal("block.quay", portReport.Assigned.Single(a => a.PersonId == "p-dock").BuildingKind, "dockhand bound to block.quay");
    Check.Equal("office.reckoning-house", portReport.Assigned.Single(a => a.PersonId == "p-reck").BuildingKind, "reckoner bound to office.reckoning-house");

    // 2. River town with wheel water binds millwright to mill; inland trading post binds trader and explicitly reports missing millwright as Unplaced.
    Settlement riverTown = Seated("Alder Reach", SettlementKind.Town, -109_078, 138_607, 1) with { Farmed = true };
    TownSite riverSite = TownSite.For(riverTown, towns, Flat)!;
    IReadOnlyList<WorldsBuilding> riverBuildings = TownWorkplaces.BuildBuildings(riverSite.Plan, towns);
    IReadOnlyList<DrawnPerson> millCrew = PlacePeopleGenerator.Generate(catalog, new PlacePeopleSpec("alder-reach", 19UL, "english",
        Named: [new PlaceResidentSpec("r-mill", "millwright")]));
    WorkplaceReport riverReport = TownWorkplaces.Match(millCrew, catalog, riverBuildings);
    Check.That(riverReport.AllPlaced && riverReport.Assigned.Single().BuildingKind == "mill",
        "river town with mill places millwright cleanly");

    Settlement tradingPost = new("Cairn Post", SettlementKind.TradingPost, 45_000, -15_000, 0, SettlementReason.Mouth, 1)
    {
        Walked = true,
        Ground = TownGround.Stood(SettlementKind.TradingPost, "trading-post:Cairn Post", 45_000, -15_000, 1, 0, PadHeight) with { Inland = true, WheelWater = 0 },
    };
    TownSite postSite = TownSite.For(tradingPost, towns, Flat)!;
    IReadOnlyList<WorldsBuilding> postBuildings = TownWorkplaces.BuildBuildings(postSite.Plan, towns);
    IReadOnlyList<DrawnPerson> postCrew = PlacePeopleGenerator.Generate(catalog, new PlacePeopleSpec("cairn-post", 19UL, "english",
        Named: [new PlaceResidentSpec("t-trader", "trader", HomeKind: "shop.trading-house"), new PlaceResidentSpec("t-mill", "millwright")]));
    WorkplaceReport postReport = TownWorkplaces.Match(postCrew, catalog, postBuildings);
    Check.That(!postReport.AllPlaced
        && postReport.Assigned.Single().PersonId == "t-trader"
        && postReport.Assigned.Single().BuildingKind == "shop.trading-house"
        && postReport.Unplaced.Single().PersonId == "t-mill",
        "inland trading post places trader in shop.trading-house and explicitly reports unplaced millwright");

    // 3. BuildWorkplaceCatalog + WorkplaceMatcher preference & multi-quay load balancing over real FromCells settlements (#13442 R13442-2).
    WardrobeCatalog tradeCatalog = TownWorkplaces.BuildWorkplaceCatalog(new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["butcher"] = "Butcher",
        ["carpenter"] = "Carpenter",
        ["dockhand"] = "Dockhand",
    });
    Settlement prefSettlement = Seated("Matcher Crossing", SettlementKind.Village, -81_000, 52_000, 0);
    TownPlan prefPlan = TownPlanner.FromCells(prefSettlement, towns, "test-matcher-pref", 4, 1,
        [new PlanCell("market-square", 0, false), new PlanCell("village-market", 0, false), new PlanCell("village-yard", 0, false), new PlanCell("civic-hall", 0, false)],
        BlockSide.South)!;
    IReadOnlyList<WorldsBuilding> prefBuildings = TownWorkplaces.BuildBuildings(prefPlan, towns);
    DrawnPerson MakeWorker(string id, string trade) => new(
        id, id, trade, null, "english", "english", "english", null, "m_med_nrw", AdultAge.Adult, MeansBand.Modest,
        "", "", "", "", "", 170, 1.70f, "", "", "none", "none", "house.cottage", null, null, false, false);
    WorkplaceReport prefReport = TownWorkplaces.Match(
        [MakeWorker("w-butcher", "butcher"), MakeWorker("w-carp", "carpenter")],
        tradeCatalog,
        prefBuildings);
    Check.That(prefReport.AllPlaced
        && prefReport.Assigned.Single(a => a.PersonId == "w-butcher").BuildingKind == "shop.butcher"
        && prefReport.Assigned.Single(a => a.PersonId == "w-carp").BuildingKind == "workshop",
        "TownWorkplaces.BuildWorkplaceCatalog + WorkplaceMatcher prefers shop.butcher over earlier stall.butcher and workshop over earlier block.yard");

    IReadOnlyList<WorldsBuilding> portQuays = [.. portBuildings.Where(b => b.Kind == "block.quay")];
    Check.That(portQuays.Count >= 2, $"Port Lee exposes multiple quay workplaces ({portQuays.Count})");
    WorkplaceReport quayReport = TownWorkplaces.Match(
        [MakeWorker("d-1", "dockhand"), MakeWorker("d-2", "dockhand")],
        tradeCatalog,
        portBuildings);
    Check.Equal(2, quayReport.Assigned.Select(a => a.BuildingNumber).Distinct().Count(),
        "WorkplaceMatcher load-balances two dockhands across distinct Port Lee quays");
});

return Check.Finish("towns");

// Whether a triangle meets a box, by the separating axes: the box's three, the triangle's normal and the nine edge crosses.
static bool TriangleMeetsBox(Vector3 a, Vector3 b, Vector3 c, Vector3 low, Vector3 high)
{
    Vector3 centre = (low + high) / 2, half = (high - low) / 2;
    Vector3[] corners = [a - centre, b - centre, c - centre];
    Vector3[] edges = [corners[1] - corners[0], corners[2] - corners[1], corners[0] - corners[2]];
    List<Vector3> axes = [Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ, Vector3.Cross(edges[0], edges[1])];
    foreach (Vector3 edge in edges)
        foreach (Vector3 unit in new[] { Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ })
            axes.Add(Vector3.Cross(edge, unit));
    foreach (Vector3 axis in axes)
    {
        if (axis.LengthSquared() < 1e-12f) continue;
        float p0 = Vector3.Dot(corners[0], axis), p1 = Vector3.Dot(corners[1], axis), p2 = Vector3.Dot(corners[2], axis);
        float reach = half.X * MathF.Abs(axis.X) + half.Y * MathF.Abs(axis.Y) + half.Z * MathF.Abs(axis.Z);
        if (MathF.Min(p0, MathF.Min(p1, p2)) > reach || MathF.Max(p0, MathF.Max(p1, p2)) < -reach) return false;
    }

    return true;
}

static string[] ImageUris(ReadOnlySpan<byte> glb)
{
    int length = BitConverter.ToInt32(glb[12..16]);
    using JsonDocument document = JsonDocument.Parse(glb.Slice(20, length).ToArray());
    return document.RootElement.TryGetProperty("images", out JsonElement images)
        ? [.. images.EnumerateArray().Select(image => image.GetProperty("uri").GetString()!)]
        : [];
}
