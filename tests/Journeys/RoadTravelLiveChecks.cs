using System.Numerics;
using CraftSurvive.Game.Modules.Actors;
using CraftSurvive.Game.Modules.Travel;
using RustyWorlds.Actors;
using RustyWorlds.Places;
using RustyWorlds.Roads;

namespace CraftSurvive.Game.Tests;

/// <summary>
/// Live headless <see cref="CraftSurviveProduct"/> integration proof for <see cref="RustyWorlds.Roads"/> (#13196):
/// <see cref="ITravelRules.RefusesToGo"/> during real active <see cref="Strikes"/> blows &amp; lit <see cref="Blasts"/> powder fuses,
/// <see cref="RoadRanges"/> + <see cref="RoadMeetings"/> voluntary offer / persistence across <c>CloseAndBegin</c> /
/// <see cref="Journeys.CouldCome"/> <see cref="TripOutcome.NoRoom"/> guard / pass / forced ambush step-down,
/// and <c>craft.travel.routes</c> / <c>craft.travel.refusal</c> / <c>craft.travel.meeting</c> debug readouts.
/// </summary>
internal static class RoadTravelLiveChecks
{
    private static readonly Vector2 Field = new(-449.5f, -249.5f);

    internal static void Run()
    {
        using Expedition trip = new();
        trip.Press("menu-play");
        Check.That(trip.Wait(20, until: () => trip.Game.SeenGrounded, asPlayed: true), "player stands on ground");
        Check.That(trip.Game.SeenRoads is not null, "ExpeditionRoads is initialized on live world start");
        Check.Equal("none", trip.Game.SeenRoadRefusal, "no refusal while standing clear on foot");

        // 1. Live RefusesToGo(settingOut: true) during a real active Strikes blow (#13143, #13196).
        bool struck = trip.Ask(game => game.SeenCombat.BeginStrike());
        Check.That(struck, "live combat melee blow begins");
        string blowRefusal = trip.Game.SeenRoadRefusal;
        Check.That(blowRefusal.Contains("blow", StringComparison.OrdinalIgnoreCase),
            $"RefusesToGo reports active combat blow ({blowRefusal})");
        trip.Press("open");
        _ = trip.Ask(game => game.Plan(Field.X, Field.Y));
        Check.That(trip.Game.SeenRoadRoutes.Contains("options=", StringComparison.Ordinal),
            $"craft.travel.routes reports read-only preview ({trip.Game.SeenRoadRoutes})");
        trip.Press("go");
        Check.That(trip.Game.SeenRoads!.IsActive == false && trip.Game.SeenParty.Does != "Travelling",
            $"pressing go during an active blow is refused ({trip.Game.SeenMessage})");
        Check.That(trip.Game.SeenMessage.Contains("blow", StringComparison.OrdinalIgnoreCase),
            $"UI message surfaces blow refusal ({trip.Game.SeenMessage})");
        trip.Press("close");
        Check.That(trip.Wait(5, until: () => trip.Game.SeenRoadRefusal == "none"),
            $"blow finishes and clears RefusesToGo ({trip.Game.SeenRoadRefusal})");

        // 2. Live RefusesToGo(settingOut: true) while a real Blasts powder fuse is burning (#13143, #13196).
        bool litFuse = trip.Ask(game =>
        {
            Vector3 ahead = game.SeenFeet + new Vector3(4f, 0f, 0f);
            ulong chargeId = game.SeenBlast.PlaceCharge(ahead);
            return game.SeenBlast.IgnitePlacedCharge(chargeId);
        });
        Check.That(litFuse && trip.Game.SeenBlast.LitCount > 0, "live powder charge fuse is lit");
        string fuseRefusal = trip.Game.SeenRoadRefusal;
        Check.That(fuseRefusal.Contains("fuse", StringComparison.OrdinalIgnoreCase),
            $"RefusesToGo reports lit powder fuse ({fuseRefusal})");
        trip.Press("open");
        _ = trip.Ask(game => game.Plan(Field.X, Field.Y));
        trip.Press("go");
        Check.That(trip.Game.SeenRoads!.IsActive == false && trip.Game.SeenParty.Does != "Travelling",
            $"pressing go while a powder fuse burns is refused ({trip.Game.SeenMessage})");
        trip.Press("close");
        Check.That(trip.Wait(8, until: () => trip.Game.SeenBlast.LitCount == 0 && trip.Game.SeenRoadRefusal == "none"),
            $"powder charge finishes and clears RefusesToGo ({trip.Game.SeenRoadRefusal})");

        // 3. Live RoadRanges + RoadMeetings voluntary offer -> CloseAndBegin persistence -> CouldCome NoRoom -> Pass -> resume!
        trip.Press("open");
        _ = trip.Ask(game => game.Plan(Field.X, Field.Y));
        trip.Ask(game =>
        {
            ExpeditionRoads roads = game.SeenRoads!;
            Road playerLeg = roads.Network!.Roads[0];
            // Trace exact reversed points along the player's planned road so the oncoming trader meets head-on at 0 m!
            double traderStart = Math.Min(playerLeg.Length, 420d);
            Road oncoming = new("live-trader-road", GameActors.Land, SampleAlong(playerLeg, traderStart, 0d));
            roads.RegisterRoad(oncoming, new RoadProfile(oncoming.Name, LegMode.Walk, false, false, false,
                [new RoadSegmentPace(0d, oncoming.Length, 6d, LegMode.Walk)]));

            ActorId trader = game.SeenActors.Ledger.Know(ActorOrigin.Named("road:trader-live"));
            game.SeenActors.Changed();
            game.SeenActors.Save();
            Journey wagon = roads.Journeys.SetOut("live-trader-wagon", oncoming, speed: 6d, trader);
            roads.Ranges.Watch(new RangeWatch("live-contact-trader",
                RoadSubject.Of("player", roads.Travel, game.SeenActors.Player),
                RoadSubject.Of(wagon.Name, roads.Journeys, wagon.Name, trader),
                range: 18d, kind: "contact", exitRange: 28d));
            game.TravelMeetingPolicyOverride = _ => MeetingDecision.Offer("Meet road trader?");
            return true;
        });

        trip.Press("go");
        Check.That(trip.Game.SeenRoads!.IsActive && trip.Game.SeenParty.Does == "Travelling",
            $"live multi-leg trip started ({trip.Game.SeenMessage})");

        Check.That(trip.Wait(20, until: () => trip.Game.SeenRoads!.Meetings.Offer is not null),
            $"RoadRanges contact triggered RoadMeetings offer ({trip.Game.SeenRoads!.Readout()})");
        Check.Equal("encounter", trip.Game.SeenEvent, "open RoadMeetings offer surfaces encounter choices on map");
        Check.That(trip.Game.SeenRoadMeeting("status").Contains("live-trader-wagon", StringComparison.Ordinal),
            $"craft.travel.meeting status reports open offer ({trip.Game.SeenRoadMeeting("status")})");

        // Reload right while the RoadMeetings offer is open -> SaveManifest.TravelRoads restores Travel, Journeys, Ranges, and MeetingOffer!
        trip.CloseAndBegin();
        trip.Press("menu-play");
        trip.Press("open");
        Check.That(trip.Game.SeenRoads is { IsActive: true, Meetings.Offer: { OtherId: "live-trader-wagon", Forced: false } },
            $"RoadTravel + open MeetingOffer survived CloseAndBegin ({trip.Game.SeenRoads?.Readout()})");
        Check.Equal("encounter", trip.Game.SeenEvent, "AskAgain re-presents restored RoadMeetings offer on open");

        // Guard Journeys.CouldCome / AlsoFits live: blocking driver room produces TripOutcome.NoRoom without leaving road!
        trip.Ask(game =>
        {
            game.TravelJourneyRoomOverride = (_, _, _) => null;
            return true;
        });
        trip.Press("event", $"\"choice\":\"{TravelEvents.Meet}\"");
        Check.That(trip.Wait(60, until: () => trip.Game.SeenRoads!.Travel.LastLanding is { How: TripOutcome.NoRoom }, asPlayed: true),
            $"blocked driver room produced TripOutcome.NoRoom ({trip.Game.SeenRoads!.Travel.LastLanding})");
        Check.That(trip.Game.SeenRoads!.IsActive && trip.Game.SeenRoads.Meetings.Offer is not null,
            "NoRoom left player on road with meeting offer still open");

        // Now clear room override and Pass -> resumes travelling along restored route!
        trip.Ask(game =>
        {
            game.TravelJourneyRoomOverride = null;
            return true;
        });
        trip.Press("event", $"\"choice\":\"{TravelEvents.Pass}\"");
        Check.That(trip.Game.SeenRoads!.Meetings.Offer is null && trip.Game.SeenParty.Does == "Travelling",
            $"Pass cleared offer and resumed travelling ({trip.Game.SeenParty.Does})");

        // 4. Live forced ambush (MeetNow): refuses Pass and refuses Go until met, then lands cleanly onto live ground!
        trip.Press("pause");
        trip.Ask(game =>
        {
            ExpeditionRoads roads = game.SeenRoads!;
            Road leg = roads.Travel.Course!.Value.Road;
            double here = roads.Travel.At(roads.Clock.Now);
            double ahead = Math.Min(leg.Length, here + 120d);
            double behind = Math.Max(0d, here - 40d);
            Road ambushRoad = new("live-ambush-road", GameActors.Land, SampleAlong(leg, ahead, behind));
            roads.RegisterRoad(ambushRoad, new RoadProfile(ambushRoad.Name, LegMode.Walk, false, false, false,
                [new RoadSegmentPace(0d, ambushRoad.Length, 8d, LegMode.Walk)]));
            ActorId bandit = game.SeenActors.Ledger.Know(ActorOrigin.Named("road:bandit-live"));
            Journey band = roads.Journeys.SetOut("live-bandits", ambushRoad, speed: 8d, bandit);
            roads.Ranges.Watch(new RangeWatch("live-contact-bandits",
                RoadSubject.Of("player", roads.Travel, game.SeenActors.Player),
                RoadSubject.Of(band.Name, roads.Journeys, band.Name, bandit),
                range: 18d, kind: "contact", exitRange: 28d));
            game.TravelMeetingPolicyOverride = _ => MeetingDecision.MeetNow("Bandits bar the road!");
            game.TravelJourneyRoomOverride = (_, _, _) => null; // force initial NoRoom so forced offer stays visible for refusal assertions!
            return true;
        });
        trip.Press("go");
        Check.That(trip.Wait(30, until: () => trip.Game.SeenRoads!.Meetings.Offer is { Forced: true } && !trip.Game.SeenRoads.Travel.IsSteppingDown, asPlayed: true),
            $"forced ambush opened and held after NoRoom ({trip.Game.SeenRoads!.Readout()})");
        Check.That(trip.Game.SeenRoadRefusal.Contains("Bandits bar the road!", StringComparison.Ordinal),
            $"RefusesToGo(false) reports forced ambush ({trip.Game.SeenRoadRefusal})");
        Check.That(trip.Game.SeenWarning.Contains("Bandits bar the road!", StringComparison.Ordinal),
            $"map warning surfaces forced ambush refusal ({trip.Game.SeenWarning})");
        trip.Press("go");
        Check.That(trip.Game.SeenParty.Does != "Travelling", "go is refused during unresolved forced ambush");

        // Clear driver room and meet the ambush -> steps down onto live ground and spawns ambush!
        trip.Ask(game =>
        {
            game.TravelJourneyRoomOverride = null;
            return true;
        });
        trip.Press("event", $"\"choice\":\"{TravelEvents.Meet}\"");
        Check.That(trip.Wait(60, until: () => !trip.Game.SeenRoads!.IsActive && !trip.Game.SeenMap, asPlayed: true),
            $"meeting forced ambush stepped down onto live ground ({trip.Game.SeenRoads!.Readout()})");
        Check.That(trip.Game.SeenRoads!.Meetings.Offer is null, "forced meeting offer cleared after landing");
    }

    private static List<Vector3> SampleAlong(Road road, double fromMetres, double toMetres, double stepMetres = 15d)
    {
        List<Vector3> pts = [];
        double span = Math.Abs(toMetres - fromMetres);
        int count = Math.Max(2, (int)Math.Ceiling(span / stepMetres) + 1);
        for (int i = 0; i < count; i++)
        {
            double t = count == 1 ? 0d : (double)i / (count - 1);
            double m = Math.Clamp(fromMetres + ((toMetres - fromMetres) * t), 0d, road.Length);
            Vector3 feet = road.At(m).Feet;
            if (pts.Count == 0 || Vector3.DistanceSquared(pts[^1], feet) > 0.01f)
                pts.Add(feet);
        }
        return pts;
    }
}
