using System.Numerics;
using System.Text.Json;
using CraftSurvive.Game.Modules.WorldGen;
using Rusty.Engine;

namespace CraftSurvive.Game.Modules.Towns;

/// <summary>One cell of a town plan (#11403): a block of the library, turned and flipped (<see cref="TownBlock.Turned"/>).</summary>
internal readonly record struct PlanCell(string Block, int Turn, bool Flip)
{
    internal string Variant => TownBlock.Variant(Block, Turn, Flip);

    /// <summary>A cell as a plan file writes it: a block's key, then <c>@</c> a turn in degrees and <c>f</c> when flipped.</summary>
    internal static PlanCell Parse(string text)
    {
        int at = text.IndexOf('@');
        if (at < 0) return new(text, 0, false);
        string turn = text[(at + 1)..];
        bool flip = turn.EndsWith('f');
        return new(text[..at], int.Parse(flip ? turn[..^1] : turn, System.Globalization.CultureInfo.InvariantCulture), flip);
    }
}

/// <summary>
/// Everything a settlement's plan is laid from (#11452), which <see cref="TownPlanner.For"/> remembers it by: two settlements alike in all
/// of it lay the same plan.
/// </summary>
internal readonly record struct PlanIdentity(string Key, SettlementKind Kind, SettlementReason Reason, TownGrid Grid, bool Inland, bool Capital, ulong WheelWater);

/// <summary>
/// A hand-laid plan (#11403, <c>content/game/towns/plans/</c>): the grid of a named town, Daggerfall's named-city route, read in rows
/// across the town (north to south) of cells from the land to the water (west to east). <see cref="Arrival"/> is the side the
/// traveller comes in from. A plan for the <see cref="Capital"/> (#11452) is the start port's as laid; another settlement of its kind,
/// a further port, takes it as laid or <see cref="Mirrored"/>, drawn from its own key, with its own buildings.
/// </summary>
internal sealed record HandLaidPlan(string Key, SettlementKind[] For, BlockSide Arrival, PlanCell[,] Cells)
{
    internal bool Capital { get; init; }

    /// <summary>Whether this plan is laid for a settlement as it is: its kind, and the capital's plan for the capital.</summary>
    internal bool Lays(Settlement settlement) => For.Contains(settlement.Kind) && Capital == settlement.Capital;

    /// <summary>
    /// The plan mirrored north to south (#11452): its rows reversed, the traveller coming in from the other side, and each cell's block
    /// mirrored too. A block turned by t after a flip, mirrored, is the block turned by -t without that flip.
    /// </summary>
    internal HandLaidPlan Mirrored()
    {
        PlanCell[,] cells = new PlanCell[Rows, Columns];
        for (int row = 0; row < Rows; row++)
            for (int column = 0; column < Columns; column++)
            {
                PlanCell cell = Cells[Rows - 1 - row, column];
                cells[row, column] = cell with { Turn = (360 - cell.Turn) % 360, Flip = !cell.Flip };
            }

        return this with { Key = Key + MirroredSuffix, Arrival = Arrival == BlockSide.North ? BlockSide.South : BlockSide.North, Cells = cells };
    }

    /// <summary>What a mirrored plan's key adds to its source's.</summary>
    internal const string MirroredSuffix = "/mirrored";

    internal int Rows => Cells.GetLength(0);

    internal int Columns => Cells.GetLength(1);

    internal const string Directory = TownContent.Root + "plans/";

    internal static IReadOnlyList<HandLaidPlan> ReadAll(ProductContent content) =>
        [.. content.ReadDirectory(Directory, false)
            .Where(file => file.RelativePath.EndsWith(".json", StringComparison.Ordinal))
            .Select(file => Read(content.ReadText(file.RelativePath)))];

    internal static HandLaidPlan Read(string json)
    {
        using JsonDocument document = JsonDocument.Parse(json);
        JsonElement root = document.RootElement;
        string key = root.GetProperty("key").GetString()!;
        string[][] rows = [.. root.GetProperty("cells").EnumerateArray().Select(row => row.EnumerateArray().Select(cell => cell.GetString()!).ToArray())];
        if (rows.Length == 0 || rows.Any(row => row.Length != rows[0].Length))
            throw new InvalidDataException($"Town plan '{key}' needs rows of equal length.");
        PlanCell[,] cells = new PlanCell[rows.Length, rows[0].Length];
        for (int row = 0; row < rows.Length; row++)
            for (int column = 0; column < rows[row].Length; column++)
                cells[row, column] = PlanCell.Parse(rows[row][column]);
        BlockSide arrival = Enum.Parse<BlockSide>(root.GetProperty("arrival").GetString()!, ignoreCase: true);
        if (arrival is not (BlockSide.North or BlockSide.South))
            throw new InvalidDataException($"Town plan '{key}' arrives from the {arrival}; a town is come into across its frame, from the north or the south.");
        return new(key, [.. root.GetProperty("for").EnumerateArray().Select(kind => Enum.Parse<SettlementKind>(kind.GetString()!))], arrival, cells)
        {
            Capital = root.TryGetProperty("capital", out JsonElement capital) && capital.GetBoolean(),
        };
    }
}

/// <summary>
/// A town plan (#11403): which block fills each cell of the town's grid, Daggerfall's location record. Cells are column by column from
/// the land to the water (<c>Cells[column * Rows + row]</c>), rows across the town's frame from its grid's <see cref="TownGrid.AcrossMin"/>.
/// <see cref="Arrival"/> is the side the traveller comes in from (north: before the first row; south: past the last) and
/// <see cref="ArrivalColumn"/> the column whose street they come in on. <see cref="Fills"/> names the kit building in each block's slots,
/// and <see cref="Interiors"/> the interior block in each slot whose building has a room for its trade (#11406). <see cref="Kind"/> is
/// the settlement type it is laid for, whose rules it keeps (a village's are its own, #11452), and <see cref="Inland"/> whether it
/// stands with no water beside it.
/// </summary>
internal sealed record TownPlan(string Source, int Columns, int Rows, PlanCell[] Cells, BlockSide Arrival, int ArrivalColumn,
    IReadOnlyDictionary<(int Column, int Row, string Slot), string> Fills)
{
    internal SettlementKind Kind { get; init; } = SettlementKind.Town;

    internal SettlementReason Reason { get; init; } = SettlementReason.Mouth;

    internal bool Inland { get; init; }

    /// <summary>Where along its waterfront a mill's wheel would have water (#11487): its ground's <see cref="TownGround.WheelWater"/>.</summary>
    internal ulong WheelWater { get; init; }

    /// <summary>Whether it is laid by a village's rules (#11452): no quays, its own library and services.</summary>
    internal bool Village => Kind == SettlementKind.Village;

    /// <summary>
    /// Whether it is laid as the country's (#11452, #11453): a village, hamlet, farmstead or trading post, every cell land, no quays
    /// and no water side but a village's mill yard.
    /// </summary>
    internal bool Rural => Kind is SettlementKind.Village or SettlementKind.Hamlet or SettlementKind.Farmstead or SettlementKind.TradingPost;

    internal IReadOnlyDictionary<(int Column, int Row, string Slot), string> Interiors { get; init; } =
        new Dictionary<(int Column, int Row, string Slot), string>();

    /// <summary>The swaps its town's development has laid over it (#11407, <see cref="TownDevelopment.Developed"/>); none as the rules laid it.</summary>
    internal IReadOnlyList<TownSwap> Swaps { get; init; } = [];

    /// <summary>The settlement's wealth (#11486): what its edges are built with, its centre a step above.</summary>
    internal Wealth Wealth { get; init; } = Wealth.Comfortable;

    /// <summary>How the settlement is faring (#11486): what its buildings' upkeep follows.</summary>
    internal Fortune Fortune { get; init; } = Fortune.Steady;

    /// <summary>Each building slot's upkeep (#11486): kept, or worn or neglected under its building's wear overlay.</summary>
    internal IReadOnlyDictionary<(int Column, int Row, string Slot), Upkeep> Upkeeps { get; init; } =
        new Dictionary<(int Column, int Row, string Slot), Upkeep>();

    internal PlanCell At(int column, int row) => Cells[(column * Rows) + row];

    /// <summary>The row the traveller comes in at.</summary>
    internal int ArrivalRow => Arrival == BlockSide.North ? 0 : Rows - 1;

    /// <summary>How many rows a row is behind the arrival side.</summary>
    internal int Behind(int row) => Arrival == BlockSide.North ? row : Rows - 1 - row;

    /// <summary>The grid's cells, landward column first.</summary>
    internal IEnumerable<(int Column, int Row, PlanCell Cell)> All() =>
        Enumerable.Range(0, Columns).SelectMany(column => Enumerable.Range(0, Rows).Select(row => (column, row, At(column, row))));

    /// <summary>The plan as rows across the town, each cell from land to water, for a census or a plan file.</summary>
    internal string Describe => string.Join(" / ", Enumerable.Range(0, Rows).Select(row =>
        string.Join(" ", Enumerable.Range(0, Columns).Select(column => At(column, row).Variant))));
}

/// <summary>
/// Lays a town's plan over its grid (#11403; den-wiki wandering-years/towns-and-explorers, "Town blocks"). A kind with a hand-laid
/// plan takes it, cut to the grid its ground kept; any other town is laid by role rules over the block library, a search over its
/// few cells, each block's order drawn from the town's key, so a revisit, a restored save and another session find the same town.
/// </summary>
internal static class TownPlanner
{
    /// <summary>The block roles the rules lay: a village's working yard (#11452) and civic signal/reckoning blocks (#11727) besides a town's.</summary>
    internal const string Quay = "quay", Market = "market", Houses = "houses", Garden = "garden", Yard = "yard", Civic = "civic";

    /// <summary>The services every town keeps.</summary>
    internal static readonly string[] Services = [Inn, Provisioner];

    /// <summary>A town lays out a market when it has at least this many cells on its land side.</summary>
    internal const int MarketFromCells = 3;

    /// <summary>
    /// Every non-rural town keeps at least this many residential house slots (#11708), even on compact 2x2 and 2x3 grids
    /// where every land cell is taken by services and the market, so towns populate their workposts and outnumber villages.
    /// </summary>
    internal const int TownLeastHouses = 2;

    /// <summary>A non-rural town lays at least one dedicated <see cref="Houses"/> block once its land side holds this many cells (#11708).</summary>
    internal const int TownHousesFromCells = 4;

    /// <summary>
    /// A village (#11452; den-wiki wandering-years/world-and-setting, "On foot") keeps one or two of the services, an inn or a
    /// provisioner or both; from this many blocks, a working yard; from <see cref="VillageMarketFromCells"/>, sometimes a market,
    /// one village in <see cref="VillageMarketOneIn"/> drawn from its key; and from <see cref="VillageSignalHouseFromCells"/>,
    /// a modest Reckoning signal house (#11727).
    /// </summary>
    internal const int VillageYardFromCells = 2, VillageMarketFromCells = 3, VillageMarketOneIn = 2, VillageSignalHouseFromCells = 3;

    /// <summary>
    /// A river town keeps a mill on its waterfront, a bank mill (#11487; Patch, 2026-12-10); a village beside its water has one in
    /// <see cref="VillageMillOneIn"/>, drawn from its key: a race mill standing in its working yard. A place the rules lay no plan
    /// for with its mill is laid without one.
    /// </summary>
    internal const int VillageMillOneIn = 2;

    /// <summary>
    /// How many of a service a settlement type keeps at the least (each keeps one at most): a town one of each; a village, hamlet or
    /// farmstead none required (a village keeps one of the two, <see cref="LeastServed"/>); a trading post its trader, a provisioner
    /// (#11453; den-wiki wandering-years/world-and-setting, "On foot").
    /// </summary>
    internal static int LeastKept(SettlementKind kind, string service) => kind switch
    {
        SettlementKind.Village or SettlementKind.Hamlet or SettlementKind.Farmstead => 0,
        SettlementKind.TradingPost => service == Provisioner ? 1 : 0,
        _ => 1,
    };

    /// <summary>How many services a settlement type keeps of any kind at the least: a village one (#11452).</summary>
    internal static int LeastServed(SettlementKind kind) => kind == SettlementKind.Village ? 1 : 0;

    internal const string Inn = "inn", Provisioner = "provisioner";

    /// <summary>The most cells the search tries before giving up on a grid.</summary>
    private const int SearchLimit = 200_000;

    /// <summary>Two slots whose middles stand closer than this (m) are next door (#11488): a town draws them different buildings
    /// where it can. A block's houses face their streets 15 m from the houses across them and stand 17 m back to back.</summary>
    internal const float NextDoorMetres = 20;

    private const ulong HashBasis = 0xCBF29CE484222325UL, HashPrime = 0x100000001B3UL;
    private const ulong MixGolden = 0x9E3779B97F4A7C15UL, MixFirst = 0xBF58476D1CE4E5B9UL, MixSecond = 0x94D049BB133111EBUL;

    /// <summary>
    /// A settlement's plan over its grid, or none where the library cannot lay one or the settlement is no town (the mountain hold).
    /// Laid once for a town on its grid and remembered: the terrain's ground and the town's pieces read the same plan. Remembered by
    /// everything the plan is laid from (#11452): whether the town stands inland decides if its waterfront may lead a lane out, and the
    /// capital takes its own hand-laid plan.
    /// </summary>
    internal static TownPlan? For(Settlement settlement, TownContent content) =>
        settlement.Kind == SettlementKind.Hold ? null
        : content.Plans.GetOrAdd(new PlanIdentity(settlement.Key, settlement.Kind, settlement.Reason, settlement.Ground.Grid, settlement.Ground.Inland, settlement.Capital,
                settlement.Ground.WheelWater),
            _ => Lay(settlement, content));

    /// <summary>
    /// Reconstructs a <see cref="TownPlan"/> from already-laid cells (e.g. a golden-seed town export, #11637) without rerunning
    /// the grid search, preserving measured choices such as river mills and cut hand-laid plans while drawing identical fills,
    /// interiors, upkeeps, wealth, and fortune through <see cref="Finish"/>. Returns null if the cells are malformed or reference
    /// a block variant no longer in <paramref name="content"/>.
    /// </summary>
    internal static TownPlan? FromCells(Settlement settlement, TownContent content, string source, int columns, int rows,
        PlanCell[] cells, BlockSide arrival)
    {
        if (settlement.Kind == SettlementKind.Hold || columns <= 0 || rows <= 0 || cells.Length != columns * rows)
            return null;
        if (cells.Any(cell => !content.Variants.ContainsKey(cell.Variant)))
            return null;

        ulong identity = Hash(settlement.Key);
        TownPlan shape = new(source, columns, rows, cells, arrival, 0, new Dictionary<(int, int, string), string>())
        {
            Kind = settlement.Kind,
            Reason = settlement.Reason,
            Inland = settlement.Ground.Inland,
            WheelWater = settlement.Ground.WheelWater,
            Wealth = TownWealth.Of(settlement, identity),
            Fortune = TownWealth.FortuneOf(settlement, identity),
        };
        return Finish(shape, content, identity);
    }

    /// <summary>
    /// What each town's plan lays on its ground tiles (#11403), for the terrain recipe: a street paved, a yard or a garden trodden
    /// earth, grass the country's topsoil, and natural ground or water left as the country has it. None where no plan is laid.
    /// </summary>
    internal static Func<Settlement, TownGround?> Laid(TownContent content) => settlement =>
        For(settlement, content) is TownPlan plan ? settlement.Ground with { Surfaces = SurfacesOf(plan, content), Wheels = WheelsOf(settlement.Ground, plan, content) } : null;

    /// <summary>Where a plan's mills turn their wheels (#11487), in its town's frame, for the walked ground to cut their pits; none without a mill.</summary>
    internal static TownWheel[]? WheelsOf(TownGround ground, TownPlan plan, TownContent content)
    {
        List<TownWheel> wheels = [];
        foreach ((int column, int row, PlanCell cell) in plan.All())
            foreach (BlockBuilding building in content.Variants[cell.Variant].Buildings)
                if (building.Type == TownBlock.MillType
                    && building.Fill.Select(fill => content.Kit.GetValueOrDefault(fill)?.Wheel).OfType<KitWheel>().FirstOrDefault() is KitWheel wheel)
                {
                    Vector2 axle = InFrame(ground, column, row, TownBlock.Place(building.At, building.Yaw, new(wheel.Axle.X, wheel.Axle.Z)));
                    wheels.Add(new(axle.X, axle.Y, wheel.Radius));
                }

        return wheels.Count == 0 ? null : [.. wheels];
    }

    /// <summary>A plan's ground tiles as the terrain lays them, <c>[tileAlong * Rows * BlockTiles + tileAcross]</c>.</summary>
    internal static TownSurface[] SurfacesOf(TownPlan plan, TownContent content)
    {
        int across = plan.Rows * TownBlock.Tiles;
        TownSurface[] surfaces = new TownSurface[plan.Columns * TownBlock.Tiles * across];
        foreach ((int column, int row, PlanCell cell) in plan.All())
        {
            BlockTile[,] ground = content.Variants[cell.Variant].Ground;
            for (int x = 0; x < TownBlock.Tiles; x++)
                for (int z = 0; z < TownBlock.Tiles; z++)
                    surfaces[(((column * TownBlock.Tiles) + x) * across) + (row * TownBlock.Tiles) + z] = ground[z, x] switch
                    {
                        BlockTile.Street => TownSurface.Paving,
                        BlockTile.Lane or BlockTile.Yard or BlockTile.Garden => TownSurface.Earth,
                        BlockTile.Grass => TownSurface.Grass,
                        _ => TownSurface.Natural,
                    };
        }

        return surfaces;
    }

    private static TownPlan? Lay(Settlement settlement, TownContent content)
    {
        TownGrid grid = settlement.Ground.Grid;
        ulong identity = Hash(settlement.Key);
        TownPlan shape = new("rules", grid.Columns, grid.Rows, new PlanCell[grid.Columns * grid.Rows], BlockSide.North, 0,
            new Dictionary<(int, int, string), string>())
        {
            Kind = settlement.Kind, Reason = settlement.Reason, Inland = settlement.Ground.Inland, WheelWater = settlement.Ground.WheelWater,
            Wealth = TownWealth.Of(settlement, identity), Fortune = TownWealth.FortuneOf(settlement, identity),
        };
        // The capital's plan as laid; a further port (#11452) takes its kind's plan as laid or mirrored, drawn from its key, since the
        // rules find no plan on a grid that large in reach of the search.
        HandLaidPlan? laid = content.HandLaid.FirstOrDefault(plan => plan.Lays(settlement))
            ?? (content.HandLaid.FirstOrDefault(plan => plan.For.Contains(settlement.Kind)) is HandLaidPlan shared
                ? Draw(identity, "mirror") % 2 == 0 ? shared : shared.Mirrored()
                : null);
        if (laid is not null && Cut(laid, grid, shape, content, identity) is TownPlan cut && Problems(cut, content).Count == 0)
            return cut;
        // The side the traveller comes in from is drawn; where the library lays nothing from there, the other side is tried. A place
        // that keeps a mill or a Reckoning office/signal house (#11727) is laid with them first, falling back gracefully if a tight grid cannot fit one.
        BlockSide arrival = Draw(identity, "arrival") % 2 == 0 ? BlockSide.North : BlockSide.South;
        bool wantsMill = WantsMill(shape, identity);
        bool wantsOffice = WantsReckoningOffice(shape);
        (bool Mill, bool Office)[] attempts = (wantsMill, wantsOffice) switch
        {
            (true, true) => [(true, true), (true, false), (false, true), (false, false)],
            (true, false) => [(true, false), (false, false)],
            (false, true) => [(false, true), (false, false)],
            _ => [(false, false)],
        };
        foreach ((bool mill, bool office) in attempts)
            if ((Search(shape with { Arrival = arrival }, identity, content, mill, office)
                ?? Search(shape with { Arrival = arrival == BlockSide.North ? BlockSide.South : BlockSide.North }, identity, content, mill, office)) is TownPlan laidOut)
                return laidOut;
        return null;
    }

    /// <summary>
    /// Whether the rules lay a place with a Reckoning House office or quay signal house (#11727): every river town, every
    /// crossroads village (even on a compact 1×1 or 1×2 grid), and every village with at least
    /// <see cref="VillageSignalHouseFromCells"/> blocks so rural villages show the austere Reckoning signifier beside
    /// regional-folk village shops.
    /// </summary>
    internal static bool WantsReckoningOffice(TownPlan shape) =>
        WantsReckoningOffice(shape.Kind, shape.Reason, shape.Columns, shape.Rows);

    internal static bool WantsReckoningOffice(SettlementKind kind, SettlementReason reason, int columns, int rows) =>
        kind == SettlementKind.Town
        || (kind == SettlementKind.Village && (columns * rows >= VillageSignalHouseFromCells || reason == SettlementReason.Crossroads));

    /// <summary>Whether a block keeps a Reckoning House office or quay signal house (#11727).</summary>
    internal static bool ReckoningOffice(TownBlock block) =>
        block.Buildings.Any(building => building.Slot is "reckoning-house" or "signal-house");

    /// <summary>
    /// Whether the rules lay a place with a mill (#11487): every river town; a village beside its water with room for its working
    /// yard, one in <see cref="VillageMillOneIn"/>; never a port, whose plan is hand-laid, nor a place inland, nor one with no water
    /// measured deep enough for a wheel along its waterfront. Where the wheel's water is, the mill is laid only there (<see cref="WheelFits"/>).
    /// </summary>
    internal static bool WantsMill(TownPlan shape, ulong identity) => !shape.Inland && shape.WheelWater != 0 && (shape.Kind == SettlementKind.Town
        || (shape.Village && shape.Columns * shape.Rows >= VillageYardFromCells && Draw(identity, "village-mill") % VillageMillOneIn == 0));

    /// <summary>Whether a block keeps a mill (#11487).</summary>
    internal static bool Mill(TownBlock block) => block.Buildings.Any(building => building.Type == TownBlock.MillType);

    /// <summary>
    /// Bitmask of the waterfront 2 m tiles under each mill's wheel axle in <paramref name="plan"/> (#11727 R11727-5),
    /// matching <see cref="WheelFits"/> so offline replanning preserves the exact measured wet row(s) of an exported mill.
    /// </summary>
    internal static ulong WheelMaskOf(TownPlan plan, TownContent content)
    {
        ulong mask = 0;
        foreach ((int _, int row, PlanCell cell) in plan.All())
            foreach (BlockBuilding building in content.Variants[cell.Variant].Buildings)
                if (building.Type == TownBlock.MillType
                    && building.Fill.Select(fill => content.Kit.GetValueOrDefault(fill)?.Wheel).OfType<KitWheel>().FirstOrDefault() is KitWheel wheel)
                {
                    float across = TownBlock.Place(building.At, building.Yaw, new(wheel.Axle.X, wheel.Axle.Z)).Y;
                    int bit = (row * TownGround.BlockTiles) + Math.Clamp((int)(across / TownGround.SurfaceTileMetres), 0, TownGround.BlockTiles - 1);
                    if (bit < 64) mask |= 1UL << bit;
                }

        return mask;
    }

    /// <summary>
    /// Whether a mill block laid in a waterfront row stands its wheel over measured water (#11487): the 2 m tile across the row under
    /// each of its mills' axles has water at least <see cref="TownGround.WheelWaterMetres"/> deep (<see cref="TownPlan.WheelWater"/>).
    /// </summary>
    internal static bool WheelFits(TownPlan plan, TownContent content, TownBlock block, int row) =>
        block.Buildings.Where(building => building.Type == TownBlock.MillType).All(building =>
            building.Fill.Select(fill => content.Kit.GetValueOrDefault(fill)?.Wheel).OfType<KitWheel>().FirstOrDefault() is KitWheel wheel
            && TownBlock.Place(building.At, building.Yaw, new(wheel.Axle.X, wheel.Axle.Z)).Y is float across
            && (row * TownGround.BlockTiles) + Math.Clamp((int)(across / TownGround.SurfaceTileMetres), 0, TownGround.BlockTiles - 1) is int bit
            && bit < 64 && ((plan.WheelWater >> bit) & 1) != 0);

    /// <summary>A hand-laid plan cut to the grid its town's ground kept (a steep site drops its landward column or a side row).</summary>
    private static TownPlan? Cut(HandLaidPlan laid, TownGrid grid, TownPlan shape, TownContent content, ulong identity)
    {
        int skip = laid.Columns - grid.Columns;
        int first = (int)Math.Round((grid.AcrossMin + (laid.Rows * TownGround.BlockMetres / 2)) / TownGround.BlockMetres);
        if (skip < 0 || first < 0 || first + grid.Rows > laid.Rows) return null;
        PlanCell[] cells = new PlanCell[grid.Columns * grid.Rows];
        for (int column = 0; column < grid.Columns; column++)
            for (int row = 0; row < grid.Rows; row++)
                cells[(column * grid.Rows) + row] = laid.Cells[row + first, column + skip];
        if (cells.Any(cell => !content.Variants.ContainsKey(cell.Variant))) return null;
        return Finish(shape with { Source = laid.Key, Cells = cells, Arrival = laid.Arrival }, content, identity);
    }

    /// <summary>
    /// The plan with its arrival column (the market's, else the inn's, else the provisioner's, else any street the traveller can come in
    /// on) and each slot's kit building drawn; then, for a slot that keeps a service in a building with a room, an interior of that trade
    /// drawn from those that fit the room (#11406), the shop's two draws. A slot's building is drawn from the fills built for the town's
    /// settlement type (#11468), or from all of them where none is; of those, from the ones built for its block's wealth, or the nearest
    /// wealth any is built for (#11486); leaving out any already standing next door (#11488) while another remains. Each slot's upkeep
    /// is drawn from a care of its own against the town's fortune.
    /// </summary>
    private static TownPlan? Finish(TownPlan plan, TownContent content, ulong identity)
    {
        int? column = Arriving(plan, content, Market) ?? Arriving(plan, content, Inn) ?? Arriving(plan, content, Provisioner) ?? Arriving(plan, content, null);
        if (column is null) return null;
        Dictionary<(int, int, string), string> fills = [], interiors = [];
        Dictionary<(int, int, string), Upkeep> upkeeps = [];
        List<(Vector2 At, string Fill)> drawn = [];
        foreach ((int c, int r, PlanCell cell) in plan.All())
            foreach (BlockBuilding building in content.Variants[cell.Variant].Buildings)
            {
                string[] suited = Worthy(Suited(building, content, plan.Kind), content, TownWealth.At(plan.Wealth, content.Variants[cell.Variant]));
                upkeeps[(c, r, building.Slot)] = TownWealth.UpkeepOf(plan.Fortune, TownWealth.CareOf(identity, c, r, building.Slot));
                Vector2 at = new Vector2(c, r) * TownBlock.Metres + building.At;
                string[] apart = [.. suited.Where(fill => !drawn.Any(other => other.Fill == fill && Vector2.Distance(other.At, at) < NextDoorMetres))];
                string[] choices = apart.Length > 0 ? apart : suited;
                string fill = choices[(int)(Draw(identity, $"fill/{c}/{r}/{building.Slot}") % (ulong)choices.Length)];
                fills[(c, r, building.Slot)] = fill;
                drawn.Add((at, fill));
                if (building.Service is not string trade || content.Kit[fill].Space is null) continue;
                TownInterior[] fitting = [.. content.Interiors.Values.Where(interior => interior.Trade == trade && interior.Fits(content.Kit[fill]))
                    .OrderBy(interior => interior.Key, StringComparer.Ordinal)];
                if (fitting.Length > 0) interiors[(c, r, building.Slot)] = fitting[(int)(Draw(identity, $"interior/{c}/{r}/{building.Slot}") % (ulong)fitting.Length)].Key;
            }

        return plan with { ArrivalColumn = column.Value, Fills = fills, Interiors = interiors, Upkeeps = upkeeps };
    }

    /// <summary>
    /// The column of the arrival row whose block plays a role (or keeps a service; any block where <paramref name="role"/> is null) and
    /// opens a street onto the arrival side.
    /// </summary>
    private static int? Arriving(TownPlan plan, TownContent content, string? role)
    {
        for (int column = plan.Columns - 1; column >= 0; column--)
        {
            TownBlock block = content.Variants[plan.At(column, plan.ArrivalRow).Variant];
            if ((role is null || block.Role == role || block.Buildings.Any(building => building.Service == role)) && block.Edges[plan.Arrival] == BlockEdge.Street)
                return column;
        }

        return null;
    }

    /// <summary>
    /// Everything wrong with a plan against the library: the rules every town keeps. Each problem names its cell. Every block is one
    /// laid for the town's settlement type; neighbours meet street to street and open to open; the grid's land sides are street or
    /// open; the traveller comes in on a street; every street is joined to the one they come in on. A town's waterfront column is quays
    /// with their water to the east, and it keeps one inn and one provisioner and a market where it has room for one. A village (#11452)
    /// keeps no quay and no water side, turns no lane into its water, keeps an inn or a provisioner or one of each, a working yard
    /// from <see cref="VillageYardFromCells"/> blocks, and at most one market, from <see cref="VillageMarketFromCells"/>. A place keeps
    /// one mill at most (#11487), on its waterfront: a village's mill yard is the one block it lays with a water side, to the east.
    /// </summary>
    internal static IReadOnlyList<string> Problems(TownPlan plan, TownContent content)
    {
        List<string> problems = [];
        void Problem(int column, int row, string text) => problems.Add($"{plan.Source} cell ({column}, {row}) {plan.At(column, row).Variant}: {text}");
        if (plan.Cells.Any(cell => !content.Variants.ContainsKey(cell.Variant)))
            return [$"{plan.Source}: names a block that is not in the library ({string.Join(", ", plan.Cells.Where(cell => !content.Variants.ContainsKey(cell.Variant)).Select(cell => cell.Variant))})"];
        TownBlock Block(int column, int row) => content.Variants[plan.At(column, row).Variant];
        bool village = plan.Village, rural = plan.Rural;

        foreach ((int column, int row, _) in plan.All())
        {
            TownBlock block = Block(column, row);
            bool waterfront = column == plan.Columns - 1;
            if (!block.Suits(plan.Kind)) Problem(column, row, $"the block is not laid in a {plan.Kind}");
            if (rural)
            {
                if (block.Role == Quay) Problem(column, row, $"a {plan.Kind} keeps no quay");
                if (waterfront && !plan.Inland && block.Edges[BlockSide.East] == BlockEdge.Street) Problem(column, row, $"its lane runs into the {plan.Kind}'s water");
            }
            else
            {
                if (waterfront != (block.Role == Quay)) Problem(column, row, waterfront ? "the waterfront is quays" : "a quay stands on the waterfront");
                if (waterfront && block.Edges[BlockSide.East] != BlockEdge.Water) Problem(column, row, "its east side is not its water");
            }

            foreach (BlockSide side in Enum.GetValues<BlockSide>())
            {
                BlockEdge edge = block.Edges[side];
                if (edge == BlockEdge.Rim) Problem(column, row, $"its {side} side is a rim, which a river town has none of");
                if (edge == BlockEdge.Water && !(waterfront && side == BlockSide.East && (!rural || (!plan.Inland && Mill(block)))))
                    Problem(column, row, $"its {side} side is water inland");
            }

            if (!waterfront && Block(column + 1, row).Edges[BlockSide.West] != block.Edges[BlockSide.East])
                Problem(column, row, $"its east side ({block.Edges[BlockSide.East]}) meets its neighbour's west ({Block(column + 1, row).Edges[BlockSide.West]})");
            if (row + 1 < plan.Rows && Block(column, row + 1).Edges[BlockSide.North] != block.Edges[BlockSide.South])
                Problem(column, row, $"its south side ({block.Edges[BlockSide.South]}) meets its neighbour's north ({Block(column, row + 1).Edges[BlockSide.North]})");
        }

        int Count(Func<TownBlock, int> count) => plan.All().Sum(cell => count(Block(cell.Column, cell.Row)));
        int cells = plan.Columns * plan.Rows;
        int[] kept = [.. Services.Select(service => Count(block => block.Buildings.Count(building => building.Service == service)))];
        for (int i = 0; i < Services.Length; i++)
            if (kept[i] > 1 || kept[i] < LeastKept(plan.Kind, Services[i]))
                problems.Add($"{plan.Source}: keeps {kept[i]} of the {Services[i]}, not {(LeastKept(plan.Kind, Services[i]) == 0 ? "one at most" : "one")}");
        if (kept.Sum() < LeastServed(plan.Kind)) problems.Add($"{plan.Source}: keeps neither an inn nor a provisioner");

        int mills = Count(block => block.Buildings.Count(building => building.Type == TownBlock.MillType));
        if (mills > 1) problems.Add($"{plan.Source}: keeps {mills} mills, not one at most");
        int offices = Count(block => ReckoningOffice(block) ? 1 : 0);
        if (offices > 1) problems.Add($"{plan.Source}: keeps {offices} Reckoning offices, not one at most");
        foreach ((int column, int row, _) in plan.All().Where(cell => Mill(Block(cell.Column, cell.Row))))
            if (!WheelFits(plan, content, Block(column, row), row))
                problems.Add($"{plan.Source}: its mill at {column},{row} stands its wheel where no water was measured deep enough");

        int markets = Count(block => block.Role == Market ? 1 : 0);
        if (rural && !village)
        {
            if (markets > 0) problems.Add($"{plan.Source}: a {plan.Kind} keeps no market");
            if (Count(block => block.Role == Yard ? 1 : 0) > 0) problems.Add($"{plan.Source}: a {plan.Kind} keeps no working yard");
        }
        else if (village)
        {
            if (markets > (cells >= VillageMarketFromCells ? 1 : 0)) problems.Add($"{plan.Source}: has {markets} markets on {cells} blocks");
            int yards = Count(block => block.Role == Yard ? 1 : 0);
            if (yards != (cells >= VillageYardFromCells ? 1 : 0)) problems.Add($"{plan.Source}: has {yards} working yards on {cells} blocks");
        }
        else
        {
            int land = (plan.Columns - 1) * plan.Rows;
            if (markets != (land >= MarketFromCells ? 1 : 0)) problems.Add($"{plan.Source}: has {markets} markets on {land} land cells");
            int houseBlocks = Count(block => block.Role == Houses ? 1 : 0);
            if (land >= TownHousesFromCells && houseBlocks == 0)
                problems.Add($"{plan.Source}: has no residential houses block on {land} land cells");
            int houseSlots = Count(block => block.Buildings.Count(building => building.Type == "house"));
            if (houseSlots < TownLeastHouses)
                problems.Add($"{plan.Source}: keeps only {houseSlots} house slots, fewer than {TownLeastHouses}");
        }

        TownBlock arriving = Block(plan.ArrivalColumn, plan.ArrivalRow);
        if (arriving.Edges[plan.Arrival] != BlockEdge.Street) Problem(plan.ArrivalColumn, plan.ArrivalRow, $"the traveller comes in from the {plan.Arrival} where it has no street");

        // Every street and lane joined to the street the traveller comes in on, through streets and lanes (#11423): a house block's
        // way may be an earthen lane between its cobbled mouths.
        int across = plan.Rows * TownBlock.Tiles, along = plan.Columns * TownBlock.Tiles;
        bool Street(int x, int z) => x >= 0 && z >= 0 && x < along && z < across
            && Block(x / TownBlock.Tiles, z / TownBlock.Tiles).Ground[z % TownBlock.Tiles, x % TownBlock.Tiles] is BlockTile.Street or BlockTile.Lane;
        bool[,] reached = new bool[along, across];
        int entryZ = plan.Arrival == BlockSide.North ? 0 : across - 1;
        Queue<(int X, int Z)> open = new(TownBlock.SocketTiles.Select(tile => ((plan.ArrivalColumn * TownBlock.Tiles) + tile, entryZ)).Where(t => Street(t.Item1, t.Item2)));
        foreach ((int x, int z) in open) reached[x, z] = true;
        while (open.TryDequeue(out (int X, int Z) tile))
            foreach ((int x, int z) in new[] { (tile.X - 1, tile.Z), (tile.X + 1, tile.Z), (tile.X, tile.Z - 1), (tile.X, tile.Z + 1) })
                if (Street(x, z) && !reached[x, z])
                {
                    reached[x, z] = true;
                    open.Enqueue((x, z));
                }

        int stranded = 0;
        for (int x = 0; x < along; x++)
            for (int z = 0; z < across; z++)
                if (Street(x, z) && !reached[x, z]) stranded++;
        if (stranded > 0) problems.Add($"{plan.Source}: {stranded} street or lane tiles are not joined to the street the traveller comes in on");
        return problems;
    }

    /// <summary>
    /// What a rule-laid plan keeps on top of <see cref="Problems"/>: the market at the arrival, the inn on the arrival side, houses
    /// behind the services and gardens only on the land side.
    /// </summary>
    internal static IReadOnlyList<string> RoleProblems(TownPlan plan, TownContent content)
    {
        List<string> problems = [];
        foreach ((int column, int row, PlanCell cell) in plan.All())
        {
            TownBlock block = content.Variants[cell.Variant];
            string at = $"{plan.Source} cell ({column}, {row}) {cell.Variant}";
            if (block.Role == Market && row != plan.ArrivalRow) problems.Add($"{at}: the market is not where the traveller arrives");
            if (block.Buildings.Any(building => building.Service == Inn) && !OnArrivalSide(plan, row)) problems.Add($"{at}: the inn is not on the arrival side");
            if (block.Role == Houses && plan.Rows > 1 && row == plan.ArrivalRow) problems.Add($"{at}: houses stand at the arrival, not behind the services");
            if (block.Role == Garden && column != 0) problems.Add($"{at}: a garden stands off the land side");
        }

        return problems;
    }

    /// <summary>The fills of a building slot built for a settlement type (#11468): those that name it, else every fill.</summary>
    internal static string[] Suited(BlockBuilding building, TownContent content, SettlementKind kind)
    {
        string[] suited = [.. building.Fill.Where(fill => content.Kit[fill].Suits(kind))];
        return suited.Length > 0 ? suited : building.Fill;
    }

    /// <summary>Of a slot's suited fills, those built for a wealth (#11486), or for the nearest wealth any of them is built for.</summary>
    internal static string[] Worthy(string[] suited, TownContent content, Wealth wealth)
    {
        int nearest = suited.Min(fill => content.Kit[fill].WealthFrom(wealth));
        return [.. suited.Where(fill => content.Kit[fill].WealthFrom(wealth) == nearest)];
    }

    private static bool OnArrivalSide(TownPlan plan, int row) => plan.Behind(row) <= (plan.Rows - 1) / 2;

    /// <summary>
    /// A plan laid by the role rules on a plan's <paramref name="shape"/> (its grid, kind and arrival side): a depth-first search over
    /// the cells, a town's waterfront first, then the land from the arrival side back, each cell trying the blocks of the library laid in
    /// its settlement type in an order drawn from the town's key. A village (#11452) has no waterfront to lay first, and draws from its
    /// key whether it has a market. With <paramref name="mill"/> (#11487) the plan keeps one mill on its waterfront; without, none.
    /// </summary>
    private static TownPlan? Search(TownPlan shape, ulong identity, TownContent content, bool mill, bool office)
    {
        int columns = shape.Columns, rows = shape.Rows;
        BlockSide arrival = shape.Arrival;
        bool village = shape.Village, rural = shape.Rural;
        // A town lays its waterfront of quays first; the country's every cell is land.
        bool Quayside(int column) => !rural && column == columns - 1;
        (int Column, int Row)[] order = [.. Enumerable.Range(0, rows).Where(_ => !rural).Select(row => (columns - 1, row)),
            .. Enumerable.Range(0, columns).Where(column => !Quayside(column)).SelectMany(column => Enumerable.Range(0, rows).Select(row => (column, row)))
                .OrderBy(cell => shape.Behind(cell.row)).ThenByDescending(cell => cell.column)];
        int cells = columns * rows, land = rural ? cells : (columns - 1) * rows;
        bool wantMarket = rural
            ? village && cells >= VillageMarketFromCells && Draw(identity, "village-market") % VillageMarketOneIn == 0
            : land >= MarketFromCells;
        bool wantHouses = !rural && land >= TownHousesFromCells;
        bool wantYard = village && cells >= VillageYardFromCells;
        int baseTownLandOwed = Services.Sum(service => LeastKept(shape.Kind, service)) + (wantMarket ? 1 : 0) + (wantHouses ? 1 : 0);
        bool landHasOfficeRoom = !rural && land > baseTownLandOwed;
        // A block authored only to swap in (#11407) is never laid by the rules: a town is laid as it was before any swap.
        TownBlock[] library = [.. content.Variants.Values.Where(block => block.Suits(shape.Kind) && block.SwapOf is null)];
        TownBlock?[] chosen = new TownBlock?[columns * rows];
        int tried = 0;
        TownPlan? found = null;
        Fill(0);
        return found;

        void Fill(int index)
        {
            if (found is not null || tried > SearchLimit) return;
            if (index == order.Length)
            {
                if (mill && !chosen.OfType<TownBlock>().Any(Mill)) return;
                if (office && !chosen.OfType<TownBlock>().Any(ReckoningOffice)) return;
                TownPlan plan = shape with { Cells = [.. chosen.Select(block => Cell(block!.Key))] };
                if (Finish(plan, content, identity) is TownPlan finished && Problems(finished, content).Count == 0 && RoleProblems(finished, content).Count == 0)
                    found = finished;
                return;
            }

            (int column, int row) = order[index];
            foreach (TownBlock block in Candidates(column, row))
            {
                tried++;
                chosen[(column * rows) + row] = block;
                Fill(index + 1);
                chosen[(column * rows) + row] = null;
                if (found is not null) return;
            }
        }

        IEnumerable<TownBlock> Candidates(int column, int row)
        {
            bool quayside = Quayside(column);
            bool onWaterfront = column == columns - 1;
            int services(string service) => chosen.OfType<TownBlock>().Sum(block => block.Buildings.Count(building => building.Service == service));
            int markets = chosen.OfType<TownBlock>().Count(block => block.Role == Market);
            int houses = chosen.OfType<TownBlock>().Count(block => block.Role == Houses);
            int yards = chosen.OfType<TownBlock>().Count(block => block.Role == Yard);
            int mills = chosen.OfType<TownBlock>().Count(Mill);
            int offices = chosen.OfType<TownBlock>().Count(ReckoningOffice);
            // A plan with its mill or waterfront signal house leaves room on the waterfront for every owed waterfront block.
            int waterfrontLeft = order.Count(cell => cell.Column == columns - 1 && chosen[(cell.Column * rows) + cell.Row] is null);
            bool needsWaterfrontOffice = !rural && office && offices == 0 && !landHasOfficeRoom;
            // The cells still to fill on the land side, this one included, must leave room for the services, the market, a village's yard and any owed office.
            int landLeft = order.Count(cell => !Quayside(cell.Column) && chosen[(cell.Column * rows) + cell.Row] is null);
            return library
                .Where(block => quayside ? block.Role == Quay : block.Role != Quay)
                .Where(block => Fits(block, column, row))
                .Where(block => Services.All(service => services(service) + block.Buildings.Count(building => building.Service == service) <= 1))
                .Where(block => !ReckoningOffice(block) || (office && offices == 0))
                .Where(block => block.Role != Market || (wantMarket && markets == 0 && row == shape.ArrivalRow && block.Edges[arrival] == BlockEdge.Street))
                .Where(block => block.Role != Yard || (wantYard && yards == 0 && (!rural || !mill || Mill(block))))
                .Where(block => !Mill(block) || (mill && mills == 0 && WheelFits(shape, content, block, row)))
                .Where(block => !onWaterfront || waterfrontLeft - 1 >= WaterfrontOwed(block))
                .Where(block => !block.Buildings.Any(building => building.Service == Inn) || OnArrivalSide(shape, row))
                .Where(block => block.Role != Houses || rows == 1 || row != shape.ArrivalRow)
                .Where(block => block.Role != Garden || column == 0)
                .Where(block => quayside || landLeft - 1 >= Owed(block))
                .OrderBy(block => Draw(identity, $"cell/{column}/{row}/{block.Key}"));

            int WaterfrontOwed(TownBlock block) =>
                (mill && mills == 0 && !Mill(block) ? 1 : 0)
                + (needsWaterfrontOffice && !ReckoningOffice(block) ? 1 : 0);

            // The blocks still owed once this one is laid: its type's services, the market, a town's houses block, a village's yard and any owed Reckoning office.
            int Owed(TownBlock block)
            {
                int kept(string service) => services(service) + block.Buildings.Count(building => building.Service == service);
                int missing = Services.Count(service => kept(service) < LeastKept(shape.Kind, service));
                int unserved = Math.Max(0, LeastServed(shape.Kind) - Services.Sum(kept));
                return Math.Max(missing, unserved) + (wantMarket && markets == 0 && block.Role != Market ? 1 : 0)
                    + (wantHouses && houses == 0 && block.Role != Houses ? 1 : 0)
                    + (wantYard && yards == 0 && block.Role != Yard ? 1 : 0)
                    + (office && offices == 0 && !ReckoningOffice(block) ? 1 : 0);
            }
        }

        bool Fits(TownBlock block, int column, int row)
        {
            bool waterfront = column == columns - 1;
            if (rural)
            {
                // A village's mill yard (#11487) is the one block it lays with a water side: east, on a waterfront beside its water.
                bool millSide = waterfront && !shape.Inland && Mill(block);
                if (block.Edges.Any(edge => edge.Value is BlockEdge.Rim || (edge.Value is BlockEdge.Water && !(millSide && edge.Key == BlockSide.East))))
                    return false;
                if (waterfront && !shape.Inland && block.Edges[BlockSide.East] == BlockEdge.Street) return false;
            }
            else
            {
                if (waterfront ? block.Edges[BlockSide.East] != BlockEdge.Water : block.Edges.Values.Any(edge => edge is BlockEdge.Water or BlockEdge.Rim))
                    return false;
                if (waterfront && block.Edges.Any(edge => edge.Key != BlockSide.East && edge.Value is BlockEdge.Water or BlockEdge.Rim)) return false;
            }

            TownBlock? Neighbour(int c, int r) => c < 0 || r < 0 || c >= columns || r >= rows ? null : chosen[(c * rows) + r];
            if (Neighbour(column + 1, row) is TownBlock east && east.Edges[BlockSide.West] != block.Edges[BlockSide.East]) return false;
            if (Neighbour(column - 1, row) is TownBlock west && west.Edges[BlockSide.East] != block.Edges[BlockSide.West]) return false;
            if (Neighbour(column, row + 1) is TownBlock south && south.Edges[BlockSide.North] != block.Edges[BlockSide.South]) return false;
            if (Neighbour(column, row - 1) is TownBlock north && north.Edges[BlockSide.South] != block.Edges[BlockSide.North]) return false;
            return true;
        }
    }

    private static PlanCell Cell(string variant) => PlanCell.Parse(variant);

    /// <summary>
    /// Every turn and flip of every square block that still passes the block validator, by its variant key: what the rules lay from.
    /// A turned block's roles and slots stay its own; only quays keep to the turns that leave their water to the east.
    /// </summary>
    internal static IReadOnlyDictionary<string, TownBlock> VariantsOf(IReadOnlyDictionary<string, TownBlock> blocks, IReadOnlyDictionary<string, KitPiece> kit,
        ICollection<string> services, IReadOnlyDictionary<string, TownInterior>? interiors = null)
    {
        Dictionary<string, TownBlock> variants = [];
        foreach (TownBlock block in blocks.Values.OrderBy(block => block.Key, StringComparer.Ordinal))
            foreach (bool flip in new[] { false, true })
                foreach (int turn in new[] { 0, 90, 180, 270 })
                {
                    if (block.Wide != block.Deep && (turn != 0 || flip)) continue;
                    TownBlock turned = block.Turned(turn, flip);
                    bool waterEast = turned.Edges.All(edge => edge.Value != BlockEdge.Water || edge.Key == BlockSide.East);
                    if (waterEast && turned.Problems(kit, services, interiors).Count == 0) variants[turned.Key] = turned;
                }

        return variants;
    }

    /// <summary>
    /// A stable draw for a purpose, not System.HashCode (which varies by process): FNV-1a keys mixed by SplitMix64's finaliser, as
    /// <see cref="TownSite"/> draws.
    /// </summary>
    internal static ulong Draw(ulong identity, string purpose)
    {
        ulong mixed = unchecked(identity + (Hash(purpose) * MixGolden));
        mixed = unchecked((mixed ^ (mixed >> 30)) * MixFirst);
        mixed = unchecked((mixed ^ (mixed >> 27)) * MixSecond);
        return mixed ^ (mixed >> 31);
    }

    internal static ulong Hash(string text)
    {
        ulong hash = HashBasis;
        foreach (char c in text) hash = unchecked((hash ^ c) * HashPrime);
        return hash;
    }

    /// <summary>Where a point of a cell's block (metres from its north-west corner) stands in the town's frame (along, across).</summary>
    internal static Vector2 InFrame(TownGround ground, int column, int row, Vector2 local) =>
        new((float)(ground.Landward + (column * TownGround.BlockMetres) + local.X), (float)(ground.Grid.AcrossMin + (row * TownGround.BlockMetres) + local.Y));
}
