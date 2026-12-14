using System.Collections.ObjectModel;
using System.Text.Json;
using Rusty.Engine;

namespace CraftSurvive.Game.Modules.People;

/// <summary>One weighted garment slot choice inside a <see cref="ParahumanArchetype"/> or <see cref="ParahumanEnsemble"/> (#11711).</summary>
internal sealed record ParahumanOutfitChoice(
    string Style,
    string? Texture,
    double Weight,
    string? Neckline = null,
    double? SleeveLength = null,
    double? HemLength = null);

/// <summary>One weighted 3D wardrobe piece choice (<c>Id == null</c> means leave the slot bare) (#11711).</summary>
internal sealed record ParahumanWardrobeChoice(string? Id, double Weight);

/// <summary>One named coordinated dye colorway card from a <c>parahuman-archetype/1</c> file (#11711).</summary>
internal sealed record ParahumanColorway(
    string Id,
    string Label,
    double Weight,
    IReadOnlyDictionary<string, string> Slots);

/// <summary>One 5-layer <c>amiga-pixel</c> face set declared by a <c>parahuman-archetype/1</c> file (#11711).</summary>
internal sealed record ParahumanFaceSet(
    string Id,
    double Weight,
    string SkinMode,
    string Eyes,
    string Brows,
    string Lips,
    string Nose,
    string Complexion,
    string Irises,
    int IrisPx,
    bool Nearest);

/// <summary>
/// One coherent, collision-free 1840s outfit template inside a <see cref="ParahumanArchetype"/> (#11711):
/// pairs only mutually harmonious top, bottom, cloak, belt, footwear, headwear, neckwear, eyewear, and bags
/// with bounded per-slot alternates and validated colorway cards.
/// </summary>
internal sealed record ParahumanEnsemble(
    string Id,
    string Label,
    double Weight,
    string[] Tags,
    double Fit,
    double Fullness,
    string BeltMode,
    string[] ColorwayIds,
    ParahumanOutfitChoice[] Top,
    ParahumanOutfitChoice[] Bottom,
    ParahumanOutfitChoice[] Cloak,
    IReadOnlyDictionary<string, ParahumanWardrobeChoice[]> Wardrobe);

/// <summary>
/// Data-driven <c>parahuman-archetype/1</c> definition loaded directly from
/// <c>content/game/people/parahuman/overlay/archetypes/*.json</c> (#11711) so Studio and the live game share one
/// single source of truth for faces, hair, beards, colorways, and coherent outfit ensembles.
/// </summary>
internal sealed record ParahumanArchetype(
    string Id,
    string Label,
    PersonGender Gender,
    IReadOnlyDictionary<string, ParahumanColorway> Colorways,
    ParahumanColorway[] ColorwayList,
    IReadOnlyDictionary<string, ParahumanWardrobeChoice[]> WardrobePools,
    ParahumanFaceSet[] FaceSets,
    IReadOnlyDictionary<string, ParahumanEnsemble> Ensembles,
    ParahumanEnsemble[] EnsembleList);

/// <summary>
/// Loaded catalog of all staged <c>parahuman-archetype/1</c> definitions plus overlay tintability indexes
/// (<c>garments/index.json</c> and <c>wardrobe/index.json</c>) (#11711).
/// </summary>
internal sealed class ParahumanArchetypeCatalog
{
    internal const string OverlayRoot = "people/parahuman/overlay/";
    internal const string OverlayManifestPath = OverlayRoot + "manifest.json";
    internal const string ArchetypesPrefix = "archetypes/";
    internal const string GarmentsIndexPath = OverlayRoot + "garments/index.json";
    internal const string WardrobeIndexPath = OverlayRoot + "wardrobe/index.json";

    private const string ExpectedSchema = "parahuman-archetype/1";

    private readonly IReadOnlyDictionary<string, ParahumanArchetype> byId;
    private readonly IReadOnlySet<string> knownGarments;
    private readonly IReadOnlySet<string> tintableGarments;
    private readonly IReadOnlySet<string> knownWardrobe;
    private readonly IReadOnlySet<string> tintableWardrobe;

    private ParahumanArchetypeCatalog(
        IReadOnlyDictionary<string, ParahumanArchetype> byId,
        IReadOnlySet<string> knownGarments,
        IReadOnlySet<string> tintableGarments,
        IReadOnlySet<string> knownWardrobe,
        IReadOnlySet<string> tintableWardrobe)
    {
        this.byId = byId;
        this.knownGarments = knownGarments;
        this.tintableGarments = tintableGarments;
        this.knownWardrobe = knownWardrobe;
        this.tintableWardrobe = tintableWardrobe;
    }

    internal IReadOnlyDictionary<string, ParahumanArchetype> All => byId;
    internal IReadOnlySet<string> KnownGarments => knownGarments;
    internal IReadOnlySet<string> KnownWardrobe => knownWardrobe;

    internal bool TryGet(string archetypeId, out ParahumanArchetype archetype) =>
        byId.TryGetValue(archetypeId, out archetype!);

    internal ParahumanArchetype Resolve(string archetypeId, PersonGender gender)
    {
        if (byId.TryGetValue(archetypeId, out ParahumanArchetype? exact))
            return exact;
        string fallback = gender == PersonGender.Male ? "wy-townsman" : "wy-townswoman";
        if (byId.TryGetValue(fallback, out ParahumanArchetype? byGender))
            return byGender;
        return byId.Values.First(a => a.Gender == gender);
    }

    internal bool IsGarmentTintable(string? textureId) =>
        textureId is { Length: > 0 }
        && (tintableGarments.Contains(textureId) || textureId.EndsWith("-tintable", StringComparison.Ordinal));

    internal bool IsWardrobeTintable(string? pieceId) =>
        pieceId is { Length: > 0 } && tintableWardrobe.Contains(pieceId);

    /// <summary>Loads and validates all staged overlay archetypes from <paramref name="content"/> (returns null if no overlay is staged).</summary>
    internal static ParahumanArchetypeCatalog? TryRead(ProductContent content)
    {
        ArgumentNullException.ThrowIfNull(content);
        if (!content.TryReadFile(OverlayManifestPath, out _))
            return null;

        (HashSet<string> knownG, HashSet<string> tintG) = content.TryReadFile(GarmentsIndexPath, out _)
            ? ParseGarmentsIndex(content.ReadText(GarmentsIndexPath))
            : ([], []);
        (HashSet<string> knownW, HashSet<string> tintW) = content.TryReadFile(WardrobeIndexPath, out _)
            ? ParseWardrobeIndex(content.ReadText(WardrobeIndexPath))
            : ([], []);

        List<string> archPaths = ExtractArchetypePaths(content.ReadText(OverlayManifestPath));
        if (archPaths.Count == 0)
            return null;

        Dictionary<string, ParahumanArchetype> loaded = new(StringComparer.Ordinal);
        foreach (string rel in archPaths)
        {
            string fullPath = OverlayRoot + rel;
            if (!content.TryReadFile(fullPath, out _)) continue;
            ParahumanArchetype arch = ParseArchetype(content.ReadText(fullPath), fullPath, knownG, knownW);
            loaded[arch.Id] = arch;
        }

        return loaded.Count == 0
            ? null
            : new ParahumanArchetypeCatalog(
                new ReadOnlyDictionary<string, ParahumanArchetype>(loaded),
                knownG,
                tintG,
                knownW,
                tintW);
    }

    /// <summary>Loads and validates all overlay archetypes directly from a filesystem overlay root (CMS / tests).</summary>
    internal static ParahumanArchetypeCatalog? TryReadFromDirectory(string overlayDirectory)
    {
        if (string.IsNullOrWhiteSpace(overlayDirectory) || !Directory.Exists(overlayDirectory))
            return null;

        string archDir = Path.Combine(overlayDirectory, "archetypes");
        if (!Directory.Exists(archDir))
            return null;

        string garmentsPath = Path.Combine(overlayDirectory, "garments", "index.json");
        string wardrobePath = Path.Combine(overlayDirectory, "wardrobe", "index.json");
        (HashSet<string> knownG, HashSet<string> tintG) = File.Exists(garmentsPath)
            ? ParseGarmentsIndex(File.ReadAllText(garmentsPath))
            : ([], []);
        (HashSet<string> knownW, HashSet<string> tintW) = File.Exists(wardrobePath)
            ? ParseWardrobeIndex(File.ReadAllText(wardrobePath))
            : ([], []);

        Dictionary<string, ParahumanArchetype> loaded = new(StringComparer.Ordinal);
        foreach (string file in Directory.GetFiles(archDir, "*.json").OrderBy(p => p, StringComparer.Ordinal))
        {
            ParahumanArchetype arch = ParseArchetype(File.ReadAllText(file), file, knownG, knownW);
            loaded[arch.Id] = arch;
        }

        return loaded.Count == 0
            ? null
            : new ParahumanArchetypeCatalog(
                new ReadOnlyDictionary<string, ParahumanArchetype>(loaded),
                knownG,
                tintG,
                knownW,
                tintW);
    }

    private static List<string> ExtractArchetypePaths(string manifestJson)
    {
        List<string> paths = [];
        using JsonDocument doc = JsonDocument.Parse(manifestJson);
        if (!doc.RootElement.TryGetProperty("files", out JsonElement filesEl) || filesEl.ValueKind != JsonValueKind.Array)
            return paths;

        foreach (JsonElement item in filesEl.EnumerateArray())
        {
            if (item.TryGetProperty("path", out JsonElement pathEl) && pathEl.ValueKind == JsonValueKind.String)
            {
                string? rel = pathEl.GetString();
                if (rel is not null
                    && rel.StartsWith(ArchetypesPrefix, StringComparison.Ordinal)
                    && rel.EndsWith(".json", StringComparison.Ordinal))
                {
                    paths.Add(rel);
                }
            }
        }

        paths.Sort(StringComparer.Ordinal);
        return paths;
    }

    private static (HashSet<string> Known, HashSet<string> Tintable) ParseGarmentsIndex(string json)
    {
        HashSet<string> known = new(StringComparer.Ordinal);
        HashSet<string> tintable = new(StringComparer.Ordinal);
        using JsonDocument doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("textures", out JsonElement arr) || arr.ValueKind != JsonValueKind.Array)
            return (known, tintable);

        foreach (JsonElement item in arr.EnumerateArray())
        {
            if (!item.TryGetProperty("id", out JsonElement idEl) || idEl.ValueKind != JsonValueKind.String)
                continue;
            string id = idEl.GetString()!;
            known.Add(id);
            if (item.TryGetProperty("tintable", out JsonElement tEl) && tEl.ValueKind == JsonValueKind.True)
                tintable.Add(id);
        }

        return (known, tintable);
    }

    private static (HashSet<string> Known, HashSet<string> Tintable) ParseWardrobeIndex(string json)
    {
        HashSet<string> known = new(StringComparer.Ordinal);
        HashSet<string> tintable = new(StringComparer.Ordinal);
        using JsonDocument doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("pieces", out JsonElement arr) || arr.ValueKind != JsonValueKind.Array)
            return (known, tintable);

        foreach (JsonElement item in arr.EnumerateArray())
        {
            if (!item.TryGetProperty("id", out JsonElement idEl) || idEl.ValueKind != JsonValueKind.String)
                continue;
            string id = idEl.GetString()!;
            known.Add(id);
            if (item.TryGetProperty("tintable", out JsonElement tEl) && tEl.ValueKind == JsonValueKind.True)
                tintable.Add(id);
        }

        return (known, tintable);
    }

    private static ParahumanArchetype ParseArchetype(
        string json,
        string sourceLabel,
        HashSet<string> knownGarments,
        HashSet<string> knownWardrobe)
    {
        using JsonDocument doc = JsonDocument.Parse(json);
        JsonElement root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException($"{sourceLabel}: archetype root must be a JSON object.");

        string schema = ReadRequiredString(root, "schema", sourceLabel);
        if (!string.Equals(schema, ExpectedSchema, StringComparison.Ordinal))
            throw new InvalidDataException($"{sourceLabel}: expected schema '{ExpectedSchema}', got '{schema}'.");

        string id = ReadRequiredString(root, "id", sourceLabel);
        string label = root.TryGetProperty("label", out JsonElement lblEl) && lblEl.ValueKind == JsonValueKind.String
            ? lblEl.GetString()!
            : id;

        if (!root.TryGetProperty("base", out JsonElement baseEl) || baseEl.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException($"{sourceLabel}: missing 'base' object.");
        string genderRaw = ReadRequiredString(baseEl, "gender", $"{sourceLabel}.base");
        PersonGender gender = genderRaw switch
        {
            "male" => PersonGender.Male,
            "female" => PersonGender.Female,
            _ => throw new InvalidDataException($"{sourceLabel}.base.gender: unknown gender '{genderRaw}'."),
        };

        // Colorways
        Dictionary<string, ParahumanColorway> colorways = new(StringComparer.Ordinal);
        List<ParahumanColorway> colorwayList = [];
        if (root.TryGetProperty("colorways", out JsonElement cwArr) && cwArr.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement item in cwArr.EnumerateArray())
            {
                string cid = ReadRequiredString(item, "id", $"{sourceLabel}.colorways");
                string clabel = item.TryGetProperty("label", out JsonElement clEl) && clEl.ValueKind == JsonValueKind.String
                    ? clEl.GetString()!
                    : cid;
                double weight = ReadPositiveDouble(item, "weight", 1.0);
                Dictionary<string, string> slots = new(StringComparer.Ordinal);
                if (item.TryGetProperty("slots", out JsonElement slotsEl) && slotsEl.ValueKind == JsonValueKind.Object)
                {
                    foreach (JsonProperty sp in slotsEl.EnumerateObject())
                    {
                        if (sp.Value.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(sp.Value.GetString()))
                            slots[sp.Name] = sp.Value.GetString()!.Trim();
                    }
                }

                ParahumanColorway cw = new(cid, clabel, weight, new ReadOnlyDictionary<string, string>(slots));
                colorways[cid] = cw;
                colorwayList.Add(cw);
            }
        }

        // Wardrobe pools (hair, beard, boots, fallback slots)
        Dictionary<string, ParahumanWardrobeChoice[]> wardrobePools = ParseWardrobePools(root, "wardrobePools", sourceLabel, knownWardrobe);

        // Face sets
        List<ParahumanFaceSet> faceSets = [];
        if (root.TryGetProperty("faceSets", out JsonElement fsArr) && fsArr.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement item in fsArr.EnumerateArray())
            {
                string fid = ReadRequiredString(item, "id", $"{sourceLabel}.faceSets");
                double weight = ReadPositiveDouble(item, "weight", 1.0);
                string skinMode = ReadOptionalString(item, "skinMode") ?? "amiga-pixel";
                string eyes = ReadOptionalString(item, "eyes") ?? fid;
                string brows = ReadOptionalString(item, "brows") ?? fid;
                string lips = ReadOptionalString(item, "lips") ?? fid;
                string nose = ReadOptionalString(item, "nose") ?? fid;
                string complexion = ReadOptionalString(item, "complexion") ?? fid;
                string irises = ReadOptionalString(item, "irises") ?? "amiga-crisp";
                int irisPx = item.TryGetProperty("irisPx", out JsonElement ipEl) && ipEl.ValueKind == JsonValueKind.Number
                    ? ipEl.GetInt32()
                    : 9;
                bool nearest = !item.TryGetProperty("nearest", out JsonElement nEl) || nEl.ValueKind != JsonValueKind.False;
                faceSets.Add(new ParahumanFaceSet(fid, weight, skinMode, eyes, brows, lips, nose, complexion, irises, irisPx, nearest));
            }
        }

        if (faceSets.Count == 0)
            throw new InvalidDataException($"{sourceLabel}: must declare at least one faceSet.");

        // Coherent Ensembles
        Dictionary<string, ParahumanEnsemble> ensembles = new(StringComparer.Ordinal);
        List<ParahumanEnsemble> ensembleList = [];
        if (root.TryGetProperty("ensembles", out JsonElement ensArr) && ensArr.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement item in ensArr.EnumerateArray())
            {
                ParahumanEnsemble ens = ParseEnsemble(item, $"{sourceLabel}.ensembles", gender, colorways, knownGarments, knownWardrobe);
                if (!ensembles.TryAdd(ens.Id, ens))
                    throw new InvalidDataException($"{sourceLabel}.ensembles: duplicate ensemble id '{ens.Id}'.");
                ensembleList.Add(ens);
            }
        }

        // Backwards-compatible fallback: if an archetype omits `ensembles`, synthesize a single default ensemble from `outfitPools`.
        if (ensembleList.Count == 0 && root.TryGetProperty("outfitPools", out JsonElement opEl) && opEl.ValueKind == JsonValueKind.Object)
        {
            ParahumanOutfitChoice[] top = ParseOutfitChoices(opEl, "top", $"{sourceLabel}.outfitPools", knownGarments);
            ParahumanOutfitChoice[] bottom = ParseOutfitChoices(opEl, "bottom", $"{sourceLabel}.outfitPools", knownGarments);
            ParahumanOutfitChoice[] cloak = ParseOutfitChoices(opEl, "cloak", $"{sourceLabel}.outfitPools", knownGarments);
            string[] allCwIds = [.. colorwayList.Select(c => c.Id)];
            ParahumanEnsemble synth = new(
                "default",
                label,
                1.0,
                [],
                gender == PersonGender.Male ? 0.58 : 0.62,
                gender == PersonGender.Male ? 0.42 : 0.44,
                "cinched",
                allCwIds,
                top,
                bottom,
                cloak,
                new ReadOnlyDictionary<string, ParahumanWardrobeChoice[]>(wardrobePools));
            ensembles[synth.Id] = synth;
            ensembleList.Add(synth);
        }

        return new ParahumanArchetype(
            id,
            label,
            gender,
            new ReadOnlyDictionary<string, ParahumanColorway>(colorways),
            [.. colorwayList],
            new ReadOnlyDictionary<string, ParahumanWardrobeChoice[]>(wardrobePools),
            [.. faceSets],
            new ReadOnlyDictionary<string, ParahumanEnsemble>(ensembles),
            [.. ensembleList]);
    }

    private static ParahumanEnsemble ParseEnsemble(
        JsonElement item,
        string ctx,
        PersonGender gender,
        Dictionary<string, ParahumanColorway> colorways,
        HashSet<string> knownGarments,
        HashSet<string> knownWardrobe)
    {
        string id = ReadRequiredString(item, "id", ctx);
        string eCtx = $"{ctx}.{id}";
        string label = ReadOptionalString(item, "label") ?? id;
        double weight = ReadPositiveDouble(item, "weight", 1.0);
        string[] tags = ReadStringArray(item, "tags");
        double fit = ReadPositiveDouble(item, "fit", gender == PersonGender.Male ? 0.60 : 0.62);
        double fullness = ReadPositiveDouble(item, "fullness", gender == PersonGender.Male ? 0.42 : 0.44);
        string beltMode = ReadOptionalString(item, "belt") ?? "cinched";
        string[] cwIds = ReadStringArray(item, "colorways");
        foreach (string cid in cwIds)
        {
            if (colorways.Count > 0 && !colorways.ContainsKey(cid))
                throw new InvalidDataException($"{eCtx}.colorways: unknown colorway '{cid}'.");
        }

        ParahumanOutfitChoice[] top = ParseOutfitChoices(item, "top", eCtx, knownGarments);
        ParahumanOutfitChoice[] bottom = ParseOutfitChoices(item, "bottom", eCtx, knownGarments);
        ParahumanOutfitChoice[] cloak = ParseOutfitChoices(item, "cloak", eCtx, knownGarments);
        Dictionary<string, ParahumanWardrobeChoice[]> wardrobe = ParseWardrobePools(item, "wardrobe", eCtx, knownWardrobe);

        // Enforce structural collision invariants at load time.
        bool hasRobe = top.Any(t => string.Equals(t.Style, "robe", StringComparison.Ordinal));
        bool hasSkirt = bottom.Any(b => string.Equals(b.Style, "long-skirt", StringComparison.Ordinal) || string.Equals(b.Style, "skirt", StringComparison.Ordinal));
        bool hasApron = cloak.Any(c => string.Equals(c.Style, "apron", StringComparison.Ordinal));
        bool hasOuterCoat = cloak.Any(c => c.Style is "coat" or "waistcoat");
        if (hasRobe && (hasSkirt || hasOuterCoat))
            throw new InvalidDataException($"{eCtx}: robe top cannot combine with skirt, coat, or waistcoat.");
        if (hasApron && (!string.Equals(beltMode, "none", StringComparison.Ordinal) || wardrobe.ContainsKey("belt")))
            throw new InvalidDataException($"{eCtx}: apron ensemble must omit belt to avoid buckle poke-through.");

        return new ParahumanEnsemble(
            id,
            label,
            weight,
            tags,
            fit,
            fullness,
            beltMode,
            cwIds,
            top,
            bottom,
            cloak,
            new ReadOnlyDictionary<string, ParahumanWardrobeChoice[]>(wardrobe));
    }

    private static ParahumanOutfitChoice[] ParseOutfitChoices(
        JsonElement parent,
        string property,
        string ctx,
        HashSet<string> knownGarments)
    {
        if (!parent.TryGetProperty(property, out JsonElement arr) || arr.ValueKind != JsonValueKind.Array)
            return [];

        List<ParahumanOutfitChoice> list = [];
        foreach (JsonElement item in arr.EnumerateArray())
        {
            string style = ReadRequiredString(item, "style", $"{ctx}.{property}");
            string? texture = ReadOptionalString(item, "texture");
            if (texture is not null && knownGarments.Count > 0 && !knownGarments.Contains(texture))
                throw new InvalidDataException($"{ctx}.{property}: unknown overlay garment texture '{texture}'.");
            double weight = ReadPositiveDouble(item, "weight", 1.0);
            string? neckline = ReadOptionalString(item, "neckline");
            double? sleeve = ReadOptionalDouble(item, "sleeveLength");
            double? hem = ReadOptionalDouble(item, "hemLength");
            list.Add(new ParahumanOutfitChoice(style, texture, weight, neckline, sleeve, hem));
        }

        return [.. list];
    }

    private static Dictionary<string, ParahumanWardrobeChoice[]> ParseWardrobePools(
        JsonElement parent,
        string property,
        string ctx,
        HashSet<string> knownWardrobe)
    {
        Dictionary<string, ParahumanWardrobeChoice[]> pools = new(StringComparer.Ordinal);
        if (!parent.TryGetProperty(property, out JsonElement obj) || obj.ValueKind != JsonValueKind.Object)
            return pools;

        foreach (JsonProperty slot in obj.EnumerateObject())
        {
            if (slot.Value.ValueKind != JsonValueKind.Array) continue;
            List<ParahumanWardrobeChoice> choices = [];
            foreach (JsonElement item in slot.Value.EnumerateArray())
            {
                string? id = null;
                if (item.TryGetProperty("id", out JsonElement idEl) && idEl.ValueKind == JsonValueKind.String)
                    id = idEl.GetString();
                if (id is not null && knownWardrobe.Count > 0 && !knownWardrobe.Contains(id))
                    throw new InvalidDataException($"{ctx}.{property}.{slot.Name}: unknown overlay wardrobe piece '{id}'.");
                double weight = ReadPositiveDouble(item, "weight", 1.0);
                choices.Add(new ParahumanWardrobeChoice(id, weight));
            }

            if (choices.Count > 0)
                pools[slot.Name] = [.. choices];
        }

        return pools;
    }

    private static string ReadRequiredString(JsonElement obj, string prop, string ctx)
    {
        if (!obj.TryGetProperty(prop, out JsonElement el) || el.ValueKind != JsonValueKind.String)
            throw new InvalidDataException($"{ctx}: missing string property '{prop}'.");
        string value = el.GetString()!.Trim();
        if (value.Length == 0)
            throw new InvalidDataException($"{ctx}.{prop}: cannot be empty.");
        return value;
    }

    private static string? ReadOptionalString(JsonElement obj, string prop) =>
        obj.TryGetProperty(prop, out JsonElement el) && el.ValueKind == JsonValueKind.String
            ? (el.GetString()?.Trim() is { Length: > 0 } s ? s : null)
            : null;

    private static double ReadPositiveDouble(JsonElement obj, string prop, double fallback)
    {
        if (!obj.TryGetProperty(prop, out JsonElement el) || el.ValueKind != JsonValueKind.Number)
            return fallback;
        double v = el.GetDouble();
        return double.IsFinite(v) && v > 0 ? v : fallback;
    }

    private static double? ReadOptionalDouble(JsonElement obj, string prop) =>
        obj.TryGetProperty(prop, out JsonElement el) && el.ValueKind == JsonValueKind.Number && double.IsFinite(el.GetDouble())
            ? el.GetDouble()
            : null;

    private static string[] ReadStringArray(JsonElement obj, string prop)
    {
        if (!obj.TryGetProperty(prop, out JsonElement arr) || arr.ValueKind != JsonValueKind.Array)
            return [];
        List<string> list = [];
        foreach (JsonElement item in arr.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.String && item.GetString()?.Trim() is { Length: > 0 } s)
                list.Add(s);
        }

        return [.. list];
    }
}
