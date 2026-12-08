namespace CraftSurvive.Game.Modules.WorldGen;

/// <summary>
/// The settled land a design asks for (#11425; Patch 2026-12-06, board thread den-01M9270JZFYWH1DADH6P3Y4BWY): a settlement field
/// that says where people are, and each settlement kind's targets. The field is the density the design's areas give a point,
/// times how fit the land there is to live on, times a broad seeded clumping, so settled country comes in pockets with
/// empty country between and the wilderness stays wild. Kinds are chosen big to small, each needing at least its least field
/// value and keeping its spacing; their counts are targets, not guarantees. Positions are map units, as the rest of the design.
/// </summary>
internal sealed record DesignSettlements
{
    /// <summary>
    /// The density areas. Where areas of positive weight overlap the highest counts; an area of weight 0 empties its circle of
    /// every kind; an area that names <see cref="DesignSettlementArea.Kinds"/> counts for those kinds only.
    /// </summary>
    public IReadOnlyList<DesignSettlementArea> Areas { get; init; } = [];

    /// <summary>The density the great river's basin has, easing out with it (#11426): settlement grows along the trunk.</summary>
    public double GreatRiverWeight { get; init; }

    /// <summary>The density of land no area covers.</summary>
    public double Elsewhere { get; init; }

    /// <summary>The clumping's wavelength (map units): about how far across a pocket of settled country is.</summary>
    public double ClumpWavelength { get; init; } = 0.15;

    /// <summary>What is left of the field between pockets (0 to 1): the thin country a trading post may still take.</summary>
    public double ClumpFloor { get; init; } = 0.15;

    /// <summary>Above this height (m) the land is high country, which no kind settles; it thins over the quarter below.</summary>
    public double HighestGroundMetres { get; init; } = 1400;

    /// <summary>Each kind's targets, by its <see cref="SettlementKind"/> name.</summary>
    public IReadOnlyDictionary<string, DesignSettlementKind> Kinds { get; init; } = new Dictionary<string, DesignSettlementKind>();

    /// <summary>How trails run between the ports, towns and villages (#11454); none lays no trails.</summary>
    public DesignTrails? Trails { get; init; }

    /// <summary>A kind's targets, or none where the design leaves the kind out.</summary>
    internal DesignSettlementKind? Of(SettlementKind kind) => Kinds.GetValueOrDefault(kind.ToString());

    internal void Validate()
    {
        foreach (DesignSettlementArea area in Areas)
        {
            if (area.At.Length < 2 || area.Radius <= 0 || area.Weight is < 0 or > 1)
                throw new InvalidDataException($"Settlement area '{area.Name}' needs [x, z], a positive radius and a weight from 0 to 1.");
            foreach (string kind in area.Kinds)
                if (!Enum.TryParse<SettlementKind>(kind, ignoreCase: false, out _))
                    throw new InvalidDataException($"Settlement area '{area.Name}' names kind '{kind}': it must be one of {string.Join(", ", Enum.GetNames<SettlementKind>())}.");
        }

        if (ClumpWavelength <= 0 || ClumpFloor is < 0 or > 1 || HighestGroundMetres <= 0 || Elsewhere is < 0 or > 1 || GreatRiverWeight is < 0 or > 1)
            throw new InvalidDataException("The settlement field needs a positive clump wavelength and highest ground, and a clump floor and weights from 0 to 1.");
        Trails?.Validate();
        foreach ((string name, DesignSettlementKind kind) in Kinds)
        {
            if (!Enum.TryParse<SettlementKind>(name, ignoreCase: false, out _))
                throw new InvalidDataException($"Settlement kind '{name}' must be one of {string.Join(", ", Enum.GetNames<SettlementKind>())}.");
            if (kind.Count < 0 || kind.SpacingMetres < 0 || kind.LeastField is < 0 or > 1 || kind.MostField is < 0 or > 1 || kind.LeastField > kind.MostField
                || kind.WithinMetres.Length is not (0 or 2) || (kind.WithinMetres.Length == 2 && kind.WithinMetres[0] > kind.WithinMetres[1]))
                throw new InvalidDataException($"Settlement kind '{name}' needs a count and spacing of at least 0, least and most field values from 0 to 1 in order, and within as [least, most] metres or none.");
        }
    }
}

/// <summary>One density area: a circle whose weight is whole across most of its radius and eases out at its edge.</summary>
internal sealed record DesignSettlementArea
{
    public string Name { get; init; } = "";

    public double[] At { get; init; } = [0, 0];

    public double Radius { get; init; } = 0.1;

    public double Weight { get; init; }

    /// <summary>The kinds this area counts for; none means every kind.</summary>
    public IReadOnlyList<string> Kinds { get; init; } = [];

    /// <summary>The share of the radius the weight is whole across before it eases out.</summary>
    internal const double Core = 0.6;

    /// <summary>How much of the area covers a point (0 to 1).</summary>
    internal double Cover(double x, double z)
    {
        double d = Math.Sqrt(((x - At[0]) * (x - At[0])) + ((z - At[1]) * (z - At[1]))) / Radius;
        return d <= Core ? 1 : d >= 1 ? 0 : 1 - WorldMap.Smooth((d - Core) / (1 - Core));
    }

    internal bool CountsFor(SettlementKind kind) => Kinds.Count == 0 || Kinds.Contains(kind.ToString());
}

/// <summary>
/// One kind's targets: about how many, the least spacing from its own kind and every bigger kind (m), the field values it needs
/// (a trading post takes the thin edge, below its most), and for a kind that gathers about bigger ones, the band of distances
/// (m) from the nearest it must lie within.
/// </summary>
internal sealed record DesignSettlementKind
{
    public int Count { get; init; }

    public double SpacingMetres { get; init; }

    public double LeastField { get; init; }

    public double MostField { get; init; } = 1;

    /// <summary>[least, most] metres from the nearest bigger settlement it gathers about; none where it gathers about none.</summary>
    public double[] WithinMetres { get; init; } = [];

    /// <summary>For a trading post: the least distance from any port or town (m), so it serves where they don't.</summary>
    public double ClearOfTownsMetres { get; init; }
}

/// <summary>
/// How trails run (#11454; Patch 2026-12-06, board post den-01M95BSCJBWGKR0X0JCNS91APP): routes between the ports, towns and
/// villages along easy ground on the walked drainage's lattice, each step costed for its length, its slope, the river it crosses
/// and the canyon it enters, in metres of easy walking. A step along a trail already laid costs a share of that, so routes merge
/// and a few roads carry the traffic; where enough of them meet, a crossroads may become a village.
/// </summary>
internal sealed record DesignTrails
{
    /// <summary>The grade at which a step costs twice its length; the cost grows with the grade's square.</summary>
    public double GradeScale { get; init; } = 0.08;

    /// <summary>No trail climbs a step steeper than this grade.</summary>
    public double SteepestGrade { get; init; } = 0.35;

    /// <summary>A river carrying less than this (m³/s) is stepped over at no cost.</summary>
    public double StreamLeastFlow { get; init; } = 1;

    /// <summary>What crossing a stream costs (m).</summary>
    public double StreamMetres { get; init; } = 200;

    /// <summary>What crossing a canoe river where it runs gentle enough to ford costs (m).</summary>
    public double FordMetres { get; init; } = 600;

    /// <summary>What wading a canoe river elsewhere costs (m).</summary>
    public double WadeMetres { get; init; } = 4000;

    /// <summary>What crossing a boat river or the great river by a town's bridge costs (m); away from every port and town it can't be crossed.</summary>
    public double BridgeMetres { get; init; } = 1500;

    /// <summary>How far from a port or town its bridges reach (m).</summary>
    public double BridgeReachMetres { get; init; } = 4000;

    /// <summary>What a step into a canyon at least <see cref="CanyonLeastDepthMetres"/> deep costs (m), besides its slope.</summary>
    public double CanyonMetres { get; init; } = 3000;

    public double CanyonLeastDepthMetres { get; init; } = 10;

    /// <summary>The share of a step's cost left where a trail already runs (0 to 1): the lower, the more routes merge.</summary>
    public double TrodShare { get; init; } = 0.5;

    /// <summary>Each port and town is joined to this many of its nearest, besides the links that join them all.</summary>
    public int Links { get; init; } = 2;

    /// <summary>How many of the villages stand at crossroads rather than by rivers, at most.</summary>
    public int CrossroadsVillages { get; init; } = 6;

    /// <summary>The least number of trail arms that meet at a crossroads a village may take.</summary>
    public int CrossroadsArms { get; init; } = 3;

    internal void Validate()
    {
        if (GradeScale <= 0 || SteepestGrade <= 0 || StreamLeastFlow < 0 || StreamMetres < 0 || FordMetres < 0 || WadeMetres < 0 || BridgeMetres < 0
            || BridgeReachMetres < 0 || CanyonMetres < 0 || CanyonLeastDepthMetres < 0 || TrodShare is <= 0 or > 1 || Links < 0 || CrossroadsVillages < 0 || CrossroadsArms < 3)
            throw new InvalidDataException("Trails need a positive grade scale and steepest grade, costs of at least 0, a trod share above 0 and at most 1, and crossroads of at least three arms.");
    }
}
