using System.Runtime.CompilerServices;

namespace CraftSurvive.Game.Modules.WorldGen;

/// <summary>
/// Where the frontier's people live (#9875; owner direction 2026-10-12): civilisation follows the
/// waterways. The start is a major sea port at the mouth of the great river, on the calm west coast; a
/// few towns spread up the rivers from it - where rivers meet and where boats and canoes must turn back -
/// spaced a few days apart, off the floodplain. The mountains are away from civilisation: the neck keeps
/// only its hold, a site its design reserves. Sites are a pure function of the map (nothing is saved).
/// </summary>
internal static class Settlements
{
    /// <summary>How many river towns, besides the port, where the design sets no count (#11425 sets it in the design's settled land).</summary>
    internal const int TownCount = 5;

    /// <summary>The least distance between any two ports and towns (m), a day or more on foot, where the design sets none.</summary>
    internal const double SpacingMetres = 25_000;

    /// <summary>How many river towns a design asks for: its settled land's town count (#11425), or <see cref="TownCount"/>.</summary>
    internal static int TownCountFor(ContinentDesign? design) => design?.Settlements?.Of(SettlementKind.Town)?.Count ?? TownCount;

    /// <summary>How far apart a design's ports and towns stand (m): its settled land's town spacing (#11425), or <see cref="SpacingMetres"/>.</summary>
    internal static double SpacingFor(ContinentDesign? design) => design?.Settlements?.Of(SettlementKind.Town)?.SpacingMetres ?? SpacingMetres;

    /// <summary>A port wants calm climate (temperature 0 polar to 1 tropical); a town avoids the frozen north.</summary>
    internal const double CalmCoolest = 0.4, CalmWarmest = 0.9;
    private const double TownCoolest = 0.2;

    /// <summary>Weights on a candidate's flow: the kind of place, and whether it can be reached from the sea by canoe.</summary>
    private const double ConfluenceWeight = 1, BoatHeadWeight = 0.8, CanoeHeadWeight = 0.5, HarbourWeight = 0.6, LakeOutletWeight = 1.2;
    private const double FromSeaWeight = 1.5;

    /// <summary>
    /// A port's shelter: one less its exposure, the mean fetch of open water from its mouth over every
    /// bearing as a share of this cap. Its
    /// flat land: the share of land within a few cells no steeper than a gentle gradient. The score is the
    /// flow, doubled at most for shelter, and taken down to a share of itself on broken ground.
    /// </summary>
    private const int ShelterBearings = 32;
    private const double OpenSeaMetres = 40_000;
    private const int FlatCells = 8;
    private const double FlatGradient = 0.03, ShelterWeight = 1, FlatFloor = 0.4;

    /// <summary>
    /// A settlement stands on dry ground off the floodplain within this many lattice cells of its candidate, or a cell past its
    /// river's floodplain where that reaches farther: a great river's floodplain is kilometres wide (#11426).
    /// </summary>
    private const int StandSearchCells = 8;
    private const double DryMetres = 1;

    /// <summary>How many lattice cells a settlement on a reach is looked for about its candidate.</summary>
    internal static int StandCells(WaterNetwork network, int reach) => Math.Max(StandSearchCells, network.FloodplainCells(network.Reaches[reach]) + 1);

    /// <summary>The farthest a settlement on a reach is chosen from its candidate on the water (m): the stand search's corner.</summary>
    internal static double StandReachMetres(WaterNetwork network, int reach) => StandCells(network, reach) * MapDrainage.Spacing * Math.Sqrt(2);

    /// <summary>How far past the river's half width its bank is taken to begin (m).</summary>
    private const double BankMarginMetres = 2;

    /// <summary>A town pad is read against the canyons on a grid of this step (m), out to its reach (#11247).</summary>
    private const double CanyonProbeMetres = 4;

    private const ulong NameSalt = 0x3C6EF372FE94F82BUL;

    private sealed record Seating(IReadOnlyList<Settlement> Towns, IReadOnlyList<Settlement> Unfit);

    private static readonly ConditionalWeakTable<WorldMap, Seating> Chosen = [];

    /// <summary>A designed continent's settlements, chosen once per map; none for a world without a design.</summary>
    internal static IReadOnlyList<Settlement> For(WorldMap map) => Seated(map).Towns;

    /// <summary>The sites chosen but passed over as too steep or too wet for even the least town grid (#11402, #11452), for the census.</summary>
    internal static IReadOnlyList<Settlement> PassedOver(WorldMap map) => Seated(map).Unfit;

    // A site its least grid would not fit: too steep, or under water (#11402, #11452).
    private static bool Unfit(Settlement settlement) => settlement.Ground.Grid.Fit is TownFit.Steep or TownFit.Wet;

    /// <summary>How far from a wet or steep site an inland farm or post looks for ground that keeps it (m, nearest first), and how
    /// many spots on each ring (#11453).</summary>
    private static readonly double[] NearRingsMetres = [40, 80, 120, 160];
    private const int NearRingSteps = 8;

    private static Seating Seated(WorldMap map) =>
        map.RegionFrame is null && map.Scale.Continental && ContinentDesign.For(map.Configuration.Size) is ContinentDesign design
            ? Chosen.GetValue(map, continent =>
            {
                Seater seater = new(continent);
                Settlement[] levelled = [.. Choose(continent, design, seater.Drainage).Select(settlement => seater.OnWater(settlement, TownGround.LeastBlocks))];
                return new Seating([.. levelled.Where(s => !Unfit(s))], [.. levelled.Where(Unfit)]);
            })
            : new([], []);

    private static readonly ConditionalWeakTable<WorldMap, Seating> WalkedChosen = [];

    /// <summary>Whether a kind is a farm (#11453), a farmstead or a hamlet of them: it stands inland on its site, never on a bank.</summary>
    internal static bool Farm(SettlementKind kind) => kind is SettlementKind.Farmstead or SettlementKind.Hamlet;

    /// <summary>
    /// Whether a kind stands back on its site where its bank is under water even for its least grid: a trading post (#11453) and a
    /// village (#11519), rather than being passed over.
    /// </summary>
    internal static bool StandsBack(SettlementKind kind) => kind is SettlementKind.TradingPost or SettlementKind.Village;

    /// <summary>
    /// The kinds of the settled land (#11425) the walked world builds on their ground: its further ports and its villages (#11452),
    /// and its hamlets, farmsteads and trading posts (#11453).
    /// </summary>
    internal static bool Walks(SettlementKind kind) =>
        kind is SettlementKind.Port or SettlementKind.Village or SettlementKind.Hamlet or SettlementKind.Farmstead or SettlementKind.TradingPost;

    /// <summary>
    /// Every settlement the walked world builds on its ground (#11452): the seated ports, towns and hold (<see cref="For"/>), then the
    /// settled land's further ports and its villages (<see cref="Walks"/>), each seated beside its water and levelled as a town is. A
    /// village's grid may drop to a single block (<see cref="TownGround.LeastVillageBlocks"/>), so none is too steep to stand; a
    /// crossroads village away from any water stands inland, its pad eased into the country on every side. None without a design.
    /// Every place seated to answer it, a few at a time (the census and the checks); the game asks <see cref="Walking"/> instead, for
    /// the places about where it is read (#11514).
    /// </summary>
    internal static IReadOnlyList<Settlement> Walked(WorldMap map) => WalkedSeating(map).Towns;

    /// <summary>Every site <see cref="Walked"/> passes over as too steep or too wet for its least grid (#11402, #11452), for the census.</summary>
    internal static IReadOnlyList<Settlement> WalkedPassedOver(WorldMap map) => WalkedSeating(map).Unfit;

    /// <summary>
    /// How many walked places are seated at once where many are asked for together (#11452): each reads the few region tiles about
    /// it. Eight since the farms and posts (#11453) more than quadrupled them: their seating then waits on cold tiles, which more
    /// readers share.
    /// </summary>
    private const int WalkedSeatingWorkers = 8;

    private static readonly ConditionalWeakTable<WorldMap, WalkedPlaces> WalkedLaid = [];

    /// <summary>
    /// Every place the walked world builds on its ground (#11514), each seated when first asked for rather than all at a world's start:
    /// the seated ports, towns and hold (<see cref="For"/>), then the settled land's places that <see cref="Walks"/>, each with the
    /// bound its seat keeps to. None without a design.
    /// </summary>
    internal static WalkedPlaces Walking(WorldMap map)
    {
        IReadOnlyList<Settlement> towns = For(map);
        if (towns.Count == 0) return WalkedPlaces.None;
        return WalkedLaid.GetValue(map, continent =>
        {
            Seater seater = new(continent);
            IReadOnlyList<Settlement> country = SettledLand.For(continent);
            List<WalkedPlace> places = [.. towns.Select(town => new WalkedPlace(town))];
            foreach (Settlement settlement in country.Where(settlement => Walks(settlement.Kind)))
            {
                double move = seater.MoveBound(settlement);
                double reach = move + TownGround.Stood(settlement.Kind, settlement.Key, 0, 0, 1, 0, 0).ReachMetres;
                places.Add(new WalkedPlace(settlement, move, reach, () => SeatWalked(seater, settlement, towns, country)));
            }

            return new WalkedPlaces(places);
        });
    }

    private static Seating WalkedSeating(WorldMap map)
    {
        WalkedPlaces places = Walking(map);
        if (places.All.Count == 0) return new([], []);
        return WalkedChosen.GetValue(map, _ =>
        {
            Settlement[] seated = places.SeatAll();
            return new Seating([.. seated.Where(s => !Unfit(s))], [.. PassedOver(map), .. seated.Where(Unfit)]);
        });
    }

    /// <summary>
    /// A walked place of the settled land seated on its ground (#11452, #11453): a pure function of the map and the place, reading the
    /// region tiles about it.
    /// </summary>
    private static Settlement SeatWalked(Seater seater, Settlement settlement, IReadOnlyList<Settlement> towns, IReadOnlyList<Settlement> country)
    {
        int least = TownGround.Blocks(settlement.Kind).Least;
        if (settlement.Reach >= 0 && !Farm(settlement.Kind))
        {
            // A trading post (#11453) or a village (#11519) whose bank is under water even for its one block stands back on its site
            // instead: a place's name seeds its plan, so a renamed list must not leave a village passed over.
            Settlement onWater = seater.OnWater(settlement, least);
            if (!StandsBack(settlement.Kind) || !Unfit(onWater)) return onWater;
        }

        // Inland (a crossroads village, #11454): the grid faces the place it gathers about, which its trail leads from. A farmstead
        // or a hamlet (#11453) stands on its own site in the fields, off the floodplain, whatever water it is near; it and a post or village
        // standing back move off a wet or steep site to the nearest ground that keeps them.
        Settlement? parent = towns.FirstOrDefault(town => town.Name == settlement.Parent) ?? country.FirstOrDefault(place => place.Name == settlement.Parent);
        (double X, double Z)? toward = parent is null ? null : (parent.X, parent.Z);
        return Farm(settlement.Kind) || settlement.Kind == SettlementKind.TradingPost || settlement.Reach >= 0
            ? seater.InlandNear(settlement, toward, least)
            : seater.Inland(settlement, toward, least);
    }

    /// <summary>
    /// The walked places of a continent (#11514), seated on first need, and the squares of the world each may reach into, so a point
    /// asks for the seats of only the few about it.
    /// </summary>
    internal sealed class WalkedPlaces
    {
        /// <summary>The side of a square the index keeps (m).</summary>
        private const double CellMetres = 1024;

        private readonly Dictionary<(long X, long Z), WalkedPlace[]> cells = [];

        internal static readonly WalkedPlaces None = new([]);

        internal WalkedPlaces(IReadOnlyList<WalkedPlace> places)
        {
            All = places;
            Dictionary<(long X, long Z), List<WalkedPlace>> reached = [];
            foreach (WalkedPlace place in places)
                foreach ((long X, long Z) cell in Cells(place.Site.X, place.Site.Z, place.ReachMetres))
                {
                    if (!reached.TryGetValue(cell, out List<WalkedPlace>? list)) reached[cell] = list = [];
                    list.Add(place);
                }

            foreach (((long X, long Z) cell, List<WalkedPlace> list) in reached) cells[cell] = [.. list];
        }

        /// <summary>Every walked place, the seated ports and towns first, then the settled land's in its order.</summary>
        internal IReadOnlyList<WalkedPlace> All { get; }

        /// <summary>The places whose seated pads may reach a point, in their order: none of them seated by asking.</summary>
        internal IEnumerable<WalkedPlace> Near(double x, double z) =>
            cells.TryGetValue((Cell(x), Cell(z)), out WalkedPlace[]? near)
                ? near.Where(place => Square(place.Site.X - x) + Square(place.Site.Z - z) <= Square(place.ReachMetres))
                : [];

        /// <summary>The places whose seated pads may reach within <paramref name="metres"/> of a point, in their order.</summary>
        internal IEnumerable<WalkedPlace> Within(double x, double z, double metres)
        {
            HashSet<WalkedPlace> seen = [];
            foreach ((long X, long Z) cell in Cells(x, z, metres))
                if (cells.TryGetValue(cell, out WalkedPlace[]? near))
                    foreach (WalkedPlace place in near)
                        if (Square(place.Site.X - x) + Square(place.Site.Z - z) <= Square(place.ReachMetres + metres)) seen.Add(place);
            return All.Where(seen.Contains);
        }

        /// <summary>Seats every place, a few at a time, as this thread would (#11452): what the census and the checks read.</summary>
        internal Settlement[] SeatAll() => Seat(All);

        /// <summary>Seats the places given, a few at a time, as this thread would, and returns their seats in order.</summary>
        internal static Settlement[] Seat(IEnumerable<WalkedPlace> places)
        {
            bool offUpdate = MapRegions.OffUpdate;
            return [.. places.AsParallel().AsOrdered().WithDegreeOfParallelism(WalkedSeatingWorkers)
                .Select(place => MapRegions.Carrying(offUpdate, () => place.Seated))];
        }

        private static IEnumerable<(long X, long Z)> Cells(double x, double z, double metres)
        {
            for (long cz = Cell(z - metres); cz <= Cell(z + metres); cz++)
                for (long cx = Cell(x - metres); cx <= Cell(x + metres); cx++)
                    yield return (cx, cz);
        }

        private static long Cell(double metres) => (long)Math.Floor(metres / CellMetres);
    }

    /// <summary>
    /// Walked town-pad placement operations injected by Layer 3 (<c>Walked/TownGround.cs</c>) so Layer 2 Macro compiles
    /// cleanly without the walked pad levelling, wheel-water, or apron-cliff implementation.
    /// </summary>
    internal sealed record TownPadOperations(
        Func<TownGround, Func<double, double, double>, double, int, Func<double, double, double>?, TownGround> Level,
        Func<TownGround, Func<double, double, double>, Func<double, double, double>, ulong> MeasureWheelWater,
        Func<TownGround, Func<double, double, double>, double> ApronStep);

    /// <summary>Default walked pad placement operations wired by Layer 3 (<c>Walked/WalkedDrainageHooks.cs</c>).</summary>
    internal static TownPadOperations? DefaultPadOperations { get; set; }

    /// <summary>
    /// Seats settlements on a continent's walked ground (#9895, #10004, #11402): beside their water on the measured shore, or inland,
    /// then each block of the grid on its own ground's level.
    /// </summary>
    private sealed class Seater
    {
        private readonly MapRegions regions;
        private readonly ulong seed;
        private readonly TownPadOperations? padOperations;

        internal Seater(WorldMap continent, TownPadOperations? padOperations = null)
        {
            regions = MapRegions.For(continent);
            Drainage = regions.Drainage;
            seed = continent.Configuration.GeographyNoiseSeed;
            this.padOperations = padOperations ?? DefaultPadOperations;
        }

        internal MapDrainage Drainage { get; }

        private ShoreSample Water(double x, double z)
        {
            MapSample sample = regions.Sample(x, z);
            double surface = WaterRules.Surface(sample);
            return new(surface > RegionalTerrain.NaturalGround(seed, sample, x, z), surface);
        }

        private double Natural(double x, double z) => RegionalTerrain.NaturalGround(seed, regions.Sample(x, z), x, z);

        // The walked water's surface at a point, standing water only where it is over the ground there (#11452).
        private double Surface(double x, double z) => WaterRules.Surface(regions.Sample(x, z));

        /// <summary>A settlement on its reach: stood on the measured bank, its pad a quay's height over the water and levelled.</summary>
        internal Settlement OnWater(Settlement settlement, int least)
        {
            IReadOnlyList<RiverPoint> course = Drainage.Shaped(settlement.Reach);
            Settlement measured = Seat(settlement, course, Water);
            // A measured seat a step off the estimate must still keep its pad off the deep canyons; where it does not, the
            // estimate the choice was checked on stands.
            Settlement seated = measured.ShoreMeasured && !ClearOfCanyons(Drainage.Canyons, measured.Ground) ? Seat(settlement, course) : measured;
            if (padOperations is null) return seated with { Walked = true };
            // Each block on its own ground's level (#11402); a site too steep for even the least grid is passed over.
            TownGround levelled = padOperations.Level(seated.Ground, Natural, seated.Ground.Height - TownGround.QuayMetres, least, Surface);
            // Where along its waterfront a mill's wheel would have water (#11487).
            return seated with { Ground = levelled with { WheelWater = padOperations.MeasureWheelWater(levelled, Natural, Surface) }, Walked = true };
        }

        /// <summary>
        /// The farthest a walked place's seat can stand from its site (m, #11514), its own point or its pad's middle: on its water, as
        /// far as the reach's nearest point, past it by the river's half width and the wet search, and back by the waterfront
        /// (<see cref="Seat"/>); inland near its site, out to the last ring (<see cref="InlandNear"/>); a crossroads village keeps its site.
        /// </summary>
        internal double MoveBound(Settlement settlement)
        {
            double inland = Farm(settlement.Kind) || settlement.Kind == SettlementKind.TradingPost || (StandsBack(settlement.Kind) && settlement.Reach >= 0) ? NearRingsMetres[^1] : 0;
            if (settlement.Reach < 0 || Farm(settlement.Kind)) return inland;
            (RiverPoint nearest, double distance) = Nearest(settlement, Drainage.Shaped(settlement.Reach));
            return Math.Max(inland, distance + nearest.HalfWidth + WetSearchMetres + TownGround.Waterfront);
        }

        /// <summary>
        /// A settlement with no water to stand by (#11452): its grid about its site, facing <paramref name="toward"/> (else +X), and
        /// levelled on the ground there with no water to keep over.
        /// </summary>
        internal Settlement Inland(Settlement settlement, (double X, double Z)? toward, int least) =>
            Inland(settlement, toward, least, settlement.X, settlement.Z);

        /// <summary>
        /// A settlement standing inland on its site (#11453), or, where that is under water or too steep for even its least grid or
        /// its pad meets a cliff past its edges (<c>TownGround.ApronStep</c>), on the nearest ground about it that keeps it:
        /// rings of <see cref="NearRingsMetres"/>, <see cref="NearRingSteps"/> spots each, nearest first. The settlement keeps its site;
        /// only its ground moves. Where no spot keeps it, it stands on its site as it can.
        /// </summary>
        internal Settlement InlandNear(Settlement settlement, (double X, double Z)? toward, int least)
        {
            bool Keeps(Settlement seated) => !Unfit(seated) && (padOperations is null || padOperations.ApronStep(seated.Ground, Natural) <= TownGround.StepMetres);
            Settlement stood = Inland(settlement, toward, least);
            if (Keeps(stood)) return stood;
            foreach (double ring in NearRingsMetres)
                for (int step = 0; step < NearRingSteps; step++)
                {
                    double angle = step * Math.Tau / NearRingSteps;
                    Settlement moved = Inland(settlement, toward, least, settlement.X + (ring * Math.Cos(angle)), settlement.Z + (ring * Math.Sin(angle)));
                    if (Keeps(moved)) return moved;
                }

            return stood;
        }

        private Settlement Inland(Settlement settlement, (double X, double Z)? toward, int least, double x, double z)
        {
            double facingX = 1, facingZ = 0;
            if (toward is (double tx, double tz) && Math.Sqrt(Square(tx - x) + Square(tz - z)) is double distance and > 1)
                (facingX, facingZ) = ((tx - x) / distance, (tz - z) / distance);
            TownGround stood = TownGround.Stood(settlement.Kind, settlement.Key, x, z, facingX, facingZ, Natural(x, z)) with { Inland = true };
            TownGround placed = padOperations is null ? stood : padOperations.Level(stood, Natural, double.NegativeInfinity, least, Surface);
            return settlement with { Ground = placed, Walked = true };
        }
    }

    /// <summary>Whether a point of the walked geography is under water, and the water surface over it (m).</summary>
    internal readonly record struct ShoreSample(bool Wet, double Surface);

    /// <summary>The step a shore is measured at (m), and how many halvings refine the waterline between a wet and a dry step.</summary>
    private const double ShoreStepMetres = 0.5;
    private const int ShoreRefinements = 6;

    /// <summary>How far past the river's half width, either way along the line across it, water is looked for (m).</summary>
    private const double WetSearchMetres = 24;

    /// <summary>The rings a town reads its shore's line on about its waterline (m, out to half a town block), and their samples.</summary>
    private static readonly double[] ShoreRings = [6, 11, 16];
    private const int ShoreRingSamples = 32;

    /// <summary>
    /// Stands a settlement beside its water (#9895; owner decision 2026-10-14). A settlement is chosen
    /// on dry ground off the floodplain, up to a few kilometres from the river or coast it serves; its
    /// town stands on the bank, facing across from the reach's nearest centre-line point. Its seat is a
    /// waterfront's width back from the bank and its pad a quay's height over that water. Which
    /// settlements exist, and their names and reaches, are unchanged.
    /// <para>
    /// Without <paramref name="water"/> the bank is estimated: the river's half width and a margin from its centre line, which is
    /// what candidates are weighed on. With it the bank is measured (#10004) on the walked geography: water is found on the line
    /// across the reach's nearest point, and from it the line is stepped back toward the site to the first dry ground. That
    /// waterline is where the drawn shore is, so the waterfront stands on it, turned square onto the shore read on rings about
    /// it, and the pad is a quay's height over the water measured there. Where no water is found on
    /// that line, or no dry ground before the site, the estimate stands.
    /// </para>
    /// </summary>
    internal static Settlement Seat(Settlement settlement, IReadOnlyList<RiverPoint> course, Func<double, double, ShoreSample>? water = null)
    {
        if (course.Count == 0) return settlement;
        (RiverPoint nearest, double distance) = Nearest(settlement, course);
        if (distance < 1) return settlement;
        // Toward the water: from the chosen site to the river's centre line.
        double facingX = (nearest.X - settlement.X) / distance, facingZ = (nearest.Z - settlement.Z) / distance;
        double bank = Math.Min(distance, nearest.HalfWidth + BankMarginMetres);
        double surface = nearest.Surface;
        (double X, double Z) front = (nearest.X - (facingX * bank), nearest.Z - (facingZ * bank));
        bool measured = false;
        if (water is not null && MeasureBank(water, nearest.X, nearest.Z, nearest.HalfWidth, facingX, facingZ, distance) is (double measuredBank, double measuredSurface))
        {
            (surface, measured) = (measuredSurface, true);
            front = (nearest.X - (facingX * measuredBank), nearest.Z - (facingZ * measuredBank));
            // The town turns square onto the drawn shore, wherever the reach's centre line crossed it from.
            if (ShoreFacing(water, front.X, front.Z) is (double shoreX, double shoreZ)) (facingX, facingZ) = (shoreX, shoreZ);
        }

        double seatX = front.X - (facingX * TownGround.Waterfront), seatZ = front.Z - (facingZ * TownGround.Waterfront);
        return settlement with
        {
            X = seatX,
            Z = seatZ,
            Ground = TownGround.Stood(settlement.Kind, settlement.Key, seatX, seatZ, facingX, facingZ, Math.Max(surface, GenerationConstants.WaterLevel) + TownGround.QuayMetres),
            ShoreMeasured = measured,
        };
    }

    /// <summary>The point of a reach's course nearest a settlement, and how far it lies; the course's first point where it has one only.</summary>
    private static (RiverPoint Nearest, double Distance) Nearest(Settlement settlement, IReadOnlyList<RiverPoint> course)
    {
        if (course.Count == 0) return (new(settlement.X, settlement.Z, 0, 0, 0), 0);
        RiverPoint nearest = course[0];
        double best = Square(settlement.X - nearest.X) + Square(settlement.Z - nearest.Z);
        for (int k = 0; k + 1 < course.Count; k++)
        {
            RiverPoint a = course[k], b = course[k + 1];
            double sx = b.X - a.X, sz = b.Z - a.Z, length = (sx * sx) + (sz * sz);
            double t = length == 0 ? 0 : Math.Clamp((((settlement.X - a.X) * sx) + ((settlement.Z - a.Z) * sz)) / length, 0, 1);
            double x = a.X + (sx * t), z = a.Z + (sz * t), squared = Square(settlement.X - x) + Square(settlement.Z - z);
            if (squared >= best) continue;
            best = squared;
            nearest = new(x, z, a.Surface + ((b.Surface - a.Surface) * t), a.HalfWidth + ((b.HalfWidth - a.HalfWidth) * t), a.Depth);
        }

        return (nearest, Math.Sqrt(best));
    }

    /// <summary>
    /// The facing square onto the drawn shore at a waterline point (#10004): toward the middle of the water on rings about it,
    /// which for a straight shore is exactly across it, however the reach's centre line runs. None where the rings find only
    /// water or only land.
    /// </summary>
    private static (double X, double Z)? ShoreFacing(Func<double, double, ShoreSample> water, double x, double z)
    {
        double sumX = 0, sumZ = 0;
        int wet = 0, samples = 0;
        for (int ring = 0; ring < ShoreRings.Length; ring++)
            for (int k = 0; k < ShoreRingSamples; k++, samples++)
            {
                // Each ring's samples are staggered a fraction of a step from the last, so the rings together read the shore's
                // bearing to within a couple of degrees, not half a step.
                double radius = ShoreRings[ring], angle = 2 * Math.PI * (k + ((double)ring / ShoreRings.Length)) / ShoreRingSamples;
                double ux = Math.Cos(angle), uz = Math.Sin(angle);
                if (!water(x + (ux * radius), z + (uz * radius)).Wet) continue;
                (sumX, sumZ, wet) = (sumX + ux, sumZ + uz, wet + 1);
            }

        double length = Math.Sqrt((sumX * sumX) + (sumZ * sumZ));
        return wet == 0 || wet == samples || length < 1e-6 ? null : (sumX / length, sumZ / length);
    }

    /// <summary>
    /// The measured bank (#10004): how far back from a point on the reach toward the site (m) the water meets dry ground, and the
    /// water surface there; none where the line across the reach finds no water, or no dry ground before the site.
    /// </summary>
    private static (double Bank, double Surface)? MeasureBank(Func<double, double, ShoreSample> water, double originX, double originZ, double halfWidth,
        double facingX, double facingZ, double distance)
    {
        // A point back from the origin toward the site by t (m); a negative t lies past it, on the far side.
        ShoreSample At(double t) => water(originX - (facingX * t), originZ - (facingZ * t));

        double? start = null;
        double reach = halfWidth + WetSearchMetres;
        for (double k = 0; k <= reach && start is null; k += ShoreStepMetres)
        {
            if (At(k).Wet) start = k;
            else if (k > 0 && At(-k).Wet) start = -k;
        }

        if (start is not double wet) return null;
        double dry = wet + ShoreStepMetres;
        while (At(dry).Wet)
        {
            wet = dry;
            dry += ShoreStepMetres;
            if (dry > distance) return null;
        }

        for (int i = 0; i < ShoreRefinements; i++)
        {
            double middle = (wet + dry) / 2;
            if (At(middle).Wet) wet = middle;
            else dry = middle;
        }

        return (dry, At(wet).Surface);
    }

    private static double Square(double value) => value * value;

    /// <summary>
    /// Whether a town's ground keeps off every deep canyon's floor and walls (#11247): nowhere its pad holds the ground does a
    /// canyon too deep to cross on its floor (<see cref="CrossingDistribution.ClimbableCanyonDepthMetres"/>) cut. A town is seated
    /// on its river's bank, which in a canyon is the floor under its walls; whether some settlement belongs on a canyon's rim
    /// instead is Patch's to decide (board thread den-01M8K57K8GPN84E7X81TW9C239), so for now a town is not placed there.
    /// </summary>
    internal static bool ClearOfCanyons(MapCanyons canyons, TownGround ground)
    {
        if (!canyons.Any) return true;
        double reach = ground.ReachMetres;
        for (double dz = -reach; dz <= reach; dz += CanyonProbeMetres)
        for (double dx = -reach; dx <= reach; dx += CanyonProbeMetres)
        {
            double x = ground.X + dx, z = ground.Z + dz;
            if (ground.Weight(x, z) <= 0) continue;
            if (canyons.At(x, z) is CanyonInfluence canyon && CanyonProfile.WithinDeepCanyon(in canyon)) return false;
        }

        return true;
    }

    /// <summary>
    /// The start's port and the river towns, on the drainage (no region tile is read, so the drainage's own build may ask). A
    /// design's settled land (#11425) sets how many towns and how far apart, and a town stands only where the settlement field
    /// reaches its least value; the start port is the start, wherever its mouth is.
    /// </summary>
    internal static IReadOnlyList<Settlement> Choose(WorldMap continent, ContinentDesign? design, MapDrainage drainage)
    {
        SettlementField? field = SettlementField.For(continent, design, drainage);
        DesignSettlementKind? townTargets = field?.Design.Of(SettlementKind.Town);
        int townCount = TownCountFor(design);
        double spacing = SpacingFor(design);
        WaterNetwork network = drainage.Network;
        MapGrid grid = network.Grid;
        double radius = continent.Radius;
        bool Playable(double x, double z) => design is null
            || (design.LandAt(x / radius, z / radius) is not { Forbidden: true } && !design.BeyondFrontier(x / radius, z / radius) && !design.InNeck(x / radius, z / radius));
        double Temperature(int node) => continent.Sample(grid.X(node), grid.Z(node)).Temperature;
        // A reach's last land node: its outlet is the sea at a mouth, the confluence otherwise.
        int Shore(Reach reach) => reach.Nodes.Length > 1 && reach.Mouth ? reach.Nodes[^2] : reach.Outlet;

        bool Dry(int i) => drainage.ElevationAt(i) >= GenerationConstants.WaterLevel + DryMetres && !network.OnFloodplain(i);
        // Exposure: the mean fetch (open water before land, up to a cap) over every bearing, as a share of
        // the cap. An open coast is about a half; a bay, an estuary or water behind islands much less.
        double Exposure(int node)
        {
            double fetch = 0;
            for (int b = 0; b < ShelterBearings; b++)
            {
                double angle = 2 * Math.PI * b / ShelterBearings, dx = Math.Cos(angle), dz = Math.Sin(angle), d = grid.Spacing;
                for (; d <= OpenSeaMetres; d += grid.Spacing)
                {
                    double x = grid.X(node) + (dx * d), z = grid.Z(node) + (dz * d);
                    if (Math.Abs(x) > grid.Radius || Math.Abs(z) > grid.Radius) { d = OpenSeaMetres; break; }
                    // The continent's broad sea, without river channels: the drainage lattice's heights carry local
                    // relief over the water, and a sample's carved channel would wall the mouth in.
                    if (continent.Broad(x, z).Elevation >= GenerationConstants.WaterLevel) break;
                }

                fetch += Math.Min(d, OpenSeaMetres);
            }

            return fetch / ShelterBearings / OpenSeaMetres;
        }

        double Flatness(int node)
        {
            int cx = node % grid.Side, cz = node / grid.Side, land = 0, flat = 0;
            int[] offsets = grid.Offsets();
            for (int dz = -FlatCells; dz <= FlatCells; dz++)
            for (int dx = -FlatCells; dx <= FlatCells; dx++)
            {
                int x = cx + dx, z = cz + dz;
                if (x <= 0 || z <= 0 || x >= grid.Segments || z >= grid.Segments || (dx * dx) + (dz * dz) > FlatCells * FlatCells) continue;
                int i = (z * grid.Side) + x;
                if (drainage.ElevationAt(i) < GenerationConstants.WaterLevel) continue;
                land++;
                double steepest = offsets.Max(o => Math.Abs(drainage.ElevationAt(i + o) - drainage.ElevationAt(i)));
                if (steepest / grid.Spacing <= FlatGradient) flat++;
            }

            return land == 0 ? 0 : flat / (double)land;
        }

        // The port: a calm, playable river mouth, scored on its river's flow, its shelter from the open
        // sea and the flat land about it for a city (#9875 review); the great river's mouth first where it is one (#11426).
        int trunkMouth = GreatRiverCourse.For(design, continent.Configuration.GeographyNoiseSeed) is GreatRiverCourse river
            && GreatRiverTrunk.MouthOf(network, river, radius) is Reach trunk ? trunk.Id : -1;
        List<(Reach Reach, double Shelter, double Flat, double Score)> harbours = [.. network.Mouths
            .Where(reach => reach.Class >= Navigability.Canoe && Playable(grid.X(Shore(reach)), grid.Z(Shore(reach)))
                && Temperature(Shore(reach)) is >= CalmCoolest and <= CalmWarmest)
            .Select(reach =>
            {
                double shelter = 1 - Exposure(reach.SeaNode), flat = Flatness(Shore(reach));
                return (reach, shelter, flat, reach.Flow * (1 + (ShelterWeight * shelter)) * (FlatFloor + ((1 - FlatFloor) * flat)));
            })
            .OrderByDescending(h => h.reach.Id == trunkMouth).ThenByDescending(h => h.Item4).ThenBy(h => h.reach.Id)];
        if (harbours.Count == 0)
            harbours = [.. network.Mouths.Where(reach => Playable(grid.X(Shore(reach)), grid.Z(Shore(reach))))
                .OrderByDescending(reach => reach.Flow).Select(reach => (reach, 0.0, 0.0, reach.Flow))];
        double largestFlow = harbours.Count == 0 ? 0 : harbours.Max(h => h.Reach.Flow);

        ulong seed = continent.Configuration.GeographyNoiseSeed ^ NameSalt;
        int keldMouth = WorldValley.KeldMouthReach(continent, drainage);
        HashSet<int> keldTrunk = WorldValley.KeldTrunkReaches(continent, drainage);
        HashSet<string> usedNames = new(StringComparer.Ordinal) { SettlementNames.Shared.Capital };
        List<Settlement> chosen = [];
        // The design's hold stands apart too: no river town crowds it.
        (double X, double Z)[] holds = [.. (FrontierBound.For(continent)?.Sites ?? []).Where(site => site.Kind == nameof(SettlementKind.Hold)).Select(site => (site.X, site.Z))];
        bool Crowded(double x, double z) =>
            chosen.Any(s => Math.Sqrt(((s.X - x) * (s.X - x)) + ((s.Z - z) * (s.Z - z))) < spacing)
            || holds.Any(h => Math.Sqrt(((h.X - x) * (h.X - x)) + ((h.Z - z) * (h.Z - z))) < spacing);
        // Every rule holds where a settlement finally stands, not only at the river it was drawn to (#9875 review).
        bool Usable(int i) => Dry(i) && Playable(grid.X(i), grid.Z(i)) && !Crowded(grid.X(i), grid.Z(i));
        // A town stands in settled country only (#11425): the field where it stands reaches the town's least.
        bool TownUsable(int i) => Usable(i) && (field is null || field.At(i, SettlementKind.Town) >= (townTargets?.LeastField ?? 0));
        // And where its town is seated, beside its water: not on a deep canyon's floor or walls (#11247).
        bool Seatable(Settlement settlement) => ClearOfCanyons(drainage.Canyons, Seat(settlement, drainage.Shaped(settlement.Reach)).Ground);

        Reach? port = null;
        foreach ((Reach reach, double shelter, double flat, double score) in harbours)
        {
            if (Stand(grid, Shore(reach), Usable, StandCells(network, reach.Id)) is not int site) continue;
            // The start port is the capital (#11482), the one port set above every other.
            double px = grid.X(site), pz = grid.Z(site);
            ResolvedValley portValley = WorldValley.Resolve(continent, drainage, keldMouth, reach.Id, px, pz);
            Settlement chosenPort = new(SettlementNames.Shared.Capital, SettlementKind.Port, px, pz, reach.Id, SettlementReason.Mouth, score,
                shelter, flat, reach.Flow >= largestFlow)
            { Capital = true, Farmed = SettledLand.Farms(field?.Design, field, SettlementKind.Port, site), Shading = portValley.PrimaryShading };
            if (!Seatable(chosenPort)) continue;
            chosen.Add(chosenPort);
            port = reach;
            break;
        }

        if (port is null) return [];

        List<(int Node, int Reach, SettlementReason Reason, double Score)> candidates = [];
        double Weigh(int reach, double weight) =>
            weight * network.Reaches[reach].Flow * (network.CanoeFromSea(reach) ? FromSeaWeight : 1);
        foreach (Confluence confluence in network.Confluences)
            if (confluence.Inflows.Count(r => network.Reaches[r].Class >= Navigability.Canoe) >= 2)
                candidates.Add((confluence.Node, confluence.Outflow, SettlementReason.Confluence, Weigh(confluence.Outflow, ConfluenceWeight)));
        foreach (int head in network.BoatHeads)
            candidates.Add((network.Reaches[head].Source, head, SettlementReason.BoatHead, Weigh(head, BoatHeadWeight)));
        foreach (int head in network.CanoeHeads.Except(network.BoatHeads))
            candidates.Add((network.Reaches[head].Source, head, SettlementReason.CanoeHead, Weigh(head, CanoeHeadWeight)));
        // Where a lake spills into its river (#9876): the outflow's first node below the lake.
        foreach (LakeNode lake in network.Lakes)
        {
            if (lake.Outflow < 0) continue;
            HashSet<int> under = [.. lake.Nodes];
            int[] course = network.Reaches[lake.Outflow].Nodes;
            int last = Array.FindLastIndex(course, under.Contains);
            if (last >= 0 && last + 1 < course.Length)
                candidates.Add((course[last + 1], lake.Outflow, SettlementReason.LakeOutlet, Weigh(lake.Outflow, LakeOutletWeight)));
        }
        foreach (Reach mouth in network.Mouths)
            if (mouth.Id != port.Id && mouth.Class >= Navigability.Boat)
                candidates.Add((Shore(mouth), mouth.Id, SettlementReason.Harbour, Weigh(mouth.Id, HarbourWeight)));

        // A river town stands on fresh water (#11482): never at a mouth on the open sea, which is a port's.
        bool Fresh(int reach) => !SettledLand.OnSaltWater(continent, network, network.Reaches[reach]);
        // Towns spread up the port's own river first, as many as its spacing allows; only then elsewhere.
        foreach ((int node, int reach, SettlementReason reason, double score) in candidates.Where(c => Fresh(c.Reach))
            .OrderByDescending(c => network.MouthOf(c.Reach) == port.Id).ThenByDescending(c => c.Score).ThenBy(c => c.Node))
        {
            if (chosen.Count >= townCount + 1) break;
            if (Temperature(node) < TownCoolest || Stand(grid, node, TownUsable, StandCells(network, reach)) is not int site) continue;
            double sx = grid.X(site), sz = grid.Z(site);
            ResolvedValley valley = WorldValley.Resolve(continent, drainage, keldMouth, reach, sx, sz);
            bool keldAnchored = keldTrunk.Contains(reach);
            string name = SettlementNames.Shared.PreviewPick(SettlementKind.Town, valley.PrimaryShading, keldAnchored, seed, usedNames);
            Settlement town = new(name, SettlementKind.Town, sx, sz, reach, reason, score)
            { Farmed = SettledLand.Farms(field?.Design, field, SettlementKind.Town, site), Shading = valley.PrimaryShading };
            if (!Seatable(town)) continue;
            usedNames.Add(name);
            chosen.Add(town);
        }

        return chosen;
    }

    /// <summary>The nearest lattice node to a candidate (within <paramref name="cells"/>) where a settlement may stand, or null if none is near.</summary>
    internal static int? Stand(MapGrid grid, int node, Func<int, bool> usable, int cells = StandSearchCells)
    {
        int cx = node % grid.Side, cz = node / grid.Side, best = -1;
        int bestDistance = int.MaxValue;
        for (int dz = -cells; dz <= cells; dz++)
        for (int dx = -cells; dx <= cells; dx++)
        {
            int x = cx + dx, z = cz + dz, distance = (dx * dx) + (dz * dz);
            if (x < 0 || z < 0 || x > grid.Segments || z > grid.Segments || distance >= bestDistance) continue;
            int i = (z * grid.Side) + x;
            if (!usable(i)) continue;
            best = i;
            bestDistance = distance;
        }

        return best < 0 ? null : best;
    }

    /// <summary>The seed a continent's settlement names are drawn from.</summary>
    internal static ulong NameSeed(WorldMap continent) => continent.Configuration.GeographyNoiseSeed ^ NameSalt;
}
