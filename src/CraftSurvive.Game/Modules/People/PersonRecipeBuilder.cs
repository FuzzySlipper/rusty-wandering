using System.Globalization;
using System.Text.Json;
using CraftSurvive.Game.Modules.Weather;
using RustyWorlds.Residents;

namespace CraftSurvive.Game.Modules.People;

/// <summary>
/// Translates a decoupled <see cref="PersonLookSpec"/> (plus gender and <c>RecipeSeed</c>) into a deterministic ~1 KB
/// <c>parahuman/1</c> UTF-8 JSON recipe consumable by Rusty Engine's <c>ICharactersService.CreateBody</c> (#11641, #11711).
/// Drives all faces, hair, beards, garments, accessories, and colorways strictly from staged
/// <c>parahuman-archetype/1</c> definitions (<see cref="ParahumanArchetypeCatalog"/>) and their coherent
/// <see cref="ParahumanEnsemble"/> templates — never branching on gameplay roles, schedules, or settlement names.
/// </summary>
internal static class PersonRecipeBuilder
{
    private const string Schema = "parahuman/1";
    private const string Preset = "mpfb-wayfarer";
    private const string DefaultIrisId = "amiga-crisp";

    // Grounded MPFB2 morph ranges consumed by parahuman-core (`morph.rs`): keeps proportions near neutral (~7.0-7.4
    // heads tall) instead of activating `idealproportions` at 0.80, and maps LookSpec.FatParam into Townsfolk weight.
    private const double ProportionsMin = 0.38;
    private const double ProportionsSpan = 0.20;
    private const double HeadSizeMin = 1.04;
    private const double HeadSizeSpan = 0.05;
    private const double WeightBase = 0.28;
    private const double WeightFatScale = 0.90;
    private const double WeightMin = 0.24;
    private const double WeightMax = 0.78;
    private const double MaleChestMin = 0.06;
    private const double MaleChestSpan = 0.08;
    private const double FemaleChestMin = 0.34;
    private const double FemaleChestSpan = 0.20;
    private const double FacialMorphHalfRange = 0.22;

    private const double BeardMinAgeParam = 0.24;
    private const double YoungFaceMaxAgeParam = 0.24;
    private const double ElderFaceMinAgeParam = 0.72;
    private const double CulturalAccentBlendChance = 0.45;

    private const string DefaultTopColor = "#d6ccb8";
    private const string DefaultBottomColor = "#3b3e46";
    private const string DefaultShoeColor = "#32241b";
    private const string DefaultHatColor = "#353e4a";
    private const string DefaultBonnetColor = "#d6ccb8";

    private static readonly string[] LeatherColours = ["#32241b", "#3d2b1f", "#2b221d"];
    private static readonly string[] AustereColours = ["#35393e", "#43484e", "#2d3238", "#50565c"];

    /// <summary>Builds a deterministic UTF-8 <c>parahuman/1</c> JSON recipe for one resident.</summary>
    internal static byte[] BuildUtf8(
        PersonRecord person,
        ParahumanArchetypeCatalog? archetypes = null,
        bool includeGarments = true,
        EnvironmentChannels weather = default,
        DrawnPerson? drawn = null)
    {
        ArgumentNullException.ThrowIfNull(person);
        return BuildUtf8(person.Look, person.Gender, person.RecipeSeed, archetypes, includeGarments,
            PeopleWeatherClothing.Resolve(weather), drawn);
    }

    /// <summary>Builds a deterministic UTF-8 <c>parahuman/1</c> JSON recipe for one resident under a pre-resolved weather tier (#11712).</summary>
    internal static byte[] BuildUtf8(
        PersonRecord person,
        ParahumanArchetypeCatalog? archetypes,
        bool includeGarments,
        ClothingWeatherTier weatherTier,
        DrawnPerson? drawn = null)
    {
        ArgumentNullException.ThrowIfNull(person);
        return BuildUtf8(person.Look, person.Gender, person.RecipeSeed, archetypes, includeGarments, weatherTier, drawn);
    }

    /// <summary>Backwards-compatible overload preserving existing test call sites.</summary>
    internal static byte[] BuildUtf8(PersonRecord person, bool includeGarments) =>
        BuildUtf8(person, archetypes: null, includeGarments: includeGarments, weatherTier: ClothingWeatherTier.Fair);

    /// <summary>Builds a deterministic UTF-8 <c>parahuman/1</c> JSON recipe from decoupled look inputs and loaded overlay archetypes.</summary>
    internal static byte[] BuildUtf8(
        PersonLookSpec look,
        PersonGender gender,
        ulong recipeSeed,
        ParahumanArchetypeCatalog? archetypes = null,
        bool includeGarments = true,
        EnvironmentChannels weather = default,
        DrawnPerson? drawn = null) =>
        BuildUtf8(look, gender, recipeSeed, archetypes, includeGarments, PeopleWeatherClothing.Resolve(weather), drawn);

    /// <summary>Builds a deterministic UTF-8 <c>parahuman/1</c> JSON recipe under a pre-resolved weather tier (#11712).</summary>
    internal static byte[] BuildUtf8(
        PersonLookSpec look,
        PersonGender gender,
        ulong recipeSeed,
        ParahumanArchetypeCatalog? archetypes,
        bool includeGarments,
        ClothingWeatherTier weatherTier,
        DrawnPerson? drawn = null)
    {
        ArgumentNullException.ThrowIfNull(look);

        bool isMale = gender == PersonGender.Male;

        // Deterministic MPFB2 body & facial morphs read by parahuman-core (`morph.rs`).
        double bodyWeight = Math.Clamp(WeightBase + (look.FatParam * WeightFatScale), WeightMin, WeightMax);
        double proportions = ProportionsMin + (Unit(recipeSeed, "body") * ProportionsSpan);
        double headSize = HeadSizeMin + (Unit(recipeSeed, "head-size") * HeadSizeSpan);
        double chestShape = isMale
            ? MaleChestMin + (Unit(recipeSeed, "chest") * MaleChestSpan)
            : FemaleChestMin + (Unit(recipeSeed, "chest") * FemaleChestSpan);
        double jawWidth = (Unit(recipeSeed, "jaw") * 2.0 - 1.0) * FacialMorphHalfRange;
        double cheekbones = (Unit(recipeSeed, "cheek") * 2.0 - 1.0) * FacialMorphHalfRange;
        double noseLength = (Unit(recipeSeed, "nose-len") * 2.0 - 1.0) * FacialMorphHalfRange;
        double noseWidth = (Unit(recipeSeed, "nose-w") * 2.0 - 1.0) * FacialMorphHalfRange;

        string archetypeId = drawn?.Trait(WanderingResidents.TraitParahumanArchetype) ?? look.ArchetypeId;
        ParahumanArchetype? baseArch = archetypes?.Resolve(archetypeId, gender);

        // Face, hair, and optional facial hair stay anchored to the resident's own archetype so weather shifts never alter identity.
        ParahumanFaceSet? face = baseArch is not null ? SelectFace(baseArch.FaceSets, look.AgeParam, recipeSeed) : null;
        string? hairId = baseArch is not null ? PickWardrobe(baseArch.WardrobePools, "hair", recipeSeed) : null;
        string? beardId = isMale && look.AgeParam >= BeardMinAgeParam && baseArch is not null
            ? PickWardrobe(baseArch.WardrobePools, "beard", recipeSeed)
            : null;

        ParahumanArchetype? clothingArch = baseArch;
        ParahumanEnsemble? ensemble = null;
        if (baseArch is not null && archetypes is not null)
        {
            (clothingArch, ensemble) = PeopleWeatherClothing.SelectParahumanEnsemble(archetypes, baseArch, gender, recipeSeed, weatherTier);
            ensemble ??= SelectEnsemble(clothingArch, look.EnsembleId, recipeSeed);
        }
        ParahumanColorway? colorway = clothingArch is not null ? SelectColorway(clothingArch, ensemble, recipeSeed) : null;

        // Resolve colorway slots + subtle cultural/tradition accent modulation (never breaking harmony).
        bool austere = look.WardrobeTags.Contains("austere-trim", StringComparer.OrdinalIgnoreCase);
        string accentColour = austere
            ? PickString(AustereColours, recipeSeed, "austere")
            : look.AccentColour;

        string topColour = ResolveColorwaySlot(colorway, "top", DefaultTopColor);
        string bottomColour = ResolveColorwaySlot(colorway, "bottom", DefaultBottomColor);
        string cloakColour = ResolveColorwaySlot(colorway, "cloak", accentColour);
        string hatColour = ResolveColorwaySlot(colorway, "hat", isMale ? DefaultHatColor : DefaultBonnetColor);
        string neckColour = ResolveColorwaySlot(colorway, "neck", accentColour);
        string shoeColour = PickString(LeatherColours, recipeSeed, "boots-colour");

        // Blend regional shading / tradition accent into outerwear or neckwear on a subset of residents
        // so French/Spanish/English towns and traditions read distinctly without breaking ensemble harmony.
        if (austere)
        {
            cloakColour = accentColour;
            hatColour = PickString(AustereColours, recipeSeed, "austere-hat");
        }
        else if (KeyedDraw.Chance(recipeSeed, "recipe", "culture-blend", CulturalAccentBlendChance))
        {
            cloakColour = accentColour;
            neckColour = accentColour;
        }

        string outfitTop = "none";
        string outfitNeckline = isMale ? "folded" : "crew";
        double sleeveLength = isMale ? 1.06 : 1.04;
        double hemLength = isMale ? -0.06 : -0.14;
        string outfitBottom = "none";
        string outfitCloak = "none";
        string outfitBelt = "none";
        string outfitShoes = "none";
        double outfitFit = ensemble?.Fit ?? (isMale ? 0.60 : 0.62);
        double outfitFullness = ensemble?.Fullness ?? (isMale ? 0.42 : 0.44);

        string? topTexture = null;
        string? bottomTexture = null;
        string? cloakTexture = null;
        string? topTint = null;
        string? bottomTint = null;
        string? cloakTint = null;

        Dictionary<string, string> wardrobe = new(StringComparer.Ordinal);
        Dictionary<string, string> wardrobeTints = new(StringComparer.Ordinal);
        if (hairId is not null) wardrobe["hair"] = hairId;
        if (beardId is not null) wardrobe["beard"] = beardId;

        if (includeGarments && ensemble is not null && clothingArch is not null)
        {
            ParahumanOutfitChoice? topChoice = PickWeightedOutfit(ensemble.Top, recipeSeed, "ens-top");
            if (topChoice is not null && !string.Equals(topChoice.Style, "none", StringComparison.Ordinal))
            {
                outfitTop = topChoice.Style;
                if (topChoice.Neckline is not null) outfitNeckline = topChoice.Neckline;
                if (topChoice.SleeveLength is double sl) sleeveLength = sl;
                if (topChoice.HemLength is double hl) hemLength = hl;
                topTexture = topChoice.Texture;
                if (archetypes!.IsGarmentTintable(topTexture))
                {
                    // One-piece robe day-dresses carry the dress's colorway or cultural accent; shirts keep grounded colorway/linen.
                    bool isDress = string.Equals(outfitTop, "robe", StringComparison.Ordinal) && !isMale;
                    topTint = isDress && KeyedDraw.Chance(recipeSeed, "recipe", "dress-accent", CulturalAccentBlendChance) ? accentColour : topColour;
                }
            }

            ParahumanOutfitChoice? bottomChoice = PickWeightedOutfit(ensemble.Bottom, recipeSeed, "ens-bottom");
            if (bottomChoice is not null && !string.Equals(bottomChoice.Style, "none", StringComparison.Ordinal))
            {
                outfitBottom = bottomChoice.Style;
                bottomTexture = bottomChoice.Texture;
                if (archetypes!.IsGarmentTintable(bottomTexture))
                    bottomTint = bottomColour;
            }

            ParahumanOutfitChoice[] cloakPool = PeopleWeatherClothing.ModulateParahumanCloaks(ensemble.Cloak, weatherTier);
            ParahumanOutfitChoice? cloakChoice = PickWeightedOutfit(cloakPool, recipeSeed, "ens-cloak");
            if (cloakChoice is not null && !string.Equals(cloakChoice.Style, "none", StringComparison.Ordinal))
            {
                outfitCloak = cloakChoice.Style;
                cloakTexture = cloakChoice.Texture;
                if (archetypes!.IsGarmentTintable(cloakTexture))
                    cloakTint = cloakColour;
            }

            outfitBelt = ensemble.BeltMode;
            outfitShoes = "boots";

            // Resolve ensemble-scoped 3D wardrobe accessories (hat, neck, eyewear, satchel, pack, bandolier, boots, belt).
            string[] accessorySlots = ["boots", "belt", "hat", "neck", "eyewear", "satchel", "pack", "bandolier"];
            foreach (string slot in accessorySlots)
            {
                string? pieceId;
                if (drawn is not null && string.Equals(slot, "eyewear", StringComparison.Ordinal))
                {
                    pieceId = drawn.Trait(WanderingResidents.TraitEyewear);
                }
                else
                {
                    pieceId = PickWardrobe(ensemble.Wardrobe, slot, recipeSeed, $"ens-w-{slot}", weatherTier);
                    if (pieceId is null && slot == "boots")
                        pieceId = PickWardrobe(clothingArch.WardrobePools, "boots", recipeSeed, "arch-boots");
                }
                if (pieceId is null) continue;

                wardrobe[slot] = pieceId;
                if (archetypes!.IsWardrobeTintable(pieceId))
                {
                    string tint = slot switch
                    {
                        "hat" => pieceId is "mob-cap" or "sun-bonnet" ? DefaultBonnetColor : hatColour,
                        "neck" => neckColour,
                        _ => accentColour,
                    };
                    wardrobeTints[slot] = tint;
                }
            }
        }
        else if (includeGarments)
        {
            // Minimal fallback when no overlay archetype catalog is loaded (e.g. bare synthetic unit tests).
            if (look.GarmentSlots.TryGetValue("top", out string? ts) && ts != "none") outfitTop = ts;
            if (look.GarmentSlots.TryGetValue("bottom", out string? bs) && bs != "none") outfitBottom = bs == "skirt:long" ? "long-skirt" : bs;
            if (look.GarmentSlots.TryGetValue("cloak", out string? cs) && cs != "none") outfitCloak = cs;
            if (look.GarmentSlots.TryGetValue("shoes", out string? ss) && ss != "none") outfitShoes = ss;
            if (weatherTier == ClothingWeatherTier.Rain)
                outfitCloak = "poncho";
            else if (weatherTier == ClothingWeatherTier.Cold)
                outfitCloak = string.Equals(outfitTop, "robe", StringComparison.Ordinal) ? "long" : "coat";
            if (outfitCloak != "apron") outfitBelt = "cinched";
        }

        using MemoryStream ms = new(1024);
        using (Utf8JsonWriter w = new(ms, new JsonWriterOptions { Indented = false }))
        {
            w.WriteStartObject();
            w.WriteString("schema", Schema);
            w.WriteString("preset", Preset);
            w.WriteString("gender", isMale ? "male" : "female");
            w.WriteString("quality", "low");
            w.WriteString("clothQuality", "medium");
            w.WriteString("surfaceMode", "styled");
            w.WriteString("pose", "portrait");
            w.WriteBoolean("mittenHands", false);
            w.WriteNumber("seed", recipeSeed);

            // Wardrobe 3D pieces
            w.WriteStartObject("wardrobe");
            foreach (KeyValuePair<string, string> kv in wardrobe)
                w.WriteString(kv.Key, kv.Value);
            w.WriteEndObject();

            if (wardrobeTints.Count > 0)
            {
                w.WriteStartObject("wardrobeTints");
                foreach (KeyValuePair<string, string> kv in wardrobeTints)
                    w.WriteString(kv.Key, kv.Value);
                w.WriteEndObject();
            }

            // Sliders & colours
            w.WriteStartObject("params");
            w.WriteString("body.archetype", "neutral");
            w.WriteNumber("body.gender", isMale ? 1 : 0);
            w.WriteNumber("body.age", Round3(look.AgeParam));
            w.WriteNumber("body.muscle", Round3(look.MuscleParam));
            w.WriteNumber("body.weight", Round3(bodyWeight));
            w.WriteNumber("body.height", Round3(look.HeightMetres));
            w.WriteNumber("body.proportions", Round3(proportions));
            w.WriteNumber("body.chestShape", Round3(chestShape));
            w.WriteNumber("frame.headSize", Round3(headSize));
            w.WriteNumber("head.jawWidth", Round3(jawWidth));
            w.WriteNumber("head.cheekbones", Round3(cheekbones));
            w.WriteNumber("head.noseLength", Round3(noseLength));
            w.WriteNumber("head.noseWidth", Round3(noseWidth));

            w.WriteString("outfit.top", outfitTop);
            w.WriteString("outfit.neckline", outfitNeckline);
            w.WriteNumber("outfit.neckDepth", isMale ? 0.012 : -0.012);
            w.WriteNumber("outfit.neckWidth", isMale ? 0.004 : -0.008);
            w.WriteNumber("outfit.hemLength", Round3(hemLength));
            w.WriteNumber("outfit.sleeveLength", Round3(sleeveLength));
            w.WriteString("outfit.bottom", outfitBottom);
            w.WriteString("outfit.armor", "none");
            w.WriteString("outfit.belt", outfitBelt);
            w.WriteString("outfit.cloak", outfitCloak);
            w.WriteString("outfit.shoes", outfitShoes);
            w.WriteString("outfit.topColor", topColour);
            w.WriteString("outfit.bottomColor", bottomColour);
            w.WriteString("outfit.cloakColor", cloakColour);
            w.WriteString("outfit.shoeColor", shoeColour);
            w.WriteString("outfit.accentColor", accentColour);
            w.WriteNumber("outfit.fit", Round3(outfitFit));
            w.WriteNumber("outfit.fullness", Round3(outfitFullness));

            w.WriteString("style.skinTone", look.SkinTone);
            w.WriteString("style.eyeColor", look.EyeColour);
            w.WriteString("style.hairStyle", "crop");
            w.WriteString("style.hairColor", look.HairColour);
            w.WriteString("style.facialHair", "none");
            w.WriteEndObject();

            if (topTexture is not null || bottomTexture is not null || cloakTexture is not null)
            {
                w.WriteStartObject("garmentTextures");
                if (topTexture is not null) w.WriteString("top", topTexture);
                if (bottomTexture is not null) w.WriteString("bottom", bottomTexture);
                if (cloakTexture is not null) w.WriteString("cloak", cloakTexture);
                w.WriteEndObject();
            }

            if (topTint is not null || bottomTint is not null || cloakTint is not null)
            {
                w.WriteStartObject("garmentTints");
                if (topTint is not null) w.WriteString("top", topTint);
                if (bottomTint is not null) w.WriteString("bottom", bottomTint);
                if (cloakTint is not null) w.WriteString("cloak", cloakTint);
                w.WriteEndObject();
            }

            // Face layers
            w.WriteStartObject("faceLayers");
            w.WriteString("skinMode", face?.SkinMode ?? look.SkinMode);
            if (face is not null)
            {
                w.WriteString("eyes", face.Eyes);
                w.WriteString("brows", face.Brows);
                w.WriteString("lips", face.Lips);
                w.WriteString("nose", face.Nose);
                w.WriteString("complexion", face.Complexion);
                w.WriteString("irises", face.Irises);
                w.WriteBoolean("nearest", face.Nearest);
                w.WriteNumber("irisPx", look.IrisPx);
            }
            else
            {
                w.WriteString("irises", DefaultIrisId);
                w.WriteBoolean("nearest", true);
                w.WriteNumber("irisPx", look.IrisPx);
            }

            w.WriteString("browColor", look.HairColour);
            w.WriteString("eyeColor", look.EyeColour);
            if (beardId is not null) w.WriteString("facialHairColor", look.HairColour);
            w.WriteEndObject();

            w.WriteEndObject();
        }

        return ms.ToArray();
    }

    private static ParahumanEnsemble? SelectEnsemble(ParahumanArchetype arch, string? preferredId, ulong seed)
    {
        if (arch.EnsembleList.Length == 0) return null;
        if (preferredId is { Length: > 0 } && arch.Ensembles.TryGetValue(preferredId, out ParahumanEnsemble? exact))
            return exact;
        return PickWeighted(arch.EnsembleList, static e => e.Id, static e => e.Weight, seed, "ensemble");
    }

    private static ParahumanColorway? SelectColorway(ParahumanArchetype arch, ParahumanEnsemble? ens, ulong seed)
    {
        if (arch.ColorwayList.Length == 0) return null;
        if (ens is { ColorwayIds.Length: > 0 })
        {
            ParahumanColorway[] subset = [.. ens.ColorwayIds
                .Where(id => arch.Colorways.ContainsKey(id))
                .Select(id => arch.Colorways[id])];
            if (subset.Length > 0)
                return PickWeighted(subset, static c => c.Id, static c => c.Weight, seed, "colorway");
        }

        return PickWeighted(arch.ColorwayList, static c => c.Id, static c => c.Weight, seed, "colorway");
    }

    private static ParahumanFaceSet SelectFace(ParahumanFaceSet[] faces, double ageParam, ulong seed)
    {
        double uAge = Unit(seed, "face-age");
        if (ageParam <= YoungFaceMaxAgeParam && uAge < 0.65)
        {
            ParahumanFaceSet[] young = [.. faces.Where(f => f.Id.Contains("youth", StringComparison.OrdinalIgnoreCase))];
            if (young.Length > 0) return PickWeighted(young, static f => f.Id, static f => f.Weight, seed, "face");
        }
        else if (ageParam >= ElderFaceMinAgeParam && uAge < 0.70)
        {
            ParahumanFaceSet[] elder = [.. faces.Where(f =>
                f.Id.Contains("elder", StringComparison.OrdinalIgnoreCase)
                || f.Id.Contains("grandmother", StringComparison.OrdinalIgnoreCase)
                || f.Id.Contains("judge", StringComparison.OrdinalIgnoreCase))];
            if (elder.Length > 0) return PickWeighted(elder, static f => f.Id, static f => f.Weight, seed, "face");
        }

        return PickWeighted(faces, static f => f.Id, static f => f.Weight, seed, "face");
    }

    private static string ResolveColorwaySlot(ParahumanColorway? cw, string slot, string fallback) =>
        cw is not null && cw.Slots.TryGetValue(slot, out string? hex) && hex.StartsWith('#') ? hex : fallback;

    private static ParahumanOutfitChoice? PickWeightedOutfit(ParahumanOutfitChoice[] choices, ulong seed, string part) =>
        choices.Length == 0
            ? null
            : PickWeighted(choices, static c => $"{c.Style}|{c.Texture ?? "-"}|{c.Neckline ?? "-"}", static c => c.Weight, seed, part);

    private static string? PickWardrobe(
        IReadOnlyDictionary<string, ParahumanWardrobeChoice[]> pools,
        string slot,
        ulong seed,
        string? part = null,
        ClothingWeatherTier weatherTier = ClothingWeatherTier.Fair)
    {
        if (!pools.TryGetValue(slot, out ParahumanWardrobeChoice[]? choices) || choices.Length == 0)
            return null;
        ParahumanWardrobeChoice[] effective = PeopleWeatherClothing.ModulateParahumanAccessoryPool(choices, slot, weatherTier);
        return PickWeighted(effective, static c => c.Id ?? "(bare)", static c => c.Weight, seed, part ?? slot).Id;
    }

    private static T PickWeighted<T>(T[] items, Func<T, string> keyOf, Func<T, double> weightOf, ulong seed, string part)
    {
        if (items.Length == 1) return items[0];
        (string Key, double Weight)[] weighted = new (string, double)[items.Length];
        for (int i = 0; i < items.Length; i++)
            weighted[i] = (string.Create(CultureInfo.InvariantCulture, $"{i}:{keyOf(items[i])}"), Math.Max(0.0, weightOf(items[i])));
        string winner = KeyedDraw.PickWeighted(seed, "recipe", part, weighted);
        for (int i = 0; i < weighted.Length; i++)
            if (string.Equals(weighted[i].Key, winner, StringComparison.Ordinal))
                return items[i];
        return items[0];
    }

    private static double Round3(double value) => Math.Round(value, 3, MidpointRounding.AwayFromZero);

    private static double Unit(ulong seed, string purpose) =>
        KeyedDraw.Unit(seed, "recipe", purpose, "val");

    private static string PickString(string[] choices, ulong seed, string purpose) =>
        KeyedDraw.Pick(seed, "recipe", purpose, choices);
}
