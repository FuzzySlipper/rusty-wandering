using CraftSurvive.Game.Modules.Sky;
using RustyWorlds.Days;

namespace CraftSurvive.Game.Modules.Towns;

/// <summary>
/// Canonical <see cref="OpeningHours"/> schedule and <see cref="IDayOverride"/> resolution for Wandering Years'
/// town services and social hubs (#13422), expressed on <see cref="WorldClock.DaySeconds"/> so <see cref="Reasons"/>,
/// <see cref="SocialVisits"/>, <see cref="TownModule"/>, and <see cref="Trading.WanderingTradeModule"/> share one
/// authoritative open/closed clock.
/// </summary>
internal static class TownOpeningHours
{
    internal const string InnService = "inn";
    internal const string ProvisionerService = "provisioner";
    internal const string ButcherService = "butcher";
    internal const string GoodsService = "goods";

    internal const double SecondsPerMinute = WorldClock.DaySeconds / (24.0 * 60.0);

    // Aligned with content/game/people/schedules.json:
    // - shopkeeper work block: 07:30 (450m) .. 18:00 (1080m)
    // - tavern-staff work block: 10:30 (630m) .. 23:30 (1410m)
    // - evening social hub window: 17:30 (1050m) .. 22:30 (1350m)
    internal const int ShopOpenMinute = 450;
    internal const int ShopCloseMinute = 1080;
    internal const int InnOpenMinute = 630;
    internal const int InnCloseMinute = 1410;
    internal const int EveningSocialOpenMinute = 1050;
    internal const int EveningSocialCloseMinute = 1350;

    internal const string ClosedAllDayMessage = "It is closed.";

    internal static readonly OpeningHours ShopRegular = FromMinutes(ShopOpenMinute, ShopCloseMinute);
    internal static readonly OpeningHours InnRegular = FromMinutes(InnOpenMinute, InnCloseMinute);
    internal static readonly OpeningHours EveningSocialWindow = FromMinutes(EveningSocialOpenMinute, EveningSocialCloseMinute);

    /// <summary>Builds a repeating daily <see cref="OpeningHours"/> window from 24-hour minute offsets on <see cref="WorldClock.DaySeconds"/>.</summary>
    internal static OpeningHours FromMinutes(double openMinute, double closeMinute) =>
        new(openMinute * SecondsPerMinute, closeMinute * SecondsPerMinute, WorldClock.DaySeconds);

    /// <summary>Returns the regular <see cref="OpeningHours"/> for one town service key.</summary>
    internal static OpeningHours RegularForService(string service) => service switch
    {
        InnService => InnRegular,
        ProvisionerService or ButcherService or GoodsService => ShopRegular,
        _ => ShopRegular,
    };

    /// <summary>Resolves effective opening hours for <paramref name="service"/> at <paramref name="atSeconds"/>, applying any active <see cref="IDayOverride"/>.</summary>
    internal static OpeningHours ResolveForService(
        string service,
        double atSeconds,
        IDayOverride? overrides,
        out string? overrideWhyClosed)
    {
        OpeningHours regular = RegularForService(service);
        if (overrides is not null && overrides.HoursFor(service, atSeconds, regular.DayOf(atSeconds)) is HoursOverride over)
        {
            overrideWhyClosed = over.WhyClosed;
            return over.Hours;
        }

        overrideWhyClosed = null;
        return regular;
    }

    /// <summary>Whether <paramref name="service"/> is open at <paramref name="atSeconds"/> under its regular hours and any <see cref="IDayOverride"/>.</summary>
    internal static bool IsServiceOpen(
        string service,
        double atSeconds,
        IDayOverride? overrides,
        out OpeningHours effective,
        out string? overrideWhyClosed)
    {
        effective = ResolveForService(service, atSeconds, overrides, out overrideWhyClosed);
        return effective.IsOpen(atSeconds);
    }

    /// <summary>
    /// Returns a human-readable closure reason when <paramref name="service"/> is closed at <paramref name="atSeconds"/>,
    /// or null when the service is currently within its open hours.
    /// </summary>
    internal static string? DescribeClosed(string service, double atSeconds, IDayOverride? overrides = null)
    {
        if (IsServiceOpen(service, atSeconds, overrides, out OpeningHours effective, out string? overrideWhy))
            return null;
        if (!string.IsNullOrWhiteSpace(overrideWhy))
            return overrideWhy;
        if (effective.IsAlwaysClosed)
            return ClosedAllDayMessage;
        return $"Closed — opens at {OpeningHours.FormatTime(effective.Opens, effective.DayLength)}.";
    }

    /// <summary>
    /// Earliest moment strictly after <paramref name="atSeconds"/> at which <paramref name="service"/>'s open/closed state
    /// may change, considering both regular <see cref="OpeningHours"/> and intraday <see cref="IDayOverride.NextHoursChange"/>.
    /// </summary>
    internal static double NextServiceChange(string service, double atSeconds, IDayOverride? overrides = null)
    {
        OpeningHours regular = RegularForService(service);
        OpeningHours effective = ResolveForService(service, atSeconds, overrides, out _);
        double next = effective.NextChange(atSeconds);
        double nextDayStart = (regular.DayOf(atSeconds) + 1) * regular.DayLength;
        if (overrides is not null)
        {
            if (nextDayStart > atSeconds && nextDayStart < next)
                next = nextDayStart;
            if (overrides.NextHoursChange(service, atSeconds) is double intraday
                && double.IsFinite(intraday)
                && intraday > atSeconds
                && intraday < next)
            {
                next = intraday;
            }
        }

        return next;
    }
}
