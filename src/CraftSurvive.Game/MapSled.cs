using System.Globalization;
using System.Numerics;
using CraftSurvive.Game.Modules.Inventory;
using CraftSurvive.Game.Modules.Places;
using CraftSurvive.Game.Modules.Travel;
using CraftSurvive.Game.Modules.World;
using Rusty.Engine;

namespace CraftSurvive.Game;

/// <summary>
/// The expedition's sled (#9473). On the map it is part of the party when the party set out from
/// beside it: routes then favour snow and ice, a load slows the march, and its rations feed the
/// party once the pack's run out. "Explore here" leaves it at the token, where it stands in first
/// person and the pack screen can stow into it and take from it while the player is within reach.
/// How it is pulled about on foot is a later exploration (#9518).
/// </summary>
public sealed partial class CraftSurviveProduct
{
    /// <summary>The sled is drawn in first person within this distance.</summary>
    private const float SledDrawMetres = 256;

    private SledStore sled = null!;
    private TravelCostModel? sledTravelCost;
    /// <summary>Whether the sled travels with the party on this map visit.</summary>
    private bool sledWithParty;
    /// <summary>Latest sled cargo transfer outcome and monotonic sequence for the Sled Cargo pane (#11784 R11784-14).</summary>
    private string sledNotice = string.Empty;
    private long sledNoticeSequence;

    private void RecordSledNotice(string message)
    {
        worldMessage = message;
        sledNotice = message;
        sledNoticeSequence++;
    }

    private void ResetSledNotice()
    {
        sledNotice = string.Empty;
        sledNoticeSequence = 0;
    }

    private TravelCostModel SledTravelCost => sledTravelCost ??= new TravelCostModel(worlds.Current.Map, SledTravel.Terrain) { Flooded = riverStage.Flooded };

    /// <summary>The cost model for how the party travels now.</summary>
    private TravelCostModel PartyCost => sledWithParty ? SledTravelCost : TravelCost;

    private Vector2 PlayerGround => new(player.WorldFeetPosition.X, player.WorldFeetPosition.Z);

    /// <summary>
    /// On opening the map, the sled joins the party only if the player stands beside it, whatever the
    /// journey's state: a paused route reopened away from the sled leaves it behind. A route already
    /// planned is planned again for how the party now travels, and the map's places follow at once.
    /// </summary>
    private void HitchSledIfNear()
    {
        if (party is null || party.State == TravelState.Travelling) return;
        bool hitched = sled.Sled.Within(PlayerGround);
        bool changed = hitched != sledWithParty;
        sledWithParty = hitched;
        ApplySledLoad();
        if (changed && party is { State: TravelState.Planned or TravelState.Paused, Route: TravelRoute route })
        {
            (_, string? byBoat) = PlanForParty(route.Points[^1], route.Destination);
            worldMessage = party.Route is TravelRoute replanned ? $"{(byBoat is null ? "" : byBoat + " ")}{RoutePreview(replanned)}" : party.Last;
        }
        RefreshPlaces();
    }

    /// <summary>Both map views show the places as they stand now, the sled among them only when left behind.</summary>
    private void RefreshPlaces()
    {
        IReadOnlyList<KnownPlace> known = KnownPlacesNow();
        mapView?.ShowPlaces(known);
    }

    private void ApplySledLoad()
    {
        if (party is not null) party.LoadMultiplier = sledWithParty ? SledTravel.LoadMultiplier((double)holdings.SledLoad / ItemCatalog.SledLimit) : 1;
    }

    /// <summary>A hitched sled stops where the party stops, and its place is saved; a party stopping beside its sled hitches it.</summary>
    private void SettleSled()
    {
        if (party is null) return;
        // A party that stops beside the sled it left takes it up again.
        if (!sledWithParty && sled.Sled.Within(party.Position))
        {
            sledWithParty = true;
            ApplySledLoad();
            RefreshPlaces();
        }
        if (!sledWithParty) return;
        sled.Sled.MoveTo(party.Position);
        sled.Save();
    }

    /// <summary>A ration from the hitched sled, once the pack has none.</summary>
    private bool TakeSledRation() => sledWithParty && holdings.UseFromSled(ItemCatalog.Ration);

    private string SledSupplies() => sledWithParty
        ? string.Create(CultureInfo.InvariantCulture, $"sled {holdings.SledLoad}/{ItemCatalog.SledLimit} ({holdings.OnSled(ItemCatalog.Ration)} rations)")
        : string.Create(CultureInfo.InvariantCulture, $"sled left behind {Vector2.Distance(party?.Position ?? PlayerGround, sled.Sled.Position) / 1000:F1} km away");

    /// <summary>Stow items from the pack into the sled, or take them out, while the player stands beside it (optional count, #11784).</summary>
    private void SledTransfer(string op, string itemId, int? requestedCount = null)
    {
        if (player.InSeparateSpace || !sled.Sled.Within(PlayerGround)) throw new FormatException("Stand beside the sled to load it.");
        RecordSledNotice(inventory.SledTransfer(op, itemId, requestedCount));
        PublishSled();
    }

    private void PublishSled()
    {
        float distance = Vector2.Distance(PlayerGround, sled.Sled.Position);
        ui.PublishSled(new SledUiFacts(!player.InSeparateSpace && sled.Sled.Within(PlayerGround), holdings.SledLoad, ItemCatalog.SledLimit,
            string.Join(';', holdings.SledGoods.Select(goods => string.Create(CultureInfo.InvariantCulture, $"{goods.Item.Id}|{goods.Item.Name}|{goods.Count}"))),
            Math.Round(distance), ExpeditionPrompt(), sled.Sled.Position.X, sled.Sled.Position.Y, sledNotice, sledNoticeSequence));
    }

    /// <summary>The sled in the first-person snapshot, when it stands near enough to be seen.</summary>
    private AppearanceFact[] SledFacts()
    {
        Vector2 at = sled.Sled.Position;
        if (player.InSeparateSpace || Vector2.Distance(PlayerGround, at) > SledDrawMetres) return [];
        return [sled.Fact(frame, terrain.GroundAt(at.X, at.Y))];
    }
}
