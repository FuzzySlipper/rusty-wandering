using System.Globalization;
using System.Numerics;
using CraftSurvive.Game.Modules.Towns;
using CraftSurvive.Game.Modules.WorldGen;

namespace CraftSurvive.Game.Modules.People;

/// <summary>Semantic kind of town activity anchor extracted from <see cref="TownSite"/> geometry (#11639).</summary>
internal enum TownAnchorKind
{
    HomeDoor,
    Counter,
    WorkPost,
    InnDoor,
    MarketSpot,
    Quay,
    GardenSpot,
    Shrine,
    StreetStroll,
}

/// <summary>
/// One deterministic world-space activity spot in a settlement (#11639): a building doorway, counter keeper post,
/// workplace porch, quay spot, garden lane, or street stroll point, with facing yaw in radians.
/// </summary>
internal sealed record TownAnchor(
    string Id,
    TownAnchorKind Kind,
    (double X, double Y, double Z) WorldPos,
    float YawRadians,
    int Column,
    int Row,
    string Slot,
    string? Service,
    bool Covered,
    string? ContainerKey = null);

/// <summary>
/// All semantic activity anchors extracted deterministically from one <see cref="TownSite"/> (#11639).
/// Requires no hardcoded per-town coordinates: every building doorway and work post reads directly from
/// <c>content/game/towns/kit.json</c> (<see cref="KitPiece.Entrance"/> and <see cref="KitPiece.Keeper"/>), and street,
/// market, quay, and garden spots sample the walkable 2 m <see cref="TownBlock.Ground"/> tile grid.
/// </summary>
internal sealed class TownAnchorSet
{
    private readonly Dictionary<string, TownAnchor> homeDoors = new(StringComparer.Ordinal);
    private readonly Dictionary<string, BuildingWorkBase> workAnchors = new(StringComparer.Ordinal);
    private readonly Dictionary<TownAnchorKind, TownAnchor[]> byKind;

    private const float SecondaryWorkLateralStepMetres = 1.35f;
    private const float SecondaryWorkForwardStepMetres = 0.35f;
    private const float CounterAssistantDoorStepMetres = 0.55f;

    internal TownAnchorSet(
        string settlementKey,
        TownAnchor fallbackArrival,
        IReadOnlyList<TownAnchor> all,
        IReadOnlyDictionary<string, TownAnchor> homeDoorMap,
        IReadOnlyDictionary<string, BuildingWorkBase> workAnchorMap)
    {
        SettlementKey = settlementKey;
        FallbackArrival = fallbackArrival;
        All = all;
        foreach ((string key, TownAnchor anchor) in homeDoorMap) homeDoors[key] = anchor;
        foreach ((string key, BuildingWorkBase work) in workAnchorMap) workAnchors[key] = work;
        byKind = Enum.GetValues<TownAnchorKind>()
            .ToDictionary(kind => kind, kind => all.Where(a => a.Kind == kind).OrderBy(a => a.Id, StringComparer.Ordinal).ToArray());
    }

    internal string SettlementKey { get; }
    internal TownAnchor FallbackArrival { get; }
    internal IReadOnlyList<TownAnchor> All { get; }

    internal IReadOnlyList<TownAnchor> ByKind(TownAnchorKind kind) => byKind[kind];

    /// <summary>The doorway anchor of a resident's home building, falling back to the town arrival spot if missing.</summary>
    internal TownAnchor HomeDoorFor(PersonAnchorRef home) =>
        homeDoors.TryGetValue(BaseBuildingKey(home), out TownAnchor? door) ? door : FallbackArrival;

    /// <summary>
    /// The workplace anchor for a resident's work assignment (counter, work post, quay, or garden spot).
    /// Distinct <see cref="PersonAnchorRef.PostId"/>s on the same building resolve to distinct grounded standing slots
    /// so multi-post buildings (e.g. inn keeper + tavern hands, two millwrights) never overlap (#11639).
    /// </summary>
    internal TownAnchor? WorkAnchorFor(PersonAnchorRef? work, ulong seedKey)
    {
        if (work is null) return null;
        if (workAnchors.TryGetValue(BaseBuildingKey(work), out BuildingWorkBase? exact))
            return ResolveBuildingWorkSlot(exact, work);

        if (string.Equals(work.ContainerKey, "block.yard", StringComparison.Ordinal))
        {
            int postSlot = WorkPostSlotIndex(work.PostId, work.ContainerKey);
            bool gardenPost = work.PostId is not null && work.PostId.StartsWith("garden", StringComparison.Ordinal);
            if (gardenPost)
            {
                TownAnchor[] gardenInCell = [.. byKind[TownAnchorKind.GardenSpot].Where(a => a.Column == work.Column && a.Row == work.Row)];
                if (gardenInCell.Length > 0) return gardenInCell[(int)((seedKey + (ulong)postSlot) % (ulong)gardenInCell.Length)];
                if (byKind[TownAnchorKind.GardenSpot].Length > 0) return byKind[TownAnchorKind.GardenSpot][(int)((seedKey + (ulong)postSlot) % (ulong)byKind[TownAnchorKind.GardenSpot].Length)];
            }

            TownAnchor[] yardPostsInCell = [.. byKind[TownAnchorKind.WorkPost].Where(a => a.Column == work.Column && a.Row == work.Row && IsOutdoorYardWorkPost(a))];
            if (yardPostsInCell.Length > 0) return yardPostsInCell[(int)((seedKey + (ulong)postSlot) % (ulong)yardPostsInCell.Length)];
            TownAnchor[] anyWorkInCell = [.. byKind[TownAnchorKind.WorkPost].Where(a => a.Column == work.Column && a.Row == work.Row)];
            if (anyWorkInCell.Length > 0) return anyWorkInCell[(int)((seedKey + (ulong)postSlot) % (ulong)anyWorkInCell.Length)];
            TownAnchor[] yardPostsTown = [.. byKind[TownAnchorKind.WorkPost].Where(IsOutdoorYardWorkPost)];
            if (yardPostsTown.Length > 0) return yardPostsTown[(int)((seedKey + (ulong)postSlot) % (ulong)yardPostsTown.Length)];
        }

        TownAnchorKind? blockKind = work.ContainerKey switch
        {
            "block.quay" => TownAnchorKind.Quay,
            "block.garden" => TownAnchorKind.GardenSpot,
            _ => null,
        };
        if (blockKind is TownAnchorKind kind)
        {
            int postSlot = WorkPostSlotIndex(work.PostId, work.ContainerKey);
            TownAnchor[] inCell = [.. byKind[kind].Where(a => a.Column == work.Column && a.Row == work.Row)];
            if (inCell.Length > 0) return inCell[(int)((seedKey + (ulong)postSlot) % (ulong)inCell.Length)];
            if (byKind[kind].Length > 0) return byKind[kind][(int)((seedKey + (ulong)postSlot) % (ulong)byKind[kind].Length)];
        }

        return null;
    }

    private static TownAnchor ResolveBuildingWorkSlot(BuildingWorkBase workBase, PersonAnchorRef work)
    {
        int slotIndex = WorkPostSlotIndex(work.PostId, work.ContainerKey);
        if (slotIndex == 0)
            return workBase.Primary;

        // Place secondary posts at grounded lateral positions along the building's frontage (outside counter for counter shops).
        int ring = (slotIndex + 1) / 2;
        float side = (slotIndex % 2) == 1 ? 1f : -1f;
        Vector3 anchorLocal = workBase.Counter
            ? workBase.DoorLocal + new Vector3(0f, 0f, CounterAssistantDoorStepMetres)
            : workBase.WorkLocal;
        Vector3 offsetLocal = new(
            anchorLocal.X + (side * ring * SecondaryWorkLateralStepMetres),
            0f,
            anchorLocal.Z + (SecondaryWorkForwardStepMetres * ((ring - 1) * 0.5f + 0.25f)));
        (double X, double Y, double Z) slotWorld = TownAnchors.TransformPoint(workBase.Origin, workBase.Turn, offsetLocal);
        string postSuffix = string.IsNullOrWhiteSpace(work.PostId)
            ? string.Create(CultureInfo.InvariantCulture, $"post-{slotIndex}")
            : work.PostId;
        return workBase.Primary with
        {
            Id = $"{workBase.Primary.Id}/{postSuffix}",
            WorldPos = slotWorld,
            Covered = workBase.Counter ? false : workBase.Primary.Covered,
        };
    }

    internal TownAnchor? FindWorkSlot(string slotName)
    {
        if (string.IsNullOrWhiteSpace(slotName)) return null;
        foreach (BuildingWorkBase workBase in workAnchors.Values)
            if (string.Equals(workBase.Primary.Slot, slotName, StringComparison.Ordinal))
                return workBase.Primary;
        return null;
    }

    internal static int WorkPostSlotIndex(string? postId, string containerKey)
    {
        if (string.IsNullOrWhiteSpace(postId)
            || string.Equals(postId, "keeper", StringComparison.Ordinal)
            || string.Equals(postId, "chief", StringComparison.Ordinal)
            || string.Equals(postId, "reckoner", StringComparison.Ordinal))
            return 0;

        bool hasPrimaryKeeperPost = string.Equals(containerKey, "service.inn", StringComparison.Ordinal)
            || string.Equals(containerKey, "shop.trading-house", StringComparison.Ordinal)
            || containerKey.StartsWith("shop.", StringComparison.Ordinal)
            || containerKey.StartsWith("stall.", StringComparison.Ordinal)
            || containerKey.StartsWith("office.", StringComparison.Ordinal)
            || string.Equals(containerKey, "office", StringComparison.Ordinal);

        if (string.Equals(postId, "assistant", StringComparison.Ordinal))
            return 1;

        if (string.Equals(postId, "clerk", StringComparison.Ordinal))
            return 2;

        int dash = postId.LastIndexOf('-');
        if (dash >= 0 && int.TryParse(postId[(dash + 1)..], NumberStyles.Integer, CultureInfo.InvariantCulture, out int suffix) && suffix >= 0)
            return hasPrimaryKeeperPost ? suffix + 1 : suffix;

        return hasPrimaryKeeperPost ? 1 : 0;
    }

    internal static bool IsOutdoorYardWorkPost(TownAnchor anchor) =>
        anchor.Kind == TownAnchorKind.WorkPost
        && !anchor.Covered
        && (anchor.Id.Contains(":yard-", StringComparison.Ordinal) || string.Equals(anchor.Slot, "barn", StringComparison.Ordinal));

    internal static string BaseBuildingKey(PersonAnchorRef anchor) =>
        string.Create(CultureInfo.InvariantCulture, $"{anchor.Column},{anchor.Row}/{anchor.Slot}");

    internal sealed record BuildingWorkBase(
        TownAnchor Primary,
        (double X, double Y, double Z) Origin,
        Quaternion Turn,
        Vector3 DoorLocal,
        Vector3 WorkLocal,
        bool Counter);
}

/// <summary>Extracts <see cref="TownAnchorSet"/> from a stood <see cref="TownSite"/> and <see cref="TownContent"/> (#11639).</summary>
internal static class TownAnchors
{
    private const int StrollTileStride = 3;
    private const int QuayGardenTileStride = 4;
    private const float DoorStepOutMetres = 0.35f;
    // Office fronts reuse house kits. The outer tread ends 0.90 m
    // from the wall, beyond the ordinary 0.75 m keeper marker.
    private const float OfficeStandOffMetres = 0.55f;
    private const float ShopGatheringForwardMetres = 1.6f;
    private const float ShopGatheringLateralMetres = 1.25f;
    private const float KitchenGardenMinSpacingMetres = 3.2f;
    private const float YardWorkMinSpacingMetres = 3.2f;
    private const float YardMarketMinSpacingMetres = 4.5f;
    private const int MaxYardMarketSpotsPerBlock = 3;
    private const float PropStandClearanceMetres = 0.55f;
    private const float PropOverlapMarginMetres = 0.25f;

    internal static TownAnchorSet Build(TownSite site, TownContent content, double drawnGroundOffset = 0)
    {
        ArgumentNullException.ThrowIfNull(site);
        ArgumentNullException.ThrowIfNull(content);

        TownGround ground = site.Settlement.Ground;
        TownFrame frame = site.Frame;
        double frameYaw = Math.Atan2(-frame.FacingZ, frame.FacingX);

        (double ax, double az) = site.Arrival;
        double ay = ground.NearestLevel(ax, az) + drawnGroundOffset;
        TownAnchor arrival = new("arrival", TownAnchorKind.StreetStroll, (ax, ay, az), (float)frameYaw,
            site.Plan.ArrivalColumn, site.Plan.ArrivalRow, "arrival", null, Covered: false);

        List<TownAnchor> all = [];
        Dictionary<string, TownAnchor> homeDoors = new(StringComparer.Ordinal);
        Dictionary<string, TownAnchorSet.BuildingWorkBase> workAnchors = new(StringComparer.Ordinal);

        foreach ((int column, int row, PlanCell cell) in site.Plan.All().OrderBy(item => item.Column).ThenBy(item => item.Row))
        {
            TownBlock block = content.Variants[cell.Variant];
            double blockLevel = ground.Grid.Level(column, row) + drawnGroundOffset;

            foreach (BlockBuilding building in block.Buildings.OrderBy(b => b.Slot, StringComparer.Ordinal))
            {
                if (building.Type == TownBlock.LotType) continue;
                if (!site.Plan.Fills.TryGetValue((column, row, building.Slot), out string? fill) || !content.Kit.TryGetValue(fill, out KitPiece? kit))
                    continue;
                if (kit.Lot) continue;

                Vector2 inTown = TownPlanner.InFrame(ground, column, row, building.At);
                Quaternion turn = frame.Turn(building.Yaw);
                (double ox, _, double oz) = frame.World(new(inTown.X, 0, inTown.Y));
                (double X, double Y, double Z) origin = (ox, blockLevel, oz);
                float worldYaw = NormalizeRadians((float)(frameYaw + (building.Yaw * Math.PI / 180.0)));
                string buildingKey = string.Create(CultureInfo.InvariantCulture, $"{column},{row}/{building.Slot}");
                string containerKey = TownWorkplaces.ContainerKeyFor(building, fill);

                // Project kit.Entrance onto the building floor (Y = 0), matching TownStanding's doorway ground convention (#11639).
                Vector3 doorLocal = kit.Entrance is Vector3 entrance
                    ? entrance with { Y = 0f }
                    : Vector3.UnitZ * DoorStepOutMetres;
                (double X, double Y, double Z) doorWorld = TransformPoint(origin, turn, doorLocal);

                // Every non-lot building with an entrance yields a doorway anchor; inn doors register as InnDoor and chapels as Shrine.
                if (building.Type is "house" or "service" or "shop" or "office" or "workshop" or "chapel")
                {
                    TownAnchor door = new($"door:{buildingKey}", TownAnchorKind.HomeDoor, doorWorld, worldYaw,
                        column, row, building.Slot, building.Service, Covered: false, ContainerKey: containerKey);
                    all.Add(door);
                    homeDoors[buildingKey] = door;
                }

                if (string.Equals(building.Service, "inn", StringComparison.Ordinal))
                {
                    all.Add(new TownAnchor($"inn:{buildingKey}", TownAnchorKind.InnDoor, doorWorld, worldYaw,
                        column, row, building.Slot, building.Service, Covered: true, ContainerKey: containerKey));
                }

                if (string.Equals(building.Type, "chapel", StringComparison.Ordinal))
                {
                    all.Add(new TownAnchor($"shrine:{buildingKey}", TownAnchorKind.Shrine, doorWorld, worldYaw,
                        column, row, building.Slot, building.Service, Covered: true, ContainerKey: containerKey));
                }

                // Counter and workplace posts use kit.Keeper (grounded at Y = 0) when present, else grounded doorway.
                if (building.Service is not null || building.Type is "mill" or "barn" or "shop" or "stall" or "office" or "workshop" or "chapel")
                {
                    Vector3 workLocal = kit.Keeper is Vector3 keeper ? keeper with { Y = 0f } : doorLocal;
                    if (building.Type == "office" && !kit.Counter)
                        workLocal.Z += OfficeStandOffMetres;
                    (double X, double Y, double Z) workWorld = TransformPoint(origin, turn, workLocal);
                    TownAnchorKind workKind = kit.Counter ? TownAnchorKind.Counter : TownAnchorKind.WorkPost;
                    bool covered = kit.Counter
                        || string.Equals(building.Service, "inn", StringComparison.Ordinal)
                        || building.Type is "shop" or "mill" or "office" or "workshop" or "chapel";
                    TownAnchor workAnchor = new($"work:{buildingKey}", workKind, workWorld, worldYaw,
                        column, row, building.Slot, building.Service, Covered: covered, ContainerKey: containerKey);
                    all.Add(workAnchor);
                    workAnchors[buildingKey] = new TownAnchorSet.BuildingWorkBase(workAnchor, origin, turn, doorLocal, workLocal, kit.Counter);

                    if (building.Type == "stall" || string.Equals(block.Role, TownPlanner.Market, StringComparison.Ordinal))
                    {
                        all.Add(new TownAnchor($"market:{buildingKey}", TownAnchorKind.MarketSpot, doorWorld, NormalizeRadians(worldYaw + MathF.PI),
                            column, row, building.Slot, building.Service, Covered: false));
                    }
                    else if (string.Equals(building.Service, TownPlanner.Provisioner, StringComparison.Ordinal)
                        || string.Equals(building.Type, "barn", StringComparison.Ordinal))
                    {
                        // Village stores, trading posts, and farmstead barns act as natural rural trade/gathering spots (#11709).
                        AddBuildingFrontGatheringSpots(block, content, column, row, building, origin, turn, doorLocal, worldYaw, all);
                    }
                }
            }

            // Sample walkable block tiles for streets, markets, quays, gardens, and authored kitchen gardens/yard spots (#11709).
            SampleBlockTiles(block, content, column, row, ground, frame, blockLevel, (float)frameYaw, all);
            SamplePropWorkPosts(block, content, column, row, ground, frame, blockLevel, (float)frameYaw, all);
        }

        // Ensure every town has at least one StreetStroll and one Shrine anchor (quiet yard/garden/inn/arrival spot).
        if (!all.Any(a => a.Kind == TownAnchorKind.StreetStroll))
            all.Add(arrival);

        TownAnchor shrineBase = all.FirstOrDefault(a => a.Kind == TownAnchorKind.GardenSpot)
            ?? all.FirstOrDefault(a => a.Kind == TownAnchorKind.InnDoor)
            ?? all.FirstOrDefault(a => a.Kind == TownAnchorKind.MarketSpot)
            ?? arrival;
        all.Add(shrineBase with { Id = $"shrine:{site.Key}", Kind = TownAnchorKind.Shrine, Covered = false });

        return new TownAnchorSet(site.Key, arrival, all, homeDoors, workAnchors);
    }

    private static void AddBuildingFrontGatheringSpots(
        TownBlock block,
        TownContent content,
        int column,
        int row,
        BlockBuilding building,
        (double X, double Y, double Z) origin,
        Quaternion turn,
        Vector3 doorLocal,
        float worldYaw,
        List<TownAnchor> target)
    {
        float[] laterals = string.Equals(building.Type, "barn", StringComparison.Ordinal)
            ? [0f]
            : [-ShopGatheringLateralMetres, ShopGatheringLateralMetres];
        string buildingKey = string.Create(CultureInfo.InvariantCulture, $"{column},{row}/{building.Slot}");
        float facingBuildingYaw = NormalizeRadians(worldYaw + MathF.PI);

        for (int i = 0; i < laterals.Length; i++)
        {
            Vector3 localOffset = new(doorLocal.X + laterals[i], 0f, doorLocal.Z + ShopGatheringForwardMetres);
            Vector2 inBlock = TownBlock.Place(building.At, building.Yaw, new Vector2(localOffset.X, localOffset.Z));
            if (!IsClearWalkableBlockPoint(block, content, inBlock)) continue;
            (double X, double Y, double Z) worldPos = TransformPoint(origin, turn, localOffset);
            string id = laterals.Length == 1
                ? $"market:{buildingKey}"
                : string.Create(CultureInfo.InvariantCulture, $"market:{buildingKey}:g{i}");
            target.Add(new TownAnchor(id, TownAnchorKind.MarketSpot, worldPos, facingBuildingYaw,
                column, row, building.Slot, building.Service, Covered: false));
        }
    }

    private static void SamplePropWorkPosts(
        TownBlock block,
        TownContent content,
        int column,
        int row,
        TownGround ground,
        TownFrame frame,
        double blockLevel,
        float frameYaw,
        List<TownAnchor> target)
    {
        bool isWorkYardBlock = string.Equals(block.Role, TownPlanner.Yard, StringComparison.Ordinal)
            || string.Equals(block.Role, "farm", StringComparison.Ordinal)
            || string.Equals(block.Role, "post", StringComparison.Ordinal)
            || string.Equals(block.Role, TownPlanner.Provisioner, StringComparison.Ordinal);

        List<Vector2> placedInBlock = [];
        int index = 0;

        // Probe cutting-table and hayrick first (primary craft/farm stations), then yard crates/sacks.
        foreach (BlockPiece piece in block.Pieces
            .OrderBy(p => p.Piece is "cutting-table" or "hayrick" ? 0 : 1)
            .ThenBy(p => p.At.X)
            .ThenBy(p => p.At.Y))
        {
            bool isPrimaryStation = piece.Piece is "cutting-table" or "hayrick";
            bool isCargoStation = isWorkYardBlock && piece.Piece is "crates" or "sacks";
            if (!isPrimaryStation && !isCargoStation) continue;
            if (!content.Kit.TryGetValue(piece.Piece, out KitPiece? kit)) continue;

            float radius = MathF.Max(
                MathF.Max(MathF.Abs(kit.Min.X), MathF.Abs(kit.Max.X)),
                MathF.Max(MathF.Abs(kit.Min.Z), MathF.Abs(kit.Max.Z)));
            float standDist = radius + PropStandClearanceMetres;

            Vector2? standInBlock = FindClearPointAround(block, content, piece.At, standDist);
            if (standInBlock is not Vector2 spot) continue;

            if (!isPrimaryStation && placedInBlock.Any(existing => Vector2.Distance(existing, spot) < YardWorkMinSpacingMetres))
                continue;

            placedInBlock.Add(spot);
            Vector2 inTown = TownPlanner.InFrame(ground, column, row, spot);
            (double wx, _, double wz) = frame.World(new(inTown.X, 0, inTown.Y));
            Vector2 toProp = piece.At - spot;
            Vector3 worldDir = frame.Direction(new Vector3(toProp.X, 0f, toProp.Y));
            float yaw = worldDir.LengthSquared() > 1e-4f
                ? NormalizeRadians(MathF.Atan2(worldDir.X, worldDir.Z))
                : frameYaw;

            target.Add(new TownAnchor(
                string.Create(CultureInfo.InvariantCulture, $"work:{column},{row}:yard-{index}/{piece.Piece}"),
                TownAnchorKind.WorkPost,
                (wx, blockLevel, wz),
                yaw,
                column,
                row,
                string.Create(CultureInfo.InvariantCulture, $"yard-{index}"),
                null,
                Covered: false));
            index++;
        }
    }

    private static Vector2? FindClearPointAround(TownBlock block, TownContent content, Vector2 center, float distance)
    {
        // Try 8 directions preferring open Yard/Lane/Street tiles clear of buildings and solid props.
        Vector2[] dirs =
        [
            new(0f, 1f), new(0f, -1f), new(1f, 0f), new(-1f, 0f),
            new(0.7071f, 0.7071f), new(-0.7071f, 0.7071f), new(0.7071f, -0.7071f), new(-0.7071f, -0.7071f),
        ];

        Vector2? fallback = null;
        foreach (Vector2 dir in dirs)
        {
            Vector2 candidate = center + (dir * distance);
            if (!IsClearWalkableBlockPoint(block, content, candidate)) continue;
            BlockTile? tile = TileAt(block, candidate);
            if (tile is BlockTile.Yard) return candidate;
            fallback ??= candidate;
        }

        return fallback;
    }

    private static void SampleBlockTiles(
        TownBlock block,
        TownContent content,
        int column,
        int row,
        TownGround ground,
        TownFrame frame,
        double blockLevel,
        float frameYaw,
        List<TownAnchor> target)
    {
        int rows = block.Ground.GetLength(0);
        int cols = block.Ground.GetLength(1);
        bool isQuay = string.Equals(block.Role, TownPlanner.Quay, StringComparison.Ordinal);
        bool isGarden = string.Equals(block.Role, TownPlanner.Garden, StringComparison.Ordinal);
        bool isMarket = string.Equals(block.Role, TownPlanner.Market, StringComparison.Ordinal);
        bool isYard = string.Equals(block.Role, TownPlanner.Yard, StringComparison.Ordinal);

        List<Vector2> kitchenGardensPlaced = [];
        List<Vector2> yardMarketsPlaced = [];

        for (int ty = 1; ty < rows - 1; ty++)
        {
            for (int tx = 1; tx < cols - 1; tx++)
            {
                BlockTile tile = block.Ground[ty, tx];
                if (tile is not (BlockTile.Street or BlockTile.Lane or BlockTile.Yard)) continue;

                Vector2 localInBlock = new((tx + 0.5f) * TownBlock.TileMetres, (ty + 0.5f) * TownBlock.TileMetres);
                if (OverlapsBuildingFootprint(block, localInBlock)) continue;

                Vector2 inTown = TownPlanner.InFrame(ground, column, row, localInBlock);
                (double wx, _, double wz) = frame.World(new(inTown.X, 0, inTown.Y));
                (double X, double Y, double Z) pos = (wx, blockLevel, wz);

                if (isQuay && tx % QuayGardenTileStride == 1 && ty % QuayGardenTileStride == 1)
                {
                    target.Add(new TownAnchor(
                        string.Create(CultureInfo.InvariantCulture, $"quay:{column},{row}:{tx},{ty}"),
                        TownAnchorKind.Quay, pos, frameYaw, column, row, block.Role, null, Covered: false));
                }
                else if (isGarden && tx % QuayGardenTileStride == 1 && ty % QuayGardenTileStride == 1)
                {
                    target.Add(new TownAnchor(
                        string.Create(CultureInfo.InvariantCulture, $"garden:{column},{row}:{tx},{ty}"),
                        TownAnchorKind.GardenSpot, pos, frameYaw, column, row, block.Role, null, Covered: false));
                }
                else if (isMarket && tile is BlockTile.Street or BlockTile.Yard && tx % StrollTileStride == 1 && ty % StrollTileStride == 1)
                {
                    target.Add(new TownAnchor(
                        string.Create(CultureInfo.InvariantCulture, $"market:{column},{row}:{tx},{ty}"),
                        TownAnchorKind.MarketSpot, pos, frameYaw, column, row, block.Role, null, Covered: false));
                }
                else if (!isGarden && tile is BlockTile.Yard or BlockTile.Lane
                    && AdjacentGardenDirection(block, tx, ty) is Vector2 toGarden
                    && !OverlapsPropFootprint(block, content, localInBlock)
                    && kitchenGardensPlaced.All(existing => Vector2.Distance(existing, localInBlock) >= KitchenGardenMinSpacingMetres))
                {
                    // Authored kitchen gardens inside village, hamlet, farmstead, and town blocks (#11709):
                    // stand on the clear walkable strip just outside the wattle fence facing the beds.
                    kitchenGardensPlaced.Add(localInBlock);
                    Vector3 worldDir = frame.Direction(new Vector3(toGarden.X, 0f, toGarden.Y));
                    float gardenYaw = worldDir.LengthSquared() > 1e-4f
                        ? NormalizeRadians(MathF.Atan2(worldDir.X, worldDir.Z))
                        : frameYaw;
                    target.Add(new TownAnchor(
                        string.Create(CultureInfo.InvariantCulture, $"garden:{column},{row}:{tx},{ty}"),
                        TownAnchorKind.GardenSpot, pos, gardenYaw, column, row, block.Role, null, Covered: false));
                }

                // Village working yards double as informal commons / gathering grounds when no market block exists (#11709).
                if (isYard && tile == BlockTile.Yard
                    && yardMarketsPlaced.Count < MaxYardMarketSpotsPerBlock
                    && AdjacentToTile(block, tx, ty, BlockTile.Lane)
                    && !OverlapsPropFootprint(block, content, localInBlock)
                    && yardMarketsPlaced.All(existing => Vector2.Distance(existing, localInBlock) >= YardMarketMinSpacingMetres))
                {
                    yardMarketsPlaced.Add(localInBlock);
                    target.Add(new TownAnchor(
                        string.Create(CultureInfo.InvariantCulture, $"market:{column},{row}:{tx},{ty}"),
                        TownAnchorKind.MarketSpot, pos, frameYaw, column, row, block.Role, null, Covered: false));
                }

                if (tile is BlockTile.Street or BlockTile.Lane && tx % StrollTileStride == 1 && ty % StrollTileStride == 1)
                {
                    target.Add(new TownAnchor(
                        string.Create(CultureInfo.InvariantCulture, $"stroll:{column},{row}:{tx},{ty}"),
                        TownAnchorKind.StreetStroll, pos, frameYaw, column, row, block.Role, null, Covered: false));
                }
            }
        }
    }

    private static Vector2? AdjacentGardenDirection(TownBlock block, int tx, int ty)
    {
        int rows = block.Ground.GetLength(0);
        int cols = block.Ground.GetLength(1);
        (int Dx, int Dy)[] dirs = [(1, 0), (-1, 0), (0, 1), (0, -1)];
        foreach ((int dx, int dy) in dirs)
        {
            int nx = tx + dx, ny = ty + dy;
            if (nx >= 0 && nx < cols && ny >= 0 && ny < rows && block.Ground[ny, nx] == BlockTile.Garden)
                return new Vector2(dx, dy);
        }

        return null;
    }

    private static bool AdjacentToTile(TownBlock block, int tx, int ty, BlockTile kind)
    {
        int rows = block.Ground.GetLength(0);
        int cols = block.Ground.GetLength(1);
        (int Dx, int Dy)[] dirs = [(1, 0), (-1, 0), (0, 1), (0, -1)];
        foreach ((int dx, int dy) in dirs)
        {
            int nx = tx + dx, ny = ty + dy;
            if (nx >= 0 && nx < cols && ny >= 0 && ny < rows && block.Ground[ny, nx] == kind)
                return true;
        }

        return false;
    }

    private static bool IsClearWalkableBlockPoint(TownBlock block, TownContent content, Vector2 point)
    {
        if (point.X < 1f || point.Y < 1f || point.X > block.Width - 1f || point.Y > block.Depth - 1f)
            return false;
        BlockTile? tile = TileAt(block, point);
        if (tile is not (BlockTile.Street or BlockTile.Lane or BlockTile.Yard))
            return false;
        return !OverlapsBuildingFootprint(block, point) && !OverlapsPropFootprint(block, content, point);
    }

    private static BlockTile? TileAt(TownBlock block, Vector2 point)
    {
        int tx = (int)MathF.Floor(point.X / TownBlock.TileMetres);
        int ty = (int)MathF.Floor(point.Y / TownBlock.TileMetres);
        if (tx < 0 || ty < 0 || tx >= block.Ground.GetLength(1) || ty >= block.Ground.GetLength(0))
            return null;
        return block.Ground[ty, tx];
    }

    private static bool OverlapsPropFootprint(TownBlock block, TownContent content, Vector2 point)
    {
        foreach (BlockPiece p in block.Pieces)
        {
            if (!content.Kit.TryGetValue(p.Piece, out KitPiece? kit)) continue;
            Vector2 delta = point - p.At;
            float yaw = -p.Yaw * MathF.PI / 180f;
            float cos = MathF.Cos(yaw), sin = MathF.Sin(yaw);
            float lx = (delta.X * cos) + (delta.Y * sin);
            float lz = (-delta.X * sin) + (delta.Y * cos);
            if (lx >= kit.Min.X - PropOverlapMarginMetres && lx <= kit.Max.X + PropOverlapMarginMetres
                && lz >= kit.Min.Z - PropOverlapMarginMetres && lz <= kit.Max.Z + PropOverlapMarginMetres)
                return true;
        }

        return false;
    }

    private static bool OverlapsBuildingFootprint(TownBlock block, Vector2 point)
    {
        foreach (BlockBuilding b in block.Buildings)
        {
            float halfW = (b.Footprint.X * 0.5f) + 0.6f;
            float halfD = (b.Footprint.Y * 0.5f) + 0.6f;
            Vector2 delta = point - b.At;
            float yaw = -b.Yaw * MathF.PI / 180f;
            float cos = MathF.Cos(yaw), sin = MathF.Sin(yaw);
            float lx = (delta.X * cos) + (delta.Y * sin);
            float lz = (-delta.X * sin) + (delta.Y * cos);
            if (MathF.Abs(lx) <= halfW && MathF.Abs(lz) <= halfD) return true;
        }

        return false;
    }

    internal static (double X, double Y, double Z) TransformPoint((double X, double Y, double Z) origin, Quaternion turn, Vector3 local)
    {
        Vector3 rotated = Vector3.Transform(local, turn);
        return (origin.X + rotated.X, origin.Y + rotated.Y, origin.Z + rotated.Z);
    }

    private static float NormalizeRadians(float radians)
    {
        float twoPi = MathF.PI * 2f;
        float wrapped = radians % twoPi;
        return wrapped < 0f ? wrapped + twoPi : wrapped;
    }
}
