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
    bool Covered);

/// <summary>
/// All semantic activity anchors extracted deterministically from one <see cref="TownSite"/> (#11639).
/// Requires no hardcoded per-town coordinates: every building doorway and work post reads directly from
/// <c>content/game/towns/kit.json</c> (<see cref="KitPiece.Entrance"/> and <see cref="KitPiece.Keeper"/>), and street,
/// market, quay, and garden spots sample the walkable 2 m <see cref="TownBlock.Ground"/> tile grid.
/// </summary>
internal sealed class TownAnchorSet
{
    private readonly Dictionary<string, TownAnchor> homeDoors = new(StringComparer.Ordinal);
    private readonly Dictionary<string, TownAnchor> workAnchors = new(StringComparer.Ordinal);
    private readonly Dictionary<TownAnchorKind, TownAnchor[]> byKind;

    internal TownAnchorSet(
        string settlementKey,
        TownAnchor fallbackArrival,
        IReadOnlyList<TownAnchor> all,
        IReadOnlyDictionary<string, TownAnchor> homeDoorMap,
        IReadOnlyDictionary<string, TownAnchor> workAnchorMap)
    {
        SettlementKey = settlementKey;
        FallbackArrival = fallbackArrival;
        All = all;
        foreach ((string key, TownAnchor anchor) in homeDoorMap) homeDoors[key] = anchor;
        foreach ((string key, TownAnchor anchor) in workAnchorMap) workAnchors[key] = anchor;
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

    /// <summary>The workplace anchor for a resident's work assignment (counter, work post, quay, or garden spot).</summary>
    internal TownAnchor? WorkAnchorFor(PersonAnchorRef? work, ulong seedKey)
    {
        if (work is null) return null;
        if (workAnchors.TryGetValue(BaseBuildingKey(work), out TownAnchor? exact))
            return exact;

        TownAnchorKind? blockKind = work.ContainerKey switch
        {
            "block.quay" => TownAnchorKind.Quay,
            "block.garden" => TownAnchorKind.GardenSpot,
            _ => null,
        };
        if (blockKind is TownAnchorKind kind)
        {
            TownAnchor[] inCell = [.. byKind[kind].Where(a => a.Column == work.Column && a.Row == work.Row)];
            if (inCell.Length > 0) return inCell[(int)(seedKey % (ulong)inCell.Length)];
            if (byKind[kind].Length > 0) return byKind[kind][(int)(seedKey % (ulong)byKind[kind].Length)];
        }

        return null;
    }

    internal static string BaseBuildingKey(PersonAnchorRef anchor) =>
        string.Create(CultureInfo.InvariantCulture, $"{anchor.Column},{anchor.Row}/{anchor.Slot}");
}

/// <summary>Extracts <see cref="TownAnchorSet"/> from a stood <see cref="TownSite"/> and <see cref="TownContent"/> (#11639).</summary>
internal static class TownAnchors
{
    private const int StrollTileStride = 3;
    private const int QuayGardenTileStride = 4;
    private const float DoorStepOutMetres = 0.35f;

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
        Dictionary<string, TownAnchor> workAnchors = new(StringComparer.Ordinal);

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

                Vector3 doorLocal = kit.Entrance ?? Vector3.UnitZ * DoorStepOutMetres;
                (double X, double Y, double Z) doorWorld = TransformPoint(origin, turn, doorLocal);

                // Every non-lot building with an entrance yields a doorway anchor; inn doors also register as InnDoor.
                if (building.Type is "house" or "service" or "shop")
                {
                    TownAnchor door = new($"door:{buildingKey}", TownAnchorKind.HomeDoor, doorWorld, worldYaw,
                        column, row, building.Slot, building.Service, Covered: false);
                    all.Add(door);
                    homeDoors[buildingKey] = door;
                }

                if (string.Equals(building.Service, "inn", StringComparison.Ordinal))
                {
                    all.Add(new TownAnchor($"inn:{buildingKey}", TownAnchorKind.InnDoor, doorWorld, worldYaw,
                        column, row, building.Slot, building.Service, Covered: true));
                }

                // Counter and workplace posts use kit.Keeper when present, else entrance.
                if (building.Service is not null || building.Type is "mill" or "barn" or "shop" or "stall")
                {
                    Vector3 workLocal = kit.Keeper ?? doorLocal;
                    (double X, double Y, double Z) workWorld = TransformPoint(origin, turn, workLocal);
                    TownAnchorKind workKind = kit.Counter ? TownAnchorKind.Counter : TownAnchorKind.WorkPost;
                    bool covered = kit.Counter || string.Equals(building.Service, "inn", StringComparison.Ordinal) || building.Type is "shop" or "mill";
                    TownAnchor workAnchor = new($"work:{buildingKey}", workKind, workWorld, worldYaw,
                        column, row, building.Slot, building.Service, Covered: covered);
                    all.Add(workAnchor);
                    workAnchors[buildingKey] = workAnchor;

                    if (building.Type == "stall" || string.Equals(block.Role, TownPlanner.Market, StringComparison.Ordinal))
                    {
                        all.Add(new TownAnchor($"market:{buildingKey}", TownAnchorKind.MarketSpot, doorWorld, NormalizeRadians(worldYaw + MathF.PI),
                            column, row, building.Slot, building.Service, Covered: false));
                    }
                }
            }

            // Sample walkable block tiles for streets, markets, quays, and gardens.
            SampleBlockTiles(block, column, row, ground, frame, blockLevel, (float)frameYaw, all);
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

    private static void SampleBlockTiles(
        TownBlock block,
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

                if (tile is BlockTile.Street or BlockTile.Lane && tx % StrollTileStride == 1 && ty % StrollTileStride == 1)
                {
                    target.Add(new TownAnchor(
                        string.Create(CultureInfo.InvariantCulture, $"stroll:{column},{row}:{tx},{ty}"),
                        TownAnchorKind.StreetStroll, pos, frameYaw, column, row, block.Role, null, Covered: false));
                }
            }
        }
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

    private static (double X, double Y, double Z) TransformPoint((double X, double Y, double Z) origin, Quaternion turn, Vector3 local)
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
