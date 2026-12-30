using System.Globalization;
using System.Numerics;
using CraftSurvive.Game.Modules.Discovery;
using CraftSurvive.Game.Modules.Inventory;
using CraftSurvive.Game.Modules.Sky;
using CraftSurvive.Game.Modules.Travel;
using CraftSurvive.Game.Modules.Water;
using CraftSurvive.Game.Modules.Weather;
using CraftSurvive.Game.Modules.WorldGen;

namespace CraftSurvive.Game;

/// <summary>
/// Travel events (#9470, Den design/overland-travel-mode): rolled per travel hour while the party
/// moves, they pause the journey and wait for the player's choice on the map screen; the product
/// decides each outcome.
/// </summary>
public sealed partial class CraftSurviveProduct
{
    /// <summary>A discovery event looks this far around the party for a place not yet known.</summary>
    private const double DiscoveryRevealMetres = 1500;
    /// <summary>Mixed into the world seed so event draws are their own stream.</summary>
    private const ulong TravelEventSeedSalt = 0x7472_6176_656C_6576UL;

    private TravelEventDirector? travelEvents;

    /// <summary>A ford is judged by a river stage at most this many game hours behind the clock.</summary>
    private const double CrossingLagHours = 3;
    private TravelEvent? pendingEvent;
    /// <summary>Where a discovery event's place stands, for its Divert choice.</summary>
    private (Vector2 Position, string Name)? discoveredPlace;
    /// <summary>What going round the pending hazard costs: longer round a river in flood.</summary>
    private double hazardDetourHours = TravelEvents.DetourHours;

    private TravelEventDirector TravelEventRolls => travelEvents ??= new TravelEventDirector(worlds.Current.Map.Configuration.Seed ^ TravelEventSeedSalt);

    /// <summary>
    /// Roll for the hours the party just travelled; an event stops the journey for a choice. A front
    /// reaching the party is not rolled (#9739): each front stops the journey once, when it first covers it.
    /// </summary>
    private void RollTravelEvent(double hours, EnvironmentSample sky)
    {
        if (party is not { State: TravelState.Travelling } || pendingEvent is not null) return;
        if (frontArrivals.Arrived(sky) is WeatherFront arrived)
        {
            RaiseWeather(arrived);
            return;
        }

        if (RaiseWindbound(sky)) return;
        if (RaiseFloodwater()) return;

        EventPlace place = EventPlaceOfParty(party);
        TravelEventFacts facts = new(place.Biome, conditions.IsNight, place.River,
            Vector2.Distance(party.Position, new((float)home.Home.X, (float)home.Home.Z)) / 1000, party.EventRisk * sky.Effects.EventRisk, place.Water);
        if (TravelEventRolls.Roll(hours, facts) is TravelEventKind kind) Raise(kind, place);
    }

    /// <summary>Whether the party is already wading the flood it was last stopped at.</summary>
    private bool inFlood;

    /// <summary>
    /// Floodwater (#9880): a party on foot that walks onto flooded ground stops, offering to go round by
    /// higher ground or to wade. Once answered it is not stopped again until it is clear of the flood.
    /// </summary>
    private bool RaiseFloodwater()
    {
        if (party is null) return false;
        // On a floodplain the flood is judged by a stage no more than a few hours behind the clock, as a ford is.
        if (!party.Afloat && riverStage.Floodable(party.Position.X, party.Position.Y)) riverStage.CatchUp(CrossingLagHours);
        if (party.Afloat || !riverStage.Flooded(party.Position.X, party.Position.Y))
        {
            inFlood = false;
            return false;
        }

        if (inFlood) return false;
        inFlood = true;
        hazardDetourHours = TravelEvents.FloodDetourHours;
        if (expeditionRoads is { IsActive: true } && !expeditionRoads.Travel.IsSteppingDown)
            expeditionRoads.Travel.Halt("Floodwater");
        party.Pause();
        pendingEvent = TravelEvents.Floodwater(null);
        worldMessage = pendingEvent.Title + ": " + pendingEvent.Text;
        SettleParty();
        return true;
    }

    /// <summary>Where an event finds the party: its country, its river as the stage has it, whether it is afloat and how its leg is made.</summary>
    private readonly record struct EventPlace(MapBiome Biome, RiverState River, TravelWater Water, LegMode Mode);

    /// <summary>
    /// Where the party is for a travel event (#9904). Afloat it is on a lake or a river; carrying the canoe
    /// round rapids it is ashore on the bank, crossing no ford.
    /// </summary>
    private EventPlace EventPlaceOfParty(PartyTravel at)
    {
        WorldMap map = worlds.Current.Map;
        MapSample here = map.Sample(at.Position.X, at.Position.Y);
        LegMode mode = at.Afloat && at.Route is TravelRoute route ? route.Mode(at.Leg) : LegMode.Walk;
        if (mode == LegMode.Portage) return new(WorldMap.Biome(here), RiverState.None, TravelWater.Ashore, mode);
        TravelWater water = mode == LegMode.Walk ? TravelWater.Ashore : map.LakeAt(at.Position.X, at.Position.Y) is null ? TravelWater.River : TravelWater.Lake;
        return new(WorldMap.Biome(here), RiverAtParty(here), water, mode);
    }

    /// <summary>The fronts already announced to the party, so each stops the journey once; and how long sheltering from the last takes.</summary>
    private readonly FrontArrivals frontArrivals = new();
    private double shelterHours;

    /// <summary>A front reaches the party: the journey pauses, offering to camp until it passes or to press on.</summary>
    private void RaiseWeather(WeatherFront front)
    {
        if (party is null) return;
        double now = weather.Hours, passed = now;
        while (passed < front.EndHours && front.Cover(party.Position.X, party.Position.Y, passed) >= FrontArrivals.PassedCover) passed += 1;
        shelterHours = Math.Max(1, Math.Min(passed - now, TravelEvents.LongestShelterHours));
        if (expeditionRoads is { IsActive: true } && !expeditionRoads.Travel.IsSteppingDown)
            expeditionRoads.Travel.Halt(front.Kind.Name);
        party.Pause();
        pendingEvent = TravelEvents.Weather(front.Kind.Name, front.Kind.Arrival, passed - now, front.Kind.Effects.Harm > 0);
        worldMessage = pendingEvent.Title + ": " + pendingEvent.Text;
        SettleParty();
    }

    /// <summary>The lake crossing the party pressed on into, which the wind no longer stops.</summary>
    private readonly WindboundCrossings windbound = new();

    /// <summary>
    /// Windbound (#9902): the party afloat on open lake water whose waves the wind raises past its boat's
    /// limit stops ashore, offering to wait until the wind drops or to press on. Only pressing on lets it
    /// across; after a wait - however it ended - the lake is judged again in the wind of the moment.
    /// </summary>
    private bool RaiseWindbound(EnvironmentSample sky)
    {
        if (party is null) return false;
        Lake? lake = party.Afloat ? worlds.Current.Map.LakeAt(party.Position.X, party.Position.Y) : null;
        if (!windbound.Holds(lake, lake is not null && riverStage.LakeIce(lake), boat.Boat?.Spec, sky.Channels.Wind)
            || lake is null || boat.Boat is not Boat held) return false;
        windbound.Raised(lake);
        (double x, double z, double now) = (party.Position.X, party.Position.Y, weather.Hours);
        double? wait = Windbound.Wait(held.Spec, lake, hours => weather.Field.Sample(x, z, now + hours).Channels.Wind, TravelEvents.LongestShelterHours);
        shelterHours = wait ?? TravelEvents.LongestShelterHours;
        if (expeditionRoads is { IsActive: true } && !expeditionRoads.Travel.IsSteppingDown)
            expeditionRoads.Travel.Halt("Windbound");
        party.Pause();
        pendingEvent = TravelEvents.Windbound(Windbound.Name(lake), held.Spec.Name, Windbound.Waves(lake, sky.Channels.Wind), wait);
        worldMessage = pendingEvent.Title + ": " + pendingEvent.Text;
        SettleParty();
        return true;
    }

    /// <summary>The map's river where the party stands, read as its walked reach's stage has it now (#9878).</summary>
    private RiverState RiverAtParty(MapSample here)
    {
        if (party is null || !double.IsFinite(here.RiverSurface)) return RiverState.None;
        // A crossing is judged by a stage no more than a few hours behind the clock: after a long camp or a
        // journey over land the stage is brought up first (#9878 review).
        riverStage.CatchUp(CrossingLagHours);
        return riverStage.CrossingAt(party.Position.X, party.Position.Y);
    }

    /// <summary>Present an event: the journey pauses and the map screen offers its choices.</summary>
    private void Raise(TravelEventKind kind, EventPlace place)
    {
        // Hostile animals keep to the empty country (#10615): where neutral herds roam, nothing closes on the party.
        if (kind == TravelEventKind.Encounter && !wildlife.HunterKinds.Any(hunter => hunter.HabitatWeight(place.Biome) > 0)) return;
        // Nor by a town, where none may come (#12752).
        if (kind == TravelEventKind.Encounter && PartyInSanctuary) return;
        // Afloat (#9904) the trouble is the water's, and creatures keep to the bank.
        bool afloat = place.Water != TravelWater.Ashore;
        WaterHazard water = TravelEvents.WaterHazardAt(place.Water, place.River, place.Mode);
        hazardDetourHours = afloat ? water.RoundHours : TravelEvents.DetourFor(place.River);
        TravelEvent? raised = kind switch
        {
            TravelEventKind.Encounter => afloat ? TravelEvents.EncounterAfloat(place.Water) : TravelEvents.Encounter(place.Biome),
            TravelEventKind.Discovery => DiscoverNearParty(),
            _ => afloat ? TravelEvents.Hazard(water) : TravelEvents.Hazard(place.Biome, place.River),
        };
        // A discovery with nothing left to find nearby is no event at all.
        if (raised is null || party is null) return;
        if (expeditionRoads is { IsActive: true } && !expeditionRoads.Travel.IsSteppingDown)
            expeditionRoads.Travel.Halt(raised.Title);
        party.Pause();
        pendingEvent = raised;
        if (kind == TravelEventKind.Encounter)
        {
            encounter.Set(new TravelEncounter(Asked: true, place.Water, Hunters: 0, new TravelStop(party.Position, party.Afloat, sledWithParty)));
            // The boat the party is in is kept there with it.
            if (boatWithParty) boat.Save();
        }

        worldMessage = raised.Title + ": " + raised.Text;
        SettleParty();
    }

    /// <summary>Whether the party stands by a town, where no creature may come.</summary>
    private bool PartyInSanctuary => party is not null && creatures.Sanctuary?.Invoke(party.Position.X, party.Position.Y) == true;

    /// <summary>
    /// Asks for the answer an encounter still waits for (#12752), when the map opens on a game closed before it was given. Who
    /// has walked to a town since has got past it.
    /// </summary>
    private void AskAgain()
    {
        if (pendingEvent is not null || party is null) return;
        if (expeditionRoads?.Meetings.Offer is { } openMeeting)
        {
            pendingMeetingOffer = openMeeting;
            pendingEvent = TravelEvents.RoadMeeting(openMeeting.OtherId, openMeeting.Why, openMeeting.Forced);
            worldMessage = openMeeting.Why;
            return;
        }
        if (encounter.Now is not { Asked: true, Water: TravelWater water }) return;
        if (PartyInSanctuary)
        {
            encounter.Over();
            return;
        }

        pendingEvent = water == TravelWater.Ashore
            ? TravelEvents.Encounter(WorldMap.Biome(worlds.Current.Map.Sample(party.Position.X, party.Position.Y)))
            : TravelEvents.EncounterAfloat(water);
        worldMessage = pendingEvent.Title + ": " + pendingEvent.Text;
    }

    /// <summary>
    /// Takes up the encounter the game was closed in (#12752). The expedition goes to where it had stopped, if the ground there
    /// was not ready yet: the player was saved at their last camp. In a fight, those still after the player close in again.
    /// </summary>
    private void TakeUpEncounter()
    {
        if (encounter.Now.Stop is TravelStop stop)
        {
            party = new PartyTravel(stop.At);
            // Its boat is saved here with the encounter, the sled only where it was left: a canoe leaves that at the landing.
            TakeBoatIfNear();
            sledWithParty = stop.Sled;
            ApplySledLoad();
            SettleParty();
        }

        if (encounter.Now.Hunters > 0) creatures.Ambush(encounter.Now.Hunters);
    }

    /// <summary>
    /// Whether anything of the journey's fight is still after the player, or on its way to them: searching counts, the dead and
    /// those who have given up do not (#12752). It stands still while the map is open, as the creatures do.
    /// </summary>
    private bool StillAfterPlayer => encounter.Now.Hunters > 0;

    /// <summary>The journey's fight goes on while any of its creatures is after the player.</summary>
    private void FollowFight()
    {
        if (!StillAfterPlayer) return;
        encounter.Set(TravelEncounter.None with { Hunters = creatures.AmbushLeft });
    }

    private TravelEvent? DiscoverNearParty()
    {
        if (party is null || discovery.RevealNearest(party.Position, DiscoveryRevealMetres) is not PoiSite site) return null;
        Vector2 at = new(site.X, site.Z);
        string name = DiscoveryRules.PlaceName(site.Kind);
        discoveredPlace = (at, name);
        mapView?.ShowPlaces(KnownPlacesNow());
        return TravelEvents.Discovery(name, Vector2.Distance(party.Position, at) / 1000);
    }

    /// <summary>Apply the player's answer to the pending event.</summary>
    private void ResolveTravelEvent(string choice)
    {
        if (pendingEvent is not TravelEvent current || party is null) throw new FormatException("No event is waiting.");
        if (!current.Choices.Any(offered => offered.Id == choice)) throw new FormatException("Choose one of the event's answers.");
        if (choice == TravelEvents.Meet && expeditionRoads?.Meetings.Offer is not null)
        {
            string? refused = expeditionRoads.AcceptMeeting();
            if (refused is not null) throw new FormatException(refused);
            expeditionRoads.StepLanding();
            if (expeditionRoads.Travel.IsSteppingDown)
                worldMessage = "The expedition is making ready to meet on the road...";
            return;
        }
        if (choice == TravelEvents.Pass && expeditionRoads?.Meetings.Offer is not null)
        {
            if (expeditionRoads.Travel.IsSteppingDown || !expeditionRoads.Meetings.Pass())
                throw new FormatException(expeditionRoads.Meetings.WhyNotGo ?? "You cannot pass this meeting.");
            pendingMeetingOffer = null;
            pendingEvent = null;
            worldMessage = "Passed on by.";
            if (expeditionRoads.IsActive && expeditionRoads.Travel.Resume(out _))
            {
                if (party.Route is null && expeditionRoads.RebuildPartyRoute() is TravelRoute rebuilt)
                    party.Take(rebuilt);
                party.Begin();
            }
            SaveJourney();
            return;
        }

        windbound.Answered(pressedOn: choice == TravelEvents.Push);
        if (choice == TravelEvents.Fight)
        {
            // The fight happens in first person, at the token: once the player stands there (#11390). The event waits until
            // then, so that the journey cannot go on without the fight (#12752). Slipping away meanwhile sends the party on, which
            // drops this.
            ExploreAtParty(() =>
            {
                pendingEvent = null;
                CloseMap();
                creatures.Ambush(TravelEvents.AmbushSize);
                encounter.Set(TravelEncounter.None with { Hunters = TravelEvents.AmbushSize });
                worldMessage = "Ambushed: hostile creatures close in.";
            });
            return;
        }

        // Changing mind before an in-flight landing finished cancels the pending crossing cleanly so travel resumes.
        if (expeditionRoads is { Travel.IsSteppingDown: true })
        {
            pendingHaltOnStepDown = false;
            expeditionRoads.CancelLanding(choice);
        }

        bool roadsWereActive = expeditionRoads is { IsActive: true };
        pendingEvent = null;
        // Taken up again after a reload, the party has no route to tell by whether it is on the water.
        bool afloat = party.Afloat || encounter.Now.Water != TravelWater.Ashore;
        encounter.Over();
        switch (choice)
        {
            case TravelEvents.Evade:
                worldMessage = SlipAway();
                break;
            case TravelEvents.Divert when discoveredPlace is { } place:
                PlanTravel(place.Position, place.Name);
                TravelAction("go");
                discoveredPlace = null;
                worldMessage = party.Last;
                return;
            case TravelEvents.Note:
                discoveredPlace = null;
                worldMessage = "Noted on the map.";
                break;
            case TravelEvents.Shelter:
                Camp(shelterHours, overNight: false);
                return;
            case TravelEvents.Press:
                worldMessage = "Pressing on through the weather.";
                break;
            case TravelEvents.Detour:
                LoseHours(hazardDetourHours);
                worldMessage = FormattableString.Invariant($"Went round, losing {hazardDetourHours:F0} hours.");
                break;
            case TravelEvents.Push:
                // Afloat (#9904), what is lost goes over the side.
                if (inventory.Spend(ItemCatalog.Ration)) worldMessage = afloat ? "Ran it; a ration went over the side." : "Pushed through; a ration was lost.";
                else
                {
                    player.Vitals.TakeHit(TravelEvents.HazardDamage, "the way");
                    // Health lives in the continuation. The answer is already saved, and
                    // the player can quit before the pending stop is ready to settle.
                    player.SaveContinuationNow();
                    worldMessage = string.Create(CultureInfo.InvariantCulture, $"{(afloat ? "Ran it" : "Pushed through")} and took {TravelEvents.HazardDamage} damage.");
                }
                SaveJourney();
                break;
        }
        // Answered events let the journey carry on unless a road meeting, landing, or refusal intervened during the delay.
        if (party.Route is not null)
        {
            if (expeditionRoads is { IsActive: true })
            {
                if (IsRoadTravelInterrupted())
                {
                    party.Pause();
                }
                else if (expeditionRoads.Travel.Resume(out string? resumeRefusal))
                {
                    if (party.Begin())
                        encounter.Settled();
                }
                else
                {
                    party.Pause();
                    if (resumeRefusal is not null) worldMessage = resumeRefusal;
                }
            }
            else if (!roadsWereActive && expeditionRoads is null && party.Begin())
            {
                encounter.Settled();
            }
            else if (roadsWereActive)
            {
                party.Pause();
            }
        }
    }

    /// <summary>
    /// The party gets away from an encounter, for the same hours whether that is its answer or it sets out while something is
    /// still after the player (#12752). Returns what to say of it.
    /// </summary>
    private string SlipAway()
    {
        encounter.Over();
        creatures.SlipFromAmbush();
        LoseHours(TravelEvents.EvadeHours);
        return FormattableString.Invariant($"Slipped away, losing {TravelEvents.EvadeHours:F0} hours.");
    }

    /// <summary>What setting out costs just now and why, for the journey panel, or empty: the player reads it before they do.</summary>
    private string TravelWarning()
    {
        if (expeditionRoads?.Travel.WhyNotGo() is string refused)
            return refused;
        return StillAfterPlayer
            ? FormattableString.Invariant($"Something is still after you. Setting out now means slipping away from it, which costs {TravelEvents.EvadeHours:F0} hours.")
            : "";
    }

    /// <summary>Hours spent without progress: the clock, food and fatigue all pay for them.</summary>
    private void LoseHours(double hours)
    {
        double seconds = hours / PlayHoursPerSecond;
        double actualSeconds = seconds;
        if (expeditionRoads is { IsActive: true } && seconds > 0d)
            actualSeconds = expeditionRoads.AdvanceWhileStationary(seconds, suppressCosts: true, suppressContacts: false);
        double actualHours = actualSeconds * PlayHoursPerSecond;
        conditions.Pass(actualSeconds, save: true);
        survival.Journey(actualSeconds, Meal);
        party?.Tire(actualHours);
        if (party is not null) expeditionRoads?.SetFatigue(party.Fatigue);
        SaveJourney();
    }

    /// <summary>The pending event for the map screen: <c>kind|title|text|id:label,...</c>, or empty.</summary>
    private string TravelEventFacts() => pendingEvent is TravelEvent shown
        ? string.Join('|', shown.Kind.ToString().ToLowerInvariant(), shown.Title, shown.Text,
            string.Join(',', shown.Choices.Select(choice => choice.Id + ":" + choice.Label)))
        : "";

    /// <summary>Raise an event of a kind now, for a live check of its presentation and outcomes.</summary>
    internal string ForceTravelEvent(string kind)
    {
        if (party is null || !mapOpen) return "refused: open the map with a party first";
        if (!Enum.TryParse(kind, ignoreCase: true, out TravelEventKind parsed)) return "refused: encounter, discovery, weather or hazard";
        pendingEvent = null;
        if (parsed == TravelEventKind.Weather)
        {
            // Weather comes only with a front: summon one first (craft.weather.summon) to see it.
            if (weather.Field.Sample(party.Position.X, party.Position.Y, weather.Hours).Dominant is not FrontPresence over) return "no event: no front over the party";
            RaiseWeather(over.Front);
            PublishWorld();
            return TravelEventFacts();
        }

        Raise(parsed, EventPlaceOfParty(party));
        PublishWorld();
        return pendingEvent is null ? "no event: nothing to find nearby" : TravelEventFacts();
    }

    internal string TravelReadout() => string.Create(CultureInfo.InvariantCulture,
        $"state={party?.State.ToString() ?? "none"} speed=x{travelSpeed} at={party?.Position.X ?? 0:F0},{party?.Position.Y ?? 0:F0} legs={party?.Route?.LegHours.Length ?? 0} refinedLegs={party?.Route?.RefinedLegs ?? 0} remainingHours={party?.RemainingHours ?? 0:F1} fatigue={party?.Fatigue ?? 0:F2} risk={party?.EventRisk ?? 1:F2} river={(party is null ? RiverState.None : RiverAtParty(worlds.Current.Map.Sample(party.Position.X, party.Position.Y)))} water={(party is null ? TravelWater.Ashore : EventPlaceOfParty(party).Water)} weather={weather.Field.Sample(party?.Position.X ?? 0, party?.Position.Y ?? 0, weather.Hours).Describe()} event={(pendingEvent is null ? "none" : TravelEventFacts())} rolls={travelEvents?.Rolled ?? 0} sinceLastEvent={travelEvents?.HoursSinceLast ?? 0:F1}h {home.Readout} places={KnownPlacesNow().Count} sledWithParty={sledWithParty} sledMarker={mapView?.ShowsSled.ToString() ?? "none"} {sled.Readout} {holdings.SledReadout} {expeditionRoads?.Readout() ?? "roadPhase=none"}");
}
