using System.Numerics;
using CraftSurvive.Game.Modules.Player;
using CraftSurvive.Game.Modules.Things;
using CraftSurvive.Game.Modules.Travel;
using Rusty.Engine;
using RustyWorlds.Actors;
using RustyWorlds.Moving;
using RustyWorlds.Places;
using RustyWorlds.Roads;
using RustyWorlds.Walking;

namespace CraftSurvive.Game.Tests;

/// <summary>
/// Live headless <see cref="CraftSurviveProduct"/> integration proof for <see cref="RustyWorlds.Roads"/> (#13196, R13196-1..R13196-7):
/// <list type="bullet">
/// <item><see cref="ITravelRules.RefusesToGo"/> during real active <see cref="Strikes"/> blows &amp; lit <see cref="Blasts"/> powder fuses</item>
/// <item>R13196-1: production road traffic (<see cref="Journeys.SetOut"/> + <see cref="RoadRanges.Watch"/>), voluntary offer + forced ambush decisions without test overrides, and post-load watch reconstruction with post-load Exit &amp; re-Enter</item>
/// <item>R13196-2: real voxel-obstructed player landing keeps the trip open with <see cref="TripOutcome.NoRoom"/> (no synthetic room override)</item>
/// <item>R13196-3: paused winding river reload restores <c>boatWithParty</c>, intermediate bend geometry, boat following, and afloat settlement</item>
/// <item>R13196-4: camping overnight advances the active road clock without movement or duplicate charges, restoring post-rest daylight pricing</item>
/// <item>R13196-5: mid-trip replanning and reload track leg, mode, and remaining hours relative to current route origin</item>
/// <item>R13196-6: Explore here invalidates the consumed preview so reopening the map and pressing Go continues from the landing with only the unspent fraction of the first segment</item>
/// <item>R13196-7: forecast conditions flipping the winning branch from boat to walk derive party route and sled retention from <see cref="RouteChoices.Best"/> before confirmation</item>
/// <item>R13196-8: Halt steps down through <see cref="Crossings"/> so reloading directly without Explore here has no resumable trip, while an obstructed <see cref="TripOutcome.NoRoom"/> landing keeps the active paused trip intact</item>
/// <item>R13196-9: setting out while pursued keeps <see cref="RoadTravel"/> and <see cref="PartyTravel"/> in lockstep even when a production contact interrupts the 2 h escape wait</item>
/// </list>
/// </summary>
internal static class RoadTravelLiveChecks
{
    private static readonly Vector2 Field = new(-449.5f, -249.5f);

    internal static void Run()
    {
        RunRefusalsAndProductionContacts();
        RunObstructedLandingWithoutOverride();
        RunExploreHereReopenAndContinue();
        RunCampOvernightAdvancesRoadClock();
        RunWindingRiverReloadAndMidTripReplan();
        RunForecastFlipBranchSelection();
        RunHaltEndsRoadTripAndGuardsLanding();
        RunSlipAwayInterruptedDuringEscapeWait();
        RunSubmergedDepartureRefusalAndZeroAllocProbe();
        RunSightingsTracesDispatchesAndFieldTravel();
        RunRoadObstructionsNearFarAndReload();
    }

    /// <summary>
    /// Live <see cref="ITravelRules.RefusesToGo"/> during real combat blows and lit powder fuses, plus
    /// R13196-1 production road contacts (voluntary trader + forced raiders, ZERO test-only registration or MeetNow override)
    /// and post-load watch reconstruction with Exit and re-Enter.
    /// </summary>
    private static void RunRefusalsAndProductionContacts()
    {
        using Expedition trip = new();
        trip.Press("menu-play");
        Check.That(trip.Wait(20, until: () => trip.Game.SeenGrounded, asPlayed: true), "player stands on ground");
        Check.That(trip.Game.SeenRoads is not null, "ExpeditionRoads is initialized on live world start");
        Check.Equal("none", trip.Game.SeenRoadRefusal, "no refusal while standing clear on foot");

        // R13196-1: a fresh game already populates production road journeys and live RoadRanges watches with zero test registration.
        Check.That(trip.Game.SeenRoads!.Journeys.All.Count >= 2,
            $"new game seeds production road journeys ({trip.Game.SeenRoads.Journeys.All.Count})");
        Check.That(trip.Game.SeenRoads.Ranges.Watches.Count >= 4,
            $"new game registers production RoadRanges watches ({trip.Game.SeenRoads.Ranges.Watches.Count})");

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
        Check.That(trip.Game.SeenRoads.IsActive == false && trip.Game.SeenParty.Does != "Travelling",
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
        Check.That(trip.Game.SeenRoads.IsActive == false && trip.Game.SeenParty.Does != "Travelling",
            $"pressing go while a powder fuse burns is refused ({trip.Game.SeenMessage})");
        trip.Press("close");
        Check.That(trip.Wait(8, until: () => trip.Game.SeenBlast.LitCount == 0 && trip.Game.SeenRoadRefusal == "none"),
            $"powder charge finishes and clears RefusesToGo ({trip.Game.SeenRoadRefusal})");

        // 3. R13196-1: Intercept the real production friendly traveller ("wayfarer:0") WITHOUT any test-only
        //    Journeys.SetOut, Ranges.Watch, or TravelMeetingPolicyOverride!
        (Vector2 interceptFrom, Vector2 interceptTo, Vector2 chaseTarget, string traderName) = trip.Ask(game =>
        {
            ExpeditionRoads roads = game.SeenRoads!;
            Journey wayfarer = roads.Journeys.All.First(j => j.Name.StartsWith("wayfarer:", StringComparison.Ordinal));
            double nowM = wayfarer.At(roads.Clock.Now);
            double aheadM = nowM + 180d <= wayfarer.Road.Length ? nowM + 180d : wayfarer.Road.Length;
            Vector3 startSpot = wayfarer.Road.At(aheadM).Feet;
            Vector3 goalSpot = wayfarer.Road.At(0d).Feet;
            Vector3 endSpot = wayfarer.Road.At(wayfarer.Road.Length).Feet;
            return (new Vector2(startSpot.X, startSpot.Z), new Vector2(goalSpot.X, goalSpot.Z), new Vector2(endSpot.X, endSpot.Z), wayfarer.Name);
        });
        Check.That(trip.Ask(game => game.TeleportTo(interceptFrom.X, interceptFrom.Y)), "player moves onto production wayfarer road");
        Check.That(trip.Wait(20, until: () => trip.Game.SeenGrounded, asPlayed: true), "player grounded on wayfarer road");

        // R13416-1: Face a real usable overworld object until Pointing.At, Pointing.Offered, and CurrentPrompt
        // are populated by live walking updates, then open the map and start travel WITHOUT manually calling RefreshGaze.
        const string roadTargetCrateId = "crate:road-travel-pointing-r13416";
        trip.Ask(game =>
        {
            Vector3 feet = game.SeenFeet;
            double crateX = feet.X;
            double crateZ = feet.Z - 1.35d;
            double crateY = game.GroundAt(crateX, crateZ);
            game.SeenThings.SpawnLooseObject(
                roadTargetCrateId,
                WorldContainerKind.SupplyCrate,
                crateX,
                crateY,
                crateZ,
                ephemeral: false,
                saveNow: false);
            Vector3 crateLocal = game.SeenFrame.ToLocal(crateX, crateY + 0.35d, crateZ);
            Vector3 toCrate = Vector3.Normalize(crateLocal - game.SeenPlayer.LocalGaze.Eyes);
            double yawRad = Math.Atan2(toCrate.X, -toCrate.Z);
            double pitchRad = Math.Asin(Math.Clamp(toCrate.Y, -0.99f, 0.99f));
            game.SeenPlayer.LookTo(yawRad, pitchRad);
            return true;
        });
        Check.That(trip.Wait(2, until: () =>
                trip.Game.SeenThings.Pointing.At is not null
                && trip.Game.SeenThings.Pointing.Offered.Count > 0
                && trip.Game.SeenThings.CurrentPrompt is not null),
            "live walking update populated Pointing.At, Pointing.Offered, and CurrentPrompt before opening map (#13416 R13416-1)");

        trip.Press("open");
        _ = trip.Ask(game => game.Plan(interceptTo.X, interceptTo.Y));
        trip.Press("go");
        Check.That(trip.Game.SeenRoads.IsActive && trip.Game.SeenParty.Does == "Travelling",
            $"trip along production wayfarer road started ({trip.Game.SeenMessage})");
        Check.That(trip.Game.SeenLocations is { HasLivePlayerBody: false } locWhileTravelling
            && locWhileTravelling.PlayerLocation.Kind == LocationKind.Travelling
            && locWhileTravelling.PlayerLocation.IsTravelling,
            "WorldLocations reports Travelling with HasLiveBody == false during live map travel (#13416)");
        Check.That(trip.Game.SeenThings.Pointing.At is null
            && trip.Game.SeenThings.Pointing.Offered.Count == 0
            && trip.Game.SeenThings.CurrentPrompt is null,
            "starting map travel from a populated overworld target clears Pointing.At, Pointing.Offered, and CurrentPrompt without manual RefreshGaze (#13416 R13416-1)");
        trip.Ask(game => { game.SeenThings.LetGo(); return true; });
        Check.That(trip.Game.SeenThings.Pointing.At is null
            && trip.Game.SeenThings.Pointing.Offered.Count == 0
            && trip.Game.SeenThings.CurrentPrompt is null,
            "LetGo while away during map travel does not rebuild stale Pointing target or prompt (#13416 R13416-1)");
        Check.That(trip.Ask(g => g.SeenInspector()?.Find(RustyWorlds.Developing.Inspector.Nearest)) is null,
            "Inspector.Find(Nearest) returns null with zero abandoned-body leaks during live map travel (#13416)");

        Check.That(trip.Wait(30, until: () => trip.Game.SeenRoads.Meetings.Offer is not null),
            $"production RoadRanges contact opened voluntary offer ({trip.Game.SeenRoads.Readout()})");
        string watchId = trip.Game.SeenRoads.Meetings.Offer!.WatchId;
        Check.Equal(traderName, trip.Game.SeenRoads.Meetings.Offer.OtherId, "production offer names live wayfarer");
        Check.That(!trip.Game.SeenRoads.Meetings.Offer.Forced, "wayfarer contact is voluntary Offer");
        Check.Equal("encounter", trip.Game.SeenEvent, "open RoadMeetings offer surfaces encounter choices on map");
        Check.That(trip.Game.SeenRoadMeeting("status").Contains(traderName, StringComparison.Ordinal),
            $"craft.travel.meeting status reports open offer ({trip.Game.SeenRoadMeeting("status")})");

        // Reload right while the voluntary MeetingOffer is open -> watches MUST reconstruct automatically!
        trip.CloseAndBegin();
        trip.Press("menu-play");
        trip.Press("open");
        Check.That(trip.Game.SeenRoads is { IsActive: true, Meetings.Offer: { Forced: false } restoredOffer } && restoredOffer.OtherId == traderName,
            $"RoadTravel + open MeetingOffer survived CloseAndBegin ({trip.Game.SeenRoads?.Readout()})");
        Check.That(trip.Game.SeenRoads!.Ranges.Watches.Any(w => w.Id == watchId),
            $"saved contact watch '{watchId}' reconstructed automatically on reload (watches={trip.Game.SeenRoads.Ranges.Watches.Count})");
        Check.That(trip.Game.SeenRoads.Ranges.IsInRange(watchId),
            "reconstructed contact watch resumed active InRange interval across reload");
        Check.Equal("encounter", trip.Game.SeenEvent, "AskAgain re-presents restored RoadMeetings offer on open");

        // Verify Journeys.CouldCome / AlsoFits NoRoom guard with blocked driver room, then clear override and Pass!
        trip.Ask(game => { game.TravelJourneyRoomOverride = (_, _, _) => null; return true; });
        trip.Press("event", $"\"choice\":\"{TravelEvents.Meet}\"");
        Check.That(trip.Wait(60, until: () => trip.Game.SeenRoads!.Travel.LastLanding is { How: TripOutcome.NoRoom }, asPlayed: true),
            $"blocked driver room produced TripOutcome.NoRoom ({trip.Game.SeenRoads!.Travel.LastLanding})");
        Check.That(trip.Game.SeenRoads!.IsActive && trip.Game.SeenRoads.Meetings.Offer is not null,
            "NoRoom left player on road with meeting offer still open");
        trip.Ask(game => { game.TravelJourneyRoomOverride = null; return true; });

        // Pass and move beyond ExitRange -> prove REAL post-load Exit without any test watch registration!
        trip.Press("event", $"\"choice\":\"{TravelEvents.Pass}\"");
        Check.That(trip.Game.SeenRoads!.Meetings.Offer is null && trip.Game.SeenParty.Does == "Travelling",
            $"Pass cleared offer and resumed travelling ({trip.Game.SeenParty.Does})");
        Check.That(trip.Wait(20, until: () => !trip.Game.SeenRoads.Ranges.IsInRange(watchId)),
            $"post-load reconstructed watch emitted Exit once beyond ExitRange ({trip.Game.SeenRoads.Readout()})");
        Check.That(trip.Game.SeenRoads.RangeEvents.Any(e => e.WatchId == watchId && e.Event == RangeEventKind.Exit),
            "post-load Exit event recorded on reconstructed watch");

        // Turn back by planning toward the far end of wayfarer's road and chasing -> prove REAL post-load re-Enter opens a fresh MeetingOffer!
        trip.Press("pause");
        Vector2 liveChaseEnd = trip.Ask(game =>
        {
            Journey w = game.SeenRoads!.Journeys.All.First(j => j.Name == traderName);
            Vector3 end = w.Road.At(w.Road.Length).Feet;
            return new Vector2(end.X, end.Z);
        });
        _ = trip.Ask(game => game.Plan(liveChaseEnd.X, liveChaseEnd.Y));
        trip.Press("go");
        Check.That(trip.Wait(35, until: () => trip.Game.SeenRoads.Meetings.Offer is { OtherId: var who } && who == traderName),
            $"chasing wayfarer after post-load Exit triggered real post-load re-Enter and new MeetingOffer ({trip.Game.SeenRoads.Readout()}, chaseEnd={chaseTarget})");
        Check.That(trip.Game.SeenRoads.RangeEvents.Any(e => e.WatchId == watchId && e.Event == RangeEventKind.Enter),
            "post-load re-Enter event recorded on reconstructed watch");

        // 4. R13196-1: Intercept the real production hostile patrol ("raiders:0") WITHOUT TravelMeetingPolicyOverride ->
        //    production DefaultRoadContactDecision decides MeetNow (forced ambush)!
        trip.Press("event", $"\"choice\":\"{TravelEvents.Pass}\"");
        trip.Press("halt");
        trip.Press("close");
        Check.That(trip.Wait(60, until: () => !trip.Game.SeenRoads!.IsActive && !trip.Game.SeenMap, asPlayed: true),
            "stepped down before testing production raider ambush");

        (Vector2 raidFrom, Vector2 raidTo, string raiderName) = trip.Ask(game =>
        {
            ExpeditionRoads roads = game.SeenRoads!;
            Journey raiders = roads.Journeys.All.First(j => j.Name.StartsWith("raiders:", StringComparison.Ordinal));
            double nowM = raiders.At(roads.Clock.Now);
            double aheadM = nowM + 180d <= raiders.Road.Length ? nowM + 180d : raiders.Road.Length;
            Vector3 startSpot = raiders.Road.At(aheadM).Feet;
            Vector3 goalSpot = raiders.Road.At(0d).Feet;
            return (new Vector2(startSpot.X, startSpot.Z), new Vector2(goalSpot.X, goalSpot.Z), raiders.Name);
        });
        Check.That(trip.Ask(game => game.TeleportTo(raidFrom.X, raidFrom.Y)), "player moves onto production raider road");
        Check.That(trip.Wait(20, until: () => trip.Game.SeenGrounded, asPlayed: true), "player grounded on raider road");
        trip.Press("open");
        _ = trip.Ask(game => game.Plan(raidTo.X, raidTo.Y));
        // Briefly block driver room so the production MeetNow ambush holds in Forced state for refusal assertions.
        trip.Ask(game => { game.TravelJourneyRoomOverride = (_, _, _) => null; return true; });
        trip.Press("go");
        Check.That(trip.Wait(35, until: () => trip.Game.SeenRoads!.Meetings.Offer is { Forced: true } && !trip.Game.SeenRoads.Travel.IsSteppingDown, asPlayed: true),
            $"production raider patrol triggered forced MeetNow ambush without policy override ({trip.Game.SeenRoads!.Readout()})");
        Check.Equal(raiderName, trip.Game.SeenRoads.Meetings.Offer!.OtherId, "forced ambush comes from production raiders journey");
        Check.That(trip.Game.SeenRoadRefusal.Contains("bar the road", StringComparison.OrdinalIgnoreCase),
            $"RefusesToGo(false) reports production forced ambush ({trip.Game.SeenRoadRefusal})");
        Check.That(trip.Game.SeenWarning.Contains("bar the road", StringComparison.OrdinalIgnoreCase),
            $"map warning surfaces production forced ambush ({trip.Game.SeenWarning})");
        trip.Press("go");
        Check.That(trip.Game.SeenParty.Does != "Travelling", "go is refused during unresolved production forced ambush");

        // Clear driver room override and meet the ambush -> steps down cleanly onto live ground!
        trip.Ask(game => { game.TravelJourneyRoomOverride = null; return true; });
        trip.Press("event", $"\"choice\":\"{TravelEvents.Meet}\"");
        Check.That(trip.Wait(60, until: () => !trip.Game.SeenRoads!.IsActive && !trip.Game.SeenMap, asPlayed: true),
            $"meeting production forced ambush stepped down onto live ground ({trip.Game.SeenRoads!.Readout()})");
        Check.That(trip.Game.SeenRoads!.Meetings.Offer is null, "forced meeting offer cleared after landing");
    }

    /// <summary>
    /// R13196-2: A physically obstructed landing (real solid stone voxels blocking both arrival clearance and ground fit,
    /// with NO synthetic room override) fails the crossing with <see cref="TripOutcome.NoRoom"/> before committing, keeps the
    /// trip open, preserves the old physical position, and lands cleanly once the obstruction is cleared.
    /// </summary>
    private static void RunObstructedLandingWithoutOverride()
    {
        using Expedition trip = new();
        trip.Press("menu-play");
        Check.That(trip.Wait(20, until: () => trip.Game.SeenGrounded, asPlayed: true), "R13196-2: player grounded at start");
        Vector3 feetBefore = trip.Game.SeenFeet;

        trip.Press("open");
        _ = trip.Ask(game => game.Plan(Field.X, Field.Y));
        trip.Press("go");
        Check.That(trip.Wait(15, until: () => trip.Game.SeenRoads!.Travel.Distance >= 48d),
            "R13196-2: party moves past relocate threshold");
        trip.Press("pause");

        Vector2 landingSpot = trip.Game.SeenParty.At;
        double metresBefore = trip.Game.SeenRoads!.Travel.At(trip.Game.SeenRoads.Clock.Now);
        Check.That(Vector2.Distance(landingSpot, new(feetBefore.X, feetBefore.Z)) > 20f,
            "R13196-2: landing spot requires relocation");
        Check.That(trip.Wait(30, until: () => trip.Ask(g => g.SeenPlayer.ArrivalReady(landingSpot.X, landingSpot.Y)), asPlayed: true),
            "R13196-2: landing ground is ready");

        // Place REAL solid stone voxels across the landing column (NO TravelLandingRoomOverride!).
        Check.That(trip.Ask(game => game.PlaceSolidColumn(landingSpot.X, landingSpot.Y)),
            "R13196-2: placed real solid stone column at landing spot");
        Check.That(!trip.Ask(game => game.SeenPlayer.CanTeleport(landingSpot.X, game.GroundAt(landingSpot.X, landingSpot.Y) + 4d, landingSpot.Y)),
            "R13196-2: PlayerController.CanTeleport reports obstructed landing");

        trip.Press("close");
        Check.That(trip.Wait(30, until: () => trip.Game.SeenRoads!.Travel.LastLanding is { How: TripOutcome.NoRoom }, asPlayed: true),
            $"R13196-2: obstructed landing failed with TripOutcome.NoRoom before committing ({trip.Game.SeenRoads!.Travel.LastLanding})");
        Check.That(trip.Game.SeenRoads.IsActive && trip.Game.SeenMap,
            "R13196-2: failed NoRoom kept road trip open and map open");
        Check.That(Math.Abs(trip.Game.SeenRoads.Travel.At(trip.Game.SeenRoads.Clock.Now) - metresBefore) < 1e-3,
            "R13196-2: failed NoRoom preserved exact road metres");
        Check.That(Vector3.Distance(trip.Game.SeenFeet, feetBefore) < 0.5f,
            "R13196-2: player physical position stayed untouched at old spot");

        // Clear the real stone obstruction and retry Explore here -> lands cleanly at landingSpot!
        trip.Ask(game => { game.ClearSolidColumn(landingSpot.X, landingSpot.Y); return true; });
        trip.Press("close");
        Check.That(trip.Wait(60, until: () => !trip.Game.SeenRoads!.IsActive && !trip.Game.SeenMap, asPlayed: true),
            "R13196-2: retry succeeded once stone obstruction was cleared");
        Check.That(Vector2.Distance(trip.PlayerAt, landingSpot) < 4f,
            $"R13196-2: player now stands at cleared landing ({trip.PlayerAt} vs {landingSpot})");
    }

    /// <summary>
    /// R13196-6: Stepping down partway through a walk invalidates the consumed preview; reopening the map without
    /// walking away and pressing Go continues from the landing with only the unspent fraction of the first segment.
    /// </summary>
    private static void RunExploreHereReopenAndContinue()
    {
        using Expedition trip = new();
        trip.Press("menu-play");
        Check.That(trip.Wait(20, until: () => trip.Game.SeenGrounded, asPlayed: true), "R13196-6: player grounded");

        trip.Press("open");
        _ = trip.Ask(game => game.Plan(Field.X, Field.Y));
        double totalHours = trip.Game.SeenPartyTravel!.RemainingHours;
        Vector2 originalStart = trip.Game.SeenPartyTravel.Route!.Points[0];

        trip.Press("go");
        Check.That(trip.Wait(20, until: () => trip.Game.SeenRoads!.Travel.Distance >= 180d),
            "R13196-6: walked partway toward Field");
        trip.Press("pause");

        Vector2 midPos = trip.Game.SeenParty.At;
        double midRemainingHours = trip.Game.SeenPartyTravel.RemainingHours;
        Check.That(Vector2.Distance(midPos, originalStart) > 140f, "R13196-6: party progressed well past original start");
        Check.That(midRemainingHours < totalHours * 0.85d && midRemainingHours > 0.1d,
            $"R13196-6: remaining hours shrank partway ({midRemainingHours:F2}h vs {totalHours:F2}h)");

        // Step down via Explore here.
        trip.Press("close");
        Check.That(trip.Wait(60, until: () => !trip.Game.SeenRoads!.IsActive && !trip.Game.SeenMap, asPlayed: true),
            "R13196-6: Explore here stepped down cleanly");
        Check.That(trip.Game.SeenPlannedRoadPreview is null, "R13196-6: HandleRoadSteppedDown invalidated consumed plannedRoadPreview");

        // Reopen the map WITHOUT walking away -> rebuilds from landing with only the unspent first-segment fraction!
        trip.Press("open");
        TravelRoute? rebuiltRoute = trip.Game.SeenPartyTravel.Route;
        Check.That(rebuiltRoute is not null && Vector2.Distance(rebuiltRoute.Points[0], midPos) < 4f,
            $"R13196-6: rebuilt route starts at landing ({rebuiltRoute?.Points[0]} vs {midPos}), not original start ({originalStart})");
        Check.That(Math.Abs(trip.Game.SeenPartyTravel.RemainingHours - midRemainingHours) < 0.12d,
            $"R13196-6: remaining hours stayed continuous ({trip.Game.SeenPartyTravel.RemainingHours:F2}h vs {midRemainingHours:F2}h)");
        Check.That(trip.Game.SeenPlannedRoadPreview is not null, "R13196-6: fresh plannedRoadPreview built for remaining route");

        // Press Go -> starts right from midPos (never replays original start) and finishes at Field!
        trip.Press("go");
        Check.That(trip.Game.SeenRoads!.IsActive && Vector2.Distance(trip.Game.SeenRoads.CurrentPosition2D, midPos) < 4f,
            $"R13196-6: resumed RoadTravel starts at landing ({trip.Game.SeenRoads.CurrentPosition2D} vs {midPos})");
        Check.That(trip.Wait(30, until: () => trip.Game.SeenParty.Does == "Arrived"),
            "R13196-6: resumed trip completes continuously to Field");
    }

    /// <summary>
    /// R13196-4: Camping overnight and sheltering through a weather front during an active road trip advance
    /// <see cref="ExpeditionRoads.Clock"/> through the actual rest interval without moving or incurring duplicate charges,
    /// so resumed travel immediately uses post-rest daylight and post-front weather pricing.
    /// </summary>
    private static void RunCampOvernightAdvancesRoadClock()
    {
        using Expedition trip = new();
        trip.Press("menu-play");
        Check.That(trip.Wait(20, until: () => trip.Game.SeenGrounded, asPlayed: true), "R13196-4: player grounded");

        trip.Ask(game =>
        {
            game.SetNightAndHome(22.0, Vector2.Zero);
            // Summon a real rain front right over the starting path so pre-rest travel pays BOTH night AND weather cost!
            game.SummonRainFrontAt(0, 0);
            return true;
        });
        trip.Press("open");
        _ = trip.Ask(game => game.Plan(Field.X, Field.Y));
        trip.Press("go");
        Check.That(trip.Wait(15, until: () => trip.Game.SeenRoads!.Travel.Distance >= 30d || trip.Game.SeenEvent == "weather"),
            "R13196-4: party moved briefly in night + rain front");
        if (trip.Game.SeenEvent == "weather")
            trip.Press("event", $"\"choice\":\"{TravelEvents.Press}\"");
        Check.That(trip.Wait(15, until: () => trip.Game.SeenRoads!.Travel.Distance >= 30d),
            "R13196-4: party progressed under night + rain front");
        double nightStormSpeed = trip.Game.SeenRoads!.Travel.Course!.Value.Speed;
        Check.That(TravelConditionModel.IsNightAt(trip.Game.SeenRoads.Clock.Now), "R13196-4: road clock is at night before camp");

        trip.Press("pause");
        double clockBefore = trip.Game.SeenRoads.Clock.Now;
        double distBefore = trip.Game.SeenRoads.Travel.Distance;
        double satietyBefore = trip.Game.SeenRoads.Travel.CostOf(TravelConditionModel.SatietyCostKind);
        double fatigueCostBefore = trip.Game.SeenRoads.Travel.CostOf(TravelConditionModel.FatigueCostKind);

        trip.Press("camp");
        Check.That(trip.Wait(60, until: () => !TravelConditionModel.IsNightAt(trip.Game.SeenRoads.Clock.Now), asPlayed: true),
            $"R13196-4: overnight camp advanced active road clock to daylight (clock={trip.Game.SeenRoads.Clock.Now:F1}s, msg={trip.Game.SeenMessage})");
        Check.That(trip.Game.SeenRoads.IsActive, "R13196-4: road trip stays active across camp");
        Check.That(trip.Game.SeenRoads.Clock.Now > clockBefore + 250d,
            $"R13196-4: road clock advanced through full overnight rest ({clockBefore:F1} -> {trip.Game.SeenRoads.Clock.Now:F1})");
        Check.That(Math.Abs(trip.Game.SeenRoads.Travel.Distance - distBefore) < 1e-3,
            "R13196-4: overnight camp did not move the party");
        Check.That(Math.Abs(trip.Game.SeenRoads.Travel.CostOf(TravelConditionModel.SatietyCostKind) - satietyBefore) < 1e-3
            && Math.Abs(trip.Game.SeenRoads.Travel.CostOf(TravelConditionModel.FatigueCostKind) - fatigueCostBefore) < 1e-3,
            "R13196-4: overnight camp incurred zero duplicate RoadTravel charges");

        // Also test sheltering through a daytime rain front via weather event -> road clock advances through shelter hours!
        trip.Press("go");
        double daySpeed = trip.Game.SeenRoads.Travel.Course!.Value.Speed;
        Check.That(daySpeed > nightStormSpeed * 1.6d,
            $"R13196-4: resumed daytime post-front speed ({daySpeed:F2} m/s) beats pre-rest night+front speed ({nightStormSpeed:F2} m/s)");

        trip.Press("pause");
        Vector2 here = trip.Game.SeenParty.At;
        trip.Ask(game => { game.SummonRainFrontAt(here.X, here.Y); return true; });
        string raised = trip.Ask(game => game.ForceTravelEvent("weather"));
        Check.That(raised.StartsWith("weather|", StringComparison.Ordinal), $"R13196-4: weather shelter event raised ({raised})");
        double preShelterClock = trip.Game.SeenRoads.Clock.Now;
        double preShelterDist = trip.Game.SeenRoads.Travel.Distance;
        trip.Press("event", $"\"choice\":\"{TravelEvents.Shelter}\"");
        Check.That(trip.Wait(60, until: () => trip.Game.SeenRoads.Clock.Now > preShelterClock + 40d, asPlayed: true),
            $"R13196-4: sheltering from rain front advanced active road clock ({preShelterClock:F1} -> {trip.Game.SeenRoads.Clock.Now:F1})");
        Check.That(Math.Abs(trip.Game.SeenRoads.Travel.Distance - preShelterDist) < 1e-3,
            "R13196-4: weather shelter caused zero movement");
        Check.That(Math.Abs(trip.Game.SeenRoads.Clock.Now - (trip.Game.SeenHours * TravelConditionModel.WorldSecondsPerGameHour)) < 1d,
            $"R13196-4: road clock matches post-shelter world hours ({trip.Game.SeenRoads.Clock.Now:F1}s vs {trip.Game.SeenHours * 50d:F1}s)");
    }

    /// <summary>
    /// R13196-3 + R13196-5: Reloading a paused winding river journey restores <c>boatWithParty</c>, preserves intermediate
    /// river bend vertices and per-segment costs, tracks progress relative to the rebuilt route origin (never jumping ahead
    /// on cumulative <see cref="RoadTravel.Distance"/>), follows the boat along bends, and settles afloat seated in the canoe.
    /// </summary>
    private static void RunWindingRiverReloadAndMidTripReplan()
    {
        using Expedition trip = new();
        trip.Press("menu-play");
        Check.That(trip.Wait(20, until: () => trip.Game.SeenGrounded, asPlayed: true), "R13196-3: player grounded");

        Vector2[] riverPts = trip.Ask(game =>
        {
            Vector2 seed = game.FindAnyWater();
            return game.FindWindingWaterPath(seed);
        });
        trip.Ask(game => { game.PutBoatAt(BoatKind.Canoe, riverPts[0]); return true; });

        // 5-point winding river with distinct per-segment speeds.
        TravelRoute winding = new(
            "RiverBend",
            riverPts,
            [0.35, 0.70, 0.45, 0.85],
            RefinedLegs: 0,
            Modes: [LegMode.Paddle, LegMode.Paddle, LegMode.Paddle, LegMode.Paddle]);

        trip.Press("open");
        trip.Ask(game => { game.BeginWindingRiverTrip(winding); return true; });
        Check.That(trip.Game.SeenRoads!.IsActive && trip.Game.SeenBoatWithParty && trip.Game.SeenPartyTravel!.Afloat,
            "R13196-3: winding river trip started afloat with canoe");

        // Advance partway into the first bend so cumulative Distance > 20 m, then pause and reload!
        Check.That(trip.Wait(15, until: () => trip.Game.SeenRoads.Travel.Distance >= 24d),
            "R13196-3: advanced along first river bend");
        trip.Press("pause");

        trip.CloseAndBegin();
        trip.Press("menu-play");
        trip.Press("open");

        Check.That(trip.Game.SeenRoads is { IsActive: true, BoatWithParty: true },
            $"R13196-3: ExpeditionRoads restored BoatWithParty on fresh load ({trip.Game.SeenBoatReadout})");
        Check.That(trip.Game.SeenBoatWithParty, $"R13196-3: CraftSurviveProduct restored boatWithParty ({trip.Game.SeenBoatReadout})");
        TravelRoute? restoredRoute = trip.Game.SeenPartyTravel?.Route;
        Check.That(restoredRoute is { Points.Length: >= 5 },
            $"R13196-3: restored river trace preserved all intermediate bends (points={restoredRoute?.Points.Length ?? 0})");
        Check.Equal(0, trip.Game.SeenPartyTravel!.Leg, "R13196-5: reloaded river route starts at leg 0 (not skipped by cumulative Distance)");
        Check.That(trip.Game.SeenPartyTravel.Afloat && trip.Game.SeenPartyTravel.RemainingHours > 1.5d,
            $"R13196-5: reloaded river route preserves afloat mode and remaining hours ({trip.Game.SeenPartyTravel.RemainingHours:F2}h)");

        // Resume along the winding bends -> FollowBoat moves the canoe with the party!
        Vector2 boatBefore = trip.Game.SeenBoat.At;
        trip.Press("go");
        Check.That(trip.Wait(15, until: () => trip.Game.SeenRoads!.DistanceAlongBoundPartyRoute() >= 55d),
            "R13196-3: resumed river trip navigated past first bend");
        trip.Press("pause");
        Check.That(Vector2.Distance(trip.Game.SeenBoat.At, boatBefore) > 25f
            && Vector2.Distance(trip.Game.SeenBoat.At, trip.Game.SeenParty.At) < 12f,
            $"R13196-3: FollowBoat carried canoe along restored river bends ({boatBefore} -> {trip.Game.SeenBoat.At}, party={trip.Game.SeenParty.At})");

        // Step down afloat -> player settles seated aboard the canoe on the water!
        trip.Press("close");
        Check.That(trip.Wait(60, until: () => !trip.Game.SeenRoads!.IsActive && !trip.Game.SeenMap, asPlayed: true),
            "R13196-3: Explore here stepped down from restored river trip");
        Check.That(trip.Wait(5, until: () => trip.Game.SeenBoat.Seated, asPlayed: true),
            $"R13196-3: player settled afloat seated aboard the canoe ({trip.Game.SeenBoat})");

        // R13196-5 live mid-trip replan onto a shorter route after travelling > 250 m:
        // verify cumulative Travel.Distance does NOT skip the shorter replanned route straight to its final segment!
        using Expedition replan = new();
        replan.Press("menu-play");
        Check.That(replan.Wait(20, until: () => replan.Game.SeenGrounded, asPlayed: true), "R13196-5 live: player grounded");
        replan.Press("open");
        _ = replan.Ask(game => game.Plan(Field.X, Field.Y));
        replan.Press("go");
        Check.That(replan.Wait(25, until: () => replan.Game.SeenRoads!.Travel.Distance >= 260d),
            "R13196-5 live: walked >= 260 m before mid-trip replan");
        replan.Press("pause");

        Vector2 midReplan = replan.Game.SeenParty.At;
        // Replan onto a shorter ~120 m route back toward (-180, -100) while cumulative Travel.Distance >= 260 m!
        Vector2 shorterGoal = midReplan + new Vector2(120f, 0f);
        _ = replan.Ask(game => game.Plan(shorterGoal.X, shorterGoal.Y));
        double fullShorterHours = replan.Game.SeenPartyTravel!.RemainingHours;
        Check.That(fullShorterHours > 0.15d, $"R13196-5 live: shorter replan has positive remaining hours ({fullShorterHours:F2}h)");
        replan.Press("go");
        Check.That(replan.Game.SeenRoads!.Travel.Distance >= 259d, "R13196-5 live: cumulative Distance preserved across mid-trip replan");
        Check.Equal(0, replan.Game.SeenPartyTravel.Leg, "R13196-5 live: mid-trip replan starts at leg 0 immediately on go");
        replan.Wait(0.1);
        int lastLeg = replan.Game.SeenPartyTravel.Route!.LegHours.Length - 1;
        Check.That((lastLeg == 0 || replan.Game.SeenPartyTravel.Leg < lastLeg)
            && replan.Game.SeenRoads.DistanceAlongBoundPartyRoute() < 40d
            && !replan.Game.SeenPartyTravel.Afloat
            && replan.Game.SeenPartyTravel.RemainingHours > fullShorterHours * 0.5d,
            $"R13196-5 live: mid-trip replan stays well before end with accurate remaining hours ({replan.Game.SeenPartyTravel.RemainingHours:F2}h vs {fullShorterHours:F2}h, leg={replan.Game.SeenPartyTravel.Leg}/{lastLeg}, along={replan.Game.SeenRoads.DistanceAlongBoundPartyRoute():F1}m)");
    }

    /// <summary>
    /// R13196-7: When forecast conditions make walking cheaper than a candidate boat route, <see cref="CraftSurviveProduct.Plan"/>
    /// derives <see cref="PartyTravel.Route"/> and sled retention from the winning walking preview BEFORE confirmation so the
    /// displayed route, sled hitch, and <see cref="RoadTravel"/> all agree.
    /// </summary>
    private static void RunForecastFlipBranchSelection()
    {
        using Expedition trip = new();
        trip.Press("menu-play");
        Check.That(trip.Wait(20, until: () => trip.Game.SeenGrounded, asPlayed: true), "R13196-7: player grounded");

        Vector2 start = trip.PlayerAt;
        trip.Ask(game =>
        {
            // Place a canoe right beside the party (and the sled is already beside spawn!).
            game.PutBoatAt(BoatKind.Canoe, start);
            // Supply a candidate faster canoe route arcing north (Z > 60) whose base duration (0.45h) beats walking (~1.2h).
            game.TravelRiverPlanOverride = (dest, name) =>
            {
                TravelRoute river = new(
                    name,
                    [start, new(start.X, 120f), new(dest.X, 120f), dest],
                    [0.10, 0.25, 0.10],
                    RefinedLegs: 0,
                    Modes: [LegMode.Walk, LegMode.Paddle, LegMode.Walk]);
                return new RiverPlan(river, WalkingHours: 1.2d, RiverHours: 0.45d, "By canoe: 0 h against 1 h on foot.");
            };
            // Forecast a severe storm along the northern river arc (z > 40) so walking becomes cheaper!
            game.TravelForecastWeatherOverride = (_, z, _) => z > 40f ? 8.0d : 1.0d;
            return true;
        });

        trip.Press("open");
        Check.That(trip.Game.SeenBoatWithParty && trip.Game.SeenSledWithParty,
            "R13196-7: both canoe and sled start beside the party");

        // Plan under river-storm forecast -> walking MUST win before confirmation, keeping sled hitched!
        _ = trip.Ask(game => game.Plan(Field.X, Field.Y));
        Check.That(trip.Game.SeenPartyTravel!.Route is { ByBoat: false },
            $"R13196-7: under river storm forecast, party.Route uses walking alternative (ByBoat={trip.Game.SeenPartyTravel.Route?.ByBoat})");
        Check.That(trip.Game.SeenSledWithParty,
            "R13196-7: sled was NOT dropped when walking beat canoe under forecast");
        Check.That(trip.Game.SeenPlannedRoadPreview is not null
            && !trip.Game.SeenRoads!.Network!.Roads.Where(r => trip.Game.SeenPlannedRoadPreview.Legs.Any(l => l.Leg.Road == r))
                .Any(r => r.Name.Contains(":boat:", StringComparison.Ordinal)),
            "R13196-7: RoadTravel preview selected the walking branch");

        // Confirm Go -> RoadTravel walks and party stays ashore!
        trip.Press("go");
        Check.That(trip.Game.SeenRoads!.IsActive && trip.Game.SeenRoads.CurrentMode == LegMode.Walk && !trip.Game.SeenPartyTravel.Afloat,
            "R13196-7: confirmed trip walks on RoadTravel matching displayed walking route");
        trip.Press("halt");
        trip.Press("close");
        Check.That(trip.Wait(60, until: () => !trip.Game.SeenRoads.IsActive && !trip.Game.SeenMap, asPlayed: true),
            "R13196-7: stepped back down at start");

        // Now clear the storm forecast and re-plan -> canoe wins and drops the sled only now!
        trip.Ask(game => { game.TravelForecastWeatherOverride = null; return true; });
        trip.Press("open");
        _ = trip.Ask(game => game.Plan(Field.X, Field.Y));
        Check.That(trip.Game.SeenPartyTravel!.Route is { ByBoat: true },
            "R13196-7: under clear forecast, party.Route selects faster canoe branch");
        Check.That(!trip.Game.SeenSledWithParty,
            "R13196-7: canoe drops sled only once boat branch wins preview");
    }

    /// <summary>
    /// R13196-8: Pressing Halt during an active road trip steps down through <see cref="Crossings"/> and persists
    /// <c>Travel == null</c> so reloading directly without Explore here does NOT resurrect the abandoned route;
    /// when landing fails with real voxel <see cref="TripOutcome.NoRoom"/>, Halt keeps the active paused road trip intact.
    /// </summary>
    private static void RunHaltEndsRoadTripAndGuardsLanding()
    {
        using Expedition trip = new();
        trip.Press("menu-play");
        Check.That(trip.Wait(20, until: () => trip.Game.SeenGrounded, asPlayed: true), "R13196-8: player grounded");

        // 1. Halt on clear ground midway -> steps down, ends RoadTravel, and direct reload (without close) has NO resumable trip.
        trip.Press("open");
        _ = trip.Ask(game => game.Plan(Field.X, Field.Y));
        trip.Press("go");
        Check.That(trip.Wait(20, until: () => trip.Game.SeenRoads!.Travel.Distance >= 60d),
            "R13196-8: walked >= 60 m before halting");

        Vector2 haltSpot = trip.Game.SeenParty.At;
        trip.Press("halt");
        Check.That(trip.Wait(60, until: () => !trip.Game.SeenRoads!.IsActive, asPlayed: true),
            $"R13196-8: Halt completed step-down and ended RoadTravel ({trip.Game.SeenRoads!.Readout()}, msg={trip.Game.SeenMessage})");
        Check.That(trip.Game.SeenMap, "R13196-8: Halt keeps the map open");
        Check.That(trip.Game.SeenPartyTravel!.Route is null && trip.Game.SeenParty.Does == "Idle",
            $"R13196-8: Halt abandoned PartyTravel route (state={trip.Game.SeenParty.Does}, route={trip.Game.SeenPartyTravel.Route is not null})");
        Check.That(Vector2.Distance(trip.PlayerAt, haltSpot) < 4f,
            $"R13196-8: player settled at halt position ({trip.PlayerAt} vs {haltSpot})");

        // Direct reload WITHOUT pressing close / Explore here -> must NOT resurrect the abandoned road trip!
        trip.CloseAndBegin();
        trip.Press("menu-play");
        trip.Press("open");
        Check.That(trip.Game.SeenRoads is { IsActive: false },
            $"R13196-8: direct reload after Halt has no active RoadTravel ({trip.Game.SeenRoads?.Readout()})");
        Check.That(trip.Game.SeenPartyTravel!.Route is null && trip.Game.SeenParty.Does == "Idle",
            $"R13196-8: direct reload after Halt has no resumable route (state={trip.Game.SeenParty.Does})");
        Check.That(Vector2.Distance(trip.PlayerAt, haltSpot) < 4f,
            $"R13196-8: player stayed at halt spot across reload ({trip.PlayerAt} vs {haltSpot})");

        // 2. Halt onto real voxel-obstructed ground (NoRoom) -> keeps active paused RoadTravel and route intact, then succeeds once cleared!
        using Expedition blocked = new();
        blocked.Press("menu-play");
        Check.That(blocked.Wait(20, until: () => blocked.Game.SeenGrounded, asPlayed: true), "R13196-8: blocked-halt player grounded");
        Vector3 feetBefore = blocked.Game.SeenFeet;
        blocked.Press("open");
        _ = blocked.Ask(game => game.Plan(Field.X, Field.Y));
        blocked.Press("go");
        Check.That(blocked.Wait(20, until: () => blocked.Game.SeenRoads!.Travel.Distance >= 48d),
            "R13196-8: walked past relocate threshold before obstructed halt");
        blocked.Press("pause");

        Vector2 blockedSpot = blocked.Game.SeenParty.At;
        float straightDist = Vector2.Distance(blockedSpot, new(feetBefore.X, feetBefore.Z));
        Check.That(straightDist > 20f,
            $"R13196-8: obstructed halt spot requires relocation (straight={straightDist:F1}m, road={blocked.Game.SeenRoads!.Travel.Distance:F1}m)");
        Check.That(blocked.Wait(30, until: () => blocked.Ask(g => g.SeenPlayer.ArrivalReady(blockedSpot.X, blockedSpot.Y)), asPlayed: true),
            "R13196-8: obstructed halt ground is ready");
        Check.That(blocked.Ask(game => game.PlaceSolidColumn(blockedSpot.X, blockedSpot.Y)),
            "R13196-8: placed solid stone column at halt spot");

        blocked.Press("halt");
        Check.That(blocked.Wait(30, until: () => blocked.Game.SeenRoads!.Travel.LastLanding is { How: TripOutcome.NoRoom }, asPlayed: true),
            $"R13196-8: obstructed Halt failed with TripOutcome.NoRoom ({blocked.Game.SeenRoads!.Travel.LastLanding})");
        Check.That(blocked.Game.SeenRoads.IsActive, "R13196-8: failed Halt kept RoadTravel active");
        Check.That(blocked.Game.SeenPartyTravel!.Route is not null && blocked.Game.SeenParty.Does == "Paused",
            $"R13196-8: failed Halt retained paused party route (state={blocked.Game.SeenParty.Does}, route={blocked.Game.SeenPartyTravel.Route is not null})");
        Check.That(Vector3.Distance(blocked.Game.SeenFeet, feetBefore) < 0.5f,
            "R13196-8: failed Halt kept player at previous physical spot");

        // Clear the obstruction and retry Halt -> now steps down cleanly and direct reload confirms no resumable trip!
        _ = blocked.Ask(game => game.ClearSolidColumn(blockedSpot.X, blockedSpot.Y));
        blocked.Press("halt");
        Check.That(blocked.Wait(60, until: () => !blocked.Game.SeenRoads!.IsActive, asPlayed: true),
            $"R13196-8: retried Halt succeeded once stone column cleared ({blocked.Game.SeenRoads!.Readout()}, msg={blocked.Game.SeenMessage})");
        Check.That(blocked.Game.SeenPartyTravel!.Route is null && blocked.Game.SeenParty.Does == "Idle",
            "R13196-8: retried Halt cleared route and stopped party");
        blocked.CloseAndBegin();
        blocked.Press("menu-play");
        blocked.Press("open");
        Check.That(blocked.Game.SeenRoads is { IsActive: false } && blocked.Game.SeenPartyTravel!.Route is null,
            "R13196-8: reload after retried Halt has no resumable road trip");

        // 3. Reloading immediately after a failed NoRoom Halt preserves the active paused road trip on disk!
        using Expedition blockedReload = new();
        blockedReload.Press("menu-play");
        Check.That(blockedReload.Wait(20, until: () => blockedReload.Game.SeenGrounded, asPlayed: true), "R13196-8: reload-after-NoRoom player grounded");
        blockedReload.Press("open");
        _ = blockedReload.Ask(game => game.Plan(Field.X, Field.Y));
        blockedReload.Press("go");
        Check.That(blockedReload.Wait(20, until: () => blockedReload.Game.SeenRoads!.Travel.Distance >= 48d),
            "R13196-8: reload-after-NoRoom walked past relocate threshold");
        blockedReload.Press("pause");
        Vector2 reloadBlockedSpot = blockedReload.Game.SeenParty.At;
        Check.That(blockedReload.Wait(30, until: () => blockedReload.Ask(g => g.SeenPlayer.ArrivalReady(reloadBlockedSpot.X, reloadBlockedSpot.Y)), asPlayed: true),
            "R13196-8: reload-after-NoRoom ground ready");
        Check.That(blockedReload.Ask(game => game.PlaceSolidColumn(reloadBlockedSpot.X, reloadBlockedSpot.Y)),
            "R13196-8: reload-after-NoRoom placed solid stone column");
        blockedReload.Press("halt");
        Check.That(blockedReload.Wait(30, until: () => blockedReload.Game.SeenRoads!.Travel.LastLanding is { How: TripOutcome.NoRoom }, asPlayed: true),
            "R13196-8: reload-after-NoRoom Halt failed with NoRoom");
        blockedReload.CloseAndBegin();
        blockedReload.Press("menu-play");
        blockedReload.Press("open");
        Check.That(blockedReload.Game.SeenRoads is { IsActive: true } && blockedReload.Game.SeenPartyTravel!.Route is not null && blockedReload.Game.SeenParty.Does == "Paused",
            $"R13196-8: reload immediately after failed NoRoom Halt preserved active paused trip ({blockedReload.Game.SeenRoads?.Readout()}, state={blockedReload.Game.SeenParty.Does})");
    }

    /// <summary>
    /// R13196-9: When setting out while pursued (<see cref="CraftSurviveProduct.StartPursuit"/>) and a production road
    /// traveller enters contact during the 2 h escape wait, <see cref="RoadMeetings"/> opens the offer, both
    /// <see cref="RoadTravel"/> and <see cref="PartyTravel"/> stay paused in lockstep (the party never advances past
    /// <see cref="RoadTravel"/>), clocks stay matched, and answering Pass resumes both together.
    /// </summary>
    private static void RunSlipAwayInterruptedDuringEscapeWait()
    {
        using Expedition trip = new();
        trip.Press("menu-play");
        Check.That(trip.Wait(20, until: () => trip.Game.SeenGrounded, asPlayed: true), "R13196-9: player grounded");

        // Stand 100 m ahead of production wayfarer:0 (speed 4 m/s -> reaches 22 m contact in ~19.5 s, well inside the 100 s escape wait).
        (Vector2 waitSpot, Vector2 goalSpot, string traderName) = trip.Ask(game =>
        {
            ExpeditionRoads roads = game.SeenRoads!;
            Journey wayfarer = roads.Journeys.All.First(j => j.Name.StartsWith("wayfarer:", StringComparison.Ordinal));
            double nowM = wayfarer.At(roads.Clock.Now);
            double aheadM = nowM + 100d <= wayfarer.Road.Length ? nowM + 100d : Math.Max(0d, nowM - 100d);
            double destM = aheadM >= nowM ? wayfarer.Road.Length : 0d;
            Vector3 startPos = wayfarer.Road.At(aheadM).Feet;
            Vector3 endPos = wayfarer.Road.At(destM).Feet;
            return (new Vector2(startPos.X, startPos.Z), new Vector2(endPos.X, endPos.Z), wayfarer.Name);
        });
        Check.That(trip.Ask(game => game.TeleportTo(waitSpot.X, waitSpot.Y)), "R13196-9: player moved onto wayfarer road");
        Check.That(trip.Wait(20, until: () => trip.Game.SeenGrounded, asPlayed: true), "R13196-9: player grounded on wayfarer road");

        // Put pursuit active so pressing Go executes SlipAway() -> AdvanceWhileStationary(100 s).
        trip.Ask(game => { game.StartPursuit(); return true; });
        trip.Press("open");
        Check.That(trip.Game.SeenWarning.Contains("still after you", StringComparison.Ordinal),
            $"R13196-9: pursuit warning shown ({trip.Game.SeenWarning})");
        _ = trip.Ask(game => game.Plan(goalSpot.X, goalSpot.Y));
        trip.Press("go");

        // Production wayfarer:0 entered contact during the 2 h escape wait -> RoadTravel paused with MeetingOffer AND party stayed paused!
        Check.That(trip.Game.SeenRoads is { IsActive: true, IsTravelMoving: false, Meetings.Offer: { OtherId: var who } } && who == traderName,
            $"R13196-9: escape wait interrupted by production {traderName} contact ({trip.Game.SeenRoads?.Readout()}, msg={trip.Game.SeenMessage})");
        Check.Equal("Paused", trip.Game.SeenParty.Does,
            $"R13196-9: party stayed Paused instead of advancing ahead of RoadTravel (state={trip.Game.SeenParty.Does})");
        Check.Equal("encounter", trip.Game.SeenEvent, "R13196-9: interrupted escape surfaced road meeting choices");
        Check.That(Math.Abs(trip.Game.SeenRoads!.Clock.Now - (trip.Game.SeenHours * TravelConditionModel.WorldSecondsPerGameHour)) < 1d,
            $"R13196-9: RoadTravel clock and world clock stayed matched on interrupted escape ({trip.Game.SeenRoads.Clock.Now:F1}s vs {trip.Game.SeenHours * 50d:F1}s)");

        // Waiting while interrupted must NOT move PartyTravel ahead of RoadTravel!
        Vector2 pausedAt = trip.Game.SeenParty.At;
        trip.Wait(1.5);
        Check.That(Vector2.Distance(trip.Game.SeenParty.At, pausedAt) < 0.1f
            && Vector2.Distance(trip.Game.SeenParty.At, trip.Game.SeenRoads.CurrentPosition2D) < 1f,
            $"R13196-9: party remained stationary while RoadTravel waited on offer ({trip.Game.SeenParty.At} vs {pausedAt})");

        // Answering Pass clears the offer and resumes BOTH RoadTravel and PartyTravel together!
        trip.Press("event", $"\"choice\":\"{TravelEvents.Pass}\"");
        Check.That(trip.Game.SeenRoads.IsTravelMoving && trip.Game.SeenParty.Does == "Travelling",
            $"R13196-9: Pass resumed both RoadTravel and PartyTravel ({trip.Game.SeenRoads.Readout()}, party={trip.Game.SeenParty.Does})");
        double distStart = trip.Game.SeenRoads.Travel.Distance;
        Check.That(trip.Wait(15, until: () => trip.Game.SeenRoads!.Travel.Distance >= distStart + 40d),
            "R13196-9: both advanced along road after Pass");
        Check.That(Vector2.Distance(trip.Game.SeenParty.At, trip.Game.SeenRoads.CurrentPosition2D) < 1.5f,
            $"R13196-9: party and RoadTravel stayed in lockstep after Pass ({trip.Game.SeenParty.At} vs {trip.Game.SeenRoads.CurrentPosition2D})");
    }

    /// <summary>
    /// #13244 R13244-1 &amp; R13244-2:
    /// 1. Crouching under shallow overworld water submerges airways without swimming; opening the map leaves submersion
    ///    intact and setting out via Go is refused with <see cref="AirRules.DefaultUnseenRefusal"/> without advancing time
    ///    or moving the party on BOTH the production <see cref="ExpeditionRoads"/> path and the fallback <see cref="PartyTravel"/> path,
    ///    then succeeds on both paths once surfaced.
    /// 2. Production <see cref="PlayerController.SampleLiveWater"/> + <see cref="InWater.Prepare"/> allocates zero bytes per step
    ///    on dry overworld ground (no per-step <see cref="Modules.Terrain.TerrainWorld.WaveState"/> delegate allocation).
    /// </summary>
    private static void RunSubmergedDepartureRefusalAndZeroAllocProbe()
    {
        using Expedition trip = new();
        trip.Press("menu-play");
        Check.That(trip.Wait(20, until: () => trip.Game.SeenGrounded, asPlayed: true), "R13244: player grounded");

        // R13244-2: warm up JIT and assert 0-byte allocation across 120 production SampleLiveWater + InWater.Prepare calls on dry ground.
        long liveDryAlloc = trip.Ask(game =>
        {
            PlayerController controller = game.SeenPlayer;
            BodySize body = new(PlayerConstants.CapsuleRadius, PlayerBody.Height(CharacterStance.Standing));
            CharacterMotion rest = PlayerBody.AtRest(controller.LocalPosition);
            InWater probeSwim = PlayerSwimming.Create(() => Modules.Rpg.CharacterAttributes.Starting);
            for (int i = 0; i < 4; i++)
            {
                WaterFact wf = controller.SampleLiveWater(wasSwimming: false);
                _ = probeSwim.Prepare(wf, controller.LocalPosition, body, 0f, (float)PlayerConstants.ControllerStepSeconds, rest);
            }
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 120; i++)
            {
                WaterFact wf = controller.SampleLiveWater(wasSwimming: false);
                _ = probeSwim.Prepare(wf, controller.LocalPosition, body, 0f, (float)PlayerConstants.ControllerStepSeconds, rest);
            }
            return GC.GetAllocatedBytesForCurrentThread() - before;
        });
        Check.Equal(0L, liveDryAlloc, $"R13244-2: production PlayerController.SampleLiveWater dry path allocates zero bytes (allocated {liveDryAlloc})");

        // R13244-1: crouch under shallow (1.0 m) overworld water -> airways submerged without entering Swimming.
        trip.Ask(game =>
        {
            game.SeenPlayer.WaterFactOverride = localFeet => WaterFact.Still(localFeet.Y + 1.0f, localFeet.Y);
            return true;
        });
        trip.Key(KeyboardControl.ControlLeft, InputEdge.Pressed);
        Check.That(trip.Wait(2, until: () => trip.Game.SeenPlayer.AirwaysSubmerged && !trip.Game.SeenPlayer.Swimming),
            $"R13244-1: crouching under shallow water submerges airways without swimming (state={trip.Game.SeenPlayer.WaterState}, air={trip.Game.SeenPlayer.AirwaysSubmerged})");
        Check.Equal(AirRules.DefaultUnseenRefusal, trip.Game.SeenSurvival.RefusesUnseen(),
            "R13244-1: SurvivalModule.RefusesUnseen returns airway refusal while submerged");
        Check.Equal(AirRules.DefaultUnseenRefusal, trip.Game.SeenRoadRefusal,
            "R13244-1: ITravelRules.RefusesToGo reports airway refusal while submerged");

        // Open map while submerged: OpenMap leaves submersion intact and Go on production ExpeditionRoads path is refused!
        trip.Press("open");
        Check.That(trip.Game.SeenPlayer.AirwaysSubmerged && trip.Game.SeenSurvival.RefusesUnseen() == AirRules.DefaultUnseenRefusal,
            "R13244-1: opening the map leaves submersion and airway refusal intact");
        _ = trip.Ask(game => game.Plan(Field.X, Field.Y));
        double hoursBeforeRoads = trip.Game.SeenHours;
        Vector2 partyBeforeRoads = trip.Game.SeenParty.At;
        trip.Press("go");
        Check.Equal(AirRules.DefaultUnseenRefusal, trip.Game.SeenMessage,
            $"R13244-1: Go on road path returns airway refusal ({trip.Game.SeenMessage})");
        Check.That(trip.Game.SeenRoads is { IsActive: false } && trip.Game.SeenParty.Does != "Travelling",
            $"R13244-1: Go on road path does not start travelling ({trip.Game.SeenParty.Does})");
        trip.Wait(1.0);
        Check.That(Math.Abs(trip.Game.SeenHours - hoursBeforeRoads) < 1e-6 && Vector2.Distance(trip.Game.SeenParty.At, partyBeforeRoads) < 1e-4f,
            $"R13244-1: refused road departure advances neither time ({trip.Game.SeenHours - hoursBeforeRoads:F6}h) nor party ({trip.Game.SeenParty.At} vs {partyBeforeRoads})");

        // Still submerged on the map, test the fallback PartyTravel path (expeditionRoads == null): MUST also refuse!
        ExpeditionRoads? savedRoads = trip.Ask(game =>
        {
            ExpeditionRoads? prev = game.SeenRoads;
            game.SetExpeditionRoadsForTest(null);
            return prev;
        });
        double hoursBeforeFallback = trip.Game.SeenHours;
        Vector2 partyBeforeFallback = trip.Game.SeenParty.At;
        trip.Press("go");
        Check.Equal(AirRules.DefaultUnseenRefusal, trip.Game.SeenMessage,
            $"R13244-1: Go on fallback party path returns airway refusal ({trip.Game.SeenMessage})");
        Check.That(trip.Game.SeenParty.Does != "Travelling",
            $"R13244-1: Go on fallback party path does not start travelling ({trip.Game.SeenParty.Does})");
        trip.Wait(1.0);
        Check.That(Math.Abs(trip.Game.SeenHours - hoursBeforeFallback) < 1e-6 && Vector2.Distance(trip.Game.SeenParty.At, partyBeforeFallback) < 1e-4f,
            $"R13244-1: refused fallback departure advances neither time ({trip.Game.SeenHours - hoursBeforeFallback:F6}h) nor party ({trip.Game.SeenParty.At} vs {partyBeforeFallback})");

        // Surface in live play (release crouch and leave shallow water), then verify Go succeeds on BOTH fallback and road paths!
        trip.Press("close");
        trip.Key(KeyboardControl.ControlLeft, InputEdge.Released);
        trip.Ask(game => { game.SeenPlayer.WaterFactOverride = null; return true; });
        Check.That(trip.Wait(2, until: () => !trip.Game.SeenPlayer.AirwaysSubmerged && trip.Game.SeenSurvival.RefusesUnseen() is null),
            "R13244-1: surfacing clears airway submersion and unseen refusal");

        // 1) Fallback party path succeeds after surfacing.
        trip.Press("open");
        _ = trip.Ask(game => game.Plan(Field.X, Field.Y));
        double fallbackStartHours = trip.Game.SeenHours;
        Vector2 fallbackStartAt = trip.Game.SeenParty.At;
        trip.Press("go");
        Check.Equal("Travelling", trip.Game.SeenParty.Does,
            $"R13244-1: fallback party Go succeeds after surfacing ({trip.Game.SeenMessage})");
        Check.That(trip.Wait(2.0, until: () => trip.Game.SeenHours > fallbackStartHours + 0.05 && Vector2.Distance(trip.Game.SeenParty.At, fallbackStartAt) > 1f),
            "R13244-1: surfaced fallback party travel advances clock and moves party");
        trip.Press("halt");

        // 2) Production ExpeditionRoads path succeeds after surfacing.
        trip.Ask(game => { game.SetExpeditionRoadsForTest(savedRoads); return true; });
        _ = trip.Ask(game => game.Plan(Field.X, Field.Y));
        double roadStartHours = trip.Game.SeenHours;
        Vector2 roadStartAt = trip.Game.SeenParty.At;
        trip.Press("go");
        Check.That(trip.Game.SeenRoads is { IsActive: true } && trip.Game.SeenParty.Does == "Travelling",
            $"R13244-1: production road Go succeeds after surfacing ({trip.Game.SeenMessage})");
        Check.That(trip.Wait(2.0, until: () => trip.Game.SeenHours > roadStartHours + 0.05 && Vector2.Distance(trip.Game.SeenParty.At, roadStartAt) > 1f),
            "R13244-1: surfaced road travel advances clock and moves party");
    }

    /// <summary>
    /// #13245 live headless integration proof over <see cref="CraftSurviveProduct"/>:
    /// <list type="bullet">
    /// <item>Production road traffic wires directed <see cref="RoadSightings"/> watches over shared <c>WanderingNoticingModule</c> <c>Knowledge</c> &amp; <c>Traces</c></item>
    /// <item>Regional <see cref="FieldNetwork"/> routes open ground with real <see cref="FieldRoad"/> legs and persists <see cref="FieldRoadState"/> cleanly across <c>CloseAndBegin</c></item>
    /// <item>Terrain-gated spotting, loss-of-sight freeze (<c>Live -> LastSeen</c>), hidden-party non-leakage, track discovery, and dated dispatches persist across reload without leaking live hidden positions in <c>craft.travel.sightings</c></item>
    /// </list>
    /// </summary>
    private static void RunSightingsTracesDispatchesAndFieldTravel()
    {
        using Expedition trip = new();
        trip.Press("menu-play");
        Check.That(trip.Wait(20, until: () => trip.Game.SeenGrounded, asPlayed: true), "#13245: player grounded");

        // 1. Fresh world initializes both FieldNetwork and directed RoadSightings watches over production road traffic.
        Check.That(trip.Game.SeenRoads is { HasFieldNetwork: true }, "#13245: regional FieldNetwork is attached on live world start");
        Check.That(trip.Game.SeenRoads!.Sightings.Watches.Count >= 4,
            $"#13245: production road traffic registers directed SightingWatches ({trip.Game.SeenRoads.Sightings.Watches.Count})");
        Check.Equal("No road sightings.", trip.Game.SeenRoadSightings,
            "#13245: unseen production traffic leaks nothing into craft.travel.sightings");

        // 2. Plan across open ground on regional map -> FieldNetwork generates real FieldRoad leg; save mid-field & reload!
        trip.Press("open");
        _ = trip.Ask(game => game.Plan(Field.X, Field.Y));
        Check.That(trip.Game.SeenPlannedRoadPreview is { Legs.Count: > 0 } preview
            && preview.Legs.Any(l => FieldRoad.IsFieldRoad(l.Leg.Road)),
            "#13245: regional open-ground plan uses FieldNetwork FieldRoad leg");

        trip.Press("go");
        Check.That(trip.Wait(15, until: () => trip.Game.SeenRoads!.Travel.Distance >= 140d),
            "#13245: advanced midway across FieldRoad leg");
        trip.Press("pause");

        Vector2 midFieldAt = trip.Game.SeenParty.At;
        double midFieldDist = trip.Game.SeenRoads!.Travel.Distance;
        double midFieldFatigue = trip.Game.SeenRoads.Travel.CostOf(TravelConditionModel.FatigueCostKind);

        trip.CloseAndBegin();
        trip.Press("menu-play");
        trip.Press("open");
        Check.That(trip.Game.SeenRoads is { IsActive: true, HasFieldNetwork: true }
            && trip.Game.SeenRoads.Travel.Legs.Any(l => FieldRoad.IsFieldRoad(l.Road)),
            "#13245: mid-field FieldRoadState restored cleanly across CloseAndBegin");
        Check.That(Vector2.Distance(trip.Game.SeenParty.At, midFieldAt) < 1.5f
            && Math.Abs(trip.Game.SeenRoads!.Travel.Distance - midFieldDist) < 1e-2
            && Math.Abs(trip.Game.SeenRoads.Travel.CostOf(TravelConditionModel.FatigueCostKind) - midFieldFatigue) < 1e-3,
            $"#13245: mid-field position/distance/fatigue survived reload ({trip.Game.SeenParty.At} vs {midFieldAt})");

        trip.Press("go");
        Check.That(trip.Wait(30, until: () => trip.Game.SeenParty.Does == "Arrived"),
            "#13245: reloaded mid-field FieldRoad trip completed to Field");
        trip.Press("close");
        Check.That(trip.Wait(60, until: () => !trip.Game.SeenRoads!.IsActive && !trip.Game.SeenMap, asPlayed: true),
            "#13245: stepped down after FieldRoad arrival");

        // 2b. R13245-2: Let wayfarer:0 turn around onto wayfarer-road:0:rev while player stands off that road,
        //     save and reload via CloseAndBegin -> permanent road network keeps canonical wayfarer-road:0 (10 m/s),
        //     excludes :rev patrol reversals, and preserves identical road-join preview & price!
        (Spot joinFrom, Spot joinTo, double previewAt, double beforeDuration, double beforeDistance, string[] beforeLegs, double beforeSpeed) = trip.Ask(game =>
        {
            ExpeditionRoads roads = game.SeenRoads!;
            Road permanentTraderRoad = roads.PermanentNetwork!.Roads.Single(r => r.Name == "wayfarer-road:0");
            Vector3 pStart = permanentTraderRoad.At(Math.Min(40d, permanentTraderRoad.Length * 0.15d)).Feet;
            Vector3 pEnd = permanentTraderRoad.At(Math.Max(0d, permanentTraderRoad.Length - Math.Min(40d, permanentTraderRoad.Length * 0.15d))).Feet;
            Spot from = new(Modules.Actors.GameActors.Land, pStart);
            Spot to = new(Modules.Actors.GameActors.Land, pEnd);
            double at = roads.Clock.Now;
            RouteChoices choices = roads.PreviewFieldRoutes(TravelPoint.Field(from, layer: 0), TravelPoint.Field(to, layer: 0), startTime: at);
            Check.That(choices.HasRoute && choices.Best is { Legs.Count: > 0 },
                $"R13245-2: road-join preview succeeded before return patrol ({choices.WhyNot})");
            RoutePreview best = choices.Best!;
            Check.That(best.Legs.Any(l => l.Leg.Road.Name == "wayfarer-road:0"),
                $"R13245-2: preview joins canonical wayfarer-road:0 before reload ({string.Join(",", best.Legs.Select(l => l.Leg.Road.Name))})");
            double speed = roads.Profiles["wayfarer-road:0"].Segments[0].BaseSpeedMetresPerSecond;
            return (from, to, at, best.Duration, best.Distance, best.Legs.Select(l => l.Leg.Road.Name).ToArray(), speed);
        });

        // Advance clock while player stands off-road until wayfarer:0 turns around onto wayfarer-road:0:rev, then save & reload.
        trip.Ask(game =>
        {
            ExpeditionRoads roads = game.SeenRoads!;
            Check.That(!roads.IsActive, "R13245-2: player is off-road before patrol turnaround");
            Journey wayfarer = roads.Journeys.All.Single(j => j.Name == "wayfarer:0");
            double remainingSeconds = ((wayfarer.Road.Length - wayfarer.At(roads.Clock.Now)) / wayfarer.Speed) + 15d;
            game.AdvanceWorldClockAndSaveRoads(remainingSeconds);
            Journey returning = roads.Journeys.All.Single(j => j.Name == "wayfarer:0");
            Check.Equal("wayfarer-road:0:rev", returning.Road.Name,
                $"R13245-2: wayfarer:0 reversed onto return patrol road ({returning.Road.Name})");
            return true;
        });

        trip.CloseAndBegin();
        trip.Press("menu-play");
        trip.Ask(game =>
        {
            ExpeditionRoads roads = game.SeenRoads!;
            Journey afterReturning = roads.Journeys.All.Single(j => j.Name == "wayfarer:0");
            Check.Equal("wayfarer-road:0:rev", afterReturning.Road.Name,
                $"R13245-2: returning patrol survived reload on :rev ({afterReturning.Road.Name})");
            Check.That(roads.PermanentNetwork is not null
                && roads.PermanentNetwork.Roads.Any(r => r.Name == "wayfarer-road:0")
                && !roads.PermanentNetwork.Roads.Any(r => r.Name.EndsWith(ExpeditionRoads.PatrolReverseSuffix, StringComparison.Ordinal)),
                $"R13245-2: PermanentNetwork keeps canonical wayfarer-road:0 and excludes :rev ({string.Join(",", roads.PermanentNetwork?.Roads.Select(r => r.Name) ?? [])})");
            Check.Equal(beforeSpeed, roads.Profiles["wayfarer-road:0"].Segments[0].BaseSpeedMetresPerSecond,
                "R13245-2: permanent wayfarer-road:0 keeps its 10 m/s cleared-road speed across reload");

            RouteChoices afterChoices = roads.PreviewFieldRoutes(TravelPoint.Field(joinFrom, layer: 0), TravelPoint.Field(joinTo, layer: 0), startTime: previewAt);
            Check.That(afterChoices.HasRoute && afterChoices.Best is { Legs.Count: > 0 },
                $"R13245-2: road-join preview succeeded after reload ({afterChoices.WhyNot})");
            RoutePreview bestAfter = afterChoices.Best!;
            Check.That(bestAfter.Legs.Any(l => l.Leg.Road.Name == "wayfarer-road:0")
                && !bestAfter.Legs.Any(l => l.Leg.Road.Name.EndsWith(ExpeditionRoads.PatrolReverseSuffix, StringComparison.Ordinal)),
                $"R13245-2: post-reload preview still joins canonical wayfarer-road:0 ({string.Join(",", bestAfter.Legs.Select(l => l.Leg.Road.Name))})");
            Check.That(Math.Abs(bestAfter.Duration - beforeDuration) < 1e-3 && Math.Abs(bestAfter.Distance - beforeDistance) < 1e-2,
                $"R13245-2: post-reload road-join price and distance match before reload (dur {bestAfter.Duration:F3} vs {beforeDuration:F3}, dist {bestAfter.Distance:F2} vs {beforeDistance:F2}, beforeLegs=[{string.Join(",", beforeLegs)}], afterLegs=[{string.Join(",", bestAfter.Legs.Select(l => l.Leg.Road.Name))}])");
            return true;
        });

        // 3. Live spotting -> loss of sight behind cover -> reload -> frozen LastSeen & dated dispatch & road tracks persist without leaking live position!
        (Vector2 approachFrom, Vector2 approachTo, string traderName, Spot bendTrackSpot) = trip.Ask(game =>
        {
            ExpeditionRoads roads = game.SeenRoads!;
            Journey wayfarer = roads.Journeys.All.First(j => j.Name.StartsWith("wayfarer:", StringComparison.Ordinal));
            double nowM = wayfarer.At(roads.Clock.Now);
            double aheadM = Math.Min(wayfarer.Road.Length, nowM + 110d);
            Spot start = wayfarer.Road.At(aheadM);
            Spot goal = wayfarer.Road.At(0d);
            Spot trackSpot = wayfarer.Road.At(Math.Min(wayfarer.Road.Length, nowM + 75d));
            return (new Vector2(start.Feet.X, start.Feet.Z), new Vector2(goal.Feet.X, goal.Feet.Z), wayfarer.Name, trackSpot);
        });
        Check.That(trip.Ask(game => game.TeleportTo(approachFrom.X, approachFrom.Y)), "#13245: player moved onto wayfarer road for sightings check");
        Check.That(trip.Wait(20, until: () => trip.Game.SeenGrounded, asPlayed: true), "#13245: player grounded on wayfarer road");

        // Drop road tracks AND an unrelated gunshot trace in the shared Traces store at the same watched bend (R13245-1),
        // plus deliver a dated scout dispatch about raiders:0!
        trip.Ask(game =>
        {
            ExpeditionRoads roads = game.SeenRoads!;
            roads.RoadTraces.Leaves(Modules.Noticing.WanderingNoticingIds.TraceShot, Math.Max(0d, roads.Clock.Now - 5d), bendTrackSpot, on: "flintlock-pistol");
            roads.LeaveRoadTrack("lost-caravan", bendTrackSpot, at: Math.Max(0d, roads.Clock.Now - 20d));
            roads.WatchRoadTracks("live-bend-tracks", bendTrackSpot, withinMetres: 24d);
            Spot pastRaider = new("land", new Vector3(300f, 0f, -200f), MathF.PI * 0.5f);
            roads.DeliverDatedDispatch("player", "raiders:0", pastRaider, observedAt: Math.Max(0d, roads.Clock.Now - 40d));
            // Allow clear sighting initially, then flip to hidden after first spot to prove loss-of-sight freeze!
            game.TravelSightingCheckOverride = (watch, _, _, tgt) =>
                string.Equals(watch.ObserverHolder, "player", StringComparison.Ordinal)
                    ? SightingCheck.Clear(tgt, RustyWorlds.Noticing.How.Saw, RustyWorlds.Noticing.Sure.Certain, RoadSightingRules.SpottedWhat)
                    : SightingCheck.None;
            return true;
        });

        trip.Press("open");
        _ = trip.Ask(game => game.Plan(approachTo.X, approachTo.Y));
        trip.Press("go");
        Check.That(trip.Wait(15, until: () => trip.Game.SeenRoads!.Sightings.IsInSight($"player->{traderName}")),
            $"#13245: player spotted {traderName} live on approach ({trip.Game.SeenRoadSightings})");
        Check.That(trip.Game.SeenRoadSightings.Contains("You see a road trader", StringComparison.Ordinal),
            $"#13245: craft.travel.sightings reports live sighting ({trip.Game.SeenRoadSightings})");

        // Lose sight (cover/ridge) while continuing past bendTrackSpot (~35 m ahead) ->
        // SightingKind freezes at LastSeen AND TraceWatch discovers lost-caravan tracks on arrival!
        double spotEventAt = trip.Game.SeenRoads!.Sightings.Best("player", traderName).Goes!.EventAt;
        trip.Ask(game =>
        {
            game.TravelSightingCheckOverride = (_, _, _, _) => SightingCheck.None;
            return true;
        });
        Check.That(trip.Wait(20, until: () =>
            !trip.Game.SeenRoads!.Sightings.IsInSight($"player->{traderName}")
            && trip.Game.SeenRoads.Sightings.Best("player", "lost-caravan").Goes is { Kind: SightingKind.Trail }),
            $"#13245: cover drops live sight and TraceWatch discovers bend tracks ({trip.Game.SeenRoadSightings})");
        trip.Press("pause");

        // Reload right now -> LastSeen, discovered tracks, dated dispatch, and reconstructed SightingWatch + TraceWatch all survive via WorldNoticing + TravelRoads!
        trip.CloseAndBegin();
        trip.Press("menu-play");
        trip.Press("open");
        string afterReload = trip.Game.SeenRoadSightings;
        Check.That(afterReload.Contains("Last saw a road trader", StringComparison.Ordinal),
            $"#13245: frozen LastSeen persisted in shared Knowledge across reload ({afterReload})");
        Check.That(afterReload.Contains("Found tracks of lost-caravan", StringComparison.Ordinal),
            $"#13245: discovered road tracks persisted in shared Knowledge across reload ({afterReload})");
        Check.That(!afterReload.Contains("flintlock-pistol", StringComparison.Ordinal)
            && trip.Game.SeenRoads!.Sightings.Best("player", "flintlock-pistol").Goes is null,
            $"R13245-1: gunshot trace at watched bend never became a road-track sighting or warning ({afterReload})");
        Check.That(afterReload.Contains("Old report from scout", StringComparison.Ordinal) && afterReload.Contains("Road raiders", StringComparison.Ordinal),
            $"#13245: dated dispatch persisted in shared Knowledge across reload ({afterReload})");
        Check.That(trip.Game.SeenRoads!.Sightings.Best("player", traderName).Goes!.EventAt <= spotEventAt + 2.5d,
            "#13245: frozen LastSeen EventAt never advanced after losing sight");
        Check.That(trip.Game.SeenRoads.Sightings.Watches.Any(w => w.Id == $"player->{traderName}"),
            "#13245: directed SightingWatch reconstructed automatically on reload");
        Check.That(trip.Game.SeenRoads.Sightings.TraceWatches.Any(w => w.Id == "live-bend-tracks"),
            "#13245: TraceWatch reconstructed automatically on reload");
    }

    /// <summary>
    /// Live headless <see cref="CraftSurviveProduct"/> proof of <see cref="Journeys.LiesAcross"/> +
    /// <see cref="Journeys.TryAgain"/> via <see cref="ExpeditionRoads"/> (#13265): verifies a production road traveller
    /// (<c>wayfarer:0</c>) halts deterministically at the obstruction metre both while off-screen (map travel) and
    /// while in play (on foot), persists <see cref="JourneyState.Across"/> and <see cref="SavedRoadObstruction"/>
    /// across <see cref="Expedition.CloseAndBegin"/>, and resumes cleanly when cleared.
    /// </summary>
    private static void RunRoadObstructionsNearFarAndReload()
    {
        using Expedition trip = new();
        trip.Press("menu-play");
        Check.That(trip.Wait(20, until: () => trip.Game.SeenGrounded, asPlayed: true), "#13265: player grounded");

        // Phase A: Off-screen obstruction while player is travelling on the map (InPlay == false).
        trip.Press("open");
        _ = trip.Ask(game => game.Plan(Field.X, Field.Y));
        trip.Press("go");
        Check.That(trip.Wait(5, until: () => trip.Game.SeenRoads!.IsActive), "#13265: player entered map travel (journeys off-screen)");
        trip.Press("pause");

        const string OffscreenObstacle = "storm-timber:wayfarer:offscreen";
        double offscreenMetres = trip.Ask(game =>
        {
            ExpeditionRoads roads = game.SeenRoads!;
            Journey wayfarer = roads.Journeys.All.Single(j => j.Name == "wayfarer:0");
            Check.That(!wayfarer.InPlay, "#13265: wayfarer:0 is off-screen while player is in active RoadTravel");
            double nowM = wayfarer.At(roads.Clock.Now);
            double blockM = Math.Min(wayfarer.Road.Length - 20d, nowM + 40d);
            Check.That(blockM > nowM + 10d, $"#13265: enough road ahead to place obstruction ({nowM:F1} -> {blockM:F1} / {wayfarer.Road.Length:F1})");
            Check.That(game.PlaceRoadObstruction(OffscreenObstacle, wayfarer.Road.Name, blockM),
                "#13265: PlaceRoadObstruction wired LiesAcross off-screen");
            Check.That(wayfarer.Across is { What: OffscreenObstacle } a && Math.Abs(a.Metres - blockM) < 1e-4,
                $"#13265: wayfarer.Across set to {OffscreenObstacle}@{blockM:F1}");

            // Advance the road clock and world clock together past arrival at the obstruction without moving the player!
            double waitSeconds = ((blockM - nowM) / wayfarer.Speed) + 12d;
            _ = game.AdvanceOffscreenRoadsAndWorldClock(waitSeconds);
            Check.Equal(new Held(Halt.InTheWay, OffscreenObstacle, Stays: true), wayfarer.Held,
                "#13265: off-screen wayfarer:0 halted deterministically at storm-timber");
            Check.That(Math.Abs(wayfarer.At(roads.Clock.Now) - blockM) < 1e-4,
                $"#13265: off-screen wayfarer:0 stopped at exact obstruction metre ({wayfarer.At(roads.Clock.Now):F2} vs {blockM:F2})");
            return blockM;
        });

        // Persist and reload via CloseAndBegin -> JourneyState.Across, Held, and SavedRoadObstruction all survive!
        trip.Press("pause");
        trip.CloseAndBegin();
        trip.Press("menu-play");
        trip.Press("open");

        trip.Ask(game =>
        {
            ExpeditionRoads roads = game.SeenRoads!;
            Journey wayfarer = roads.Journeys.All.Single(j => j.Name == "wayfarer:0");
            Check.That(wayfarer.Across is { What: OffscreenObstacle } a && Math.Abs(a.Metres - offscreenMetres) < 1e-4,
                $"#13265: JourneyState.Across survived CloseAndBegin ({wayfarer.Across})");
            Check.Equal(new Held(Halt.InTheWay, OffscreenObstacle, Stays: true), wayfarer.Held,
                "#13265: halted off-screen Held state survived CloseAndBegin");
            Check.That(roads.Obstructions.Any(o => o.What == OffscreenObstacle),
                "#13265: SavedRoadObstruction survived CloseAndBegin");

            // Clear via TryAgain while still off-screen -> resumes moving immediately!
            Check.That(game.ClearRoadObstruction(OffscreenObstacle), "#13265: ClearRoadObstruction succeeded after reload");
            Check.That(wayfarer.Across is null && wayfarer.Held is null && wayfarer.Next is not null,
                "#13265: clearing off-screen obstruction freed wayfarer:0 via TryAgain");
            _ = game.AdvanceOffscreenRoadsAndWorldClock(10d);
            Check.That(wayfarer.At(roads.Clock.Now) > offscreenMetres + 15d,
                $"#13265: wayfarer:0 advanced past cleared obstruction ({wayfarer.At(roads.Clock.Now):F1} > {offscreenMetres:F1})");
            return true;
        });

        // Step down back to live on-foot play (InPlay == true).
        trip.Press("halt");
        Check.That(trip.Wait(60, until: () => !trip.Game.SeenRoads!.IsActive, asPlayed: true), "#13265: stepped down onto live ground");
        trip.Press("close");

        // Phase B: In-play obstruction while player walks on foot (InPlay == true)!
        Check.That(trip.Wait(5, until: () => trip.Game.SeenRoads!.Journeys.All.Single(j => j.Name == "wayfarer:0").InPlay, asPlayed: true),
            "#13265: wayfarer:0 came into live play after stepping down on foot");
        const string NearObstacle = "washout:wayfarer:near";
        double nearMetres = trip.Ask(game =>
        {
            ExpeditionRoads roads = game.SeenRoads!;
            Journey wayfarer = roads.Journeys.All.Single(j => j.Name == "wayfarer:0");
            Check.That(wayfarer.InPlay, "#13265: wayfarer:0 is in play while player is on foot");
            double nowM = wayfarer.At(roads.Clock.Now);
            if (nowM > wayfarer.Road.Length - 40d)
            {
                // Let it finish this leg and turn around so we have plenty of road ahead.
                game.AdvanceWorldClockAndSaveRoads(((wayfarer.Road.Length - nowM) / wayfarer.Speed) + 5d);
                wayfarer = roads.Journeys.All.Single(j => j.Name == "wayfarer:0");
                nowM = wayfarer.At(roads.Clock.Now);
            }
            double blockM = nowM + 16d;
            Check.That(game.PlaceRoadObstruction(NearObstacle, wayfarer.Road.Name, blockM),
                "#13265: PlaceRoadObstruction wired LiesAcross while InPlay=true");
            return blockM;
        });

        Check.That(trip.Wait(15, until: () =>
            trip.Game.SeenRoads!.Journeys.All.Single(j => j.Name == "wayfarer:0").Held is { Kind: Halt.InTheWay, By: NearObstacle, Stays: true },
            asPlayed: true),
            "#13265: in-play wayfarer:0 rolled up to washout and halted deterministically");

        trip.Ask(game =>
        {
            ExpeditionRoads roads = game.SeenRoads!;
            Journey wayfarer = roads.Journeys.All.Single(j => j.Name == "wayfarer:0");
            Check.That(wayfarer.InPlay && Math.Abs(wayfarer.At(roads.Clock.Now) - nearMetres) < 1e-3,
                $"#13265: in-play wayfarer:0 halted at exact washout metre ({wayfarer.At(roads.Clock.Now):F3} vs {nearMetres:F3})");
            Check.That(game.ClearRoadObstruction(NearObstacle), "#13265: ClearRoadObstruction cleared in-play washout");
            Check.That(wayfarer.Across is null && wayfarer.Held is null && wayfarer.Next is not null,
                "#13265: TryAgain resumed in-play wayfarer:0 immediately");
            return true;
        });

        Check.That(trip.Wait(10, until: () =>
            trip.Game.SeenRoads!.Journeys.All.Single(j => j.Name == "wayfarer:0").At(trip.Game.SeenRoads.Clock.Now) > nearMetres + 5d,
            asPlayed: true),
            "#13265: cleared in-play wayfarer:0 resumed rolling forward past washout");
    }
}
