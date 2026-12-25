namespace CraftSurvive.Game.Modules.WorldGen;

/// <summary>
/// What a settlement is, largest first (#11425): a port city on salt water, a river town, the mountain hold at the neck, then the
/// settled land's villages, hamlets and farmsteads and the trading posts at its edge. Append only.
/// </summary>
internal enum SettlementKind { Port, Town, Hold, Village, Hamlet, Farmstead, TradingPost }

/// <summary>
/// Why a site was chosen, for the census and the place's description: a port's mouth, a town's river site (#9875), and the
/// settled land's (#11425) - a stream joining a canoe river or a ford for a village, farming ground near water for a hamlet,
/// a town's or village's outfield for a farmstead, where the settled country meets the wild for a trading post, where trails
/// meet for a crossroads village (#11454), and off a trail, back from the rivers, for a hamlet (#11482). Append only.
/// </summary>
internal enum SettlementReason
{
    Mouth, Harbour, Confluence, BoatHead, CanoeHead, LakeOutlet,
    StreamMeeting, Ford, FarmingGround, Outfield, HeadPastTowns, PassFoot, TowerApproach, FarShore, Crossroads, TrailSide,
}

/// <summary>
/// Whether a kind of settlement is farmed (#11482; Patch 2026-12-08, board post den-01M9A6EMTZ39VQK9821P5V5ZYG): river towns,
/// villages and hamlets always are, a trading post never is, and a port may or may not be, as the land about it bears.
/// </summary>
internal enum SettlementFarmland { Always, Optional, Never }
