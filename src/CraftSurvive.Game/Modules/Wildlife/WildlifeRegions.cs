using System.Globalization;
using System.Numerics;
using CraftSurvive.Game.Modules.Rpg;
using CraftSurvive.Game.Modules.WorldGen;

namespace CraftSurvive.Game.Modules.Wildlife;

/// <summary>A square region of the world that wildlife is seeded in, by its index along X and Z.</summary>
internal readonly record struct WildlifeRegion(int X, int Z)
{
    internal static WildlifeRegion At(double x, double z, double regionMetres) =>
        new((int)Math.Floor(x / regionMetres), (int)Math.Floor(z / regionMetres));

    internal (double X, double Z) Corner(double regionMetres) => (X * regionMetres, Z * regionMetres);

    public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"{X},{Z}");
}

/// <summary>
/// The home of one herd: which herd it is, where its range is centred and how many it was founded
/// with. Who is left of it the actors' ledger knows by its key (<see cref="WildlifeActors"/>, #12607).
/// </summary>
internal sealed class HerdRecord
{
    internal HerdRecord(string key, string kindId, Vector2 home, int founding)
    {
        Key = key;
        KindId = kindId;
        Home = home;
        Founding = founding;
    }

    internal string Key { get; }

    internal string KindId { get; }

    internal Vector2 Home { get; private set; }

    /// <summary>The height of a cave home's floor (#10876), in world metres; null for a home on the overworld's ground.</summary>
    internal float? Floor { get => floor; init => floor = value; }

    private float? floor;

    /// <summary>How far a cave home was moved to floor its animals can route from (#10925); zero where it stands as derived.</summary>
    internal float ResitedMetres { get; private set; }

    /// <summary>
    /// Moves a cave home to floor its animals can stand and route on (#10925), when the floor the cave's layout gave it reads
    /// otherwise on their navigation: a face too steep, rock their bodies overlap. Cave homes are derived again each session
    /// from the layout, and only their losses are saved, by key, so a move holds for this session.
    /// </summary>
    internal void Resite(Vector2 home, float floorHeight)
    {
        ResitedMetres += Vector2.Distance(Home, home);
        Home = home;
        floor = floorHeight;
    }

    /// <summary>
    /// The way the draft comes from at a cave home (#10878), a world heading across the ground; null where no draft
    /// blows or the kind does not rest into it. A draft-hound pack rests facing it.
    /// </summary>
    internal Vector2? Upwind { get; init; }

    /// <summary>The way a fixture rooted at this home faces (#10963): toward the player who first comes to it, and so for the rest of this session.</summary>
    internal float? Faces { get; set; }

    internal int Founding { get; }

    /// <summary>
    /// A herd only set down for now, by an ambush, a brood or a test (#12607): it is no part of the world, so nothing that
    /// happens to it is saved.
    /// </summary>
    internal bool Passing { get; init; }
}

/// <summary>A region's seeded wildlife: the biomes its samples found and its herds.</summary>
internal sealed record RegionPopulation(WildlifeRegion Region, IReadOnlyDictionary<MapBiome, int> Biomes, IReadOnlyList<HerdRecord> Herds);

/// <summary>
/// Seeds regions with herds (#10567): pure over the world seed, a biome lookup and the kinds, so the
/// same world always holds the same herds in the same places, at the density the kinds give.
/// </summary>
/// <summary>A point on a river: its centre, how far its water reaches either side, and which way is straight across.</summary>
internal readonly record struct RiverBank(double X, double Z, double HalfWidth, double AcrossX, double AcrossZ);

/// <summary>
/// Turns shaped river reaches into wet river banks for wildlife seeding (#10567, #10616): shared between
/// <see cref="WildlifeModule"/> and the golden-seed wildlife chart so river-bound kinds draw from identical banks.
/// </summary>
internal static class WildlifeRivers
{
    /// <summary>
    /// The banks of one shaped reach: skips stretches whose stream has sunk into limestone (<see cref="RiverShaping.WetFull"/>).
    /// </summary>
    internal static RiverBank[] Banks(RiverPoint[] points)
    {
        List<RiverBank> banks = new(Math.Max(0, points.Length - 1));
        for (int i = 0; i + 1 < points.Length; i++)
        {
            RiverPoint here = points[i], next = points[i + 1];
            if (here.Wet < RiverShaping.WetFull) continue;
            double length = Math.Max(double.Epsilon, Math.Sqrt(Math.Pow(next.X - here.X, 2) + Math.Pow(next.Z - here.Z, 2)));
            banks.Add(new RiverBank(here.X, here.Z, here.HalfWidth, -(next.Z - here.Z) / length, (next.X - here.X) / length));
        }

        return [.. banks];
    }

    /// <summary>
    /// All wet river banks inside a rectangle, preserving the reach order of <paramref name="reaches"/> and caching each
    /// reach's shaped banks in <paramref name="cache"/>.
    /// </summary>
    internal static IReadOnlyList<RiverBank> RiversIn(IEnumerable<int> reaches, Func<int, RiverPoint[]> shaped,
        Dictionary<int, RiverBank[]> cache, double minX, double minZ, double maxX, double maxZ)
    {
        List<RiverBank> found = [];
        foreach (int reach in reaches)
        {
            if (!cache.TryGetValue(reach, out RiverBank[]? banks)) cache[reach] = banks = Banks(shaped(reach));
            found.AddRange(banks.Where(bank => bank.X >= minX && bank.X < maxX && bank.Z >= minZ && bank.Z < maxZ));
        }

        return found;
    }
}

internal static class WildlifeSeeding
{
    private const double SquareMetresPerSquareKilometre = 1_000_000;

    /// <param name="biomeAt">The biome under a world point (X, Z).</param>
    /// <param name="excluded">Ground no herd may call home: the towns' sanctuary. Null excludes nothing.</param>
    /// <param name="riversIn">The walked rivers in a rectangle (min X, min Z, max X, max Z): a kind that takes to water lives on their banks. Null, for a world with no drainage, places it as any other.</param>
    internal static RegionPopulation Seed(WildlifeRegion region, ulong seed, WildlifeCatalog catalog,
        Func<double, double, MapBiome> biomeAt, Func<double, double, bool>? excluded = null, Func<double, double, double, double, IReadOnlyList<RiverBank>>? riversIn = null)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(biomeAt);
        WildlifePlacement placement = catalog.Placement;
        double size = placement.RegionMetres;
        (double cornerX, double cornerZ) = region.Corner(size);
        int side = placement.BiomeSamplesPerSide;
        Dictionary<MapBiome, int> biomes = [];
        for (int i = 0; i < side; i++)
        {
            for (int j = 0; j < side; j++)
            {
                MapBiome biome = biomeAt(cornerX + ((i + 0.5) * size / side), cornerZ + ((j + 0.5) * size / side));
                biomes[biome] = biomes.GetValueOrDefault(biome) + 1;
            }
        }

        double samples = side * side;
        double squareKilometres = size * size / SquareMetresPerSquareKilometre;
        List<HerdRecord> herds = [];
        foreach (WildlifeKind kind in catalog.Kinds)
        {
            double share = biomes.Sum(pair => kind.HabitatWeight(pair.Key) * pair.Value) / samples;
            double expected = kind.Population.HerdsPerSquareKilometre * squareKilometres * share;
            if (expected <= 0) continue;
            string scope = string.Create(CultureInfo.InvariantCulture, $"wildlife:region:{region}:{kind.Id}");
            int count = (int)Math.Floor(expected) + (WildlifeRules.Unit(seed, scope + ":count") < expected - Math.Floor(expected) ? 1 : 0);
            for (int n = 0; n < count; n++)
            {
                string herd = $"{scope}:{n}";
                Vector2? found = kind.Pressed == PressedResponse.TakeToWater && riversIn is not null
                    ? HomeByRiver(herd, riversIn(cornerX, cornerZ, cornerX + size, cornerZ + size), kind, seed, placement, biomeAt, excluded)
                    : Home(herd, cornerX, cornerZ, size, kind, seed, placement.HomeAttempts, biomeAt, excluded);
                if (found is not Vector2 home) continue;
                int founding = KeyedDraws.Draw(seed, herd + ":size", kind.GroupMinimum, kind.GroupMaximum);
                herds.Add(new HerdRecord(string.Create(CultureInfo.InvariantCulture, $"{kind.Id}@{region}#{n}"), kind.Id, home, founding));
            }
        }

        return new RegionPopulation(region, biomes, herds);
    }

    /// <summary>A home in the region on ground the kind lives on and outside any sanctuary; null when none is found in the attempts.</summary>
    private static Vector2? Home(string scope, double cornerX, double cornerZ, double size, WildlifeKind kind, ulong seed, int attempts,
        Func<double, double, MapBiome> biomeAt, Func<double, double, bool>? excluded)
    {
        for (int attempt = 0; attempt < attempts; attempt++)
        {
            string at = string.Create(CultureInfo.InvariantCulture, $"{scope}:home:{attempt}");
            double x = cornerX + (size * WildlifeRules.Unit(seed, at + ":x"));
            double z = cornerZ + (size * WildlifeRules.Unit(seed, at + ":z"));
            if (kind.HabitatWeight(biomeAt(x, z)) <= 0 || excluded?.Invoke(x, z) == true) continue;
            return new Vector2((float)x, (float)z);
        }

        return null;
    }

    /// <summary>A home on the bank of a river in the region, at a drawn point and on a drawn side; null where it has none the kind can live on.</summary>
    private static Vector2? HomeByRiver(string scope, IReadOnlyList<RiverBank> banks, WildlifeKind kind, ulong seed, WildlifePlacement placement,
        Func<double, double, MapBiome> biomeAt, Func<double, double, bool>? excluded)
    {
        if (banks.Count == 0) return null;
        for (int attempt = 0; attempt < placement.HomeAttempts; attempt++)
        {
            string at = string.Create(CultureInfo.InvariantCulture, $"{scope}:bank:{attempt}");
            RiverBank bank = banks[KeyedDraws.Draw(seed, at, 0, banks.Count - 1)];
            double side = WildlifeRules.Unit(seed, at + ":side") < 0.5 ? -1 : 1;
            double reach = side * (bank.HalfWidth + placement.BankMetres);
            double x = bank.X + (bank.AcrossX * reach), z = bank.Z + (bank.AcrossZ * reach);
            if (kind.HabitatWeight(biomeAt(x, z)) <= 0 || excluded?.Invoke(x, z) == true) continue;
            return new Vector2((float)x, (float)z);
        }

        return null;
    }
}

/// <summary>
/// The homes of the herds: every region seeded so far, the caves near the player, and the herds set
/// down by live debug, which are kept apart from the seeded ones. A region is seeded the first time
/// the player comes near, and gives the same homes each time.
/// </summary>
internal sealed class WildlifeHomes
{
    private readonly Dictionary<WildlifeRegion, RegionPopulation> regions = [];
    private readonly List<HerdRecord> placed = [];

    /// <summary>The homes of the caves near the player (#10876), by cave: a cave's animals are seeded once it is known.</summary>
    private readonly Dictionary<string, IReadOnlyList<HerdRecord>> caves = [];

    /// <summary>
    /// The homes of caves let go this session (R10876-3), kept so that a cave taken up again has the homes where they were
    /// moved to. Not found near the player.
    /// </summary>
    private readonly Dictionary<string, IReadOnlyList<HerdRecord>> dormantCaves = [];

    private readonly WildlifeCatalog catalog;
    private readonly ulong seed;
    private readonly Func<double, double, MapBiome> biomeAt;
    private readonly Func<double, double, bool>? excluded;
    private readonly Func<double, double, double, double, IReadOnlyList<RiverBank>>? riversIn;

    internal WildlifeHomes(WildlifeCatalog catalog, ulong seed, Func<double, double, MapBiome> biomeAt, Func<double, double, bool>? excluded = null, Func<double, double, double, double, IReadOnlyList<RiverBank>>? riversIn = null)
    {
        this.catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        this.seed = seed;
        this.biomeAt = biomeAt ?? throw new ArgumentNullException(nameof(biomeAt));
        this.excluded = excluded;
        this.riversIn = riversIn;
    }

    internal IEnumerable<RegionPopulation> Regions => regions.Values;

    internal IReadOnlyList<HerdRecord> Placed => placed;

    internal RegionPopulation Region(WildlifeRegion region)
    {
        if (regions.TryGetValue(region, out RegionPopulation? population)) return population;
        return regions[region] = WildlifeSeeding.Seed(region, seed, catalog, biomeAt, excluded, riversIn);
    }

    /// <summary>
    /// A cave's homes (#10876), seeded once. A cave already held keeps the homes it has; one let go earlier this session takes
    /// back the very ones it had (R10876-3).
    /// </summary>
    /// <returns>The homes held for the cave, those given or those it already had, and whether its herds begin afresh (#10924).</returns>
    internal (IReadOnlyList<HerdRecord> Homes, bool Fresh) AddCave(string key, IReadOnlyList<HerdRecord> homes)
    {
        ArgumentNullException.ThrowIfNull(homes);
        if (caves.TryGetValue(key, out IReadOnlyList<HerdRecord>? held)) return (held, false);
        bool fresh = forgotten.Remove(key);
        return (caves[key] = dormantCaves.Remove(key, out IReadOnlyList<HerdRecord>? kept) ? kept : homes, fresh);
    }

    /// <summary>A cave the player has left: its homes are no longer found near them, and are kept for its return.</summary>
    internal void RemoveCave(string key)
    {
        if (caves.Remove(key, out IReadOnlyList<HerdRecord>? homes)) dormantCaves[key] = homes;
    }

    /// <summary>The caves whose homes are held.</summary>
    internal IEnumerable<string> Caves => caves.Keys;

    /// <summary>The homes of the caves held near the player (#10876).</summary>
    internal IEnumerable<HerdRecord> CaveHomes => caves.Values.SelectMany(homes => homes);

    /// <summary>
    /// Test aid (#10924): forgets a cave's homes outright, held or kept from earlier this session, so the cave taken up again
    /// seeds the homes its layout gives now, and its herds begin afresh.
    /// </summary>
    internal void ForgetCave(string key)
    {
        caves.Remove(key);
        dormantCaves.Remove(key);
        forgotten.Add(key);
    }

    /// <summary>Caves forgotten by <see cref="ForgetCave"/> and not yet taken up again: what their herds have lost is to be forgotten too.</summary>
    private readonly HashSet<string> forgotten = [];

    /// <summary>Every herd whose home lies within a distance of a point, seeding the regions that reach it; placed herds too.</summary>
    internal IEnumerable<HerdRecord> HomesWithin(double x, double z, double metres)
    {
        double size = catalog.Placement.RegionMetres;
        WildlifeRegion low = WildlifeRegion.At(x - metres, z - metres, size);
        WildlifeRegion high = WildlifeRegion.At(x + metres, z + metres, size);
        Vector2 at = new((float)x, (float)z);
        for (int i = low.X; i <= high.X; i++)
        {
            for (int j = low.Z; j <= high.Z; j++)
            {
                foreach (HerdRecord herd in Region(new WildlifeRegion(i, j)).Herds)
                {
                    if (Vector2.Distance(herd.Home, at) <= metres) yield return herd;
                }
            }
        }

        foreach (HerdRecord herd in placed.Concat(caves.Values.SelectMany(homes => homes)))
        {
            if (Vector2.Distance(herd.Home, at) <= metres) yield return herd;
        }
    }

    /// <summary>A herd set down by live debug, not part of any region's population.</summary>
    internal HerdRecord Place(WildlifeKind kind, Vector2 home, int size)
    {
        HerdRecord herd = new(string.Create(CultureInfo.InvariantCulture, $"{kind.Id}@placed#{placed.Count}"), kind.Id, home, size) { Passing = true };
        placed.Add(herd);
        return herd;
    }
}
