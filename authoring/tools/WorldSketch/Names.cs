using System.Text.Json;

namespace WorldSketch;

/// <summary>
/// What the maps and stats call every feature (#11520), from a names file beside the design (the design's <c>Names</c>, or
/// <c>--names</c>), so naming a feature never means editing its geometry. Each label is keyed by its kind and the design's own
/// name for the feature (<c>land:The old country</c>, <c>site:The port</c>), which stays the feature's id; the free labels -
/// seas, island groups, the peninsula and the seeded continents' pool - are keyed by kind and an id of their own. A feature
/// without a label keeps its design name. Plain JSON, no comments, so Studio's data editor can save it byte for byte.
/// </summary>
internal sealed class GlobeNames
{
    /// <summary>The kinds a key may start with: a design feature's, or a free label's.</summary>
    internal static readonly string[] FeatureKinds = ["land", "site", "belt", "peak", "area", "blackout", "ward", "crossing"];

    internal static readonly string[] FreeKinds = ["sea", "group", "peninsula", "random"];

    /// <summary>One label: its map name and everyday name, and for a free label where it stands, its members or its pool.</summary>
    internal sealed record Label(string Kind, string Id, string Name, string? Everyday, bool Shown, double[]? At, IReadOnlyList<string> Members,
        IReadOnlyList<string> Pool);

    private readonly Dictionary<string, Label> labels;

    private GlobeNames(Dictionary<string, Label> labels, string? source)
    {
        this.labels = labels;
        Source = source;
    }

    internal static GlobeNames None { get; } = new([], null);

    /// <summary>The file the names came from, or null.</summary>
    internal string? Source { get; }

    internal IEnumerable<Label> All => labels.Values;

    internal static GlobeNames Load(string path) => Read(File.ReadAllText(path), path);

    /// <summary>Reads a names file, refusing a key of no known kind, a label without a name, or a free label it could not place.</summary>
    internal static GlobeNames Read(string json, string? source = null)
    {
        using JsonDocument document = JsonDocument.Parse(json);
        Dictionary<string, Label> read = [];
        foreach (JsonProperty entry in document.RootElement.GetProperty("labels").EnumerateObject())
        {
            int colon = entry.Name.IndexOf(':', StringComparison.Ordinal);
            string kind = colon < 0 ? entry.Name : entry.Name[..colon], id = colon < 0 ? "" : entry.Name[(colon + 1)..];
            if (!FeatureKinds.Contains(kind) && !FreeKinds.Contains(kind))
                throw new InvalidDataException($"'{entry.Name}' starts with no kind of label ({string.Join(", ", FeatureKinds.Concat(FreeKinds))}).");
            JsonElement value = entry.Value;
            string name = value.TryGetProperty("name", out JsonElement n) ? n.GetString() ?? "" : "";
            double[]? at = value.TryGetProperty("at", out JsonElement a) ? [.. a.EnumerateArray().Select(p => p.GetDouble())] : null;
            string[] members = value.TryGetProperty("members", out JsonElement m) ? [.. m.EnumerateArray().Select(p => p.GetString() ?? "")] : [];
            string[] pool = value.TryGetProperty("names", out JsonElement p) ? [.. p.EnumerateArray().Select(q => q.GetString() ?? "")] : [];
            Label label = new(kind, id, name, value.TryGetProperty("everyday", out JsonElement e) ? e.GetString() : null,
                !value.TryGetProperty("label", out JsonElement shown) || shown.GetBoolean(), at, members, pool);
            if (kind == "random")
            {
                if (pool.Length == 0 || pool.Any(q => q.Trim().Length == 0)) throw new InvalidDataException($"'{entry.Name}' needs a pool of names (names).");
            }
            else if (name.Trim().Length == 0)
            {
                throw new InvalidDataException($"'{entry.Name}' has no name.");
            }

            if (at is not null && (at.Length != 2 || Math.Abs(at[0]) > 90 || Math.Abs(at[1]) > 180))
                throw new InvalidDataException($"'{entry.Name}' stands at [latitude, longitude] in degrees; [{string.Join(", ", at)}] is not one.");
            if (kind == "sea" && at is null) throw new InvalidDataException($"'{entry.Name}' is a sea's label: say where it stands (at).");
            if (kind == "group" && members.Length == 0) throw new InvalidDataException($"'{entry.Name}' is a group of no land: list its members.");
            read[entry.Name] = label;
        }

        return new GlobeNames(read, source);
    }

    /// <summary>A design feature's name on the maps: its label's, else its design name.</summary>
    internal string Of(string kind, string id) => labels.TryGetValue($"{kind}:{id}", out Label? label) ? label.Name : id;

    /// <summary>A design feature's label, if it has one.</summary>
    internal Label? LabelOf(string kind, string id) => labels.GetValueOrDefault($"{kind}:{id}");

    /// <summary>"Map name (everyday name)", or the map name alone, for the stats.</summary>
    internal string Spoken(string kind, string id) =>
        LabelOf(kind, id) is { Everyday: { Length: > 0 } everyday } label ? $"{label.Name} (\"{everyday}\")" : Of(kind, id);

    /// <summary>The peninsula's name on the world map.</summary>
    internal string Peninsula => labels.Values.FirstOrDefault(label => label.Kind == "peninsula")?.Name ?? "The peninsula";

    internal IEnumerable<Label> Seas => labels.Values.Where(label => label.Kind == "sea" && label.Shown);

    internal IEnumerable<Label> Groups => labels.Values.Where(label => label.Kind == "group");

    /// <summary>The group a land belongs to, if any.</summary>
    internal Label? GroupOf(string land) => Groups.FirstOrDefault(group => group.Members.Contains(land));

    /// <summary>The n-th seeded continent's name (1-based): from the pool while it lasts, else "Seeded continent n".</summary>
    internal string Seeded(int n)
    {
        IReadOnlyList<string> pool = labels.Values.FirstOrDefault(label => label.Kind == "random")?.Pool ?? [];
        return n - 1 < pool.Count ? pool[n - 1] : $"Seeded continent {n}";
    }

    /// <summary>Labels naming a design feature, or a group member, the layout does not have: a renamed or removed feature.</summary>
    internal IEnumerable<string> Unmatched(WorldLayout layout, WorldDesign design)
    {
        HashSet<string> known =
        [
            .. layout.Land.Select(land => "land:" + land.Name), .. layout.Sites.Select(site => "site:" + site.Name),
            .. layout.Belts.Select(belt => "belt:" + belt.Name), .. layout.Peaks.Select(peak => "peak:" + peak.Name),
            .. layout.Areas.Select(area => "area:" + area.Name), .. layout.Blackouts.Select(band => "blackout:" + band.Name),
            .. layout.Wards.Select(ward => "ward:" + ward.Name), .. design.Crossings.Select(crossing => "crossing:" + crossing.Name),
        ];
        foreach ((string key, Label label) in labels)
        {
            if (FeatureKinds.Contains(label.Kind) && !known.Contains(key)) yield return key;
            foreach (string member in label.Members.Where(member => !known.Contains("land:" + member))) yield return $"{key} member {member}";
        }
    }
}
