using System.Globalization;
using System.Numerics;
using System.Text;
using CraftSurvive.Game.Modules.Actors;
using CraftSurvive.Game.Modules.Content;
using CraftSurvive.Game.Modules.Debugging;
using CraftSurvive.Game.Modules.Feedback;
using CraftSurvive.Game.Modules.People;
using CraftSurvive.Game.Modules.Sky;
using CraftSurvive.Game.Modules.Towns;
using CraftSurvive.Game.Modules.Weather;
using CraftSurvive.Game.Modules.World;
using CraftSurvive.Game.Modules.WorldGen;
using Rusty.Engine;
using RustyWorlds.Footwork;
using RustyWorlds.Land;

namespace CraftSurvive.Game;

/// <summary>
/// Deterministic lazy human residents for walked settlements (#11637): loads <see cref="TownCulture"/> and
/// <see cref="PeopleCatalog"/> once from staged product content, resolves any settlement's roster on demand from the world
/// seed and its stood <see cref="TownSite"/>, and exposes live census/inspection debug commands.
/// </summary>
public sealed partial class CraftSurviveProduct
{
    private const string CultureCatalogPath = "culture/catalog.json";
    private const string TrailPresenceKey = "overworld:trails";

    private readonly TownCulture townCulture;
    private readonly PeopleCatalog peopleCatalog;
    private readonly Lazy<FittedFrame[]> fittedFrames;

    private TownPeopleSim? townPeople;
    private ProductSaveSlot<TownRoutinesSnapshot>? townRoutinesSlot;
    private TownRoutinesSnapshot? savedTownRoutines;
    private TrailFolk? trailFolk;
    private Modules.Combat.TownBlows? townBlows;
    private PeoplePresence? peoplePresence;
    private PeoplePortraitView? peoplePortrait;
    private IReadOnlyList<ResolvedNotable>? worldNotables;
    private TownSite? cachedKeeperSite;
    private TownRoster? cachedKeeperRoster;

    private PersonId? portraitPreview;
    private double lastCivilianFootfallCueAt = -1d;
    private readonly Dictionary<string, (Vector2 At, double Hours, int Revision, EnvironmentChannels Channels)> clothingWeatherCache = new(StringComparer.Ordinal);

    private const float CivilianFootstepMaxRangeMetres = 14f;
    private const double CivilianFootstepCueMinIntervalSeconds = 0.08d;

    private SurfaceTag ClassifyCivilianFootstepSurface(Vector3 localAt, FootstepKind _)
    {
        if (!worldBuilt) return SurfaceTag.Default;
        Vector3 world = frame.ToWorld(localAt);
        Modules.Water.WaterSample water = terrain.Water.Sample((long)Math.Floor(world.X), (long)Math.Floor(world.Z));
        bool onIce = water.Wet && water.Ice && Math.Abs(world.Y - water.Top) <= 0.45;
        bool inWater = water.Wet && !water.Ice && world.Y <= water.Top + 0.2;
        BlockId block = terrain.SurfaceBlockAt(world);
        EnvironmentChannels local = weather.LocalChannelsAt(world.X, world.Z);
        float snowShare = (float)(local.Cold * Math.Clamp(local.Precipitation, 0d, 1d));
        return CivilianSurfaceTags.FromSurfaceCues(block, inWater, onIce, snowShare, (float)local.Precipitation);
    }

    private void OnCivilianFootfall(PersonId personId, Footfall footfall)
    {
        if (!worldBuilt || footfall.Loudness <= 0.1f || footfall.Carries <= 0f) return;
        Vector3 playerLocal = frame.ToLocal(player.WorldFeetPosition);
        float maxRange = MathF.Min(footfall.Carries, CivilianFootstepMaxRangeMetres);
        if (Vector3.DistanceSquared(playerLocal, footfall.At) > maxRange * maxRange) return;
        double now = conditions.Time.Day * 86400d + conditions.Time.DayFraction * 86400d;
        if (lastCivilianFootfallCueAt >= 0d && Math.Abs(now - lastCivilianFootfallCueAt) < CivilianFootstepCueMinIntervalSeconds)
            return;
        lastCivilianFootfallCueAt = now;
        cues.RaiseAt(Cue.Footstep, footfall.At, personId.Value, volumeScale: footfall.Loudness, surface: footfall.Surface.Name);
    }

    private string AnimateResident(string action, string target)
    {
        if (!worldBuilt || peoplePresence is null) return "no world";
        string verb = (action ?? "status").Trim();
        string who = (target ?? "all").Trim();

        if (verb.Length == 0 || verb.Equals("status", StringComparison.OrdinalIgnoreCase))
        {
            StringBuilder sb = new();
            sb.AppendLine(peoplePresence.Readout());
            if (peoplePresence.Wardrobe.Bank is { } bank)
            {
                sb.AppendLine(string.Create(CultureInfo.InvariantCulture,
                    $"bank={bank.Manifest.BankId} rig={bank.Manifest.Rig} frames={bank.Manifest.Frames.Count} activities={bank.Manifest.Activities.Count} ({string.Join(", ", bank.Manifest.Activities.Keys)})"));
            }
            if (townPeople?.ActiveRoster is TownRoster activeRoster)
            {
                foreach (PersonRecord person in activeRoster.People)
                {
                    if (peoplePresence.TryGetDebugState(person.Id, out PersonPresenceDebugState st))
                    {
                        sb.AppendLine(string.Create(CultureInfo.InvariantCulture,
                            $"  {person.Id.ShortHex[..8]} {person.FullName}: {st.DescribeClip()}"));
                    }
                }
            }
            return sb.ToString().TrimEnd();
        }

        PersonId? resolvedId = null;
        string targetLabel = "all";
        if (who.Length > 0 && !who.Equals("all", StringComparison.OrdinalIgnoreCase))
        {
            TownRoster? activeRoster = townPeople?.ActiveRoster;
            PersonRecord? match = activeRoster?.FindByQuery(who);
            if (match is null)
                return $"No resident matching '{who}' in active town.";
            resolvedId = match.Id;
            targetLabel = $"{match.FullName} ({match.Id.ShortHex[..8]})";
        }

        if (verb.Equals("clear", StringComparison.OrdinalIgnoreCase) || verb.Equals("off", StringComparison.OrdinalIgnoreCase))
        {
            peoplePresence.SetMotionTestOverride(resolvedId, null);
            return $"Cleared civilian animation test override on {targetLabel}.";
        }

        CivilianMotionTestOverride motionOverride;
        if (verb.Equals("ragdoll-active", StringComparison.OrdinalIgnoreCase))
        {
            motionOverride = new CivilianMotionTestOverride(
                State: CivilianMotionState.Ragdoll,
                ActiveRagdollDrive: true,
                RagdollBlend: 0.7f,
                RagdollImpulse: new Vector3(65f, 10f, -20f));
        }
        else if (verb.Equals("ragdoll", StringComparison.OrdinalIgnoreCase))
        {
            motionOverride = new CivilianMotionTestOverride(
                State: CivilianMotionState.Ragdoll,
                ActiveRagdollDrive: false,
                RagdollBlend: 1f,
                RagdollImpulse: new Vector3(115f, 18f, -35f));
        }
        else if (CivilianMotionPolicy.TryParseState(verb, out CivilianMotionState parsed))
        {
            motionOverride = new CivilianMotionTestOverride(State: parsed);
        }
        else
        {
            motionOverride = new CivilianMotionTestOverride(ActivityOrClip: verb, LayerId: verb);
        }

        peoplePresence.SetMotionTestOverride(resolvedId, motionOverride);
        return $"Applied civilian animation test '{verb}' to {targetLabel}.";
    }

    private EnvironmentChannels ClothingWeatherForSpot(string cacheKey, double x, double z)
    {
        if (weather.DiagnosticOverride is EnvironmentChannels ov)
            return ov;

        double hours = weather.Hours;
        int revision = weather.Field.Revision;
        Vector2 here = new((float)x, (float)z);
        if (clothingWeatherCache.TryGetValue(cacheKey, out var cached)
            && cached.Revision == revision
            && Math.Abs(hours - cached.Hours) < WeatherHere.RefreshHours
            && Vector2.DistanceSquared(here, cached.At) < WeatherHere.RefreshMetres * WeatherHere.RefreshMetres)
        {
            return cached.Channels;
        }

        EnvironmentChannels local = weather.LocalChannelsAt(x, z);
        EnvironmentChannels combined = PeopleWeatherClothing.WithSeasonalCold(local, weather.AirAt(x, z));
        if (clothingWeatherCache.Count >= 64)
            clothingWeatherCache.Clear();
        clothingWeatherCache[cacheKey] = (here, hours, revision, combined);
        return combined;
    }

    private EnvironmentChannels CurrentTownClothingWeather() =>
        townPeople?.ActiveSite is TownSite activeSite
            ? ClothingWeatherForSpot($"town:{activeSite.Key}", activeSite.Frame.X, activeSite.Frame.Z)
            : ClothingWeatherForSpot("player", player.WorldFeetPosition.X, player.WorldFeetPosition.Z);

    private EnvironmentChannels ClothingWeatherAt(Vector3 worldPos) =>
        ClothingWeatherForSpot(
            string.Create(CultureInfo.InvariantCulture, $"pt:{Math.Floor(worldPos.X / WeatherHere.RefreshMetres):F0},{Math.Floor(worldPos.Z / WeatherHere.RefreshMetres):F0}"),
            worldPos.X,
            worldPos.Z);

    private string FitResident(string recipe, string target)
    {
        if (!worldBuilt || peoplePresence is null) return "no world";
        FittedResidents fittings = peoplePresence.Fittings;
        if (recipe == "status") return fittings.Readout();
        if (recipe == "portrait")
        {
            if (target == "off")
            {
                portraitPreview = null;
                return "portrait preview off";
            }
            var subject = townPeople?.ActiveRoster?.FindByQuery(target);
            if (subject == null || !fittings.Assigned.TryGetValue(subject.Id, out var look))
                return $"No fitted resident matching '{target}' here.";
            portraitPreview = subject.Id;
            return $"portrait {subject.Id.ShortHex} {subject.FullName} {look.Key}";
        }
        if (recipe == "off")
        {
            portraitPreview = null;
            fittings.Disable();
            return "fitted wardrobe off";
        }

        if (townPresence?.Site is not TownSite site) return "No town stands near.";
        TownRoster roster = townPeople?.ActiveSite == site && townPeople.ActiveRoster is TownRoster current
            ? current : ResolvePeople(site);
        if (recipe == "winter")
        {
            if (target == "town")
                return $"winter clothes on {fittings.PreviewWinter(fittedFrames.Value)} children in {site.Key}";
            var child = roster.FindByQuery(target);
            if (child is null || fittings.PreviewWinter(fittedFrames.Value, child.Id) == 0)
                return "Choose a fitted child or town for the winter preview.";
            return $"winter {child.FullName} {fittings.Assigned[child.Id].Key}";
        }
        if (recipe == "seed" && target == "town")
        {
            fittings.Cast(roster, fittedFrames, reset: true, weather: CurrentTownClothingWeather());
            return $"seeded {fittings.Assigned.Count} fitted residents in {site.Key}";
        }

        PersonRecord? person = FittedResidents.FindTarget(roster, target,
            townPresence.Services.Select(p => p.Service), service => ResolveServiceKeeper(site, service));
        if (person is null) return $"No service keeper or resident matching '{target}' here.";
        var namedId = TownPopulation.NotablePersonId(recipe);
        foreach (var frame in fittedFrames.Value)
        {
            if (frame.Signature(namedId) is not { } named) continue;
            var notable = ResolveWorldNotables().FirstOrDefault(n => n.Notable.Id == namedId)?.Notable;
            var eyes = notable?.Look.EyeColour ?? person.Look.EyeColour;
            fittings.SetManual(person.Id, named with { EyeColour = eyes });
            return $"{recipe} {person.Id.ShortHex} {named.Frame} {named.Key} eyes={eyes} body={named.Body.Key} heightCm={named.Body.HeightCm}";
        }
        if (recipe == "seed")
        {
            if (fittings.ResetResident(person, roster, fittedFrames.Value, CurrentTownClothingWeather()) is not { } seeded)
                return $"No fitted outfit for {person.FullName}. Choose a face/outfit/dye to preview one.";
            return $"{person.FullName} {person.Id.ShortHex} {seeded.Frame} {seeded.Key}";
        }
        string[] build = recipe.Split('~', 2);
        string[] preview = build[0].Split('@', 2);
        string iris = person.Look.EyeColour;
        if (preview.Length == 2)
        {
            if (!peopleCatalog.Looks.EyeColours.TryGetValue(preview[1], out var colour))
                return $"Choose an eye colour from {string.Join(", ", peopleCatalog.Looks.EyeColours.Keys)}.";
            iris = colour;
        }
        string[] parts = preview[0].Split('/');
        if (parts.Length is 3 or 4)
        {
            foreach (FittedFrame body in fittedFrames.Value)
            {
                // An explicit face or cut can preview a different frame on the same actor.
                if (parts[0] == "seed" && parts[1] == "seed" && body.Gender != person.Gender) continue;
                if (body.Resolve(person.RecipeSeed, parts[0], parts[1], parts[2], parts.ElementAtOrDefault(3)) is not FittedLook look) continue;
                FittedBody shape = body.Bodies.Pick(person.RecipeSeed, roster.Kind);
                if (build.Length == 2)
                {
                    var choice = build[1].Split(':', 2);
                    if (choice.Length != 2 || !int.TryParse(choice[1], out int cm) ||
                        body.Bodies.Preview(choice[0], cm) is not FittedBody chosen)
                        return $"Choose an approved build and height for {body.Id}, e.g. ~{shape.Key}:{shape.HeightCm}.";
                    shape = chosen;
                }
                fittings.SetManual(person.Id, look with { EyeColour = iris, Body = shape });
                return $"{person.FullName} {person.Id.ShortHex} {look.Frame} {look.Key} eyes={iris} body={shape.Key} heightCm={shape.HeightCm}";
            }
        }
        return "Choose face/outfit/dye with an optional accessory set, e.g. vivian/dress/field or walter+short+full/woodsman/oat/trapline.";
    }

    private static TownCulture ReadTownCulture(ProductContent content) =>
        TownCulture.Read(content.ReadText(CultureCatalogPath));

    /// <summary>Computes a settlement's valley key and geography traits using the world's walked drainage (#11726).</summary>
    private (string Valley, ValleyGeography Geography) ValleyOf(Modules.WorldGen.Settlement settlement)
    {
        WorldMap map = worlds.Current.Map;
        MapDrainage? drainage = map.Scale.Continental ? MapRegions.For(map).Drainage : null;
        if (drainage is null)
            return (ValleyRegion.Key(-1, _ => -1, _ => 0, _ => "", 0, settlement.X, settlement.Z), ValleyGeography.None);

        int keldMouth = WorldValley.KeldMouthReach(map, drainage);
        ResolvedValley resolved = WorldValley.Resolve(map, drainage, keldMouth, settlement.Reach, settlement.X, settlement.Z);
        return (resolved.Key, resolved.Geography);
    }

    /// <summary>Resolves one stood town's human population lazily from the current world seed.</summary>
    private TownRoster ResolvePeople(TownSite site)
    {
        ulong worldSeed = unchecked((ulong)worlds.Current.Map.Configuration.Seed);
        (string valley, ValleyGeography geography) = ValleyOf(site.Settlement);
        return TownPopulation.Resolve(worldSeed, site, townContent, valley, townCulture, peopleCatalog, geography);
    }

    /// <summary>Creates the active-town Engine-backed people simulation bound to the walking spatial session (#11640).</summary>
    private void CreateTownPeople()
    {
        TownPeopleNavigation nav = new(
            engine,
            () => terrain.Session,
            world => frame.ToLocal(world),
            local => frame.ToWorld(local),
            TownGroundAt,
            (wx, wz) =>
            {
                Modules.Water.WaterSample sample = terrain.Water.Sample(wx, wz);
                return sample.Wet ? (sample.Top, sample.Depth, sample.Ice) : null;
            },
            deferredPublish: true,
            incrementalWater: true);
        TownFolk folk = new(actors.Ledger, () => actors.Roster, GameActors.Land);
        actors.Folk = folk;
        TownPeopleSim people = new(townContent, peopleCatalog, nav, TownGroundAt, folk, maxRoutePlansPerUpdate: 1)
        {
            Noticing = noticing,
            WorldToLocal = world => frame.ToLocal(world),
        };
        townRoutinesSlot = new ProductSaveSlot<TownRoutinesSnapshot>(
            engine, store, SaveManifest.TownRoutines, new TownRoutinesCodec(terrain.SaveIdentity));
        SaveRestoreDecision<TownRoutinesSnapshot> routinesDecision = townRoutinesSlot.Restore();
        if (routinesDecision.Outcome == SaveRestoreOutcome.Restored
            && routinesDecision.State is TownRoutinesSnapshot restoredRoutines
            && !restoredRoutines.IsEmpty)
        {
            savedTownRoutines = restoredRoutines;
            people.RestoreRoutinesSnapshot(restoredRoutines, conditions.Time.Seconds);
        }
        else
        {
            savedTownRoutines = TownRoutinesSnapshot.Empty;
        }
        townPeople = people;
        TrailFolk trail = new(
            folk,
            peopleCatalog,
            TownGroundAt,
            key => townSites.FirstOrDefault(site => site.Key == key)?.Arrival,
            (x, z) => terrain.Water.Sample((long)Math.Floor(x), (long)Math.Floor(z)) is { Wet: true, Ice: false, Depth: >= TownPeopleNavigation.WaterCloseDepthMetres });
        trailFolk = trail;
        townBlows = new Modules.Combat.TownBlows(
            actors,
            frame,
            cues,
            (one, landed) =>
            {
                people.Struck(one, landed);
                trail.Struck(one);
            },
            onImpact: (one, direction, wentDown) => peoplePresence?.NotifyBlow(one.Person.Id, direction, wentDown));
        folk.Came = (one, actor) => townBlows.Attach(one, actor);
        peoplePresence = new PeoplePresence(
            engine,
            world => frame.ToLocal(world),
            peopleCatalog.Archetypes,
            peopleCatalog.Animations,
            surfaceAt: ClassifyCivilianFootstepSurface,
            onFootfall: OnCivilianFootfall,
            session: () => terrain.Session,
            peopleCatalog: peopleCatalog);
        peoplePortrait = new PeoplePortraitView(engine);
        worldNotables = null;
        cachedKeeperSite = null;
        cachedKeeperRoster = null;
    }

    private IReadOnlyList<ResolvedNotable> ResolveWorldNotables()
    {
        if (worldNotables is not null) return worldNotables;
        ulong worldSeed = unchecked((ulong)worlds.Current.Map.Configuration.Seed);
        Modules.WorldGen.Settlement[] walked = [.. walkedPlaces.All.Select(place => place.Site)];
        TrailPaths? trails = worlds.Current.Map.Scale.Continental ? SettledLand.Country(worlds.Current.Map).Paths : null;
        worldNotables = WorldNotables.ResolveAll(worldSeed, walked, peopleCatalog, trails);
        return worldNotables;
    }

    private TownRoster CachedRosterFor(TownSite site)
    {
        if (townPeople is not null && ReferenceEquals(townPeople.ActiveSite, site) && townPeople.ActiveRoster is TownRoster active)
            return active;
        if (!ReferenceEquals(cachedKeeperSite, site) || cachedKeeperRoster is null)
        {
            cachedKeeperSite = site;
            cachedKeeperRoster = ResolvePeople(site);
        }

        return cachedKeeperRoster;
    }

    /// <summary>Resolves the real <see cref="PersonRecord"/> keeping a named service in <paramref name="site"/> (#11642).</summary>
    private PersonRecord? ResolveServiceKeeper(TownSite site, string service) =>
        WorldNotables.ResolveServiceKeeper(CachedRosterFor(site), service, actors.Folk is TownFolk folk ? folk.IsDown : null);

    /// <summary>
    /// Resolves the live <see cref="PersonRecord"/> currently physically attending <paramref name="service"/> at their
    /// counter/workpost in <paramref name="site"/> (or any living keeper when live town simulation is inactive, #13114 R13114-1).
    /// </summary>
    private PersonRecord? ResolveAttendingServiceKeeper(TownSite site, string service)
    {
        TownRoster roster = CachedRosterFor(site);
        bool liveActive = townPeople is not null && ReferenceEquals(townPeople.ActiveSite, site);
        return WorldNotables.ResolveServiceKeeper(
            roster,
            service,
            person => (actors.Folk is TownFolk folk && folk.IsDown(person))
                || (liveActive && !townPeople!.IsKeeperAttending(person.Id)));
    }

    /// <summary>Synchronizes the 3D <see cref="CharacterLod.Medium"/> parahuman portrait with the open town conversation (#11642).</summary>
    private void SyncPeoplePortrait()
    {
        if (peoplePortrait is null) return;
        if (!town.Open || town.Selected is not PlacedService selected || town.Site is not TownSite site || player.InSeparateSpace)
        {
            portraitPreview = null;
            peoplePortrait.Hide(player.ViewCamera);
            return;
        }

        // An inspection can borrow the conversation viewport without changing
        // the service keeper, their job, or the person turning to talk.
        var subject = portraitPreview is PersonId id ? townPeople?.ActiveRoster?.Find(id) : null;
        subject ??= ResolveAttendingServiceKeeper(site, selected.Service) ?? ResolveServiceKeeper(site, selected.Service);
        peoplePortrait.Show(peoplePresence, subject, town.IsTalking, player.ViewCamera);
    }

    /// <summary>Keeps <see cref="TownPeopleSim"/> in sync with who the player is talking to (#12804).</summary>
    private void SyncTownTalkTarget()
    {
        if (townPeople is null) return;
        if (town.Open && town.Selected is PlacedService selected && town.Site is TownSite site && !player.InSeparateSpace
            && (ResolveAttendingServiceKeeper(site, selected.Service) ?? ResolveServiceKeeper(site, selected.Service)) is PersonRecord keeper)
        {
            townPeople.BeginTalk(keeper.Id, player.WorldFeetPosition);
        }
        else
        {
            townPeople.EndTalk();
        }
    }

    /// <summary>Steps active-town human walking and schedule transitions on the walking update (#11640, #11641, #11642).</summary>
    private void UpdateTownPeople(double deltaSeconds)
    {
        StepTownPeopleSim(deltaSeconds);
        SyncTownPeoplePresence();
    }

    /// <summary>Advances <see cref="TownPeopleSim"/> by one bounded step without re-syncing parahuman presentation (#11666).</summary>
    private void StepTownPeopleSim(double deltaSeconds)
    {
        if (townPeople is null || trailFolk is null) return;
        long started = System.Diagnostics.Stopwatch.GetTimestamp();
        SyncTownTalkTarget();
        TownSite? active = player.InSeparateSpace ? null : townPresence?.Site;
        object collisionRevision = (terrain.EditRevision, terrain.StaticCollisionRevision, frame.Origin);
        IReadOnlyList<ResolvedNotable> notables = ResolveWorldNotables();
        ulong worldSeed = unchecked((ulong)worlds.Current.Map.Configuration.Seed);
        townPeople.Update(
            active,
            ResolvePeople,
            conditions.Time,
            active is not null ? weather.LocalChannelsAt(active.Frame.X, active.Frame.Z) : weather.LocalChannels,
            player.WorldFeetPosition,
            collisionRevision,
            deltaSeconds,
            notables: notables,
            residencyRevision: terrain.ResidencyRevision,
            pendingResidencyAdmissions: terrain.PendingResidencyAdmissions,
            trail: trailFolk,
            waterRevision: terrain.WaterRevision);
        SyncTownCounters();
        if (player.InSeparateSpace) trailFolk.Release();
        else trailFolk.Update(notables, worldSeed, conditions.Time, player.WorldFeetPosition, deltaSeconds);
        if (System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds >= SlowModuleMs)
            walkingUpdates.Mark("TownPeopleSim");
    }

    /// <summary>Synchronizes <see cref="PeoplePresence"/> and 3D portraits once per rendered frame (#11641, #11666).</summary>
    private void SyncTownPeoplePresence()
    {
        if (townPeople is not null && trailFolk is not null)
        {
            IReadOnlyList<ActiveTownPersonSnapshot> townVisible = townPeople.VisiblePeople();
            IReadOnlyList<ActiveTownPersonSnapshot> trailVisible = trailFolk.People();
            IReadOnlyList<ActiveTownPersonSnapshot> combined = trailVisible.Count == 0
                ? townVisible
                : townVisible.Count == 0 ? trailVisible : [.. townVisible, .. trailVisible];
            string? presenceKey = townPeople.ActiveSite?.Key ?? (combined.Count > 0 ? TrailPresenceKey : null);
            EnvironmentChannels townClothingWeather = CurrentTownClothingWeather();
            Func<Vector3, EnvironmentChannels>? travellerClothingWeather = trailVisible.Count > 0 ? ClothingWeatherAt : null;
            peoplePresence?.Fittings.Cast(
                townPeople.ActiveRoster,
                fittedFrames,
                travellers: trailVisible,
                weather: townClothingWeather,
                travellerWeather: travellerClothingWeather);
            peoplePresence?.Sync(
                presenceKey,
                combined,
                player.WorldFeetPosition,
                weather: townClothingWeather,
                weatherAt: travellerClothingWeather);
        }

        SyncPeoplePortrait();
    }

    private AppearanceFact[] PeopleFacts()
    {
        if (player.InSeparateSpace || peoplePresence is null) return [];
        AppearanceFact[] crowd = peoplePresence.Facts(visible: true);
        AppearanceFact[] portraitFacts = peoplePortrait?.Facts() ?? [];
        return portraitFacts.Length == 0 ? crowd : [.. crowd, .. portraitFacts];
    }

    private void ReleaseTownPeople()
    {
        clothingWeatherCache.Clear();
        peoplePortrait?.Hide(player.ViewCamera);
        townPeople?.Release();
        trailFolk?.Release();
        peoplePresence?.ReleaseTown();
        cachedKeeperSite = null;
        cachedKeeperRoster = null;
    }

    private void DisposeTownPeople()
    {
        clothingWeatherCache.Clear();
        peoplePortrait?.Dispose();
        peoplePortrait = null;
        townPeople?.Release();
        townPeople = null;
        townRoutinesSlot = null;
        savedTownRoutines = null;
        trailFolk?.Release();
        trailFolk = null;
        peoplePresence?.Dispose();
        peoplePresence = null;
        worldNotables = null;
        cachedKeeperSite = null;
        cachedKeeperRoster = null;
    }

    /// <summary>Live readout for <c>craft.people.live</c> (#11640): active-town walkers, anchored/indoors counts, and nav stats.</summary>
    private string PeopleLiveReadout(string filter) =>
        !worldBuilt || townPeople is null ? "no world" : townPeople.LiveReadout(filter);

    /// <summary>Test aid: someone of the active town, or on the trail near the player, loses so much health as if the player had struck them (#12612).</summary>
    private string HurtPerson(string who, int points) =>
        (townPeople?.Find(who) ?? trailFolk?.Find(who)) is Townsperson one ? townBlows!.Hurt(one, Math.Max(0, points)) : $"nobody here is called '{who}'";

    /// <summary>Creates the People domain debug overlays to register on <see cref="RustyWorlds.Developing.Overlays"/> (#11668, #13098).</summary>
    private IReadOnlyList<RustyWorlds.Developing.IOverlay> CreatePeopleDebugOverlays() =>
        PeopleDebugOverlays.CreateLayers(
            () => townPeople,
            () => worldBuilt && worlds.Current.Map.Scale.Continental ? SettledLand.Country(worlds.Current.Map).Paths : null,
            TravellersNear,
            TownGroundAt,
            CurrentWorldToLocal);

    /// <summary>Everyone on the trail within reach of a place.</summary>
    private IReadOnlyList<ActiveTownPersonSnapshot> TravellersNear(Vector3 place, float metres) => worldBuilt && trailFolk is not null
        ? trailFolk.PeopleNear(ResolveWorldNotables(), unchecked((ulong)worlds.Current.Map.Configuration.Seed), conditions.Time, place, metres)
        : [];

    /// <summary>Resolves a resident or nearby overland traveller for <see cref="ObserverCamera"/> follow mode (#11667).</summary>
    private ObserverFollowTarget? ResolveObserverFollowTarget(string idOrName)
    {
        if (!worldBuilt || string.IsNullOrWhiteSpace(idOrName)) return null;
        string needle = idOrName.Trim();

        if (townPeople is not null)
        {
            IReadOnlyList<ActiveTownPersonSnapshot> all = townPeople.AllPeople();
            ActiveTownPersonSnapshot? match = all
                .Where(p => p.Person.Id.ShortHex.Equals(needle, StringComparison.OrdinalIgnoreCase))
                .Cast<ActiveTownPersonSnapshot?>()
                .FirstOrDefault()
                ?? all.Where(p => p.Person.Id.ShortHex.StartsWith(needle, StringComparison.OrdinalIgnoreCase))
                    .Cast<ActiveTownPersonSnapshot?>()
                    .FirstOrDefault()
                ?? all.Where(p => p.Person.FullName.Contains(needle, StringComparison.OrdinalIgnoreCase))
                    .Cast<ActiveTownPersonSnapshot?>()
                    .FirstOrDefault();

            if (match is ActiveTownPersonSnapshot snap)
            {
                creatures.FollowForExplain(null);
                Vector3 pos = snap.State == TownPersonState.IndoorsOffStage
                    ? new Vector3((float)snap.DoorAnchor.WorldPos.X, (float)snap.DoorAnchor.WorldPos.Y + 1.1f, (float)snap.DoorAnchor.WorldPos.Z)
                    : snap.WorldPos + new Vector3(0f, 1.1f, 0f);
                return new ObserverFollowTarget(snap.Person.Id.ShortHex, $"{snap.Person.FullName} ({snap.Person.Id.ShortHex[..8]})", pos);
            }
        }

        ActiveTownPersonSnapshot? traveller = TravellersNear(player.WorldFeetPosition, TrailFolk.ReachMetres)
            .Where(t => t.Person.Id.ShortHex.StartsWith(needle, StringComparison.OrdinalIgnoreCase)
                || t.Person.FullName.Contains(needle, StringComparison.OrdinalIgnoreCase))
            .Cast<ActiveTownPersonSnapshot?>()
            .FirstOrDefault();
        if (traveller is ActiveTownPersonSnapshot onTrail)
        {
            creatures.FollowForExplain(null);
            return new ObserverFollowTarget(
                onTrail.Person.Id.ShortHex,
                $"{onTrail.Person.FullName} ({onTrail.Person.Id.ShortHex[..8]})",
                onTrail.WorldPos + new Vector3(0f, 1.1f, 0f));
        }

        return creatures.FindFollowTarget(needle);
    }

    /// <summary>Live readout for <c>craft.people.presence</c> (#11641): runtime parahuman bundle, overlay, and animating crowd counts.</summary>
    private string PeoplePresenceReadout() =>
        !worldBuilt || peoplePresence is null ? "no world" : $"{peoplePresence.Readout()} portrait={peoplePortrait?.Readout ?? "none"}";

    /// <summary>Live readout for <c>craft.people.notables</c> (#11642): world-scope notables and trail travellers on the current day.</summary>
    private string PeopleNotablesReadout()
    {
        if (!worldBuilt) return "no world";
        ulong worldSeed = unchecked((ulong)worlds.Current.Map.Configuration.Seed);
        WorldTime time = conditions.Time;
        IReadOnlyList<ResolvedNotable> list = ResolveWorldNotables();
        StringBuilder sb = new();
        sb.AppendLine(string.Create(CultureInfo.InvariantCulture, $"notables={list.Count} day={time.Day}"));
        foreach (ResolvedNotable entry in list)
        {
            NotableWhereabouts where = WorldNotables.Locate(entry, worldSeed, time);
            string loc = where.Kind switch
            {
                NotableLocationKind.AtSettlement => $"at={where.SettlementKey}",
                NotableLocationKind.OnTrail when where.ActiveLeg is { } leg && where.TrailAt is { } pos =>
                    string.Create(CultureInfo.InvariantCulture,
                        $"trail={leg.RouteId} {(leg.ResolvedOnTrailNetwork ? "network" : "direct")} progress={pos.Progress:F2}@{pos.X:F0},{pos.Z:F0} pts={leg.Waypoints.Length}"),
                NotableLocationKind.OnTrail => $"trail={where.TrailLabel}",
                _ => "nowhere",
            };
            WorldNotable n = entry.Notable;
            if (trailFolk?.Readout(n.Id) is string near) loc += $" {near}";
            sb.AppendLine(string.Create(CultureInfo.InvariantCulture,
                $"  {n.Id.ShortHex[..8]} {n.FullName} ({n.NotableId}) role={n.RoleId} shading={n.Shading} trad={n.TraditionId} " +
                $"look={n.Look.ProfileId} {(entry.Spec.Itinerant ? "itinerant" : "anchored")} {loc}"));
        }

        return sb.ToString().TrimEnd();
    }

    /// <summary>
    /// Live readout for <c>craft.people.schedule</c> (#11639): evaluates pure analytical placements for every resident
    /// using <see cref="WorldClock"/> and <see cref="WeatherField"/>'s continuous <see cref="EnvironmentChannels"/>
    /// (with optional hour and rain channel overrides for diagnosis).
    /// </summary>
    private string PeopleScheduleReadout(string townName, string hourSpec, string rainSpec)
    {
        if (!worldBuilt) return "no world";
        if (ResolveTownForPeople(townName) is not TownSite site) return $"No town '{townName}'.";

        WorldTime time = conditions.Time;
        if (!string.IsNullOrWhiteSpace(hourSpec))
        {
            if (!double.TryParse(hourSpec, NumberStyles.Float, CultureInfo.InvariantCulture, out double hour) || !double.IsFinite(hour))
                return $"Invalid hour '{hourSpec}' (expected 0-24).";
            double frac = ((hour / 24.0) % 1.0 + 1.0) % 1.0;
            time = new WorldTime(time.Day, frac);
        }

        EnvironmentChannels channels = weather.Here.Channels;
        if (!string.IsNullOrWhiteSpace(rainSpec))
        {
            if (!double.TryParse(rainSpec, NumberStyles.Float, CultureInfo.InvariantCulture, out double precip) || !double.IsFinite(precip))
                return $"Invalid rain channel '{rainSpec}' (expected 0-1).";
            channels = channels with { Precipitation = Math.Clamp(precip, 0, 1) };
        }

        TownRoster roster = ResolvePeople(site);
        double drawn = TownStanding.Drawn(site.Settlement.Ground, TownGroundAt);
        TownAnchorSet anchors = TownAnchors.Build(site, townContent, drawn);
        IReadOnlyList<ScheduledActivity> activities = PeopleSchedulePolicy.EvaluateTown(
            roster, anchors, peopleCatalog, time, channels, PeopleShelterElapsed.Settled);

        int outdoors = activities.Count(a => a.Presence == PersonPresenceMode.Outdoors);
        int indoors = activities.Count(a => a.Presence == PersonPresenceMode.IndoorsOffStage);

        StringBuilder sb = new();
        sb.AppendLine(string.Create(CultureInfo.InvariantCulture,
            $"{roster.SettlementKey} at {WorldClock.Describe(time)} precip={channels.Precipitation:F2} cold={channels.Cold:F2} wind={channels.Wind:F2} " +
            $"anchors={anchors.All.Count} outdoors={outdoors} indoors={indoors}"));
        for (int i = 0; i < roster.People.Count; i++)
        {
            PersonRecord person = roster.People[i];
            ScheduledActivity act = activities[i];
            sb.AppendLine(string.Create(CultureInfo.InvariantCulture,
                $"  {person.Id.ShortHex[..8]} {person.FullName} ({person.RoleId}) -> {act.Presence} [{act.Activity}/{act.Reason}] " +
                $"anchor={act.Anchor.Id}({act.Anchor.Kind})@{act.Anchor.WorldPos.X:F1},{act.Anchor.WorldPos.Y:F1},{act.Anchor.WorldPos.Z:F1} jitter={act.JitterMinutes:+#;-#;0}m"));
        }

        return sb.ToString().TrimEnd();
    }

    private TownSite? ResolveTownForPeople(string name) =>
        name is "" or "near" ? townPresence?.Site ?? NearestTown() : TownNamed(name);

    /// <summary>Live readout for <c>craft.people.census</c>: settlement totals, roles, shadings, traditions and households.</summary>
    private string PeopleCensusReadout(string townName)
    {
        if (!worldBuilt) return "no world";
        if (ResolveTownForPeople(townName) is not TownSite site) return $"No town '{townName}'.";
        TownRoster roster = ResolvePeople(site);

        string roles = string.Join(", ", roster.People
            .GroupBy(p => p.RoleId)
            .OrderByDescending(g => g.Count())
            .ThenBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => $"{g.Key}:{g.Count()}"));
        string shadings = string.Join(", ", roster.People
            .GroupBy(p => p.Shading)
            .OrderByDescending(g => g.Count())
            .ThenBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => $"{g.Key}:{g.Count()}"));
        string traditions = string.Join(", ", roster.People
            .GroupBy(p => p.TraditionId)
            .OrderByDescending(g => g.Count())
            .ThenBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => $"{g.Key}:{g.Count()}"));
        int filledPosts = roster.WorkPosts.Count(p => p.AssigneeId is not null);

        StringBuilder sb = new();
        string geoTags = roster.Geography == ValleyGeography.None ? "any" : string.Join(",", ValleyRegion.ToTagNames(roster.Geography));
        sb.AppendLine(string.Create(CultureInfo.InvariantCulture,
            $"{roster.SettlementKey} kind={roster.Kind} valley={roster.Valley} ({roster.ValleyShading}; {geoTags}) wealth={roster.Wealth} fortune={roster.Fortune} " +
            $"people={roster.People.Count} households={roster.Households.Count} workposts={filledPosts}/{roster.WorkPosts.Count}"));
        sb.AppendLine($"roles: {(roles.Length > 0 ? roles : "none")}");
        sb.AppendLine($"shadings: {(shadings.Length > 0 ? shadings : "none")}");
        sb.AppendLine($"traditions: {(traditions.Length > 0 ? traditions : "none")}");
        foreach (PersonRecord person in roster.People)
        {
            string work = person.Work is { } w ? w.Key : "none";
            sb.AppendLine(string.Create(CultureInfo.InvariantCulture,
                $"  {person.Id.ShortHex[..8]} {person.FullName} ({person.Gender.ToString().ToLowerInvariant()}/{PeopleCatalog.AgeBandName(person.AgeBand)}) " +
                $"role={person.RoleId} sched={person.ScheduleId} shading={person.Shading} trad={person.TraditionId} home={person.Home.Key} work={work} look={person.Look.ProfileId}/{person.Look.PaletteId}"));
        }

        return sb.ToString().TrimEnd();
    }

    /// <summary>Live readout for <c>craft.people.days</c>: shared <see cref="RustyWorlds.Days.Reasons"/> summary (#13114).</summary>
    private string PeopleDaysReadout()
    {
        if (!worldBuilt) return "no world";
        return townPeople is not null ? townPeople.DaysSummary() : "No active town (People's Days idle).";
    }

    /// <summary>
    /// True when a service keeper has physically arrived at and is currently attending their counter/workpost
    /// in the active town (not awaiting dispatch, walking to work, asleep indoors, sheltering, recovering,
    /// downed, or away on an errand, #13114 R13114-1).
    /// </summary>
    private bool IsServiceKeeperAtCounter(TownSite site, string service) =>
        ResolveAttendingServiceKeeper(site, service) is not null;

    /// <summary>
    /// Returns the <see cref="TownOpeningHours"/> closure reason for <paramref name="service"/> at the current world clock
    /// (honoring active <see cref="RustyWorlds.Days.DayOverrides"/>), or null when open (#13422).
    /// </summary>
    private string? ServiceClosedReason(TownSite site, string service)
    {
        double atSeconds = conditions.Time.Seconds;
        if (townPeople is not null && ReferenceEquals(townPeople.ActiveSite, site) && townPeople.Days is WanderingPeopleDays activeDays)
            return activeDays.DescribeServiceClosed(service, atSeconds);
        return TownOpeningHours.DescribeClosed(service, atSeconds);
    }

    /// <summary>Persists active living-world town routines (<see cref="SaveManifest.TownRoutines"/>) when changed (#13422).</summary>
    private bool SaveTownRoutinesIfUnsaved()
    {
        if (townPeople is null || townRoutinesSlot is null)
            return true;
        TownRoutinesSnapshot current = townPeople.ReadRoutinesSnapshot();
        if (RoutinesSnapshotEqual(savedTownRoutines, current))
            return true;

        if (!townRoutinesSlot.Save(current))
            return false;
        savedTownRoutines = current;
        return true;
    }

    /// <summary>Clears persisted living-world town routines on world restart (#13422).</summary>
    private void RestartTownRoutines()
    {
        townPeople?.RestoreRoutinesSnapshot(TownRoutinesSnapshot.Empty);
        if (townRoutinesSlot is not null && savedTownRoutines is { IsEmpty: false })
            townRoutinesSlot.Save(TownRoutinesSnapshot.Empty);
        savedTownRoutines = TownRoutinesSnapshot.Empty;
    }

    private static bool RoutinesSnapshotEqual(TownRoutinesSnapshot? left, TownRoutinesSnapshot? right) =>
        TownRoutinesSnapshot.ContentEquals(left, right);

    /// <summary>Live readout for <c>craft.people.inspect</c>: full breakdown of one resolved resident plus live sim/doorway/clip state and <see cref="RustyWorlds.Days.Reasons.Explain"/> (#13114).</summary>
    private string InspectPersonReadout(string query, string townName)
    {
        if (!worldBuilt) return "no world";
        if (ResolveTownForPeople(townName) is not TownSite site) return $"No town '{townName}'.";
        TownRoster roster = townPeople?.ActiveSite == site && townPeople.ActiveRoster is TownRoster activeRoster
            ? activeRoster
            : ResolvePeople(site);
        if (roster.FindByQuery(query) is not PersonRecord person)
            return $"No resident matching '{query}' in {roster.SettlementKey} ({roster.People.Count} residents).";

        string garments = person.Look.GarmentSlots.Count == 0
            ? "none"
            : string.Join(", ", person.Look.GarmentSlots.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => $"{kv.Key}={kv.Value}"));

        ActivePersonDebugSnapshot? liveState = townPeople is not null
            && townPeople.ActiveSite == site
            && townPeople.TryGetDebugSnapshot(person.Id, out ActivePersonDebugSnapshot active)
            ? active
            : null;
        PersonPresenceDebugState? presenceState = peoplePresence is not null
            && peoplePresence.TryGetDebugState(person.Id, out PersonPresenceDebugState body)
            ? body
            : null;
        string liveLines = PeopleDebugOverlays.FormatLiveInspectLines(liveState, presenceState);
        string noticingLine = noticing is not null ? $"\n{noticing.InspectPersonLines(person.Id)}" : string.Empty;
        string daysExplain = string.Empty;
        if (townPeople is not null && ReferenceEquals(townPeople.ActiveSite, site))
        {
            List<RustyWorlds.Developing.IExplains> extra = [];
            if (noticing is not null)
            {
                Func<RustyWorlds.Actors.ActorId, string?> holderFor = actorId =>
                    townPeople.FindByActor(actorId) is Townsperson tp
                        ? Modules.Noticing.WanderingNoticingIds.PersonHolderId(tp.Person.Id)
                        : null;
                extra.Add(noticing.CreateSenseExplainer(holderFor));
                extra.Add(noticing.CreateKnowledgeExplainer(holderFor));
            }
            string explained = townPeople.ExplainPerson(person.Id, () => actors.Started ? actors.Player : RustyWorlds.Actors.ActorId.Nobody, extra);
            if (!string.IsNullOrWhiteSpace(explained))
                daysExplain = $"\n--- People's Days (Reasons.Explain) ---\n{explained}";
        }

        return string.Create(CultureInfo.InvariantCulture,
            $"id={person.Id.ShortHex} origin={person.Origin} town={person.SettlementKey} slot={person.SlotKey}\n" +
            $"name={person.FullName} household={person.HouseholdId} ({person.HouseholdKind}) gender={person.Gender} age={PeopleCatalog.AgeBandName(person.AgeBand)}\n" +
            $"role={person.RoleId} schedule={person.ScheduleId} wealth={person.Wealth} shading={person.Shading} tradition={person.TraditionId}\n" +
            $"home={person.Home.Key} ({person.Home.ContainerKey}/{person.Home.KitPiece ?? "none"}) work={(person.Work?.Key ?? "none")}\n" +
            $"traits=[{string.Join(", ", person.TraitTags)}] nudges=(evening={person.EveningSocialNudge:+0.00;-0.00;0.00}, devotional={person.DevotionalNudge:+0.00;-0.00;0.00})\n" +
            $"look={person.Look.ProfileId} archetype={person.Look.ArchetypeId} skinMode={person.Look.SkinMode} irisPx={person.Look.IrisPx} " +
            $"height={person.Look.HeightMetres:F3}m ageParam={person.Look.AgeParam:F3} muscle={person.Look.MuscleParam:F3} fat={person.Look.FatParam:F3}\n" +
            $"colours=(skin={person.Look.SkinTone}, hair={person.Look.HairColour}, eyes={person.Look.EyeColour}, palette={person.Look.PaletteId}:{person.Look.AccentColour})\n" +
            $"garments=[{garments}] tags=[{string.Join(", ", person.Look.WardrobeTags)}] recipeSeed={person.RecipeSeed:x16}\n" +
            $"{liveLines}{noticingLine}{daysExplain}");
    }
}
