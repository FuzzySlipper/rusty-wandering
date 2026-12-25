using System.Globalization;
using System.Text.Json;

namespace CraftSurvive.Game.Modules.WorldGen;

/// <summary>
/// The settlement names (#11519, #11726): the capital's and each kind's shading-partitioned pools (<c>english</c>,
/// <c>french</c>, <c>spanish</c>) plus optional Keld-anchored names (<c>keld</c>), from
/// <c>content/game/settlements/names.json</c>. Ships inside the generator as the flora catalog does, because a place's
/// name is its key and its key draws its town plan, farmland and seat. Names follow the wiki's settled naming rules
/// (wandering-years/naming-and-culture): one English frontier voice shaded French and Spanish, aligned with valley shading
/// and anchored along the Keld. <see cref="Read"/> is also the authoring CMS's check of an edited file.
/// </summary>
internal sealed class SettlementNames
{
    private const string ResourceName = "WorldGen.Settlements.names.json";

    /// <summary>Preferred coprime walk steps through a pool so seeded selection scatters without repeating.</summary>
    internal const int Step = 7;
    private static readonly int[] PreferredSteps = [7, 5, 3, 1];

    /// <summary>The kinds that draw names; farmsteads and the hold are named otherwise.</summary>
    internal static readonly SettlementKind[] Named =
        [SettlementKind.Port, SettlementKind.Town, SettlementKind.Village, SettlementKind.Hamlet, SettlementKind.TradingPost];

    /// <summary>Concrete cultural shading pools required for every named settlement kind.</summary>
    internal static readonly string[] Shadings = ValleyRegion.ConcreteShadings;

    private static readonly Lazy<SettlementNames> SharedNames = new(() =>
    {
        using Stream stream = typeof(SettlementNames).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException($"The settlement names ({ResourceName}) are not embedded.");
        return Read(new StreamReader(stream).ReadToEnd());
    });

    private readonly IReadOnlyDictionary<SettlementKind, KindPools> kinds;
    private readonly IReadOnlyDictionary<string, string> poolByName;

    private SettlementNames(string capital, IReadOnlyDictionary<SettlementKind, KindPools> kinds)
    {
        Capital = capital;
        this.kinds = kinds;

        Dictionary<string, string> lookup = new(StringComparer.Ordinal) { [capital] = "capital" };
        List<string> lines = [$"capital={capital}"];
        foreach (SettlementKind kind in Named)
        {
            KindPools pools = kinds[kind];
            foreach (string name in pools.KeldMouth)
            {
                lookup[name] = "keld";
                lines.Add($"{kind}:keldMouth={name}");
            }

            foreach (string name in pools.Keld)
            {
                lookup[name] = "keld";
                lines.Add($"{kind}:keld={name}");
            }

            foreach (string shading in Shadings)
            {
                foreach (string name in pools.ByShading[shading])
                {
                    lookup[name] = shading;
                    lines.Add($"{kind}:{shading}={name}");
                }
            }
        }

        poolByName = lookup;
        ulong hash = FnvOffsetBasis;
        foreach (char c in string.Join('\n', lines))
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

    /// <summary>All names for a kind across its Keld and shading pools, in canonical order.</summary>
    internal string[] Of(SettlementKind kind)
    {
        KindPools pools = PoolsOf(kind);
        return [.. pools.KeldMouth, .. pools.Keld, .. Shadings.SelectMany(shading => pools.ByShading[shading])];
    }

    /// <summary>A kind's names for one concrete shading (<c>english</c>, <c>french</c>, or <c>spanish</c>).</summary>
    internal string[] Of(SettlementKind kind, string shading)
    {
        KindPools pools = PoolsOf(kind);
        return pools.ByShading.TryGetValue(shading, out string[]? names)
            ? names
            : pools.ByShading["english"];
    }

    /// <summary>A kind's optional Keld-mouth / estuary names (empty when none are defined for that kind).</summary>
    internal string[] KeldMouthOf(SettlementKind kind) => PoolsOf(kind).KeldMouth;

    /// <summary>A kind's optional Keld-anchored names (empty when none are defined for that kind).</summary>
    internal string[] KeldOf(SettlementKind kind) => PoolsOf(kind).Keld;

    /// <summary>Returns which pool (<c>capital</c>, <c>keld</c>, <c>english</c>, <c>french</c>, <c>spanish</c>) owns <paramref name="name"/>, or null if unknown.</summary>
    internal string? PoolOf(string name) => poolByName.TryGetValue(name, out string? pool) ? pool : null;

    /// <summary>
    /// Chooses a deterministic unused name for <paramref name="kind"/> aligned with <paramref name="shading"/> (or from its
    /// <c>keldMouth</c> / <c>keld</c> pool when anchored on the Keld) and records it in <paramref name="used"/>.
    /// </summary>
    internal string Pick(SettlementKind kind, string shading, bool keldAnchored, ulong seed, HashSet<string> used, bool keldMouthAnchored = false)
    {
        string chosen = PreviewPick(kind, shading, keldAnchored, seed, used, keldMouthAnchored);
        used.Add(chosen);
        return chosen;
    }

    /// <summary>
    /// Like <see cref="Pick"/>, without mutating <paramref name="used"/>—for callers that test seatability before committing.
    /// </summary>
    internal string PreviewPick(SettlementKind kind, string shading, bool keldAnchored, ulong seed, IReadOnlySet<string> used, bool keldMouthAnchored = false)
    {
        KindPools pools = PoolsOf(kind);

        // Keld-mouth / estuary sites claim Keld-mouth names (such as Keldmouth) unconditionally so the Keld estuary always carries its name.
        if (keldMouthAnchored && pools.KeldMouth.Length > 0)
        {
            foreach (string mouthName in pools.KeldMouth)
                if (!used.Contains(mouthName)) return mouthName;
        }

        // Keld-anchored sites claim Keld-derived names first (always for the first Keld name of this kind, and for
        // subsequent Keld names when the valley's primary shading is English so French/Spanish valleys still keep their voice).
        if (keldAnchored && pools.Keld.Length > 0)
        {
            bool anyKeldUsed = pools.Keld.Any(used.Contains);
            if (!anyKeldUsed || string.Equals(shading, "english", StringComparison.Ordinal))
            {
                foreach (string keldName in pools.Keld)
                    if (!used.Contains(keldName)) return keldName;
            }
        }

        string primary = pools.ByShading.ContainsKey(shading) ? shading : "english";
        if (TryPickFrom(pools.ByShading[primary], kind, primary, seed, used) is string matched)
            return matched;

        // If the primary shading pool is exhausted on an extreme seed, fall back cleanly across the remaining shading pools.
        foreach (string fallback in Shadings)
        {
            if (string.Equals(fallback, primary, StringComparison.Ordinal)) continue;
            if (TryPickFrom(pools.ByShading[fallback], kind, fallback, seed, used) is string alt)
                return alt;
        }

        // Last-resort numbered suffix if every name of the kind is already placed.
        string[] basePool = pools.ByShading[primary];
        int offset = SeededOffset(basePool.Length, seed, kind, primary);
        int step = CoprimeStep(basePool.Length);
        for (int suffix = 2; ; suffix++)
        {
            for (int k = 0; k < basePool.Length; k++)
            {
                string numbered = string.Create(CultureInfo.InvariantCulture, $"{basePool[(offset + (k * step)) % basePool.Length]} {suffix}");
                if (!used.Contains(numbered)) return numbered;
            }
        }
    }

    private static string? TryPickFrom(string[] pool, SettlementKind kind, string shading, ulong seed, IReadOnlySet<string> used)
    {
        if (pool.Length == 0) return null;
        int offset = SeededOffset(pool.Length, seed, kind, shading);
        int step = CoprimeStep(pool.Length);
        for (int k = 0; k < pool.Length; k++)
        {
            string candidate = pool[(offset + (k * step)) % pool.Length];
            if (!used.Contains(candidate)) return candidate;
        }

        return null;
    }

    private static int SeededOffset(int length, ulong seed, SettlementKind kind, string shading)
    {
        int shadingCode = Array.IndexOf(Shadings, shading) + 1;
        return Math.Clamp((int)(MapNoise.Unit(seed, (int)kind + 1, shadingCode) * length), 0, length - 1);
    }

    private static int CoprimeStep(int length)
    {
        foreach (int step in PreferredSteps)
            if (Gcd(step, length) == 1) return step;
        return 1;
    }

    private static int Gcd(int a, int b)
    {
        while (b != 0) (a, b) = (b, a % b);
        return a;
    }

    private KindPools PoolsOf(SettlementKind kind) =>
        kinds.TryGetValue(kind, out KindPools? pools) ? pools : throw new KeyNotFoundException($"No settlement names for {kind}.");

    /// <summary>
    /// Reads the names, refusing a file the recipe could not draw from: a missing kind or shading pool, an empty shading
    /// pool, a blank/padded name, or any name used more than once across the file.
    /// </summary>
    internal static SettlementNames Read(string json)
    {
        using JsonDocument document = JsonDocument.Parse(json);
        JsonElement kindsEl = document.RootElement.GetProperty("kinds");
        if (!kindsEl.TryGetProperty(nameof(SettlementKind.Port), out JsonElement portEl))
            throw new InvalidDataException("No names for Port.");
        string capital = portEl.TryGetProperty("capital", out JsonElement capEl) && capEl.ValueKind == JsonValueKind.String
            ? capEl.GetString()!
            : "";
        if (capital.Trim().Length == 0 || capital != capital.Trim())
            throw new InvalidDataException("The capital has no name (kinds.Port.capital).");

        Dictionary<SettlementKind, KindPools> parsed = [];
        foreach (JsonProperty entry in kindsEl.EnumerateObject())
        {
            if (!Enum.TryParse(entry.Name, out SettlementKind kind) || !Named.Contains(kind))
                throw new InvalidDataException($"'{entry.Name}' is not a kind that draws names ({string.Join(", ", Named)}).");
            JsonElement obj = entry.Value;

            static string[] ReadList(JsonElement parent, string field, SettlementKind kind, bool required)
            {
                if (!parent.TryGetProperty(field, out JsonElement listEl))
                {
                    if (required) throw new InvalidDataException($"{kind} has no '{field}' names.");
                    return [];
                }

                if (listEl.ValueKind != JsonValueKind.Array)
                    throw new InvalidDataException($"{kind}.{field} must be a JSON array of names.");
                string[] items = [.. listEl.EnumerateArray().Select(item => item.ValueKind == JsonValueKind.String ? item.GetString()! : "")];
                if (required && items.Length == 0)
                    throw new InvalidDataException($"{kind} has no '{field}' names.");
                if (items.FirstOrDefault(name => name.Trim().Length == 0 || name != name.Trim()) is string blank)
                    throw new InvalidDataException($"{kind}.{field} has a blank or padded name ('{blank}').");
                return items;
            }

            string[] keldMouth = ReadList(obj, "keldMouth", kind, required: false);
            string[] keld = ReadList(obj, "keld", kind, required: false);
            Dictionary<string, string[]> byShading = new(StringComparer.Ordinal);
            foreach (string shading in Shadings)
                byShading[shading] = ReadList(obj, shading, kind, required: true);

            parsed[kind] = new KindPools(keldMouth, keld, byShading);
        }

        foreach (SettlementKind kind in Named.Where(kind => !parsed.ContainsKey(kind)))
            throw new InvalidDataException($"No names for {kind}.");

        IEnumerable<string> allNames = parsed.Values
            .SelectMany(pools => pools.KeldMouth.Concat(pools.Keld).Concat(Shadings.SelectMany(s => pools.ByShading[s])))
            .Prepend(capital);
        string[] twice = [.. allNames.GroupBy(name => name, StringComparer.Ordinal)
            .Where(group => group.Count() > 1)
            .Select(group => group.Key)];
        if (twice.Length > 0)
            throw new InvalidDataException($"A name is a place's key, so each is used once; used more than once: {string.Join(", ", twice)}.");

        return new SettlementNames(capital, parsed);
    }

    private sealed record KindPools(string[] KeldMouth, string[] Keld, IReadOnlyDictionary<string, string[]> ByShading);
}
