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

    private static readonly string[] MaleFaces = ["wy-factor", "wy-wharfhand", "wy-drover"];
    private static readonly string[] FemaleFaces = ["wy-botanist", "wy-provisioner"];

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
    ];

    private static readonly string[] MaleBeards = ["trimmed-full-amiga", "goatee-pointed-amiga"];
    private static readonly string[] NeutralShirtColours = ["#d6ccb8", "#cfc6b2", "#dad3c2", "#c8bfa8", "#dcd4c2", "#c4ccb8"];
    private static readonly string[] WorkingBottomColours = ["#5a4d3c", "#3b3e46", "#6e5238", "#43382e", "#2f4156", "#4d563e"];
    private static readonly string[] MaleTrouserTextures =
    [
        "wy-charcoal-duck-trousers",
        "wy-espresso-corduroy-trousers",
        "wy-ochre-canvas-trousers",
    ];
    private static readonly string[] ApronColours = ["#6b4730", "#c2b69e", "#57483c", "#7a5b3e", "#b8b09c"];
    private static readonly string[] LeatherColours = ["#32241b", "#3d2b1f", "#2b221d"];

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

        string faceId = isMale ? Pick(MaleFaces, u1) : Pick(FemaleFaces, u1);
        string hairId = isMale ? Pick(MaleHair, u2) : Pick(FemaleHair, u2);
        string? beardId = isMale && look.AgeParam >= 0.24 && u3 < 0.42 ? Pick(MaleBeards, Unit(recipeSeed, "beard-kind")) : null;

        // Subtle deterministic body proportion variation around the look spec's resolved measurements.
        double shoulderWidth = isMale ? 0.96 + (u7 * 0.10) : 0.90 + (u7 * 0.08);
        double waistWidth = isMale ? 0.89 + (Unit(recipeSeed, "waist") * 0.14) : 0.84 + (Unit(recipeSeed, "waist") * 0.14);
        double hipWidth = isMale ? 0.92 + (Unit(recipeSeed, "hip") * 0.08) : 0.94 + (Unit(recipeSeed, "hip") * 0.12);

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
        string? bootsWardrobe = null;
        string? beltWardrobe = null;
        string? hatWardrobe = null;
        string? satchelWardrobe = null;

        string topColour = Pick(NeutralShirtColours, u4);
        string bottomColour = Pick(WorkingBottomColours, u5);
        string accentColour = look.AccentColour;
        string cloakColour = accentColour;
        string shoeColour = Pick(LeatherColours, u8);

        // Mix pre-coloured 1840s overlay pixel textures with palette-dyed styled cloth (omitting greyscale -tintable
        // overrides until Engine CharacterRecipe supports runtime garmentTints multiplication).
        double uTex = Unit(recipeSeed, "garment-tex");
        if (includeGarments)
        {
            if (look.GarmentSlots.TryGetValue("top", out string? topSlot) && topSlot != "none")
            {
                outfitTop = "shirt";
                if (isMale)
                {
                    bool slit = look.WardrobeTags.Contains("work-shirt", StringComparer.OrdinalIgnoreCase) && u4 < 0.55;
                    outfitNeckline = slit ? "slit" : "folded";
                    sleeveLength = slit ? 0.92 : 1.12;
                    if (uTex < 0.65)
                        topTexture = slit ? "wy-oatmeal-slit-workshirt" : "wy-oatmeal-folded-shirt";
                }
                else
                {
                    bool folded = u4 < 0.30;
                    outfitNeckline = folded ? "folded" : "crew";
                    topColour = u4 < 0.55 ? topColour : accentColour;
                    if (uTex < 0.55)
                        topTexture = folded ? "wy-oatmeal-folded-shirt" : "wy-sage-bodice-blouse";
                }
            }

            if (look.GarmentSlots.TryGetValue("bottom", out string? bottomSlot) && bottomSlot != "none")
            {
                double uBottomTex = Unit(recipeSeed, "bottom-tex");
                if (bottomSlot.StartsWith("skirt", StringComparison.OrdinalIgnoreCase))
                {
                    outfitBottom = "long-skirt";
                    bottomColour = u5 < 0.55 ? accentColour : bottomColour;
                    if (uBottomTex < 0.45)
                        bottomTexture = "wy-russet-wool-long-skirt";
                }
                else
                {
                    outfitBottom = "trousers";
                    if (uBottomTex < 0.70)
                        bottomTexture = Pick(MaleTrouserTextures, Unit(recipeSeed, "trouser-kind"));
                }
            }

            if (look.GarmentSlots.TryGetValue("cloak", out string? cloakSlot) && cloakSlot != "none")
            {
                double uCloakTex = Unit(recipeSeed, "cloak-tex");
                switch (cloakSlot)
                {
                    case "coat":
                        outfitCloak = "coat";
                        if (uCloakTex < 0.45)
                            cloakTexture = isMale ? "wy-olive-frock-coat" : "wy-slate-pelisse-coat";
                        break;
                    case "waistcoat":
                        outfitCloak = "waistcoat";
                        if (uCloakTex < 0.50)
                            cloakTexture = "wy-plaid-waistcoat";
                        break;
                    case "apron":
                        outfitCloak = "apron";
                        cloakColour = Pick(ApronColours, Unit(recipeSeed, "apron-colour"));
                        break;
                }
            }

            if (look.GarmentSlots.TryGetValue("shoes", out string? shoeSlot) && shoeSlot != "none")
            {
                outfitShoes = "boots";
                bootsWardrobe = isMale
                    ? (u8 < 0.55 ? "wy-work-boots" : "wy-riding-boots")
                    : "wy-walking-shoes";
            }

            outfitBelt = "cinched";
            beltWardrobe = isMale ? "wy-leather-belt" : "wy-narrow-belt";

            if (look.GarmentSlots.TryGetValue("hat", out string? hatSlot) && hatSlot != "none" && u6 < 0.65)
            {
                hatWardrobe = hatSlot switch
                {
                    "flat-cap" => "flat-cap",
                    "round-crown-hat" => "round-crown-hat",
                    "slouch-felt" => isMale ? (u6 < 0.25 ? "round-crown-hat" : "slouch-felt") : "sun-bonnet",
                    "sun-bonnet" => "sun-bonnet",
                    _ => isMale ? "slouch-felt" : "sun-bonnet",
                };
            }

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
            w.WriteString("surface", "styled");
            w.WriteString("pose", "portrait");
            w.WriteBoolean("mittenHands", false);
            w.WriteNumber("seed", recipeSeed);

            // Wardrobe 3D pieces (hair, optional beard, boots, belt, optional hat, optional satchel)
            w.WriteStartObject("wardrobe");
            w.WriteString("hair", hairId);
            if (beardId is not null) w.WriteString("beard", beardId);
            if (bootsWardrobe is not null) w.WriteString("boots", bootsWardrobe);
            if (beltWardrobe is not null) w.WriteString("belt", beltWardrobe);
            if (hatWardrobe is not null) w.WriteString("hat", hatWardrobe);
            if (satchelWardrobe is not null) w.WriteString("satchel", satchelWardrobe);
            w.WriteEndObject();

            // Sliders & colours
            w.WriteStartObject("params");
            w.WriteString("body.archetype", "neutral");
            w.WriteNumber("body.gender", isMale ? 1 : 0);
            w.WriteNumber("body.age", Round3(look.AgeParam));
            w.WriteNumber("body.muscle", Round3(look.MuscleParam));
            w.WriteNumber("body.fat", Round3(look.FatParam));
            w.WriteNumber("body.proportions", 0.8);
            w.WriteNumber("body.shoulderWidth", Round3(shoulderWidth));
            w.WriteNumber("body.waistWidth", Round3(waistWidth));
            w.WriteNumber("body.hipWidth", Round3(hipWidth));
            if (!isMale) w.WriteNumber("body.hourglass", Round3(0.28 + (Unit(recipeSeed, "hg") * 0.26)));
            w.WriteNumber("frame.height", Round3(look.HeightMetres));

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
            w.WriteNumber("outfit.fullness", isMale ? 0.42 : 0.56);

            w.WriteString("style.skinTone", look.SkinTone);
            w.WriteString("style.eyeColor", look.EyeColour);
            w.WriteString("style.hairStyle", "crop");
            w.WriteString("style.hairColor", look.HairColour);
            w.WriteString("style.facialHair", "none");
            w.WriteEndObject();

            // Pre-coloured 1840s overlay garment textures (untextured slots dye via outfit.*Color params above)
            if (topTexture is not null || bottomTexture is not null || cloakTexture is not null)
            {
                w.WriteStartObject("garmentTextures");
                if (topTexture is not null) w.WriteString("top", topTexture);
                if (bottomTexture is not null) w.WriteString("bottom", bottomTexture);
                if (cloakTexture is not null) w.WriteString("cloak", cloakTexture);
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

    private static double Round3(double value) => Math.Round(value, 3, MidpointRounding.AwayFromZero);

    private static double Unit(ulong seed, string purpose) =>
        TownPopulation.Unit(string.Create(CultureInfo.InvariantCulture, $"recipe|{seed:x16}|{purpose}"));

    private static string Pick(string[] choices, double unit) =>
        choices[Math.Clamp((int)(unit * choices.Length), 0, choices.Length - 1)];
}
