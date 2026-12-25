using CraftSurvive.Game.Modules.Travel;
using CraftSurvive.Game.Modules.World;
using Rusty.Engine;

namespace CraftSurvive.Game.Modules.Places;

/// <summary>
/// Keeps the journey's encounter, saved whenever it changes: closing the game neither gets the expedition past it nor has it
/// fight twice.
/// </summary>
internal sealed class TravelEncounterStore
{
    private readonly ProductSaveSlot<TravelEncounter> slot;

    internal TravelEncounterStore(IEngineContext engine, ProductStore store, SaveIdentity identity) =>
        slot = new ProductSaveSlot<TravelEncounter>(engine, store, SaveManifest.TravelEncounter, new TravelEncounterCodec(identity));

    internal TravelEncounter Now { get; private set; }

    internal void Start()
    {
        if (slot.Restore() is { Outcome: SaveRestoreOutcome.Restored, State: TravelEncounter saved }) Now = saved;
    }

    internal void Set(TravelEncounter now)
    {
        if (Now == now) return;
        Now = now;
        slot.Save(now);
    }

    /// <summary>It is over. A stop that the player has not come to yet is still ahead of them.</summary>
    internal void Over() => Set(TravelEncounter.None with { Stop = Now.Stop });

    /// <summary>The player stands where the party stopped for it, or cannot and stays at their last camp, or the party has gone on.</summary>
    internal void Settled() => Set(Now with { Stop = null });
}
