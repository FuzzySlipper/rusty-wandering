using CraftSurvive.Game.Modules.Inventory;
using CraftSurvive.Game.Modules.Towns;
using CraftSurvive.Game.Modules.WorldGen;
using RustyWorlds.Trading;

namespace CraftSurvive.Game.Modules.Trading;

/// <summary>One target stock line on a town shop's shelf (#13113).</summary>
internal readonly record struct ShopStockLine(CatalogItem Item, int TargetCount);

/// <summary>
/// Frontier town goods valuation, shop pricing (<see cref="Pricing"/>), daily stock recipes,
/// and opening till floats (#13113, <c>docs/goods.md</c>).
/// <para>
/// Every modifier is declared explicitly and verified arbitrage-free across all items, counts,
/// and settlement combinations via <see cref="BackAndForth.Of{T}"/>.
/// </para>
/// </summary>
internal static class TradeCatalog
{
    internal const string ProvisionerService = "provisioner";
    internal const string ButcherService = "butcher";
    internal const string GoodsService = "goods";

    /// <summary>Hour of the morning (06:00) when town shop shelves restock through <see cref="Flows"/>.</summary>
    internal const double DailyRestockHour = 6.0d;

    /// <summary>Base buy markup and trade-in sell share.</summary>
    internal const decimal ShopBuyMarkup = 1.25m;
    internal const decimal ShopSellShare = 0.55m;

    /// <summary>Settlement wealth modifiers (den-wiki Towns: modest, comfortable, rich).</summary>
    internal const decimal ModestBuyFactor = 1.05m;
    internal const decimal ModestSellFactor = 0.95m;
    internal const decimal RichBuyFactor = 0.95m;
    internal const decimal RichSellFactor = 1.05m;

    /// <summary>Settlement fortune modifiers (declining, steady, thriving).</summary>
    internal const decimal DecliningBuyFactor = 1.10m;
    internal const decimal DecliningSellFactor = 0.90m;
    internal const decimal ThrivingBuyFactor = 0.95m;
    internal const decimal ThrivingSellFactor = 1.05m;

    /// <summary>Settlement kind modifiers (remote frontier trading post vs maritime port).</summary>
    internal const decimal TradingPostBuyFactor = 1.08m;
    internal const decimal TradingPostSellFactor = 1.04m;
    internal const decimal PortBuyFactor = 0.96m;
    internal const decimal PortSellFactor = 1.02m;

    /// <summary>Fairer trade-in rate when selling goods of a counter's own trade.</summary>
    internal const decimal SpecialtySellBonus = 1.05m;

    /// <summary>Minimum base worth in copper so rounding never collapses buy/sell spread.</summary>
    internal const decimal MinimumBaseWorth = 3m;

    /// <summary>Opening till coin floats (in copper) by settlement wealth.</summary>
    internal const ulong ModestTillCopper = 48UL;
    internal const ulong ComfortableTillCopper = 124UL;
    internal const ulong RichTillCopper = 248UL;
    internal const ulong TradingPostTillBonus = 24UL;
    internal const ulong PortTillBonus = 40UL;

    /// <summary>Minimum daily till float restored each morning if the till ran dry.</summary>
    internal const ulong MinimumDailyTillSharePercent = 50UL;

    /// <summary>True when <paramref name="service"/> is a market counter with shelf stock and a coin till.</summary>
    internal static bool IsShopService(string service) =>
        service is ProvisionerService or ButcherService or GoodsService;

    /// <summary>Base worth of one unit of <paramref name="item"/> in copper.</summary>
    internal static decimal BaseWorth(CatalogItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return item.Code switch
        {
            // Core supplies & materials (codes 1..8)
            1 => 4m,   // meat
            2 => 6m,   // hide
            3 => 5m,   // claw
            4 => 6m,   // cloth
            5 => 8m,   // oil
            6 => 5m,   // ration
            7 => 6m,   // bandage
            8 => 3m,   // torch

            // Frontier clothing & weather gear (codes 9..12)
            9 => 16m,  // waxed field hat
            10 => 36m, // oilskin greatcoat
            11 => 14m, // hide gloves
            12 => 22m, // hobnail trail boots

            // Core melee weapons & off-hand gear (codes 13..29)
            13 => 28m, // frontier blade
            14 => 22m, // camp hatchet
            15 => 26m, // boar spear
            16 => 24m, // brass storm lantern
            17 => 26m, // ironbound buckler
            18 => 24m, // miner's pickaxe
            19 => 32m, // naval cutlass
            20 => 38m, // officer's spadroon
            21 => 18m, // bowie knife
            22 => 16m, // sailor's dirk
            23 => 28m, // felling axe
            24 => 22m, // woodsman's billhook
            25 => 20m, // geologist's rock-pick
            26 => 24m, // blacksmith's hammer
            27 => 22m, // carpenter's hand-saw
            28 => 20m, // iron-shod alpenstock
            29 => 14m, // iron-caged pitch torch

            // Expedition tools & instruments (codes 30..37)
            30 => 20m, // iron crowbar
            31 => 24m, // grubbing mattock
            32 => 44m, // brass spyglass
            33 => 34m, // surveyor's pocket compass
            34 => 18m, // trench spade
            35 => 22m, // iron-banded maul
            36 => 22m, // harbour boat-hook
            37 => 16m, // copper oil flask

            // Black-powder firearms & bayonets (codes 38..58)
            38 => 48m, // dragoon flintlock pistol
            39 => 78m, // plains percussion rifle
            40 => 54m, // percussion belt pistol
            41 => 62m, // frontier flintlock musket
            42 => 74m, // double-barrel fowler
            43 => 84m, // navy percussion revolver
            44 => 20m, // triangular socket bayonet
            45 => 28m, // yataghan sword bayonet
            46 => 82m, // 1853 rifled musket
            47 => 86m, // rifleman's percussion rifle
            48 => 68m, // naval brass blunderbuss
            49 => 76m, // percussion cavalry carbine
            50 => 92m, // kentucky long rifle
            51 => 96m, // 1848 dragoon revolver
            52 => 26m, // dragoon shoulder stock
            53 => 72m, // 6-barrel pepperbox
            54 => 50m, // philadelphia derringer
            55 => 78m, // percussion coach gun
            56 => 94m, // falling-block breech carbine
            57 => 88m, // saw-handle dueling pistol
            58 => 108m, // sidehammer revolving rifle

            // Shooting accoutrements & frontier camp kit (codes 59..73)
            59 => 14m, // carved powder horn
            60 => 20m, // copper powder flask
            61 => 12m, // leather cap pouch
            62 => 18m, // iron bullet mold
            63 => 16m, // leather cartridge box
            64 => 12m, // wool-covered tin canteen
            65 => 14m, // brass pocket tinderbox
            66 => 46m, // hunter pocket watch
            67 => 20m, // surveyor's map case
            68 => 16m, // wicker fishing creel
            69 => 14m, // apothecary tincture bottle
            70 => 22m, // field surgeon's roll
            71 => 16m, // tin camp coffee pot
            72 => 14m, // waxed-canvas ration parcel
            73 => 18m, // sheffield straight razor

            _ => Math.Max(MinimumBaseWorth, item.IsWearable ? 18m : 5m),
        };
    }

    /// <summary>Transparent itemised buy price (player buying from counter) via <see cref="Pricing"/>.</summary>
    internal static Price BuyPrice(CatalogItem item, int count, TownSite? site, string service)
    {
        SettlementKind kind = site?.Settlement.Kind ?? SettlementKind.Town;
        Wealth wealth = site?.Plan.Wealth ?? Wealth.Comfortable;
        Fortune fortune = site?.Plan.Fortune ?? Fortune.Steady;
        return BuyPrice(item, count, kind, wealth, fortune, service);
    }

    /// <summary>Transparent itemised buy price (player buying from counter) via <see cref="Pricing"/>.</summary>
    internal static Price BuyPrice(CatalogItem item, int count, SettlementKind kind, Wealth wealth, Fortune fortune, string service)
    {
        int qty = Math.Max(1, count);
        Pricing pricing = new Pricing("base worth", BaseWorth(item) * qty)
            .Times("counter markup", ShopBuyMarkup);

        if (wealth == Wealth.Modest) pricing.Times("modest settlement", ModestBuyFactor);
        else if (wealth == Wealth.Rich) pricing.Times("rich settlement", RichBuyFactor);

        if (fortune == Fortune.Declining) pricing.Times("hard times", DecliningBuyFactor);
        else if (fortune == Fortune.Thriving) pricing.Times("thriving trade", ThrivingBuyFactor);

        if (kind == SettlementKind.TradingPost) pricing.Times("remote post", TradingPostBuyFactor);
        else if (kind == SettlementKind.Port) pricing.Times("port trade", PortBuyFactor);

        return pricing.Round(atLeast: 1UL);
    }

    /// <summary>Transparent itemised sell price (player selling to counter) via <see cref="Pricing"/>.</summary>
    internal static Price SellPrice(CatalogItem item, int count, TownSite? site, string service)
    {
        SettlementKind kind = site?.Settlement.Kind ?? SettlementKind.Town;
        Wealth wealth = site?.Plan.Wealth ?? Wealth.Comfortable;
        Fortune fortune = site?.Plan.Fortune ?? Fortune.Steady;
        return SellPrice(item, count, kind, wealth, fortune, service);
    }

    /// <summary>Transparent itemised sell price (player selling to counter) via <see cref="Pricing"/>.</summary>
    internal static Price SellPrice(CatalogItem item, int count, SettlementKind kind, Wealth wealth, Fortune fortune, string service)
    {
        int qty = Math.Max(1, count);
        Pricing pricing = new Pricing("base worth", BaseWorth(item) * qty)
            .Times("trade-in value", ShopSellShare);

        if (wealth == Wealth.Modest) pricing.Times("modest settlement", ModestSellFactor);
        else if (wealth == Wealth.Rich) pricing.Times("rich settlement", RichSellFactor);

        if (fortune == Fortune.Declining) pricing.Times("hard times", DecliningSellFactor);
        else if (fortune == Fortune.Thriving) pricing.Times("thriving trade", ThrivingSellFactor);

        if (kind == SettlementKind.TradingPost) pricing.Times("remote post", TradingPostSellFactor);
        else if (kind == SettlementKind.Port) pricing.Times("port trade", PortSellFactor);

        if (IsTradeSpecialty(service, item))
            pricing.Times($"{service} specialty", SpecialtySellBonus);

        return pricing.Round(atLeast: 1UL);
    }

    /// <summary>True when <paramref name="item"/> belongs to <paramref name="service"/>'s specialty trade.</summary>
    internal static bool IsTradeSpecialty(string service, CatalogItem item) => service switch
    {
        ProvisionerService => item == ItemCatalog.Ration || item == ItemCatalog.Oil
            || item == ItemCatalog.TinCanteen || item == ItemCatalog.TinCoffeePot
            || item == ItemCatalog.RationPack || item == ItemCatalog.OilFlask
            || item == ItemCatalog.Tinderbox || item == ItemCatalog.Compass || item == ItemCatalog.Spyglass,
        ButcherService => item == ItemCatalog.Meat || item == ItemCatalog.Hide
            || item == ItemCatalog.Claw || item == ItemCatalog.Bowie || item == ItemCatalog.FishingCreel,
        GoodsService => item == ItemCatalog.Bandage || item == ItemCatalog.Torch
            || item == ItemCatalog.Cloth || item == ItemCatalog.Hat || item == ItemCatalog.Coat
            || item == ItemCatalog.Gloves || item == ItemCatalog.Boots || item == ItemCatalog.Lantern,
        _ => false,
    };

    /// <summary>Target daily shelf stock for a town counter, scaled by settlement kind and wealth.</summary>
    internal static IReadOnlyList<ShopStockLine> BaseStock(string service, SettlementKind kind, Wealth wealth)
    {
        List<ShopStockLine> stock = [];
        switch (service)
        {
            case ProvisionerService:
                stock.Add(new(ItemCatalog.Ration, wealth == Wealth.Rich ? 12 : 8));
                stock.Add(new(ItemCatalog.Oil, wealth == Wealth.Rich ? 8 : 5));
                stock.Add(new(ItemCatalog.Tinderbox, 1));
                stock.Add(new(ItemCatalog.TinCanteen, 1));
                stock.Add(new(ItemCatalog.RationPack, 1));
                if (wealth >= Wealth.Comfortable || kind is SettlementKind.Port or SettlementKind.TradingPost)
                {
                    stock.Add(new(ItemCatalog.OilFlask, 1));
                    stock.Add(new(ItemCatalog.TinCoffeePot, 1));
                    stock.Add(new(ItemCatalog.Compass, 1));
                }
                if (wealth == Wealth.Rich || kind == SettlementKind.Port)
                {
                    stock.Add(new(ItemCatalog.Spyglass, 1));
                    stock.Add(new(ItemCatalog.MapCase, 1));
                }
                break;

            case ButcherService:
                stock.Add(new(ItemCatalog.Meat, wealth == Wealth.Rich ? 12 : 8));
                stock.Add(new(ItemCatalog.Hide, 6));
                stock.Add(new(ItemCatalog.Ration, 4));
                stock.Add(new(ItemCatalog.Bowie, 1));
                if (wealth >= Wealth.Comfortable || kind == SettlementKind.Port)
                    stock.Add(new(ItemCatalog.FishingCreel, 1));
                break;

            case GoodsService:
                stock.Add(new(ItemCatalog.Bandage, wealth == Wealth.Rich ? 10 : 6));
                stock.Add(new(ItemCatalog.Torch, wealth == Wealth.Rich ? 12 : 8));
                stock.Add(new(ItemCatalog.Cloth, wealth == Wealth.Rich ? 10 : 6));
                stock.Add(new(ItemCatalog.Hat, 1));
                stock.Add(new(ItemCatalog.Gloves, 1));
                stock.Add(new(ItemCatalog.Boots, 1));
                stock.Add(new(ItemCatalog.Lantern, 1));
                stock.Add(new(ItemCatalog.Hatchet, 1));
                if (wealth >= Wealth.Comfortable || kind is SettlementKind.Port or SettlementKind.TradingPost)
                {
                    stock.Add(new(ItemCatalog.Coat, 1));
                    stock.Add(new(ItemCatalog.PitchTorch, 1));
                    stock.Add(new(ItemCatalog.Pickaxe, 1));
                    stock.Add(new(ItemCatalog.MedicalRoll, 1));
                    stock.Add(new(ItemCatalog.PowderHorn, 1));
                }
                if (wealth == Wealth.Rich || kind == SettlementKind.Port)
                {
                    stock.Add(new(ItemCatalog.Buckler, 1));
                    stock.Add(new(ItemCatalog.Blade, 1));
                    stock.Add(new(ItemCatalog.FlintlockPistol, 1));
                }
                break;
        }
        return stock;
    }

    /// <summary>Opening till coin float in copper for a newly visited counter.</summary>
    internal static ulong InitialTillCopper(SettlementKind kind, Wealth wealth, Fortune fortune)
    {
        ulong baseCopper = wealth switch
        {
            Wealth.Modest => ModestTillCopper,
            Wealth.Rich => RichTillCopper,
            _ => ComfortableTillCopper,
        };
        if (kind == SettlementKind.TradingPost) baseCopper += TradingPostTillBonus;
        else if (kind == SettlementKind.Port) baseCopper += PortTillBonus;

        return fortune switch
        {
            Fortune.Declining => (baseCopper * 75UL) / 100UL,
            Fortune.Thriving => (baseCopper * 125UL) / 100UL,
            _ => baseCopper,
        };
    }

    /// <summary>Minimum coin float maintained in a till on daily restock (never drains earned coins above this).</summary>
    internal static ulong MinimumDailyTillCopper(SettlementKind kind, Wealth wealth, Fortune fortune) =>
        Math.Max(20UL, (InitialTillCopper(kind, wealth, fortune) * MinimumDailyTillSharePercent) / 100UL);
}
