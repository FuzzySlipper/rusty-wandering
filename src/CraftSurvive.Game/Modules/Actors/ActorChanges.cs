namespace CraftSurvive.Game.Modules.Actors;

/// <summary>What has changed about someone, as the save keeps it (#12607): the health they have left, in whole points. Someone who is well has none of it.</summary>
internal sealed record ActorChanges(int? Health);
