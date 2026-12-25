namespace CraftSurvive.Game.Modules.WorldGen;

/// <summary>What a field grows (#11428): grain, root crops in rows, hay or pasture, or nothing this year (fallow). Append only.</summary>
internal enum CropKind : byte { Grain, Roots, Hay, Fallow }

/// <summary>What encloses a hinterland's fields (#11428), by the land at its seat. Append only.</summary>
internal enum FieldBoundary : byte { None, Hedge, Wall, Wattle }

/// <summary>What a point of farmland is on foot (#11428): not farmland, a field, its grass headland at the edge, or a field lane.</summary>
internal enum FarmGroundKind : byte { None, Field, Headland, Lane }

/// <summary>A point in the farming year (#11428), until the game has a calendar: the fields' phases follow it. Append only.</summary>
internal enum FarmSeason : byte { Spring, EarlySummer, LateSummer, Autumn, Winter }

/// <summary>Where a field's crop stands in its year (#11428): nothing showing, just sown, growing green, ripe, or cut to stubble.</summary>
internal enum CropPhase : byte { Bare, Sown, Green, Ripe, Stubble }

/// <summary>
/// The farming year (#11428): each crop's phase in each season, for the fields sown early and, a season behind them, those sown
/// late, so a summer's fields stand green and gold side by side; and the flora species that shows each crop in each phase.
/// </summary>
internal static class FarmCalendar
{
    /// <summary>The sowings a crop's fields fall into: early, and a season late.</summary>
    internal const int Sowings = 2;

    /// <summary>Each crop's phases through the year for the early sowing, by <see cref="FarmSeason"/>; winter shows nothing.</summary>
    private static readonly CropPhase[][] Early =
    [
        [CropPhase.Sown, CropPhase.Green, CropPhase.Ripe, CropPhase.Stubble, CropPhase.Bare],
        [CropPhase.Sown, CropPhase.Green, CropPhase.Green, CropPhase.Ripe, CropPhase.Bare],
        [CropPhase.Green, CropPhase.Ripe, CropPhase.Stubble, CropPhase.Green, CropPhase.Bare],
        [CropPhase.Green, CropPhase.Green, CropPhase.Green, CropPhase.Green, CropPhase.Bare],
    ];

    /// <summary>The flora species showing each crop in each phase but bare (by <see cref="CropPhase"/> less one).</summary>
    private static readonly string[][] Species =
    [
        ["grain-sown", "grain-green", "grain-ripe", "grain-stubble"],
        ["roots-young", "roots-green", "roots-ripe", "roots-young"],
        ["hay-cut", "hay-green", "hay-ripe", "hay-cut"],
        ["fallow-weeds", "fallow-weeds", "fallow-weeds", "fallow-weeds"],
    ];

    /// <summary>A crop's phase in a season for one sowing: the late sowing stands where the early one stood a season before, bare before spring.</summary>
    internal static CropPhase Phase(CropKind crop, FarmSeason season, int sowing) =>
        season == FarmSeason.Winter ? CropPhase.Bare
        : sowing == 0 ? Early[(int)crop][(int)season]
        : season == FarmSeason.Spring ? CropPhase.Bare : Early[(int)crop][(int)season - 1];

    /// <summary>The flora species that shows a crop in a phase, or none when it is bare.</summary>
    internal static string? SpeciesOf(CropKind crop, CropPhase phase) => phase == CropPhase.Bare ? null : Species[(int)crop][(int)phase - 1];

    /// <summary>Every species the calendar shows.</summary>
    internal static IEnumerable<string> AllSpecies => Species.SelectMany(names => names).Distinct();

    /// <summary>The hay stands in ricks on its meadow from the late-summer mowing until it is carted off in the winter (#11483).</summary>
    internal static bool Ricks(FarmSeason season) => season is FarmSeason.LateSummer or FarmSeason.Autumn;

    /// <summary>Which sowing a field falls into, drawn from its id.</summary>
    internal static int Sowing(FieldParcel field) => (int)((field.Id >> 29) % Sowings);
}

/// <summary>
/// One field (#11428): its stable id, what it grows, the band it lies in, and its corner and size in the warped frame it was cut in.
/// </summary>
internal readonly record struct FieldParcel(ulong Id, CropKind Crop, FarmBand Band, double MinX, double MinZ, double Width, double Depth)
{
    internal double CentreX => MinX + (Width / 2);

    internal double CentreZ => MinZ + (Depth / 2);
}

/// <summary>
/// The farmland on foot (#11428): the hinterlands' bands (<see cref="Farmland"/>) cut into fields and joined to their settlements
/// by field lanes. The country is cut into square blocks, each split again and again across its longer side until its pieces are
/// a field's size for the band at the block (small in the close band and the infield, large in the outfield), with the frame
/// warped a little so the fields' edges wander. Each field grows one crop, drawn from its id with the band's mix leaned by the
/// climate (hay where it is cool and wet, grain where it is warm), and its rows run down the slope. A grass headland runs round
/// the inside of every field's edge. Lanes run out from each settlement on a few wandering bearings to its outfield's edge, so
/// they lead back to it. A field only covers land its band farms, so the fields stop where the land turns poor. Pure, and safe on
/// workers.
/// </summary>
internal sealed class FarmFields
{
    /// <summary>The blocks the country is cut into (m), and the fewest metres a field is on its shorter side.</summary>
    private const double BlockMetres = 256, LeastSideMetres = 12;

    /// <summary>A split falls this share of the way along a side, give or take <see cref="SplitSway"/>.</summary>
    private const double SplitMiddle = 0.5, SplitSway = 0.18;

    /// <summary>A piece stops splitting once its longer side is within this share above the band's field size, drawn per piece.</summary>
    private const double StopSway = 0.45;

    /// <summary>The frame's warp: how far the fields' edges wander (m) and over how long a wave.</summary>
    private const double WarpMetres = 7, WarpWavelengthMetres = 90;

    /// <summary>Land rising less than this over a field's length counts as flat: its rows run along the field.</summary>
    private const double FlatGrade = 0.01;

    /// <summary>The slope is read this far either side of a field's middle (m).</summary>
    private const double SlopeProbeMetres = 20;

    /// <summary>A lane wanders off its bearing by up to this many radians, over waves this long (m).</summary>
    private const double LaneWanderRadians = 0.22, LaneWanderMetres = 900;

    /// <summary>How far the climate leans the crop mix: hay by moisture, grain by warmth.</summary>
    private const double HayLean = 1.2, GrainLean = 1.2;

    /// <summary>Blocks' field sizes and fields' crops and rows kept, at most this many of each.</summary>
    private const int CacheLimit = 16_384;

    private const ulong SplitSalt = 0xA24BAED4963EE407UL, WarpSalt = 0x9FB21C651E98DF25UL, CropSalt = 0xD6E8FEB86659FD93UL, LaneSalt = 0xC6BC279692B5C323UL,
        EncloseSalt = 0x8CB92BA72F3D8DD7UL, MeadowSalt = 0x2545F4914F6CDD1DUL;

    private readonly Farmland farmland;
    private readonly DesignFarmland design;
    private readonly Func<double, double, double> ground;
    private readonly Func<double, double, MapSample> climate;
    private readonly ulong seed;
    private readonly double[]?[] lanes;
    private readonly FieldBoundary[] boundaries;
    private readonly Func<double, double, MapSample> seatClimate;
    private readonly SharedCache<(long X, long Z), FarmBand> blockBands = new(CacheLimit);
    private readonly SharedCache<ulong, CropKind> crops = new(CacheLimit);
    private readonly SharedCache<ulong, (double X, double Z)> rows = new(CacheLimit);

    /// <param name="ground">The walked ground's height at a world point, for the rows' run down the slope.</param>
    /// <param name="climate">The map sample at a world point, for the crop mix.</param>
    /// <param name="seatClimate">The continent's own coarse sample at a settlement's seat, for its boundaries: cheap anywhere, as the walked one is not far from the player.</param>
    internal FarmFields(Farmland farmland, ulong seed, Func<double, double, double> ground, Func<double, double, MapSample> climate,
        Func<double, double, MapSample> seatClimate)
    {
        this.farmland = farmland;
        design = farmland.Design;
        this.ground = ground;
        this.climate = climate;
        this.seed = seed;
        lanes = new double[]?[farmland.Slots];
        boundaries = new FieldBoundary[farmland.Slots];
        this.seatClimate = seatClimate;
    }

    internal Farmland Farmland => farmland;

    /// <summary>What a world point is on foot, and the field it lies in (none on a lane or off the farmland).</summary>
    internal (FarmGroundKind Kind, FieldParcel? Field) At(double x, double z)
    {
        (FarmBand band, Hinterland? owner) = farmland.At(x, z);
        if (owner is null || band == FarmBand.None) return (FarmGroundKind.None, null);
        // A town's own ground, its grid and the apron about it, is the town's: the gardens and fields begin past it.
        if (owner.Settlement.Walked && owner.Settlement.Ground.Weight(x, z) > 0) return (FarmGroundKind.None, null);
        if (OnLane(owner, x, z)) return (FarmGroundKind.Lane, null);
        if (!Farmland.Farmed(band)) return (FarmGroundKind.None, null);
        FieldParcel field = FieldAt(x, z);
        (double wx, double wz) = Warp(x, z);
        double edge = Math.Min(Math.Min(wx - field.MinX, field.MinX + field.Width - wx), Math.Min(wz - field.MinZ, field.MinZ + field.Depth - wz));
        return (edge < design.HeadlandMetres ? FarmGroundKind.Headland : FarmGroundKind.Field, field);
    }

    /// <summary>
    /// What a world point is in a known field: <see cref="FarmGroundKind.Field"/> or its headland where it lies in that field and
    /// <see cref="At"/> would say so, else <see cref="FarmGroundKind.None"/> (off the field, on a lane or off the farmland). The
    /// same answer as <see cref="At"/> for that field, without cutting the country again: for placing many points in one field.
    /// </summary>
    internal FarmGroundKind KindIn(FieldParcel field, double x, double z)
    {
        (double wx, double wz) = Warp(x, z);
        double edge = Math.Min(Math.Min(wx - field.MinX, field.MinX + field.Width - wx), Math.Min(wz - field.MinZ, field.MinZ + field.Depth - wz));
        if (edge < 0) return FarmGroundKind.None;
        (FarmBand band, Hinterland? owner) = farmland.At(x, z);
        if (owner is null || !Farmland.Farmed(band)) return FarmGroundKind.None;
        if (owner.Settlement.Walked && owner.Settlement.Ground.Weight(x, z) > 0) return FarmGroundKind.None;
        if (OnLane(owner, x, z)) return FarmGroundKind.None;
        return edge < design.HeadlandMetres ? FarmGroundKind.Headland : FarmGroundKind.Field;
    }

    /// <summary>The field a world point would lie in, whether or not its band farms it there.</summary>
    internal FieldParcel FieldAt(double x, double z)
    {
        (double wx, double wz) = Warp(x, z);
        long bx = (long)Math.Floor(wx / BlockMetres), bz = (long)Math.Floor(wz / BlockMetres);
        double minX = bx * BlockMetres, minZ = bz * BlockMetres, width = BlockMetres, depth = BlockMetres;
        FarmBand band = BlockBand(bx, bz);

        double size = band switch
        {
            FarmBand.Close => design.CloseFieldMetres,
            FarmBand.Infield => design.InfieldFieldMetres,
            _ => design.OutfieldFieldMetres,
        };
        ulong id = TerrainRecipe.CoordinateHash(seed ^ SplitSalt, bx, bz);
        while (true)
        {
            double longer = Math.Max(width, depth);
            if (longer <= size * (1 + (StopSway * TerrainRecipe.HashUnit(id))) || Math.Min(width, depth) < 2 * LeastSideMetres) break;
            double share = SplitMiddle + (SplitSway * ((2 * TerrainRecipe.HashUnit(System.Numerics.BitOperations.RotateRight(id, 7))) - 1));
            bool across = width >= depth;
            double cut = (across ? width : depth) * share;
            bool first = across ? wx < minX + cut : wz < minZ + cut;
            if (across)
            {
                if (first) width = cut;
                else { minX += cut; width -= cut; }
            }
            else
            {
                if (first) depth = cut;
                else { minZ += cut; depth -= cut; }
            }

            id = TerrainRecipe.CoordinateHash(id, first ? 1 : 2, across ? 1 : 2);
        }

        if (!crops.TryGetValue(id, out CropKind crop))
        {
            // A field whose middle lies on a floodplain is water meadow by a share, mown for hay; the rest is ploughed as on drier land.
            (double mx, double mz) = Unwarp(minX + (width / 2), minZ + (depth / 2));
            crop = farmland.MeadowAt(mx, mz) && TerrainRecipe.HashUnit(TerrainRecipe.CoordinateHash(seed ^ MeadowSalt, (long)id, (long)(id >> 32))) < design.MeadowHayShare
                ? CropKind.Hay : Crop(id, band, climate(mx, mz));
            crops.Set(id, crop);
        }

        return new FieldParcel(id, crop, band, minX, minZ, width, depth);
    }

    /// <summary>A block's field size, from the most closely farmed band at its middle or its quarters: a block the infield touches is cut small.</summary>
    private FarmBand BlockBand(long bx, long bz)
    {
        if (blockBands.TryGetValue((bx, bz), out FarmBand known)) return known;
        FarmBand band = FarmBand.None;
        foreach ((double qx, double qz) in BlockProbes)
        {
            FarmBand at = farmland.At((bx + qx) * BlockMetres, (bz + qz) * BlockMetres).Band;
            if (Farmland.Farmed(at) && (band == FarmBand.None || at < band)) band = at;
        }

        if (band == FarmBand.None) band = FarmBand.Outfield;
        blockBands.Set((bx, bz), band);
        return band;
    }

    private static readonly (double X, double Z)[] BlockProbes = [(0.5, 0.5), (0.25, 0.25), (0.75, 0.25), (0.25, 0.75), (0.75, 0.75)];

    /// <summary>The crop a field grows: its band's mix leaned by the climate, drawn from its id.</summary>
    internal CropKind Crop(ulong id, FarmBand band, MapSample here)
    {
        double[] mix = band == FarmBand.Outfield ? design.OutfieldCrops : design.InfieldCrops;
        double cool = Math.Clamp(1 - here.Temperature, 0, 1), wet = Math.Clamp(here.Moisture, 0, 1), warm = Math.Clamp(here.Temperature, 0, 1);
        double[] weights =
        [
            mix[(int)CropKind.Grain] * (1 + (GrainLean * (warm - 0.5))),
            mix[(int)CropKind.Roots],
            mix[(int)CropKind.Hay] * (1 + (HayLean * (((cool + wet) / 2) - 0.5))),
            mix[(int)CropKind.Fallow],
        ];
        double pick = TerrainRecipe.HashUnit(TerrainRecipe.CoordinateHash(seed ^ CropSalt, (long)id, (long)(id >> 32))) * weights.Sum();
        for (int k = 0; k < weights.Length; k++)
        {
            if (pick < weights[k]) return (CropKind)k;
            pick -= weights[k];
        }

        return CropKind.Fallow;
    }

    /// <summary>A hinterland's lanes (#11428), worked out when first asked for: bearings evenly round it, the whole turned by a draw from its key.</summary>
    private double[] LanesOf(Hinterland owner)
    {
        if (Volatile.Read(ref lanes[owner.Index]) is double[] known) return known;
        int count = design.Of(owner.Settlement.Kind)?.Lanes ?? 0;
        double turn = TerrainRecipe.HashUnit(Key(LaneSalt, owner.Settlement.Key)) * Math.Tau;
        double[] bearings = [.. Enumerable.Range(0, count).Select(i => turn + (Math.Tau * i / count))];
        Volatile.Write(ref lanes[owner.Index], bearings);
        return bearings;
    }

    /// <summary>Whether a point lies on one of a hinterland's field lanes, from just past its close gardens to its outfield's edge.</summary>
    internal bool OnLane(Hinterland owner, double x, double z)
    {
        double dx = x - owner.Settlement.X, dz = z - owner.Settlement.Z, r = Math.Sqrt((dx * dx) + (dz * dz));
        if (r < owner.CloseMetres || r > owner.OutfieldMetres) return false;
        double bearing = Math.Atan2(dz, dx);
        foreach (double lane in LanesOf(owner))
        {
            double wander = LaneWanderRadians * MapNoise.Gradient(seed ^ LaneSalt ^ (ulong)owner.Index, r / LaneWanderMetres, lane);
            double off = Math.IEEERemainder(bearing - (lane + wander), Math.Tau);
            if (Math.Abs(off) < Math.PI / 2 && r * Math.Abs(Math.Sin(off)) <= design.LaneHalfMetres) return true;
        }

        return false;
    }

    /// <summary>The way a field's rows run (a unit vector): down the slope across its middle, or along its length where the land is flat.</summary>
    internal (double X, double Z) Rows(FieldParcel field)
    {
        if (rows.TryGetValue(field.Id, out (double X, double Z) known)) return known;
        double cx = field.CentreX, cz = field.CentreZ;
        double gx = (ground(cx + SlopeProbeMetres, cz) - ground(cx - SlopeProbeMetres, cz)) / (2 * SlopeProbeMetres);
        double gz = (ground(cx, cz + SlopeProbeMetres) - ground(cx, cz - SlopeProbeMetres)) / (2 * SlopeProbeMetres);
        double grade = Math.Sqrt((gx * gx) + (gz * gz));
        (double X, double Z) run = grade >= FlatGrade ? (gx / grade, gz / grade) : field.Width >= field.Depth ? (1, 0) : (0, 1);
        rows.Set(field.Id, run);
        return run;
    }

    /// <summary>How cleared of wild growth a world point is (0 to 1): fields, headlands and lanes wholly, the rest of the scrub by half.</summary>
    internal double Cleared(double x, double z)
    {
        (FarmBand band, Hinterland? owner) = farmland.At(x, z);
        return owner is null || band == FarmBand.None ? 0 : band != FarmBand.Scrub || OnLane(owner, x, z) ? 1 : ScrubCleared;
    }

    /// <summary>The share of the wild growth scrub clears: it stands half open.</summary>
    internal const double ScrubCleared = 0.5;

    /// <summary>Whether a column's topsoil is worked to earth: a lane, or a field of grain, root crops or fallow (hay and pasture stay grass).</summary>
    internal bool Tilled(double x, double z) => At(x, z) switch
    {
        (FarmGroundKind.Lane, _) => true,
        (FarmGroundKind.Field, FieldParcel field) => field.Crop != CropKind.Hay,
        _ => false,
    };

    /// <summary>What encloses a hinterland's fields.</summary>
    internal FieldBoundary BoundaryOf(Hinterland owner)
    {
        // Read on first use (a race only reads the same answer twice).
        FieldBoundary known = boundaries[owner.Index];
        if (known != FieldBoundary.None) return known;
        MapSample seat = seatClimate(owner.Settlement.X, owner.Settlement.Z);
        known = seat.Rock >= design.WallRock || seat.Temperature < design.WallColdTemperature ? FieldBoundary.Wall
            : seat.Moisture >= design.HedgeMoisture ? FieldBoundary.Hedge : FieldBoundary.Wattle;
        boundaries[owner.Index] = known;
        return known;
    }

    /// <summary>Whether a field is enclosed: every one in the close band and the infield, a share of the outfield's, drawn from its id.</summary>
    internal bool Enclosed(FieldParcel field) => field.Band != FarmBand.Outfield
        || TerrainRecipe.HashUnit(TerrainRecipe.CoordinateHash(seed ^ EncloseSalt, (long)field.Id, (long)(field.Id >> 32))) < design.OutfieldEnclosedShare;

    /// <summary>The world point a point of the warped frame comes from (the warp is gentle, so a few steps find it).</summary>
    internal (double X, double Z) Unwarp(double wx, double wz)
    {
        (double x, double z) = (wx, wz);
        for (int step = 0; step < UnwarpSteps; step++)
        {
            (double fx, double fz) = Warp(x, z);
            x += wx - fx;
            z += wz - fz;
        }

        return (x, z);
    }

    private const int UnwarpSteps = 6;

    /// <summary>The warped frame the fields are cut in.</summary>
    private (double X, double Z) Warp(double x, double z) =>
        (x + (WarpMetres * MapNoise.Gradient(seed ^ WarpSalt, x / WarpWavelengthMetres, z / WarpWavelengthMetres)),
         z + (WarpMetres * MapNoise.Gradient((seed ^ WarpSalt) + 1, x / WarpWavelengthMetres, z / WarpWavelengthMetres)));

    private static ulong Key(ulong salt, string key)
    {
        ulong hash = salt;
        foreach (char c in key) hash = TerrainRecipe.CoordinateHash(hash, c, 0);
        return hash;
    }
}
