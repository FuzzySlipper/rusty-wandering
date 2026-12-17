using CraftSurvive.Game.Modules.Rpg;
using CraftSurvive.Game.Modules.WorldGen;

namespace CraftSurvive.Game.Modules.Inventory;

/// <summary>A count of one kind of item.</summary>
internal readonly record struct ItemCount(CatalogItem Item, int Count);

/// <summary>One recipe: what it takes, and what it makes. Crafting resolves it as one inventory edit.</summary>
internal sealed record Recipe(string Id, ItemCount[] Inputs, ItemCount Output)
{
    internal string Describe() =>
        $"{Output.Count} {Output.Item.Id} from {string.Join(" + ", Inputs.Select(input => $"{input.Count} {input.Item.Id}"))}";
}

/// <summary>The recipe catalogue: supplies (rations, bandages, torches) and frontier wearable gear (#11804).</summary>
internal static class Recipes
{
    internal static Recipe Ration { get; } = new("ration", [new(ItemCatalog.Meat, 2)], new(ItemCatalog.Ration, 1));

    internal static Recipe Bandage { get; } = new("bandage", [new(ItemCatalog.Hide, 1)], new(ItemCatalog.Bandage, 2));

    internal static Recipe Torch { get; } = new("torch", [new(ItemCatalog.Cloth, 1), new(ItemCatalog.Oil, 1)], new(ItemCatalog.Torch, 2));

    internal static Recipe Hat { get; } = new("hat", [new(ItemCatalog.Hide, 1), new(ItemCatalog.Oil, 1)], new(ItemCatalog.Hat, 1));

    internal static Recipe Coat { get; } = new("coat", [new(ItemCatalog.Hide, 2), new(ItemCatalog.Cloth, 1), new(ItemCatalog.Oil, 1)], new(ItemCatalog.Coat, 1));

    internal static Recipe Gloves { get; } = new("gloves", [new(ItemCatalog.Hide, 1), new(ItemCatalog.Cloth, 1)], new(ItemCatalog.Gloves, 1));

    internal static Recipe Boots { get; } = new("boots", [new(ItemCatalog.Hide, 2)], new(ItemCatalog.Boots, 1));

    internal static Recipe Blade { get; } = new("blade", [new(ItemCatalog.Claw, 1), new(ItemCatalog.Hide, 1)], new(ItemCatalog.Blade, 1));

    internal static Recipe Hatchet { get; } = new("hatchet", [new(ItemCatalog.Claw, 2), new(ItemCatalog.Hide, 1)], new(ItemCatalog.Hatchet, 1));

    internal static Recipe Spear { get; } = new("spear", [new(ItemCatalog.Claw, 2), new(ItemCatalog.Cloth, 1)], new(ItemCatalog.Spear, 1));

    internal static Recipe Lantern { get; } = new("lantern", [new(ItemCatalog.Cloth, 1), new(ItemCatalog.Oil, 2)], new(ItemCatalog.Lantern, 1));

    internal static Recipe Buckler { get; } = new("buckler", [new(ItemCatalog.Hide, 2), new(ItemCatalog.Claw, 1)], new(ItemCatalog.Buckler, 1));

    internal static IReadOnlyList<Recipe> All { get; } =
    [
        Ration, Bandage, Torch,
        Hat, Coat, Gloves, Boots, Blade, Hatchet, Spear, Lantern, Buckler,
    ];

    internal static bool TryFind(string id, out Recipe recipe)
    {
        recipe = All.FirstOrDefault(candidate => string.Equals(candidate.Id, id, StringComparison.Ordinal))!;
        return recipe is not null;
    }
}

/// <summary>
/// What a place holds for the player who reaches it first: a supply cache, the exploration reward.
/// The contents are a pure function of the world seed and the place, so a cache is the same however
/// it is reached; a place already known on reload is a return and holds nothing new.
/// </summary>
internal static class SupplyCache
{
    private const int MinimumCloth = 1;
    private const int MaximumCloth = 2;
    private const int MinimumOil = 1;
    private const int MaximumOil = 2;

    /// <summary>A dungeon entrance holds a little more: it is the furthest from home.</summary>
    private const int DungeonBonusRation = 1;

    internal static ItemCount[] For(ulong seed, PoiSite site)
    {
        string scope = $"cache:{site.CellX}:{site.CellZ}";
        List<ItemCount> found =
        [
            new(ItemCatalog.Cloth, KeyedDraws.Draw(seed, scope + ":cloth", MinimumCloth, MaximumCloth)),
            new(ItemCatalog.Oil, KeyedDraws.Draw(seed, scope + ":oil", MinimumOil, MaximumOil)),
            new(ItemCatalog.Ration, 1 + (site.Kind == PoiKind.DungeonEntrance ? DungeonBonusRation : 0)),
        ];
        return [.. found];
    }
}
