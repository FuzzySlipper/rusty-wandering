using System.Numerics;

namespace CraftSurvive.Game.Modules.Travel;

/// <summary>Where the party stopped, whether it was on the water with its boat, and whether its sled had come with it.</summary>
internal readonly record struct TravelStop(Vector2 At, bool Afloat, bool Sled);

/// <summary>
/// The encounter a journey has come to and not got past (#12752), or none. Its answer is still waited for, or it is being
/// fought and this many creatures are still after the player. An answer given before the player came to the stop leaves the stop.
/// </summary>
/// <param name="Water">Where it was met, which decides what the player is offered.</param>
/// <param name="Stop">Where the party stopped for it, until the player stands there: the ground of a stop is made ready first.</param>
internal readonly record struct TravelEncounter(bool Asked, TravelWater Water, int Hunters, TravelStop? Stop)
{
    internal static TravelEncounter None => default;
}
