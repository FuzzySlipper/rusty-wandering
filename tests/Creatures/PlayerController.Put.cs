using Rusty.Engine;

namespace CraftSurvive.Game.Modules.Player;

/// <summary>What a run does to the player that no key does.</summary>
internal sealed partial class PlayerController
{
    /// <summary>
    /// The player is at a place of the open world at once, and the world loaded round them stays where it was: moving that
    /// takes as long as its workers happen to need. Whoever only looks where the player is sees no difference.
    /// </summary>
    internal void Put(double x, double y, double z)
    {
        playerGlobal = PlayerWorldPosition.FromWorld(x, y, z);
        playerLocal = playerGlobal.ToLocal(engine.WorldOrigin.Read(new WorldOriginReadRequest(Session)));
    }
}
