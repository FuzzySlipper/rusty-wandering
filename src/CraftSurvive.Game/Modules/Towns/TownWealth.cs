using CraftSurvive.Game.Modules.WorldGen;

namespace CraftSurvive.Game.Modules.Towns;

/// <summary>
/// What a building was built with (#11486; den-wiki wandering-years/towns-and-explorers, "Buildings": "wealth shows in both material
/// and upkeep"). A palette set is built for one or more of these; a town draws its buildings by its own.
/// </summary>
internal enum Wealth { Modest, Comfortable, Rich }

/// <summary>How a building is kept now (#11486): as built, or under its worn or neglected wear overlay.</summary>
internal enum Upkeep { Kept, Worn, Neglected }

/// <summary>How a town is faring (#11486): what its buildings' upkeep follows, the part of its look that may drift over years.</summary>
internal enum Fortune { Declining, Steady, Thriving }

/// <summary>
/// A settlement's wealth and fortune, and its buildings' upkeep (#11486), as Patch settled them on crew board wandering-years
/// (2026-12-09). Wealth is the settlement's, fixed when the world is made from its type and site, and a town's centre (its market and
/// its inn's block) stands a step above its edges. Upkeep is each building's: drawn from a care of its own against its town's fortune,
/// so a good street still has a shabby house, and a town whose fortune turns wears its least-cared-for buildings first. Every draw is
/// from the settlement's key, so a revisit, a restored save and another session find the same town.
/// </summary>
internal static class TownWealth
{
    /// <summary>One port in this many is rich (the capital always is); the rest are comfortable.</summary>
    internal const int RichPortOneIn = 3;

    /// <summary>One town in this many on a boat river (a confluence, a boat head, a lake's outlet) is rich; the rest are comfortable.</summary>
    internal const int RichRiverTownOneIn = 4;

    /// <summary>One town in this many on smaller water (a canoe head) is modest; the rest are comfortable.</summary>
    internal const int ModestSmallTownOneIn = 2;

    /// <summary>One village or hamlet in this many is comfortable; the rest are modest. A trading post is modest, its paint loud.</summary>
    internal const int ComfortableVillageOneIn = 3;

    /// <summary>One town in this many is declining and one thriving; the rest are steady. The capital thrives.</summary>
    internal const int DecliningOneIn = 4, ThrivingOneIn = 4;

    /// <summary>The service whose block stands in a town's centre with its market.</summary>
    private const string Inn = "inn";

    /// <summary>
    /// The share of a town's buildings kept, and the care below which the rest are only worn, by fortune (declining, steady, thriving):
    /// a building whose care is under the first is kept, under the second worn, and otherwise neglected.
    /// </summary>
    private static readonly (double Kept, double Worn)[] Care = [(0.25, 0.7), (0.5, 0.88), (0.75, 0.96)];

    /// <summary>A settlement's wealth, from its type and site.</summary>
    internal static Wealth Of(Settlement settlement, ulong identity)
    {
        bool OneIn(int count) => TownPlanner.Draw(identity, "wealth") % (ulong)count == 0;
        return settlement.Kind switch
        {
            _ when settlement.Capital => Wealth.Rich,
            SettlementKind.Port => OneIn(RichPortOneIn) ? Wealth.Rich : Wealth.Comfortable,
            SettlementKind.Town when settlement.Reason is SettlementReason.Confluence or SettlementReason.BoatHead or SettlementReason.LakeOutlet
                => OneIn(RichRiverTownOneIn) ? Wealth.Rich : Wealth.Comfortable,
            SettlementKind.Town => OneIn(ModestSmallTownOneIn) ? Wealth.Modest : Wealth.Comfortable,
            SettlementKind.Village or SettlementKind.Hamlet => OneIn(ComfortableVillageOneIn) ? Wealth.Comfortable : Wealth.Modest,
            _ => Wealth.Modest,
        };
    }

    /// <summary>A settlement's fortune: the capital thrives, and any other town is drawn declining, steady or thriving.</summary>
    internal static Fortune FortuneOf(Settlement settlement, ulong identity)
    {
        if (settlement.Capital) return Fortune.Thriving;
        ulong draw = TownPlanner.Draw(identity, "fortune") % (ulong)(DecliningOneIn * ThrivingOneIn);
        return draw < (ulong)ThrivingOneIn ? Fortune.Declining : draw >= (ulong)((DecliningOneIn - 1) * ThrivingOneIn) ? Fortune.Thriving : Fortune.Steady;
    }

    /// <summary>The wealth a block's buildings are built with: its town's, a step higher in its centre (a market, or the inn's block).</summary>
    internal static Wealth At(Wealth town, TownBlock block) =>
        block.Role == TownPlanner.Market || block.Buildings.Any(building => building.Service == Inn) ? Step(town) : town;

    private static Wealth Step(Wealth wealth) => wealth == Wealth.Rich ? Wealth.Rich : wealth + 1;

    /// <summary>A building's upkeep from its care (0 to 1, its own draw) and its town's fortune.</summary>
    internal static Upkeep UpkeepOf(Fortune fortune, double care)
    {
        (double kept, double worn) = Care[(int)fortune];
        return care < kept ? Upkeep.Kept : care < worn ? Upkeep.Worn : Upkeep.Neglected;
    }

    /// <summary>A slot's care: a draw of its own from the town's key, 0 to 1.</summary>
    internal static double CareOf(ulong identity, int column, int row, string slot) =>
        (TownPlanner.Draw(identity, $"care/{column}/{row}/{slot}") >> 11) * (1.0 / (1UL << 53));
}
