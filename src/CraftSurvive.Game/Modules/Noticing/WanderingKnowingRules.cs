using System.Globalization;
using CraftSurvive.Game.Modules.Sky;
using RustyWorlds.Noticing;

namespace CraftSurvive.Game.Modules.Noticing;

/// <summary>
/// Wandering Years' <see cref="IKnowingRules"/> implementation for shared <see cref="Knowledge"/> (#13112):
/// controls memory duration by event significance, hearsay trust ceilings, per-holder memory cap (30 entries),
/// target drift speeds, spatial blur, and human-readable narration for developer inspection and tests.
/// </summary>
internal sealed class WanderingKnowingRules(
    Func<string, string>? nameResolver = null,
    Func<Account, IKnowingRules, string?>? uniformAccountSay = null) : IKnowingRules
{
    private const int DefaultMemoryLimit = 30;
    private const double SeriousMatterSeconds = WorldClock.DaySeconds;
    private const double RoutineMatterSeconds = WorldClock.DaySeconds / 96d;
    private const double ShotMatterSeconds = WorldClock.DaySeconds / 4d;
    private const float MovingActorSpeedMetresPerSecond = 3.5f;
    private const float StationaryBlurMetres = 8f;
    private const float MovingBlurMetres = 24f;
    private const float SeriousWeight = 3f;
    private const float NotableWeight = 2f;
    private const float RoutineWeight = 1f;

    /// <summary>Optional formatter supplied by shared <see cref="Uniforms"/> once bound over the same <see cref="Knowledge"/> (#13273).</summary>
    internal Func<Account, IKnowingRules, string?>? UniformAccountSay { get; set; } = uniformAccountSay;

    public double Lasts(string holder, Learned learned)
    {
        if (string.Equals(holder, WanderingNoticingIds.DispatchHolder, StringComparison.Ordinal))
            return double.PositiveInfinity;
        if (Uniforms.IsDeed(learned.Account))
            return SeriousMatterSeconds;
        return learned.Account.What switch
        {
            WanderingNoticingIds.AccountQuestDone => double.PositiveInfinity,
            WanderingNoticingIds.AccountStolen
                or WanderingNoticingIds.AccountMissingGoods
                or WanderingNoticingIds.AccountStruck
                or WanderingNoticingIds.AccountBlast => SeriousMatterSeconds,
            WanderingNoticingIds.AccountRoadDispatch => WanderingNoticingIds.RoadDispatchMatterSeconds,
            WanderingNoticingIds.AccountRoadSpotted
                or WanderingNoticingIds.AccountRoadTracks => WanderingNoticingIds.RoadSightingMatterSeconds,
            WanderingNoticingIds.AccountShot => ShotMatterSeconds,
            _ => RoutineMatterSeconds,
        };
    }

    public Sure Trusts(string holder, string from, Account account, How how) => how switch
    {
        How.Read => Sure.Certain,
        How.Told => Sure.Fairly,
        _ => Sure.Certain,
    };

    public int Most(string holder) => DefaultMemoryLimit;

    public float Weighs(string holder, Learned learned)
    {
        if (Uniforms.IsDeed(learned.Account))
        {
            string what = learned.Account.What;
            return what.EndsWith(":reached for", StringComparison.Ordinal)
                || what.EndsWith(":fumbled at", StringComparison.Ordinal)
                ? NotableWeight
                : SeriousWeight;
        }
        return learned.Account.What switch
        {
            WanderingNoticingIds.AccountQuestDone
                or WanderingNoticingIds.AccountStolen
                or WanderingNoticingIds.AccountStruck
                or WanderingNoticingIds.AccountBlast => SeriousWeight,
            WanderingNoticingIds.AccountShot
                or WanderingNoticingIds.AccountMissingGoods
                or WanderingNoticingIds.AccountRoadSpotted
                or WanderingNoticingIds.AccountRoadTracks
                or WanderingNoticingIds.AccountRoadDispatch => NotableWeight,
            _ => RoutineWeight,
        };
    }

    public float Moves(Account account) => account.What switch
    {
        WanderingNoticingIds.AccountRoadSpotted
            or WanderingNoticingIds.AccountRoadTracks
            or WanderingNoticingIds.AccountRoadDispatch => WanderingNoticingIds.RoadTravellerDriftSpeedMetresPerSecond,
        WanderingNoticingIds.AccountSeen
            or WanderingNoticingIds.AccountFootsteps
            or WanderingNoticingIds.AccountPackCall => MovingActorSpeedMetresPerSecond,
        _ => 0f,
    };

    public float Blurs(Account account) => Moves(account) > 0f ? MovingBlurMetres : StationaryBlurMetres;

    public string Name(string id)
    {
        if (string.IsNullOrEmpty(id)) return "someone";
        if (string.Equals(id, WanderingNoticingIds.PlayerId, StringComparison.Ordinal)) return "the player";
        if (nameResolver?.Invoke(id) is { Length: > 0 } resolved) return resolved;
        return id;
    }

    public string Time(double at)
    {
        if (!double.IsFinite(at) || at < 0d) return "00:00:00";
        double dayFrac = (at % WorldClock.DaySeconds) / WorldClock.DaySeconds;
        double totalGameSeconds = dayFrac * 86400d;
        int hours = (int)(totalGameSeconds / 3600d) % 24;
        int minutes = (int)((totalGameSeconds % 3600d) / 60d) % 60;
        int seconds = (int)(totalGameSeconds % 60d) % 60;
        return string.Create(CultureInfo.InvariantCulture, $"{hours:D2}:{minutes:D2}:{seconds:D2}");
    }

    public string Say(Account account)
    {
        if (Uniforms.IsUniformMatter(account) && UniformAccountSay?.Invoke(account, this) is { Length: > 0 } deedLine)
            return deedLine;
        string who = string.IsNullOrEmpty(account.Who) ? string.Empty : Name(account.Who);
        string by = string.IsNullOrEmpty(account.By) ? string.Empty : Name(account.By);
        return account.What switch
        {
            WanderingNoticingIds.AccountShot => string.IsNullOrEmpty(by) ? "a gunshot sounded" : $"{by} fired a shot",
            WanderingNoticingIds.AccountBlast => string.IsNullOrEmpty(by) ? "a black-powder blast went off" : $"{by} set off a black-powder blast",
            WanderingNoticingIds.AccountStruck => string.IsNullOrEmpty(by)
                ? (string.IsNullOrEmpty(who) ? "a blow was struck" : $"{who} was struck")
                : (string.IsNullOrEmpty(who) ? $"{by} struck a blow" : $"{by} struck {who}"),
            WanderingNoticingIds.AccountStolen => string.IsNullOrEmpty(by)
                ? "goods were taken from the counter"
                : $"{by} took goods from the counter",
            WanderingNoticingIds.AccountMissingGoods => "goods are missing from the counter",
            WanderingNoticingIds.AccountPackCall => string.IsNullOrEmpty(by) ? "a pack call sounded" : $"{by} called the pack",
            WanderingNoticingIds.AccountFootsteps => string.IsNullOrEmpty(by) ? "footsteps sounded" : $"{by} moved nearby",
            WanderingNoticingIds.AccountSpores => "spores drifted through the air",
            WanderingNoticingIds.AccountSeen => string.IsNullOrEmpty(who) ? "someone was spotted" : $"{who} was spotted",
            WanderingNoticingIds.AccountHeard => string.IsNullOrEmpty(by) ? "something stirred nearby" : $"{by} was heard nearby",
            WanderingNoticingIds.AccountRoadSpotted => $"{Name(account.Matter)} was spotted on the road",
            WanderingNoticingIds.AccountRoadTracks => $"tracks of {Name(account.Matter)} on the road",
            WanderingNoticingIds.AccountRoadDispatch => $"dispatch about {Name(account.Matter)}",
            WanderingNoticingIds.AccountQuestDone => $"word reached home that {account.Matter} is done",
            _ => string.IsNullOrEmpty(account.What) ? account.Matter : $"{account.What} ({account.Matter})",
        };
    }
}
