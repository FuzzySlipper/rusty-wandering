using System.Numerics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using CraftSurvive.Game.Modules.Feedback;
using CraftSurvive.Game.Modules.Manipulation;
using CraftSurvive.Game.Modules.Places;
using CraftSurvive.Game.Modules.Player;
using CraftSurvive.Game.Modules.World;
using CraftSurvive.Game.Modules.Terrain;
using CraftSurvive.Game.Modules.WorldGen;
using CraftSurvive.Game.Modules.Survival;
using CraftSurvive.Game.Modules.Dungeons;
using Rusty.Engine;
using RustyWorlds.Moving;

namespace CraftSurvive.Game;

public sealed partial class CraftSurviveProduct
{
    private const string WorldActionContract = "craftsurvive.world.action.v1";
    private static readonly byte[] WorldActionContractUtf8 = Encoding.UTF8.GetBytes(WorldActionContract);
    private const double ArrivalClearance = 4;
    private static readonly int[] NewWorldSizes = [4096, 8192, 16384, MapScale.DefaultContinentalSize];
    private const int MetresPerKilometre = 1024;
    private const string BuildingMapMessage = "Drawing the map...";
    private const string OpenMapView = "open";
    /// <summary>The two views the map once had (#9841) still open it, for older lane scripts.</summary>
    private static readonly string[] FormerMapViews = ["smooth", "faceted"];
    private const string CloseMapView = "close";
    private const string FirstWorldMessage ="Generating your first world: raising ranges, running rivers and settling climate...";

    private bool HandleWorldActions(ProductUpdate update)
    {
        bool handled = false;
        foreach (ProductInputEvent input in update.Input)
        {
            if (input.ValueKind != InputValueKind.ProductPayload || !input.PayloadContract.Span.SequenceEqual(WorldActionContractUtf8)) continue;
            try
            {
                using JsonDocument payload = JsonDocument.Parse(input.PayloadData);
                JsonElement root = payload.RootElement;
                if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("action", out JsonElement action) || action.ValueKind != JsonValueKind.String)
                {
                    handled = true;
                    throw new FormatException("Choose a world action.");
                }
                string? actionName = action.GetString();
                // UI-reported screen focus ownership (open / tab-switch / close) runs without short-circuiting the
                // update so same-frame screen navigation or post-close free-stick look takes effect immediately (#13264).
                if (string.Equals(actionName, MenuScreenFocusAction, StringComparison.Ordinal))
                {
                    if (!root.TryGetProperty("owner", out JsonElement ownerElement) || ownerElement.ValueKind != JsonValueKind.String)
                        throw new FormatException("Screen focus action needs a string \"owner\".");
                    SetUiScreenFocus(ownerElement.GetString());
                    continue;
                }
                if (string.Equals(actionName, MenuScreenStickAction, StringComparison.Ordinal))
                {
                    ControllerAxis axis = ReadStickAxisToken(root);
                    float value = ReadRequiredStickValue(root);
                    ApplyInterfaceScreenStickAxis(axis, value);
                    continue;
                }
                handled = true;
                // While a replacement or initial world is preparing off-thread, block world/expedition mutations
                // so the player cannot return to or alter a retiring world (#11784 R11784-20).
                if (worlds.Preparing && actionName != "quit")
                {
                    PublishWorld();
                    continue;
                }
                // World/travel/cargo mutations behind the town would change the expedition
                // while a service view owns input. Menu and title actions remain available.
                if (town.Open && actionName is not (MenuPauseAction or MenuResumeAction or MenuPlayAction or MenuTitleAction or DebugStartAction or DebugRoomLeaveAction or DebugRoomResetAction or "quit"))
                {
                    worldMessage = LeaveTownFirst;
                    PublishWorld();
                    continue;
                }
                switch (actionName)
                {
                    // The pause menu and startup title screen (#9916, #11669).
                    case MenuPauseAction:
                        if (worldBuilt && !paused)
                            player.ConsumeNonWorldInput(update.Input, 0f, worldHeld: true);
                        SetPaused(true);
                        break;
                    case MenuResumeAction:
                        bool stopOnly = root.TryGetProperty("stopOnly", out JsonElement stopEl) && stopEl.ValueKind == JsonValueKind.True;
                        if (worldBuilt && paused && !stopOnly)
                            player.ConsumeNonWorldInput(update.Input, 0f, worldHeld: true);
                        StopOrResumeFromPause(stopOnly);
                        break;
                    case MenuPlayAction:
                        EnterPlay();
                        break;
                    case MenuTitleAction:
                        ReturnToTitle();
                        break;
                    case DebugStartAction:
                    {
                        if (!root.TryGetProperty("preset", out JsonElement presetElement) || presetElement.ValueKind != JsonValueKind.String)
                            throw new FormatException("Choose a debug start preset.");

                        double? startHour = root.TryGetProperty("hour", out JsonElement hourEl) && hourEl.ValueKind == JsonValueKind.Number
                            ? hourEl.GetDouble() : null;
                        string? weatherToken = root.TryGetProperty("weather", out JsonElement weatherEl) && weatherEl.ValueKind == JsonValueKind.String
                            ? weatherEl.GetString() : null;
                        double? timeScale = root.TryGetProperty("scale", out JsonElement scaleEl) && scaleEl.ValueKind == JsonValueKind.Number
                            ? scaleEl.GetDouble() : null;
                        bool? schematic = root.TryGetProperty("schematic", out JsonElement schEl) && schEl.ValueKind is JsonValueKind.True or JsonValueKind.False
                            ? schEl.GetBoolean() : null;
                        IReadOnlyList<string>? overlays = null;
                        if (root.TryGetProperty("overlays", out JsonElement ovEl))
                        {
                            if (ovEl.ValueKind == JsonValueKind.String)
                            {
                                string raw = ovEl.GetString() ?? "";
                                overlays = string.Equals(raw.Trim(), "none", StringComparison.OrdinalIgnoreCase)
                                    ? []
                                    : raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                            }
                            else if (ovEl.ValueKind == JsonValueKind.Array)
                            {
                                List<string> list = [];
                                foreach (JsonElement item in ovEl.EnumerateArray())
                                    if (item.ValueKind == JsonValueKind.String) list.Add(item.GetString()!);
                                overlays = list;
                            }
                        }

                        DebugStartPlan plan = startupMenu.ResolveLaunch(presetElement.GetString()!, new DebugStartLaunchOptions(
                            StartHour: startHour,
                            WeatherPreset: weatherToken,
                            TimeScale: timeScale,
                            Schematic: schematic,
                            Overlays: overlays));
                        RequestDebugStart(plan);
                        break;
                    }
                    case DebugRoomLeaveAction:
                        if (worldBuilt && player.ActiveDebugRoom is not null)
                        {
                            player.ReturnFromSeparateSpace();
                            paused = false;
                            explicitScreenFocusOwner = null;
                            SyncControlFocus();
                            worldMessage = "Returned to overworld.";
                            PublishAppearanceSnapshot();
                            PublishMenu();
                            PublishWorld();
                        }
                        break;
                    case DebugRoomResetAction:
                        if (worldBuilt && player.ResetDebugRoom())
                        {
                            paused = false;
                            explicitScreenFocusOwner = null;
                            SyncControlFocus();
                            worldMessage = $"Reset {player.ActiveDebugRoom?.Spec.Label}.";
                            PublishAppearanceSnapshot();
                            PublishMenu();
                            PublishWorld();
                        }
                        break;
                    case "quit":
                        Quit();
                        break;
                    case "open":
                        if (worldBuilt && !mapOpen)
                            player.ConsumeNonWorldInput(update.Input, 0f, worldHeld: true);
                        OpenMap();
                        break;
                    case "close":
                        if (worldBuilt && mapOpen)
                            player.ConsumeNonWorldInput(update.Input, 0f, worldHeld: true);
                        ExploreAtParty(CloseMap);
                        break;
                    case "travel":
                        if (!mapOpen || !root.TryGetProperty("place", out JsonElement placeKey) || placeKey.ValueKind != JsonValueKind.String)
                            throw new FormatException("Choose a known place.");
                        PlanToPlace(placeKey.GetString()!);
                        break;
                    case "sled":
                        try
                        {
                            if (!root.TryGetProperty("op", out JsonElement sledOp) || sledOp.ValueKind != JsonValueKind.String
                                || !root.TryGetProperty("item", out JsonElement sledItem) || sledItem.ValueKind != JsonValueKind.String)
                                throw new FormatException("Choose what to stow or take.");
                            int? sledCount = null;
                            if (root.TryGetProperty("count", out JsonElement sledCountEl))
                            {
                                if (sledCountEl.ValueKind != JsonValueKind.Number || !sledCountEl.TryGetInt32(out int parsedCount) || parsedCount <= 0)
                                    throw new FormatException("Transfer count must be a positive whole number.");
                                sledCount = parsedCount;
                            }
                            SledTransfer(sledOp.GetString()!, sledItem.GetString()!, sledCount);
                        }
                        catch (FormatException refused)
                        {
                            RecordSledNotice(refused.Message);
                            PublishSled();
                            throw;
                        }
                        break;
                    case "event":
                        if (!mapOpen || !root.TryGetProperty("choice", out JsonElement choice) || choice.ValueKind != JsonValueKind.String)
                            throw new FormatException("Choose an answer to the event.");
                        ResolveTravelEvent(choice.GetString()!);
                        break;
                    case "home":
                        if (!mapOpen) throw new FormatException("Open the world map to set home.");
                        SetHomeAtParty();
                        break;
                    case "waypoint":
                        if (!mapOpen) throw new FormatException("Open the world map to travel.");
                        ShowMapView();
                        PlanTravel(mapView!.Waypoint, "the waypoint");
                        break;
                    case "speed":
                        if (!root.TryGetProperty("speed", out JsonElement speedElement) || speedElement.ValueKind != JsonValueKind.Number || !speedElement.TryGetInt32(out int speed))
                            throw new FormatException("Choose one of the offered travel speeds.");
                        SetTravelSpeed(speed);
                        break;
                    case "raft" or "canoe":
                        if (!mapOpen) throw new FormatException("Open the world map to build a boat.");
                        BuildBoat(action.GetString()!);
                        break;
                    case "go" or "pause" or "halt" or "camp":
                        if (!mapOpen) throw new FormatException("Open the world map to travel.");
                        TravelAction(action.GetString()!);
                        break;
                    case "create":
                        // Confirmed new-expedition requests are valid from Title, Pause, World Map, or the unified System tab (#11784 R11784-11).
                        if (!root.TryGetProperty("seed", out JsonElement seedElement) || seedElement.ValueKind != JsonValueKind.String
                            || !ulong.TryParse(seedElement.GetString(), NumberStyles.None, CultureInfo.InvariantCulture, out ulong seed))
                            throw new FormatException("Use a whole-number seed between 0 and 18446744073709551615.");
                        if (!root.TryGetProperty("size", out JsonElement sizeElement) || sizeElement.ValueKind != JsonValueKind.Number || !sizeElement.TryGetInt32(out int size) || !NewWorldSizes.Contains(size))
                            throw new FormatException("Choose one of the offered world sizes.");
                        if (worlds.Preparing) throw new FormatException("A world is already being generated.");
                        worlds.BeginPrepare(seed, size);
                        // From the title, pause menu, or System tab the game runs again on the map, where the new world arrives.
                        EnterPlay();
                        if (worldBuilt && !mapOpen) OpenMap();
                        worldMessage = MapScale.IsContinental(size)
                            ? FormattableString.Invariant($"Generating a {size / 1000} km continent: raising ranges, running rivers and settling climate (this takes a little while)...")
                            : FormattableString.Invariant($"Generating a {size / MetresPerKilometre} km world: raising ranges, running rivers and settling climate...");
                        break;
                    case "visit":
                        if (!mapOpen || !root.TryGetProperty("site", out JsonElement siteElement) || siteElement.ValueKind != JsonValueKind.Number || !siteElement.TryGetInt32(out int site)
                            || site < 0 || site >= worlds.Current.Map.Sites.Count) throw new FormatException("Choose a place on this map.");
                        if (player.InSeparateSpace) throw new FormatException("Return to the overworld before visiting another site.");
                        MapSite destination = worlds.Current.Map.Sites[site];
                        if (BoundRefusal(destination.X, destination.Z) is string refusal) throw new FormatException(refusal);
                        // Far away its ground is made ready first, off the update (#11390): the player goes once it is.
                        bool clear = true;
                        bool now = player.ArriveWhenReady(destination.X, destination.Z, () =>
                        {
                            clear = player.Teleport(destination.X, terrain.GroundAt(destination.X, destination.Z) + ArrivalClearance, destination.Z) is not null;
                            worldMessage = clear ? $"Exploring {destination.Name}" : $"No clear arrival at {destination.Name}; choose another site.";
                        });
                        if (now && !clear) throw new FormatException("No clear arrival here; choose another site.");
                        if (!now) worldMessage = $"Making ready to explore {destination.Name}...";
                        if (worldBuilt && mapOpen)
                            player.ConsumeNonWorldInput(update.Input, 0f, worldHeld: true);
                        CloseMap();
                        break;
                    default: throw new FormatException("Unknown world action.");
                }
            }
            catch (Exception malformed) when (malformed is FormatException or JsonException)
            {
                worldMessage = malformed.Message;
            }
            PublishWorld();
        }
        return handled;
    }

    private static ControllerAxis ReadStickAxisToken(JsonElement root)
    {
        if (!root.TryGetProperty("axis", out JsonElement el) || el.ValueKind != JsonValueKind.String)
            throw new FormatException("Screen stick action needs a string \"axis\".");
        return el.GetString() switch
        {
            "axis-0" => ControllerAxis.Axis0,
            "axis-1" => ControllerAxis.Axis1,
            "axis-2" => ControllerAxis.Axis2,
            "axis-3" => ControllerAxis.Axis3,
            _ => throw new FormatException("Screen stick \"axis\" must be axis-0..axis-3."),
        };
    }

    private static float ReadRequiredStickValue(JsonElement root)
    {
        if (!root.TryGetProperty("value", out JsonElement el) || el.ValueKind != JsonValueKind.Number)
            throw new FormatException("Screen stick action needs a finite number \"value\".");
        double raw = el.GetDouble();
        if (!double.IsFinite(raw))
            throw new FormatException("Screen stick action needs a finite number \"value\".");
        return Math.Clamp((float)raw, -1f, 1f);
    }

    private void OpenMap()
    {
        awaitingWeatherReveal = false;
        explicitScreenFocusOwner = null;
        mapOpen = true;
        player.SetMenuContext(true);
        player.SetControlFocus(ControlFocus.Screen, actions.Unified.Presses, "map");
        player.ClearHoldsForFocusHandoff();
        mapView?.ClearInput();
        observerCamera.ClearInput();
        sky.Submerged(false);
        sky.Underground(false, WorldConditionsState.Fresh.Time);
        sky.Map(true);
        terrain.SetMapOpen(true);
        tracks.SetVisible(false);
        weather.RefreshForClock();
        // The party and the sled's hitch are settled first, so the map draws the places as they now stand.
        SyncPartyToPlayer();
        AskAgain();
        ShowMapView();
        SyncScreenStickProjection();
    }

    private void CloseMap()
    {
        mapOpen = false;
        mapView?.ClearInput();
        sky.Map(false);
        terrain.SetMapOpen(false);
        tracks.SetVisible(true);
        sky.Underground(dungeons.State == DungeonState.Inside, conditions.Time);
        sky.Submerged(player.HeadSubmerged, player.HeadInNativeOcean);
        // Keep the transition covered while the destination camera drives Engine weather map generation (#12358 R12358-1).
        awaitingWeatherReveal = !player.InSeparateSpace && !player.HeadSubmerged
            && !sky.IsUnderground && weather.DiagnosticOverride is null;
        weatherRevealWaitSeconds = 0d;
        // Rebuild the near weather map for the post-travel clock and position before the first-person view opens (#12358).
        weather.PrepareForJump();
        if (!weather.Bridge.Shown || weather.Bridge.ReadStatus().Drawn)
        {
            awaitingWeatherReveal = false;
        }
        if (observerCamera.Active)
        {
            player.ClearHoldsForFocusHandoff();
            observerCamera.ActivateIfRunning();
        }
        else
        {
            SyncControlFocus();
            player.ActivateCamera();
        }
        PublishAppearanceSnapshot();
        PublishWorld();
    }

    /// <summary>Open the map or close it, as the World button and Explore here do (craft.world.view, #9841).</summary>
    private string MapViewReadout(string view)
    {
        if (town.Open) return LeaveTownFirst;
        switch (view)
        {
            case OpenMapView:
            case var former when FormerMapViews.Contains(former):
                if (!mapOpen) OpenMap();
                break;
            case CloseMapView:
                if (mapOpen)
                {
                    ExploreAtParty(CloseMap);
                }
                break;
            default: return $"refused: {OpenMapView} or {CloseMapView}";
        }
        PublishWorld();
        return $"open={mapOpen};message={worldMessage}";
    }

    /// <summary>Admit a finished world simulation from the update thread; true when the world changed hands this update.</summary>
    private bool AdmitPreparedWorld()
    {
        WorldMapSave? prepared;
        try { prepared = worlds.TakePrepared(); }
        catch (Exception failure) when (failure is ArgumentException or InvalidOperationException)
        {
            worldMessage = "The world could not be generated: " + failure.Message;
            PublishWorld();
            return false;
        }
        if (prepared is null) return false;
        if (!worldBuilt)
        {
            AdmitFirstWorld(prepared);
            return true;
        }
        try { NewWorld(prepared); }
        catch (FormatException refused) { worldMessage = refused.Message; }
        PublishWorld();
        return true;
    }

    /// <summary>
    /// The first world of a fresh store: commit it, build its owners and start play at the
    /// arrival area, exactly as a restored world starts.
    /// </summary>
    private void AdmitFirstWorld(WorldMapSave prepared)
    {
        if (!worlds.Commit(prepared))
        {
            worldMessage = "The first world could not be saved; restart to try again.";
            PublishWorld();
            return;
        }
        CreateWorld();
        StartWorld();
        mapOpen = false;
        awaitingWeatherReveal = false;
        worldMessage = "";
        PublishWorld();
    }

    private void NewWorld(WorldMapSave prepared)
    {
        // The one atomic map record selects the new gameplay namespace. Old slots retain
        // their captured keys and can flush safely even after this selection commits.
        if (!worlds.Commit(prepared)) throw new FormatException("The world changed elsewhere; restart before creating another.");
        ui.ResetWorld();
        mapOpen = false;
        awaitingWeatherReveal = false;
        explicitScreenFocusOwner = null;
        engine.Graphics.PublishSnapshot(ReadOnlySpan<AppearanceFact>.Empty);
        mapView?.Dispose();
        mapView = null;
        travelCost = null;
        party = null;
        travelEvents = null;
        pendingEvent = null;
        sledTravelCost = null;
        sledWithParty = false;
        boatWithParty = false;
        ResetExpeditionRoads();
        // The map is drawn, not the old world's town: its lights, smoke and meshes can go at once.
        ReleaseTowns();
        townPresence?.AfterAppearanceSnapshot();
        DisposeTowns();
        packScreen?.Close();
        packScreen?.Dispose();
        foreach (IProductModule module in gameplay.Reverse()) module.Dispose();
        sled.Save();
        sled.Dispose();
        boat.Save();
        boat.Dispose();
        sky.Dispose(); player.Dispose(); terrain.Dispose();
        simulationDriver = null;
        simulationTime.Reset();
        store.DiagnosticSavesSuppressed = false;
        frame.Rebased -= ShiftParticles;
        frame = new(); cues = new Cues(); entities = new BlockEntityIndex();
        CreateWorld();
        entityDebug.RegisterStore("craft", player.EntityStore);
        entityDebug.RegisterStore("actors", actors.EntityStore);
        terrain.Start(); player.Start();
        foreach (IProductModule module in gameplay) module.Start();
        StartExpeditionRoads();
        worldMessage = "New world ready. Choose a place to explore, or return to the starting area.";
        PublishMenu();
        OpenMap();
    }

    /// <summary>Show the map: built once per world and style, its detail patch then following the party.</summary>
    private void ShowMapView()
    {
        Vector3 partyFeet = player.WorldFeetPosition;
        mapView ??= new(engine, context.Content, worlds.Current.Map, partyFeet, mapStyle);
        mapView.MoveParty(party?.Position ?? new(partyFeet.X, partyFeet.Z));
        mapView.ShowRoute(party?.Route?.Points);
        mapView.ShowPlaces(KnownPlacesNow());
        mapView.Activate();
        if (!mapView.Loaded) worldMessage = BuildingMapMessage;
        PublishAppearanceSnapshot();
    }

    /// <summary>Rebuild the map in a newly requested ground style, from an update.</summary>
    private void ApplyRequestedMapStyle()
    {
        if (requestedMapStyle is not MapSurfaceStyle style) return;
        requestedMapStyle = null;
        mapStyle = style;
        DisposeMapView();
        if (mapOpen) ShowMapView();
    }

    /// <summary>Retire the map view: its markers and clutter leave the published snapshot before their appearances go.</summary>
    private void DisposeMapView()
    {
        if (mapView is null) return;
        engine.Graphics.PublishSnapshot(ReadOnlySpan<AppearanceFact>.Empty);
        mapView.Dispose();
        mapView = null;
    }

    /// <summary>Feed the map a bounded batch per update while it is open.</summary>
    private void AdvanceMapView()
    {
        if (mapView is null) return;
        bool wasLoaded = mapView.Loaded;
        mapView.Advance();
        if (wasLoaded || !mapView.Loaded) return;
        if (worldMessage == BuildingMapMessage) worldMessage = "";
        PublishWorld();
    }

    private void PublishWorld()
    {
        if (!worlds.HasWorld)
        {
            TerrainConfiguration first = TerrainConfiguration.Default;
            ui.PublishMap(new(true, first.Seed.ToString(CultureInfo.InvariantCulture), first.Size, "", worldMessage, 0, "", "idle", "", "", travelSpeed,
                Preparing: worlds.Preparing));
            return;
        }
        WorldMap map = worlds.Current.Map;
        IReadOnlyList<KnownPlace> known = KnownPlacesNow();
        mapView?.ShowPlaces(known);
        // During first-person walking, resolve live place from the player's current feet rather than the last map-travel party token (#11783 R11783-5).
        Vector2 from = mapOpen && party is not null ? party.Position : new(player.WorldFeetPosition.X, player.WorldFeetPosition.Z);
        string sites = string.Join(';', known.Select(place => FormattableString.Invariant(
            $"{place.Key}|{place.Name}|{PlaceDetail(place, map)}|{place.Position.X:F0}|{place.Position.Y:F0}|{Vector2.Distance(from, place.Position) / 1000:F1}|{place.Kind.ToString().ToLowerInvariant()}")));
        Vector2? wp = mapView?.Waypoint;
        string placeName = PlaceNameNear(from, known, map);
        lastPublishedPlace = placeName;
        lastPlaceSamplePos = from;
        ui.PublishMap(new(mapOpen, map.Configuration.Seed.ToString(CultureInfo.InvariantCulture), map.Configuration.Size,
            sites, worldMessage, worlds.Current.Generation, TravelStatus(), TravelPhase, TravelSupplies(), TravelEventFacts(), travelSpeed,
            HasWaypoint: wp.HasValue, WaypointX: wp?.X ?? 0, WaypointZ: wp?.Y ?? 0, CurrentPlace: placeName, Preparing: worlds.Preparing, Warning: TravelWarning(),
            WeatherPreparing: awaitingWeatherReveal));
    }

    private const float LivePlaceResampleMetres = 8f;
    private string lastPublishedPlace = string.Empty;
    private Vector2 lastPlaceSamplePos = new(float.NaN, float.NaN);

    /// <summary>Keeps <see cref="WorldMapUiFacts.CurrentPlace"/> current while walking in first-person without reopening the map (#11783 R11783-5).</summary>
    private void SyncLivePlace()
    {
        if (!worldBuilt || !worlds.HasWorld || mapOpen) return;
        Vector2 here = new(player.WorldFeetPosition.X, player.WorldFeetPosition.Z);
        if (!float.IsNaN(lastPlaceSamplePos.X) && Vector2.DistanceSquared(here, lastPlaceSamplePos) < LivePlaceResampleMetres * LivePlaceResampleMetres)
        {
            return;
        }
        lastPlaceSamplePos = here;
        string now = PlaceNameNear(here, KnownPlacesNow(), worlds.Current.Map);
        if (!string.Equals(now, lastPublishedPlace, StringComparison.Ordinal))
        {
            PublishWorld();
        }
    }

    private string PlaceNameNear(Vector2 position, IReadOnlyList<KnownPlace> known, WorldMap map)
    {
        if (player.ActiveDebugRoom is { } room) return room.Spec.Label;
        KnownPlace? closest = null;
        float best = 350f;
        foreach (KnownPlace place in known)
        {
            if (place.Kind == KnownPlaceKind.Sled) continue;
            float dist = Vector2.Distance(position, place.Position);
            if (dist < best) { best = dist; closest = place; }
        }
        if (closest is KnownPlace found) return found.Name;
        return WorldMap.Region(map.Sample(position.X, position.Y));
    }
}
