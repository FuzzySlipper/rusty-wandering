using System.Collections.ObjectModel;
using System.Globalization;
using CraftSurvive.Game.Modules.Towns;
using CraftSurvive.Game.Modules.WorldGen;
using Rusty.Engine;
using RustyWorlds.Residents;
using WorldsBuilding = RustyWorlds.Towns.Building;

namespace CraftSurvive.Game.Modules.People;

/// <summary>
/// Wandering Years' adapter onto <see cref="RustyWorlds.Residents"/> (<see cref="WardrobeCatalog"/>,
/// <see cref="PlacePeopleGenerator"/>, <see cref="PieceAssemblyPlanner"/>, <see cref="WardrobeValidator"/>,
/// <see cref="WardrobeAssetLayout"/>, and <see cref="WorkplaceMatcher"/>) (#13442).
/// Built directly from staged <c>content/game/people/fitted/wardrobe.json</c>, <c>bodies.json</c>,
/// <c>content/game/people/*.json</c>, and <see cref="ParahumanArchetypeCatalog"/> so Wandering's Parahuman traits,
/// Leeward March cultural shadings, regional face-pool ancestries, child bands, and notable signature fits are
/// validated and planned through shared Rusty Worlds contracts.
/// </summary>
internal static class WanderingResidents
{
    internal const string FrameMale = "m_med_nrw";
    internal const string FrameFemale = "f_med_nrw";

    internal const string TraitTradition = "tradition";
    internal const string TraitParahumanPalette = "parahuman_palette";
    internal const string TraitParahumanArchetype = "parahuman_archetype";
    internal const string TraitEyewear = "eyewear";
    internal const string TraitFacePool = "face_pool";

    internal const string DefaultAncestryId = "northern";
    internal const string NoneTraitKey = "plain";

    /// <summary>Default near/far LOD hysteresis and culling thresholds for Wandering Years' fitted civilians.</summary>
    internal static PersonLodTuning DefaultLodTuning { get; } = new(
        FarEnterMetres: 22.0f,
        FarLeaveMetres: 19.0f,
        CullMetres: 220.0f,
        MaxOpensPerFrame: 2);

    private static readonly IReadOnlySet<string> IssuedHatIds = new HashSet<string>(StringComparer.Ordinal)
    {
        "line-shako", "marine-shako", "sailor-flat", "navy-peak",
    };

    private static readonly IReadOnlySet<string> OlderHairKeys = new HashSet<string>(StringComparer.Ordinal)
    {
        "receding", "thinning", "balding",
    };

    private static readonly IReadOnlySet<string> OlderInkKeys = new HashSet<string>(StringComparer.Ordinal)
    {
        "silver", "iron",
    };

    private static readonly IReadOnlyDictionary<string, int> DefaultGroomingWeights =
        new ReadOnlyDictionary<string, int>(new Dictionary<string, int>(StringComparer.Ordinal)
        {
            ["none"] = 38,
            ["moustache"] = 12,
            ["trim"] = 12,
            ["whiskers"] = 8,
            ["full"] = 8,
            ["bushy"] = 5,
            ["long"] = 4,
            ["swept"] = 4,
            ["chin-curtain"] = 3,
            ["mutton-chops"] = 3,
            ["van-dyke"] = 3,
            ["shadow"] = 6,
            ["stubble"] = 6,
        });

    private static readonly IReadOnlyDictionary<AdultAge, IReadOnlyDictionary<string, double>> DefaultGroomingAgeMultipliers =
        new ReadOnlyDictionary<AdultAge, IReadOnlyDictionary<string, double>>(new Dictionary<AdultAge, IReadOnlyDictionary<string, double>>
        {
            [AdultAge.Young] = new Dictionary<string, double>(StringComparer.Ordinal)
            {
                ["none"] = 2.0, ["shadow"] = 1.6, ["stubble"] = 1.5, ["moustache"] = 1.0,
                ["full"] = 0.25, ["long"] = 0.2, ["bushy"] = 0.25, ["whiskers"] = 0.4,
            },
            [AdultAge.Adult] = new Dictionary<string, double>(StringComparer.Ordinal)
            {
                ["none"] = 1.0, ["trim"] = 1.3, ["moustache"] = 1.2, ["full"] = 1.1,
            },
            [AdultAge.Older] = new Dictionary<string, double>(StringComparer.Ordinal)
            {
                ["none"] = 0.45, ["full"] = 2.2, ["whiskers"] = 2.0, ["long"] = 2.2, ["bushy"] = 1.8,
                ["shadow"] = 0.2, ["stubble"] = 0.25,
            },
        });

    /// <summary>Builds a frame-qualified hat key so shared winter hats on male and female frames never collide.</summary>
    internal static string HatKey(string frameId, string hatId) =>
        string.Equals(hatId, "none", StringComparison.Ordinal) ? "none" : $"{frameId}:{hatId}";

    /// <summary>Extracts the raw hat filename stem from a frame-qualified hat key.</summary>
    internal static string RawHatId(string hatKey)
    {
        int sep = hatKey.IndexOf(':');
        return sep >= 0 ? hatKey[(sep + 1)..] : hatKey;
    }

    /// <summary>Extracts the frame ID prefix from a frame-qualified hat key, or <see langword="null"/> if unqualified.</summary>
    internal static string? FrameOfHatKey(string hatKey)
    {
        int sep = hatKey.IndexOf(':');
        return sep > 0 ? hatKey[..sep] : null;
    }

    /// <summary>
    /// Builds a complete <see cref="WardrobeCatalog"/> from Wandering Years' staged <see cref="FittedFrame"/>s and
    /// <see cref="PeopleCatalog"/>, preserving Wandering's Parahuman traits (<see cref="TraitGroupSpec"/>),
    /// regional face-pool ancestries (<see cref="AncestrySpec"/>), Leeward March cultural shadings, and role/trade recipes.
    /// </summary>
    internal static WardrobeCatalog BuildCatalog(FittedFrame[] frames, PeopleCatalog people)
    {
        ArgumentNullException.ThrowIfNull(frames);
        ArgumentNullException.ThrowIfNull(people);

        Dictionary<string, FrameSpec> frameSpecs = new(StringComparer.Ordinal);
        Dictionary<string, int> bodyWeights = new(StringComparer.Ordinal);
        Dictionary<string, FaceSpec> faceSpecs = new(StringComparer.Ordinal);
        Dictionary<string, CutSpec> cutSpecs = new(StringComparer.Ordinal);
        Dictionary<string, HatSpec> hatSpecs = new(StringComparer.Ordinal);
        Dictionary<string, string[]> colours = new(StringComparer.Ordinal);
        Dictionary<string, string> inks = new(StringComparer.Ordinal)
        {
            ["silver"] = "#b8bdc2",
            ["iron"] = "#7a8086",
        };
        HashSet<string> usedBeards = new(StringComparer.Ordinal) { "none" };
        Dictionary<string, string> facePoolByFace = new(StringComparer.Ordinal);

        // Collect canonical hair inks from all Leeward March cultural shadings.
        List<string> baseInkKeys = [];
        foreach (CulturalShadingSpec shading in people.Cultures.Shadings.Values)
        {
            foreach (string hex in shading.HairColours.Keys.OrderBy(k => k, StringComparer.Ordinal))
            {
                string key = InkKeyForHex(hex);
                if (inks.TryAdd(key, hex))
                    baseInkKeys.Add(key);
            }
        }
        baseInkKeys.Sort(StringComparer.Ordinal);
        string[] naturalInks = baseInkKeys.Count > 0 ? [.. baseInkKeys] : ["silver"];

        foreach (FittedFrame frame in frames)
        {
            bool allowsBeard = frame.Gender == PersonGender.Male;
            frameSpecs[frame.Id] = frame.Bodies.ToFrameSpec(allowsBeard);
            foreach ((string buildKey, int weight) in frame.Bodies.MixedBodyWeights)
                bodyWeights[buildKey] = weight;

            string baseFaceId = frame.Faces[0].Id;
            foreach (FittedFace face in frame.Faces)
            {
                string[] faceInks = face.Age == "elder"
                    ? [.. naturalInks, "silver", "iron"]
                    : naturalInks;
                faceSpecs[face.Id] = new FaceSpec(
                    Frame: frame.Id,
                    Skin: ColorToHex(face.Skin),
                    Hair: face.Hair,
                    Inks: faceInks,
                    Older: string.Equals(face.Age, "elder", StringComparison.Ordinal));
                facePoolByFace[face.Id] = face.TownPool ?? DefaultAncestryId;
                foreach (string beard in face.Beards)
                    usedBeards.Add(beard);
            }

            foreach (FittedCut cut in frame.Outfits)
            {
                cutSpecs[cut.Id] = new CutSpec(
                    Frame: frame.Id,
                    Label: cut.Id,
                    BaseFace: baseFaceId,
                    Pattern: cut.Fabric,
                    Uniform: cut.Profiles.Length == 0,
                    BoundLegs: cut.HairFit is not null);
                foreach (FittedDye dye in cut.Dyes)
                {
                    colours.TryAdd(dye.Id, [ColorToHex(dye.Outer), ColorToHex(dye.Shirt), ColorToHex(dye.Legs)]);
                }
            }

            foreach (string hat in frame.BlockedHats)
            {
                string key = HatKey(frame.Id, hat);
                hatSpecs[key] = new HatSpec(
                    Frame: frame.Id,
                    Label: hat,
                    Fit: "block",
                    Shade: 0.30f,
                    Uniform: IssuedHatIds.Contains(hat));
            }

            foreach (string bonnet in frame.Bonnets)
            {
                string key = HatKey(frame.Id, bonnet);
                hatSpecs[key] = new HatSpec(
                    Frame: frame.Id,
                    Label: bonnet,
                    Fit: "sewn",
                    Shade: 0.22f,
                    Uniform: false);
            }
        }

        string[] eyes = [.. people.Looks.EyeColours.Keys.OrderBy(k => k, StringComparer.Ordinal)];

        Dictionary<string, int> grooming = new(StringComparer.Ordinal);
        foreach (string beard in usedBeards.OrderBy(k => k, StringComparer.Ordinal))
            grooming[beard] = DefaultGroomingWeights.TryGetValue(beard, out int w) ? w : 4;

        // Build civilian dress sets for every cultural shading (english, french, spanish) from real wardrobe.json profiles.
        Dictionary<string, RoleRecipe> sharedProfileRoles = BuildProfileRoles(frames);
        Dictionary<string, DressSetSpec> sets = new(StringComparer.Ordinal);
        foreach ((string shadingId, CulturalShadingSpec shading) in people.Cultures.Shadings)
        {
            sets[shadingId] = new DressSetSpec(
                Id: shadingId,
                Label: shading.Name,
                District: shadingId,
                Roles: sharedProfileRoles,
                SetKind: "civilian");
        }

        // Build TradeRecipe for every adult role in PeopleCatalog.Roles.
        Dictionary<string, TradeRecipe> trades = BuildTrades(people, sharedProfileRoles);

        // Build NamePoolSpec for every cultural shading plus "default".
        Dictionary<string, NamePoolSpec> names = new(StringComparer.Ordinal);
        foreach ((string shadingId, CulturalShadingSpec shading) in people.Cultures.Shadings)
        {
            names[shadingId] = BuildNamePool(shading);
        }
        if (names.TryGetValue("english", out NamePoolSpec? englishPool))
            names["default"] = englishPool;
        else if (names.Count > 0)
            names["default"] = names.Values.First();

        // Build Wandering's regional heritage ancestries (AncestrySpec) from townFacePools.
        (Dictionary<string, AncestrySpec> ancestries, Dictionary<string, IReadOnlyDictionary<string, double>> ancestryWeights) =
            BuildAncestries(frames, people, facePoolByFace);

        // Build Wandering's Parahuman and cultural trait groups (TraitGroupSpec).
        Dictionary<string, TraitGroupSpec> traitGroups = BuildTraitGroups(people);

        return new WardrobeCatalog(
            Frames: new ReadOnlyDictionary<string, FrameSpec>(frameSpecs),
            Faces: new ReadOnlyDictionary<string, FaceSpec>(faceSpecs),
            Cuts: new ReadOnlyDictionary<string, CutSpec>(cutSpecs),
            Hats: new ReadOnlyDictionary<string, HatSpec>(hatSpecs),
            Inks: new ReadOnlyDictionary<string, string>(inks),
            Colours: new ReadOnlyDictionary<string, string[]>(colours),
            Eyes: eyes,
            BodyWeights: new ReadOnlyDictionary<string, int>(bodyWeights),
            Grooming: new ReadOnlyDictionary<string, int>(grooming),
            Sets: new ReadOnlyDictionary<string, DressSetSpec>(sets),
            Trades: new ReadOnlyDictionary<string, TradeRecipe>(trades),
            Names: new ReadOnlyDictionary<string, NamePoolSpec>(names),
            OlderInks: OlderInkKeys,
            OlderHairs: OlderHairKeys,
            GroomingAgeMultipliers: DefaultGroomingAgeMultipliers,
            DefaultAncestry: ancestries.ContainsKey(DefaultAncestryId) ? DefaultAncestryId : ancestries.Keys.First(),
            AncestryWeights: new ReadOnlyDictionary<string, IReadOnlyDictionary<string, double>>(ancestryWeights),
            Ancestries: new ReadOnlyDictionary<string, AncestrySpec>(ancestries),
            TraitGroups: new ReadOnlyDictionary<string, TraitGroupSpec>(traitGroups));
    }

    /// <summary>
    /// Builds Wandering Years' <see cref="WardrobeAssetLayout"/> with custom <see cref="WardrobeAssetLayout.FitPieces"/>
    /// and <see cref="WardrobeAssetLayout.ValidateCustomAssets"/> hooks covering all staged fitted meshes, per-face
    /// grooming/hats/bonnets/gear, notable signatures, child bands, MotionBank clips, and iris paints.
    /// </summary>
    internal static WardrobeAssetLayout BuildAssetLayout(FittedFrame[] frames, PeopleCatalog people)
    {
        ArgumentNullException.ThrowIfNull(frames);
        ArgumentNullException.ThrowIfNull(people);

        Dictionary<string, FittedFrame> frameById = frames.ToDictionary(f => f.Id, StringComparer.Ordinal);
        Dictionary<string, FittedFace> faceById = new(StringComparer.Ordinal);
        Dictionary<string, FittedCut> cutById = new(StringComparer.Ordinal);
        Dictionary<string, string> beardRepresentative = new(StringComparer.Ordinal);
        Dictionary<string, string> hatRepresentative = new(StringComparer.Ordinal);

        foreach (FittedFrame frame in frames)
        {
            FittedFace baseFace = frame.Faces[0];
            foreach (FittedFace face in frame.Faces)
            {
                faceById[face.Id] = face;
                foreach (string beard in face.Beards)
                {
                    if (string.Equals(beard, "none", StringComparison.Ordinal)) continue;
                    string path = string.Equals(beard, "shadow", StringComparison.Ordinal)
                        ? $"{FittedWardrobe.Root}groom/{face.Id}-shadow-town.png"
                        : $"{FittedWardrobe.Root}groom/{face.Id}-{beard}.glb";
                    beardRepresentative.TryAdd(beard, path);
                }
            }

            foreach (FittedCut cut in frame.Outfits)
                cutById[cut.Id] = cut;

            foreach (string hat in frame.BlockedHats)
                hatRepresentative[HatKey(frame.Id, hat)] = $"{FittedWardrobe.Root}gear/{baseFace.Id}-{hat}.glb";

            foreach (string bonnet in frame.Bonnets)
                hatRepresentative[HatKey(frame.Id, bonnet)] = $"{FittedWardrobe.Root}gear/{baseFace.Id}-{bonnet}-{baseFace.Hair[0]}.glb";
        }

        string ResolveFabric(string key) =>
            cutById.TryGetValue(key, out FittedCut? cut)
                ? FittedWardrobe.Root + (cut.Fabric ?? cut.Mesh)
                : FittedWardrobe.Root + key;

        return new WardrobeAssetLayout(
            FaceModel: faceId => faceById.TryGetValue(faceId, out FittedFace? face)
                ? FittedWardrobe.Root + face.Town
                : $"{FittedWardrobe.Root}{faceId}-town.glb",
            FaceTexture: faceId => faceById.TryGetValue(faceId, out FittedFace? face)
                ? FittedWardrobe.Root + face.Portrait
                : $"{FittedWardrobe.Root}{faceId}-portrait.glb",
            FaceDryTexture: null,
            HairModel: (faceId, hair) => $"{FittedWardrobe.Root}groom/{faceId}-{hair}.glb",
            CutModel: cutId => cutById.TryGetValue(cutId, out FittedCut? cut)
                ? FittedWardrobe.Root + cut.Mesh
                : $"{FittedWardrobe.Root}{cutId}.glb",
            FabricTexture: ResolveFabric,
            TrimTexture: null,
            HatModel: hatKey => hatRepresentative.TryGetValue(hatKey, out string? rep)
                ? rep
                : $"{FittedWardrobe.Root}gear/{RawHatId(hatKey)}.glb",
            HatTexture: hatKey => hatRepresentative.TryGetValue(hatKey, out string? rep)
                ? rep
                : $"{FittedWardrobe.Root}gear/{RawHatId(hatKey)}.glb",
            BeardModel: beard => beardRepresentative.TryGetValue(beard, out string? rep)
                ? rep
                : $"{FittedWardrobe.Root}groom/{beard}.glb",
            EyeTexture: eyeKey => people.Looks.EyeColours.TryGetValue(eyeKey, out string? hex)
                ? $"{FittedWardrobe.Root}eyes/{hex[1..]}.png"
                : $"{FittedWardrobe.Root}eyes/{eyeKey}.png",
            FitPieces: (person, cut, lod, pieces) => FitWanderingPieces(frameById, faceById, person, cut, lod, pieces),
            ValidateCustomAssets: (catalog, assetExists, issues) => ValidateWanderingCustomAssets(frames, people, catalog, assetExists, issues));
    }

    /// <summary>Validates Wandering's wardrobe catalog, custom fitted assets, and any settlement places via <see cref="WardrobeValidator.ValidateAll"/>.</summary>
    internal static ValidationReport ValidateAll(
        FittedFrame[] frames,
        PeopleCatalog people,
        IReadOnlyList<PlacePeopleSpec> places,
        Func<string, bool> assetExists,
        WardrobeCatalog? catalog = null,
        WardrobeAssetLayout? layout = null)
    {
        WardrobeCatalog activeCatalog = catalog ?? BuildCatalog(frames, people);
        WardrobeAssetLayout activeLayout = layout ?? BuildAssetLayout(frames, people);
        return WardrobeValidator.ValidateAll(activeCatalog, places, activeLayout, assetExists);
    }

    /// <summary>
    /// Builds a declarative <see cref="PlacePeopleSpec"/> from a resolved Wandering <see cref="TownRoster"/> so
    /// <see cref="PlacePeopleGenerator"/>, <see cref="WardrobeValidator"/>, and <see cref="WorkplaceMatcher"/> operate
    /// directly over Wandering settlements while preserving deterministic resident IDs and cultural shadings.
    /// </summary>
    internal static PlacePeopleSpec BuildPlaceSpec(
        TownRoster roster,
        PeopleCatalog? people = null,
        bool pinResolvedResidents = true)
    {
        ArgumentNullException.ThrowIfNull(roster);

        string primaryPeople = !string.IsNullOrWhiteSpace(roster.ValleyShading) ? roster.ValleyShading : "english";
        Dictionary<string, double>? outsiderWeights = null;
        if (people is not null && people.Cultures.MixedWeights.Count > 1)
        {
            outsiderWeights = new Dictionary<string, double>(StringComparer.Ordinal);
            foreach ((string shading, double weight) in people.Cultures.MixedWeights)
            {
                if (!string.Equals(shading, primaryPeople, StringComparison.Ordinal) && weight > 0)
                    outsiderWeights[shading] = weight;
            }
        }

        double outsiderShare = roster.Kind == SettlementKind.Port ? 0.35
            : roster.Kind == SettlementKind.Town ? 0.20
            : 0.10;
        PlaceOutsidersSpec? outsiders = outsiderWeights is { Count: > 0 }
            ? new PlaceOutsidersSpec(outsiderShare, outsiderWeights)
            : null;

        if (!pinResolvedResidents)
        {
            Dictionary<string, int> tradeCounts = new(StringComparer.Ordinal);
            foreach (PersonRecord person in roster.People)
            {
                if (person.AgeBand == PersonAgeBand.Child || person.Origin != PersonOriginKind.TownSlot) continue;
                tradeCounts[person.RoleId] = tradeCounts.GetValueOrDefault(person.RoleId) + 1;
            }

            return new PlacePeopleSpec(
                Place: roster.SettlementKey,
                Seed: roster.WorldSeed,
                People: primaryPeople,
                Allegiance: primaryPeople,
                Outsiders: outsiders,
                Trades: tradeCounts);
        }

        List<PlaceResidentSpec> named = [];
        HashSet<string> usedNames = new(StringComparer.OrdinalIgnoreCase);
        foreach (PersonRecord person in roster.People)
        {
            if (person.AgeBand == PersonAgeBand.Child || person.Origin != PersonOriginKind.TownSlot) continue;

            string frame = person.Gender == PersonGender.Female ? FrameFemale : FrameMale;
            string age = MapAdultAge(person.AgeBand);
            string means = MapMeansBand(person.Wealth);
            string? pinnedName = usedNames.Add(person.FullName) ? person.FullName : null;
            Dictionary<string, string> traits = new(StringComparer.Ordinal)
            {
                [TraitParahumanPalette] = person.Look.PaletteId,
                [TraitParahumanArchetype] = person.Look.ArchetypeId,
            };
            if (people is null || people.Cultures.Traditions.ContainsKey(person.TraditionId))
                traits[TraitTradition] = person.TraditionId;

            named.Add(new PlaceResidentSpec(
                Id: person.Id.ShortHex,
                Trade: person.RoleId,
                Name: pinnedName,
                People: person.Shading,
                Allegiance: primaryPeople,
                Frame: frame,
                Age: age,
                Means: means,
                HomeKind: person.Home.ContainerKey,
                Traits: traits));
        }

        return new PlacePeopleSpec(
            Place: roster.SettlementKey,
            Seed: roster.WorldSeed,
            People: primaryPeople,
            Allegiance: primaryPeople,
            Outsiders: outsiders,
            Named: [.. named]);
    }

    /// <summary>Generates deterministic <see cref="DrawnPerson"/> residents for a Wandering place via <see cref="PlacePeopleGenerator.Generate"/>.</summary>
    internal static IReadOnlyList<DrawnPerson> GeneratePlace(
        WardrobeCatalog catalog,
        PlacePeopleSpec place,
        IReadOnlyDictionary<string, DrawnPerson>? keptById = null) =>
        PlacePeopleGenerator.Generate(catalog, place, keptById);

    /// <summary>
    /// Casts a live Wandering settlement's fitted residents through <see cref="PlacePeopleGenerator.Generate"/> so
    /// shared ancestry (<see cref="DrawnPerson.Ancestry"/>), age-weighted hair/beard grooming, and game traits
    /// (<see cref="TraitEyewear"/>, Parahuman palette/archetype, tradition) directly determine applicable live adult
    /// <see cref="PersonOriginKind.TownSlot"/> residents while preserving Wandering's deterministic IDs, seeds,
    /// children (<see cref="ChildFit"/>), and notable signatures (<see cref="SignatureFit"/>) (#13442).
    /// </summary>
    internal static Dictionary<PersonId, FittedLook> CastSettlement(
        FittedFrame[] frames,
        TownRoster roster,
        PeopleCatalog people,
        WardrobeCatalog catalog,
        out Dictionary<PersonId, DrawnPerson> drawnByPerson)
    {
        ArgumentNullException.ThrowIfNull(frames);
        ArgumentNullException.ThrowIfNull(roster);
        ArgumentNullException.ThrowIfNull(people);
        ArgumentNullException.ThrowIfNull(catalog);

        PlacePeopleSpec placeSpec = BuildPlaceSpec(roster, people, pinResolvedResidents: true);
        IReadOnlyList<DrawnPerson> generated = GeneratePlace(catalog, placeSpec);

        Dictionary<string, DrawnPerson> generatedByHex = new(generated.Count, StringComparer.Ordinal);
        foreach (DrawnPerson drawn in generated)
            generatedByHex[drawn.Id] = drawn;

        Dictionary<PersonId, DrawnPerson> rawByPerson = new(generated.Count);
        foreach (PersonRecord person in roster.People)
        {
            if (person.AgeBand == PersonAgeBand.Child || person.Origin != PersonOriginKind.TownSlot)
                continue;
            if (generatedByHex.TryGetValue(person.Id.ShortHex, out DrawnPerson? drawn))
                rawByPerson[person.Id] = drawn;
        }

        Dictionary<PersonId, FittedLook> cast = FittedFrame.ForTown(frames, roster.People, roster.Kind, rawByPerson, catalog);
        drawnByPerson = new Dictionary<PersonId, DrawnPerson>(rawByPerson.Count);
        foreach ((PersonId id, DrawnPerson raw) in rawByPerson)
            drawnByPerson[id] = cast.TryGetValue(id, out FittedLook? look) && look.Drawn is DrawnPerson synced ? synced : raw;
        return cast;
    }

    /// <summary>
    /// Synchronizes a generated <see cref="DrawnPerson"/> with a resident's resolved fitted look (distinct head,
    /// hair/beard, weather-modulated cut/dye/hat, and urban/rural body stature) while retaining their real
    /// <see cref="DrawnPerson.Id"/>, <see cref="DrawnPerson.Trade"/>, <see cref="DrawnPerson.People"/>,
    /// <see cref="DrawnPerson.Ancestry"/>, and <see cref="DrawnPerson.Traits"/> (#13442).
    /// </summary>
    internal static DrawnPerson SynchronizeDrawnLook(
        DrawnPerson drawn,
        string faceId,
        string hair,
        string beard,
        string cutId,
        string dyeId,
        string? rawHat,
        FittedBody body,
        WardrobeCatalog? catalog = null,
        string? facePool = null)
    {
        ArgumentNullException.ThrowIfNull(drawn);

        string hatKey = rawHat is not null && (catalog is null || catalog.Hats.ContainsKey(HatKey(drawn.Frame, rawHat)))
            ? HatKey(drawn.Frame, rawHat)
            : "none";

        DrawnPerson synced = drawn with
        {
            Face = faceId,
            Hair = hair,
            Beard = beard,
            Cut = cutId,
            Colour = dyeId,
            Hat = hatKey,
            Build = body.Key,
            HeightCm = body.HeightCm,
        };

        if (facePool is { Length: > 0 } && !string.Equals(synced.Trait(TraitFacePool), facePool, StringComparison.Ordinal))
            synced = synced.WithTrait(TraitFacePool, facePool);

        return synced;
    }

    /// <summary>Re-dresses an existing resident for a new trade via <see cref="PlacePeopleGenerator.RedressForTrade"/>.</summary>
    internal static DrawnPerson Redress(
        WardrobeCatalog catalog,
        PlacePeopleSpec place,
        DrawnPerson person,
        string newTradeKey,
        string? newShift = null,
        string? overrideSet = null,
        string? overrideLivery = null) =>
        PlacePeopleGenerator.RedressForTrade(catalog, place, person, newTradeKey, newShift, overrideSet, overrideLivery);

    /// <summary>Selects near/far/culled LOD with zero-allocation hysteresis via <see cref="PieceAssemblyPlanner.ChooseLod"/>.</summary>
    internal static PersonLod? ChooseLod(PersonLod? current, float distanceSquared, PersonLodTuning? tuning = null) =>
        PieceAssemblyPlanner.ChooseLod(current, distanceSquared, tuning ?? DefaultLodTuning);

    /// <summary>
    /// Computes the ordered <see cref="PersonAssemblyPlan"/> for a live <see cref="FittedLook"/> at <paramref name="lod"/>.
    /// Delegates to <see cref="PieceAssemblyPlanner.Plan"/> whenever <paramref name="catalog"/> and <paramref name="layout"/>
    /// cover the look's adult face and cut — consuming <see cref="FittedLook.Drawn"/> directly for live settlement adults
    /// generated by <see cref="PlacePeopleGenerator"/> — and applies the identical LOD and slot contract (Head at 0, Coat at 1,
    /// Hair at Near or hatless Far, Beard at Near only, Hat at Near and Far, Carry/Neck silhouettes, Near-only eyewear)
    /// for notable signature heads and child bands.
    /// </summary>
    internal static PersonAssemblyPlan PlanFittedLook(
        FittedLook look,
        bool portrait,
        PersonLod lod,
        WardrobeCatalog? catalog = null,
        WardrobeAssetLayout? layout = null)
    {
        ArgumentNullException.ThrowIfNull(look);

        PersonLod effectiveLod = portrait ? PersonLod.Near : lod;

        if (!portrait
            && catalog is not null
            && layout is not null
            && catalog.Faces.ContainsKey(look.Face.Id)
            && catalog.Cuts.ContainsKey(look.Cut.Id)
            && catalog.Frames.ContainsKey(look.Frame))
        {
            DrawnPerson planPerson = look.Drawn is DrawnPerson generated
                ? AttachLookPlanMarkers(SynchronizeDrawnLook(generated, look.Face.Id, look.Hair, look.Beard, look.Cut.Id, look.Dye.Id, look.Kit?.Hat, look.Body, catalog, look.Face.TownPool), look)
                : BuildManualPreviewPlanPerson(look, catalog);
            return PieceAssemblyPlanner.Plan(catalog, layout, planPerson, effectiveLod);
        }

        return BuildDirectFittedPlan(look, portrait, effectiveLod);
    }

    private static DrawnPerson AttachLookPlanMarkers(DrawnPerson person, FittedLook look)
    {
        Dictionary<string, string>? merged = null;
        void EnsureMerged() => merged ??= new Dictionary<string, string>(person.Traits, StringComparer.Ordinal);

        if (look.Kit?.Glasses is string glasses)
        {
            if (!string.Equals(person.Trait(TraitEyewear), glasses, StringComparison.Ordinal))
            {
                EnsureMerged();
                merged![TraitEyewear] = glasses;
            }
        }
        else if (person.HasTrait(TraitEyewear))
        {
            EnsureMerged();
            merged!.Remove(TraitEyewear);
        }

        if (look.Kit?.Neck is string neck) { EnsureMerged(); merged!["_neck"] = neck; }
        if (look.Kit?.Carry is string carry) { EnsureMerged(); merged!["_carry"] = carry; }
        if (look.HairFit is string hairFit) { EnsureMerged(); merged!["_hair_fit"] = hairFit; }
        if ((look.Kit?.BeardDrape ?? 0f) > 0f) { EnsureMerged(); merged!["_beard_drape"] = "1"; }

        return merged is null ? person : person with { Traits = merged };
    }

    private static DrawnPerson BuildManualPreviewPlanPerson(FittedLook look, WardrobeCatalog catalog)
    {
        string hatKey = look.Kit?.Hat is string rawHat && catalog.Hats.ContainsKey(HatKey(look.Frame, rawHat))
            ? HatKey(look.Frame, rawHat)
            : "none";
        return new DrawnPerson(
            Id: look.Key,
            Name: look.Face.Id,
            Trade: "townsfolk",
            Shift: null,
            People: "english",
            Allegiance: "english",
            Set: "english",
            Livery: null,
            Frame: look.Frame,
            Age: look.Face.Age == "elder" ? AdultAge.Older : look.Face.Age == "young" ? AdultAge.Young : AdultAge.Adult,
            Means: MeansBand.Modest,
            Face: look.Face.Id,
            Hair: look.Hair,
            Ink: catalog.Inks.Keys.First(),
            Eyes: catalog.Eyes[0],
            Build: look.Body.Key,
            HeightCm: look.Body.HeightCm,
            StatureM: catalog.Frames[look.Frame].StatureM,
            Cut: look.Cut.Id,
            Colour: look.Dye.Id,
            Hat: hatKey,
            Beard: look.Beard,
            HomeKind: null,
            WorkLine: null,
            RestLine: null,
            IsGuard: false,
            IsOutsider: false,
            Ancestry: look.Face.TownPool ?? catalog.DefaultAncestry,
            Traits: BuildLookPlanTraits(look));
    }

    /// <summary>Collects deduplicated far-first preload mesh paths across <paramref name="people"/> via <see cref="PieceAssemblyPlanner.CollectPreloadMeshes"/>.</summary>
    internal static string[] CollectPreloadMeshes(
        WardrobeCatalog catalog,
        WardrobeAssetLayout layout,
        IEnumerable<DrawnPerson> people) =>
        PieceAssemblyPlanner.CollectPreloadMeshes(catalog, layout, people);

    /// <summary>
    /// Matches a settlement's adult workers against its <see cref="RustyWorlds.Towns.Building"/> workplaces
    /// via <see cref="TownWorkplaces.BuildBuildings"/> and <see cref="WorkplaceMatcher.Match"/> (#13442).
    /// </summary>
    internal static WorkplaceReport MatchSettlementWorkplaces(
        TownRoster roster,
        TownPlan plan,
        TownContent townContent,
        PeopleCatalog people,
        WardrobeCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(roster);
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(townContent);
        ArgumentNullException.ThrowIfNull(people);
        ArgumentNullException.ThrowIfNull(catalog);

        IReadOnlyList<WorldsBuilding> buildings = TownWorkplaces.BuildBuildings(
            plan,
            townContent,
            hasContainer: people.Settlements.Containers.ContainsKey,
            capacityForContainer: key => people.Settlements.Containers.TryGetValue(key, out BuildingContainerSpec? c)
                ? c.WorkPosts.Sum(p => Math.Max(1, p.Max))
                : 0);

        PlacePeopleSpec spec = BuildPlaceSpec(roster, people, pinResolvedResidents: true);
        IReadOnlyList<DrawnPerson> drawn = GeneratePlace(catalog, spec);
        return TownWorkplaces.Match(drawn, catalog, buildings);
    }

    /// <summary>Creates an <see cref="IEngineContext.Content"/>-backed <c>assetExists</c> predicate.</summary>
    internal static Func<string, bool> AssetExistsInContent(IEngineContext engine)
    {
        ArgumentNullException.ThrowIfNull(engine);
        return relativePath =>
        {
            try
            {
                using ContentReference reference = engine.Content.OpenReference(new(relativePath));
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        };
    }

    private static PersonAssemblyPlan BuildDirectFittedPlan(FittedLook look, bool portrait, PersonLod lod)
    {
        List<PieceSpec> pieces = new(PieceAssemblyPlanner.MaxPartsPerPerson);
        string headPath = FittedWardrobe.Root + (portrait ? look.Face.Portrait : look.Face.Town);
        string coatPath = FittedWardrobe.Root + look.Cut.Mesh;
        string[] bodyMorph = [look.Body.Key];

        // 0. Head (primary near part in FittedFigure).
        pieces.Add(new PieceSpec(
            PersonPieceSlot.Head,
            headPath,
            $"head:{look.Face.Id}|{(portrait ? "portrait" : "town")}|{look.EyeColour ?? "default"}",
            []));

        // 1. Coat / outfit body below collar.
        pieces.Add(new PieceSpec(
            PersonPieceSlot.Coat,
            coatPath,
            $"coat:{look.Cut.Id}|{look.Dye.Id}|{look.Cut.Fabric ?? "-"}",
            bodyMorph));

        // 2. Hair (always at Near; kept at Far when bare-headed so hatless residents never turn bald).
        bool hasHat = look.Kit?.Hat is not null;
        if (lod == PersonLod.Near || !hasHat)
        {
            List<string> hairMorphs = [look.Body.Key];
            if (look.HairFit is string hairFit) hairMorphs.Add(hairFit);
            pieces.Add(new PieceSpec(
                PersonPieceSlot.Hair,
                FittedWardrobe.Root + look.HairMesh,
                $"hair:{look.Face.Id}|{look.Hair}|{look.Headwear}",
                [.. hairMorphs]));
        }

        // 3. Beard (Near only — drops cleanly at Far distance).
        if (lod == PersonLod.Near && look.BeardMesh is string beardMesh)
        {
            string[] beardMorphs = (look.Kit?.BeardDrape ?? 0f) > 0f ? ["beard_drape"] : [];
            pieces.Add(new PieceSpec(
                PersonPieceSlot.Beard,
                FittedWardrobe.Root + beardMesh,
                $"beard:{look.Face.Id}|{look.Beard}",
                beardMorphs));
        }

        // 4. Hat and kit accessories: Hat and prominent Carry/Neck silhouettes remain at Far; small spectacles drop at Far.
        if (look.Kit is FittedKit kit)
        {
            if (kit.Hat is not null)
            {
                string crown = look.Headwear == HatFit.Bonnet ? "-" + look.Hair : "";
                string hatMesh = $"{FittedWardrobe.Root}gear/{look.Face.Id}-{kit.Hat}{crown}.glb";
                pieces.Add(new PieceSpec(
                    PersonPieceSlot.Hat,
                    hatMesh,
                    $"hat:{look.Face.Id}|{kit.Hat}|{look.Headwear}",
                    []));
            }

            if (lod == PersonLod.Near && kit.Glasses is not null)
            {
                pieces.Add(new PieceSpec(
                    PersonPieceSlot.Ornament,
                    $"{FittedWardrobe.Root}gear/{look.Face.Id}-{kit.Glasses}.glb",
                    $"glasses:{look.Face.Id}|{kit.Glasses}",
                    []));
            }

            if (kit.Neck is not null)
            {
                pieces.Add(new PieceSpec(
                    PersonPieceSlot.Ornament,
                    $"{FittedWardrobe.Root}gear/{look.Face.Id}-{kit.Neck}.glb",
                    $"neck:{look.Face.Id}|{kit.Neck}",
                    []));
            }

            if (kit.Carry is not null)
            {
                pieces.Add(new PieceSpec(
                    PersonPieceSlot.Ornament,
                    $"{FittedWardrobe.Root}gear/{kit.Carry}.glb",
                    $"carry:{kit.Carry}",
                    bodyMorph));
            }
        }

        return new PersonAssemblyPlan(lod, look.Body.Scale, [.. pieces]);
    }

    private static Dictionary<string, string>? BuildLookPlanTraits(FittedLook look)
    {
        Dictionary<string, string>? traits = null;
        void Add(string k, string v)
        {
            traits ??= new Dictionary<string, string>(StringComparer.Ordinal);
            traits[k] = v;
        }

        if (look.Kit?.Glasses is string glasses) Add(TraitEyewear, glasses);
        if (look.Kit?.Neck is string neck) Add("_neck", neck);
        if (look.Kit?.Carry is string carry) Add("_carry", carry);
        if (look.HairFit is string hairFit) Add("_hair_fit", hairFit);
        if ((look.Kit?.BeardDrape ?? 0f) > 0f) Add("_beard_drape", "1");
        return traits;
    }

    private static void FitWanderingPieces(
        Dictionary<string, FittedFrame> frameById,
        Dictionary<string, FittedFace> faceById,
        DrawnPerson person,
        CutSpec cut,
        PersonLod lod,
        List<PieceSpec> pieces)
    {
        bool hasFace = faceById.TryGetValue(person.Face, out FittedFace? face);
        bool hasFrame = frameById.TryGetValue(person.Frame, out FittedFrame? frame);
        string? rawHat = string.Equals(person.Hat, "none", StringComparison.Ordinal) ? null : RawHatId(person.Hat);
        HatFit headwear = hasFrame ? frame!.HatFitFor(rawHat) : HatFit.Standard;
        string? neck = person.Trait("_neck");
        string? carry = person.Trait("_carry");
        string? hairFit = person.Trait("_hair_fit");
        bool beardDrape = person.HasTrait("_beard_drape");
        string? eyewear = person.Trait(TraitEyewear);

        PieceSpec? head = null;
        PieceSpec? coat = null;
        List<PieceSpec> extras = new(pieces.Count + 3);

        foreach (PieceSpec piece in pieces)
        {
            switch (piece.Slot)
            {
                case PersonPieceSlot.Head:
                    head = piece;
                    break;
                case PersonPieceSlot.Coat:
                    coat = piece;
                    break;
                case PersonPieceSlot.Hair:
                {
                    string wrap = hasFace && string.Equals(face!.WrapHair, person.Hair, StringComparison.Ordinal) && neck is not null ? "-wrap" : "";
                    string hatSuffix = headwear == HatFit.Blocked ? "-hat" : "";
                    string hairPath = $"{FittedWardrobe.Root}groom/{person.Face}-{person.Hair}{wrap}{hatSuffix}.glb";
                    string[] morphs = hairFit is not null ? [person.Build, hairFit] : [person.Build];
                    extras.Add(piece with { MeshPath = hairPath, MorphTargets = morphs });
                    break;
                }
                case PersonPieceSlot.Beard:
                {
                    // Shadow stubble is a face-paint texture, not a separate GLB mesh.
                    if (string.Equals(person.Beard, "shadow", StringComparison.Ordinal))
                        break;
                    string beardPath = $"{FittedWardrobe.Root}groom/{person.Face}-{person.Beard}.glb";
                    string[] morphs = beardDrape ? ["beard_drape"] : [];
                    extras.Add(piece with { MeshPath = beardPath, MorphTargets = morphs });
                    break;
                }
                case PersonPieceSlot.Hat when rawHat is not null:
                {
                    string crown = headwear == HatFit.Bonnet ? "-" + person.Hair : "";
                    string hatPath = $"{FittedWardrobe.Root}gear/{person.Face}-{rawHat}{crown}.glb";
                    extras.Add(piece with { MeshPath = hatPath, MorphTargets = [] });
                    break;
                }
                default:
                    extras.Add(piece);
                    break;
            }
        }

        // Near-only spectacles ornament; Carry and Neck silhouettes remain visible at Far.
        if (lod == PersonLod.Near && eyewear is not null)
        {
            extras.Add(new PieceSpec(
                PersonPieceSlot.Ornament,
                $"{FittedWardrobe.Root}gear/{person.Face}-{eyewear}.glb",
                $"glasses:{person.Face}|{eyewear}",
                []));
        }

        if (neck is not null)
        {
            extras.Add(new PieceSpec(
                PersonPieceSlot.Ornament,
                $"{FittedWardrobe.Root}gear/{person.Face}-{neck}.glb",
                $"neck:{person.Face}|{neck}",
                []));
        }

        if (carry is not null)
        {
            extras.Add(new PieceSpec(
                PersonPieceSlot.Ornament,
                $"{FittedWardrobe.Root}gear/{carry}.glb",
                $"carry:{carry}",
                [person.Build]));
        }

        // Canonical FittedFigure part order: Head at [0] (primaryNearPartIndex), Coat at [1], followed by Hair/Beard/Hat/Ornaments.
        pieces.Clear();
        if (head is not null) pieces.Add(head);
        if (coat is not null) pieces.Add(coat);
        pieces.AddRange(extras);
    }

    private static void ValidateWanderingCustomAssets(
        FittedFrame[] frames,
        PeopleCatalog people,
        WardrobeCatalog catalog,
        Func<string, bool> assetExists,
        List<ValidationIssue> issues)
    {
        void CheckAsset(string scope, string path)
        {
            if (!assetExists(path))
                issues.Add(new ValidationIssue(ValidationSeverity.Error, scope, $"Missing content asset '{path}'."));
        }

        // 1. MotionBank manifest & frame clip packs.
        CheckAsset("motion-bank", FittedWardrobe.MotionBankPath);

        foreach (FittedFrame frame in frames)
        {
            CheckAsset($"frame:{frame.Id}", $"{FittedWardrobe.Root}{frame.Id}.clips.glb");

            // 2. Per-face beards, shadow paints, scalp paints, wrap hair, blocked hats, pressed -hat hair, and bonnets.
            foreach (FittedFace face in frame.Faces)
            {
                string faceScope = $"face:{face.Id}";
                foreach (string hair in face.Hair)
                {
                    if (OlderHairKeys.Contains(hair))
                    {
                        CheckAsset(faceScope, $"{FittedWardrobe.Root}groom/{face.Id}-scalp-town.png");
                        CheckAsset(faceScope, $"{FittedWardrobe.Root}groom/{face.Id}-scalp-portrait.png");
                    }

                    foreach (string hat in frame.BlockedHats)
                    {
                        CheckAsset(faceScope, $"{FittedWardrobe.Root}groom/{face.Id}-{hair}-hat.glb");
                        CheckAsset(faceScope, $"{FittedWardrobe.Root}gear/{face.Id}-{hat}.glb");
                    }

                    foreach (string bonnet in frame.Bonnets)
                    {
                        CheckAsset(faceScope, $"{FittedWardrobe.Root}gear/{face.Id}-{bonnet}-{hair}.glb");
                    }
                }

                if (face.WrapHair is string wrapHair)
                    CheckAsset(faceScope, $"{FittedWardrobe.Root}groom/{face.Id}-{wrapHair}-wrap.glb");

                foreach (string beard in face.Beards)
                {
                    if (string.Equals(beard, "none", StringComparison.Ordinal)) continue;
                    if (string.Equals(beard, "shadow", StringComparison.Ordinal))
                    {
                        CheckAsset(faceScope, $"{FittedWardrobe.Root}groom/{face.Id}-shadow-town.png");
                        CheckAsset(faceScope, $"{FittedWardrobe.Root}groom/{face.Id}-shadow-portrait.png");
                    }
                    else
                    {
                        CheckAsset(faceScope, $"{FittedWardrobe.Root}groom/{face.Id}-{beard}.glb");
                    }
                }
            }

            // 3. Per-cut kit accessories (glasses, neckwear, carried gear).
            foreach (FittedCut cut in frame.Outfits)
            {
                string cutScope = $"cut:{cut.Id}";
                foreach (FittedKit kit in cut.Kits)
                {
                    if (kit.Carry is string carry)
                        CheckAsset(cutScope, $"{FittedWardrobe.Root}gear/{carry}.glb");

                    foreach (FittedFace face in frame.Faces)
                    {
                        if (kit.Glasses is string glasses)
                            CheckAsset(cutScope, $"{FittedWardrobe.Root}gear/{face.Id}-{glasses}.glb");
                        if (kit.Neck is string neck)
                            CheckAsset(cutScope, $"{FittedWardrobe.Root}gear/{face.Id}-{neck}.glb");
                    }
                }
            }

            // 4. Notable signature heads and signature kits.
            foreach ((PersonId notableId, SignatureFit sig) in frame.Signatures)
            {
                string sigScope = $"notable:{sig.Notable}";
                CheckAsset(sigScope, FittedWardrobe.Root + sig.Face.Town);
                CheckAsset(sigScope, FittedWardrobe.Root + sig.Face.Portrait);
                if (frame.Signature(notableId) is not FittedLook sigLook)
                {
                    issues.Add(new ValidationIssue(ValidationSeverity.Error, sigScope, $"Signature fit '{sig.Notable}' failed to resolve."));
                    continue;
                }

                CheckAsset(sigScope, FittedWardrobe.Root + sigLook.HairMesh);
                if (sigLook.BeardMesh is string beardMesh)
                    CheckAsset(sigScope, FittedWardrobe.Root + beardMesh);
                foreach (string gear in sigLook.Accessories())
                    CheckAsset(sigScope, FittedWardrobe.Root + gear);
            }

            // 5. All three child age bands (6-8, 9-12, 13-15): heads, clips, everyday cuts, hair, winter coat/cap/scarf/-hat hair.
            foreach (ChildFit child in frame.Children)
            {
                string childScope = $"child:{child.Face.Id}";
                CheckAsset(childScope, FittedWardrobe.Root + child.Face.Town);
                CheckAsset(childScope, FittedWardrobe.Root + child.Face.Portrait);
                CheckAsset(childScope, $"{FittedWardrobe.Root}{child.Face.Id}.clips.glb");
                CheckAsset(childScope, FittedWardrobe.Root + child.Winter.Mesh);

                foreach (FittedCut childCut in child.Cuts)
                    CheckAsset(childScope, FittedWardrobe.Root + childCut.Mesh);

                foreach (string hair in child.Face.Hair)
                {
                    CheckAsset(childScope, $"{FittedWardrobe.Root}groom/{child.Face.Id}-{hair}.glb");
                    CheckAsset(childScope, $"{FittedWardrobe.Root}groom/{child.Face.Id}-{hair}-hat.glb");
                }

                foreach (FittedKit winterKit in child.Winter.Kits)
                {
                    if (winterKit.Hat is string cap)
                        CheckAsset(childScope, $"{FittedWardrobe.Root}gear/{child.Face.Id}-{cap}.glb");
                    if (winterKit.Neck is string scarf)
                        CheckAsset(childScope, $"{FittedWardrobe.Root}gear/{child.Face.Id}-{scarf}.glb");
                }
            }
        }

        // 6. Verify every eye paint declared in PeopleCatalog.Looks exists.
        foreach ((string eyeKey, string hex) in people.Looks.EyeColours)
            CheckAsset($"eye:{eyeKey}", $"{FittedWardrobe.Root}eyes/{hex[1..]}.png");
    }

    private static Dictionary<string, RoleRecipe> BuildProfileRoles(FittedFrame[] frames)
    {
        Dictionary<string, RoleRecipe> roles = new(StringComparer.Ordinal);
        foreach (FittedFrame frame in frames)
        {
            string[] civilianHats =
            [
                "none",
                .. frame.BlockedHats.Where(h => !IssuedHatIds.Contains(h)).Select(h => HatKey(frame.Id, h)),
                .. frame.Bonnets.Select(h => HatKey(frame.Id, h)),
            ];

            Dictionary<string, List<FittedCut>> byProfile = new(StringComparer.Ordinal);
            foreach (FittedCut cut in frame.Outfits)
            {
                foreach (string profile in cut.Profiles)
                {
                    if (!byProfile.TryGetValue(profile, out List<FittedCut>? list))
                    {
                        list = [];
                        byProfile[profile] = list;
                    }
                    list.Add(cut);
                }
            }

            foreach ((string profileId, List<FittedCut> cuts) in byProfile)
            {
                string[] cutIds = [.. cuts.Select(c => c.Id).Distinct(StringComparer.Ordinal).OrderBy(k => k, StringComparer.Ordinal)];
                string[] dyeIds = [.. cuts.SelectMany(c => c.Dyes).Select(d => d.Id).Distinct(StringComparer.Ordinal).OrderBy(k => k, StringComparer.Ordinal)];
                roles[profileId] = new RoleRecipe(
                    TradeLabel: profileId,
                    Cuts: cutIds,
                    Hats: civilianHats,
                    Colours: dyeIds);
            }
        }

        return roles;
    }

    private static Dictionary<string, TradeRecipe> BuildTrades(
        PeopleCatalog people,
        IReadOnlyDictionary<string, RoleRecipe> profileRoles)
    {
        Dictionary<string, TradeRecipe> trades = new(StringComparer.Ordinal);
        foreach ((string roleId, PersonRoleSpec role) in people.Roles)
        {
            if (string.Equals(roleId, ChildBand.Role, StringComparison.Ordinal))
                continue;

            string[] maleSlots = ResolveRoleSlots(roleId, role, FrameMale, profileRoles);
            string[] femaleSlots = ResolveRoleSlots(roleId, role, FrameFemale, profileRoles);
            string? workplaceGood = TownWorkplaces.GoodKeyForRole(roleId);
            string[]? preferredKinds = TownWorkplaces.PreferredBuildingKindsForRole(roleId);

            Dictionary<string, int> ageWeights = new(StringComparer.Ordinal)
            {
                ["young"] = Math.Max(1, (int)Math.Round(role.AgeWeights.GetValueOrDefault(PersonAgeBand.YoungAdult) * 10d)),
                ["adult"] = Math.Max(1, (int)Math.Round((role.AgeWeights.GetValueOrDefault(PersonAgeBand.Adult) + role.AgeWeights.GetValueOrDefault(PersonAgeBand.MiddleAged)) * 10d)),
                ["older"] = Math.Max(1, (int)Math.Round(role.AgeWeights.GetValueOrDefault(PersonAgeBand.Elder) * 10d)),
            };

            IReadOnlyDictionary<string, double>? traitAffinities = string.Equals(roleId, "reckoner", StringComparison.Ordinal)
                ? new Dictionary<string, double>(StringComparer.Ordinal) { [TraitEyewear] = 3.0 }
                : null;

            trades[roleId] = new TradeRecipe(
                Key: roleId,
                Label: role.Name,
                Guard: false,
                RoleSlotsByFrame: new Dictionary<string, string[]>(StringComparer.Ordinal)
                {
                    [FrameMale] = maleSlots,
                    [FrameFemale] = femaleSlots,
                },
                WorkplaceGood: workplaceGood,
                PreferredBuildingKinds: preferredKinds,
                NeedsWorkplace: workplaceGood is not null,
                AgeWeights: ageWeights,
                CombineRoleSlots: roleId is "labourer" or "townsfolk",
                TraitAffinities: traitAffinities);
        }

        return trades;
    }

    private static string[] ResolveRoleSlots(
        string roleId,
        PersonRoleSpec role,
        string frameId,
        IReadOnlyDictionary<string, RoleRecipe> profileRoles)
    {
        bool female = string.Equals(frameId, FrameFemale, StringComparison.Ordinal);
        List<string> slots = [];

        if (role.LookProfiles is { Length: > 0 })
        {
            foreach (string lp in role.LookProfiles)
            {
                if (profileRoles.ContainsKey(lp) && IsProfileForFrame(lp, female))
                    slots.Add(lp);
            }
        }

        string[] defaults = (roleId, female) switch
        {
            ("reckoner", false) => ["townsman-scholar", "townsman-gentry"],
            ("reckoner", true) => ["townswoman-scholar", "townswoman-gentry"],
            ("dockhand", false) => ["townsman-dockside", "townsman-working"],
            ("dockhand", true) => ["townswoman-working", "townswoman-frontier"],
            ("crofter" or "gardener", false) => ["townsman-woodsman", "townsman-working"],
            ("crofter" or "gardener", true) => ["townswoman-frontier", "townswoman-working"],
            ("provisioner" or "trader" or "innkeeper" or "dry-goods-keeper" or "keeper", false) => ["townsman-merchant", "townsman-working"],
            ("provisioner" or "trader" or "innkeeper" or "dry-goods-keeper" or "keeper", true) => ["townswoman-merchant", "townswoman-working"],
            ("traveller", false) => ["explorer-male", "explorer-rider", "townsman-woodsman"],
            ("traveller", true) => ["explorer-female", "townswoman-frontier"],
            ("townsfolk", false) => ["townsman-gentry", "townsman-merchant", "townsman-working"],
            ("townsfolk", true) => ["townswoman-gentry", "townswoman-merchant", "townswoman-working"],
            (_, false) => ["townsman-working", "townsman-merchant"],
            (_, true) => ["townswoman-working", "townswoman-merchant"],
        };

        foreach (string candidate in defaults)
        {
            if (profileRoles.ContainsKey(candidate) && !slots.Contains(candidate, StringComparer.Ordinal))
                slots.Add(candidate);
        }

        if (slots.Count == 0)
        {
            slots.Add(female ? "townswoman-working" : "townsman-working");
        }

        return [.. slots];
    }

    private static bool IsProfileForFrame(string profileId, bool female) =>
        female
            ? profileId.StartsWith("townswoman-", StringComparison.Ordinal) || profileId.EndsWith("-female", StringComparison.Ordinal)
            : profileId.StartsWith("townsman-", StringComparison.Ordinal) || profileId.EndsWith("-male", StringComparison.Ordinal) || profileId.EndsWith("-rider", StringComparison.Ordinal);

    private static NamePoolSpec BuildNamePool(CulturalShadingSpec shading) => new(
        MaleGiven: shading.MaleNames,
        FemaleGiven: shading.FemaleNames,
        Surnames: shading.Surnames,
        GivenByFrame: new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            [FrameMale] = shading.MaleNames,
            [FrameFemale] = shading.FemaleNames,
        });

    private static (Dictionary<string, AncestrySpec> Ancestries, Dictionary<string, IReadOnlyDictionary<string, double>> Weights)
        BuildAncestries(FittedFrame[] frames, PeopleCatalog people, IReadOnlyDictionary<string, string> facePoolByFace)
    {
        Dictionary<string, double> poolWeights = new(StringComparer.Ordinal);
        foreach (FittedFrame frame in frames)
        {
            foreach ((string poolId, double weight) in frame.TownWeights)
                if (weight > 0) poolWeights.TryAdd(poolId, weight);
        }
        if (poolWeights.Count == 0)
            poolWeights[DefaultAncestryId] = 1.0;

        Dictionary<string, AncestrySpec> ancestries = new(StringComparer.Ordinal);
        IReadOnlyDictionary<string, string> readOnlyFacePools = new ReadOnlyDictionary<string, string>(
            new Dictionary<string, string>(facePoolByFace, StringComparer.Ordinal));
        foreach (string poolId in poolWeights.Keys.OrderBy(k => k, StringComparer.Ordinal))
        {
            ancestries[poolId] = new AncestrySpec(
                Traits: null,
                FaceTraits: new Dictionary<string, IReadOnlyDictionary<string, string>>(StringComparer.Ordinal)
                {
                    [TraitFacePool] = readOnlyFacePools,
                },
                SuppressBeard: false,
                NoneKey: NoneTraitKey);
        }

        Dictionary<string, IReadOnlyDictionary<string, double>> weightsByOrigin = new(StringComparer.Ordinal)
        {
            ["default"] = new ReadOnlyDictionary<string, double>(new Dictionary<string, double>(poolWeights, StringComparer.Ordinal)),
        };

        foreach (string shadingId in people.Cultures.Shadings.Keys)
        {
            Dictionary<string, double> originWeights = new(poolWeights, StringComparer.Ordinal);
            if (string.Equals(shadingId, "spanish", StringComparison.Ordinal) && originWeights.ContainsKey("iberian"))
                originWeights["iberian"] *= 1.75;
            else if (string.Equals(shadingId, "english", StringComparison.Ordinal) && originWeights.ContainsKey("northern"))
                originWeights["northern"] *= 1.40;
            weightsByOrigin[shadingId] = new ReadOnlyDictionary<string, double>(originWeights);
        }

        return (ancestries, weightsByOrigin);
    }

    private static Dictionary<string, TraitGroupSpec> BuildTraitGroups(PeopleCatalog people)
    {
        Dictionary<string, TraitGroupSpec> groups = new(StringComparer.Ordinal);

        // 1. Leeward March folk/religious traditions (non-visual cultural custom).
        if (people.Cultures.Traditions.Count > 0)
        {
            HashSet<string> traditionValues = new(people.Cultures.Traditions.Keys, StringComparer.Ordinal);
            Dictionary<string, double> uniformTraditions = new(StringComparer.Ordinal) { [NoneTraitKey] = 0.5 };
            foreach (string t in traditionValues.OrderBy(k => k, StringComparer.Ordinal))
                uniformTraditions[t] = 1.0;

            Dictionary<string, IReadOnlyDictionary<string, double>> tradByOrigin = new(StringComparer.Ordinal)
            {
                ["default"] = new ReadOnlyDictionary<string, double>(uniformTraditions),
            };
            foreach (string shadingId in people.Cultures.Shadings.Keys)
                tradByOrigin[shadingId] = tradByOrigin["default"];

            groups[TraitTradition] = new TraitGroupSpec(
                Key: TraitTradition,
                Values: traditionValues,
                WeightsByOrigin: tradByOrigin,
                NoneKey: NoneTraitKey,
                IncludeInTwinCheck: false);
        }

        // 2. Parahuman accent palettes (origin-weighted from CulturalShadingSpec.PaletteBias).
        if (people.Looks.Palettes.Count > 0)
        {
            HashSet<string> paletteValues = new(people.Looks.Palettes.Keys, StringComparer.Ordinal);
            Dictionary<string, double> defaultPalettes = new(StringComparer.Ordinal);
            foreach (string pal in paletteValues.OrderBy(k => k, StringComparer.Ordinal))
                defaultPalettes[pal] = 1.0;

            Dictionary<string, IReadOnlyDictionary<string, double>> palByOrigin = new(StringComparer.Ordinal)
            {
                ["default"] = new ReadOnlyDictionary<string, double>(defaultPalettes),
            };
            foreach ((string shadingId, CulturalShadingSpec shading) in people.Cultures.Shadings)
            {
                Dictionary<string, double> weighted = new(defaultPalettes, StringComparer.Ordinal);
                foreach (string favoured in shading.PaletteBias)
                    if (weighted.ContainsKey(favoured)) weighted[favoured] = 3.5;
                palByOrigin[shadingId] = new ReadOnlyDictionary<string, double>(weighted);
            }

            groups[TraitParahumanPalette] = new TraitGroupSpec(
                Key: TraitParahumanPalette,
                Values: paletteValues,
                WeightsByOrigin: palByOrigin,
                NoneKey: NoneTraitKey,
                IncludeInTwinCheck: true);
        }

        // 3. Parahuman overlay archetypes (gender-matched via TraitGroupSpec.WeightAdjuster).
        HashSet<string> maleArchetypes = new(StringComparer.Ordinal);
        HashSet<string> femaleArchetypes = new(StringComparer.Ordinal);
        HashSet<string> allArchetypes = new(StringComparer.Ordinal);
        foreach (LookProfileSpec prof in people.Looks.Profiles.Values)
        {
            allArchetypes.Add(prof.ArchetypeId);
            if (prof.Genders.Contains(PersonGender.Male)) maleArchetypes.Add(prof.ArchetypeId);
            if (prof.Genders.Contains(PersonGender.Female)) femaleArchetypes.Add(prof.ArchetypeId);
        }
        if (people.Archetypes is { } archCatalog)
        {
            foreach (ParahumanArchetype arch in archCatalog.All.Values)
            {
                allArchetypes.Add(arch.Id);
                if (arch.Gender == PersonGender.Male) maleArchetypes.Add(arch.Id);
                else femaleArchetypes.Add(arch.Id);
            }
        }
        if (allArchetypes.Count > 0)
        {
            Dictionary<string, double> archWeights = new(StringComparer.Ordinal);
            foreach (string archId in allArchetypes.OrderBy(k => k, StringComparer.Ordinal))
                archWeights[archId] = 1.0;

            groups[TraitParahumanArchetype] = new TraitGroupSpec(
                Key: TraitParahumanArchetype,
                Values: allArchetypes,
                WeightsByOrigin: new Dictionary<string, IReadOnlyDictionary<string, double>>(StringComparer.Ordinal)
                {
                    ["default"] = new ReadOnlyDictionary<string, double>(archWeights),
                },
                NoneKey: NoneTraitKey,
                IncludeInTwinCheck: true,
                WeightAdjuster: (ctx, key, weight) =>
                {
                    if (string.Equals(key, NoneTraitKey, StringComparison.Ordinal)) return weight;
                    bool female = string.Equals(ctx.Frame, FrameFemale, StringComparison.Ordinal);
                    return female
                        ? (femaleArchetypes.Contains(key) ? weight : 0.0)
                        : (maleArchetypes.Contains(key) ? weight : 0.0);
                });
        }

        // 4. Fitted eyewear (spectacles) with age-weighted WeightAdjuster and reckoner trade affinity.
        HashSet<string> eyewearValues = new(["round-spectacles", "pince-nez-spectacles"], StringComparer.Ordinal);
        IReadOnlyDictionary<string, double> defaultEyewear = new ReadOnlyDictionary<string, double>(
            new Dictionary<string, double>(StringComparer.Ordinal)
            {
                [NoneTraitKey] = 82.0,
                ["round-spectacles"] = 12.0,
                ["pince-nez-spectacles"] = 6.0,
            });
        groups[TraitEyewear] = new TraitGroupSpec(
            Key: TraitEyewear,
            Values: eyewearValues,
            WeightsByOrigin: new Dictionary<string, IReadOnlyDictionary<string, double>>(StringComparer.Ordinal)
            {
                ["default"] = defaultEyewear,
            },
            NoneKey: NoneTraitKey,
            IncludeInTwinCheck: true,
            WeightAdjuster: static (ctx, key, weight) =>
                !string.Equals(key, NoneTraitKey, StringComparison.Ordinal) && ctx.Age == AdultAge.Older
                    ? weight * 2.5
                    : weight);

        return groups;
    }

    private static string MapAdultAge(PersonAgeBand band) => band switch
    {
        PersonAgeBand.YoungAdult => "young",
        PersonAgeBand.Elder => "older",
        _ => "adult",
    };

    private static string MapMeansBand(Wealth wealth) => wealth switch
    {
        Wealth.Modest => "modest",
        Wealth.Rich => "wealthy",
        _ => "comfortable",
    };

    private static string InkKeyForHex(string hex) => "ink_" + hex.TrimStart('#').ToLowerInvariant();

    private static string ColorToHex(Color c)
    {
        int r = Math.Clamp((int)MathF.Round(c.R * 255f), 0, 255);
        int g = Math.Clamp((int)MathF.Round(c.G * 255f), 0, 255);
        int b = Math.Clamp((int)MathF.Round(c.B * 255f), 0, 255);
        return string.Create(CultureInfo.InvariantCulture, $"#{r:x2}{g:x2}{b:x2}");
    }
}
