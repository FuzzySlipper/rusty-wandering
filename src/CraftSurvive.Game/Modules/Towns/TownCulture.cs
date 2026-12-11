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

    /// <summary>How many regional traditions a valley is given.</summary>
    internal const int VarietiesPerValley = 2;

    /// <summary>The catchment at which a river is a trunk: a valley runs down to where it meets one.</summary>
    internal const double TrunkCatchmentKm2 = 4_000;

    /// <summary>The square of the map a settlement with no reach takes for its valley.</summary>
    internal const double NoReachCellMetres = 32_000;

    /// <summary>How often a regional draw takes the valley's first tradition rather than its second.</summary>
    internal const double MainVarietyShare = 2.0 / 3.0;

    /// <summary>How much less often a shop in the country (not a port, town or the hold) draws Lee-wide than a home there.</summary>
    internal const double CountryShopLeeWideFactor = 0.5;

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
    /// A settlement's valley: the reach where its water first meets a trunk, followed down from <paramref name="reach"/>, named
    /// by that reach's key; a settlement with no reach (below 0) takes its square of the map.
    /// </summary>
    internal static string Valley(int reach, Func<int, int> downstream, Func<int, double> catchmentKm2, Func<int, string> key, int reachCount,
        double x, double z)
    {
        if (reach < 0 || reach >= reachCount)
            return FormattableString.Invariant($"cell:{Math.Floor(x / NoReachCellMetres)}:{Math.Floor(z / NoReachCellMetres)}");
        int at = reach;
        for (int guard = 0; guard < reachCount; guard++)
        {
            int next = downstream(at);
            if (next < 0 || next >= reachCount || catchmentKm2(next) >= TrunkCatchmentKm2) break;
            at = next;
        }

        return key(at);
    }

    /// <summary>The regional traditions a valley is given, first the main one: distinct, drawn by rural weight from its key.</summary>
    internal CultureTradition[] VarietiesOf(string valley)
    {
        List<CultureTradition> left = [.. Regional];
        List<CultureTradition> given = [];
        for (int k = 0; k < VarietiesPerValley && left.Count > 0; k++)
        {
            CultureTradition picked = Weighted(left, t => t.RuralWeight, Unit($"{valley}|variety|{k}"));
            given.Add(picked);
            left.Remove(picked);
        }

        return [.. given];
    }

    /// <summary>
    /// The tradition one slot shows: a settlement of <paramref name="kind"/> in <paramref name="valley"/>, in the town block
    /// <paramref name="block"/>, the slot keyed by <paramref name="slot"/> (unique within the world, such as a building's key
    /// and its slot's name).
    /// </summary>
    internal CultureTradition Draw(SettlementKind kind, string valley, string block, string slot, CultureBuilding building)
    {
        bool urban = Urban(kind);
        double Weight(CultureTradition t) => urban ? t.UrbanWeight : t.RuralWeight;
        if (building == CultureBuilding.Institutional && Austere.Count > 0) return Weighted(Austere, Weight, Unit($"{slot}|austere"));

        double share = LeeWideShare(kind) * (building == CultureBuilding.Shop && !urban ? CountryShopLeeWideFactor : 1);
        CultureTradition[] varieties = VarietiesOf(valley);
        if (Unit($"{slot}|tier") < share || varieties.Length == 0)
        {
            CultureTradition[] common = [.. LeeWide.Where(t => !t.Austere)];
            if (common.Length == 0) common = [.. LeeWide];
            CultureTradition neighbourhood = Weighted(common, Weight, Unit($"{block}|neighbourhood"));
            return Unit($"{slot}|grouped") < neighbourhood.Grouping ? neighbourhood : Weighted(common, Weight, Unit($"{slot}|lee-wide"));
        }

        return varieties.Length == 1 || Unit($"{slot}|variety") < MainVarietyShare ? varieties[0] : varieties[1];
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
                string[] texts = value.TryGetProperty(field, out JsonElement e) && e.ValueKind == JsonValueKind.Array
                    ? [.. e.EnumerateArray().Select(item => item.GetString() ?? "")]
                    : [];
                if (texts.Any(text => text.Trim().Length == 0)) throw new InvalidDataException($"{id} has a blank entry in {field}.");
                if (required && texts.Length == 0) throw new InvalidDataException($"{id} needs at least one of {field}.");
                return texts;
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
            read.Add(new CultureTradition(id, Text("name"), scope, OneOf("kind", Kinds),
                Optional("shading") is { Length: > 0 } ? OneOf("shading", Shadings) : "mixed", OneOf("status", Statuses), Text("summary"),
                Texts("names", false), Optional("emblem"), Texts("colours", false), Texts("motifs", false), Optional("altar"), Optional("display"),
                Optional("wayside"), Optional("mural"), Texts("slogans", true), Number("urbanWeight", double.MaxValue),
                Number("ruralWeight", double.MaxValue), Number("grouping", 1), austere)
            {
                Art = new CultureArt(Asset("emblemArt"), Asset("muralArt"), Asset("altarArt"), Asset("displayArt"), Asset("waysideArt")),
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
