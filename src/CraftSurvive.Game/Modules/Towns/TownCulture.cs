using System.Text.Json;
using CraftSurvive.Game.Modules.WorldGen;

namespace CraftSurvive.Game.Modules.Towns;

/// <summary>Whether a tradition spans the Leeward March or belongs to the valleys it is given to.</summary>
internal enum CultureScope { LeeWide, Regional }

/// <summary>What a building shows its culture as: a home's altar or slogan, a shop's counter display, an institution's austere sign.</summary>
internal enum CultureBuilding { Home, Shop, Institutional }

/// <summary>
/// The made pieces a tradition is linked to (#11565), each an asset id as Asset Studio's catalog names it (a runtime file's
/// path under its category, without its extension: <c>models/places/cairn</c>), or empty while only its description exists:
/// the emblem and mural are images, the house altar, shop display and wayside marker meshes. The authoring check
/// (authoring/tools/cms/data.py) holds each to an asset of its kind.
/// </summary>
internal sealed record CultureArt(string Emblem, string Mural, string Altar, string Display, string Wayside)
{
    internal static readonly CultureArt None = new("", "", "", "", "");

    /// <summary>The catalog fields and what each must link: an image or a mesh.</summary>
    internal static readonly (string Field, bool Image)[] Fields =
        [("emblemArt", true), ("muralArt", true), ("altarArt", false), ("displayArt", false), ("waysideArt", false)];
}

/// <summary>
/// One tradition (#11565): its names, its look (the art fields describe pieces until they are made, and <see cref="Art"/> links
/// the made ones) and how it is placed.
/// </summary>
internal sealed record CultureTradition(
    string Id, string Name, CultureScope Scope, string Kind, string Shading, string Status, string Summary, string[] Names,
    string Emblem, string[] Colours, string[] Motifs, string Altar, string Display, string Wayside, string Mural, string[] Slogans,
    double UrbanWeight, double RuralWeight, double Grouping, bool Austere)
{
    internal CultureArt Art { get; init; } = CultureArt.None;

    /// <summary>Optional geography/climate affinity tags (#11726), empty when the tradition fits any landscape.</summary>
    internal string[] Affinities { get; init; } = [];

    /// <summary>Bitmask form of <see cref="Affinities"/> for fast matching against a valley's <see cref="ValleyGeography"/>.</summary>
    internal ValleyGeography AffinityMask { get; init; } = ValleyGeography.None;
}

/// <summary>
/// The culture catalog (#11565, <c>content/game/culture/catalog.json</c>) and the rules that place it, as den-wiki
/// wandering-years/religion-and-customs settles them: religion and folkways are background texture, shown by a building's
/// house altar, mural, slogan, shop display or wayside marker. Every draw is a function of keys, so a town shows the same
/// traditions on every visit and no draw consumes another's.
/// <list type="bullet">
/// <item>Regions are valleys: a settlement's valley is the reach where its water, followed downstream, first meets a trunk
/// river (<see cref="TrunkCatchmentKm2"/>), or its own reach if it stands on one; a settlement with no reach takes a square of
/// the map. Each valley is given <see cref="VarietiesPerValley"/> regional traditions, weighted by their rural weight.</item>
/// <item>A slot draws a Lee-wide tradition with its settlement kind's share (<see cref="LeeWideShare"/>): ports and river
/// towns mostly, villages and hamlets seldom but steadily, so the country is never uniform. A shop in the country draws
/// Lee-wide half as often (<see cref="CountryShopLeeWideFactor"/>): its counter carries the valley's fetishes.</item>
/// <item>A Lee-wide draw keeps to its town block's own tradition as often as that tradition's grouping says, so ports have
/// neighbourhoods; otherwise it is weighted by the tradition's urban weight in a town and rural weight in the country.</item>
/// <item>A regional draw takes the valley's first tradition <see cref="MainVarietyShare"/> of the time, else its second.</item>
/// <item>An institutional building (a signal house, a Reckoning House office) shows only austere Lee-wide traditions.</item>
/// </list>
/// <see cref="Read"/> is also the authoring CMS's check of an edited catalog.
/// </summary>
internal sealed class TownCulture
{
    internal static readonly string[] Kinds = ["devotional", "spiritualist", "lodge", "folk", "institutional"];
    internal static readonly string[] Shadings = ["english", "french", "spanish", "mixed"];
    internal static readonly string[] Statuses = ["draft", "icon-ready", "meshed", "placed"];
    internal static readonly string[] Affinities = ValleyRegion.GeographyTags;

    /// <summary>How many regional traditions a valley is given.</summary>
    internal const int VarietiesPerValley = 2;

    /// <summary>The catchment at which a river is a trunk: a valley runs down to where it meets one.</summary>
    internal const double TrunkCatchmentKm2 = ValleyRegion.TrunkCatchmentKm2;

    /// <summary>The square of the map a settlement with no reach takes for its valley.</summary>
    internal const double NoReachCellMetres = ValleyRegion.NoReachCellMetres;

    /// <summary>How often a regional draw takes the valley's first tradition rather than its second.</summary>
    internal const double MainVarietyShare = 2.0 / 3.0;

    /// <summary>How much less often a shop in the country (not a port, town or the hold) draws Lee-wide than a home there.</summary>
    internal const double CountryShopLeeWideFactor = 0.5;

    // Multiplier bonus for regional traditions whose geography/climate affinity tags match the valley (#11726).
    private const double AffinityMatchBoost = 2.0;

    // Optional soft affinity when a household's geographic shading aligns with or differs from a tradition's cultural register.
    // Never a hard lock: under the banquet approach any household may still draw any tradition (#11726).
    private const double ShadingAffinityMatch = 1.35;
    private const double ShadingAffinityCross = 0.85;

    private const double PortLeeWide = 0.85, TownLeeWide = 0.7, HoldLeeWide = 0.6, TradingPostLeeWide = 0.35, VillageLeeWide = 0.25,
        HamletLeeWide = 0.15, FarmsteadLeeWide = 0.15;

    private const string IdCharacters = "abcdefghijklmnopqrstuvwxyz0123456789-";
    private const string AssetIdCharacters = "abcdefghijklmnopqrstuvwxyz0123456789-_./";
    private const ulong FnvOffsetBasis = 14695981039346656037UL, FnvPrime = 1099511628211UL;

    private TownCulture(IReadOnlyList<CultureTradition> all)
    {
        All = all;
        LeeWide = [.. all.Where(t => t.Scope == CultureScope.LeeWide)];
        Regional = [.. all.Where(t => t.Scope == CultureScope.Regional)];
        Austere = [.. LeeWide.Where(t => t.Austere)];
    }

    internal IReadOnlyList<CultureTradition> All { get; }

    internal IReadOnlyList<CultureTradition> LeeWide { get; }

    internal IReadOnlyList<CultureTradition> Regional { get; }

    internal IReadOnlyList<CultureTradition> Austere { get; }

    /// <summary>The share of a settlement kind's slots that draw a Lee-wide tradition.</summary>
    internal static double LeeWideShare(SettlementKind kind) => kind switch
    {
        SettlementKind.Port => PortLeeWide,
        SettlementKind.Town => TownLeeWide,
        SettlementKind.Hold => HoldLeeWide,
        SettlementKind.TradingPost => TradingPostLeeWide,
        SettlementKind.Village => VillageLeeWide,
        SettlementKind.Hamlet => HamletLeeWide,
        _ => FarmsteadLeeWide,
    };

    /// <summary>Whether a kind is a town for culture's weights: ports, river towns and the hold.</summary>
    internal static bool Urban(SettlementKind kind) => kind is SettlementKind.Port or SettlementKind.Town or SettlementKind.Hold;

    /// <summary>
    /// Whether a town building slot represents a Lee-wide institutional office (Reckoning House, quay signal house,
    /// harbour office, or civic office container) that carries an austere Lee-wide signifier (#11727).
    /// </summary>
    internal static bool IsInstitutional(BlockBuilding building) =>
        string.Equals(building.Type, "office", StringComparison.Ordinal)
        || building.Slot is "reckoning-house" or "signal-house" or "harbour-office";

    /// <summary>
    /// Classifies a building slot for cultural tradition resolution (#11727): institutional offices draw austere
    /// Lee-wide traditions, shops/services draw as shops, and domestic buildings draw as homes.
    /// </summary>
    internal static CultureBuilding Classify(BlockBuilding building)
    {
        if (IsInstitutional(building)) return CultureBuilding.Institutional;
        if (building.Service is not null || building.Type is "shop" or "stall") return CultureBuilding.Shop;
        return CultureBuilding.Home;
    }

    /// <summary>
    /// A settlement's valley: the reach where its water first meets a trunk, followed down from <paramref name="reach"/>, named
    /// by that reach's key; a settlement with no reach (below 0) takes its square of the map.
    /// </summary>
    internal static string Valley(int reach, Func<int, int> downstream, Func<int, double> catchmentKm2, Func<int, string> key, int reachCount,
        double x, double z) =>
        ValleyRegion.Key(reach, downstream, catchmentKm2, key, reachCount, x, z);

    /// <summary>
    /// The regional traditions a valley is given, first the main one: distinct, drawn from its key weighted by rural weight
    /// and geography/climate affinity (#11726). Falls back to rural weight only if fewer than <see cref="VarietiesPerValley"/>
    /// traditions match <paramref name="geography"/>.
    /// </summary>
    internal CultureTradition[] VarietiesOf(string valley, ValleyGeography geography = ValleyGeography.None)
    {
        List<CultureTradition> left = [.. Regional];
        List<CultureTradition> given = [];
        for (int k = 0; k < VarietiesPerValley && left.Count > 0; k++)
        {
            Func<CultureTradition, double> weight = left.Any(t => AffinityWeight(t, geography) > 0)
                ? t => AffinityWeight(t, geography)
                : t => t.RuralWeight;
            CultureTradition picked = Weighted(left, weight, Unit($"{valley}|variety|{k}"));
            given.Add(picked);
            left.Remove(picked);
        }

        return [.. given];
    }

    /// <summary>
    /// The tradition one slot shows: a settlement of <paramref name="kind"/> in <paramref name="valley"/>, in the town block
    /// <paramref name="block"/>, the slot keyed by <paramref name="slot"/> (unique within the world, such as a building's key
    /// and its slot's name). Optional <paramref name="geography"/> filters regional folkways to fit the valley's landscape,
    /// and optional <paramref name="householdShading"/> applies a gentle non-binding banquet-approach affinity (#11726).
    /// </summary>
    internal CultureTradition Draw(
        SettlementKind kind,
        string valley,
        string block,
        string slot,
        CultureBuilding building,
        ValleyGeography geography = ValleyGeography.None,
        string? householdShading = null)
    {
        bool urban = Urban(kind);
        double Weight(CultureTradition t) => urban ? t.UrbanWeight : t.RuralWeight;
        if (building == CultureBuilding.Institutional && Austere.Count > 0) return Weighted(Austere, Weight, Unit($"{slot}|austere"));

        double share = LeeWideShare(kind) * (building == CultureBuilding.Shop && !urban ? CountryShopLeeWideFactor : 1);
        CultureTradition[] varieties = VarietiesOf(valley, geography);
        if (Unit($"{slot}|tier") < share || varieties.Length == 0)
        {
            CultureTradition[] common = [.. LeeWide.Where(t => !t.Austere)];
            if (common.Length == 0) common = [.. LeeWide];
            CultureTradition neighbourhood = Weighted(common, Weight, Unit($"{block}|neighbourhood"));
            return Unit($"{slot}|grouped") < neighbourhood.Grouping
                ? neighbourhood
                : Weighted(common, t => Weight(t) * ShadingAffinity(t, householdShading), Unit($"{slot}|lee-wide"));
        }

        if (varieties.Length == 1) return varieties[0];
        double firstWeight = MainVarietyShare * ShadingAffinity(varieties[0], householdShading);
        double secondWeight = (1.0 - MainVarietyShare) * ShadingAffinity(varieties[1], householdShading);
        double threshold = firstWeight / (firstWeight + secondWeight);
        return Unit($"{slot}|variety") < threshold ? varieties[0] : varieties[1];
    }

    private static double AffinityWeight(CultureTradition tradition, ValleyGeography geography)
    {
        if (geography == ValleyGeography.None || tradition.AffinityMask == ValleyGeography.None)
            return tradition.RuralWeight;
        int matched = ValleyRegion.CountTags(tradition.AffinityMask & geography);
        if (matched == 0) return 0;
        int declared = ValleyRegion.CountTags(tradition.AffinityMask);
        return tradition.RuralWeight * (1.0 + (AffinityMatchBoost * matched / declared));
    }

    private static double ShadingAffinity(CultureTradition tradition, string? householdShading)
    {
        if (string.IsNullOrEmpty(householdShading) || tradition.Shading == "mixed") return 1.0;
        return string.Equals(tradition.Shading, householdShading, StringComparison.Ordinal)
            ? ShadingAffinityMatch
            : ShadingAffinityCross;
    }

    private static CultureTradition Weighted(IReadOnlyList<CultureTradition> from, Func<CultureTradition, double> weight, double unit)
    {
        double total = from.Sum(weight);
        if (total <= 0) return from[(int)(unit * from.Count) % from.Count];
        double at = unit * total;
        foreach (CultureTradition t in from)
        {
            at -= weight(t);
            if (at < 0) return t;
        }

        return from[^1];
    }

    /// <summary>A key's draw in [0, 1): FNV-1a, then a SplitMix64 finish so neighbouring keys draw apart.</summary>
    internal static double Unit(string key)
    {
        ulong hash = FnvOffsetBasis;
        foreach (char c in key) hash = (hash ^ c) * FnvPrime;
        hash = (hash ^ (hash >> 30)) * 0xBF58476D1CE4E5B9UL;
        hash = (hash ^ (hash >> 27)) * 0x94D049BB133111EBUL;
        hash ^= hash >> 31;
        return (hash >> 11) * (1.0 / (1UL << 53));
    }

    /// <summary>
    /// Reads the catalog, refusing what could not be placed: an unknown scope, kind, shading or status; a tradition without a
    /// name, summary or slogan; a weight below 0 or grouping outside 0 to 1; an austere regional tradition; or a catalog with no
    /// austere Lee-wide tradition or fewer regional ones than a valley is given.
    /// </summary>
    internal static TownCulture Read(string json)
    {
        using JsonDocument document = JsonDocument.Parse(json);
        List<CultureTradition> read = [];
        foreach (JsonProperty entry in document.RootElement.GetProperty("traditions").EnumerateObject())
        {
            string id = entry.Name;
            if (id.Length == 0 || id.Any(c => !IdCharacters.Contains(c)))
                throw new InvalidDataException($"'{id}' is no tradition id: lower-case letters, digits and hyphens.");
            JsonElement value = entry.Value;
            string Text(string field)
            {
                string text = value.TryGetProperty(field, out JsonElement e) && e.ValueKind == JsonValueKind.String ? e.GetString()! : "";
                if (text.Trim().Length == 0) throw new InvalidDataException($"{id} has no {field}.");
                return text;
            }

            string Optional(string field) => value.TryGetProperty(field, out JsonElement e) && e.ValueKind == JsonValueKind.String ? e.GetString()! : "";
            string[] Texts(string field, bool required)
            {
                if (!value.TryGetProperty(field, out JsonElement e))
                {
                    if (required) throw new InvalidDataException($"{id} needs at least one of {field}.");
                    return [];
                }

                if (e.ValueKind != JsonValueKind.Array)
                    throw new InvalidDataException($"{id}'s {field} must be a JSON array of strings.");

                List<string> texts = [];
                foreach (JsonElement item in e.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.String)
                        throw new InvalidDataException($"{id}'s {field} entries must be strings.");
                    string text = item.GetString()!;
                    if (text.Trim().Length == 0)
                        throw new InvalidDataException($"{id} has a blank entry in {field}.");
                    texts.Add(text);
                }

                if (required && texts.Count == 0)
                    throw new InvalidDataException($"{id} needs at least one of {field}.");
                return [.. texts];
            }

            double Number(string field, double maximum)
            {
                double number = value.TryGetProperty(field, out JsonElement e) && e.ValueKind == JsonValueKind.Number ? e.GetDouble()
                    : throw new InvalidDataException($"{id} has no {field}.");
                if (number < 0 || number > maximum) throw new InvalidDataException($"{id}'s {field} is {number}: it runs from 0 to {maximum}.");
                return number;
            }

            string OneOf(string field, string[] allowed)
            {
                string text = Text(field);
                return allowed.Contains(text) ? text : throw new InvalidDataException($"{id}'s {field} is '{text}': one of {string.Join(", ", allowed)}.");
            }

            // A linked piece is an asset id: lower-case path segments under a catalog category, never climbing out of it.
            string Asset(string field)
            {
                string asset = Optional(field).Trim();
                if (asset.Length == 0) return "";
                if (asset.Any(c => !AssetIdCharacters.Contains(c)) || !asset.Contains('/') || asset.StartsWith('/') || asset.EndsWith('/')
                    || asset.Split('/').Any(segment => segment is "" or "." or ".."))
                    throw new InvalidDataException($"{id}'s {field} is '{asset}': an asset id as Asset Studio names it (models/places/cairn).");
                return asset;
            }

            CultureScope scope = OneOf("scope", ["lee-wide", "regional"]) == "lee-wide" ? CultureScope.LeeWide : CultureScope.Regional;
            bool austere = value.TryGetProperty("austere", out JsonElement a) && a.ValueKind == JsonValueKind.True;
            if (austere && scope == CultureScope.Regional) throw new InvalidDataException($"{id} is regional: only a Lee-wide tradition is austere.");
            string[] affinities = Texts("affinities", false);
            HashSet<string> seenAffinities = new(StringComparer.Ordinal);
            foreach (string tag in affinities)
            {
                if (!ValleyRegion.TryParseTag(tag, out _))
                    throw new InvalidDataException($"{id}'s affinities has unknown tag '{tag}': one of {string.Join(", ", Affinities)}.");
                if (!seenAffinities.Add(tag))
                    throw new InvalidDataException($"{id}'s affinities lists '{tag}' more than once.");
            }

            read.Add(new CultureTradition(id, Text("name"), scope, OneOf("kind", Kinds),
                Optional("shading") is { Length: > 0 } ? OneOf("shading", Shadings) : "mixed", OneOf("status", Statuses), Text("summary"),
                Texts("names", false), Optional("emblem"), Texts("colours", false), Texts("motifs", false), Optional("altar"), Optional("display"),
                Optional("wayside"), Optional("mural"), Texts("slogans", true), Number("urbanWeight", double.MaxValue),
                Number("ruralWeight", double.MaxValue), Number("grouping", 1), austere)
            {
                Art = new CultureArt(Asset("emblemArt"), Asset("muralArt"), Asset("altarArt"), Asset("displayArt"), Asset("waysideArt")),
                Affinities = affinities,
                AffinityMask = ValleyRegion.ParseTags(affinities),
            });
        }

        TownCulture culture = new(read);
        if (culture.Austere.Count == 0)
            throw new InvalidDataException("No Lee-wide tradition is austere: an institutional building (a signal house) would have nothing to show.");
        if (culture.Regional.Count < VarietiesPerValley)
            throw new InvalidDataException($"A valley is given {VarietiesPerValley} regional traditions; the catalog has {culture.Regional.Count}.");
        return culture;
    }
}
