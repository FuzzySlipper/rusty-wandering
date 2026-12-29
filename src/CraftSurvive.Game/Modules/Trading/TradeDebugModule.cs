using Rusty.Engine.Debugging;

namespace CraftSurvive.Game.Modules.Trading;

/// <summary>Live debug inspection and trade verification commands (#13113).</summary>
public sealed class TradeDebugModule(
    Func<string> purse,
    Func<string, string> shop,
    Func<string, string, long, string> price,
    Func<string, string, long, string> buy,
    Func<string, string, long, string> sell,
    Func<string, string, long, string, long, string> swap,
    Func<string, string, long, string> steal,
    Func<string> restock) : IDebugCommandModule
{
    [DebugCommand("craft.trade.purse", Description = "Reads the player's coin purse, stolen-mark count, and active town shops (#13113).")]
    public string Purse() => purse();

    [DebugCommand("craft.trade.shop", Description = "Inspects a counter's stock and till in the nearest stood town (provisioner|butcher|goods).")]
    public string Shop(string service) => shop(service);

    [DebugCommand("craft.trade.price", Description = "Shows transparent RustyWorlds.Trading.Pricing buy and sell breakdowns for an item at a counter.")]
    public string Price(string service, string item, long count = 1) => price(service, item, count);

    [DebugCommand("craft.trade.buy", Description = "Buys items from a counter in the nearest stood town through atomic RustyWorlds Dealing.")]
    public string Buy(string service, string item, long count = 1) => buy(service, item, count);

    [DebugCommand("craft.trade.sell", Description = "Sells owned items from your pack to a counter in the nearest stood town.")]
    public string Sell(string service, string item, long count = 1) => sell(service, item, count);

    [DebugCommand("craft.trade.swap", Description = "Barters items from your pack for counter goods in one atomic Deal (with coin difference if any).")]
    public string Swap(string service, string buyItem, long buyCount, string offerItem, long offerCount) =>
        swap(service, buyItem, buyCount, offerItem, offerCount);

    [DebugCommand("craft.trade.steal", Description = "Takes unpaid goods off a counter shelf, marking them not yours through Ownership.")]
    public string Steal(string service, string item, long count = 1) => steal(service, item, count);

    [DebugCommand("craft.trade.restock", Description = "Settles daily shop restock Flows to the current world clock and reports active shop state.")]
    public string Restock() => restock();
}
