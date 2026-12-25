namespace CraftSurvive.Game.Modules.Actors;

/// <summary>
/// What has changed about someone, as the save keeps it (#12607): the health they have left, in whole points, what they have
/// used up of themselves (#12609), and until when by the world's clock, in seconds, they are afraid (#12612). Someone who is
/// well, has everything and fears nothing has none of it.
/// </summary>
internal sealed record ActorChanges(int? Health, UsedUp? Used = null, double? AfraidUntil = null);

/// <summary>So much of what an animal grows is used up, the last of it at a time of the world's clock, in seconds.</summary>
internal sealed record UsedUp(int Count, double At);
