using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace CraftSurvive.Game.Modules.WorldGen;

internal sealed partial record ContinentDesign
{
    private static readonly ConditionalWeakTable<ContinentDesign, CachedSettlements> ParsedSettlements = new();

    private sealed class CachedSettlements(DesignSettlements? value)
    {
        internal DesignSettlements? Value { get; } = value;
    }

    /// <summary>The settled land (#11425): the settlement field and each kind's targets; none leaves the ports and towns as they were.</summary>
    [JsonIgnore]
    internal DesignSettlements? Settlements
    {
        get => ParsedSettlements.GetValue(this, static design => new(DesignSettlements.FromPayload(design.SettlementsPayload))).Value;
        init
        {
            SettlementsPayload = value is null ? null : JsonSerializer.SerializeToElement(value, Json);
            ParsedSettlements.AddOrUpdate(this, new(value));
        }
    }
}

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

    /// <summary>How far each kind farms the land about it (#11428); none lays no farmland.</summary>
    public DesignFarmland? Farmland { get; init; }

    /// <summary>A kind's targets, or none where the design leaves the kind out.</summary>
    internal DesignSettlementKind? Of(SettlementKind kind) => Kinds.GetValueOrDefault(kind.ToString());

    /// <summary>Deserializes a raw JSON settlement payload carried on <see cref="ContinentDesign.SettlementsPayload"/>.</summary>
    internal static DesignSettlements? FromPayload(JsonElement? payload)
    {
        if (payload is not JsonElement element || element.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined) return null;
        return element.Deserialize<DesignSettlements>(ContinentDesign.Json)
            ?? throw new InvalidDataException("An empty settlements block.");
    }

    /// <summary>Deserializes and validates a raw JSON settlement payload (registered onto <see cref="ContinentDesign.ValidateSettlementsPayload"/>).</summary>
    internal static void ValidatePayload(JsonElement payload) => FromPayload(payload)?.Validate();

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
        Farmland?.Validate();
        foreach ((string name, DesignSettlementKind kind) in Kinds)
        {
            if (!Enum.TryParse<SettlementKind>(name, ignoreCase: false, out _))
                throw new InvalidDataException($"Settlement kind '{name}' must be one of {string.Join(", ", Enum.GetNames<SettlementKind>())}.");
            if (kind.Count < 0 || kind.SpacingMetres < 0 || kind.LeastField is < 0 or > 1 || kind.MostField is < 0 or > 1 || kind.LeastField > kind.MostField
                || kind.WithinMetres.Length is not (0 or 2) || (kind.WithinMetres.Length == 2 && kind.WithinMetres[0] > kind.WithinMetres[1])
                || kind.RiverSetbackMetres < 0 || !Enum.IsDefined(kind.Farmland))
                throw new InvalidDataException($"Settlement kind '{name}' needs a count and spacing of at least 0, least and most field values from 0 to 1 in order, within as [least, most] metres or none, a river setback of at least 0 and farmland Always, Optional or Never.");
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

    /// <summary>
    /// Whether the kind is farmed (#11482): Always, Never, or Optional, farmed only where the farmstead field where it stands
    /// reaches the farmstead's least.
    /// </summary>
    [JsonConverter(typeof(JsonStringEnumConverter<SettlementFarmland>))]
    public SettlementFarmland Farmland { get; init; } = SettlementFarmland.Always;

    /// <summary>For a hamlet off the trails (#11482): the least distance from a canoe-navigable river or lake (m).</summary>
    public double RiverSetbackMetres { get; init; }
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

/// <summary>
/// The farmland about the settlements (#11428; Patch 2026-12-06, board thread den-01M9270JZFYWH1DADH6P3Y4BWY): each farmed kind's
/// hinterland in three bands, gardens close about it, an infield of smaller fields to about a kilometre and an outfield of
/// countryside-scale fields beyond, fraying into scrub and then the wild. A band's reach is measured as the cost of walking out
/// over the land (m of easy walking), so it runs along flat valleys and river flats and stops short on hills and across rivers;
/// only land good enough to farm (flat, not too cold or dry; a floodplain often as water meadow) is farmed within it.
/// </summary>
internal sealed record DesignFarmland
{
    /// <summary>Each farmed kind's bands, by its <see cref="SettlementKind"/> name; a kind left out has no farmland.</summary>
    public IReadOnlyDictionary<string, DesignFarmedKind> Kinds { get; init; } = new Dictionary<string, DesignFarmedKind>();

    /// <summary>The grade at which a step out costs twice its length; the cost grows with the grade's square.</summary>
    public double GradeScale { get; init; } = 0.06;

    /// <summary>What a step onto land too poor to farm costs besides its length (m), so the fields go round it.</summary>
    public double PoorLandMetres { get; init; } = 250;

    /// <summary>What crossing a canoe river costs (m), and a boat river or the great river.</summary>
    public double RiverMetres { get; init; } = 600;

    public double BigRiverMetres { get; init; } = 2500;

    /// <summary>Land is wholly flat to farm up to this grade and too steep from that one.</summary>
    public double FlatGrade { get; init; } = 0.03;

    public double SteepGrade { get; init; } = 0.15;

    /// <summary>Moisture (0 to 1) below which land is too dry to farm, and from which it is whole.</summary>
    public double DryMoisture { get; init; } = 0.1;

    public double MoistMoisture { get; init; } = 0.3;

    /// <summary>Temperature (0 polar to 1 tropical) below which land is too cold to farm, and from which it is whole.</summary>
    public double ColdTemperature { get; init; } = 0.15;

    public double MildTemperature { get; init; } = 0.3;

    /// <summary>The least land quality (0 to 1) a field is laid on.</summary>
    public double LeastQuality { get; init; } = 0.35;

    /// <summary>The outer share of the outfield's reach over which its fields fray into scrub.</summary>
    public double FrayShare { get; init; } = 0.35;

    /// <summary>How far past the outfield (a share of its reach) scrub runs before the wild.</summary>
    public double ScrubShare { get; init; } = 0.25;

    /// <summary>About how wide the fraying's patches are (m).</summary>
    public double FrayWavelengthMetres { get; init; } = 700;

    /// <summary>About how long a field is on its longer side (m) in the close band, the infield and the outfield: small and irregular near, large and open far.</summary>
    public double CloseFieldMetres { get; init; } = 24;

    public double InfieldFieldMetres { get; init; } = 55;

    public double OutfieldFieldMetres { get; init; } = 170;

    /// <summary>How wide the grass headland round the inside of a field's edge is (m), where its boundary stands.</summary>
    public double HeadlandMetres { get; init; } = 1.5;

    /// <summary>Half a field lane's width (m).</summary>
    public double LaneHalfMetres { get; init; } = 1.25;

    /// <summary>The crop mix in the close band and infield, and in the outfield: grain, root crops, hay or pasture, fallow, as weights the climate leans.</summary>
    public double[] InfieldCrops { get; init; } = [0.55, 0.25, 0.1, 0.1];

    public double[] OutfieldCrops { get; init; } = [0.35, 0.05, 0.4, 0.2];

    /// <summary>
    /// A hinterland's field boundaries, from the land at its seat: dry-stone walls where it is this rocky or colder than
    /// <see cref="WallColdTemperature"/>, hedgerows where it is at least <see cref="HedgeMoisture"/> moist, wattle fences elsewhere.
    /// </summary>
    public double WallRock { get; init; } = 0.25;

    public double WallColdTemperature { get; init; } = 0.3;

    public double HedgeMoisture { get; init; } = 0.45;

    /// <summary>The share of the fields on a river's floodplain mown for hay as water meadow; the rest are ploughed.</summary>
    public double MeadowHayShare { get; init; } = 0.5;

    /// <summary>The share of the outfield's fields enclosed; the close band's and the infield's all are.</summary>
    public double OutfieldEnclosedShare { get; init; } = 0.4;

    /// <summary>A kind's bands, or none where it has no farmland.</summary>
    internal DesignFarmedKind? Of(SettlementKind kind) => Kinds.GetValueOrDefault(kind.ToString());

    internal void Validate()
    {
        if (GradeScale <= 0 || PoorLandMetres < 0 || RiverMetres < 0 || BigRiverMetres < 0 || FlatGrade < 0 || SteepGrade <= FlatGrade
            || MoistMoisture <= DryMoisture || MildTemperature <= ColdTemperature || LeastQuality is < 0 or > 1 || FrayShare is < 0 or > 1
            || ScrubShare < 0 || FrayWavelengthMetres <= 0 || CloseFieldMetres <= 0 || InfieldFieldMetres <= 0 || OutfieldFieldMetres <= 0
            || HeadlandMetres < 0 || LaneHalfMetres < 0 || InfieldCrops.Length != 4 || OutfieldCrops.Length != 4
            || InfieldCrops.Any(w => w < 0) || OutfieldCrops.Any(w => w < 0) || InfieldCrops.Sum() <= 0 || OutfieldCrops.Sum() <= 0
            || OutfieldEnclosedShare is < 0 or > 1 || MeadowHayShare is < 0 or > 1)
            throw new InvalidDataException("Farmland needs a positive grade scale, fray wavelength and field sizes, costs, shares and widths of at least 0, a least quality from 0 to 1, its flat, moist and mild limits above its steep, dry and cold ones, and four crop weights a band, at least 0 and not all 0.");
        foreach ((string name, DesignFarmedKind kind) in Kinds)
        {
            if (!Enum.TryParse<SettlementKind>(name, ignoreCase: false, out _))
                throw new InvalidDataException($"Farmland kind '{name}' must be one of {string.Join(", ", Enum.GetNames<SettlementKind>())}.");
            if (kind.CloseMetres < 0 || kind.InfieldMetres < kind.CloseMetres || kind.OutfieldMetres.Length != 2
                || kind.OutfieldMetres[0] < kind.InfieldMetres || kind.OutfieldMetres[1] < kind.OutfieldMetres[0] || kind.Lanes < 0)
                throw new InvalidDataException($"Farmland kind '{name}' needs a share from 0 to 1, and close, infield and outfield ([least, most]) metres in order.");
        }
    }
}

/// <summary>
/// One farmed kind's bands: how far its close gardens
/// reach from its seat (m), and how far its infield and outfield reach (m of easy walking), the outfield's drawn from its key.
/// </summary>
internal sealed record DesignFarmedKind
{
    public double CloseMetres { get; init; }

    public double InfieldMetres { get; init; } = 1000;

    public double[] OutfieldMetres { get; init; } = [3000, 5000];

    /// <summary>How many field lanes run out from it to its outfield's edge.</summary>
    public int Lanes { get; init; } = 4;
}
