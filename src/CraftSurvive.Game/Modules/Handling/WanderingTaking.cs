using System.Numerics;
using RustyWorlds.Actors;
using RustyWorlds.Between;
using RustyWorlds.Containers;
using RustyWorlds.Handling;
using RustyWorlds.Walking;

namespace CraftSurvive.Game.Modules.Handling;

/// <summary>
/// Live town witness snapshot synchronized into <see cref="Things.WorldThingsModule"/>'s
/// <see cref="TakingWitnesses"/> roster in scene-aligned coordinates (#13273).
/// </summary>
internal readonly record struct TownWitnessSnapshot(
    ActorOrigin Origin,
    string HolderId,
    string DisplayName,
    string Side,
    Vector3 WorldFeet,
    float FacingYawRadians,
    BodySize Body,
    bool CanSeeAndHear,
    string? KeeperThingId = null,
    IReadOnlyList<string>? OwnedGroups = null,
    EndpointCollider Collider = default);

/// <summary>
/// Named tuning, boundary checks, callout phrasing, and return-to-owner verb helpers for
/// Wandering Years' <see cref="TakingWitnesses"/> adoption (<see cref="DiscoveryPolicy.Prevented"/>, #13273).
/// </summary>
internal static class WanderingTaking
{
    /// <summary>Settled Wandering Years policy: keepers and townspeople stop minded taking before anything moves (Patch, 2026-12-30).</summary>
    internal const DiscoveryPolicy DefaultPolicy = DiscoveryPolicy.Prevented;

    /// <summary>Timed reach duration (seconds) when reaching into an owned container/stall so nearby witnesses can call out on <see cref="UsedHow.Began"/>.</summary>
    internal const float MindedTakeDurationSeconds = 0.5f;

    /// <summary>Audible sound carry distance (metres) for noisy owned container taking (e.g. wooden kegs) routed through <see cref="RustyWorlds.Between.Barriers.Heard"/>.</summary>
    internal const float NoisyContainerTakeCarriesMetres = 5.0f;

    /// <summary>Maximum distance (metres) an owned loose object may be carried around its lift spot before crossing into a carry-off.</summary>
    internal const float CarryOffBoundaryMetres = 3.5f;

    /// <summary>Default sight range (metres) for town taking witnesses (aligned with Crossroads Street &amp; town streets).</summary>
    internal const float DefaultSightRangeMetres = 12f;

    /// <summary>Maximum clear-sight speaking range (metres) at which a town witness reports witnessed deeds to a relevant owner outdoors (#13273 R13273-1).</summary>
    internal const float TownReportRangeMetres = 20f;

    /// <summary>Refusal returned by <see cref="TakingWitnesses.StopIfNoticed"/> when a witness stops minded taking under <see cref="DiscoveryPolicy.Prevented"/>.</summary>
    internal const string PreventedRefusalMessage = "Someone stops your hand.";

    /// <summary>Verb for handing stolen or owned goods directly back to their rightful owner/keeper.</summary>
    internal static readonly Verb GiveBackVerb = new("give", "Gives back what is theirs.");

    /// <summary>Default <see cref="TakingTuning"/> preserving distinct Began/BrokeOff/Failed/Done/CarriedOff/Returned deed verbs.</summary>
    internal static TakingTuning DefaultTuning { get; } = new()
    {
        SightRange = DefaultSightRangeMetres,
    };

    /// <summary>True when carrying an owned loose object from <paramref name="liftedFrom"/> to <paramref name="nowSpot"/> crossed the owner's area boundary.</summary>
    internal static bool IsCarriedOffBoundary(Spot liftedFrom, Spot nowSpot) =>
        !string.Equals(liftedFrom.Place, nowSpot.Place, StringComparison.Ordinal)
        || Vector3.Distance(liftedFrom.Feet, nowSpot.Feet) > CarryOffBoundaryMetres;

    /// <summary>Immediate spoken callout when a witness sees a minded reach begin (<see cref="UsedHow.Began"/>).</summary>
    internal static string HandsOffCallout(string witnessName) =>
        $"{witnessName} calls out: \"Hands off!\"";

    /// <summary>Spoken callout when a witness sees an owned loose object carried past its owner's boundary.</summary>
    internal static string PutThatBackCallout(string witnessName) =>
        $"{witnessName} calls out: \"Put that back!\"";
}

/// <summary>
/// Offers <c>"give"</c> (<c>"Give back what is theirs"</c>) on a town keeper or resident whenever the player
/// carries marked items belonging to them or their <see cref="Owner.Group"/> (<see cref="Ownership.Claimed"/>),
/// clearing marks and recording <c>"returned"</c> via <see cref="TakingWitnesses"/> (#13273).
/// </summary>
internal sealed class TownTakesBackPart(
    ActorId keeperActor,
    Ownership ownership,
    Contents contents,
    Func<HoldsThings?> resolveReturnDestination,
    Action? onReturned = null) : IOffersUses
{
    private static readonly Use GiveUse = new(WanderingTaking.GiveBackVerb, "Give back what is theirs");
    private readonly List<Lot> claimed = [];

    public IReadOnlyList<Verb> Verbs { get; } = [WanderingTaking.GiveBackVerb];

    public void Offer(in Asking asking, List<Use> uses)
    {
        if (Contents.PackOf(asking.By) is not HoldsThings pack) return;
        ownership.Claimed(keeperActor, pack, claimed);
        if (claimed.Count > 0) uses.Add(GiveUse);
    }

    public string? Do(in Asking asking, Verb verb)
    {
        if (Contents.PackOf(asking.By) is not HoldsThings from) return "You have nothing to return.";
        ownership.Claimed(keeperActor, from, claimed);
        if (claimed.Count == 0) return "You have nothing of theirs to return.";

        HoldsThings? dest = resolveReturnDestination();
        if (dest is null) return "They cannot take that right now.";

        bool any = false;
        for (int i = 0; i < claimed.Count; i++)
        {
            Lot lot = claimed[i];
            if (contents.Give(from, dest, new Portion(lot), Leave.InTrust) is not Handover given) continue;
            any = true;
            foreach (Handed one in given.Went) asking.Hands?.Add(one);
        }

        if (!any) return "They can't carry any more.";
        onReturned?.Invoke();
        return null;
    }
}
