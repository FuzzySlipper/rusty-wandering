using System.Globalization;
using System.Numerics;
using System.Text;
using CraftSurvive.Game.Modules.Debugging;
using CraftSurvive.Game.Modules.People;
using CraftSurvive.Game.Modules.Sky;
using CraftSurvive.Game.Modules.Towns;
using CraftSurvive.Game.Modules.Weather;
using CraftSurvive.Game.Modules.World;
using CraftSurvive.Game.Modules.WorldGen;
using Rusty.Engine;

namespace CraftSurvive.Game;

/// <summary>
/// Deterministic lazy human residents for walked settlements (#11637): loads <see cref="TownCulture"/> and
/// <see cref="PeopleCatalog"/> once from staged product content, resolves any settlement's roster on demand from the world
/// seed and its stood <see cref="TownSite"/>, and exposes live census/inspection debug commands.
/// </summary>
public sealed partial class CraftSurviveProduct
{
    private const string CultureCatalogPath = "culture/catalog.json";
    private const float TrailTravellerReachMetres = 160f;
    private const string TrailPresenceKey = "overworld:trails";

    private readonly TownCulture townCulture;
    private readonly PeopleCatalog peopleCatalog;
    private PeopleLedgerStore peopleLedger = null!;
    private TownPeopleSim? townPeople;
    private PeoplePresence? peoplePresence;
    private PeoplePortraitView? peoplePortrait;
    private IReadOnlyList<ResolvedNotable>? worldNotables;
    private TownSite? cachedKeeperSite;
    private TownRoster? cachedKeeperRoster;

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

    /// <summary>Resolves one stood town's human population lazily from the current world seed and prunes stale ledger slots.</summary>
    private TownRoster ResolvePeople(TownSite site)
    {
        ulong worldSeed = unchecked((ulong)worlds.Current.Map.Configuration.Seed);
        (string valley, ValleyGeography geography) = ValleyOf(site.Settlement);
        TownRoster roster = TownPopulation.Resolve(worldSeed, site, townContent, valley, townCulture, peopleCatalog, geography);
        peopleLedger.ReconcileTown(roster);
        return roster;
    }

    /// <summary>
    /// Builds the current-world target resolver passed to <see cref="PeopleLedgerStore.Start"/> (#11638) so stale slots,
    /// renamed settlements, and retired notables are pruned immediately on load without eagerly standing untouched towns.
    /// </summary>
    private Func<PersonOrigin, PersonId, bool> CreateLoadedLedgerResolver()
    {
        Dictionary<string, WalkedPlace>? placesByKey = null;
        Dictionary<string, WalkedPlace> Places()
        {
            if (placesByKey is not null) return placesByKey;
            placesByKey = new Dictionary<string, WalkedPlace>(StringComparer.Ordinal);
            foreach (WalkedPlace place in walkedPlaces.All)
                placesByKey.TryAdd(place.Site.Key, place);
            return placesByKey;
        }

        return PeopleLedgerStore.CreateTargetResolver(
            hasSettlement: settlementKey => Places().ContainsKey(settlementKey),
            resolveTownResidentIds: settlementKey =>
            {
                if (!Places().TryGetValue(settlementKey, out WalkedPlace? place)) return null;
                if (StandTown(place) is not TownSite site) return null;
                ulong worldSeed = unchecked((ulong)worlds.Current.Map.Configuration.Seed);
                (string valley, ValleyGeography geography) = ValleyOf(site.Settlement);
                TownRoster roster = TownPopulation.Resolve(worldSeed, site, townContent, valley, townCulture, peopleCatalog, geography);
                return new HashSet<PersonId>(roster.People.Select(p => p.Id));
            },
            resolveNotableIds: () => new HashSet<PersonId>(ResolveWorldNotables().Select(n => n.Notable.Id)));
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
            });
        townPeople = new TownPeopleSim(townContent, peopleCatalog, nav, TownGroundAt);
        peoplePresence = new PeoplePresence(engine, world => frame.ToLocal(world), peopleCatalog.Archetypes, peopleCatalog.Animations);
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
        TrailNetwork? trails = worlds.Current.Map.Scale.Continental ? TrailNetwork.For(worlds.Current.Map) : null;
        worldNotables = WorldNotables.ResolveAll(worldSeed, walked, peopleCatalog, trails);
        return worldNotables;
    }

    /// <summary>Resolves the real <see cref="PersonRecord"/> keeping a named service in <paramref name="site"/> (#11642).</summary>
    private PersonRecord? ResolveServiceKeeper(TownSite site, string service)
    {
        if (!ReferenceEquals(cachedKeeperSite, site) || cachedKeeperRoster is null)
        {
            cachedKeeperSite = site;
            cachedKeeperRoster = ResolvePeople(site);
        }

        return WorldNotables.ResolveServiceKeeper(cachedKeeperRoster, service);
    }

    /// <summary>Synchronizes the 3D <see cref="CharacterLod.Medium"/> parahuman portrait with the open town conversation (#11642).</summary>
    private void SyncPeoplePortrait()
    {
        if (peoplePortrait is null) return;
        if (!town.Open || town.Selected is not PlacedService selected || town.Site is not TownSite site || player.InSeparateSpace)
        {
            peoplePortrait.Hide(player.ViewCamera);
            return;
        }

        PersonRecord? keeper = ResolveServiceKeeper(site, selected.Service);
        peoplePortrait.Show(peoplePresence, keeper, town.IsTalking, player.ViewCamera);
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
        if (townPeople is null) return;
        TownSite? active = player.InSeparateSpace ? null : townPresence?.Site;
        object collisionRevision = (terrain.EditRevision, terrain.StaticCollisionRevision, frame.Origin, terrain.WaterRevision);
        IReadOnlyList<ResolvedNotable> notables = ResolveWorldNotables();
        townPeople.Update(
            active,
            ResolvePeople,
            peopleLedger.Ledger,
            conditions.Time,
            weather.Here.Channels,
            player.WorldFeetPosition,
            collisionRevision,
            deltaSeconds,
            notables: notables,
            residencyRevision: terrain.ResidencyRevision,
            pendingResidencyAdmissions: terrain.PendingResidencyAdmissions);
    }

    /// <summary>Synchronizes <see cref="PeoplePresence"/> and 3D portraits once per rendered frame (#11641, #11666).</summary>
    private void SyncTownPeoplePresence()
    {
        if (townPeople is null) return;
        IReadOnlyList<ResolvedNotable> notables = ResolveWorldNotables();
        IReadOnlyList<ActiveTownPersonSnapshot> townVisible = townPeople.VisiblePeople();
        IReadOnlyList<ActiveTownPersonSnapshot> trailVisible = player.InSeparateSpace
            ? []
            : WorldNotables.TrailTravellersNear(
                notables,
                unchecked((ulong)worlds.Current.Map.Configuration.Seed),
                conditions.Time,
                peopleLedger.Ledger,
                player.WorldFeetPosition,
                TrailTravellerReachMetres,
                TownGroundAt,
                peopleCatalog);
        IReadOnlyList<ActiveTownPersonSnapshot> combined = trailVisible.Count == 0
            ? townVisible
            : townVisible.Count == 0 ? trailVisible : [.. townVisible, .. trailVisible];
        string? presenceKey = townPeople.ActiveSite?.Key ?? (combined.Count > 0 ? TrailPresenceKey : null);
        peoplePresence?.Sync(presenceKey, combined, player.WorldFeetPosition);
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
        peoplePortrait?.Hide(player.ViewCamera);
        townPeople?.Release();
        peoplePresence?.ReleaseTown();
        cachedKeeperSite = null;
        cachedKeeperRoster = null;
    }

    private void DisposeTownPeople()
    {
        peoplePortrait?.Dispose();
        peoplePortrait = null;
        townPeople?.Release();
        townPeople = null;
        peoplePresence?.Dispose();
        peoplePresence = null;
        worldNotables = null;
        cachedKeeperSite = null;
        cachedKeeperRoster = null;
    }

    /// <summary>Live readout for <c>craft.people.live</c> (#11640): active-town walkers, anchored/indoors counts, and nav stats.</summary>
    private string PeopleLiveReadout(string filter) =>
        !worldBuilt || townPeople is null ? "no world" : townPeople.LiveReadout(filter);

    /// <summary>Creates the People domain debug overlay layers to register with <see cref="DebugOverlayHost"/> (#11668).</summary>
    private IReadOnlyList<IDebugOverlayLayer> CreatePeopleDebugOverlays() =>
        PeopleDebugOverlays.CreateLayers(
            () => townPeople,
            () => worldBuilt && worlds.Current.Map.Scale.Continental ? TrailNetwork.For(worlds.Current.Map) : null,
            () => worldBuilt ? ResolveWorldNotables() : [],
            () => worldBuilt ? unchecked((ulong)worlds.Current.Map.Configuration.Seed) : 0UL,
            () => worldBuilt ? conditions.Time : WorldClock.Start,
            () => worldBuilt ? peopleLedger.Ledger : null,
            TownGroundAt,
            peopleCatalog);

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
                Vector3 pos = snap.State == TownPersonState.IndoorsOffStage
                    ? new Vector3((float)snap.DoorAnchor.WorldPos.X, (float)snap.DoorAnchor.WorldPos.Y + 1.1f, (float)snap.DoorAnchor.WorldPos.Z)
                    : snap.WorldPos + new Vector3(0f, 1.1f, 0f);
                return new ObserverFollowTarget(snap.Person.Id.ShortHex, $"{snap.Person.FullName} ({snap.Person.Id.ShortHex[..8]})", pos);
            }
        }

        ulong worldSeed = unchecked((ulong)worlds.Current.Map.Configuration.Seed);
        IReadOnlyList<ActiveTownPersonSnapshot> trails = WorldNotables.TrailTravellersNear(
            ResolveWorldNotables(), worldSeed, conditions.Time, peopleLedger.Ledger,
            player.WorldFeetPosition, TrailTravellerReachMetres, TownGroundAt, peopleCatalog);
        ActiveTownPersonSnapshot? traveller = trails
            .Where(t => t.Person.Id.ShortHex.StartsWith(needle, StringComparison.OrdinalIgnoreCase)
                || t.Person.FullName.Contains(needle, StringComparison.OrdinalIgnoreCase))
            .Cast<ActiveTownPersonSnapshot?>()
            .FirstOrDefault();
        if (traveller is ActiveTownPersonSnapshot onTrail)
        {
            return new ObserverFollowTarget(
                onTrail.Person.Id.ShortHex,
                $"{onTrail.Person.FullName} ({onTrail.Person.Id.ShortHex[..8]})",
                onTrail.WorldPos + new Vector3(0f, 1.1f, 0f));
        }

        return null;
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
            NotableWhereabouts where = WorldNotables.Locate(entry, worldSeed, time, peopleLedger.Ledger);
            string loc = where.Kind switch
            {
                NotableLocationKind.AtSettlement => $"at={where.SettlementKey}",
                NotableLocationKind.OnTrail when where.ActiveLeg is { } leg && where.TrailAt is { } pos =>
                    string.Create(CultureInfo.InvariantCulture,
                        $"trail={leg.RouteId} {(leg.ResolvedOnTrailNetwork ? "network" : "direct")} progress={pos.Progress:F2}@{pos.X:F0},{pos.Z:F0} pts={leg.Waypoints.Length}"),
                NotableLocationKind.OnTrail => $"trail={where.TrailLabel}",
                _ => "suppressed",
            };
            WorldNotable n = entry.Notable;
            sb.AppendLine(string.Create(CultureInfo.InvariantCulture,
                $"  {n.Id.ShortHex[..8]} {n.FullName} ({n.NotableId}) role={n.RoleId} shading={n.Shading} trad={n.TraditionId} " +
                $"look={n.Look.ProfileId} {(entry.Spec.Itinerant ? "itinerant" : "anchored")} {loc}"));
        }

        return sb.ToString().TrimEnd();
    }

    /// <summary>Live readout for <c>craft.people.ledger</c>: sparse entry counts and any diverged people.</summary>
    private string PeopleLedgerReadout()
    {
        if (!worldBuilt) return "no world";
        (bool present, int bytes) = peopleLedger.Probe();
        StringBuilder sb = new();
        sb.Append(string.Create(CultureInfo.InvariantCulture, $"{peopleLedger.Readout} stored={(present ? $"{bytes}B" : "absent(0B)")}"));
        foreach (PersonLedgerEntry entry in peopleLedger.Ledger.All)
        {
            sb.AppendLine();
            sb.Append($"  {entry.Id.ShortHex[..8]} origin={entry.Origin.Kind}({entry.Origin.SettlementKey ?? entry.Origin.NotableId ?? entry.Origin.RoleId})");
            if (entry.Vitals is { } v) sb.Append($" vitals={v.Kind}@d{v.Day}");
            if (entry.Location is { } l) sb.Append($" loc={l.Kind}({l.SettlementKey ?? l.RouteId ?? "off"})");
            if (entry.Identity is { } i) sb.Append($" id=({i.GivenName ?? "-"} {i.Surname ?? "-"}/{i.RoleId ?? "-"})");
            if (entry.Memory is { } m) sb.Append($" mem=(met={m.Met},delta={m.StandingDelta},tags={m.Tags?.Length ?? 0})");
        }

        return sb.ToString();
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
            roster, anchors, peopleCatalog, peopleLedger.Ledger, time, channels, PeopleShelterElapsed.Settled);

        int outdoors = activities.Count(a => a.Presence == PersonPresenceMode.Outdoors);
        int indoors = activities.Count(a => a.Presence == PersonPresenceMode.IndoorsOffStage);
        int suppressed = activities.Count(a => a.Presence == PersonPresenceMode.Suppressed);

        StringBuilder sb = new();
        sb.AppendLine(string.Create(CultureInfo.InvariantCulture,
            $"{roster.SettlementKey} at {WorldClock.Describe(time)} precip={channels.Precipitation:F2} cold={channels.Cold:F2} wind={channels.Wind:F2} " +
            $"anchors={anchors.All.Count} outdoors={outdoors} indoors={indoors} suppressed={suppressed}"));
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
            bool suppressed = peopleLedger.Ledger.IsHomeSlotSuppressed(person.Id, roster.SettlementKey);
            string delta = suppressed ? " [suppressed]" : peopleLedger.Ledger.TryGet(person.Id, out _) ? " [diff]" : "";
            sb.AppendLine(string.Create(CultureInfo.InvariantCulture,
                $"  {person.Id.ShortHex[..8]} {person.FullName} ({person.Gender.ToString().ToLowerInvariant()}/{PeopleCatalog.AgeBandName(person.AgeBand)}) " +
                $"role={person.RoleId} sched={person.ScheduleId} shading={person.Shading} trad={person.TraditionId} home={person.Home.Key} work={work} look={person.Look.ProfileId}/{person.Look.PaletteId}{delta}"));
        }

        return sb.ToString().TrimEnd();
    }

    /// <summary>Live readout for <c>craft.people.inspect</c>: full breakdown of one resolved resident plus live sim/doorway/clip state.</summary>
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

        string ledgerStatus = peopleLedger.Ledger.TryGet(person.Id, out PersonLedgerEntry? delta) && delta is not null
            ? $"vitals={delta.Vitals?.Kind.ToString() ?? "healthy"} loc={delta.Location?.Kind.ToString() ?? "home"} " +
              $"suppressed={peopleLedger.Ledger.IsHomeSlotSuppressed(person.Id, roster.SettlementKey)}"
            : "baseline (0 save bytes)";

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
            $"ledger={ledgerStatus}\n" +
            $"{liveLines}");
    }
}
