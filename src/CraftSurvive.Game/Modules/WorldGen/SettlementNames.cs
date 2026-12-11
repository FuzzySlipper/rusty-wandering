using System.Text.Json;

namespace CraftSurvive.Game.Modules.WorldGen;

/// <summary>
/// The settlement names (#11519): the capital's and each kind's list, from <c>content/game/settlements/names.json</c>, which
/// ships inside the generator as the flora catalog does, because a place's name is its key and its key draws its town plan,
/// farmland and seat. Names follow the wiki's settled naming rules (wandering-years/naming-and-culture): one English frontier
/// voice shaded French and Spanish. <see cref="Read"/> is also the authoring CMS's check of an edited file.
/// </summary>
internal sealed class SettlementNames
{
    private const string ResourceName = "WorldGen.Settlements.names.json";

    /// <summary>The step a world takes through a list (<see cref="Settlements.Pick"/>): no list's length may be a multiple of it.</summary>
    internal const int Step = 7;

    /// <summary>The kinds that draw names; farmsteads and the hold are named otherwise.</summary>
    internal static readonly SettlementKind[] Named =
        [SettlementKind.Port, SettlementKind.Town, SettlementKind.Village, SettlementKind.Hamlet, SettlementKind.TradingPost];

    private static readonly Lazy<SettlementNames> SharedNames = new(() =>
    {
        using Stream stream = typeof(SettlementNames).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException($"The settlement names ({ResourceName}) are not embedded.");
        return Read(new StreamReader(stream).ReadToEnd());
    });

    private readonly IReadOnlyDictionary<SettlementKind, string[]> lists;

    private SettlementNames(string capital, IReadOnlyDictionary<SettlementKind, string[]> lists)
    {
        Capital = capital;
        this.lists = lists;
        ulong hash = FnvOffsetBasis;
        foreach (char c in string.Join('\n', Named.SelectMany(kind => lists[kind].Select(name => $"{kind}={name}")).Prepend($"capital={capital}")))
            hash = (hash ^ c) * FnvPrime;
        Fingerprint = hash;
    }

    private const ulong FnvOffsetBasis = 14695981039346656037UL, FnvPrime = 1099511628211UL;

    /// <summary>
    /// A hash of the names, for the generation fingerprint: a place's name is its key, which draws its town, farmland and seat,
    /// so changed names are a changed world (its goldens move with the generator version).
    /// </summary>
    internal ulong Fingerprint { get; }

    /// <summary>The names the generator ships with.</summary>
    internal static SettlementNames Shared => SharedNames.Value;

    /// <summary>The capital's name: the start port's.</summary>
    internal string Capital { get; }

    /// <summary>A kind's list, in file order.</summary>
    internal string[] Of(SettlementKind kind) =>
        lists.TryGetValue(kind, out string[]? names) ? names : throw new KeyNotFoundException($"No settlement names for {kind}.");

    /// <summary>Reads the names, refusing a file the recipe could not draw from: a missing or empty list, a length the step divides, or a name used twice.</summary>
    internal static SettlementNames Read(string json)
    {
        using JsonDocument document = JsonDocument.Parse(json);
        JsonElement kinds = document.RootElement.GetProperty("kinds");
        string capital = kinds.GetProperty(nameof(SettlementKind.Port)).GetProperty("capital").GetString() ?? "";
        if (capital.Trim().Length == 0) throw new InvalidDataException("The capital has no name (kinds.Port.capital).");

        Dictionary<SettlementKind, string[]> lists = [];
        foreach (JsonProperty entry in kinds.EnumerateObject())
        {
            if (!Enum.TryParse(entry.Name, out SettlementKind kind) || !Named.Contains(kind))
                throw new InvalidDataException($"'{entry.Name}' is not a kind that draws names ({string.Join(", ", Named)}).");
            string[] names = [.. entry.Value.GetProperty("names").EnumerateArray().Select(name => name.GetString() ?? "")];
            if (names.Length == 0) throw new InvalidDataException($"{kind} has no names.");
            if (names.Length % Step == 0)
                throw new InvalidDataException($"{kind} has {names.Length} names, a multiple of {Step}: a world would draw the same name twice. Add or drop one.");
            if (names.FirstOrDefault(name => name.Trim().Length == 0 || name != name.Trim()) is string blank)
                throw new InvalidDataException($"{kind} has a blank or padded name ('{blank}').");
            lists[kind] = names;
        }

        foreach (SettlementKind kind in Named.Where(kind => !lists.ContainsKey(kind)))
            throw new InvalidDataException($"No names for {kind}.");
        string[] twice = [.. lists.Values.SelectMany(names => names).Prepend(capital).GroupBy(name => name, StringComparer.Ordinal)
            .Where(group => group.Count() > 1).Select(group => group.Key)];
        if (twice.Length > 0)
            throw new InvalidDataException($"A name is a place's key, so each is used once; used more than once: {string.Join(", ", twice)}.");
        return new SettlementNames(capital, lists);
    }
}
