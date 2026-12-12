using System.Globalization;
using CraftSurvive.Game.Modules.Towns;
using CraftSurvive.Game.Modules.WorldGen;

namespace CraftSurvive.Game.Modules.People;

/// <summary>Analytical whereabouts of one world-scope notable on a given day (#11642).</summary>
internal enum NotableLocationKind
{
    Suppressed,
    AtSettlement,
    OnTrail,
}

/// <summary>Where a <see cref="WorldNotable"/> stands on one <c>WorldTime.Day</c> (#11642).</summary>
internal readonly record struct NotableWhereabouts(
    NotableLocationKind Kind,
    string? SettlementKey,
    string? TrailLabel);

/// <summary>One resolved world-scope notable and their deterministic itinerary (#11642).</summary>
internal sealed record ResolvedNotable(
    WorldNotable Notable,
    WorldNotableSpec Spec,
    string[] CircuitSettlementKeys);

/// <summary>
/// Resolves Wandering Years' world-scope notables and wandering fellow explorers lazily from
/// <c>content/game/people/notables.json</c> and the world's settlement list (#11642), evaluates their analytical
/// day-by-day settlement or trail position, projects visiting notables into active towns for <see cref="TownPeopleSim"/>,
/// and resolves service keepers from a town's <see cref="TownRoster"/>.
/// </summary>
internal static class WorldNotables
{
    private const int MaxExplorerCircuitStops = 4;

    /// <summary>Resolves all world-scope notables deterministically from world seed and walkable settlements.</summary>
    internal static IReadOnlyList<ResolvedNotable> ResolveAll(
        ulong worldSeed,
        IReadOnlyList<Settlement> settlements,
        PeopleCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(settlements);
        ArgumentNullException.ThrowIfNull(catalog);

        Settlement[] walkable = [.. settlements.Where(s => s.Walked).OrderBy(s => s.Key, StringComparer.Ordinal)];
        if (walkable.Length == 0) walkable = [.. settlements.OrderBy(s => s.Key, StringComparer.Ordinal)];
        Settlement? capital = walkable.FirstOrDefault(s => s.Capital)
            ?? walkable.FirstOrDefault(s => s.Kind == SettlementKind.Port)
            ?? walkable.FirstOrDefault();

        List<ResolvedNotable> resolved = new(catalog.Notables.Count);
        foreach (WorldNotableSpec spec in catalog.Notables)
        {
            PersonId id = TownPopulation.NotablePersonId(spec.Id);
            ulong recipeSeed = TownPopulation.NonZeroHash($"notable-recipe|{worldSeed}|{spec.Id}");
            PersonRoleSpec role = catalog.Roles[spec.RoleId];
            CulturalShadingSpec shading = catalog.Cultures.Shadings[spec.Shading];
            TraditionPeopleModifier? tradition = catalog.Cultures.Traditions.GetValueOrDefault(spec.TraditionId);

            string? homeKey = ResolveHomeKey(worldSeed, spec, walkable, capital);
            string[] circuit = spec.Itinerant
                ? BuildCircuit(worldSeed, spec, walkable, capital, homeKey)
                : (homeKey is not null ? [homeKey] : []);

            Wealth wealth = spec.HomeKind is SettlementKind.Port or SettlementKind.Town ? Wealth.Rich : Wealth.Comfortable;
            PersonLookSpec look = BuildNotableLook(recipeSeed, spec, role, shading, tradition, wealth, catalog.Looks);

            WorldNotable notable = new(
                spec.Id,
                id,
                spec.GivenName,
                spec.Surname,
                spec.Gender,
                spec.AgeBand,
                spec.RoleId,
                role.ScheduleId,
                spec.Shading,
                spec.TraditionId,
                spec.HomeKind,
                homeKey,
                look,
                recipeSeed);

            resolved.Add(new ResolvedNotable(notable, spec, circuit));
        }

        return resolved;
    }

    /// <summary>Evaluates a notable's analytical settlement or trail whereabouts on <paramref name="day"/>, respecting <see cref="PeopleLedger"/>.</summary>
    internal static NotableWhereabouts Locate(ResolvedNotable entry, ulong worldSeed, long day, PeopleLedger? ledger)
    {
        ArgumentNullException.ThrowIfNull(entry);
        PersonId id = entry.Notable.Id;

        if (ledger is not null && ledger.TryGet(id, out PersonLedgerEntry? diff) && diff is not null)
        {
            if (diff.Vitals?.Kind is PersonVitalKind.Dead or PersonVitalKind.Removed)
                return new(NotableLocationKind.Suppressed, null, null);

            if (diff.Location is PersonLocationDiff loc)
            {
                return loc.Kind switch
                {
                    PersonLocationKind.OffStage => new(NotableLocationKind.Suppressed, null, null),
                    PersonLocationKind.Travelling => new(NotableLocationKind.OnTrail, null, loc.RouteId ?? "trail"),
                    PersonLocationKind.Relocated => new(NotableLocationKind.AtSettlement, loc.SettlementKey, null),
                    _ => LocateAnalytical(entry, worldSeed, day),
                };
            }
        }

        return LocateAnalytical(entry, worldSeed, day);
    }

    /// <summary>
    /// Projects any notables currently present at <paramref name="site"/> on <paramref name="day"/> into
    /// <see cref="PersonRecord"/>s so <see cref="TownPeopleSim"/> and <see cref="PeoplePresence"/> walk and render
    /// them seamlessly alongside ordinary townsfolk.
    /// </summary>
    internal static IReadOnlyList<PersonRecord> VisitorsAt(
        TownSite site,
        TownAnchorSet anchors,
        IReadOnlyList<ResolvedNotable> notables,
        ulong worldSeed,
        long day,
        PeopleCatalog catalog,
        PeopleLedger? ledger)
    {
        ArgumentNullException.ThrowIfNull(site);
        ArgumentNullException.ThrowIfNull(anchors);
        ArgumentNullException.ThrowIfNull(notables);
        ArgumentNullException.ThrowIfNull(catalog);

        TownAnchor fallbackHome = anchors.ByKind(TownAnchorKind.InnDoor).FirstOrDefault()
            ?? anchors.ByKind(TownAnchorKind.HomeDoor).FirstOrDefault()
            ?? anchors.FallbackArrival;
        TownAnchor? fallbackWork = anchors.ByKind(TownAnchorKind.WorkPost).FirstOrDefault()
            ?? anchors.ByKind(TownAnchorKind.Counter).FirstOrDefault();

        List<PersonRecord> visiting = [];
        foreach (ResolvedNotable entry in notables)
        {
            NotableWhereabouts where = Locate(entry, worldSeed, day, ledger);
            if (where.Kind != NotableLocationKind.AtSettlement
                || !string.Equals(where.SettlementKey, site.Key, StringComparison.Ordinal))
                continue;

            WorldNotable n = entry.Notable;
            PersonRoleSpec role = catalog.Roles[n.RoleId];
            CulturalShadingSpec shading = catalog.Cultures.Shadings[n.Shading];
            TraditionPeopleModifier? tradition = catalog.Cultures.Traditions.GetValueOrDefault(n.TraditionId);
            double eveningNudge = shading.ScheduleNudges.EveningSocial + (tradition?.ScheduleNudges.EveningSocial ?? 0);
            double devotionalNudge = shading.ScheduleNudges.Devotional + (tradition?.ScheduleNudges.Devotional ?? 0);

            PersonAnchorRef homeRef = new(fallbackHome.Column, fallbackHome.Row, fallbackHome.Slot, "notable.lodging", "lodging", null, fallbackHome.Service);
            PersonAnchorRef? workRef = !entry.Spec.Itinerant && fallbackWork is not null
                ? new PersonAnchorRef(fallbackWork.Column, fallbackWork.Row, fallbackWork.Slot, "notable.post", "post", null, fallbackWork.Service)
                : null;

            visiting.Add(new PersonRecord(
                n.Id,
                PersonOriginKind.Notable,
                site.Key,
                $"notable:{n.NotableId}",
                n.GivenName,
                n.Surname,
                $"notable:{n.NotableId}",
                HouseholdKind.Boarding,
                n.Gender,
                n.AgeBand,
                n.RoleId,
                n.ScheduleId,
                n.Shading,
                n.TraditionId,
                site.Plan.Wealth,
                homeRef,
                workRef,
                role.TraitTags,
                eveningNudge,
                devotionalNudge,
                n.Look,
                n.RecipeSeed));
        }

        return visiting;
    }

    /// <summary>
    /// Resolves the deterministic <see cref="PersonRecord"/> keeping a named town service (<c>"inn"</c>,
    /// <c>"provisioner"</c>, etc.) so <see cref="TownModule"/> and <see cref="TownServices"/> bridge cleanly onto
    /// <c>Modules/People/</c> residents rather than legacy placeholder <c>towns/people.json</c> names (#11642).
    /// </summary>
    internal static PersonRecord? ResolveServiceKeeper(TownRoster roster, string service)
    {
        ArgumentNullException.ThrowIfNull(roster);
        if (string.IsNullOrWhiteSpace(service) || roster.People.Count == 0) return null;

        // 1. Exact match on a resident whose Work container matches service.<service> (e.g. service.inn, service.provisioner).
        string expectedContainer = "service." + service;
        PersonRecord? byWork = roster.People.FirstOrDefault(p =>
            p.Work is not null && string.Equals(p.Work.ContainerKey, expectedContainer, StringComparison.OrdinalIgnoreCase));
        if (byWork is not null) return byWork;

        // 2. Role affinity match for standard services.
        string[] preferredRoles = service switch
        {
            "inn" => ["innkeeper", "tavern-hand", "keeper"],
            "provisioner" => ["provisioner", "trader", "keeper", "merchant"],
            _ => [service, "keeper", "trader", "provisioner"],
        };
        foreach (string role in preferredRoles)
        {
            PersonRecord? byRole = roster.People.FirstOrDefault(p => string.Equals(p.RoleId, role, StringComparison.OrdinalIgnoreCase));
            if (byRole is not null) return byRole;
        }

        // 3. Deterministic fallback to the first resident in the settlement.
        return roster.People[0];
    }

    private static NotableWhereabouts LocateAnalytical(ResolvedNotable entry, ulong worldSeed, long day)
    {
        if (entry.CircuitSettlementKeys.Length == 0)
            return new(NotableLocationKind.Suppressed, null, null);

        if (!entry.Spec.Itinerant || entry.CircuitSettlementKeys.Length == 1)
            return new(NotableLocationKind.AtSettlement, entry.CircuitSettlementKeys[0], null);

        int stay = Math.Max(1, entry.Spec.StayDays);
        int transit = Math.Max(1, entry.Spec.TransitDays);
        int legDays = stay + transit;
        int totalCycleDays = legDays * entry.CircuitSettlementKeys.Length;
        int phaseOffset = (int)(TownPopulation.Hash($"notable-phase|{worldSeed}|{entry.Spec.Id}") % (ulong)totalCycleDays);
        int cycleDay = (int)(((day + phaseOffset) % totalCycleDays + totalCycleDays) % totalCycleDays);
        int legIndex = cycleDay / legDays;
        int dayInLeg = cycleDay % legDays;
        string fromKey = entry.CircuitSettlementKeys[legIndex];

        if (dayInLeg < stay)
            return new(NotableLocationKind.AtSettlement, fromKey, null);

        string toKey = entry.CircuitSettlementKeys[(legIndex + 1) % entry.CircuitSettlementKeys.Length];
        return new(NotableLocationKind.OnTrail, null, $"{fromKey} -> {toKey}");
    }

    private static string? ResolveHomeKey(ulong worldSeed, WorldNotableSpec spec, Settlement[] walkable, Settlement? capital)
    {
        if (walkable.Length == 0) return null;
        if (spec.PreferCapital && capital is not null) return capital.Key;

        Settlement[] matching = [.. walkable.Where(s => s.Kind == spec.HomeKind)];
        if (matching.Length > 0)
        {
            ulong h = TownPopulation.Hash($"notable-home|{worldSeed}|{spec.Id}");
            return matching[(int)(h % (ulong)matching.Length)].Key;
        }

        return capital?.Key ?? walkable[0].Key;
    }

    private static string[] BuildCircuit(ulong worldSeed, WorldNotableSpec spec, Settlement[] walkable, Settlement? capital, string? homeKey)
    {
        List<string> stops = [];
        if (homeKey is not null) stops.Add(homeKey);
        if (capital is not null && !stops.Contains(capital.Key, StringComparer.Ordinal))
            stops.Add(capital.Key);

        Settlement[] ranked = [.. walkable
            .Where(s => !stops.Contains(s.Key, StringComparer.Ordinal))
            .OrderBy(s => TownPopulation.Hash($"notable-stop|{worldSeed}|{spec.Id}|{s.Key}"))];

        foreach (Settlement s in ranked)
        {
            if (stops.Count >= MaxExplorerCircuitStops) break;
            stops.Add(s.Key);
        }

        return [.. stops];
    }

    private static PersonLookSpec BuildNotableLook(
        ulong seed,
        WorldNotableSpec spec,
        PersonRoleSpec role,
        CulturalShadingSpec shading,
        TraditionPeopleModifier? tradition,
        Wealth wealth,
        PeopleLooksConfig looks)
    {
        HashSet<string> tags = new(role.WardrobeTags, StringComparer.OrdinalIgnoreCase);
        foreach (string t in shading.WardrobeTags) tags.Add(t);
        if (tradition is not null)
            foreach (string t in tradition.WardrobeTags) tags.Add(t);

        LookProfileSpec profile = looks.Profiles.Values
            .Where(p => p.Genders.Contains(spec.Gender))
            .OrderByDescending(p => p.MatchTags.Count(t => tags.Contains(t)) + (p.Wealths.Contains(wealth) ? 1 : 0))
            .ThenBy(p => p.Id, StringComparer.Ordinal)
            .First();

        string[] palettePool = [.. (tradition?.PaletteBias ?? []).Concat(shading.PaletteBias).Distinct(StringComparer.Ordinal)];
        if (palettePool.Length == 0) palettePool = [.. looks.Palettes.Keys.Order(StringComparer.Ordinal)];
        string paletteId = palettePool[(int)(TownPopulation.Hash($"notable-pal|{seed}") % (ulong)palettePool.Length)];
        string accentColour = looks.Palettes[paletteId];

        double height = profile.HeightRange.Sample(TownPopulation.Unit($"notable-h|{seed}"));
        double age = looks.AgeRanges[spec.AgeBand].Sample(TownPopulation.Unit($"notable-a|{seed}"));
        double muscle = profile.MuscleRange.Sample(TownPopulation.Unit($"notable-m|{seed}"));
        double fat = profile.FatRange.Sample(TownPopulation.Unit($"notable-f|{seed}"));

        string skin = shading.SkinTones[(int)(TownPopulation.Hash($"notable-skin|{seed}") % (ulong)shading.SkinTones.Length)];
        string hair = PickWeighted(shading.HairColours, TownPopulation.Unit($"notable-hair|{seed}"));
        string eyes = PickWeighted(shading.EyeColours, TownPopulation.Unit($"notable-eye|{seed}"));

        return new PersonLookSpec(
            profile.Id,
            profile.ArchetypeId,
            looks.SkinMode,
            looks.IrisPx,
            Math.Round(height, 3),
            Math.Round(age, 3),
            Math.Round(muscle, 3),
            Math.Round(fat, 3),
            skin,
            hair,
            eyes,
            paletteId,
            accentColour,
            profile.GarmentSlots,
            [.. tags.Order(StringComparer.Ordinal)]);
    }

    private static string PickWeighted(IReadOnlyDictionary<string, double> weights, double unit)
    {
        double total = weights.Values.Sum();
        double target = Math.Clamp(unit, 0, 0.999999) * total;
        double acc = 0;
        string last = "";
        foreach ((string key, double w) in weights.OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            last = key;
            acc += w;
            if (target <= acc) return key;
        }

        return last;
    }
}
