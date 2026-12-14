using System.Globalization;
using System.Text;
using System.Text.Json;

namespace CraftSurvive.Game.Modules.People;

/// <summary>
/// Translates a decoupled <see cref="PersonLookSpec"/> (plus gender and <c>RecipeSeed</c>) into a deterministic ~1 KB
/// <c>parahuman/1</c> UTF-8 JSON recipe consumable by Rusty Engine's <c>ICharactersService.CreateBody</c> (#11641).
/// Never branches on gameplay roles, schedules, or settlement names: all visual meaning flows through <see cref="PersonLookSpec"/>.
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

    private static readonly string[] MaleAdultFaces =
    [
        "wy-factor",
        "wy-wharfhand",
        "wy-drover",
        "wy-apothecary-m",
        "wy-baker-m",
        "wy-doctor-m",
        "wy-guide-m",
        "wy-pilot-m",
        "wy-trapper",
        "wy-judge-m",
        "wy-scout-m",
        "wy-clerk-m",
        "wy-smith-m",
    ];

    private static readonly string[] FemaleAdultFaces =
    [
        "wy-botanist",
        "wy-provisioner",
        "wy-herbalist-f",
        "wy-matron-f",
        "wy-scholar-f",
        "wy-weaver-f",
        "wy-lady-gentry-f",
        "wy-pioneer-f",
        "wy-indigenous-f",
    ];

    private static readonly string[] FemaleElderFaces = ["wy-elder-f", "wy-grandmother-f"];

    private static readonly string[] MaleHair =
    [
        "swept-parted-tintable",
        "tousled-medium-tintable",
        "swept-short-tintable",
        "curly-short-tintable",
        "buzz-short-tintable",
    ];

    private static readonly string[] FemaleHair =
    [
        "braid-crown-tintable",
        "bob-wavy-tintable",
        "low-ponytail-tintable",
        "braid-side-tintable",
        "wavy-shoulder-tintable",
        "chignon-bun-tintable",
    ];

    private static readonly string[] MaleBeards =
    [
        "trimmed-full-amiga",
        "goatee-pointed-amiga",
        "frontier-bushy-beard",
        "handlebar-mustache",
        "muttonchops-sideburns",
    ];
    private static readonly string[] NeutralShirtColours = ["#d6ccb8", "#cfc6b2", "#dad3c2", "#c8bfa8", "#dcd4c2", "#c4ccb8"];
    private static readonly string[] FemaleBlouseColours = ["#d6ccb8", "#c8cfc2", "#d8cfc0", "#b8c2c8", "#d2c4b4", "#c4c8b6"];
    private static readonly string[] WorkingBottomColours = ["#5a4d3c", "#3b3e46", "#6e5238", "#43382e", "#2f4156", "#4d563e"];
    private static readonly string[] FemaleSkirtColours = ["#6c3620", "#2f3d52", "#4a5640", "#54363c", "#5b4432", "#3b3e46", "#7a5836"];
    private static readonly string[] FeltHatColours = ["#2d3035", "#433a32", "#353e4a", "#4b4336", "#3d4652", "#52463a"];
    private static readonly string[] BonnetColours = ["#d6ccb8", "#c8bfa8", "#bcc4b8", "#c6bcc0", "#d4c8b4"];
    private static readonly string[] MaleShirtTextures =
    [
        "wy-folded-shirt-tintable",
        "wy-oatmeal-folded-shirt",
        "wy-striped-workshirt",
        "wy-pleated-dress-shirt",
        "wy-tattersall-check-shirt",
        "wy-herringbone-tweed-shirt",
        "wy-checked-flannel-shirt",
    ];
    private static readonly string[] MaleSlitShirtTextures =
    [
        "wy-slit-workshirt-tintable",
        "wy-oatmeal-slit-workshirt",
        "wy-bib-front-frontier-shirt",
        "wy-bib-front-shirt-tintable",
        "wy-dyed-indigo-workshirt",
        "wy-henley-wool-undershirt",
        "wy-rolled-chambray-shirt",
        "wy-rolled-linen-workshirt",
        "wy-rolled-workshirt-tintable",
    ];
    private static readonly string[] FemaleBlouseTextures =
    [
        "wy-bodice-blouse-tintable",
        "wy-sage-bodice-blouse",
        "wy-calico-blouse",
        "wy-fichu-bodice",
        "wy-gingham-blouse",
        "wy-lace-collar-blouse",
        "wy-paisley-chintz-blouse",
        "wy-striped-chamber-blouse",
        "wy-tailored-bodice-tintable",
        "wy-velvet-trimmed-bodice",
    ];
    private static readonly string[] FemaleDayDressTextures =
    [
        "wy-calico-day-dress",
        "wy-day-dress-tintable",
        "wy-gingham-prairie-dress",
        "wy-homespun-day-dress",
        "wy-striped-cotton-dress",
        "wy-gentry-silk-day-dress",
        "wy-gentry-dress-tintable",
        "wy-mourning-wool-dress",
    ];
    private static readonly string[] FemaleSkirtTextures =
    [
        "wy-long-skirt-tintable",
        "wy-russet-wool-long-skirt",
        "wy-plaid-wool-skirt",
        "wy-striped-wool-skirt",
        "wy-calico-floral-skirt",
        "wy-gingham-check-skirt",
        "wy-homespun-linsey-skirt",
        "wy-quilted-petticoat-skirt",
        "wy-quilted-skirt-tintable",
        "wy-tartan-winter-skirt",
        "wy-tiered-gentry-skirt",
        "wy-tiered-skirt-tintable",
    ];
    private static readonly string[] MaleTrouserTextures =
    [
        "wy-trousers-tintable",
        "wy-corduroy-trousers-tintable",
        "wy-duck-work-trousers-tintable",
        "wy-tweed-trousers-tintable",
        "wy-charcoal-duck-trousers",
        "wy-espresso-corduroy-trousers",
        "wy-ochre-canvas-trousers",
        "wy-patched-moleskin-trousers",
        "wy-pinstripe-trousers",
        "wy-herringbone-tweed-trousers",
        "wy-indigo-sailcloth-trousers",
        "wy-plaid-wool-trousers",
        "wy-striped-morning-trousers",
        "wy-suspender-work-trousers",
        "wy-buckskin-legging-trousers",
    ];
    private static readonly string[] MaleCoatTextures =
    [
        "wy-frock-coat-tintable",
        "wy-heavy-greatcoat-tintable",
        "wy-sack-coat-tintable",
        "wy-reefer-jacket-tintable",
        "wy-olive-frock-coat",
        "wy-charcoal-greatcoat",
        "wy-black-frock-coat",
        "wy-tweed-sack-coat",
        "wy-waxed-barn-coat",
        "wy-blanket-capote-coat",
        "wy-naval-pea-coat",
        "wy-cropped-reefer-jacket",
    ];
    private static readonly string[] FemaleCoatTextures =
    [
        "wy-pelisse-coat-tintable",
        "wy-slate-pelisse-coat",
        "wy-spencer-jacket-tintable",
        "wy-sage-spencer-jacket",
        "wy-claret-winter-pelisse",
        "wy-fur-trimmed-pelisse",
        "wy-fur-pelisse-tintable",
        "wy-riding-habit-jacket",
    ];
    private static readonly string[] WaistcoatTextures =
    [
        "wy-waistcoat-tintable",
        "wy-brocade-waistcoat-tintable",
        "wy-db-waistcoat-tintable",
        "wy-plaid-waistcoat",
        "wy-brocade-waistcoat",
        "wy-double-breasted-waistcoat",
        "wy-herringbone-wool-waistcoat",
        "wy-quilted-winter-waistcoat",
        "wy-striped-silk-waistcoat",
        "wy-suede-frontier-vest",
    ];
    private static readonly string[] LongCloakTextures =
    [
        "wy-riding-cloak-tintable",
        "wy-winter-cloak-tintable",
        "wy-moss-riding-cloak",
        "wy-tartan-traveler-cloak",
        "wy-fur-lined-winter-cloak",
        "wy-oilskin-storm-cloak",
        "wy-burgundy-velvet-mantle",
    ];
    private static readonly string[] ShortShawlTextures =
    [
        "wy-wool-shawl-tintable",
        "wy-cranberry-wool-shawl",
        "wy-coachman-wool-capelet",
    ];
    private static readonly string[] ApronTextures =
    [
        "wy-apron-tintable",
        "wy-leather-apron",
        "wy-blacksmith-leather-apron",
        "wy-butcher-striped-apron",
        "wy-linen-pinafore-apron",
    ];
    private static readonly string[] ApronColours = ["#cfc6b2", "#b8b09c", "#6b4730", "#57483c", "#7a5b3e"];
    private static readonly string[] LeatherColours = ["#32241b", "#3d2b1f", "#2b221d"];
    private static readonly HashSet<string> TintableHats = new(StringComparer.Ordinal)
    {
        "bowler-felt", "flat-cap", "knit-watchcap", "mariner-cap", "mob-cap",
        "round-crown-hat", "slouch-felt", "stovepipe-hat", "sun-bonnet",
    };

    /// <summary>Builds a deterministic UTF-8 <c>parahuman/1</c> JSON recipe for one resident.</summary>
    internal static byte[] BuildUtf8(PersonRecord person, bool includeGarments = true)
    {
        ArgumentNullException.ThrowIfNull(person);
        return BuildUtf8(person.Look, person.Gender, person.RecipeSeed, includeGarments);
    }

    /// <summary>Builds a deterministic UTF-8 <c>parahuman/1</c> JSON recipe from decoupled look inputs.</summary>
    internal static byte[] BuildUtf8(PersonLookSpec look, PersonGender gender, ulong recipeSeed, bool includeGarments = true)
    {
        ArgumentNullException.ThrowIfNull(look);

        bool isMale = gender == PersonGender.Male;
        double u1 = Unit(recipeSeed, "face");
        double u2 = Unit(recipeSeed, "hair");
        double u3 = Unit(recipeSeed, "beard");
        double u4 = Unit(recipeSeed, "shirt");
        double u5 = Unit(recipeSeed, "bottom");
        double u6 = Unit(recipeSeed, "hat");
        double u7 = Unit(recipeSeed, "body");
        double u8 = Unit(recipeSeed, "boots");

        string faceId = PickFace(isMale, look.AgeParam, u1);
        string hairId = isMale ? Pick(MaleHair, u2) : Pick(FemaleHair, u2);
        string? beardId = isMale && look.AgeParam >= 0.24 && u3 < 0.42 ? Pick(MaleBeards, Unit(recipeSeed, "beard-kind")) : null;

        // Deterministic MPFB2 body & facial morphs actually read by parahuman-core (`morph.rs`).
        double bodyWeight = Math.Clamp(WeightBase + (look.FatParam * WeightFatScale), WeightMin, WeightMax);
        double proportions = ProportionsMin + (u7 * ProportionsSpan);
        double headSize = HeadSizeMin + (Unit(recipeSeed, "head-size") * HeadSizeSpan);
        double chestShape = isMale
            ? MaleChestMin + (Unit(recipeSeed, "chest") * MaleChestSpan)
            : FemaleChestMin + (Unit(recipeSeed, "chest") * FemaleChestSpan);
        double jawWidth = (Unit(recipeSeed, "jaw") * 2.0 - 1.0) * FacialMorphHalfRange;
        double cheekbones = (Unit(recipeSeed, "cheek") * 2.0 - 1.0) * FacialMorphHalfRange;
        double noseLength = (Unit(recipeSeed, "nose-len") * 2.0 - 1.0) * FacialMorphHalfRange;
        double noseWidth = (Unit(recipeSeed, "nose-w") * 2.0 - 1.0) * FacialMorphHalfRange;

        // Resolve garment slots cleanly from look.GarmentSlots (supporting minimal/unclothed mode when includeGarments == false).
        string outfitTop = "none";
        string outfitNeckline = isMale ? "folded" : "crew";
        double sleeveLength = isMale ? 1.10 : 1.08;
        double hemLength = isMale ? -0.06 : -0.14;
        string outfitBottom = "none";
        string outfitCloak = "none";
        string outfitBelt = "none";
        string outfitShoes = "none";

        string? topTexture = null;
        string? bottomTexture = null;
        string? cloakTexture = null;
        string? topTint = null;
        string? bottomTint = null;
        string? cloakTint = null;
        string? bootsWardrobe = null;
        string? beltWardrobe = null;
        string? hatWardrobe = null;
        string? hatTint = null;
        string? neckWardrobe = null;
        string? neckTint = null;
        string? eyewearWardrobe = null;
        string? satchelWardrobe = null;

        string topColour = isMale ? Pick(NeutralShirtColours, u4) : Pick(FemaleBlouseColours, u4);
        string bottomColour = isMale ? Pick(WorkingBottomColours, u5) : Pick(FemaleSkirtColours, u5);
        string accentColour = look.AccentColour;
        string cloakColour = accentColour;
        string shoeColour = Pick(LeatherColours, u8);

        // Mix patterned pre-coloured 1840s overlay garments with shadow-preserving dye-tinted `-tintable` garments
        // and tintable headwear/neckwear (#11654) using each resident's cultural palette and curated 1840s swatches.
        bool hasWorkTag = look.WardrobeTags.Contains("work-shirt", StringComparer.OrdinalIgnoreCase);
        bool hasTravelTag = look.WardrobeTags.Contains("travel-cloak", StringComparer.OrdinalIgnoreCase)
            || look.WardrobeTags.Contains("dark-coat", StringComparer.OrdinalIgnoreCase);
        bool hasScholarTag = look.WardrobeTags.Contains("scholar", StringComparer.OrdinalIgnoreCase)
            || look.WardrobeTags.Contains("waistcoat", StringComparer.OrdinalIgnoreCase);

        if (includeGarments)
        {
            // ~25% of female residents wear a one-piece 1840s day-dress (robe shell) with bottom=none and cloak=none
            // so the skirt/coat shells never collide with the robe hem.
            bool useOnePieceDress = !isMale
                && look.GarmentSlots.TryGetValue("top", out string? checkTop) && checkTop != "none"
                && (!look.GarmentSlots.TryGetValue("cloak", out string? checkCloak) || checkCloak != "apron")
                && Unit(recipeSeed, "dress-mode") < 0.25;

            if (useOnePieceDress)
            {
                outfitTop = "robe";
                outfitNeckline = "crew";
                sleeveLength = 1.04;
                hemLength = -0.10;
                topTexture = Pick(FemaleDayDressTextures, Unit(recipeSeed, "dress-tex"));
                if (IsTintable(topTexture))
                    topTint = accentColour;
            }
            else
            {
                if (look.GarmentSlots.TryGetValue("top", out string? topSlot) && topSlot != "none")
                {
                    outfitTop = "shirt";
                    if (isMale)
                    {
                        bool slit = hasWorkTag && u4 < 0.55;
                        outfitNeckline = slit ? "slit" : "folded";
                        topTexture = slit
                            ? Pick(MaleSlitShirtTextures, Unit(recipeSeed, "top-tex"))
                            : Pick(MaleShirtTextures, Unit(recipeSeed, "top-tex"));
                        bool rolled = topTexture.StartsWith("wy-rolled-", StringComparison.Ordinal);
                        sleeveLength = rolled ? 0.58 : slit ? 0.92 : 1.12;
                    }
                    else
                    {
                        outfitNeckline = "crew";
                        topTexture = Pick(FemaleBlouseTextures, Unit(recipeSeed, "top-tex"));
                    }

                    if (IsTintable(topTexture))
                        topTint = topColour;
                }

                if (look.GarmentSlots.TryGetValue("bottom", out string? bottomSlot) && bottomSlot != "none")
                {
                    if (bottomSlot.StartsWith("skirt", StringComparison.OrdinalIgnoreCase))
                    {
                        outfitBottom = "long-skirt";
                        bottomTexture = Pick(FemaleSkirtTextures, Unit(recipeSeed, "bottom-tex"));
                    }
                    else
                    {
                        outfitBottom = "trousers";
                        bottomTexture = Pick(MaleTrouserTextures, Unit(recipeSeed, "trouser-kind"));
                    }

                    if (IsTintable(bottomTexture))
                        bottomTint = bottomColour;
                }

                if (look.GarmentSlots.TryGetValue("cloak", out string? cloakSlot) && cloakSlot != "none")
                {
                    double uCloak = Unit(recipeSeed, "cloak-tex");
                    switch (cloakSlot)
                    {
                        case "coat":
                            if (hasTravelTag && uCloak < 0.35)
                            {
                                outfitCloak = "long";
                                cloakTexture = Pick(LongCloakTextures, Unit(recipeSeed, "long-cloak-kind"));
                            }
                            else if (!isMale && uCloak < 0.28)
                            {
                                outfitCloak = "short";
                                cloakTexture = Pick(ShortShawlTextures, Unit(recipeSeed, "shawl-kind"));
                            }
                            else
                            {
                                outfitCloak = "coat";
                                cloakTexture = isMale
                                    ? Pick(MaleCoatTextures, Unit(recipeSeed, "coat-kind"))
                                    : Pick(FemaleCoatTextures, Unit(recipeSeed, "coat-kind"));
                            }
                            break;
                        case "waistcoat":
                            outfitCloak = "waistcoat";
                            cloakTexture = Pick(WaistcoatTextures, uCloak);
                            break;
                        case "apron":
                            outfitCloak = "apron";
                            cloakTexture = Pick(ApronTextures, uCloak);
                            cloakColour = Pick(ApronColours, Unit(recipeSeed, "apron-colour"));
                            break;
                    }

                    if (IsTintable(cloakTexture))
                        cloakTint = cloakColour;
                }

                // Keep female inner blouse sleeves slightly tucked under coats to avoid elbow poke-through.
                if (!isMale && outfitCloak == "coat")
                    sleeveLength = 0.92;
            }

            if (look.GarmentSlots.TryGetValue("shoes", out string? shoeSlot) && shoeSlot != "none")
            {
                outfitShoes = "boots";
                bootsWardrobe = isMale
                    ? (u8 < 0.55 ? "wy-work-boots" : "wy-riding-boots")
                    : "wy-walking-shoes";
            }

            // Omit belt completely over aprons so waist buckles never poke through the apron front.
            if (outfitCloak != "apron")
            {
                outfitBelt = "cinched";
                // Omit rigid 3D `wy-narrow-belt` over open female coats (buckle clips coat flaps) and over one-piece
                // `robe` day-dresses (rigid ring floats outside the fuller gathered skirt waist).
                if (isMale || (outfitCloak != "coat" && outfitTop != "robe"))
                    beltWardrobe = isMale ? "wy-leather-belt" : "wy-narrow-belt";
            }

            if (look.GarmentSlots.TryGetValue("hat", out string? hatSlot) && hatSlot != "none" && u6 < 0.65)
            {
                double uHat = Unit(recipeSeed, "hat-variant");
                hatWardrobe = hatSlot switch
                {
                    "flat-cap" => uHat < 0.35 ? "flat-cap" : uHat < 0.58 ? "mariner-cap" : uHat < 0.78 ? "knit-watchcap" : uHat < 0.90 ? "forage-kepi" : "straw-boater",
                    "round-crown-hat" => isMale
                        ? (uHat < 0.30 ? "bowler-felt" : uHat < 0.55 ? "round-crown-hat" : uHat < 0.75 ? "stovepipe-hat" : uHat < 0.90 ? "wide-brim-preacher" : "straw-boater")
                        : (uHat < 0.55 ? "poke-bonnet" : "ladies-riding-hat"),
                    "slouch-felt" => isMale
                        ? (uHat < 0.25 ? "round-crown-hat" : uHat < 0.50 ? "slouch-felt" : uHat < 0.68 ? "bowler-felt" : uHat < 0.80 ? "wide-brim-preacher" : uHat < 0.90 ? "fur-cap" : "coonskin-cap")
                        : (uHat < 0.40 ? "sun-bonnet" : uHat < 0.72 ? "poke-bonnet" : "ladies-riding-hat"),
                    "sun-bonnet" => uHat < 0.35 ? "sun-bonnet" : uHat < 0.60 ? "mob-cap" : uHat < 0.82 ? "straw-sunhat" : "ladies-riding-hat",
                    _ => isMale ? "slouch-felt" : "sun-bonnet",
                };
                if (hatWardrobe is not null && TintableHats.Contains(hatWardrobe))
                {
                    bool bonnet = hatWardrobe is "mob-cap" or "sun-bonnet";
                    hatTint = bonnet
                        ? Pick(BonnetColours, Unit(recipeSeed, "hat-tint"))
                        : Pick(FeltHatColours, Unit(recipeSeed, "hat-tint"));
                }
            }

            double uNeck = Unit(recipeSeed, "neck");
            if (isMale && (hasScholarTag || outfitCloak is "coat" or "waistcoat") && uNeck < 0.35)
            {
                neckWardrobe = uNeck < 0.24 ? "silk-cravat" : "wool-muffler-scarf";
                if (neckWardrobe == "silk-cravat")
                    neckTint = accentColour;
            }
            else if (hasWorkTag && uNeck < 0.28)
            {
                neckWardrobe = uNeck < 0.20 ? "frontier-kerchief" : "fur-trapper-mantle";
                if (neckWardrobe == "frontier-kerchief")
                    neckTint = accentColour;
            }

            if ((hasScholarTag || look.AgeParam >= 0.62) && Unit(recipeSeed, "eyewear") < 0.26)
                eyewearWardrobe = Unit(recipeSeed, "eyewear-kind") < 0.55 ? "round-spectacles" : "pince-nez-spectacles";

            if (look.GarmentSlots.TryGetValue("satchel", out string? satchelSlot) && satchelSlot == "surveyor-satchel")
                satchelWardrobe = "surveyor-satchel";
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

            // Wardrobe 3D pieces (hair, optional beard, boots, belt, optional hat, neckwear, eyewear, satchel)
            w.WriteStartObject("wardrobe");
            w.WriteString("hair", hairId);
            if (beardId is not null) w.WriteString("beard", beardId);
            if (bootsWardrobe is not null) w.WriteString("boots", bootsWardrobe);
            if (beltWardrobe is not null) w.WriteString("belt", beltWardrobe);
            if (hatWardrobe is not null) w.WriteString("hat", hatWardrobe);
            if (neckWardrobe is not null) w.WriteString("neck", neckWardrobe);
            if (eyewearWardrobe is not null) w.WriteString("eyewear", eyewearWardrobe);
            if (satchelWardrobe is not null) w.WriteString("satchel", satchelWardrobe);
            w.WriteEndObject();

            // Per-slot shadow-preserving dye tints for tintable wardrobe pieces (#11654)
            if (hatTint is not null || neckTint is not null)
            {
                w.WriteStartObject("wardrobeTints");
                if (hatTint is not null) w.WriteString("hat", hatTint);
                if (neckTint is not null) w.WriteString("neck", neckTint);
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
            w.WriteNumber("outfit.hemLength", hemLength);
            w.WriteNumber("outfit.sleeveLength", sleeveLength);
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
            w.WriteNumber("outfit.fit", isMale ? 0.58 : 0.62);
            w.WriteNumber("outfit.fullness", isMale ? 0.42 : (outfitCloak == "coat" ? 0.38 : 0.48));

            w.WriteString("style.skinTone", look.SkinTone);
            w.WriteString("style.eyeColor", look.EyeColour);
            w.WriteString("style.hairStyle", "crop");
            w.WriteString("style.hairColor", look.HairColour);
            w.WriteString("style.facialHair", "none");
            w.WriteEndObject();

            // 1840s overlay garment textures (patterned pre-coloured + shadow-preserving dye-tinted -tintable)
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

            // Face layers (amiga-pixel 6-slot face + crisp 9px iris)
            w.WriteStartObject("faceLayers");
            w.WriteString("skinMode", look.SkinMode);
            w.WriteString("eyes", faceId);
            w.WriteString("brows", faceId);
            w.WriteString("lips", faceId);
            w.WriteString("nose", faceId);
            w.WriteString("complexion", faceId);
            w.WriteString("irises", DefaultIrisId);
            w.WriteString("browColor", look.HairColour);
            w.WriteString("eyeColor", look.EyeColour);
            if (beardId is not null) w.WriteString("facialHairColor", look.HairColour);
            w.WriteBoolean("nearest", true);
            w.WriteNumber("irisPx", look.IrisPx);
            w.WriteEndObject();

            w.WriteEndObject();
        }

        return ms.ToArray();
    }

    private static bool IsTintable(string? textureId) =>
        textureId is not null && textureId.EndsWith("-tintable", StringComparison.Ordinal);

    private static string PickFace(bool isMale, double ageParam, double unit)
    {
        if (ageParam <= 0.24 && unit < 0.65)
            return isMale ? "wy-youth-m" : "wy-youth-f";
        if (ageParam >= 0.72 && unit < 0.70)
            return isMale ? "wy-elder-m" : Pick(FemaleElderFaces, Unit((ulong)(unit * 1_000_000), "elder-f"));
        return isMale ? Pick(MaleAdultFaces, unit) : Pick(FemaleAdultFaces, unit);
    }

    private static double Round3(double value) => Math.Round(value, 3, MidpointRounding.AwayFromZero);

    private static double Unit(ulong seed, string purpose) =>
        TownPopulation.Unit(string.Create(CultureInfo.InvariantCulture, $"recipe|{seed:x16}|{purpose}"));

    private static string Pick(string[] choices, double unit) =>
        choices[Math.Clamp((int)(unit * choices.Length), 0, choices.Length - 1)];
}
