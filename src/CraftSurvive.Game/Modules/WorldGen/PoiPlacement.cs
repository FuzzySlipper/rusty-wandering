using System.Globalization;
using CraftSurvive.Game.Modules.Content;
using CraftSurvive.Game.Modules.Terrain;

namespace CraftSurvive.Game.Modules.WorldGen;

/// <summary>
/// The terrain a site is placed on. Placement needs the ground height and the local
/// slope and nothing else, so this is the whole dependency rather than the recipe.
/// </summary>
internal interface ITerrainColumns
{
    TerrainColumn ColumnAt(long x, long z);

    /// <summary>
    /// A column's surface and the highest cell under water over it, as <see cref="ColumnAt"/> has them, for a caller that needs
    /// no more (#11126: the crossing scan): a recipe answers it without the slope's four neighbouring columns.
    /// </summary>
    (long Surface, long WaterTop) WaterAt(long x, long z)
    {
        TerrainColumn column = ColumnAt(x, z);
        return (column.Surface, column.WaterTop);
    }

    /// <summary>Whether a column lies on a town's pad or edge, where wild sites should not stand (#11179).</summary>
    bool InTown(long x, long z) => false;

    /// <summary>Macro biome, region, and settlement-distance context for continental POI distribution (#11185).</summary>
    PoiContext PoiContextAt(long x, long z) => new(MapBiome.Grassland, 0, double.PositiveInfinity, BeyondFrontier: false, InNeck: false);

    /// <summary>Fast macro region and settlement-distance context for continental crossing cadence (#11186).</summary>
    CrossingContext CrossingContextAt(long x, long z) => new(double.PositiveInfinity, BeyondFrontier: false, InNeck: false, OpenSea: false);

    /// <summary>Shaped river centreline candidates inside anchor cell (<paramref name="cellX"/>, <paramref name="cellZ"/>) (#11186).</summary>
    IReadOnlyList<RiverCrossingCandidate>? RiverCandidatesInCell(long cellX, long cellZ) => null;

    /// <summary>The canyon whose cut reaches a point, if any (#11247): crossings span canyons rim to rim.</summary>
    CanyonInfluence? CanyonAt(double x, double z) => null;
}

/// <summary>
/// One place worth travelling to, resolved once and thereafter a value.
///
/// Everything a structure needs is here - including the drawn height and variant -
/// so the builder that turns a site into voxels is a pure function of this record and
/// never draws again. That matters because the voxel pass and the discovery pass ask
/// the same question from different directions: if either re-drew, they could
/// disagree about the same structure.
/// </summary>
internal readonly record struct PoiSite(
    long CellX,
    long CellZ,
    PoiKind Kind,
    long X,
    long Z,
    long Ground,
    long Height,
    long Variant,
    long Aspect)
{
    /// <summary>
    /// The stable identity of a site. It is the anchor cell, because a cell holds at
    /// most one site and the cell is a pure function of the contract - so the same
    /// world always names the same sites, which is what makes a persisted discovery
    /// record meaningful across sessions.
    /// </summary>
    internal string Id => IdFor(CellX, CellZ);

    /// <summary>The identity of the site an anchor cell owns, in the one place that formats it.</summary>
    internal static string IdFor(long cellX, long cellZ) =>
        string.Create(CultureInfo.InvariantCulture, $"poi:{cellX}:{cellZ}");

    /// <summary>Human-readable kind name, for the journal and the readout.</summary>
    internal string KindName => Kind.ToString();
}

/// <summary>
/// Where the world's places are.
///
/// Placement is a pure function of the contract and the anchor cell, in the same
/// shape as the surface-feature pass: a cell decides *for itself* whether it owns a
/// site and exactly where that site stands, using only its own coordinates, so two
/// chunks - or a chunk and the discovery query - agree about it without
/// communicating and without an order. Decisions are cached because every voxel in a
/// structure's neighbourhood asks the same nine questions, and clearing the cache is
/// always safe because a decision is pure.
/// </summary>
internal sealed class PoiPlacement
{
    private readonly TerrainGeneratorContract contract;
    private readonly ITerrainDraws draws;
    private readonly ITerrainColumns columns;
    private readonly long radius;
    private readonly Func<long, long, IReadOnlyList<PlannedUnderground.Mouth>>? mouthsIn;
    private readonly Func<long, long, IReadOnlyList<UndergroundSpring>>? springsIn;
    /// <summary>Each anchor cell's further plan mouths as sites of their own (#11220 R11220-1), read by the chunk workers too.</summary>
    private readonly SharedCache<(long X, long Z), PoiSite[]> extraMouths = new(PoiConstants.SiteCacheLimit);
    /// <summary>Each anchor cell's decision, read by the chunk workers too (#10907).</summary>
    private readonly SharedCache<(long X, long Z), PoiSite?> cells = new(PoiConstants.SiteCacheLimit);

    /// <param name="mouthsIn">The cave mouths the underground plan puts in an anchor cell (#11220), or null for a world with no plan.</param>
    /// <param name="springsIn">The springs that are landmarks the plan puts in an anchor cell (#11352: those with a grotto; #11290: every deep drain's resurgence), or null.</param>
    internal PoiPlacement(TerrainGeneratorContract contract, ITerrainDraws draws, ITerrainColumns columns, long radius,
        Func<long, long, IReadOnlyList<PlannedUnderground.Mouth>>? mouthsIn = null, Func<long, long, IReadOnlyList<UndergroundSpring>>? springsIn = null)
    {
        this.contract = contract;
        this.mouthsIn = mouthsIn;
        this.springsIn = springsIn;
        this.draws = draws ?? throw new ArgumentNullException(nameof(draws));
        this.columns = columns ?? throw new ArgumentNullException(nameof(columns));
        this.radius = radius;
    }

    internal TerrainGeneratorContract Contract => contract;

    /// <summary>
    /// The site an anchor cell owns, or none. This is the documented placement rule:
    /// <list type="number">
    /// <item>a <c>poi.present</c> one-in-N draw decides whether the cell holds a site;</item>
    /// <item>a <c>poi.offset.x/z</c> draw in <c>[0, CellSize)</c> places it inside the cell,
    /// so sites do not sit on a visible lattice;</item>
    /// <item>a <c>poi.kind</c> draw asks for a kind, which is then reconciled with the
    /// ground - a cave mouth needs a hillside, a vantage point needs height, and a ruin
    /// needs ground flat enough to have held walls - so a site is always something the
    /// terrain can carry;</item>
    /// <item>a site is refused outright when it would be submerged, stand outside the
    /// world, or straddle the border wall's band.</item>
    /// </list>
    /// </summary>
    internal PoiSite? SiteAt(long cellX, long cellZ)
    {
        if (cells.TryGetValue((cellX, cellZ), out PoiSite? cached))
        {
            return cached;
        }

        PoiSite? site = DecideSite(cellX, cellZ);
        cells.Set((cellX, cellZ), site);
        return site;
    }

    /// <summary>
    /// Every site an anchor cell holds: its own (<see cref="SiteAt"/>), then each further plan mouth whose opening lies in it
    /// (#11220 R11220-1), a cave-mouth landmark of its own under an extra key (<see cref="PlannedUnderground.ExtraCellX"/>).
    /// </summary>
    internal IEnumerable<PoiSite> SitesAt(long cellX, long cellZ)
    {
        if (SiteAt(cellX, cellZ) is PoiSite site)
        {
            yield return site;
        }

        if (!extraMouths.TryGetValue((cellX, cellZ), out PoiSite[]? extras))
        {
            List<PoiSite> found = [];
            IReadOnlyList<PlannedUnderground.Mouth> mouths = mouthsIn?.Invoke(cellX, cellZ) ?? [];
            for (int i = 1; i < mouths.Count; i++)
            {
                if (MouthSite(PlannedUnderground.ExtraCellX(cellX, i), cellZ, mouths[i], TerrainGeneratorContract.PoiSeedVersion) is PoiSite extra)
                {
                    found.Add(extra);
                }
            }

            // A spring with a grotto (#11352), or a deep drain's resurgence (#11290), is a landmark of its own, under an extra key past any mouth's.
            IReadOnlyList<UndergroundSpring> springs = springsIn?.Invoke(cellX, cellZ) ?? [];
            for (int i = 0; i < springs.Count; i++)
            {
                if (SpringSite(PlannedUnderground.ExtraCellX(cellX, SpringKeyIndex + i), cellZ, springs[i]) is PoiSite spring)
                {
                    found.Add(spring);
                }
            }

            extras = [.. found];
            extraMouths.Set((cellX, cellZ), extras);
        }

        foreach (PoiSite extra in extras)
        {
            yield return extra;
        }
    }

    /// <summary>
    /// Every site whose structure could reach within <paramref name="radius"/> blocks of
    /// a position, appended to <paramref name="into"/>. The bound is the notice radius
    /// plus a structure's own reach, so a caller that wants "sites I could be looking
    /// at" does not have to know how big a structure is.
    /// </summary>
    internal void CollectSitesNear(long x, long z, double radius, List<PoiSite> into)
    {
        ArgumentNullException.ThrowIfNull(into);
        if (radius < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(radius), radius, "A site query radius cannot be negative.");
        }

        long cell = PoiConstants.CellSize;
        long reach = (long)Math.Ceiling(radius) + PoiConstants.MaximumStructureReach;
        long firstX = GridMath.FloorDivide(x - reach, cell);
        long lastX = GridMath.FloorDivide(x + reach, cell);
        long firstZ = GridMath.FloorDivide(z - reach, cell);
        long lastZ = GridMath.FloorDivide(z + reach, cell);
        for (long cellX = firstX; cellX <= lastX; cellX++)
        {
            for (long cellZ = firstZ; cellZ <= lastZ; cellZ++)
            {
                foreach (PoiSite site in SitesAt(cellX, cellZ))
                {
                    into.Add(site);
                }
            }
        }
    }

    private PoiSite? DecideSite(long cellX, long cellZ)
    {
        const uint seedVersion = TerrainGeneratorContract.PoiSeedVersion;
        // A cave mouth comes from the underground plan (#11220), and a cell holding one is its landmark.
        if (mouthsIn?.Invoke(cellX, cellZ) is { Count: > 0 } mouths && MouthSite(cellX, cellZ, mouths[0], seedVersion) is PoiSite opening)
        {
            return opening;
        }

        bool continental = MapScale.IsContinental(contract.Extent);
        if (!continental && !contract.DrawUnit(draws, "poi.present", cellX, cellZ, PoiConstants.OneIn, seedVersion))
        {
            return null;
        }

        long x = (cellX * PoiConstants.CellSize)
            + contract.DrawLong(draws, "poi.offset.x", cellX, cellZ, 0, PoiConstants.CellSize - 1, seedVersion);
        long z = (cellZ * PoiConstants.CellSize)
            + contract.DrawLong(draws, "poi.offset.z", cellX, cellZ, 0, PoiConstants.CellSize - 1, seedVersion);
        if (Math.Abs(x) > radius - PoiConstants.WorldMargin || Math.Abs(z) > radius - PoiConstants.WorldMargin)
        {
            return null;
        }

        // Towns own their own ground (#11179): wild landmarks stay off a town's pad.
        if (columns.InTown(x, z))
        {
            return null;
        }

        PoiContext context = default;
        if (continental)
        {
            // Continental density gates before full column/slope sampling (#11185): refuses forbidden
            // mainland, sea, and most empty wilderness cells with a single context lookup.
            context = columns.PoiContextAt(x, z);
            double density = PoiDistribution.Density(in context);
            if (density <= 0)
            {
                return null;
            }

            double presentDraw = contract.DrawLong(draws, "poi.present", cellX, cellZ, 0, PoiConstants.DistributionDrawScale - 1, seedVersion)
                / (double)PoiConstants.DistributionDrawScale;
            if (presentDraw >= density)
            {
                return null;
            }
        }

        TerrainColumn column = columns.ColumnAt(x, z);
        // Refuse sites below the sea floor threshold or submerged under an elevated river or lake (#11179).
        if (column.Surface < PoiConstants.MinimumGroundHeight || column.Submerged)
        {
            return null;
        }

        long aspect = AspectAt(x, z, out long relief);
        PoiKind kind;
        if (continental)
        {
            double kindDraw = contract.DrawLong(draws, "poi.kind", cellX, cellZ, 0, PoiConstants.DistributionDrawScale - 1, seedVersion)
                / (double)PoiConstants.DistributionDrawScale;
            kind = PoiDistribution.PickKind(in context, column, relief, kindDraw);
        }
        else
        {
            PoiKind preferred = (PoiKind)contract.DrawLong(draws, "poi.kind", cellX, cellZ,
                PoiConstants.FirstKind, PoiConstants.LastKind, seedVersion);
            kind = Reconcile(preferred, column, relief, PoiConstants.VantageMinimumHeight);
        }

        // The landmark draw's cave mouths are the plan's now (#11220): a cell that drew one holds nothing, so every other kind
        // stays where it stood.
        if (kind == PoiKind.CaveMouth)
        {
            return null;
        }

        (long minimum, long range) = HeightRangeFor(kind);
        long height = contract.DrawLong(draws, "poi.height", cellX, cellZ, minimum, minimum + range - 1, seedVersion);
        long variant = contract.DrawLong(draws, "poi.variant", cellX, cellZ, 0, PoiConstants.LastVariant, seedVersion);
        return new PoiSite(cellX, cellZ, kind, x, z, column.Surface, height, variant, aspect);
    }

    /// <summary>The first extra-key index a spring's landmark takes (#11352): past any cell's mouths.</summary>
    private const int SpringKeyIndex = 1_024;

    /// <summary>
    /// A spring as a landmark (#11352; a deep drain's resurgence, #11290): on the ground at its rising, with no structure of its
    /// own (a grotto is carved by the overworld). A spring rises on its bank a little over its water, so where its own column
    /// still counts as under water (a whole cell under a surface a few decimetres higher), the mark stands on the first dry
    /// column at its grotto's mouth or back from the water: none where all are under water or out of the world.
    /// </summary>
    private PoiSite? SpringSite(long keyX, long cellZ, UndergroundSpring spring)
    {
        // Back from the water: from the runnel's far end (its river) through the spring, else nowhere but the spring.
        (double awayX, double awayZ) = (0, 0);
        if (spring.Runnel.Count > 1)
        {
            (double rx, double rz) = spring.Runnel[^1];
            double dx = spring.X - rx, dz = spring.Z - rz, d = Math.Sqrt((dx * dx) + (dz * dz));
            if (d > 0.01) (awayX, awayZ) = (dx / d, dz / d);
        }

        IEnumerable<(double X, double Z)> tries = [(spring.X, spring.Z)];
        if (spring.Grotto is UndergroundGrotto grotto) tries = tries.Append((grotto.FaceX, grotto.FaceZ));
        if (awayX != 0 || awayZ != 0) tries = tries.Concat(SpringBackMetres.Select(m => (spring.X + (awayX * m), spring.Z + (awayZ * m))));
        foreach ((double tx, double tz) in tries)
        {
            long x = (long)Math.Floor(tx), z = (long)Math.Floor(tz);
            if (Math.Abs(x) > radius - PoiConstants.WorldMargin || Math.Abs(z) > radius - PoiConstants.WorldMargin) continue;
            TerrainColumn column = columns.ColumnAt(x, z);
            if (!column.Submerged) return new PoiSite(keyX, cellZ, PoiKind.Spring, x, z, column.Surface, 0, 0, 0);
        }

        return null;
    }

    /// <summary>How far back from its water a spring's mark may stand where its own column is under water, metres, nearest first.</summary>
    private static readonly double[] SpringBackMetres = [2, 4, 8];

    /// <summary>
    /// A plan mouth as its cell's landmark (#11220): where it opens, on the ground there, facing into the hill (or with no face,
    /// a sinkhole's or a cliff's), its height and variant drawn as any site's. None where the ground there is under water or out
    /// of the world, as for any site.
    /// </summary>
    private PoiSite? MouthSite(long cellX, long cellZ, PlannedUnderground.Mouth mouth, uint seedVersion)
    {
        long x = (long)Math.Floor(mouth.Opening.WorldX), z = (long)Math.Floor(mouth.Opening.WorldZ);
        if (Math.Abs(x) > radius - PoiConstants.WorldMargin || Math.Abs(z) > radius - PoiConstants.WorldMargin)
        {
            return null;
        }

        TerrainColumn column = columns.ColumnAt(x, z);
        if (column.Submerged)
        {
            return null;
        }

        (long minimum, long range) = HeightRangeFor(PoiKind.CaveMouth);
        long height = contract.DrawLong(draws, "poi.height", cellX, cellZ, minimum, minimum + range - 1, seedVersion);
        long variant = contract.DrawLong(draws, "poi.variant", cellX, cellZ, 0, PoiConstants.LastVariant, seedVersion);
        return new PoiSite(cellX, cellZ, PoiKind.CaveMouth, x, z, column.Surface, height, variant, PlannedUnderground.AspectOf(mouth.Opening));
    }

    /// <summary>
    /// Which way is uphill, as one of the four cardinals. A mouth has to open downhill or
    /// it carves nothing but air, so the direction is measured from the ground rather than
    /// drawn - it is a property of the place, not a choice. Reads only heights via
    /// <see cref="ITerrainColumns.WaterAt"/> so each probe avoids four redundant slope samples (#11179).
    /// </summary>
    private long AspectAt(long x, long z, out long relief)
    {
        Span<long> heights = stackalloc long[4];
        heights[0] = columns.WaterAt(x + PoiConstants.AspectSampleDistance, z).Surface;
        heights[1] = columns.WaterAt(x - PoiConstants.AspectSampleDistance, z).Surface;
        heights[2] = columns.WaterAt(x, z + PoiConstants.AspectSampleDistance).Surface;
        heights[3] = columns.WaterAt(x, z - PoiConstants.AspectSampleDistance).Surface;
        long best = 0;
        long lowest = heights[0];
        for (long index = 1; index < heights.Length; index++)
        {
            if (heights[(int)index] > heights[(int)best])
            {
                best = index;
            }

            if (heights[(int)index] < lowest)
            {
                lowest = heights[(int)index];
            }
        }

        relief = heights[(int)best] - lowest;
        return best;
    }

    /// <summary>
    /// Reconciles the drawn kind with the ground that has to carry it. This is why a
    /// site is placed in almost every cell that has dry ground: a preference that the
    /// terrain cannot support becomes the nearest kind it can, rather than nothing.
    /// </summary>
    private static PoiKind Reconcile(PoiKind preferred, TerrainColumn column, long relief, long vantageMinimum) => preferred switch
    {
        // A way in needs a hillside to be cut into; without relief, pillars still read.
        PoiKind.CaveMouth or PoiKind.DungeonEntrance when relief < PoiConstants.ReliefMinimum
            => PoiKind.StandingStones,

        // A lookout needs height to be worth building; on low ground, a ruin.
        PoiKind.VantagePoint when column.Surface < vantageMinimum
            => PoiKind.Ruin,

        // Walls need ground flat enough to have held them; pillars stand anywhere.
        PoiKind.Ruin when column.Slope > PoiConstants.FlatSlopeMaximum
            => PoiKind.StandingStones,

        _ => preferred,
    };

    internal static (long Minimum, long Range) HeightRangeFor(PoiKind kind) => kind switch
    {
        PoiKind.StandingStones => (PoiConstants.StoneMinimumHeight, PoiConstants.StoneHeightRange),
        PoiKind.Ruin => (PoiConstants.RuinMinimumHeight, PoiConstants.RuinHeightRange),
        PoiKind.VantagePoint => (PoiConstants.VantageMinimumSteps, PoiConstants.VantageStepRange),
        _ => (PoiConstants.RuinMinimumHeight, PoiConstants.RuinHeightRange),
    };

}
