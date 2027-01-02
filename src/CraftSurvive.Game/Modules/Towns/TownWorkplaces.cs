using System.Collections.ObjectModel;
using System.Globalization;
using RustyWorlds.Residents;
using RustyWorlds.Towns;
using WorldsBuilding = RustyWorlds.Towns.Building;

namespace CraftSurvive.Game.Modules.Towns;

/// <summary>
/// Canonical mapping between Wandering Years' town building/block containers, <see cref="RustyWorlds.Towns.Building"/>
/// workplace capacities (<see cref="GoodFor"/> / <see cref="RoomFor"/>), and <see cref="WorkplaceMatcher"/> (#13442).
/// Shared by <see cref="People.WanderingResidents"/>, <see cref="People.TownPopulation"/>,
/// <see cref="People.WanderingPeopleDays"/>, and the <c>tests/Towns</c> and <c>tests/People</c> lanes.
/// </summary>
internal static class TownWorkplaces
{
    internal const string InnWorkKey = "inn_work";
    internal const string ProvisionerWorkKey = "provisioner_work";
    internal const string TradingWorkKey = "trading_work";
    internal const string ButcherWorkKey = "butcher_work";
    internal const string GoodsWorkKey = "goods_work";
    internal const string CounterWorkKey = "counter_work";
    internal const string MillWorkKey = "mill_work";
    internal const string BarnWorkKey = "barn_work";
    internal const string ReckoningWorkKey = "reckoning_work";
    internal const string CraftWorkKey = "craft_work";
    internal const string LabourWorkKey = "labour_work";
    internal const string QuayWorkKey = "quay_work";
    internal const string GardenWorkKey = "garden_work";

    internal static readonly GoodFor InnWork = new("work", "inn");
    internal static readonly GoodFor ProvisionerWork = new("work", "provisioner");
    internal static readonly GoodFor TradingWork = new("work", "trading");
    internal static readonly GoodFor ButcherWork = new("work", "butcher");
    internal static readonly GoodFor GoodsWork = new("work", "goods");
    internal static readonly GoodFor CounterWork = new("work", "counter");
    internal static readonly GoodFor MillWork = new("work", "mill");
    internal static readonly GoodFor BarnWork = new("work", "barn");
    internal static readonly GoodFor ReckoningWork = new("work", "reckoning");
    internal static readonly GoodFor CraftWork = new("work", "craft");
    internal static readonly GoodFor LabourWork = new("work", "labour");
    internal static readonly GoodFor QuayWork = new("work", "quay");
    internal static readonly GoodFor GardenWork = new("work", "garden");

    /// <summary>Complete workplace good dictionary consumed by <see cref="WorkplaceMatcher.Match"/>.</summary>
    internal static IReadOnlyDictionary<string, GoodFor> WorkplaceGoods { get; } =
        new ReadOnlyDictionary<string, GoodFor>(new Dictionary<string, GoodFor>(StringComparer.Ordinal)
        {
            [InnWorkKey] = InnWork,
            [ProvisionerWorkKey] = ProvisionerWork,
            [TradingWorkKey] = TradingWork,
            [ButcherWorkKey] = ButcherWork,
            [GoodsWorkKey] = GoodsWork,
            [CounterWorkKey] = CounterWork,
            [MillWorkKey] = MillWork,
            [BarnWorkKey] = BarnWork,
            [ReckoningWorkKey] = ReckoningWork,
            [CraftWorkKey] = CraftWork,
            [LabourWorkKey] = LabourWork,
            [QuayWorkKey] = QuayWork,
            [GardenWorkKey] = GardenWork,
        });

    /// <summary>
    /// Resolves the canonical container key (matching <c>content/game/people/settlements.json</c> <c>containers</c>)
    /// for a <see cref="BlockBuilding"/> and its chosen kit piece fill.
    /// </summary>
    internal static string ContainerKeyFor(
        BlockBuilding building,
        string fill,
        Func<string, bool>? hasContainer = null)
    {
        ArgumentNullException.ThrowIfNull(building);
        bool Exists(string key) => hasContainer is null || hasContainer(key);

        if (building.Type == TownBlock.LotType) return TownBlock.LotType;
        if (building.Type == "house")
        {
            if (fill.StartsWith("town-house-", StringComparison.Ordinal) && Exists("house.town-house"))
                return "house.town-house";
            return "house.cottage";
        }

        if (building.Type == "shop"
            && fill.StartsWith("trading-house-", StringComparison.Ordinal)
            && Exists("shop.trading-house"))
            return "shop.trading-house";

        if (building.Service is { Length: > 0 } service)
        {
            string qualified = $"{building.Type}.{service}";
            if (Exists(qualified)) return qualified;
        }

        string bySlot = $"{building.Type}.{building.Slot}";
        if (hasContainer is not null && hasContainer(bySlot))
            return bySlot;

        if (hasContainer is null && building.Type == "office"
            && building.Slot is "reckoning-house" or "signal-house")
            return bySlot;

        return building.Type;
    }

    /// <summary>Returns the workplace good key for a Wandering role/trade, or <see langword="null"/> when no building post is required.</summary>
    internal static string? GoodKeyForRole(string roleId) => roleId switch
    {
        "innkeeper" or "tavern-hand" => InnWorkKey,
        "provisioner" => ProvisionerWorkKey,
        "trader" => TradingWorkKey,
        "butcher" => ButcherWorkKey,
        "dry-goods-keeper" => GoodsWorkKey,
        "keeper" => CounterWorkKey,
        "millwright" => MillWorkKey,
        "crofter" => BarnWorkKey,
        "reckoner" => ReckoningWorkKey,
        "carpenter" => CraftWorkKey,
        "labourer" => LabourWorkKey,
        "dockhand" => QuayWorkKey,
        "gardener" => GardenWorkKey,
        _ => null,
    };

    /// <summary>Preferred building container kinds in priority order for <see cref="WorkplaceMatcher"/> tie-breaking.</summary>
    internal static string[]? PreferredBuildingKindsForRole(string roleId) => roleId switch
    {
        "innkeeper" or "tavern-hand" => ["service.inn"],
        "provisioner" => ["shop.provisioner", "shop.trading-house"],
        "trader" => ["shop.trading-house", "office"],
        "butcher" => ["shop.butcher", "stall.butcher"],
        "dry-goods-keeper" => ["shop.goods", "stall.goods"],
        "keeper" => ["shop.trading-house", "office", "chapel", "stall.butcher", "stall.goods"],
        "millwright" => ["mill"],
        "crofter" => ["barn", "block.yard"],
        "reckoner" => ["office.reckoning-house", "office.signal-house"],
        "carpenter" => ["workshop", "block.yard"],
        "labourer" => ["workshop", "block.yard", "shop.trading-house", "block.quay"],
        "dockhand" => ["block.quay"],
        "gardener" => ["block.garden", "block.yard"],
        _ => null,
    };

    /// <summary>Returns the <see cref="RoomFor"/> workplace slots offered by one building or open work-anchor container.</summary>
    internal static RoomFor[] RoomsForContainer(string containerKey, int? capacityOverride = null)
    {
        int cap = capacityOverride is int explicitCap && explicitCap > 0 ? explicitCap : DefaultCapacityForContainer(containerKey);
        if (cap <= 0) return [];

        return containerKey switch
        {
            "service.inn" => [new RoomFor(InnWork, cap)],
            "shop.trading-house" => [new RoomFor(TradingWork, 1), new RoomFor(ProvisionerWork, 1), new RoomFor(CounterWork, cap), new RoomFor(LabourWork, 1)],
            "shop.provisioner" => [new RoomFor(ProvisionerWork, cap)],
            "shop.butcher" => [new RoomFor(ButcherWork, cap)],
            "shop.goods" => [new RoomFor(GoodsWork, cap)],
            "stall.butcher" => [new RoomFor(ButcherWork, cap), new RoomFor(CounterWork, cap)],
            "stall.goods" => [new RoomFor(GoodsWork, cap), new RoomFor(CounterWork, cap)],
            "mill" => [new RoomFor(MillWork, cap)],
            "barn" => [new RoomFor(BarnWork, cap)],
            "office.reckoning-house" or "office.signal-house" => [new RoomFor(ReckoningWork, cap)],
            "office" => [new RoomFor(TradingWork, cap), new RoomFor(CounterWork, cap)],
            "workshop" => [new RoomFor(CraftWork, cap), new RoomFor(LabourWork, cap)],
            "chapel" => [new RoomFor(CounterWork, cap)],
            "block.quay" => [new RoomFor(QuayWork, cap), new RoomFor(LabourWork, Math.Max(1, cap - 1))],
            "block.garden" => [new RoomFor(GardenWork, cap)],
            "block.yard" => [new RoomFor(CraftWork, cap), new RoomFor(LabourWork, cap), new RoomFor(GardenWork, 1), new RoomFor(BarnWork, 1)],
            _ => [],
        };
    }

    /// <summary>
    /// Builds deterministic <see cref="RustyWorlds.Towns.Building"/> records with workplace <see cref="RoomFor"/> capacities
    /// for every building and open work-anchor block in <paramref name="plan"/>.
    /// </summary>
    internal static IReadOnlyList<WorldsBuilding> BuildBuildings(
        TownPlan plan,
        TownContent townContent,
        Func<string, bool>? hasContainer = null,
        Func<string, int>? capacityForContainer = null)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(townContent);

        List<WorldsBuilding> result = [];
        int nextNumber = 1;

        foreach ((int column, int row, PlanCell cell) in plan.All().OrderBy(item => item.Column).ThenBy(item => item.Row))
        {
            TownBlock block = townContent.Variants[cell.Variant];
            foreach (BlockBuilding building in block.Buildings.OrderBy(b => b.Slot, StringComparer.Ordinal))
            {
                string fill = plan.Fills.TryGetValue((column, row, building.Slot), out string? chosen) ? chosen : "";
                string containerKey = ContainerKeyFor(building, fill, hasContainer);
                int? cap = capacityForContainer?.Invoke(containerKey);
                RoomFor[] rooms = RoomsForContainer(containerKey, cap);
                if (rooms.Length == 0) continue;

                string name = string.Create(CultureInfo.InvariantCulture, $"{column},{row}/{building.Slot}");
                result.Add(new WorldsBuilding(nextNumber++, name, containerKey, rooms));
            }

            string blockContainerKey = $"block.{block.Role}";
            int? blockCap = capacityForContainer?.Invoke(blockContainerKey);
            RoomFor[] blockRooms = RoomsForContainer(blockContainerKey, blockCap);
            if (blockRooms.Length > 0)
            {
                string name = string.Create(CultureInfo.InvariantCulture, $"{column},{row}/{block.Role}");
                result.Add(new WorldsBuilding(nextNumber++, name, blockContainerKey, blockRooms));
            }
        }

        return result;
    }

    /// <summary>Matches generated residents to concrete settlement <see cref="WorldsBuilding"/> workplaces via <see cref="WorkplaceMatcher"/>.</summary>
    internal static WorkplaceReport Match(
        IReadOnlyList<DrawnPerson> people,
        WardrobeCatalog catalog,
        IReadOnlyList<WorldsBuilding> buildings) =>
        WorkplaceMatcher.Match(people, catalog, buildings, WorkplaceGoods);

    /// <summary>
    /// Builds a minimal <see cref="WardrobeCatalog"/> carrying Wandering's <see cref="TradeRecipe"/> workplace
    /// goods and building-kind preferences so <see cref="People.TownPopulation.Resolve"/> can route live settlement
    /// work assignments through <see cref="WorkplaceMatcher.Match"/> without loading fitted wardrobe meshes (#13442).
    /// </summary>
    internal static WardrobeCatalog BuildWorkplaceCatalog(IReadOnlyDictionary<string, string> roleLabels)
    {
        ArgumentNullException.ThrowIfNull(roleLabels);

        IReadOnlyDictionary<string, string[]> emptySlots =
            new ReadOnlyDictionary<string, string[]>(new Dictionary<string, string[]>(StringComparer.Ordinal));
        Dictionary<string, TradeRecipe> trades = new(roleLabels.Count, StringComparer.Ordinal);

        foreach ((string roleId, string label) in roleLabels)
        {
            string? workplaceGood = GoodKeyForRole(roleId);
            trades[roleId] = new TradeRecipe(
                Key: roleId,
                Label: label,
                Guard: false,
                RoleSlotsByFrame: emptySlots,
                WorkplaceGood: workplaceGood,
                PreferredBuildingKinds: PreferredBuildingKindsForRole(roleId),
                NeedsWorkplace: workplaceGood is not null);
        }

        return new WardrobeCatalog(
            Frames: new ReadOnlyDictionary<string, FrameSpec>(new Dictionary<string, FrameSpec>(StringComparer.Ordinal)),
            Faces: new ReadOnlyDictionary<string, FaceSpec>(new Dictionary<string, FaceSpec>(StringComparer.Ordinal)),
            Cuts: new ReadOnlyDictionary<string, CutSpec>(new Dictionary<string, CutSpec>(StringComparer.Ordinal)),
            Hats: new ReadOnlyDictionary<string, HatSpec>(new Dictionary<string, HatSpec>(StringComparer.Ordinal)),
            Inks: new ReadOnlyDictionary<string, string>(new Dictionary<string, string>(StringComparer.Ordinal)),
            Colours: new ReadOnlyDictionary<string, string[]>(new Dictionary<string, string[]>(StringComparer.Ordinal)),
            Eyes: [],
            BodyWeights: new ReadOnlyDictionary<string, int>(new Dictionary<string, int>(StringComparer.Ordinal)),
            Grooming: new ReadOnlyDictionary<string, int>(new Dictionary<string, int>(StringComparer.Ordinal)),
            Sets: new ReadOnlyDictionary<string, DressSetSpec>(new Dictionary<string, DressSetSpec>(StringComparer.Ordinal)),
            Trades: new ReadOnlyDictionary<string, TradeRecipe>(trades),
            Names: new ReadOnlyDictionary<string, NamePoolSpec>(new Dictionary<string, NamePoolSpec>(StringComparer.Ordinal)));
    }

    private static int DefaultCapacityForContainer(string containerKey) => containerKey switch
    {
        "service.inn" => 3,
        "shop.trading-house" => 2,
        "shop.provisioner" or "shop.butcher" or "shop.goods" or "stall.butcher" or "stall.goods" => 1,
        "mill" or "barn" or "workshop" => 2,
        "office.reckoning-house" or "office.signal-house" or "office" or "chapel" => 1,
        "block.quay" => 3,
        "block.garden" => 1,
        "block.yard" => 2,
        _ => 0,
    };
}
