using System.Collections.ObjectModel;
using System.Text;
using System.Text.Json;
using CraftSurvive.Game.Modules.Towns;
using CraftSurvive.Game.Modules.WorldGen;
using Rusty.Engine;
using RustyWorlds.Residents;

namespace CraftSurvive.Game.Modules.People;

/// <summary>Inclusive numeric range <c>[Min, Max]</c> read from a people config catalog.</summary>
internal readonly record struct FloatRange(double Min, double Max)
{
    internal double Sample(double unit) => Min + ((Max - Min) * Math.Clamp(unit, 0d, 1d));
}

/// <summary>Housing capacity and kind for one building/block container.</summary>
internal sealed record ContainerHousingSpec(HouseholdKind Kind, int MinHousehold, int MaxHousehold, double BoardingChance);

/// <summary>One workplace post declared by a building or work-anchor block container.</summary>
internal sealed record ContainerWorkPostSpec(string PostId, string[] Roles, int Min, int Max, bool PrefersLiveIn);

/// <summary>Container rules for one building slot/kit or block role.</summary>
internal sealed record BuildingContainerSpec(string Id, ContainerHousingSpec Housing, ContainerWorkPostSpec[] WorkPosts);

/// <summary>Settlement-kind role budget and modifiers.</summary>
internal sealed record SettlementPopulationSpec(
    SettlementKind Kind,
    string Label,
    string Summary,
    IReadOnlyDictionary<string, double> UnassignedRoles,
    IReadOnlyDictionary<string, double> CapitalBonusRoles,
    IReadOnlyDictionary<string, double> FarmedBonusRoles,
    IReadOnlyDictionary<Wealth, double> WealthMultipliers);

/// <summary>Settlement population recipes and container rules read from <c>content/game/people/settlements.json</c>.</summary>
internal sealed record PeopleSettlementsConfig(
    IReadOnlyDictionary<Fortune, double> FortuneDensity,
    IReadOnlyDictionary<string, BuildingContainerSpec> Containers,
    IReadOnlyDictionary<SettlementKind, SettlementPopulationSpec> Settlements);

/// <summary>Body proportion bias nudges carried by one person-type role bucket.</summary>
internal sealed record RoleBodyBias(FloatRange Height, FloatRange Muscle, FloatRange Fat);

/// <summary>One person-type role bucket read from <c>content/game/people/roles.json</c>.</summary>
internal sealed record PersonRoleSpec(
    string Id,
    string Name,
    string Summary,
    string ScheduleId,
    bool Placed,
    double FemaleWeight,
    double MaleWeight,
    IReadOnlyDictionary<PersonAgeBand, double> AgeWeights,
    IReadOnlyDictionary<Wealth, double> WealthAffinity,
    RoleBodyBias BodyBias,
    string[] WardrobeTags,
    string[] TraitTags,
    string[]? LookProfiles = null);

/// <summary>Subtle schedule nudges carried by a cultural shading or tradition modifier.</summary>
internal sealed record ScheduleNudges(double EveningSocial, double Devotional)
{
    internal static readonly ScheduleNudges Zero = new(0, 0);
}

/// <summary>Cultural modifier bucket for one concrete Leeward March shading (<c>english</c>, <c>french</c>, <c>spanish</c>).</summary>
internal sealed record CulturalShadingSpec(
    string Id,
    string Name,
    string Summary,
    string[] FemaleNames,
    string[] MaleNames,
    string[] Surnames,
    string[] SkinTones,
    IReadOnlyDictionary<string, double> HairColours,
    string[] PaletteBias,
    string[] WardrobeTags,
    ScheduleNudges ScheduleNudges);

/// <summary>Optional additive people modifier layered onto one <see cref="TownCulture"/> tradition.</summary>
internal sealed record TraditionPeopleModifier(
    string TraditionId,
    string[] PaletteBias,
    string[] WardrobeTags,
    ScheduleNudges ScheduleNudges);

/// <summary>Cultural and regional modifier buckets read from <c>content/game/people/cultures.json</c>.</summary>
internal sealed record PeopleCulturesConfig(
    IReadOnlyDictionary<string, double> MixedWeights,
    IReadOnlyDictionary<string, CulturalShadingSpec> Shadings,
    IReadOnlyDictionary<string, TraditionPeopleModifier> Traditions);

/// <summary>One decoupled visual/parahuman look profile read from <c>content/game/people/looks.json</c>.</summary>
internal sealed record LookProfileSpec(
    string Id,
    string Label,
    string ArchetypeId,
    PersonGender[] Genders,
    string[] MatchTags,
    Wealth[] Wealths,
    FloatRange HeightRange,
    FloatRange MuscleRange,
    FloatRange FatRange,
    IReadOnlyDictionary<string, string> GarmentSlots,
    string[] PreferredEnsembles);

/// <summary>Decoupled visual and <c>rusty-parahuman</c> recipe catalog read from <c>content/game/people/looks.json</c>.</summary>
internal sealed record PeopleLooksConfig(
    string SkinMode,
    int IrisPx,
    IReadOnlyDictionary<string, string> EyeColours,
    IReadOnlyDictionary<PersonAgeBand, FloatRange> AgeRanges,
    IReadOnlyDictionary<string, string> Palettes,
    IReadOnlyDictionary<string, LookProfileSpec> Profiles)
{
    // One independent draw per person. The shared palette is uniform.
    internal string Eyes(double unit) => EyeColours.Values.ElementAt((int)(unit * EyeColours.Count));
}

/// <summary>Semantic anchor target referenced by one daily schedule block (#11639).</summary>
internal enum ScheduleTargetKind
{
    HomeIndoors,
    HomeDoor,
    WorkPost,
    Market,
    Inn,
    Quay,
    Garden,
    StreetStroll,
    Shrine,
}

/// <summary>One time-of-day block inside a <see cref="PeopleScheduleProfile"/> (#11639).</summary>
internal sealed record ScheduleBlockSpec(
    string Activity,
    int StartMinute,
    int EndMinute,
    ScheduleTargetKind Target,
    bool Indoors,
    bool SheltersInWeather);

/// <summary>One hand-authored daily schedule profile read from <c>content/game/people/schedules.json</c> (#11639).</summary>
internal sealed record PeopleScheduleProfile(
    string Id,
    string Name,
    string Summary,
    int JitterMinutes,
    double ShelterRainThreshold,
    double ShelterColdThreshold,
    int ShelterDelayMinMinutes,
    int ShelterDelayMaxMinutes,
    double EveningSocialShare,
    double DevotionalShare,
    ScheduleBlockSpec[] Blocks);

/// <summary>All daily schedule profiles and town inn capacity read from <c>content/game/people/schedules.json</c> (#11639).</summary>
internal sealed record PeopleSchedulesConfig(
    int InnCapacity,
    IReadOnlyDictionary<string, PeopleScheduleProfile> Profiles);

/// <summary>One world-scope notable or wandering fellow explorer read from <c>content/game/people/notables.json</c> (#11642).</summary>
internal sealed record WorldNotableSpec(
    string Id,
    string GivenName,
    string Surname,
    PersonGender Gender,
    PersonAgeBand AgeBand,
    string RoleId,
    string Shading,
    string TraditionId,
    SettlementKind HomeKind,
    bool PreferCapital,
    bool Itinerant,
    int StayDays,
    int TransitDays,
    string Summary,
    string? WorkSlot = null,
    string? WorkPost = null,
    string? LookProfile = null,
    string? Ensemble = null);

/// <summary>
/// All six composable people config catalogs (<c>content/game/people/*.json</c>) validated together (#11637, #11639, #11642).
/// Both the game and Studio's CMS validator (<c>authoring/tools/cms/DataCheck</c>) read through <see cref="Read"/> so any
/// broken cross-file role, schedule, shading, palette, notable or tradition reference is caught before save.
/// </summary>
internal sealed class PeopleCatalog
{
    internal const string Root = "people/";
    internal const string SettlementsFile = Root + "settlements.json";
    internal const string RolesFile = Root + "roles.json";
    internal const string CulturesFile = Root + "cultures.json";
    internal const string LooksFile = Root + "looks.json";
    internal const string SchedulesFile = Root + "schedules.json";
    internal const string NotablesFile = Root + "notables.json";
    internal const string AnimationsFile = Root + "animations.json";

    private const string IdCharacters = "abcdefghijklmnopqrstuvwxyz0123456789-.";
    private const double MinFortuneDensity = 0.1, MaxFortuneDensity = 4.0;
    private const double MinHeightMetres = 0.8, MaxHeightMetres = 2.4;
    private const int MinIrisPx = 1, MaxIrisPx = 64;
    private const int MinutesPerDay = 24 * 60;
    private const int MaxJitterMinutes = 120;
    private const int MaxShelterDelayMinutes = 60;
    private const int MaxInnCapacity = 100;

    private static readonly string[] ConcreteShadings = ["english", "french", "spanish"];

    private PeopleCatalog(
        PeopleSettlementsConfig settlements,
        IReadOnlyDictionary<string, PersonRoleSpec> roles,
        PeopleCulturesConfig cultures,
        PeopleLooksConfig looks,
        PeopleSchedulesConfig schedules,
        IReadOnlyList<WorldNotableSpec> notables,
        ParahumanArchetypeCatalog? archetypes,
        PeopleAnimationsConfig animations)
    {
        Settlements = settlements;
        Roles = roles;
        Cultures = cultures;
        Looks = looks;
        Schedules = schedules;
        Notables = notables;
        Archetypes = archetypes;
        Animations = animations;
    }

    private WardrobeCatalog? workplaceCatalog;

    internal PeopleSettlementsConfig Settlements { get; }
    internal IReadOnlyDictionary<string, PersonRoleSpec> Roles { get; }
    internal PeopleCulturesConfig Cultures { get; }
    internal PeopleLooksConfig Looks { get; }
    internal PeopleSchedulesConfig Schedules { get; }
    internal IReadOnlyList<WorldNotableSpec> Notables { get; }
    internal ParahumanArchetypeCatalog? Archetypes { get; }
    internal PeopleAnimationsConfig Animations { get; }

    /// <summary>Cached trade-only <see cref="WardrobeCatalog"/> used by <see cref="TownPopulation.Resolve"/> to route live work assignments through <see cref="WorkplaceMatcher"/> (#13442).</summary>
    internal WardrobeCatalog WorkplaceCatalog => workplaceCatalog ??= Towns.TownWorkplaces.BuildWorkplaceCatalog(
        Roles.ToDictionary(kv => kv.Key, kv => kv.Value.Name, StringComparer.Ordinal));

    /// <summary>Builds a <see cref="WardrobeCatalog"/> combining these people rules with staged <see cref="FittedFrame"/>s (#13442).</summary>
    internal WardrobeCatalog BuildWardrobeCatalog(FittedFrame[] frames) =>
        WanderingResidents.BuildCatalog(frames, this);

    /// <summary>Validates fitted wardrobe assets, custom hooks, and optional settlement places via <see cref="WardrobeValidator"/> (#13442).</summary>
    internal ValidationReport ValidateWardrobe(
        FittedFrame[] frames,
        Func<string, bool> assetExists,
        IReadOnlyList<PlacePeopleSpec>? places = null) =>
        WanderingResidents.ValidateAll(frames, this, places ?? [], assetExists);

    /// <summary>Reads and cross-validates all people config files plus staged parahuman archetypes &amp; animations from staged product content.</summary>
    internal static PeopleCatalog Read(ProductContent content, TownCulture? culture = null) =>
        Read(
            content.ReadText(SettlementsFile),
            content.ReadText(RolesFile),
            content.ReadText(CulturesFile),
            content.ReadText(LooksFile),
            content.ReadText(SchedulesFile),
            culture,
            content.ReadText(NotablesFile),
            ParahumanArchetypeCatalog.TryRead(content),
            content.TryReadFile(AnimationsFile, out _) ? content.ReadText(AnimationsFile) : null);

    /// <summary>Reads and cross-validates all people config files from raw JSON text.</summary>
    internal static PeopleCatalog Read(
        string settlementsJson,
        string rolesJson,
        string culturesJson,
        string looksJson,
        string schedulesJson,
        TownCulture? culture = null,
        string? notablesJson = null,
        ParahumanArchetypeCatalog? archetypes = null,
        string? animationsJson = null)
    {
        PeopleSchedulesConfig schedules = ReadSchedules(schedulesJson);
        PeopleLooksConfig looks = ReadLooks(looksJson, archetypes);
        IReadOnlyDictionary<string, PersonRoleSpec> roles = ReadRoles(rolesJson, schedules.Profiles, looks.Profiles);
        PeopleSettlementsConfig settlements = ReadSettlements(settlementsJson, roles);
        PeopleCulturesConfig cultures = ReadCultures(culturesJson, looks.Palettes, culture);
        IReadOnlyList<WorldNotableSpec> notables = notablesJson is null
            ? []
            : ReadNotables(notablesJson, roles, cultures, looks, archetypes, culture);
        PeopleAnimationsConfig animations = animationsJson is null
            ? PeopleAnimationsConfig.Default
            : PeopleAnimationsConfig.Read(animationsJson, AnimationsFile);
        return new PeopleCatalog(settlements, roles, cultures, looks, schedules, notables, archetypes, animations);
    }

    private static IReadOnlyList<WorldNotableSpec> ReadNotables(
        string json,
        IReadOnlyDictionary<string, PersonRoleSpec> roles,
        PeopleCulturesConfig cultures,
        PeopleLooksConfig looks,
        ParahumanArchetypeCatalog? archetypes,
        TownCulture? townCulture)
    {
        using JsonDocument doc = JsonDocument.Parse(json);
        JsonElement root = RequireObject(doc.RootElement, NotablesFile);
        JsonElement list = RequireArray(root, "notables", NotablesFile);
        HashSet<string>? knownTraditions = townCulture?.All.Select(t => t.Id).ToHashSet(StringComparer.Ordinal);
        List<WorldNotableSpec> result = [];
        HashSet<string> seen = new(StringComparer.Ordinal);
        int idx = 0;
        foreach (JsonElement item in list.EnumerateArray())
        {
            string ctx = $"{NotablesFile}.notables[{idx++}]";
            JsonElement obj = RequireObject(item, ctx);
            string id = ValidateId(RequireText(obj, "id", ctx), $"{ctx}.id");
            if (!seen.Add(id)) throw new InvalidDataException($"{ctx}: duplicate notable id '{id}'.");
            string given = RequireText(obj, "givenName", ctx);
            string surname = RequireText(obj, "surname", ctx);
            PersonGender gender = ParseGender(RequireText(obj, "gender", ctx), $"{ctx}.gender");
            PersonAgeBand age = ParseAgeBand(RequireText(obj, "ageBand", ctx), $"{ctx}.ageBand");
            if (age == PersonAgeBand.Child)
                throw new InvalidDataException($"{ctx}.ageBand: notables must be adults.");
            string roleId = RequireText(obj, "role", ctx);
            if (!roles.ContainsKey(roleId))
                throw new InvalidDataException($"{ctx}.role: references unknown role '{roleId}'.");
            string shading = RequireText(obj, "shading", ctx);
            if (!cultures.Shadings.ContainsKey(shading))
                throw new InvalidDataException($"{ctx}.shading: references unknown shading '{shading}'.");
            string tradition = RequireText(obj, "tradition", ctx);
            if (knownTraditions is not null && !knownTraditions.Contains(tradition))
                throw new InvalidDataException($"{ctx}.tradition: references unknown TownCulture tradition '{tradition}'.");
            string kindRaw = RequireText(obj, "homeKind", ctx);
            if (!Enum.TryParse(kindRaw, ignoreCase: false, out SettlementKind homeKind))
                throw new InvalidDataException($"{ctx}.homeKind: unknown settlement kind '{kindRaw}'.");
            bool preferCapital = RequireBool(obj, "preferCapital", ctx);
            bool itinerant = RequireBool(obj, "itinerant", ctx);
            int stayDays = RequireInt(obj, "stayDays", ctx, itinerant ? 1 : 0, 30);
            int transitDays = RequireInt(obj, "transitDays", ctx, itinerant ? 1 : 0, 14);
            string summary = RequireText(obj, "summary", ctx);
            string? workSlot = obj.TryGetProperty("workSlot", out JsonElement wsEl) && wsEl.ValueKind == JsonValueKind.String
                ? ValidateId(wsEl.GetString()!, $"{ctx}.workSlot")
                : null;
            string? workPost = obj.TryGetProperty("workPost", out JsonElement wpEl) && wpEl.ValueKind == JsonValueKind.String
                ? ValidateId(wpEl.GetString()!, $"{ctx}.workPost")
                : null;
            string? lookProfile = obj.TryGetProperty("lookProfile", out JsonElement lpEl) && lpEl.ValueKind == JsonValueKind.String
                ? ValidateId(lpEl.GetString()!, $"{ctx}.lookProfile")
                : null;
            string? ensemble = obj.TryGetProperty("ensemble", out JsonElement ensEl) && ensEl.ValueKind == JsonValueKind.String
                ? ValidateId(ensEl.GetString()!, $"{ctx}.ensemble")
                : null;

            if (lookProfile is not null)
            {
                if (!looks.Profiles.TryGetValue(lookProfile, out LookProfileSpec? prof))
                    throw new InvalidDataException($"{ctx}.lookProfile: references unknown look profile '{lookProfile}'.");
                if (!prof.Genders.Contains(gender))
                    throw new InvalidDataException($"{ctx}.lookProfile: profile '{lookProfile}' does not support gender '{gender}'.");
                if (ensemble is not null && archetypes is not null
                    && archetypes.TryGet(prof.ArchetypeId, out ParahumanArchetype arch)
                    && !arch.Ensembles.ContainsKey(ensemble))
                {
                    throw new InvalidDataException($"{ctx}.ensemble: unknown ensemble '{ensemble}' on archetype '{prof.ArchetypeId}'.");
                }
            }

            result.Add(new WorldNotableSpec(id, given, surname, gender, age, roleId, shading, tradition,
                homeKind, preferCapital, itinerant, stayDays, transitDays, summary, workSlot, workPost, lookProfile, ensemble));
        }

        return new ReadOnlyCollection<WorldNotableSpec>(result);
    }

    private static PeopleSchedulesConfig ReadSchedules(string json)
    {
        using JsonDocument doc = JsonDocument.Parse(json);
        JsonElement root = RequireObject(doc.RootElement, SchedulesFile);
        int innCapacity = RequireInt(root, "innCapacity", SchedulesFile, 1, MaxInnCapacity);

        JsonElement schedulesEl = RequireObject(RequireProperty(root, "schedules", SchedulesFile), $"{SchedulesFile}.schedules");
        Dictionary<string, PeopleScheduleProfile> profiles = new(StringComparer.Ordinal);
        foreach (JsonProperty entry in schedulesEl.EnumerateObject())
        {
            string id = ValidateId(entry.Name, $"{SchedulesFile}.schedules");
            string ctx = $"{SchedulesFile}.schedules.{id}";
            JsonElement obj = RequireObject(entry.Value, ctx);
            string name = RequireText(obj, "name", ctx);
            string summary = RequireText(obj, "summary", ctx);
            int jitter = RequireInt(obj, "jitterMinutes", ctx, 0, MaxJitterMinutes);
            double rainThreshold = RequireNumber(obj, "shelterRainThreshold", ctx, 0, 1);
            double coldThreshold = RequireNumber(obj, "shelterColdThreshold", ctx, 0, 1);
            int delayMin = RequireInt(obj, "shelterDelayMinMinutes", ctx, 0, MaxShelterDelayMinutes);
            int delayMax = RequireInt(obj, "shelterDelayMaxMinutes", ctx, delayMin, MaxShelterDelayMinutes);
            double eveningSocial = RequireNumber(obj, "eveningSocialShare", ctx, 0, 1);
            double devotional = RequireNumber(obj, "devotionalShare", ctx, 0, 1);

            JsonElement blocksEl = RequireArray(obj, "blocks", ctx);
            List<ScheduleBlockSpec> blocks = [];
            foreach (JsonElement item in blocksEl.EnumerateArray())
            {
                string bCtx = $"{ctx}.blocks[{blocks.Count}]";
                JsonElement bObj = RequireObject(item, bCtx);
                string activity = ValidateId(RequireText(bObj, "activity", bCtx), $"{bCtx}.activity");
                int start = RequireInt(bObj, "startMinute", bCtx, 0, MinutesPerDay);
                int end = RequireInt(bObj, "endMinute", bCtx, 0, MinutesPerDay);
                if (start == end)
                    throw new InvalidDataException($"{bCtx} cannot have equal startMinute and endMinute ({start}).");
                ScheduleTargetKind target = ParseScheduleTarget(RequireText(bObj, "target", bCtx), $"{bCtx}.target");
                bool indoors = RequireBool(bObj, "indoors", bCtx);
                bool shelters = RequireBool(bObj, "sheltersInWeather", bCtx);
                blocks.Add(new ScheduleBlockSpec(activity, start, end, target, indoors, shelters));
            }

            if (blocks.Count == 0)
                throw new InvalidDataException($"{ctx}.blocks must define at least one daily block.");

            profiles[id] = new PeopleScheduleProfile(
                id,
                name,
                summary,
                jitter,
                rainThreshold,
                coldThreshold,
                delayMin,
                delayMax,
                eveningSocial,
                devotional,
                [.. blocks]);
        }

        if (profiles.Count == 0)
            throw new InvalidDataException($"{SchedulesFile}.schedules must define at least one schedule profile.");

        return new PeopleSchedulesConfig(innCapacity, new ReadOnlyDictionary<string, PeopleScheduleProfile>(profiles));
    }

    private static IReadOnlyDictionary<string, PersonRoleSpec> ReadRoles(
        string json,
        IReadOnlyDictionary<string, PeopleScheduleProfile> schedules,
        IReadOnlyDictionary<string, LookProfileSpec> looks)
    {
        using JsonDocument doc = JsonDocument.Parse(json);
        JsonElement root = RequireObject(doc.RootElement, RolesFile);
        JsonElement bandsEl = RequireArray(root, "ageBands", RolesFile);
        HashSet<PersonAgeBand> declaredBands = [];
        foreach (JsonElement item in bandsEl.EnumerateArray())
            declaredBands.Add(ParseAgeBand(RequireStringValue(item, $"{RolesFile}.ageBands"), RolesFile));
        foreach (PersonAgeBand required in Enum.GetValues<PersonAgeBand>())
            if (!declaredBands.Contains(required))
                throw new InvalidDataException($"{RolesFile}: ageBands must declare '{AgeBandName(required)}'.");

        JsonElement rolesEl = RequireObject(RequireProperty(root, "roles", RolesFile), $"{RolesFile}.roles");
        Dictionary<string, PersonRoleSpec> roles = new(StringComparer.Ordinal);
        foreach (JsonProperty entry in rolesEl.EnumerateObject())
        {
            string id = ValidateId(entry.Name, $"{RolesFile}.roles");
            string ctx = $"{RolesFile}.roles.{id}";
            JsonElement obj = RequireObject(entry.Value, ctx);
            string name = RequireText(obj, "name", ctx);
            string summary = RequireText(obj, "summary", ctx);
            string schedule = ValidateId(RequireText(obj, "schedule", ctx), $"{ctx}.schedule");
            if (!schedules.ContainsKey(schedule))
                throw new InvalidDataException($"{ctx}.schedule references unknown schedule '{schedule}' not in {SchedulesFile}.");
            bool placed = !obj.TryGetProperty("placed", out JsonElement placedEl) || placedEl.ValueKind switch
            {
                JsonValueKind.True => true,
                JsonValueKind.False => false,
                _ => throw new InvalidDataException($"{ctx}.placed must be a boolean."),
            };
            double femaleWeight = RequireNumber(obj, "femaleWeight", ctx, 0, double.MaxValue);
            double maleWeight = RequireNumber(obj, "maleWeight", ctx, 0, double.MaxValue);
            if (femaleWeight + maleWeight <= 0)
                throw new InvalidDataException($"{ctx} needs a positive femaleWeight or maleWeight.");

            Dictionary<PersonAgeBand, double> ageWeights = [];
            JsonElement awEl = RequireObject(RequireProperty(obj, "ageWeights", ctx), $"{ctx}.ageWeights");
            foreach (JsonProperty prop in awEl.EnumerateObject())
            {
                PersonAgeBand band = ParseAgeBand(prop.Name, $"{ctx}.ageWeights");
                ageWeights[band] = RequireNumberValue(prop.Value, $"{ctx}.ageWeights.{prop.Name}", 0, double.MaxValue);
            }

            double adultTotal = ageWeights.Where(pair => pair.Key != PersonAgeBand.Child).Sum(pair => pair.Value);
            if (id == ChildBand.Role ? ageWeights.GetValueOrDefault(PersonAgeBand.Child) <= 0 : adultTotal <= 0)
                throw new InvalidDataException($"{ctx}.ageWeights must have positive weight on a suitable age band.");

            Dictionary<Wealth, double> wealthAffinity = ReadWealthWeights(obj, "wealthAffinity", ctx);
            JsonElement biasEl = RequireObject(RequireProperty(obj, "bodyBias", ctx), $"{ctx}.bodyBias");
            RoleBodyBias bodyBias = new(
                ReadRange(biasEl, "height", $"{ctx}.bodyBias", -0.5, 0.5),
                ReadRange(biasEl, "muscle", $"{ctx}.bodyBias", -0.5, 0.5),
                ReadRange(biasEl, "fat", $"{ctx}.bodyBias", -0.5, 0.5));

            string[] wardrobeTags = ReadStringList(obj, "wardrobeTags", ctx, requiredNonEmpty: false);
            string[] traitTags = ReadStringList(obj, "traitTags", ctx, requiredNonEmpty: true);
            string[] lookProfiles = obj.TryGetProperty("lookProfiles", out _)
                ? ReadStringList(obj, "lookProfiles", ctx, requiredNonEmpty: false)
                : [];
            foreach (string profileId in lookProfiles)
            {
                if (!looks.ContainsKey(profileId))
                    throw new InvalidDataException($"{ctx}.lookProfiles references unknown look profile '{profileId}' not in {LooksFile}.");
            }

            roles[id] = new PersonRoleSpec(
                id,
                name,
                summary,
                schedule,
                placed,
                femaleWeight,
                maleWeight,
                new ReadOnlyDictionary<PersonAgeBand, double>(ageWeights),
                new ReadOnlyDictionary<Wealth, double>(wealthAffinity),
                bodyBias,
                wardrobeTags,
                traitTags,
                lookProfiles);
        }

        if (roles.Values.All(role => !role.Placed))
            throw new InvalidDataException($"{RolesFile} must define at least one placed role.");
        return new ReadOnlyDictionary<string, PersonRoleSpec>(roles);
    }

    private static PeopleSettlementsConfig ReadSettlements(string json, IReadOnlyDictionary<string, PersonRoleSpec> roles)
    {
        using JsonDocument doc = JsonDocument.Parse(json);
        JsonElement root = RequireObject(doc.RootElement, SettlementsFile);

        Dictionary<Fortune, double> fortuneDensity = [];
        JsonElement fdEl = RequireObject(RequireProperty(root, "fortuneDensity", SettlementsFile), $"{SettlementsFile}.fortuneDensity");
        foreach (Fortune fortune in Enum.GetValues<Fortune>())
            fortuneDensity[fortune] = RequireNumber(fdEl, fortune.ToString(), $"{SettlementsFile}.fortuneDensity", MinFortuneDensity, MaxFortuneDensity);

        JsonElement containersEl = RequireObject(RequireProperty(root, "containers", SettlementsFile), $"{SettlementsFile}.containers");
        Dictionary<string, BuildingContainerSpec> containers = new(StringComparer.Ordinal);
        foreach (JsonProperty entry in containersEl.EnumerateObject())
        {
            string id = ValidateId(entry.Name, $"{SettlementsFile}.containers");
            string ctx = $"{SettlementsFile}.containers.{id}";
            JsonElement obj = RequireObject(entry.Value, ctx);
            JsonElement housingEl = RequireObject(RequireProperty(obj, "housing", ctx), $"{ctx}.housing");
            HouseholdKind kind = ParseHouseholdKind(RequireText(housingEl, "kind", $"{ctx}.housing"), $"{ctx}.housing");
            int minH = RequireInt(housingEl, "minHousehold", $"{ctx}.housing", 0, 32);
            int maxH = RequireInt(housingEl, "maxHousehold", $"{ctx}.housing", minH, 32);
            double boarding = housingEl.TryGetProperty("boardingChance", out JsonElement bEl)
                ? RequireNumberValue(bEl, $"{ctx}.housing.boardingChance", 0, 1)
                : 0d;
            if (kind == HouseholdKind.None && maxH > 0)
                throw new InvalidDataException($"{ctx}.housing has kind 'none' so maxHousehold must be 0.");

            List<ContainerWorkPostSpec> posts = [];
            JsonElement postsEl = RequireArray(obj, "workposts", ctx);
            HashSet<string> postIds = new(StringComparer.Ordinal);
            foreach (JsonElement postItem in postsEl.EnumerateArray())
            {
                JsonElement pObj = RequireObject(postItem, $"{ctx}.workposts");
                string postId = ValidateId(RequireText(pObj, "postId", $"{ctx}.workposts"), $"{ctx}.workposts.postId");
                if (!postIds.Add(postId))
                    throw new InvalidDataException($"{ctx}.workposts defines duplicate postId '{postId}'.");
                string[] postRoles = ReadStringList(pObj, "roles", $"{ctx}.workposts.{postId}", requiredNonEmpty: true);
                foreach (string roleId in postRoles)
                    RequirePlacedRole(roleId, roles, $"{ctx}.workposts.{postId}");
                int min = RequireInt(pObj, "min", $"{ctx}.workposts.{postId}", 0, 16);
                int max = RequireInt(pObj, "max", $"{ctx}.workposts.{postId}", min, 16);
                bool prefersLiveIn = pObj.TryGetProperty("prefersLiveIn", out JsonElement liveEl) && liveEl.ValueKind switch
                {
                    JsonValueKind.True => true,
                    JsonValueKind.False => false,
                    _ => throw new InvalidDataException($"{ctx}.workposts.{postId}.prefersLiveIn must be a boolean."),
                };
                posts.Add(new ContainerWorkPostSpec(postId, postRoles, min, max, prefersLiveIn));
            }

            containers[id] = new BuildingContainerSpec(id, new ContainerHousingSpec(kind, minH, maxH, boarding), [.. posts]);
        }

        if (!containers.ContainsKey("house.cottage") || !containers.ContainsKey("house.town-house"))
            throw new InvalidDataException($"{SettlementsFile}.containers must define at least 'house.cottage' and 'house.town-house'.");

        JsonElement settlementsEl = RequireObject(RequireProperty(root, "settlements", SettlementsFile), $"{SettlementsFile}.settlements");
        Dictionary<SettlementKind, SettlementPopulationSpec> settlements = [];
        foreach (JsonProperty entry in settlementsEl.EnumerateObject())
        {
            if (!Enum.TryParse(entry.Name, ignoreCase: false, out SettlementKind kind))
                throw new InvalidDataException($"{SettlementsFile}.settlements names unknown SettlementKind '{entry.Name}'.");
            string ctx = $"{SettlementsFile}.settlements.{entry.Name}";
            JsonElement obj = RequireObject(entry.Value, ctx);
            string label = RequireText(obj, "label", ctx);
            string summary = RequireText(obj, "summary", ctx);
            Dictionary<string, double> unassigned = ReadRoleWeights(obj, "unassignedRoles", ctx, roles, requiredNonEmpty: true);
            Dictionary<string, double> capitalBonus = ReadRoleWeights(obj, "capitalBonusRoles", ctx, roles, requiredNonEmpty: false);
            Dictionary<string, double> farmedBonus = ReadRoleWeights(obj, "farmedBonusRoles", ctx, roles, requiredNonEmpty: false);
            Dictionary<Wealth, double> wealthMults = ReadWealthWeights(obj, "wealthMultipliers", ctx);
            settlements[kind] = new SettlementPopulationSpec(
                kind,
                label,
                summary,
                new ReadOnlyDictionary<string, double>(unassigned),
                new ReadOnlyDictionary<string, double>(capitalBonus),
                new ReadOnlyDictionary<string, double>(farmedBonus),
                new ReadOnlyDictionary<Wealth, double>(wealthMults));
        }

        foreach (SettlementKind required in Enum.GetValues<SettlementKind>())
            if (!settlements.ContainsKey(required))
                throw new InvalidDataException($"{SettlementsFile}.settlements is missing SettlementKind '{required}'.");

        return new PeopleSettlementsConfig(
            new ReadOnlyDictionary<Fortune, double>(fortuneDensity),
            new ReadOnlyDictionary<string, BuildingContainerSpec>(containers),
            new ReadOnlyDictionary<SettlementKind, SettlementPopulationSpec>(settlements));
    }

    private static PeopleLooksConfig ReadLooks(string json, ParahumanArchetypeCatalog? archetypes)
    {
        using JsonDocument doc = JsonDocument.Parse(json);
        JsonElement root = RequireObject(doc.RootElement, LooksFile);
        string skinMode = ValidateId(RequireText(root, "skinMode", LooksFile), $"{LooksFile}.skinMode");
        int irisPx = RequireInt(root, "irisPx", LooksFile, MinIrisPx, MaxIrisPx);
        var eyeColours = new Dictionary<string, string>(StringComparer.Ordinal);
        const string eyes = "eyeColours";
        foreach (JsonProperty entry in RequireObject(RequireProperty(root, eyes, LooksFile), $"{LooksFile}.{eyes}").EnumerateObject())
        {
            string key = ValidateId(entry.Name, $"{LooksFile}.{eyes}");
            string path = $"{LooksFile}.{eyes}.{key}";
            eyeColours[key] = RequireHexColour(RequireStringValue(entry.Value, path), path);
        }
        // No resident can draw a valid iris texture from an empty palette.
        if (eyeColours.Count == 0)
            throw new InvalidDataException($"{LooksFile}.{eyes} needs at least one iris colour.");

        Dictionary<PersonAgeBand, FloatRange> ageRanges = [];
        JsonElement arEl = RequireObject(RequireProperty(root, "ageRanges", LooksFile), $"{LooksFile}.ageRanges");
        foreach (PersonAgeBand band in Enum.GetValues<PersonAgeBand>())
            ageRanges[band] = ReadRange(arEl, AgeBandName(band), $"{LooksFile}.ageRanges", 0, 1);

        Dictionary<string, string> palettes = new(StringComparer.Ordinal);
        JsonElement palEl = RequireObject(RequireProperty(root, "palettes", LooksFile), $"{LooksFile}.palettes");
        foreach (JsonProperty entry in palEl.EnumerateObject())
        {
            string id = ValidateId(entry.Name, $"{LooksFile}.palettes");
            palettes[id] = RequireHexColour(RequireStringValue(entry.Value, $"{LooksFile}.palettes.{id}"), $"{LooksFile}.palettes.{id}");
        }

        if (palettes.Count == 0)
            throw new InvalidDataException($"{LooksFile}.palettes must define at least one palette colour.");

        Dictionary<string, LookProfileSpec> profiles = new(StringComparer.Ordinal);
        JsonElement profEl = RequireObject(RequireProperty(root, "profiles", LooksFile), $"{LooksFile}.profiles");
        foreach (JsonProperty entry in profEl.EnumerateObject())
        {
            string id = ValidateId(entry.Name, $"{LooksFile}.profiles");
            string ctx = $"{LooksFile}.profiles.{id}";
            JsonElement obj = RequireObject(entry.Value, ctx);
            string label = RequireText(obj, "label", ctx);
            string archetype = ValidateId(RequireText(obj, "archetype", ctx), $"{ctx}.archetype");
            string[] genderTexts = ReadStringList(obj, "genders", ctx, requiredNonEmpty: true);
            PersonGender[] genders = [.. genderTexts.Select(g => ParseGender(g, $"{ctx}.genders")).Distinct()];
            string[] matchTags = ReadStringList(obj, "matchTags", ctx, requiredNonEmpty: false);
            string[] wealthTexts = ReadStringList(obj, "wealths", ctx, requiredNonEmpty: false);
            Wealth[] wealths = [.. wealthTexts.Select(w => ParseWealth(w, $"{ctx}.wealths")).Distinct()];
            FloatRange heightRange = ReadRange(obj, "heightRange", ctx, MinHeightMetres, MaxHeightMetres);
            FloatRange muscleRange = ReadRange(obj, "muscleRange", ctx, 0, 1);
            FloatRange fatRange = ReadRange(obj, "fatRange", ctx, 0, 1);

            Dictionary<string, string> garments = new(StringComparer.Ordinal);
            if (obj.TryGetProperty("garmentSlots", out JsonElement gEl))
            {
                JsonElement gObj = RequireObject(gEl, $"{ctx}.garmentSlots");
                foreach (JsonProperty slot in gObj.EnumerateObject())
                {
                    string slotId = ValidateId(slot.Name, $"{ctx}.garmentSlots");
                    garments[slotId] = RequireStringValue(slot.Value, $"{ctx}.garmentSlots.{slotId}").Trim();
                    if (garments[slotId].Length == 0)
                        throw new InvalidDataException($"{ctx}.garmentSlots.{slotId} cannot be empty.");
                }
            }

            string[] preferredEnsembles = obj.TryGetProperty("preferredEnsembles", out JsonElement peEl)
                ? ReadStringList(obj, "preferredEnsembles", ctx, requiredNonEmpty: false)
                : [];
            if (archetypes is not null)
            {
                if (!archetypes.TryGet(archetype, out ParahumanArchetype arch))
                    throw new InvalidDataException($"{ctx}.archetype: references unknown overlay archetype '{archetype}'.");
                foreach (string ensId in preferredEnsembles)
                {
                    if (!arch.Ensembles.ContainsKey(ensId))
                        throw new InvalidDataException($"{ctx}.preferredEnsembles: unknown ensemble '{ensId}' on archetype '{archetype}'.");
                }
            }

            profiles[id] = new LookProfileSpec(
                id,
                label,
                archetype,
                genders,
                matchTags,
                wealths,
                heightRange,
                muscleRange,
                fatRange,
                new ReadOnlyDictionary<string, string>(garments),
                preferredEnsembles);
        }

        foreach (PersonGender gender in Enum.GetValues<PersonGender>())
            if (!profiles.Values.Any(profile => profile.Genders.Contains(gender)))
                throw new InvalidDataException($"{LooksFile}.profiles must cover gender '{gender.ToString().ToLowerInvariant()}'.");

        return new PeopleLooksConfig(
            skinMode,
            irisPx,
            new ReadOnlyDictionary<string, string>(eyeColours),
            new ReadOnlyDictionary<PersonAgeBand, FloatRange>(ageRanges),
            new ReadOnlyDictionary<string, string>(palettes),
            new ReadOnlyDictionary<string, LookProfileSpec>(profiles));
    }

    private static PeopleCulturesConfig ReadCultures(string json, IReadOnlyDictionary<string, string> palettes, TownCulture? culture)
    {
        using JsonDocument doc = JsonDocument.Parse(json);
        JsonElement root = RequireObject(doc.RootElement, CulturesFile);

        Dictionary<string, CulturalShadingSpec> shadings = new(StringComparer.Ordinal);
        JsonElement shEl = RequireObject(RequireProperty(root, "shadings", CulturesFile), $"{CulturesFile}.shadings");
        foreach (JsonProperty entry in shEl.EnumerateObject())
        {
            string id = ValidateId(entry.Name, $"{CulturesFile}.shadings");
            string ctx = $"{CulturesFile}.shadings.{id}";
            JsonElement obj = RequireObject(entry.Value, ctx);
            string name = RequireText(obj, "name", ctx);
            string summary = RequireText(obj, "summary", ctx);
            string[] femaleNames = ReadStringList(obj, "femaleNames", ctx, requiredNonEmpty: true);
            string[] maleNames = ReadStringList(obj, "maleNames", ctx, requiredNonEmpty: true);
            string[] surnames = ReadStringList(obj, "surnames", ctx, requiredNonEmpty: true);
            string[] skinTones = [.. ReadStringList(obj, "skinTones", ctx, requiredNonEmpty: true)
                .Select(c => RequireHexColour(c, $"{ctx}.skinTones"))];
            Dictionary<string, double> hairColours = ReadColourWeights(obj, "hairColours", ctx);
            string[] paletteBias = ReadStringList(obj, "paletteBias", ctx, requiredNonEmpty: true);
            foreach (string paletteId in paletteBias)
                if (!palettes.ContainsKey(paletteId))
                    throw new InvalidDataException($"{ctx}.paletteBias references unknown palette '{paletteId}' not in {LooksFile}.");
            string[] wardrobeTags = ReadStringList(obj, "wardrobeTags", ctx, requiredNonEmpty: false);
            ScheduleNudges nudges = ReadScheduleNudges(obj, ctx);

            shadings[id] = new CulturalShadingSpec(
                id,
                name,
                summary,
                femaleNames,
                maleNames,
                surnames,
                skinTones,
                new ReadOnlyDictionary<string, double>(hairColours),
                paletteBias,
                wardrobeTags,
                nudges);
        }

        foreach (string required in ConcreteShadings)
            if (!shadings.ContainsKey(required))
                throw new InvalidDataException($"{CulturesFile}.shadings must define '{required}'.");

        Dictionary<string, double> mixedWeights = new(StringComparer.Ordinal);
        JsonElement mixEl = RequireObject(RequireProperty(root, "mixedWeights", CulturesFile), $"{CulturesFile}.mixedWeights");
        foreach (JsonProperty entry in mixEl.EnumerateObject())
        {
            if (!shadings.ContainsKey(entry.Name))
                throw new InvalidDataException($"{CulturesFile}.mixedWeights references unknown shading '{entry.Name}'.");
            mixedWeights[entry.Name] = RequireNumberValue(entry.Value, $"{CulturesFile}.mixedWeights.{entry.Name}", 0, double.MaxValue);
        }

        if (mixedWeights.Values.Sum() <= 0)
            throw new InvalidDataException($"{CulturesFile}.mixedWeights must have positive total weight.");

        Dictionary<string, TraditionPeopleModifier> traditions = new(StringComparer.Ordinal);
        HashSet<string>? knownTraditions = culture?.All.Select(t => t.Id).ToHashSet(StringComparer.Ordinal);
        if (root.TryGetProperty("traditions", out JsonElement trEl))
        {
            JsonElement trObj = RequireObject(trEl, $"{CulturesFile}.traditions");
            foreach (JsonProperty entry in trObj.EnumerateObject())
            {
                string id = ValidateId(entry.Name, $"{CulturesFile}.traditions");
                if (knownTraditions is not null && !knownTraditions.Contains(id))
                    throw new InvalidDataException($"{CulturesFile}.traditions references unknown TownCulture tradition '{id}'.");
                string ctx = $"{CulturesFile}.traditions.{id}";
                JsonElement obj = RequireObject(entry.Value, ctx);
                string[] paletteBias = ReadStringList(obj, "paletteBias", ctx, requiredNonEmpty: false);
                foreach (string paletteId in paletteBias)
                    if (!palettes.ContainsKey(paletteId))
                        throw new InvalidDataException($"{ctx}.paletteBias references unknown palette '{paletteId}' not in {LooksFile}.");
                string[] wardrobeTags = ReadStringList(obj, "wardrobeTags", ctx, requiredNonEmpty: false);
                ScheduleNudges nudges = ReadScheduleNudges(obj, ctx);
                traditions[id] = new TraditionPeopleModifier(id, paletteBias, wardrobeTags, nudges);
            }
        }

        return new PeopleCulturesConfig(
            new ReadOnlyDictionary<string, double>(mixedWeights),
            new ReadOnlyDictionary<string, CulturalShadingSpec>(shadings),
            new ReadOnlyDictionary<string, TraditionPeopleModifier>(traditions));
    }

    private static void RequirePlacedRole(string roleId, IReadOnlyDictionary<string, PersonRoleSpec> roles, string ctx)
    {
        if (!roles.TryGetValue(roleId, out PersonRoleSpec? role))
            throw new InvalidDataException($"{ctx} references unknown role '{roleId}' not in {RolesFile}.");
        if (!role.Placed)
            throw new InvalidDataException($"{ctx} places role '{roleId}', which is marked placed=false in {RolesFile}.");
    }

    private static Dictionary<string, double> ReadRoleWeights(
        JsonElement parent,
        string property,
        string ctx,
        IReadOnlyDictionary<string, PersonRoleSpec> roles,
        bool requiredNonEmpty)
    {
        Dictionary<string, double> map = new(StringComparer.Ordinal);
        if (!parent.TryGetProperty(property, out JsonElement el))
        {
            if (requiredNonEmpty) throw new InvalidDataException($"{ctx} is missing '{property}'.");
            return map;
        }

        JsonElement obj = RequireObject(el, $"{ctx}.{property}");
        foreach (JsonProperty entry in obj.EnumerateObject())
        {
            RequirePlacedRole(entry.Name, roles, $"{ctx}.{property}");
            map[entry.Name] = RequireNumberValue(entry.Value, $"{ctx}.{property}.{entry.Name}", 0, double.MaxValue);
        }

        if (requiredNonEmpty && map.Values.Sum() <= 0)
            throw new InvalidDataException($"{ctx}.{property} must have positive total weight.");
        return map;
    }

    private static Dictionary<Wealth, double> ReadWealthWeights(JsonElement parent, string property, string ctx)
    {
        Dictionary<Wealth, double> map = [];
        JsonElement obj = RequireObject(RequireProperty(parent, property, ctx), $"{ctx}.{property}");
        foreach (Wealth wealth in Enum.GetValues<Wealth>())
            map[wealth] = RequireNumber(obj, wealth.ToString(), $"{ctx}.{property}", 0.01, 10.0);
        return map;
    }

    private static Dictionary<string, double> ReadColourWeights(JsonElement parent, string property, string ctx)
    {
        Dictionary<string, double> map = new(StringComparer.OrdinalIgnoreCase);
        JsonElement obj = RequireObject(RequireProperty(parent, property, ctx), $"{ctx}.{property}");
        foreach (JsonProperty entry in obj.EnumerateObject())
        {
            string colour = RequireHexColour(entry.Name, $"{ctx}.{property}");
            map[colour] = RequireNumberValue(entry.Value, $"{ctx}.{property}.{colour}", 0, double.MaxValue);
        }

        if (map.Values.Sum() <= 0)
            throw new InvalidDataException($"{ctx}.{property} must have positive total weight.");
        return map;
    }

    private static ScheduleNudges ReadScheduleNudges(JsonElement parent, string ctx)
    {
        if (!parent.TryGetProperty("scheduleNudges", out JsonElement el))
            return ScheduleNudges.Zero;
        JsonElement obj = RequireObject(el, $"{ctx}.scheduleNudges");
        double evening = obj.TryGetProperty("eveningSocial", out JsonElement eEl)
            ? RequireNumberValue(eEl, $"{ctx}.scheduleNudges.eveningSocial", -1, 1)
            : 0;
        double devotional = obj.TryGetProperty("devotional", out JsonElement dEl)
            ? RequireNumberValue(dEl, $"{ctx}.scheduleNudges.devotional", -1, 1)
            : 0;
        return new ScheduleNudges(evening, devotional);
    }

    private static FloatRange ReadRange(JsonElement parent, string property, string ctx, double minAllowed, double maxAllowed)
    {
        JsonElement arr = RequireArray(parent, property, ctx);
        if (arr.GetArrayLength() != 2)
            throw new InvalidDataException($"{ctx}.{property} must be a 2-element [min, max] array.");
        double min = RequireNumberValue(arr[0], $"{ctx}.{property}[0]", minAllowed, maxAllowed);
        double max = RequireNumberValue(arr[1], $"{ctx}.{property}[1]", min, maxAllowed);
        return new FloatRange(min, max);
    }

    private static string[] ReadStringList(JsonElement parent, string property, string ctx, bool requiredNonEmpty)
    {
        if (!parent.TryGetProperty(property, out JsonElement el))
        {
            if (requiredNonEmpty) throw new InvalidDataException($"{ctx} is missing '{property}'.");
            return [];
        }

        if (el.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException($"{ctx}.{property} must be a JSON array.");
        List<string> list = [];
        foreach (JsonElement item in el.EnumerateArray())
        {
            string text = RequireStringValue(item, $"{ctx}.{property}").Trim();
            if (text.Length == 0)
                throw new InvalidDataException($"{ctx}.{property} contains an empty string.");
            list.Add(text);
        }

        if (requiredNonEmpty && list.Count == 0)
            throw new InvalidDataException($"{ctx}.{property} must not be empty.");
        return [.. list];
    }

    private static JsonElement RequireProperty(JsonElement parent, string property, string ctx) =>
        parent.TryGetProperty(property, out JsonElement el)
            ? el
            : throw new InvalidDataException($"{ctx} is missing '{property}'.");

    private static JsonElement RequireObject(JsonElement el, string ctx) =>
        el.ValueKind == JsonValueKind.Object ? el : throw new InvalidDataException($"{ctx} must be a JSON object.");

    private static JsonElement RequireArray(JsonElement parent, string property, string ctx)
    {
        JsonElement el = RequireProperty(parent, property, ctx);
        return el.ValueKind == JsonValueKind.Array ? el : throw new InvalidDataException($"{ctx}.{property} must be a JSON array.");
    }

    private static string RequireText(JsonElement parent, string property, string ctx)
    {
        string value = RequireStringValue(RequireProperty(parent, property, ctx), $"{ctx}.{property}").Trim();
        if (value.Length == 0)
            throw new InvalidDataException($"{ctx}.{property} must be a non-empty string.");
        return value;
    }

    private static string RequireStringValue(JsonElement el, string ctx) =>
        el.ValueKind == JsonValueKind.String ? el.GetString()! : throw new InvalidDataException($"{ctx} must be a string.");

    private static double RequireNumber(JsonElement parent, string property, string ctx, double min, double max) =>
        RequireNumberValue(RequireProperty(parent, property, ctx), $"{ctx}.{property}", min, max);

    private static double RequireNumberValue(JsonElement el, string ctx, double min, double max)
    {
        if (el.ValueKind != JsonValueKind.Number)
            throw new InvalidDataException($"{ctx} must be a number.");
        double value = el.GetDouble();
        if (!double.IsFinite(value) || value < min || value > max)
            throw new InvalidDataException($"{ctx} value {value} is outside [{min}, {max}].");
        return value;
    }

    private static int RequireInt(JsonElement parent, string property, string ctx, int min, int max)
    {
        JsonElement el = RequireProperty(parent, property, ctx);
        if (el.ValueKind != JsonValueKind.Number || !el.TryGetInt32(out int value))
            throw new InvalidDataException($"{ctx}.{property} must be an integer.");
        if (value < min || value > max)
            throw new InvalidDataException($"{ctx}.{property} value {value} is outside [{min}, {max}].");
        return value;
    }

    private static string ValidateId(string id, string ctx)
    {
        if (id.Length == 0 || id.Any(c => !IdCharacters.Contains(c)))
            throw new InvalidDataException($"{ctx}: '{id}' is not a valid id (lower-case letters, digits, hyphens, dots).");
        return id;
    }

    private static string RequireHexColour(string text, string ctx)
    {
        string value = text.Trim();
        if (value.Length != 7 || value[0] != '#' || value.Skip(1).Any(c => !Uri.IsHexDigit(c)))
            throw new InvalidDataException($"{ctx}: '{text}' must be a #rrggbb hex colour.");
        return value.ToLowerInvariant();
    }

    internal static string AgeBandName(PersonAgeBand band) => band switch
    {
        PersonAgeBand.Child => "child",
        PersonAgeBand.YoungAdult => "youngAdult",
        PersonAgeBand.Adult => "adult",
        PersonAgeBand.MiddleAged => "middleAged",
        PersonAgeBand.Elder => "elder",
        _ => throw new ArgumentOutOfRangeException(nameof(band)),
    };

    private static PersonAgeBand ParseAgeBand(string text, string ctx) => text switch
    {
        "child" => PersonAgeBand.Child,
        "youngAdult" => PersonAgeBand.YoungAdult,
        "adult" => PersonAgeBand.Adult,
        "middleAged" => PersonAgeBand.MiddleAged,
        "elder" => PersonAgeBand.Elder,
        _ => throw new InvalidDataException($"{ctx}: unknown age band '{text}'."),
    };

    private static HouseholdKind ParseHouseholdKind(string text, string ctx) => text switch
    {
        "none" => HouseholdKind.None,
        "family" => HouseholdKind.Family,
        "boarding" => HouseholdKind.Boarding,
        "live-in" => HouseholdKind.LiveIn,
        _ => throw new InvalidDataException($"{ctx}: unknown household kind '{text}'."),
    };

    internal static PersonGender ParseGender(string text, string ctx) => text switch
    {
        "female" => PersonGender.Female,
        "male" => PersonGender.Male,
        _ => throw new InvalidDataException($"{ctx}: unknown gender '{text}'."),
    };

    private static bool RequireBool(JsonElement parent, string property, string ctx) =>
        RequireProperty(parent, property, ctx).ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => throw new InvalidDataException($"{ctx}.{property} must be a boolean."),
        };

    private static ScheduleTargetKind ParseScheduleTarget(string text, string ctx) => text switch
    {
        "home-indoors" => ScheduleTargetKind.HomeIndoors,
        "home-door" => ScheduleTargetKind.HomeDoor,
        "work-post" => ScheduleTargetKind.WorkPost,
        "market" => ScheduleTargetKind.Market,
        "inn" => ScheduleTargetKind.Inn,
        "quay" => ScheduleTargetKind.Quay,
        "garden" => ScheduleTargetKind.Garden,
        "street-stroll" => ScheduleTargetKind.StreetStroll,
        "shrine" => ScheduleTargetKind.Shrine,
        _ => throw new InvalidDataException($"{ctx}: unknown schedule target '{text}'."),
    };

    private static Wealth ParseWealth(string text, string ctx) =>
        Enum.TryParse(text, ignoreCase: false, out Wealth wealth)
            ? wealth
            : throw new InvalidDataException($"{ctx}: unknown wealth '{text}'.");
}
