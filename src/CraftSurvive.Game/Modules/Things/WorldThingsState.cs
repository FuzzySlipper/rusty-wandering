using System.Numerics;

namespace CraftSurvive.Game.Modules.Things;

/// <summary>What kind of world container or loose physical object a persisted record represents (#13108, #13267, #13273).</summary>
internal enum WorldContainerKind : byte
{
    PoiCache = 0,
    TowerCache = 1,
    PlacedContainer = 2,
    GroundBag = 3,
    SupplyCrate = 4,
    CampSupplies = 5,
    Keg = 6,
    HeavyCrate = 7,
    SmallParcel = 8,
    MarketStall = 9,
    LooseGoods = 10,
}

/// <summary>One item stack persisted inside a world cache, chest, or ground drop bag.</summary>
internal readonly record struct SavedWorldItem(int ItemCode, int Count);

/// <summary>Persisted open/shut state of a world door or one-way tower gate.</summary>
internal readonly record struct SavedDoorState(string Id, bool Open);

/// <summary>
/// Persisted world container or loose physical object stored in canonical 64-bit world coordinates so it
/// survives scene origin rebases and reloads across a 551 km world (<c>docs/things.md</c>).
/// </summary>
internal readonly record struct SavedContainerThing(
    string Id,
    WorldContainerKind Kind,
    double WorldX,
    double WorldY,
    double WorldZ,
    float YawRadians,
    bool Opened,
    IReadOnlyList<SavedWorldItem> Items,
    bool PendingSettle = false,
    string? OwnerGroup = null)
{
    /// <summary>World-square key (128 m squares) used to index ground bags and caches cleanly.</summary>
    internal (int X, int Z) Square(int squareMetres) =>
        ((int)Math.Floor(WorldX / squareMetres), (int)Math.Floor(WorldZ / squareMetres));

    internal Vector3 WorldVector => new((float)WorldX, (float)WorldY, (float)WorldZ);
}

/// <summary>Complete persisted snapshot owned by <c>WorldThingsModule</c> under <c>SaveManifest.WorldThings</c>.</summary>
internal sealed record WorldThingsSnapshot(
    long NextBagSequence,
    IReadOnlyList<SavedDoorState> Doors,
    IReadOnlyList<SavedContainerThing> Containers,
    IReadOnlyList<string>? CarriedOff = null,
    IReadOnlyList<string>? SeededTowns = null)
{
    internal static readonly WorldThingsSnapshot Empty = new(1L, [], [], [], []);
}
