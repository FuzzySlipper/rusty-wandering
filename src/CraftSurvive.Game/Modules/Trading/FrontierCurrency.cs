using System.Globalization;
using Rusty.Engine.Mechanics;
using RustyWorlds.Trading;

namespace CraftSurvive.Game.Modules.Trading;

/// <summary>
/// Leeward March frontier coinage (#13113, <c>docs/goods.md</c>): real fungible coin goods
/// held in purses and shop tills through <see cref="RustyWorlds.Trading.Money"/> and
/// <see cref="RustyWorlds.Trading.Coin"/> (10 copper = 1 silver, 10 silver = 1 crown).
/// Kept outside <see cref="Inventory.ItemCatalog.All"/> so existing expedition catalog codes
/// and deterministic holdings traces stay unchanged while coins still live as real items in
/// the shared <see cref="Inventory.Holdings.Containers"/> store.
/// </summary>
internal static class FrontierCurrency
{
    internal const ulong CopperValue = 1UL;
    internal const ulong SilverValue = 10UL;
    internal const ulong CrownValue = 100UL;
    internal const ulong CoinStackMaximum = 999_999UL;

    /// <summary>Starting coin purse for a new expedition arriving at Port Lee (2 silver 6 copper).</summary>
    internal const ulong StartingPurseCopper = 26UL;

    internal static ItemDefinitionId CopperId { get; } = ItemDefinitionId.Parse("craftsurvive.coin.copper");
    internal static ItemDefinitionId SilverId { get; } = ItemDefinitionId.Parse("craftsurvive.coin.silver");
    internal static ItemDefinitionId CrownId { get; } = ItemDefinitionId.Parse("craftsurvive.coin.crown");

    private static readonly ItemDefinition CopperDefinition = new(CopperId, ItemKind.Fungible, CoinStackMaximum, [], [], null, []);
    private static readonly ItemDefinition SilverDefinition = new(SilverId, ItemKind.Fungible, CoinStackMaximum, [], [], null, []);
    private static readonly ItemDefinition CrownDefinition = new(CrownId, ItemKind.Fungible, CoinStackMaximum, [], [], null, []);

    /// <summary>Shared Rusty Worlds coin denomination calculator (most valuable coin first).</summary>
    internal static Money Money { get; } = new(
        new Coin(CrownId, CrownValue),
        new Coin(SilverId, SilverValue),
        new Coin(CopperId, CopperValue));

    internal static bool IsCoin(ItemDefinitionId id) =>
        id == CopperId || id == SilverId || id == CrownId;

    internal static bool TryGetDefinition(ItemDefinitionId id, out ItemDefinition definition)
    {
        if (id == CopperId) { definition = CopperDefinition; return true; }
        if (id == SilverId) { definition = SilverDefinition; return true; }
        if (id == CrownId) { definition = CrownDefinition; return true; }
        definition = default!;
        return false;
    }

    /// <summary>Splits a copper total into canonical (crowns, silvers, coppers) coin counts.</summary>
    internal static (ulong Crowns, ulong Silvers, ulong Coppers) Decompose(ulong copper)
    {
        ulong crowns = copper / CrownValue;
        ulong rem = copper % CrownValue;
        ulong silvers = rem / SilverValue;
        ulong coppers = rem % SilverValue;
        return (crowns, silvers, coppers);
    }

    /// <summary>
    /// Splits a shop till float into change-making coinage (keeping coppers and silvers on hand so
    /// a freshly opened counter can break crowns cleanly, #13113).
    /// </summary>
    internal static (ulong Crowns, ulong Silvers, ulong Coppers) DecomposeForTill(ulong copper)
    {
        if (copper == 0UL) return (0UL, 0UL, 0UL);
        // Reserve up to 20 coppers for small change, then up to 12 silvers to break crowns, remainder in crowns.
        ulong coppers = Math.Min(20UL, copper);
        ulong rem = copper - coppers;
        ulong coppersExtra = rem % SilverValue;
        coppers += coppersExtra;
        rem -= coppersExtra;

        ulong silverTotal = rem / SilverValue;
        ulong keptSilvers = Math.Min(12UL, silverTotal);
        ulong crowns = (silverTotal - keptSilvers) / (CrownValue / SilverValue);
        ulong silvers = silverTotal - (crowns * (CrownValue / SilverValue));
        return (crowns, silvers, coppers);
    }

    /// <summary>Sums coin counts back to their total value in copper.</summary>
    internal static ulong TotalCopper(ulong crowns, ulong silvers, ulong coppers) =>
        (crowns * CrownValue) + (silvers * SilverValue) + (coppers * CopperValue);

    /// <summary>Builds <see cref="InventoryStack"/> entries for a purse or till container restore.</summary>
    internal static InventoryStack[] BuildStacks(ulong crowns, ulong silvers, ulong coppers, string prefix)
    {
        List<InventoryStack> stacks = new(3);
        if (crowns > 0) stacks.Add(new InventoryStack(InventoryStackId.Parse($"{prefix}.crown"), CrownId, crowns));
        if (silvers > 0) stacks.Add(new InventoryStack(InventoryStackId.Parse($"{prefix}.silver"), SilverId, silvers));
        if (coppers > 0) stacks.Add(new InventoryStack(InventoryStackId.Parse($"{prefix}.copper"), CopperId, coppers));
        return [.. stacks];
    }

    /// <summary>Formats a copper price or balance as readable Leeward March prose (e.g. "1 silver 6 copper").</summary>
    internal static string Format(ulong copper, bool zeroAsFree = false)
    {
        if (copper == 0UL) return zeroAsFree ? "Free" : "0 copper";
        (ulong crowns, ulong silvers, ulong coppers) = Decompose(copper);
        List<string> parts = new(3);
        if (crowns > 0) parts.Add(crowns == 1UL ? "1 crown" : string.Create(CultureInfo.InvariantCulture, $"{crowns} crowns"));
        if (silvers > 0) parts.Add(string.Create(CultureInfo.InvariantCulture, $"{silvers} silver"));
        if (coppers > 0) parts.Add(string.Create(CultureInfo.InvariantCulture, $"{coppers} copper"));
        return string.Join(' ', parts);
    }
}
