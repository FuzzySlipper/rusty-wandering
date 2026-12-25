namespace CraftSurvive.Game.Modules.Travel;

/// <summary>
/// The encounter a journey has come to and not got past (#12752), or none. Its answer is still waited for, or it is being
/// fought and this many creatures are still after the player.
/// </summary>
/// <param name="Water">Where it was met, which decides what the player is offered.</param>
internal readonly record struct TravelEncounter(bool Asked, TravelWater Water, int Hunters)
{
    internal static TravelEncounter None => default;
}
