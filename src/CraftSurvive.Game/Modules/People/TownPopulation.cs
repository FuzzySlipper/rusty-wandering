using System.Globalization;
using CraftSurvive.Game.Modules.Towns;
using CraftSurvive.Game.Modules.WorldGen;
using RustyWorlds.Residents;
using WorldsBuilding = RustyWorlds.Towns.Building;
using WorldsGoodFor = RustyWorlds.Towns.GoodFor;
using WorldsRoomFor = RustyWorlds.Towns.RoomFor;

namespace CraftSurvive.Game.Modules.People;

/// <summary>
/// Pure deterministic lazy town population resolver (#11637): composes a settlement's <see cref="TownPlan"/> building
/// containers with <see cref="TownCulture"/>, <see cref="TownWealth"/>, and <see cref="PeopleCatalog"/> on demand, with
/// zero world-creation resident baking and zero save bytes for untouched towns.
/// <list type="bullet">
/// <item>Every draw uses keyed hashing (<see cref="Hash"/> / <see cref="Unit"/>), so residents in one building never consume
/// another building's RNG stream and <c>#11407</c> block swaps preserve existing residents' <see cref="PersonId"/>s.</item>
/// <item>Adult residents draw on <c>{col},{row}/{slot}/{adultIdx}</c>. Children draw on a separate keyed
/// <c>{col},{row}/{slot}/child/{childIdx}</c> stream so turning children on later never shifts adult counts or IDs.</item>
/// </list>
/// </summary>
internal static class TownPopulation
{
    private const ulong FnvOffsetBasis = 14695981039346656037UL;
    private const ulong FnvPrime = 1099511628211UL;
    private const ulong MixFirst = 0xBF58476D1CE4E5B9UL;
    private const ulong MixSecond = 0x94D049BB133111EBUL;

    // Baseline adult age distribution resolved independently of job assignment so a resident's age, gender, and name
    // stay invariant across TownDevelopment block swaps (#11407, #11708).
    private static readonly IReadOnlyDictionary<PersonAgeBand, double> DefaultAdultAgeWeights = new Dictionary<PersonAgeBand, double>
    {
        [PersonAgeBand.YoungAdult] = 0.28,
        [PersonAgeBand.Adult] = 0.37,
        [PersonAgeBand.MiddleAged] = 0.24,
        [PersonAgeBand.Elder] = 0.11,
    };

    private const double MinParam = 0.0, MaxParam = 1.0;
    private const double MinHeightMetres = 1.40, MaxHeightMetres = 2.05;
    private const int MaximumTraitsPerPerson = 2;

    /// <summary>Canonical durable <see cref="PersonId"/> for one deterministic town slot.</summary>
    internal static PersonId TownSlotId(string settlementKey, string slotKey) =>
        new(NonZeroHash($"person|town|{settlementKey}|{slotKey}"));

    /// <summary>Canonical durable <see cref="PersonId"/> for one world-scope notable individual.</summary>
    internal static PersonId NotablePersonId(string notableId) =>
        new(NonZeroHash($"person|notable|{notableId}"));

    /// <summary>Canonical slot key for an adult resident at index <paramref name="adultIndex"/> in a building container.</summary>
    internal static string AdultSlotKey(int column, int row, string buildingSlot, int adultIndex) =>
        string.Create(CultureInfo.InvariantCulture, $"{column},{row}/{buildingSlot}/{adultIndex}");

    /// <summary>Canonical slot key for a child resident (separate keyed stream; never shifts adult IDs).</summary>
    internal static string ChildSlotKey(int column, int row, string buildingSlot, int childIndex) =>
        string.Create(CultureInfo.InvariantCulture, $"{column},{row}/{buildingSlot}/child/{childIndex}");

    /// <summary>Resolves the deterministic human population of a stood <see cref="TownSite"/>.</summary>
    internal static TownRoster Resolve(
        ulong worldSeed,
        TownSite site,
        TownContent townContent,
        string valley,
        TownCulture culture,
        PeopleCatalog catalog,
        ValleyGeography geography = ValleyGeography.None) =>
        Resolve(worldSeed, site.Settlement, site.Plan, townContent, valley, culture, catalog, geography);

    /// <summary>
    /// Resolves the deterministic human population of a settlement from its <see cref="TownPlan"/>,
    /// usable both live in-game and offline in Studio's golden-seed People census preview.
    /// </summary>
    internal static TownRoster Resolve(
        ulong worldSeed,
        Settlement settlement,
        TownPlan plan,
        TownContent townContent,
        string valley,
        TownCulture culture,
        PeopleCatalog catalog,
        ValleyGeography geography = ValleyGeography.None)
    {
        ArgumentNullException.ThrowIfNull(settlement);
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(townContent);
        ArgumentNullException.ThrowIfNull(culture);
        ArgumentNullException.ThrowIfNull(catalog);

        string valleyShading = ValleyRegion.PrimaryShading(valley, geography);
        SettlementPopulationSpec settlementSpec = catalog.Settlements.Settlements[settlement.Kind];
        double fortuneScale = catalog.Settlements.FortuneDensity[plan.Fortune];
        double wealthScale = settlementSpec.WealthMultipliers[plan.Wealth];

        List<PendingHousehold> households = [];
        List<PendingResident> residents = [];
        List<PendingResident> children = [];
        List<PendingWorkPost> workPosts = [];

        // 1. Walk every cell and building/work-anchor container in deterministic (column, row, slot) order.
        foreach ((int column, int row, PlanCell cell) in plan.All().OrderBy(item => item.Column).ThenBy(item => item.Row))
        {
            TownBlock block = townContent.Variants[cell.Variant];
            Wealth blockWealth = TownWealth.At(plan.Wealth, block);
            string blockKey = string.Create(CultureInfo.InvariantCulture, $"{settlement.Key}|block:{column},{row}");

            foreach (BlockBuilding building in block.Buildings.OrderBy(b => b.Slot, StringComparer.Ordinal))
            {
                string fill = plan.Fills.TryGetValue((column, row, building.Slot), out string? chosen) ? chosen : "";
                string containerKey = ResolveBuildingContainerKey(building, fill, catalog.Settlements.Containers);
                if (!catalog.Settlements.Containers.TryGetValue(containerKey, out BuildingContainerSpec? container))
                    continue;

                PersonAnchorRef anchor = new(column, row, building.Slot, containerKey, building.Type, fill.Length > 0 ? fill : null, building.Service);
                string buildingKey = string.Create(CultureInfo.InvariantCulture, $"{settlement.Key}|{column},{row}/{building.Slot}");

                // Housing container: draws household shading from the valley/settlement profile (decoupled from religion,
                // #11726), then draws religious/folk tradition under the banquet approach with optional soft affinity.
                if (container.Housing.Kind != HouseholdKind.None && container.Housing.MaxHousehold > 0)
                {
                    string shading = ValleyRegion.DrawHouseholdShading(
                        worldSeed, buildingKey, settlement.Kind, settlement.Capital, valley, geography, catalog.Cultures.MixedWeights);
                    CulturalShadingSpec shadingSpec = catalog.Cultures.Shadings[shading];
                    CultureBuilding cultureBuilding = TownCulture.Classify(building);
                    CultureTradition tradition = culture.Draw(settlement.Kind, valley, blockKey, buildingKey, cultureBuilding, geography, shading);

                    int count = DrawHouseholdSize(worldSeed, buildingKey, container.Housing, fortuneScale * wealthScale);
                    if (count > 0)
                    {
                        HouseholdKind householdKind = container.Housing.Kind == HouseholdKind.Family
                            && count > 1
                            && Unit($"{worldSeed}|{buildingKey}|boarding") < container.Housing.BoardingChance
                                ? HouseholdKind.Boarding
                                : container.Housing.Kind;

                        string sharedSurname = Pick(shadingSpec.Surnames, Unit($"{worldSeed}|{buildingKey}|surname"));
                        string householdId = string.Create(CultureInfo.InvariantCulture, $"{settlement.Key}|{column},{row}/{building.Slot}");
                        List<PersonId> memberIds = new(count);
                        HashSet<string> usedHouseholdGivenNames = new(StringComparer.OrdinalIgnoreCase);

                        for (int adultIndex = 0; adultIndex < count; adultIndex++)
                        {
                            string slotKey = AdultSlotKey(column, row, building.Slot, adultIndex);
                            PersonId id = TownSlotId(settlement.Key, slotKey);
                            memberIds.Add(id);

                            string memberKey = $"{worldSeed}|{settlement.Key}|{slotKey}";
                            string memberShading = householdKind == HouseholdKind.Family
                                ? shading
                                : ValleyRegion.DrawHouseholdShading(
                                    worldSeed, memberKey, settlement.Kind, settlement.Capital, valley, geography, catalog.Cultures.MixedWeights);
                            CulturalShadingSpec memberShadingSpec = catalog.Cultures.Shadings[memberShading];
                            string surname = householdKind == HouseholdKind.Family
                                ? sharedSurname
                                : Pick(memberShadingSpec.Surnames, Unit($"{memberKey}|surname"));

                            // Resolve intrinsic adult identity from the slot itself so a block swap elsewhere in town
                            // never mutates a surviving resident's gender, age band, or given name (#11407, #11708).
                            PersonGender gender = Unit($"{memberKey}|gender") < 0.5 ? PersonGender.Female : PersonGender.Male;
                            PersonAgeBand ageBand = WeightedPick(DefaultAdultAgeWeights, Unit($"{memberKey}|age-band"));
                            string[] givenPool = gender == PersonGender.Female ? memberShadingSpec.FemaleNames : memberShadingSpec.MaleNames;
                            string givenName = PickDistinct(givenPool, Unit($"{memberKey}|given-name"), usedHouseholdGivenNames);

                            residents.Add(new PendingResident(
                                id,
                                slotKey,
                                memberKey,
                                householdId,
                                householdKind,
                                givenName,
                                surname,
                                gender,
                                ageBand,
                                memberShading,
                                tradition.Id,
                                blockWealth,
                                anchor));
                        }

                        // Draw children after the adults have claimed their names. Keep the
                        // children's stream out of the entire employment pass, including live-ins.
                        if (householdKind == HouseholdKind.Family)
                        {
                            int childCount = ChildBand.HouseholdCount(Unit($"{worldSeed}|{buildingKey}|children"));
                            for (int i = 0; i < childCount; i++)
                            {
                                string slotKey = ChildSlotKey(column, row, building.Slot, i);
                                PersonId id = TownSlotId(settlement.Key, slotKey);
                                memberIds.Add(id);
                                string key = $"{worldSeed}|{settlement.Key}|{slotKey}";
                                PersonGender gender = Unit($"{key}|gender") < 0.5 ? PersonGender.Female : PersonGender.Male;
                                var names = gender == PersonGender.Female ? shadingSpec.FemaleNames : shadingSpec.MaleNames;
                                string given = PickDistinct(names, Unit($"{key}|given-name"), usedHouseholdGivenNames);
                                children.Add(new(id, slotKey, key, householdId, householdKind, given, sharedSurname,
                                    gender, PersonAgeBand.Child, shading, tradition.Id, blockWealth, anchor));
                            }
                        }

                        households.Add(new PendingHousehold(
                            householdId,
                            anchor,
                            householdKind,
                            sharedSurname,
                            tradition.Id,
                            shading,
                            [.. memberIds]));
                    }
                }

                // Building workplace posts (innkeeper, provisioner, butcher, dry-goods-keeper, millwright, crofter, etc.).
                AddWorkPosts(worldSeed, settlement.Key, anchor, container.WorkPosts, fortuneScale, workPosts);
            }

            // Open work-anchor blocks without building slots (quay, garden).
            string blockContainerKey = $"block.{block.Role}";
            if (catalog.Settlements.Containers.TryGetValue(blockContainerKey, out BuildingContainerSpec? blockContainer)
                && blockContainer.WorkPosts.Length > 0)
            {
                PersonAnchorRef blockAnchor = new(column, row, block.Role, blockContainerKey, block.Role, null, null);
                AddWorkPosts(worldSeed, settlement.Key, blockAnchor, blockContainer.WorkPosts, fortuneScale, workPosts);
            }
        }

        // 2. Assign workplace posts to residents:
        //    (a) Preserve exact-building live-in keeper rules first so residents living inside a shop/inn/office keep their own building.
        //    (b) Draw eligible workers for remaining open posts and route their building/post placement through WorkplaceMatcher (#13442).
        HashSet<PersonId> claimed = [];
        List<PendingResident> matcherWorkers = [];
        Dictionary<string, PendingResident> workerByHex = new(StringComparer.Ordinal);
        foreach (PendingWorkPost post in workPosts)
        {
            if (!post.PrefersLiveIn) continue;
            PendingResident? liveIn = residents.FirstOrDefault(r =>
                !claimed.Contains(r.Id)
                && r.Home.Column == post.Anchor.Column
                && r.Home.Row == post.Anchor.Row
                && string.Equals(r.Home.Slot, post.Anchor.Slot, StringComparison.Ordinal));
            if (liveIn is null) continue;

            claimed.Add(liveIn.Id);
            liveIn.AssignedRoleId = post.RoleId;
            liveIn.AssignedWork = post.Anchor;
            post.AssigneeId = liveIn.Id;
        }

        foreach (PendingWorkPost post in workPosts)
        {
            if (post.AssigneeId is not null) continue;
            PendingResident? assignee = PickBestUnassignedResident(worldSeed, post, catalog, residents, claimed);
            if (assignee is null) continue;

            claimed.Add(assignee.Id);
            assignee.AssignedRoleId = post.RoleId;
            if (TownWorkplaces.GoodKeyForRole(post.RoleId) is null)
            {
                // Non-workplace trades (e.g. chapel caretaker rolling 'townsfolk') stay directly anchored to their post.
                assignee.AssignedWork = post.Anchor;
                post.AssigneeId = assignee.Id;
            }
            else
            {
                matcherWorkers.Add(assignee);
                workerByHex[assignee.Id.ShortHex] = assignee;
            }
        }

        if (matcherWorkers.Count > 0)
            AssignOpenPostsViaWorkplaceMatcher(workPosts, matcherWorkers, workerByHex, catalog);

        List<WorkPostRecord> resolvedPosts = new(workPosts.Count);
        foreach (PendingWorkPost post in workPosts)
            resolvedPosts.Add(new WorkPostRecord(post.Id, post.Anchor, post.RoleId, post.PrefersLiveIn, post.AssigneeId));

        // 3. Fill any remaining unassigned adults from the settlement kind's role budget (+ Capital / Farmed bonuses).
        Dictionary<string, double> fallbackRoles = BuildFallbackRoleWeights(settlement, settlementSpec);
        List<PersonRecord> resolvedPeople = new(residents.Count);
        foreach (PendingResident r in residents)
        {
            string roleId = r.AssignedRoleId ?? PickFallbackRole(fallbackRoles, catalog, r);
            PersonRoleSpec role = catalog.Roles[roleId];
            resolvedPeople.Add(ComposePerson(worldSeed, settlement.Key, r, role, catalog));
        }

        foreach (PendingResident child in children)
            resolvedPeople.Add(ComposePerson(worldSeed, settlement.Key, child, catalog.Roles[ChildBand.Role], catalog));

        HouseholdRecord[] resolvedHouseholds = [.. households.Select(h =>
            new HouseholdRecord(h.Id, settlement.Key, h.Home, h.Kind, h.Surname, h.TraditionId, h.Shading, h.Members))];

        return new TownRoster(
            worldSeed,
            settlement.Key,
            settlement.Name,
            settlement.Kind,
            valley,
            plan.Wealth,
            plan.Fortune,
            resolvedHouseholds,
            resolvedPeople,
            resolvedPosts)
        {
            ValleyShading = valleyShading,
            Geography = geography,
        };
    }

    private static PersonRecord ComposePerson(
        ulong worldSeed,
        string settlementKey,
        PendingResident r,
        PersonRoleSpec role,
        PeopleCatalog catalog)
    {
        CulturalShadingSpec shading = catalog.Cultures.Shadings[r.Shading];
        catalog.Cultures.Traditions.TryGetValue(r.TraditionId, out TraditionPeopleModifier? traditionMod);

        // Combine role, shading, and optional tradition wardrobe tags & schedule nudges.
        HashSet<string> mergedTags = new(StringComparer.Ordinal);
        foreach (string tag in role.WardrobeTags) mergedTags.Add(tag);
        foreach (string tag in shading.WardrobeTags) mergedTags.Add(tag);
        if (traditionMod is not null)
            foreach (string tag in traditionMod.WardrobeTags) mergedTags.Add(tag);
        string[] wardrobeTags = [.. mergedTags.Order(StringComparer.Ordinal)];

        string[] traitTags = PickTraits(role.TraitTags, r.MemberKey);

        double eveningSocial = shading.ScheduleNudges.EveningSocial + (traditionMod?.ScheduleNudges.EveningSocial ?? 0d);
        double devotional = shading.ScheduleNudges.Devotional + (traditionMod?.ScheduleNudges.Devotional ?? 0d);

        PersonLookSpec look = ResolveLook(r.MemberKey, r.Gender, r.AgeBand, r.Wealth, role, shading, traditionMod, wardrobeTags, catalog.Looks);
        ulong recipeSeed = NonZeroHash($"parahuman|{worldSeed}|{settlementKey}|{r.SlotKey}");

        return new PersonRecord(
            r.Id,
            PersonOriginKind.TownSlot,
            settlementKey,
            r.SlotKey,
            r.GivenName,
            r.Surname,
            r.HouseholdId,
            r.HouseholdKind,
            r.Gender,
            r.AgeBand,
            role.Id,
            role.ScheduleId,
            r.Shading,
            r.TraditionId,
            r.Wealth,
            r.Home,
            r.AssignedWork,
            traitTags,
            eveningSocial,
            devotional,
            look,
            recipeSeed);
    }

    private static PersonLookSpec ResolveLook(
        string memberKey,
        PersonGender gender,
        PersonAgeBand ageBand,
        Wealth wealth,
        PersonRoleSpec role,
        CulturalShadingSpec shading,
        TraditionPeopleModifier? traditionMod,
        string[] wardrobeTags,
        PeopleLooksConfig looks)
    {
        double age = Math.Clamp(looks.AgeRanges[ageBand].Sample(Unit($"{memberKey}|age")), MinParam, MaxParam);
        string skinTone = Pick(shading.SkinTones, Unit($"{memberKey}|skin"));
        string hairColour = WeightedPick(shading.HairColours, Unit($"{memberKey}|hair"));
        string eyeColour = looks.Eyes(Unit($"{memberKey}|eyes"));

        // Prefer tradition palette bias when present, mixed with shading palette bias.
        string[] palettePool = traditionMod is { PaletteBias.Length: > 0 }
            ? [.. traditionMod.PaletteBias, .. shading.PaletteBias]
            : shading.PaletteBias;
        string paletteId = Pick(palettePool, Unit($"{memberKey}|palette"));
        string accentColour = looks.Palettes[paletteId];

        if (ageBand == PersonAgeBand.Child)
        {
            ChildBand band = ChildBand.Pick(Unit($"{memberKey}|child-band"));
            return new PersonLookSpec(ChildBand.Role, ChildBand.Role, looks.SkinMode, looks.IrisPx,
                band.HeightCm / 100d, Math.Round(age, 3), band.Muscle, 0.5,
                skinTone, hairColour, eyeColour, paletteId, accentColour,
                new Dictionary<string, string>(), wardrobeTags, Childhood: band);
        }

        LookProfileSpec[] genderMatches = [.. looks.Profiles.Values
            .Where(profile => profile.Genders.Contains(gender))
            .OrderBy(profile => profile.Id, StringComparer.Ordinal)];
        LookProfileSpec[] roleMatches = role.LookProfiles is { Length: > 0 } allowed
            ? [.. genderMatches.Where(profile => allowed.Contains(profile.Id, StringComparer.Ordinal))]
            : [];
        LookProfileSpec[] candidates = roleMatches.Length > 0 ? roleMatches : genderMatches;

        Dictionary<LookProfileSpec, double> scored = [];
        foreach (LookProfileSpec profile in candidates)
        {
            int matchedTags = 0;
            foreach (string tag in profile.MatchTags)
                if (wardrobeTags.Contains(tag, StringComparer.Ordinal)) matchedTags++;
            bool wealthMatch = profile.Wealths.Length == 0 || profile.Wealths.Contains(wealth);
            double score = 0.25 + (matchedTags * 2.5) + (wealthMatch ? 1.75 : 0.0);
            scored[profile] = score;
        }

        LookProfileSpec chosen = WeightedPick(scored, Unit($"{memberKey}|look-profile"));
        string? ensembleId = chosen.PreferredEnsembles.Length > 0
            ? Pick(chosen.PreferredEnsembles, Unit($"{memberKey}|ensemble"))
            : null;

        double height = Math.Clamp(
            chosen.HeightRange.Sample(Unit($"{memberKey}|height")) + role.BodyBias.Height.Sample(Unit($"{memberKey}|height-bias")),
            MinHeightMetres, MaxHeightMetres);
        double muscle = Math.Clamp(
            chosen.MuscleRange.Sample(Unit($"{memberKey}|muscle")) + role.BodyBias.Muscle.Sample(Unit($"{memberKey}|muscle-bias")),
            MinParam, MaxParam);
        double fat = Math.Clamp(
            chosen.FatRange.Sample(Unit($"{memberKey}|fat")) + role.BodyBias.Fat.Sample(Unit($"{memberKey}|fat-bias")),
            MinParam, MaxParam);

        return new PersonLookSpec(
            chosen.Id,
            chosen.ArchetypeId,
            looks.SkinMode,
            looks.IrisPx,
            Math.Round(height, 3),
            Math.Round(age, 3),
            Math.Round(muscle, 3),
            Math.Round(fat, 3),
            skinTone,
            hairColour,
            eyeColour,
            paletteId,
            accentColour,
            chosen.GarmentSlots,
            wardrobeTags,
            ensembleId);
    }

    /// <summary>Matches a resolved settlement's adult workers against its <see cref="RustyWorlds.Towns.Building"/> workplaces via <see cref="WorkplaceMatcher"/> (#13442).</summary>
    internal static WorkplaceReport MatchWorkplaces(
        TownRoster roster,
        TownPlan plan,
        TownContent townContent,
        PeopleCatalog catalog,
        WardrobeCatalog wardrobeCatalog) =>
        WanderingResidents.MatchSettlementWorkplaces(roster, plan, townContent, catalog, wardrobeCatalog);

    /// <summary>
    /// Routes all non-live-in eligible workpost holders through <see cref="TownWorkplaces.Match"/> (<see cref="WorkplaceMatcher.Match"/>)
    /// against concrete per-building remaining open-post capacities, applying building preference, <c>HomeKind</c> match,
    /// capacity, and load-balancing decisions directly to <see cref="PendingResident.AssignedWork"/> and <see cref="PendingWorkPost.AssigneeId"/> (#13442).
    /// </summary>
    private static void AssignOpenPostsViaWorkplaceMatcher(
        List<PendingWorkPost> workPosts,
        List<PendingResident> matcherWorkers,
        Dictionary<string, PendingResident> workerByHex,
        PeopleCatalog catalog)
    {
        List<string> buildingOrder = [];
        Dictionary<string, List<PendingWorkPost>> openPostsByBuilding = new(StringComparer.Ordinal);
        foreach (PendingWorkPost post in workPosts)
        {
            if (post.AssigneeId is not null) continue;
            if (TownWorkplaces.GoodKeyForRole(post.RoleId) is null) continue;

            string buildingKey = TownAnchorSet.BaseBuildingKey(post.Anchor);
            if (!openPostsByBuilding.TryGetValue(buildingKey, out List<PendingWorkPost>? list))
            {
                list = [];
                openPostsByBuilding[buildingKey] = list;
                buildingOrder.Add(buildingKey);
            }
            list.Add(post);
        }

        if (buildingOrder.Count == 0)
            return;

        List<WorldsBuilding> buildings = new(buildingOrder.Count);
        int nextBuildingNumber = 1;
        foreach (string buildingKey in buildingOrder)
        {
            List<PendingWorkPost> posts = openPostsByBuilding[buildingKey];
            Dictionary<string, int> countsByGood = new(StringComparer.Ordinal);
            foreach (PendingWorkPost post in posts)
            {
                if (TownWorkplaces.GoodKeyForRole(post.RoleId) is string goodKey)
                    countsByGood[goodKey] = countsByGood.GetValueOrDefault(goodKey) + 1;
            }

            List<WorldsRoomFor> rooms = new(countsByGood.Count);
            foreach (string goodKey in countsByGood.Keys.OrderBy(k => k, StringComparer.Ordinal))
            {
                if (TownWorkplaces.WorkplaceGoods.TryGetValue(goodKey, out WorldsGoodFor good))
                    rooms.Add(new WorldsRoomFor(good, countsByGood[goodKey]));
            }

            if (rooms.Count == 0) continue;
            buildings.Add(new WorldsBuilding(nextBuildingNumber++, buildingKey, posts[0].Anchor.ContainerKey, [.. rooms]));
        }

        if (buildings.Count == 0)
            return;

        List<DrawnPerson> workers = new(matcherWorkers.Count);
        foreach (PendingResident r in matcherWorkers)
        {
            workers.Add(new DrawnPerson(
                Id: r.Id.ShortHex,
                Name: r.Surname.Length > 0 ? $"{r.GivenName} {r.Surname}" : r.GivenName,
                Trade: r.AssignedRoleId!,
                Shift: null,
                People: r.Shading,
                Allegiance: r.Shading,
                Set: r.Shading,
                Livery: null,
                Frame: r.Gender == PersonGender.Female ? WanderingResidents.FrameFemale : WanderingResidents.FrameMale,
                Age: r.AgeBand switch
                {
                    PersonAgeBand.YoungAdult => AdultAge.Young,
                    PersonAgeBand.Elder => AdultAge.Older,
                    _ => AdultAge.Adult,
                },
                Means: r.Wealth switch
                {
                    Wealth.Modest => MeansBand.Modest,
                    Wealth.Rich => MeansBand.Wealthy,
                    _ => MeansBand.Comfortable,
                },
                Face: "",
                Hair: "",
                Ink: "",
                Eyes: "",
                Build: "",
                HeightCm: 170,
                StatureM: 1.70f,
                Cut: "",
                Colour: "",
                Hat: "none",
                Beard: "none",
                HomeKind: r.Home.ContainerKey,
                WorkLine: null,
                RestLine: null,
                IsGuard: false,
                IsOutsider: false));
        }

        WorkplaceReport report = TownWorkplaces.Match(workers, catalog.WorkplaceCatalog, buildings);
        Dictionary<string, int> sharedShiftCounts = new(StringComparer.Ordinal);
        foreach (WorkplaceAssignment assignment in report.Assigned)
        {
            if (!workerByHex.TryGetValue(assignment.PersonId, out PendingResident? worker))
                continue;
            if (!openPostsByBuilding.TryGetValue(assignment.BuildingName, out List<PendingWorkPost>? buildingPosts)
                || buildingPosts.Count == 0)
                continue;

            PendingWorkPost? chosenPost = buildingPosts.FirstOrDefault(p =>
                    p.AssigneeId is null && string.Equals(p.RoleId, worker.AssignedRoleId, StringComparison.Ordinal))
                ?? buildingPosts.FirstOrDefault(p =>
                    p.AssigneeId is null && string.Equals(TownWorkplaces.GoodKeyForRole(p.RoleId), assignment.WorkplaceGood, StringComparison.Ordinal));

            if (chosenPost is not null)
            {
                chosenPost.AssigneeId = worker.Id;
                worker.AssignedWork = chosenPost.Anchor;
            }
            else
            {
                int shiftIdx = sharedShiftCounts.GetValueOrDefault(assignment.BuildingName);
                sharedShiftCounts[assignment.BuildingName] = shiftIdx + 1;
                PersonAnchorRef baseAnchor = buildingPosts[0].Anchor;
                worker.AssignedWork = baseAnchor with { PostId = string.Create(CultureInfo.InvariantCulture, $"shift-{shiftIdx}") };
            }
        }
    }

    private static string ResolveBuildingContainerKey(
        BlockBuilding building,
        string fill,
        IReadOnlyDictionary<string, BuildingContainerSpec> containers) =>
        TownWorkplaces.ContainerKeyFor(building, fill, containers.ContainsKey);

    private static int DrawHouseholdSize(ulong worldSeed, string key, ContainerHousingSpec housing, double densityMultiplier)
    {
        if (housing.MaxHousehold <= 0) return 0;
        double unit = Unit($"{worldSeed}|{key}|household-size");
        double raw = housing.MinHousehold + (unit * (housing.MaxHousehold - housing.MinHousehold + 1));
        int baseCount = Math.Clamp((int)Math.Floor(raw), housing.MinHousehold, housing.MaxHousehold);
        int scaled = (int)Math.Round(baseCount * densityMultiplier, MidpointRounding.AwayFromZero);
        int floor = housing.MinHousehold > 0 ? 1 : 0;
        return Math.Clamp(scaled, floor, housing.MaxHousehold);
    }

    private static void AddWorkPosts(
        ulong worldSeed,
        string settlementKey,
        PersonAnchorRef anchor,
        ContainerWorkPostSpec[] specs,
        double fortuneScale,
        List<PendingWorkPost> target)
    {
        foreach (ContainerWorkPostSpec spec in specs)
        {
            string baseKey = $"{worldSeed}|{settlementKey}|{anchor.Key}|{spec.PostId}";
            int count = spec.Min == spec.Max
                ? spec.Min
                : Math.Clamp(
                    (int)Math.Round((spec.Min + Math.Floor(Unit($"{baseKey}|count") * (spec.Max - spec.Min + 1))) * fortuneScale, MidpointRounding.AwayFromZero),
                    spec.Min,
                    spec.Max);

            for (int index = 0; index < count; index++)
            {
                string postId = count == 1 ? spec.PostId : string.Create(CultureInfo.InvariantCulture, $"{spec.PostId}-{index}");
                string roleId = Pick(spec.Roles, Unit($"{baseKey}|role|{index}"));
                PersonAnchorRef postAnchor = anchor with { PostId = postId };
                target.Add(new PendingWorkPost($"{settlementKey}|{postAnchor.Key}", postAnchor, roleId, spec.PrefersLiveIn));
            }
        }
    }

    private static PendingResident? PickBestUnassignedResident(
        ulong worldSeed,
        PendingWorkPost post,
        PeopleCatalog catalog,
        List<PendingResident> residents,
        HashSet<PersonId> claimed)
    {
        PersonRoleSpec role = catalog.Roles[post.RoleId];
        PendingResident? best = null;
        double bestScore = double.NegativeInfinity;
        foreach (PendingResident resident in residents)
        {
            if (claimed.Contains(resident.Id)) continue;
            double fit = RoleDemographicWeight(role, resident.Gender, resident.AgeBand);
            double score = (0.1 + Unit($"{worldSeed}|{post.Id}|{resident.Id.Value}")) * fit;
            if (best is null || score > bestScore)
            {
                best = resident;
                bestScore = score;
            }
        }

        return best;
    }

    private static string PickFallbackRole(Dictionary<string, double> fallbackRoles, PeopleCatalog catalog, PendingResident resident)
    {
        Dictionary<string, double> weighted = new(fallbackRoles.Count, StringComparer.Ordinal);
        foreach ((string roleId, double baseWeight) in fallbackRoles)
        {
            double fit = catalog.Roles.TryGetValue(roleId, out PersonRoleSpec? role)
                ? RoleDemographicWeight(role, resident.Gender, resident.AgeBand)
                : 1.0;
            double combined = baseWeight * fit;
            if (combined > 0) weighted[roleId] = combined;
        }

        return WeightedPick(weighted.Count > 0 ? weighted : fallbackRoles, Unit($"{resident.MemberKey}|fallback-role"));
    }

    private static double RoleDemographicWeight(PersonRoleSpec role, PersonGender gender, PersonAgeBand ageBand)
    {
        double totalGender = role.FemaleWeight + role.MaleWeight;
        double genderShare = totalGender > 0
            ? (gender == PersonGender.Female ? role.FemaleWeight : role.MaleWeight) / totalGender
            : 0.5;
        double ageWeight = role.AgeWeights.TryGetValue(ageBand, out double w) && w > 0 ? w : 0.05;
        return Math.Max(0.05, genderShare) * ageWeight;
    }

    private static Dictionary<string, double> BuildFallbackRoleWeights(Settlement settlement, SettlementPopulationSpec spec)
    {
        Dictionary<string, double> weights = new(spec.UnassignedRoles, StringComparer.Ordinal);
        if (settlement.Capital)
            foreach ((string role, double bonus) in spec.CapitalBonusRoles)
                weights[role] = weights.GetValueOrDefault(role) + bonus;
        if (settlement.Farmed)
            foreach ((string role, double bonus) in spec.FarmedBonusRoles)
                weights[role] = weights.GetValueOrDefault(role) + bonus;
        return weights;
    }

    private static string[] PickTraits(string[] pool, string memberKey)
    {
        if (pool.Length <= MaximumTraitsPerPerson) return [.. pool];
        List<string> left = [.. pool];
        List<string> picked = new(MaximumTraitsPerPerson);
        for (int k = 0; k < MaximumTraitsPerPerson && left.Count > 0; k++)
        {
            string trait = Pick(left, Unit($"{memberKey}|trait|{k}"));
            picked.Add(trait);
            left.Remove(trait);
        }

        return [.. picked];
    }

    private static T Pick<T>(IReadOnlyList<T> items, double unit) =>
        items[Math.Clamp((int)(unit * items.Count), 0, items.Count - 1)];

    private static string PickDistinct(IReadOnlyList<string> items, double unit, HashSet<string> used)
    {
        int start = Math.Clamp((int)(unit * items.Count), 0, items.Count - 1);
        for (int offset = 0; offset < items.Count; offset++)
        {
            string candidate = items[(start + offset) % items.Count];
            if (used.Add(candidate)) return candidate;
        }

        return items[start];
    }

    internal static T WeightedPick<T>(IReadOnlyDictionary<T, double> weights, double unit) where T : notnull
    {
        double total = 0;
        foreach (double weight in weights.Values)
            if (weight > 0) total += weight;

        double target = unit * total;
        T last = default!;
        foreach ((T key, double weight) in weights)
        {
            if (weight <= 0) continue;
            last = key;
            target -= weight;
            if (target < 0) return key;
        }

        return last;
    }

    /// <summary>Keyed 64-bit hash (FNV-1a + SplitMix64 finish), matching <see cref="TownCulture.Unit"/>.</summary>
    internal static ulong Hash(string key)
    {
        ulong hash = FnvOffsetBasis;
        foreach (char c in key) hash = (hash ^ c) * FnvPrime;
        hash = (hash ^ (hash >> 30)) * MixFirst;
        hash = (hash ^ (hash >> 27)) * MixSecond;
        return hash ^ (hash >> 31);
    }

    internal static ulong NonZeroHash(string key) => Hash(key) is 0UL ? 1UL : Hash(key);

    internal static double Unit(string key) => (Hash(key) >> 11) * (1.0 / (1UL << 53));

    private sealed class PendingHousehold(
        string id,
        PersonAnchorRef home,
        HouseholdKind kind,
        string surname,
        string traditionId,
        string shading,
        PersonId[] members)
    {
        internal string Id { get; } = id;
        internal PersonAnchorRef Home { get; } = home;
        internal HouseholdKind Kind { get; } = kind;
        internal string Surname { get; } = surname;
        internal string TraditionId { get; } = traditionId;
        internal string Shading { get; } = shading;
        internal PersonId[] Members { get; } = members;
    }

    private sealed class PendingResident(
        PersonId id,
        string slotKey,
        string memberKey,
        string householdId,
        HouseholdKind householdKind,
        string givenName,
        string surname,
        PersonGender gender,
        PersonAgeBand ageBand,
        string shading,
        string traditionId,
        Wealth wealth,
        PersonAnchorRef home)
    {
        internal PersonId Id { get; } = id;
        internal string SlotKey { get; } = slotKey;
        internal string MemberKey { get; } = memberKey;
        internal string HouseholdId { get; } = householdId;
        internal HouseholdKind HouseholdKind { get; } = householdKind;
        internal string GivenName { get; } = givenName;
        internal string Surname { get; } = surname;
        internal PersonGender Gender { get; } = gender;
        internal PersonAgeBand AgeBand { get; } = ageBand;
        internal string Shading { get; } = shading;
        internal string TraditionId { get; } = traditionId;
        internal Wealth Wealth { get; } = wealth;
        internal PersonAnchorRef Home { get; } = home;
        internal string? AssignedRoleId { get; set; }
        internal PersonAnchorRef? AssignedWork { get; set; }
    }

    private sealed class PendingWorkPost(string id, PersonAnchorRef anchor, string roleId, bool prefersLiveIn)
    {
        internal string Id { get; } = id;
        internal PersonAnchorRef Anchor { get; } = anchor;
        internal string RoleId { get; } = roleId;
        internal bool PrefersLiveIn { get; } = prefersLiveIn;
        internal PersonId? AssigneeId { get; set; }
    }
}
