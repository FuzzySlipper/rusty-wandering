namespace CraftSurvive.Game.Modules.WorldGen;

/// <summary>
/// What a settlement is, largest first (#11425): a port city on salt water, a river town, the mountain hold at the neck, then the
/// settled land's villages, hamlets and farmsteads and the trading posts at its edge. Append only.
/// </summary>
internal enum SettlementKind { Port, Town, Hold, Village, Hamlet, Farmstead, TradingPost }

/// <summary>
/// Why a site was chosen, for the census and the place's description: a port's mouth, a town's river site (#9875), and the
/// settled land's (#11425) - a stream joining a canoe river or a ford for a village, farming ground near water for a hamlet,
/// a town's or village's outfield for a farmstead, where the settled country meets the wild for a trading post, and where trails
/// meet for a crossroads village (#11454). Append only.
/// </summary>
internal enum SettlementReason
{
    Mouth, Harbour, Confluence, BoatHead, CanoeHead, LakeOutlet,
    StreamMeeting, Ford, FarmingGround, Outfield, HeadPastTowns, PassFoot, TowerApproach, FarShore, Crossroads,
}

/// <summary>
/// A chosen settlement: where it stands (world metres), on which reach, why and its score. A port also
/// carries its shelter from the open sea and the flat land about it (0 to 1), and whether its river is
/// the largest of the harbours it was chosen from. A seated settlement (#9895) stands beside its water
/// on <see cref="Ground"/>, the pad its town is built on; <see cref="X"/> and <see cref="Z"/> are then
/// that seat.
/// </summary>
internal sealed record Settlement(string Name, SettlementKind Kind, double X, double Z, int Reach, SettlementReason Reason, double Score,
    double Shelter = 0, double Flat = 0, bool LargestFlow = true)
{
    /// <summary>Its stable key: a port's, town's or hold's <c>town:NAME</c>; the settled land's kinds' <c>KIND:NAME</c> (#11425).</summary>
    internal string Key => IsTown(Kind) ? KeyFor(Name) : $"{Kind.ToString().ToLowerInvariant()}:{Name}";

    internal static string KeyFor(string name) => "town:" + name;

    /// <summary>Whether a kind is one the walked world builds as a town on its ground (a port or town) or the hold.</summary>
    internal static bool IsTown(SettlementKind kind) => kind is SettlementKind.Port or SettlementKind.Town or SettlementKind.Hold;

    /// <summary>For a kind that gathers about a bigger settlement (#11425), the name of the one it was placed about; otherwise null.</summary>
    internal string? Parent { get; init; }

    /// <summary>The settlement field where it stands (#11425), 0 to 1; 0 where it was not chosen on the field.</summary>
    internal double Field { get; init; }

    /// <summary>The town's ground beside its water; until seated, a level pad at the site facing +X.</summary>
    internal TownGround Ground { get; init; } = TownGround.Stood(Kind, KeyFor(Name), X, Z, 1, 0, GenerationConstants.WaterLevel + TownGround.QuayMetres);

    /// <summary>Whether its waterfront stands on a measured shore (#10004), not an estimate from the reach's width.</summary>
    internal bool ShoreMeasured { get; init; }
}
