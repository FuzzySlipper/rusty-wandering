using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace CraftSurvive.Game.Modules.WorldGen;

/// <summary>
/// A continent drawn by hand, which generation fills in (#9815, Den design/frontier-peninsula). It
/// sketches the big shapes: where land is, the ranges with their crest heights, the peaks on and
/// beside them, the passes through them, basins and uplands, and reserved sites. The recipe's noise adds detail and
/// variation and the simulation erodes, drains and weathers the result, so a seed varies the designed
/// continent rather than replacing it.
/// <para>
/// Positions are map-relative: x and z from -1 to 1 across the map, so a design fits any continental
/// size; z is south, as world z is (north is -z). Widths and radii are in the same units; heights are
/// metres. A design is part of the generator, versioned with it: changing one regenerates worlds.
/// </para>
/// </summary>
internal sealed partial record ContinentDesign
{
    public string Name { get; init; } = "";

    /// <summary>Land areas, drawn as the coast's middle line. Everything well outside them is sea.</summary>
    public IReadOnlyList<DesignLand> Land { get; init; } = [];

    /// <summary>
    /// The coast is undecided within this full width about the drawn outline (map units): noise resolves
    /// it into bays, headlands, estuaries and islands. Deeper inside is land, farther out is sea.
    /// </summary>
    public double CoastBand { get; init; } = 0.08;

    /// <summary>The size of the coast's largest bays and headlands, in map units.</summary>
    public double CoastWavelength { get; init; } = 0.08;

    /// <summary>
    /// Land rises from its resolved shore over about this many metres (varying along the coast, so cliffs
    /// and broad plains both meet the sea). It is measured from the real shore, not the drawn outline.
    /// </summary>
    public double ShoreRampMetres { get; init; } = 8000;

    /// <summary>Areas forced to land or to sea whatever the noise decides: the neck's core, and the moats that keep other bridges from forming.</summary>
    public IReadOnlyList<DesignZone> Fixed { get; init; } = [];

    /// <summary>The only place the peninsula may meet the mainland (enforced: <see cref="DesignTopology"/>).</summary>
    public IReadOnlyList<double[]> Neck { get; init; } = [];

    /// <summary>
    /// The forbidden side of the frontier (#9817): past this outline the expedition is turned back, on the
    /// map and on foot. It runs just beyond the crest of the range across the neck, so a pass's saddle is
    /// reached and the mainland seen from it, and takes in the mainland behind.
    /// </summary>
    public IReadOnlyList<double[]> Frontier { get; init; } = [];

    /// <summary>The neck's narrowest row of joining land must be within this range, in metres [least, most].</summary>
    public double[] NeckWidthMetres { get; init; } = [0, double.MaxValue];

    /// <summary>How much harder a belt's rock is at its crest (0 to 1): resistant rock stands taller and sharper under erosion.</summary>
    public double BeltHardness { get; init; } = 0.35;

    /// <summary>
    /// The highest the land rises away from the belts, in metres: the eroded lowland relief is scaled so
    /// its hills reach about this, and each belt's crest stands on it.
    /// </summary>
    public double LowlandPeak { get; init; } = 900;

    /// <summary>The size of the spurs and side valleys the belts' ridged noise cuts, in map units.</summary>
    public double RidgeWavelength { get; init; } = 0.02;

    /// <summary>Which way is cold and which way the wind blows, as compass bearings in degrees (0 north, 90 east).</summary>
    public DesignClimate? Climate { get; init; }

    /// <summary>
    /// The ranges, as a network (#11255): each belt is a line with crest heights, and where belts meet their
    /// cross-sections blend (<see cref="JunctionBlend"/>), so one range runs into the next.
    /// </summary>
    public IReadOnlyList<DesignBelt> Belts { get; init; } = [];

    /// <summary>Peaks (#11255): summits standing above a range's crest line, and the ancient tower peaks standing apart.</summary>
    public IReadOnlyList<DesignPeak> Peaks { get; init; } = [];

    public IReadOnlyList<DesignPass> Passes { get; init; } = [];

    public IReadOnlyList<DesignArea> Areas { get; init; } = [];

    public IReadOnlyList<DesignSite> Sites { get; init; } = [];

    /// <summary>Lakes the design asks for (#9876): a basin carved at each, which fills or finds its own level.</summary>
    public IReadOnlyList<DesignLake> Lakes { get; init; } = [];

    /// <summary>The great central river (#11426): one trunk draining much of the interior to an estuary; none if null.</summary>
    public DesignGreatRiver? GreatRiver { get; init; }

    /// <summary>
    /// Raw JSON payload for the settled land rules (#11425), stored opaquely in Layer 1 so drawn geography
    /// compiles without Macro settlement types; parsed and validated by Layer 2 (<c>Macro/SettlementDesign.cs</c>).
    /// </summary>
    [JsonPropertyName("Settlements")]
    public JsonElement? SettlementsPayload { get; init; }

    /// <summary>Optional validator wired by Layer 2 (<c>Macro</c>) to validate <see cref="SettlementsPayload"/> during <see cref="Validate"/>.</summary>
    internal static Action<JsonElement>? ValidateSettlementsPayload { get; set; }

    /// <summary>The highest crest any belt or peak asks for, in metres.</summary>
    internal double HighestCrest => Math.Max(
        Belts.SelectMany(belt => belt.Points).Select(point => point.Length > 2 ? point[2] : 0).DefaultIfEmpty(0).Max(),
        Peaks.Select(peak => peak.Height).DefaultIfEmpty(0).Max());

    /// <summary>
    /// Where two ranges or peaks meet, their uplift blends within this share of the higher's (#11255): the crotch
    /// between them fills, so a junction is a knot of high ground rather than two ridges crossing.
    /// </summary>
    internal const double JunctionBlend = 0.3;

    internal static JsonSerializerOptions Json { get; } = new()
    {
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        WriteIndented = true,
    };

    /// <summary>The continent every new world of a size is drawn to (#9815): the frontier peninsula for a continent; none for a regional world.</summary>
    internal static ContinentDesign? For(int size) => MapScale.IsContinental(size) ? FrontierPeninsula.Value : null;

    private static readonly Lazy<ContinentDesign> FrontierPeninsula = new(() => Builtin(FrontierName));
    internal const string FrontierName = "frontier-peninsula";

    /// <summary>A design shipped with the generator, by name (an embedded <c>Land/Designed/Designs/NAME.json</c>).</summary>
    internal static ContinentDesign Builtin(string name)
    {
        Assembly assembly = typeof(ContinentDesign).Assembly;
        string resource = assembly.GetManifestResourceNames().SingleOrDefault(n => n.EndsWith($".{name}.json", StringComparison.Ordinal))
            ?? throw new InvalidOperationException($"No built-in continent design '{name}'.");
        using Stream stream = assembly.GetManifestResourceStream(resource)!;
        return Parse(new StreamReader(stream).ReadToEnd());
    }

    internal static ContinentDesign Parse(string json) =>
        (JsonSerializer.Deserialize<ContinentDesign>(json, Json) ?? throw new InvalidDataException("An empty continent design.")).Validate();

    internal ContinentDesign Validate()
    {
        if (Land.Count == 0) throw new InvalidDataException($"Design '{Name}' has no land.");
        foreach (DesignLand land in Land)
            if (land.Points.Count < 3 || land.Points.Any(p => p.Length < 2)) throw new InvalidDataException($"Land '{land.Name}' needs three or more [x, z] points.");
        if (NeckWidthMetres.Length != 2 || NeckWidthMetres[0] > NeckWidthMetres[1]) throw new InvalidDataException($"Design '{Name}' needs a neck width range [least, most].");
        foreach (DesignZone zone in Fixed)
            if (zone.Points.Count < 3) throw new InvalidDataException($"Zone '{zone.Name}' needs three or more [x, z] points.");
        foreach (DesignBelt belt in Belts)
        {
            if (belt.Points.Count < 2 || belt.Points.Any(p => p.Length < 3)) throw new InvalidDataException($"Belt '{belt.Name}' needs two or more [x, z, crest metres] points.");
            if (belt.HalfWidth <= 0) throw new InvalidDataException($"Belt '{belt.Name}' needs a positive half-width.");
        }

        foreach (DesignPeak peak in Peaks)
        {
            if (peak.At.Length < 2 || peak.Height <= 0 || peak.Radius <= 0) throw new InvalidDataException($"Peak '{peak.Name}' needs [x, z], a positive height and a positive radius.");
            if (!Enum.TryParse<DesignPeakKind>(peak.Kind, ignoreCase: false, out _))
                throw new InvalidDataException($"Peak '{peak.Name}' is of kind '{peak.Kind}': it must be one of {string.Join(", ", Enum.GetNames<DesignPeakKind>())}.");
            if (peak.Flank <= 0) throw new InvalidDataException($"Peak '{peak.Name}' needs a positive flank.");
        }

        foreach (DesignArea area in Areas)
        {
            if (area.Rock is not null && !Enum.TryParse<RockKind>(area.Rock, ignoreCase: false, out _))
                throw new InvalidDataException($"Area '{area.Name}' asks for rock '{area.Rock}': it must be one of {string.Join(", ", Enum.GetNames<RockKind>())}.");
            if (area.Landform is not null && !Enum.TryParse<DesignLandform>(area.Landform, ignoreCase: false, out _))
                throw new InvalidDataException($"Area '{area.Name}' asks for landform '{area.Landform}': it must be one of {string.Join(", ", Enum.GetNames<DesignLandform>())}.");
            if (area.Dryness is < -1 or > 1) throw new InvalidDataException($"Area '{area.Name}' needs a dryness from -1 (wetter) to 1 (drier).");
        }

        if (Frontier.Count is > 0 and < 3 || Frontier.Any(p => p.Length < 2)) throw new InvalidDataException($"Design '{Name}' needs three or more [x, z] points for its frontier.");
        // The way to the frontier is the expedition's to walk: a pass's saddle and a reserved site stand on its near side.
        foreach (DesignPass pass in Passes)
            if (BeyondFrontier(pass.At[0], pass.At[1])) throw new InvalidDataException($"Pass '{pass.Name}' lies beyond the frontier.");
        foreach (DesignSite site in Sites)
            if (BeyondFrontier(site.At[0], site.At[1])) throw new InvalidDataException($"Site '{site.Name}' lies beyond the frontier.");
        GreatRiver?.Validate(this);
        if (SettlementsPayload is JsonElement settlements && settlements.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined))
            ValidateSettlementsPayload?.Invoke(settlements);

        return this;
    }

    /// <summary>
    /// Signed distance to the land's outline, in map units: positive inside land, negative at sea.
    /// Where land areas overlap, the deepest inside wins.
    /// </summary>
    internal double LandDistance(double x, double z) => Land.Max(land => land.SignedDistance(x, z));

    /// <summary>Whether a point is forced to land (true) or sea (false), or left to the coast (null).</summary>
    internal bool? FixedAt(double x, double z)
    {
        foreach (DesignZone zone in Fixed)
            if (DesignGeometry.Inside(zone.Points, x, z)) return zone.Land;
        return null;
    }

    /// <summary>Whether a point lies in the neck, the only place the peninsula may meet the mainland.</summary>
    internal bool InNeck(double x, double z) => Neck.Count >= 3 && DesignGeometry.Inside(Neck, x, z);

    /// <summary>Whether a point lies beyond the frontier, where the expedition is turned back (#9817).</summary>
    internal bool BeyondFrontier(double x, double z) => Frontier.Count >= 3 && DesignGeometry.Inside(Frontier, x, z);

    /// <summary>The land area containing a point, or null at sea.</summary>
    internal DesignLand? LandAt(double x, double z) => Land.FirstOrDefault(land => land.SignedDistance(x, z) > 0);

    /// <summary>
    /// The designed crest at a point, in metres: each belt's crest (interpolated along it) under its
    /// cross-section, and each peak's summit under its profile, blended where they meet
    /// (<see cref="JunctionBlend"/>); dipped where a pass crosses.
    /// </summary>
    /// <param name="gains">Each belt's calibration gain (none: 1).</param>
    /// <param name="passGains">Each pass's calibration gain on its depth (none: 1; 0 leaves the pass out).</param>
    /// <param name="peakGains">Each peak's calibration gain (none: 1).</param>
    internal double Crest(double x, double z, IReadOnlyList<double>? gains = null, IReadOnlyList<double>? passGains = null, double ridges = 1,
        IReadOnlyList<double>? peakGains = null)
    {
        double crest = 0;
        for (int b = 0; b < Belts.Count; b++)
        {
            DesignBelt belt = Belts[b];
            (double distance, double height) = belt.Nearest(x, z);
            if (distance >= belt.HalfWidth) continue;
            double across = distance / belt.HalfWidth;
            double rugged = 1 - belt.Ruggedness + (belt.Ruggedness * ridges);
            crest = Blend(crest, height * (gains?[b] ?? 1) * Math.Pow(1 - (across * across), belt.Sharpness) * rugged);
        }

        for (int k = 0; k < Peaks.Count; k++)
        {
            DesignPeak peak = Peaks[k];
            double profile = peak.Profile(x, z);
            if (profile <= 0) continue;
            double rugged = 1 - peak.Ruggedness + (peak.Ruggedness * ridges);
            crest = Blend(crest, peak.Height * (peakGains?[k] ?? 1) * profile * rugged);
        }

        for (int p = 0; p < Passes.Count; p++) crest *= 1 - Math.Min(DeepestPass, Passes[p].Depth * (passGains?[p] ?? 1) * PassNear(Passes[p], x, z));
        return crest;
    }

    /// <summary>A smooth maximum: the higher of two uplifts, raised where they are close, so ranges meeting fill their crotch.</summary>
    internal static double Blend(double a, double b)
    {
        double k = JunctionBlend * Math.Max(a, b);
        if (k <= 0) return Math.Max(a, b);
        double h = Math.Max(k - Math.Abs(a - b), 0) / k;
        return Math.Max(a, b) + (h * h * k / 4);
    }

    /// <summary>The ancient tower peaks (#11255): the peaks whose crown is an Ancient tower's top.</summary>
    internal IEnumerable<DesignPeak> AncientTowers => Peaks.Where(peak => peak.AskedKind == DesignPeakKind.AncientTower);

    /// <summary>A pass never takes more than this share of its belt's crest, however it is calibrated.</summary>
    private const double DeepestPass = 0.95;

    /// <summary>How much of any pass's notch reaches a point (0 to 1): where the rock is softer, so erosion helps carve the way through.</summary>
    internal double PassReach(double x, double z) => Passes.Select(pass => PassNear(pass, x, z)).DefaultIfEmpty(0).Max();

    /// <summary>
    /// The designed crest at a point and how far up its belt's cross-section the point stands (1 on the
    /// crest line, 0 at the belt's edge), for the belt that rises highest there.
    /// </summary>
    internal (double Crest, double Profile) CrestAndProfile(double x, double z)
    {
        double crest = Crest(x, z);
        double profile = 0;
        foreach (DesignBelt belt in Belts)
        {
            (double distance, _) = belt.Nearest(x, z);
            if (distance < belt.HalfWidth) profile = Math.Max(profile, 1 - (distance / belt.HalfWidth));
        }

        foreach (DesignPeak peak in Peaks) profile = Math.Max(profile, peak.Profile(x, z));

        return (crest, profile);
    }

    /// <summary>
    /// How much of a pass's dip reaches a point: a notch through the belt it crosses, narrow along the
    /// belt (its radius) and running right across it, so the way through is a valley, not a crater.
    /// </summary>
    internal double PassNear(DesignPass pass, double x, double z)
    {
        (double along, double across, double halfWidth) = Belts.Select(belt => belt.Frame(pass.At[0], pass.At[1], x, z))
            .MinBy(frame => Math.Abs(frame.Across) < frame.HalfWidth * PassThrough ? Math.Abs(frame.Along) : double.PositiveInfinity);
        double reach = halfWidth * PassThrough;
        if (double.IsInfinity(along) || Math.Abs(across) >= reach) return 0;
        double notch = Math.Exp(-(along * along) / (pass.Radius * pass.Radius));
        double fade = 1 - Math.Pow(Math.Abs(across) / reach, 4);
        return notch * fade;
    }

    /// <summary>How far across its belt a pass's notch runs, in the belt's half-widths.</summary>
    private const double PassThrough = 1.5;

    /// <summary>The designed raise (positive) or lowering (negative) of the land at a point, as a share of its uplift.</summary>
    internal double AreaLift(double x, double z) => Areas.Where(area => area.Height is null).Sum(area => area.Lift * area.Weight(x, z));

    /// <summary>
    /// The uplift the areas with a height add at a point, as a share of the design's highest crest (like a
    /// belt's): each area's height (times its calibration gain) under its weight, roughened by ridged noise
    /// as far as it is rugged. Areas without a height only scale the plain's uplift (<see cref="AreaLift"/>).
    /// </summary>
    internal double AreaUplift(double x, double z, IReadOnlyList<double> gains, double highest, double ridges)
    {
        double uplift = 0;
        for (int a = 0; a < Areas.Count; a++)
        {
            DesignArea area = Areas[a];
            if (area.Height is not double height) continue;
            double rugged = 1 - area.Ruggedness + (area.Ruggedness * ridges);
            uplift = Math.Max(uplift, height * gains[a] / highest * area.Weight(x, z) * rugged);
        }

        return uplift;
    }

    /// <summary>How rugged the land is at a point from the areas over it (0 to 1): rugged areas are harder rock, like belts.</summary>
    internal double Ruggedness(double x, double z) => Areas.Select(area => area.Ruggedness * area.Weight(x, z)).DefaultIfEmpty(0).Max();

    /// <summary>
    /// The rock the design's areas ask for at a point (#11227): the kind of the area that weighs most there among those
    /// that ask for one, and its weight (0 where none does).
    /// </summary>
    internal (RockKind Kind, double Weight) RockTendency(double x, double z)
    {
        (RockKind Kind, double Weight) best = (RockKind.Shale, 0);
        foreach (DesignArea area in Areas)
        {
            if (area.AskedRock is not RockKind kind) continue;
            double weight = area.Weight(x, z);
            if (weight > best.Weight) best = (kind, weight);
        }

        return best;
    }

    /// <summary>How much drier (positive) or wetter (negative) the design's areas ask a point to be (#11227), -1 to 1.</summary>
    internal double DrynessAt(double x, double z) => Math.Clamp(Areas.Sum(area => area.Dryness * area.Weight(x, z)), -1, 1);

    /// <summary>How strongly the design's areas mark a point as a landform (#11227), 0 to 1: the heaviest area asking for it.</summary>
    internal double LandformAt(double x, double z, DesignLandform landform) =>
        Areas.Where(area => area.AskedLandform == landform).Select(area => area.Weight(x, z)).DefaultIfEmpty(0).Max();

    /// <summary>The highest anything in the design asks for: a belt's crest or an area's height, in metres.</summary>
    internal double HighestAsked => Math.Max(HighestCrest, Areas.Select(area => area.Height ?? 0).DefaultIfEmpty(0).Max());
}

/// <summary>A land area as a closed outline of [x, z] points. A forbidden area is beyond the playable bounds (#9817).</summary>
internal sealed record DesignLand
{
    public string Name { get; init; } = "";

    public bool Forbidden { get; init; }

    public IReadOnlyList<double[]> Points { get; init; } = [];

    internal double SignedDistance(double x, double z)
    {
        double nearest = double.PositiveInfinity;
        bool inside = false;
        for (int i = 0, j = Points.Count - 1; i < Points.Count; j = i++)
        {
            double[] a = Points[j], b = Points[i];
            nearest = Math.Min(nearest, DesignGeometry.SegmentDistance(x, z, a, b, out _));
            if ((b[1] > z) != (a[1] > z) && x < ((a[0] - b[0]) * (z - b[1]) / (a[1] - b[1])) + b[0]) inside = !inside;
        }

        return inside ? nearest : -nearest;
    }
}

/// <summary>A mountain belt: a line of [x, z, crest metres] points, its half-width, and how sharply its cross-section peaks (1 a dome, more a ridge).</summary>
internal sealed record DesignBelt
{
    public string Name { get; init; } = "";

    public IReadOnlyList<double[]> Points { get; init; } = [];

    public double HalfWidth { get; init; } = 0.05;

    public double Sharpness { get; init; } = 1.5;

    /// <summary>How broken the belt is (0 a smooth ridge, 1 peaks and saddles all along it): the share of its uplift the ridged noise varies.</summary>
    public double Ruggedness { get; init; } = 0.5;

    /// <summary>
    /// A point's place relative to another point on the belt (a pass): how far along the belt's line from
    /// it, and how far across, using the direction of the belt's segment nearest the pass.
    /// </summary>
    internal (double Along, double Across, double HalfWidth) Frame(double fromX, double fromZ, double x, double z)
    {
        int nearest = 1;
        double best = double.PositiveInfinity;
        for (int i = 1; i < Points.Count; i++)
        {
            double d = DesignGeometry.SegmentDistance(fromX, fromZ, Points[i - 1], Points[i], out _);
            if (d < best) (best, nearest) = (d, i);
        }

        if (best > HalfWidth) return (double.PositiveInfinity, double.PositiveInfinity, HalfWidth);
        double ex = Points[nearest][0] - Points[nearest - 1][0], ez = Points[nearest][1] - Points[nearest - 1][1];
        double length = Math.Sqrt((ex * ex) + (ez * ez));
        (ex, ez) = (ex / length, ez / length);
        double dx = x - fromX, dz = z - fromZ;
        return ((dx * ex) + (dz * ez), (dx * -ez) + (dz * ex), HalfWidth);
    }

    /// <summary>The distance to the belt's line and the crest height there, interpolated along the segment.</summary>
    internal (double Distance, double Crest) Nearest(double x, double z)
    {
        (double Distance, double Crest) best = (double.PositiveInfinity, 0);
        for (int i = 1; i < Points.Count; i++)
        {
            double[] a = Points[i - 1], b = Points[i];
            double distance = DesignGeometry.SegmentDistance(x, z, a, b, out double t);
            if (distance < best.Distance) best = (distance, a[2] + ((b[2] - a[2]) * t));
        }

        return best;
    }
}

/// <summary>The kinds of peak a design may ask for (#11255). Append only.</summary>
internal enum DesignPeakKind
{
    /// <summary>A summit on a range: its natural highest ground, standing above the crest line.</summary>
    Range,

    /// <summary>
    /// A mountain built over a buried ancient tower: it stands apart from the ranges' highest ground, over gentler land,
    /// and its crown is the tower's exposed top (#11254 builds the interior).
    /// </summary>
    AncientTower,
}

/// <summary>
/// A peak (#11255): a summit of a height (metres) at a point, its uplift easing out over its radius (map units). Its
/// flanks are concave by <see cref="Flank"/> (1 a smooth hill, more a cone rising steeply from broad, gentle skirts),
/// broken by ridged noise as far as it is rugged. Calibrated like a belt, by its summit.
/// </summary>
internal sealed record DesignPeak
{
    public string Name { get; init; } = "";

    public string Kind { get; init; } = nameof(DesignPeakKind.Range);

    public double[] At { get; init; } = [0, 0];

    public double Height { get; init; }

    public double Radius { get; init; } = 0.04;

    public double Flank { get; init; } = 1;

    public double Ruggedness { get; init; } = 0.6;

    internal DesignPeakKind AskedKind => Enum.Parse<DesignPeakKind>(Kind);

    /// <summary>The peak's uplift profile at a point: 1 at its summit, easing to 0 at its radius.</summary>
    internal double Profile(double x, double z)
    {
        double dx = x - At[0], dz = z - At[1];
        double s = Math.Sqrt((dx * dx) + (dz * dz)) / Radius;
        return s >= 1 ? 0 : Math.Pow(1 - WorldMap.Smooth(s), Flank);
    }
}

/// <summary>A pass: where a belt's crest dips by a share (<see cref="Depth"/>, 0 to 1) over a radius.</summary>
internal sealed record DesignPass
{
    public string Name { get; init; } = "";

    public double[] At { get; init; } = [0, 0];

    public double Radius { get; init; } = 0.02;

    public double Depth { get; init; } = 0.6;

    /// <summary>
    /// A gorge (#11255): a water gap right through its range, where a river leaves high country, rather than a way over the
    /// range toward the frontier. It notches and softens the range as a pass does.
    /// </summary>
    public bool Gorge { get; init; }

    /// <summary>The saddle the pass asks for: its belt's crest there, less its depth, in metres.</summary>
    internal double Saddle(ContinentDesign design) => design.Crest(At[0], At[1], passGains: [.. design.Passes.Select(_ => 0.0)]) * (1 - Depth);
}

/// <summary>An upland (positive lift) or basin (negative) about a point: a share of uplift added or taken, easing out over its radius.</summary>
internal sealed record DesignArea
{
    public string Name { get; init; } = "";

    public double[] At { get; init; } = [0, 0];

    public double Radius { get; init; } = 0.1;

    /// <summary>A share of the plain's uplift added (positive) or taken (negative), for an area without a <see cref="Height"/>.</summary>
    public double Lift { get; init; }

    /// <summary>
    /// The height the area's land reaches, in metres (its higher ground: the 90th percentile of its core),
    /// calibrated like a belt's crest. Null leaves the area a plain <see cref="Lift"/>.
    /// </summary>
    public double? Height { get; init; }

    /// <summary>How mountainous the area is (0 a smooth plateau, 1 broken peaks and valleys): ridged noise and harder rock across it.</summary>
    public double Ruggedness { get; init; }

    /// <summary>
    /// The rock the area is made of (#11227): a <see cref="WorldGen.RockKind"/> name, or null to leave the rock model's own.
    /// Across its weight the rock takes that kind's hardness (keeping some of its variation) and its solubility.
    /// </summary>
    public string? Rock { get; init; }

    /// <summary>
    /// How much drier (up to 1) or wetter (down to -1) the area is than its rain shadow alone makes it (#11227): the rain
    /// the climate gives it is scaled down or up across its weight, so its rivers, erosion and moisture all follow.
    /// </summary>
    public double Dryness { get; init; }

    /// <summary>A landform the area is (#11227), a <see cref="DesignLandform"/> name: what the generator and its readers may form there.</summary>
    public string? Landform { get; init; }

    internal RockKind? AskedRock => Rock is null ? null : Enum.Parse<RockKind>(Rock);

    internal DesignLandform? AskedLandform => Landform is null ? null : Enum.Parse<DesignLandform>(Landform);

    /// <summary>The area's weight at a point: whole across most of its radius, easing out at its edge.</summary>
    internal double Weight(double x, double z)
    {
        double dx = x - At[0], dz = z - At[1];
        double d2 = ((dx * dx) + (dz * dz)) / (Radius * Radius);
        // A height area is flat-topped (a plateau or massif); a plain lift eases from its middle.
        return Height is null ? Math.Exp(-d2) : Math.Exp(-(d2 * d2));
    }
}

/// <summary>The landforms a design area may be (#11227). Append only.</summary>
internal enum DesignLandform
{
    /// <summary>High, level country standing well above the land around it.</summary>
    Plateau,

    /// <summary>Country where rivers cut canyons into layered rock.</summary>
    CanyonCountry,
}

/// <summary>An area forced to land or sea, as a closed outline of [x, z] points.</summary>
internal sealed record DesignZone
{
    public string Name { get; init; } = "";

    public bool Land { get; init; }

    public IReadOnlyList<double[]> Points { get; init; } = [];
}

/// <summary>A design's climate: the bearing the cold lies toward, and the bearing the prevailing wind blows toward.</summary>
internal sealed record DesignClimate
{
    public double ColdToward { get; init; }

    public double WindToward { get; init; } = 90;

    /// <summary>A bearing as an angle in the map's (x, z) plane, where north is -z.</summary>
    internal static double Angle(double bearingDegrees)
    {
        double b = bearingDegrees * Math.PI / 180;
        return Math.Atan2(-Math.Cos(b), Math.Sin(b));
    }
}

/// <summary>A reserved site: somewhere the design places a named thing, such as the mountain hold at the neck (#9818, #9875).</summary>
internal sealed record DesignSite
{
    public string Name { get; init; } = "";

    public string Kind { get; init; } = "";

    public double[] At { get; init; } = [0, 0];
}

/// <summary>A designed lake (#9876): a basin of this radius (map units) and depth (metres) carved at a point.</summary>
internal sealed record DesignLake
{
    public string Name { get; init; } = "";

    public double[] At { get; init; } = [0, 0];

    public double Radius { get; init; } = 0.03;

    public double Depth { get; init; } = 40;
}

internal static class DesignGeometry
{
    /// <summary>Whether a point lies inside a closed outline (even-odd rule).</summary>
    internal static bool Inside(IReadOnlyList<double[]> points, double x, double z)
    {
        bool inside = false;
        for (int i = 0, j = points.Count - 1; i < points.Count; j = i++)
        {
            double[] a = points[j], b = points[i];
            if ((b[1] > z) != (a[1] > z) && x < ((a[0] - b[0]) * (z - b[1]) / (a[1] - b[1])) + b[0]) inside = !inside;
        }

        return inside;
    }

    /// <summary>The distance from a point to the segment a-b, and where along it the nearest point is (0 at a, 1 at b).</summary>
    internal static double SegmentDistance(double x, double z, double[] a, double[] b, out double t)
    {
        double ex = b[0] - a[0], ez = b[1] - a[1];
        double length = (ex * ex) + (ez * ez);
        t = length <= 0 ? 0 : Math.Clamp((((x - a[0]) * ex) + ((z - a[1]) * ez)) / length, 0, 1);
        double px = a[0] + (ex * t) - x, pz = a[1] + (ez * t) - z;
        return Math.Sqrt((px * px) + (pz * pz));
    }
}

/// <summary>A design's reserved site where it stands on a continent, in world metres.</summary>
internal sealed record PlacedSite(string Name, string Kind, double X, double Z);
