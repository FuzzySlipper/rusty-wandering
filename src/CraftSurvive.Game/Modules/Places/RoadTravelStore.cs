using CraftSurvive.Game.Modules.Travel;
using CraftSurvive.Game.Modules.World;
using Rusty.Engine;

namespace CraftSurvive.Game.Modules.Places;

/// <summary>
/// Persists Wandering Years' active <see cref="RustyWorlds.Roads"/> state under <see cref="SaveManifest.TravelRoads"/>
/// (<see cref="RoadTravelSaveSnapshot"/>: <see cref="RustyWorlds.Roads.RoadTravel"/>, <see cref="RustyWorlds.Roads.RoadRanges"/>,
/// open <see cref="RustyWorlds.Roads.MeetingOffer"/>, active road journeys, dynamic road geometry, and gate knowledge, #13196).
/// </summary>
internal sealed class RoadTravelStore
{
    private readonly ProductSaveSlot<RoadTravelSaveSnapshot> slot;

    internal RoadTravelStore(IEngineContext engine, ProductStore store, SaveIdentity identity) =>
        slot = new ProductSaveSlot<RoadTravelSaveSnapshot>(engine, store, SaveManifest.TravelRoads, new RoadTravelCodec(identity));

    internal RoadTravelSaveSnapshot? Restored { get; private set; }

    internal string RestoreOutcome => slot.RestoreOutcome;

    internal void Start()
    {
        Restored = slot.Restore() is { Outcome: SaveRestoreOutcome.Restored, State: RoadTravelSaveSnapshot saved }
            ? saved
            : null;
    }

    internal bool Save(RoadTravelSaveSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        Restored = snapshot;
        return slot.Save(snapshot);
    }

    internal bool Clear()
    {
        Restored = RoadTravelSaveSnapshot.Empty;
        return slot.Save(RoadTravelSaveSnapshot.Empty);
    }
}
