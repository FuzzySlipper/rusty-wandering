using System.Globalization;
using CraftSurvive.Game.Modules.Water;
using CraftSurvive.Game.Modules.Weather;
using RustyWorlds.Residents;

namespace CraftSurvive.Game.Modules.People;

/// <summary>Continuous-channel clothing modulation regime derived from <see cref="EnvironmentChannels"/> (#11712).</summary>
internal enum ClothingWeatherTier : byte
{
    Fair,
    Rain,
    Cold,
}

/// <summary>
/// Shared weather and seasonal clothing modulation policy for both Wandering Years' primary MetaHuman fitted
/// wardrobe (<see cref="FittedResidents"/>, <see cref="FittedFrame"/>, <see cref="ChildFit"/>) and the fallback
/// <c>parahuman/1</c> recipe path (<see cref="PersonRecipeBuilder"/>, <see cref="PeoplePresence"/>) (#11712).
/// Driven strictly by continuous <see cref="EnvironmentChannels.Cold"/> and <see cref="EnvironmentChannels.Precipitation"/>
/// (never a weather enum) with explicit hysteresis bands aligned to <see cref="PeopleWeatherShelterClock"/> so outdoor
/// residents, children, and trail travellers never flicker outfits near thresholds.
/// </summary>
internal static class PeopleWeatherClothing
{
    /// <summary>Precipitation level at which rainwear engages (aligned with <see cref="PeopleWeatherShelterClock.LightRainThreshold"/>).</summary>
    internal const double RainEngagePrecipitation = PeopleWeatherShelterClock.LightRainThreshold;

    /// <summary>Precipitation level below which rainwear clears back to fair clothes (hysteresis margin).</summary>
    internal const double RainReleasePrecipitation = 0.12;

    /// <summary>
    /// Cold level at which winter coats, caps, and scarves engage: strictly above <c>SimulationTimeControl.StormChannels.Cold</c> (0.45)
    /// so warm/temperate storms wear rain capes, and below <see cref="PeopleWeatherShelterClock.SevereColdThreshold"/> (0.65)
    /// so townsfolk bundle up outdoors before bitter cold drives them indoors.
    /// </summary>
    internal const double ColdEngageThreshold = 0.55;

    /// <summary>Cold level below which winter clothing releases back to rain or fair attire (hysteresis margin).</summary>
    internal const double ColdReleaseThreshold = 0.46;

    /// <summary>Air temperature (product units, freezing at <see cref="Seasons.Freezing"/>) above which seasonal chill adds zero cold.</summary>
    internal const double SeasonalColdWarmAir = Seasons.Freezing + 0.06;

    /// <summary>Air temperature at or below which seasonal chill reaches full cold (1.0) even under clear winter skies.</summary>
    internal const double SeasonalColdFullAir = Seasons.Freezing - 0.04;

    private const double RainPonchoWeightBoost = 1.65;

    private static readonly HashSet<string> MaleColdCuts = new(StringComparer.Ordinal)
    {
        "capote", "shearling", "woodsman", "greatcoat",
    };

    private static readonly HashSet<string> MaleRainCuts = new(StringComparer.Ordinal)
    {
        "storm", "wayfarer", "duster", "postrider",
    };

    private static readonly HashSet<string> FemaleColdCuts = new(StringComparer.Ordinal)
    {
        "pelisse", "mantle",
    };

    private static readonly HashSet<string> FemaleRainCuts = new(StringComparer.Ordinal)
    {
        "stroll", "mantle", "hearth",
    };

    private static readonly string[] MaleGentryCold = ["greatcoat"];
    private static readonly string[] MaleScholarCold = ["greatcoat", "capote"];
    private static readonly string[] MaleMerchantCold = ["greatcoat", "capote", "shearling"];
    private static readonly string[] MaleWorkingCold = ["capote", "shearling", "woodsman"];
    private static readonly string[] MaleDocksideCold = ["capote", "shearling"];
    private static readonly string[] MaleWoodsmanCold = ["woodsman", "capote", "shearling"];
    private static readonly string[] MaleExplorerCold = ["capote", "woodsman", "shearling"];

    private static readonly string[] MaleDocksideRain = ["storm", "wayfarer"];
    private static readonly string[] MaleWorkingRain = ["storm", "duster", "wayfarer"];
    private static readonly string[] MaleWoodsmanRain = ["wayfarer", "duster", "postrider"];
    private static readonly string[] MaleMerchantRain = ["postrider", "duster", "wayfarer"];
    private static readonly string[] MaleFormalRain = ["postrider", "wayfarer"];
    private static readonly string[] MaleExplorerRain = ["wayfarer", "duster", "postrider", "storm"];

    private static readonly string[] FemaleGentryCold = ["pelisse", "mantle"];
    private static readonly string[] FemaleTownCold = ["pelisse", "mantle", "hearth"];
    private static readonly string[] FemaleWorkingCold = ["hearth", "pelisse", "mantle"];

    private static readonly string[] FemaleGentryRain = ["mantle", "stroll"];
    private static readonly string[] FemaleTownRain = ["stroll", "mantle"];
    private static readonly string[] FemaleWorkingRain = ["stroll", "hearth", "mantle"];

    private sealed record NotableWeatherSpec(
        string CutId,
        string DyeId,
        bool KeepHat,
        bool KeepNeck,
        string? CarryId,
        string KitLabel);

    // Every notable uses a private head with only their signature head-fitted gear staged under content/game/people/fitted/gear/.
    // Weather coats come from the shared frame (all 8 build morph targets), while headwear, glasses, and neckwear stay strictly
    // within assets staged for that notable's own face.
    private static readonly IReadOnlyDictionary<(string NotableId, ClothingWeatherTier Tier), NotableWeatherSpec> NotableSpecs =
        new Dictionary<(string, ClothingWeatherTier), NotableWeatherSpec>
        {
            [("port-lee-chief-reckoner", ClothingWeatherTier.Rain)] = new("greatcoat", "charcoal", KeepHat: false, KeepNeck: false, CarryId: null, "rain"),
            [("port-lee-chief-reckoner", ClothingWeatherTier.Cold)] = new("greatcoat", "charcoal", KeepHat: false, KeepNeck: false, CarryId: null, "winter"),

            [("port-lee-harbour-factor", ClothingWeatherTier.Rain)] = new("storm", "tar", KeepHat: true, KeepNeck: false, CarryId: null, "rain"),
            [("port-lee-harbour-factor", ClothingWeatherTier.Cold)] = new("greatcoat", "charcoal", KeepHat: true, KeepNeck: false, CarryId: null, "winter"),

            [("explorer-tomas-verrall", ClothingWeatherTier.Rain)] = new("postrider", "mire", KeepHat: true, KeepNeck: true, CarryId: "postrider-pack", "rain"),
            [("explorer-tomas-verrall", ClothingWeatherTier.Cold)] = new("capote", "fjord", KeepHat: true, KeepNeck: true, CarryId: "capote-pack", "winter"),

            [("explorer-luc-bouchard", ClothingWeatherTier.Rain)] = new("duster", "umber", KeepHat: true, KeepNeck: false, CarryId: "duster-bag", "rain"),
            [("explorer-luc-bouchard", ClothingWeatherTier.Cold)] = new("capote", "fjord", KeepHat: true, KeepNeck: false, CarryId: "capote-pack", "winter"),

            [("port-lee-almanac-clerk", ClothingWeatherTier.Rain)] = new("mantle", "iris", KeepHat: true, KeepNeck: false, CarryId: null, "rain"),
            [("port-lee-almanac-clerk", ClothingWeatherTier.Cold)] = new("pelisse", "mulberry", KeepHat: true, KeepNeck: false, CarryId: null, "winter"),

            [("explorer-helen-kestrel", ClothingWeatherTier.Rain)] = new("mantle", "wine", KeepHat: false, KeepNeck: false, CarryId: null, "rain"),
            [("explorer-helen-kestrel", ClothingWeatherTier.Cold)] = new("pelisse", "slate", KeepHat: false, KeepNeck: false, CarryId: null, "winter"),
        };

    /// <summary>
    /// Converts a local air temperature (from <c>SnowCover.AirAt</c>) into a 0..1 seasonal cold contribution so clear
    /// freezing winter days or tundra settlements dress residents warmly without overriding diagnostic weather presets.
    /// </summary>
    internal static double SeasonalColdFromAir(double air)
    {
        if (!double.IsFinite(air) || air >= SeasonalColdWarmAir) return 0d;
        if (air <= SeasonalColdFullAir) return 1d;
        return Math.Clamp((SeasonalColdWarmAir - air) / (SeasonalColdWarmAir - SeasonalColdFullAir), 0d, 1d);
    }

    /// <summary>Blends optional seasonal air temperature into <see cref="EnvironmentChannels.Cold"/> for outdoor clothing selection.</summary>
    internal static EnvironmentChannels WithSeasonalCold(EnvironmentChannels channels, double? air)
    {
        if (air is not double temp) return channels;
        double seasonal = SeasonalColdFromAir(temp);
        return seasonal > channels.Cold ? channels with { Cold = seasonal } : channels;
    }

    /// <summary>
    /// Resolves the continuous-channel clothing regime with hysteresis against <paramref name="previous"/>.
    /// Freezing/cold weather takes priority over rain (a blizzard calls for winter coats, not warm-rain cloaks).
    /// </summary>
    internal static ClothingWeatherTier Resolve(
        EnvironmentChannels channels,
        ClothingWeatherTier previous = ClothingWeatherTier.Fair)
    {
        double cold = double.IsFinite(channels.Cold) ? Math.Clamp(channels.Cold, 0d, 1d) : 0d;
        double precip = double.IsFinite(channels.Precipitation) ? Math.Clamp(channels.Precipitation, 0d, 1d) : 0d;

        if (previous == ClothingWeatherTier.Cold)
        {
            if (cold >= ColdReleaseThreshold)
                return ClothingWeatherTier.Cold;
            return precip >= RainEngagePrecipitation ? ClothingWeatherTier.Rain : ClothingWeatherTier.Fair;
        }

        if (cold >= ColdEngageThreshold)
            return ClothingWeatherTier.Cold;

        if (previous == ClothingWeatherTier.Rain)
            return precip >= RainReleasePrecipitation ? ClothingWeatherTier.Rain : ClothingWeatherTier.Fair;

        return precip >= RainEngagePrecipitation ? ClothingWeatherTier.Rain : ClothingWeatherTier.Fair;
    }

    /// <summary>
    /// Modulates an already-cast <see cref="FittedLook"/> (adult, child across all 3 bands, or named signature) for
    /// <paramref name="tier"/> while preserving <c>Face</c>, <c>Body</c>, <c>Hair</c>, <c>Beard</c>, <c>EyeColour</c>,
    /// and <c>ExposedScalp</c>.
    /// </summary>
    internal static FittedLook ModulateFitted(
        FittedFrame[] frames,
        PersonRecord person,
        FittedLook baseLook,
        ClothingWeatherTier tier)
    {
        ArgumentNullException.ThrowIfNull(frames);
        ArgumentNullException.ThrowIfNull(person);
        ArgumentNullException.ThrowIfNull(baseLook);

        if (tier == ClothingWeatherTier.Fair)
            return baseLook;

        // 1. Children (all 3 age bands 6-8, 9-12, 13-15): bundle up into staged winter coats, caps, scarves, and pressed -hat hair.
        if (person.AgeBand == PersonAgeBand.Child)
        {
            if (tier != ClothingWeatherTier.Cold)
                return baseLook;

            foreach (FittedFrame f in frames)
            {
                foreach (ChildFit child in f.Children)
                {
                    if (child.Face.Id == baseLook.Face.Id)
                        return child.BundleUp(baseLook);
                }
            }

            return baseLook;
        }

        FittedFrame? frame = frames.FirstOrDefault(f => f.Id == baseLook.Frame);
        if (frame is null)
            return baseLook;

        // 2. Named world notables: swap only onto frame-shared weather coats + coat-fitted carry packs while strictly
        // preserving each notable's private head, signature hair/beard, build/height, glasses, and staged head gear.
        if (person.Origin == PersonOriginKind.Notable && frame.Signatures.TryGetValue(person.Id, out SignatureFit? sig))
            return ModulateNotable(frame, sig, baseLook, tier);

        // 3. Regular town adults: choose a trade-appropriate staged winter or rain cut, dye, and kit on the same frame.
        return ModulateAdult(frame, person, baseLook, tier);
    }

    private static FittedLook ModulateNotable(
        FittedFrame frame,
        SignatureFit signature,
        FittedLook baseLook,
        ClothingWeatherTier tier)
    {
        if (!NotableSpecs.TryGetValue((signature.Notable, tier), out NotableWeatherSpec? spec))
            return baseLook;

        FittedCut? cut = frame.Outfits.FirstOrDefault(c => c.Id == spec.CutId);
        FittedDye? dye = cut?.Dyes.FirstOrDefault(d => d.Id == spec.DyeId) ?? cut?.Dyes.FirstOrDefault();
        if (cut is null || dye is null)
            return baseLook;

        string? hat = spec.KeepHat ? baseLook.Kit?.Hat : null;
        string? glasses = baseLook.Kit?.Glasses ?? signature.Glasses;
        string? neck = spec.KeepNeck ? baseLook.Kit?.Neck : null;
        float beardDrape = spec.KeepNeck ? baseLook.Kit?.BeardDrape ?? 0f : 0f;
        string? carry = spec.CarryId;

        FittedKit? kit = hat is null && glasses is null && neck is null && carry is null
            ? null
            : new FittedKit(spec.KitLabel, hat, glasses, neck, carry, beardDrape, cut.HairFit);

        return baseLook with
        {
            Cut = cut,
            Dye = dye,
            Kit = kit,
            Headwear = frame.HatFitFor(hat),
        };
    }

    private static FittedLook ModulateAdult(
        FittedFrame frame,
        PersonRecord person,
        FittedLook baseLook,
        ClothingWeatherTier tier)
    {
        if (frame.Gender == PersonGender.Male)
        {
            if (tier == ClothingWeatherTier.Cold && MaleColdCuts.Contains(baseLook.Cut.Id))
                return baseLook;
            if (tier == ClothingWeatherTier.Rain && MaleRainCuts.Contains(baseLook.Cut.Id))
                return baseLook;
        }
        else
        {
            if (tier == ClothingWeatherTier.Cold)
            {
                if (FemaleColdCuts.Contains(baseLook.Cut.Id))
                    return baseLook;
                if (baseLook.Cut.Id == "hearth")
                    return UpgradeHearthKitForCold(frame, baseLook);
            }
            else if (tier == ClothingWeatherTier.Rain && FemaleRainCuts.Contains(baseLook.Cut.Id))
            {
                return baseLook;
            }
        }

        string[] candidateIds = AdultWeatherCuts(frame.Gender, person.Look.ProfileId, tier);
        FittedCut[] available = [.. candidateIds
            .Select(id => frame.Outfits.FirstOrDefault(c => c.Id == id))
            .OfType<FittedCut>()];
        if (available.Length == 0)
            return baseLook;

        FittedCut cut = PickDeterministic(available, person.RecipeSeed, $"weather-cut|{tier}");
        if (cut.Dyes.Length == 0)
            return baseLook;
        FittedDye dye = PickDeterministic(cut.Dyes, person.RecipeSeed, $"weather-dye|{cut.Id}");

        FittedKit? kit = SelectAdultKit(cut, person.RecipeSeed, tier);
        DrawnPerson? syncedDrawn = baseLook.Drawn;
        if (syncedDrawn is not null)
        {
            kit = FittedFrame.ApplyEyewearTrait(kit, syncedDrawn.Trait(WanderingResidents.TraitEyewear));
            syncedDrawn = WanderingResidents.SynchronizeDrawnLook(
                syncedDrawn, baseLook.Face.Id, baseLook.Hair, baseLook.Beard, cut.Id, dye.Id, kit?.Hat, baseLook.Body, facePool: baseLook.Face.TownPool);
        }

        return baseLook with
        {
            Cut = cut,
            Dye = dye,
            Kit = kit,
            Headwear = frame.HatFitFor(kit?.Hat),
            Drawn = syncedDrawn,
        };
    }

    private static FittedLook UpgradeHearthKitForCold(FittedFrame frame, FittedLook baseLook)
    {
        if (baseLook.Kit?.Neck is not null)
            return baseLook;
        FittedKit? warmKit = baseLook.Cut.Kits.FirstOrDefault(k => k.Neck is not null);
        if (warmKit is null)
            return baseLook;
        DrawnPerson? syncedDrawn = baseLook.Drawn;
        if (syncedDrawn is not null)
        {
            warmKit = FittedFrame.ApplyEyewearTrait(warmKit, syncedDrawn.Trait(WanderingResidents.TraitEyewear));
            syncedDrawn = WanderingResidents.SynchronizeDrawnLook(
                syncedDrawn, baseLook.Face.Id, baseLook.Hair, baseLook.Beard, baseLook.Cut.Id, baseLook.Dye.Id, warmKit?.Hat, baseLook.Body, facePool: baseLook.Face.TownPool);
        }
        return baseLook with
        {
            Kit = warmKit,
            Headwear = frame.HatFitFor(warmKit?.Hat),
            Drawn = syncedDrawn,
        };
    }

    private static FittedKit? SelectAdultKit(FittedCut cut, ulong seed, ClothingWeatherTier tier)
    {
        if (cut.Kits.Length == 0) return null;
        if (tier == ClothingWeatherTier.Cold && cut.Id == "hearth")
        {
            FittedKit[] warm = [.. cut.Kits.Where(k => k.Neck is not null)];
            if (warm.Length > 0)
                return PickDeterministic(warm, seed, $"weather-kit|{cut.Id}|{tier}");
        }

        return PickDeterministic(cut.Kits, seed, $"weather-kit|{cut.Id}|{tier}");
    }

    private static string[] AdultWeatherCuts(PersonGender gender, string profileId, ClothingWeatherTier tier)
    {
        if (gender == PersonGender.Male)
        {
            if (tier == ClothingWeatherTier.Cold)
            {
                return profileId switch
                {
                    "townsman-gentry" => MaleGentryCold,
                    "townsman-scholar" => MaleScholarCold,
                    "townsman-merchant" => MaleMerchantCold,
                    "townsman-working" => MaleWorkingCold,
                    "townsman-dockside" => MaleDocksideCold,
                    "townsman-woodsman" => MaleWoodsmanCold,
                    "townsman-winter" => MaleDocksideCold,
                    _ => MaleExplorerCold,
                };
            }

            return profileId switch
            {
                "townsman-dockside" => MaleDocksideRain,
                "townsman-working" => MaleWorkingRain,
                "townsman-woodsman" => MaleWoodsmanRain,
                "townsman-merchant" => MaleMerchantRain,
                "townsman-gentry" or "townsman-scholar" => MaleFormalRain,
                _ => MaleExplorerRain,
            };
        }

        if (tier == ClothingWeatherTier.Cold)
        {
            return profileId switch
            {
                "townswoman-gentry" => FemaleGentryCold,
                "townswoman-merchant" or "townswoman-scholar" => FemaleTownCold,
                _ => FemaleWorkingCold,
            };
        }

        return profileId switch
        {
            "townswoman-gentry" => FemaleGentryRain,
            "townswoman-merchant" or "townswoman-scholar" => FemaleTownRain,
            _ => FemaleWorkingRain,
        };
    }

    /// <summary>
    /// Selects a coherent weather-modulated overlay <see cref="ParahumanArchetype"/> and <see cref="ParahumanEnsemble"/>
    /// for the fallback <c>parahuman/1</c> recipe path while leaving face, hair, and beard on the resident's original archetype.
    /// </summary>
    internal static (ParahumanArchetype ClothingArch, ParahumanEnsemble? Ensemble) SelectParahumanEnsemble(
        ParahumanArchetypeCatalog archetypes,
        ParahumanArchetype baseArch,
        PersonGender gender,
        ulong recipeSeed,
        ClothingWeatherTier tier)
    {
        if (tier == ClothingWeatherTier.Fair)
            return (baseArch, null);

        (string ArchId, string EnsembleId)[] candidates = ParahumanWeatherCandidates(baseArch.Id, gender, tier);
        List<(ParahumanArchetype Arch, ParahumanEnsemble Ensemble)> available = [];
        foreach ((string archId, string ensId) in candidates)
        {
            if (archetypes.TryGet(archId, out ParahumanArchetype? targetArch)
                && targetArch.Ensembles.TryGetValue(ensId, out ParahumanEnsemble? targetEns))
            {
                available.Add((targetArch, targetEns));
            }
        }

        if (available.Count == 0)
            return (baseArch, null);

        double u = Unit(recipeSeed, $"parahuman-weather-ens|{tier}");
        return available[Math.Min((int)(u * available.Count), available.Count - 1)];
    }

    /// <summary>Filters and weights an ensemble's cloak pool for rain or cold in the <c>parahuman/1</c> recipe path.</summary>
    internal static ParahumanOutfitChoice[] ModulateParahumanCloaks(
        ParahumanOutfitChoice[] pool,
        ClothingWeatherTier tier)
    {
        if (tier == ClothingWeatherTier.Fair || pool.Length == 0)
            return pool;

        ParahumanOutfitChoice[] covered = [.. pool.Where(c => !string.Equals(c.Style, "none", StringComparison.Ordinal))];
        if (covered.Length == 0)
            return pool;

        if (tier == ClothingWeatherTier.Rain)
        {
            // Favour oilskin rain capes, woven shawls, and ponchos during rain while keeping all valid rain cloaks eligible.
            return [.. covered.Select(c =>
                string.Equals(c.Style, "poncho", StringComparison.Ordinal)
                || (c.Texture?.Contains("oilskin", StringComparison.OrdinalIgnoreCase) ?? false)
                    ? c with { Weight = c.Weight * RainPonchoWeightBoost }
                    : c)];
        }

        return covered;
    }

    /// <summary>Prefers non-null headwear and winter neckwear in cold/rain when the ensemble declares them.</summary>
    internal static ParahumanWardrobeChoice[] ModulateParahumanAccessoryPool(
        ParahumanWardrobeChoice[] pool,
        string slot,
        ClothingWeatherTier tier)
    {
        if (tier == ClothingWeatherTier.Fair || pool.Length == 0)
            return pool;

        bool requireNonNull = slot == "hat" || (slot == "neck" && tier == ClothingWeatherTier.Cold);
        if (!requireNonNull)
            return pool;

        ParahumanWardrobeChoice[] worn = [.. pool.Where(c => c.Id is not null)];
        return worn.Length > 0 ? worn : pool;
    }

    private static (string ArchId, string EnsembleId)[] ParahumanWeatherCandidates(
        string baseArchId,
        PersonGender gender,
        ClothingWeatherTier tier)
    {
        if (gender == PersonGender.Male)
        {
            if (tier == ClothingWeatherTier.Cold)
            {
                return baseArchId switch
                {
                    "wy-gentry" or "wy-town-official" => [("wy-gentry", "gentry-greatcoat")],
                    "wy-woodsman" => [("wy-woodsman", "capote-blanket-woodsman"), ("wy-winter-traveler", "winter-capote-fur")],
                    _ => [("wy-winter-traveler", "winter-capote-fur"), ("wy-winter-traveler", "winter-sheepskin-jerkin")],
                };
            }

            return baseArchId switch
            {
                "wy-riverhand" => [("wy-riverhand", "storm-oilskin-boatman")],
                "wy-gentry" or "wy-town-official" => [("wy-frontier-rider", "postrider-capelet"), ("wy-traveler", "cloaked-wayfarer")],
                _ => [("wy-riverhand", "storm-oilskin-boatman"), ("wy-traveler", "cloaked-wayfarer"), ("wy-frontier-rider", "postrider-capelet")],
            };
        }

        if (tier == ClothingWeatherTier.Cold)
        {
            return baseArchId switch
            {
                "wy-gentry-woman" => [("wy-gentry-woman", "parlor-pelisse"), ("wy-gentry-woman", "carriage-mantle")],
                "wy-townswoman" => [("wy-gentry-woman", "parlor-pelisse"), ("wy-homestead-woman", "hearth-shawl-dress")],
                _ => [("wy-homestead-woman", "hearth-shawl-dress"), ("wy-gentry-woman", "parlor-pelisse")],
            };
        }

        return baseArchId switch
        {
            "wy-gentry-woman" => [("wy-gentry-woman", "carriage-mantle")],
            "wy-townswoman" => [("wy-townswoman", "shawl-stroll"), ("wy-gentry-woman", "carriage-mantle")],
            _ => [("wy-homestead-woman", "hearth-shawl-dress"), ("wy-townswoman", "shawl-stroll")],
        };
    }

    private static T PickDeterministic<T>(T[] choices, ulong seed, string purpose)
    {
        double u = Unit(seed, purpose);
        return choices[Math.Min((int)(u * choices.Length), choices.Length - 1)];
    }

    private static double Unit(ulong seed, string purpose) =>
        TownPopulation.Unit(string.Create(CultureInfo.InvariantCulture, $"recipe|{seed:x16}|{purpose}"));
}
