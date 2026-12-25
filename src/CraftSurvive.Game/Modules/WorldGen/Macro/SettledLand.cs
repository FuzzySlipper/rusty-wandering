using System.Runtime.CompilerServices;
using RustyWorlds.Land;

namespace CraftSurvive.Game.Modules.WorldGen;

/// <summary>
/// The settled land about the ports and towns (#11425; Patch 2026-12-06, board thread den-01M9270JZFYWH1DADH6P3Y4BWY): the
/// design's further port cities, and its villages, hamlets, farmsteads and trading posts, placed by the settlement field
/// (<see cref="SettlementField"/>). Kinds are chosen big to small, each looking to the ones above it:
/// <list type="bullet">
/// <item>a port city stands at a sheltered river mouth whose water is the open sea, never a lake;</item>
/// <item>a village where a stream joins a canoe river, or at a ford, within a day of a port or town;</item>
/// <item>a hamlet on farming ground near water, within reach of a port, town or village;</item>
/// <item>a farmstead in a port's, town's or village's outfield;</item>
/// <item>a trading post where the settled country meets the wild - a boat or canoe head, the foot of a pass, the approach to
/// a tower peak, a far lake shore - on the field's thin edge and clear of every port and town.</item>
/// </list>
/// Each keeps its spacing from its own kind and every bigger one (a trading post its clearance from ports and towns, and each
/// smaller kind's own spacing from it). These are places on the map; the walked world builds the further ports and the villages
/// on their seated ground (<see cref="Settlements.Walked"/>, #11452), the other kinds not yet. A pure function of the map.
/// <para>
/// Where the design asks for trails (#11454), some of the villages are kept back from the rivers: the trails are laid between the
/// ports, towns and river villages (<see cref="TrailRouter"/>), and those villages stand where enough trails meet; any the crossroads
/// leave short stand by rivers after all, and every village is joined to its port or town by trail.
/// </para>
/// </summary>
internal static class SettledLand
{
    /// <summary>The kinds, in the order they are chosen.</summary>
    internal static readonly SettlementKind[] Order =
        [SettlementKind.Port, SettlementKind.Town, SettlementKind.Village, SettlementKind.Hamlet, SettlementKind.Farmstead, SettlementKind.TradingPost];

    /// <summary>A village's candidates: a ford is looked for every this many nodes along a canoe river.</summary>
    private const int FordStepNodes = 16;

    /// <summary>A hamlet's candidates: every this many nodes along a river or stream carrying at least this (m³/s).</summary>
    private const int HamletStepNodes = 8;
    internal const double HamletFlow = 0.5;

    /// <summary>A farmstead's candidates: this many bearings on rings across its outfield, this many rings.</summary>
    private const int FarmBearings = 18, FarmRings = 5;

    /// <summary>A farmstead stands within this many cells of its ring point; a settlement elsewhere within this many of its candidate.</summary>
    internal const int FarmStandCells = 2, StandCells = 8;

    /// <summary>A crossroads village stands within this many cells of its crossroads (#11454).</summary>
    internal const int CrossroadsStandCells = 3;

    /// <summary>A hamlet off the trails stands within this many cells of a trail (#11482); a path leads to it from there.</summary>
    internal const int HamletTrailCells = 8;

    /// <summary>A hamlet's rings of candidates about each port, town and village (#11482): how many rings, how many bearings on each, and how much less each scores than a trail's side.</summary>
    private const int HamletRings = 6, HamletBearings = 16;
    private const double HamletRingWeight = 0.8;

    /// <summary>A tower peak's approach is looked for on this many bearings, this share past its flank's reach.</summary>
    private const int ApproachBearings = 8;
    private const double ApproachBeyond = 1.15;

    /// <summary>A pass's foot is looked for this far (map units) from its saddle toward the peninsula's middle.</summary>
    private const double PassFootUnits = 0.06;

    /// <summary>How much a candidate's seeded draw sways its score (a share either way), so places vary with the seed.</summary>
    private const double Sway = 0.5;

    /// <summary>How strongly each reason recommends a site, besides its field.</summary>
    private const double StreamMeetingWeight = 1, FordWeight = 0.8, HeadWeight = 1, PassFootWeight = 0.9, TowerApproachWeight = 0.8, FarShoreWeight = 0.7;

    private const ulong Salt = 0x2545F4914F6CDD1DUL;

    private static readonly ConditionalWeakTable<WorldMap, SettledCountry> Laid = [];

    /// <summary>A designed continent's settled land besides its seated ports and towns, laid once per map; none without a field.</summary>
    internal static IReadOnlyList<Settlement> For(WorldMap map) => Country(map).Laid;

    /// <summary>A designed continent's settled land and the trails between its places (#11454), laid once per map.</summary>
    internal static SettledCountry Country(WorldMap map) =>
        map.RegionFrame is null && map.Scale.Continental && ContinentDesign.For(map.Configuration.Size) is ContinentDesign design && design.Settlements is not null
            ? Laid.GetValue(map, continent => Lay(continent, design, MapRegions.For(continent).Drainage, Settlements.For(continent)))
            : SettledCountry.None;

    /// <summary>A designed continent's trails; none without settled land.</summary>
    internal static TrailNetwork? Trails(WorldMap map) => Country(map).Trails;

    /// <summary>Every settlement on the map, the seated ports and towns first: what the census, the export and the atlas list.</summary>
    internal static IEnumerable<Settlement> All(WorldMap map) => Settlements.For(map).Concat(For(map));

    /// <summary>
    /// Every settlement as it stands on the walked ground (#11452): the walked ports, towns and villages seated on their ground
    /// (<see cref="Settlements.Walked"/>), then the rest of the settled land at its site: what the farmland lays its hinterlands about,
    /// every place seated to answer it (the checks; the game's farmland seats each place when a point it may reach is first read, #11514).
    /// </summary>
    internal static IEnumerable<Settlement> Standing(WorldMap map) =>
        Settlements.Walked(map).Concat(For(map).Where(settlement => !Settlements.Walks(settlement.Kind)));

    /// <summary>The least distance a settlement of one kind keeps from one of another kind, or its own (m).</summary>
    internal static double Spacing(DesignSettlements design, SettlementKind kind, SettlementKind other)
    {
        double Own(SettlementKind k) => design.Of(k)?.SpacingMetres ?? (Settlement.IsTown(k) ? Settlements.SpacingMetres : 0);
        if (kind == other) return Own(kind);
        // A trading post keeps clear of ports, towns and the hold; any smaller kind keeps its own spacing from it.
        if (kind == SettlementKind.TradingPost || other == SettlementKind.TradingPost)
        {
            SettlementKind rest = kind == SettlementKind.TradingPost ? other : kind;
            return Settlement.IsTown(rest) ? design.Of(SettlementKind.TradingPost)?.ClearOfTownsMetres ?? 0 : Own(rest);
        }

        // Otherwise the later-chosen, smaller kind's spacing holds between the two.
        return Rank(kind) > Rank(other) ? Own(kind) : Own(other);
    }

    /// <summary>The bigger kinds a kind gathers about, whose nearest it must lie within its band of; none for one that gathers about none.</summary>
    internal static SettlementKind[] GathersAbout(SettlementKind kind) => kind switch
    {
        SettlementKind.Village => [SettlementKind.Port, SettlementKind.Town],
        SettlementKind.Hamlet or SettlementKind.Farmstead => [SettlementKind.Port, SettlementKind.Town, SettlementKind.Village],
        _ => [],
    };

    /// <summary>A kind's place in the order kinds are chosen in, the biggest first; the hold ranks with the towns.</summary>
    internal static int Rank(SettlementKind kind) => kind == SettlementKind.Hold ? 1 : Array.IndexOf(Order, kind);

    /// <summary>
    /// Whether a settlement of a kind standing at a node is farmed (#11482): as its kind's farmland says, a kind that may be farmed
    /// only where the farmstead field there reaches the farmstead's least; without a design, every kind but a trading post.
    /// </summary>
    internal static bool Farms(DesignSettlements? design, SettlementField? field, SettlementKind kind, int node) =>
        (design?.Of(kind)?.Farmland ?? (kind == SettlementKind.TradingPost ? SettlementFarmland.Never : SettlementFarmland.Always)) switch
        {
            SettlementFarmland.Always => true,
            SettlementFarmland.Never => false,
            _ => field is not null && design?.Of(SettlementKind.Farmstead) is DesignSettlementKind farm && field.At(node, SettlementKind.Farmstead) >= farm.LeastField,
        };

    /// <summary>
    /// The lattice nodes within a distance (m) of a canoe-navigable river or a lake (#11482), which a hamlet off the trails keeps
    /// back from.
    /// </summary>
    internal static bool[] NearWater(Waterways network, double metres)
    {
        MapGrid grid = MapSteps.Of(network.Grid);
        bool[] near = new bool[grid.Count];
        int cells = (int)Math.Ceiling(metres / grid.Spacing);
        double reach = metres * metres;
        void Stamp(int node)
        {
            int cx = node % grid.Side, cz = node / grid.Side;
            for (int z = Math.Max(0, cz - cells); z <= Math.Min(grid.Segments, cz + cells); z++)
            for (int x = Math.Max(0, cx - cells); x <= Math.Min(grid.Segments, cx + cells); x++)
                if ((((x - cx) * (x - cx)) + ((z - cz) * (z - cz))) * grid.Spacing * grid.Spacing < reach) near[(z * grid.Side) + x] = true;
        }

        foreach (Reach river in network.Reaches.Where(r => r.Class >= Navigability.Canoe))
            foreach (int node in river.Nodes) Stamp(node);
        foreach (LakeOnTheWay lake in network.Lakes)
            foreach (int node in lake.Nodes) Stamp(node);
        return near;
    }

    /// <summary>Whether a reach is a mouth on the open sea: it meets the continent's sea, not a lake.</summary>
    internal static bool OnSaltWater(WorldMap continent, Waterways network, Reach reach)
    {
        if (!reach.Mouth || reach.SeaNode < 0) return false;
        double x = network.Grid.X(reach.SeaNode), z = network.Grid.Z(reach.SeaNode);
        return continent.Broad(x, z).Elevation < GenerationConstants.WaterLevel && continent.LakeAt(x, z) is null;
    }

    /// <summary>The foot of each open pass in the design (world metres): a little from its saddle toward the peninsula's middle.</summary>
    internal static IEnumerable<(double X, double Z)> PassFeet(ContinentDesign design, double radius)
    {
        foreach (DesignPass pass in design.Passes.Where(pass => !pass.Gorge))
        {
            double length = Math.Sqrt((pass.At[0] * pass.At[0]) + (pass.At[1] * pass.At[1]));
            if (length <= 0) continue;
            yield return ((pass.At[0] - (pass.At[0] / length * PassFootUnits)) * radius, (pass.At[1] - (pass.At[1] / length * PassFootUnits)) * radius);
        }
    }

    /// <summary>The approaches to each ancient tower peak (world metres): on bearings about it, a little past its flank's reach.</summary>
    internal static IEnumerable<(double X, double Z)> TowerApproaches(ContinentDesign design, double radius)
    {
        foreach (DesignPeak peak in design.Peaks.Where(peak => peak.Kind == nameof(DesignPeakKind.AncientTower)))
            for (int b = 0; b < ApproachBearings; b++)
            {
                double angle = 2 * Math.PI * b / ApproachBearings, reach = peak.Radius * peak.Flank * ApproachBeyond;
                double u = peak.At[0] + (Math.Cos(angle) * reach), v = peak.At[1] + (Math.Sin(angle) * reach);
                if (Math.Abs(u) < 1 && Math.Abs(v) < 1) yield return (u * radius, v * radius);
            }
    }

    /// <summary>A shore point of each map lake (world metres), where a far-shore trading post looks to stand.</summary>
    internal static IEnumerable<(double X, double Z)> LakeShores(WorldMap continent) =>
        continent.Lakes.Where(lake => lake.Nodes.Length > 0).Select(lake => (continent.Grid.X(lake.Nodes[0]), continent.Grid.Z(lake.Nodes[0])));

    /// <summary>Maximum distance from the Keld mouth shore (m) for a Keld-basin village to take the Keldmouth estuary name (#11726).</summary>
    internal const double KeldEstuaryRadiusMetres = 25_000;

    /// <summary>Lays the settled land about a continent's seated ports and towns.</summary>
    internal static SettledCountry Lay(WorldMap continent, ContinentDesign design, MapDrainage drainage, IReadOnlyList<Settlement> towns)
    {
        if (SettlementField.For(continent, design, drainage) is not SettlementField field) return SettledCountry.None;
        DesignSettlements settled = field.Design;
        Waterways network = drainage.Network;
        MapGrid grid = MapSteps.Of(network.Grid);
        double radius = continent.Radius;
        ulong seed = continent.Configuration.GeographyNoiseSeed ^ Salt;

        PlaceFinder<Settlement> finder = new(network.Grid, seed, place => (place.X, place.Z));
        List<Settlement> placed = finder.Places;
        placed.AddRange(towns);
        foreach (PlacedSite hold in (FrontierBound.For(continent)?.Sites ?? []).Where(site => site.Kind == nameof(SettlementKind.Hold)))
            placed.Add(new Settlement(hold.Name, SettlementKind.Hold, hold.X, hold.Z, -1, SettlementReason.Mouth, 0));
        List<Settlement> laid = [];

        bool Playable(double x, double z) =>
            design.LandAt(x / radius, z / radius) is not { Forbidden: true } && !design.BeyondFrontier(x / radius, z / radius) && !design.InNeck(x / radius, z / radius);
        double Distance(double ax, double az, double bx, double bz) => Math.Sqrt(((ax - bx) * (ax - bx)) + ((az - bz) * (az - bz)));
        // The nearest bigger settlement a kind gathers about, and how far it is. A farmstead gathers only about a farmed place (#11482).
        bool Gathers(SettlementKind kind, Settlement about) => GathersAbout(kind).Contains(about.Kind) && (kind != SettlementKind.Farmstead || about.Farmed);
        (Settlement? About, double Distance) Nearest(SettlementKind kind, double x, double z) => finder.Nearest(s => Gathers(kind, s), x, z);

        int keldMouth = WorldValley.KeldMouthReach(continent, drainage);
        HashSet<int> keldTrunk = WorldValley.KeldTrunkReaches(continent, drainage);
        Settlement? capital = placed.FirstOrDefault(s => s.Capital);
        (double keldMouthX, double keldMouthZ) = keldMouth >= 0 && keldMouth < network.Reaches.Count
            ? (grid.X(network.Reaches[keldMouth].Shore), grid.Z(network.Reaches[keldMouth].Shore))
            : capital is not null ? (capital.X, capital.Z) : (double.NaN, double.NaN);
        HashSet<string> usedNames = new(placed.Select(s => s.Name), StringComparer.Ordinal);
        (string Name, string Shading) IdentityFor(SettlementKind kind, Settlement? about, double x, double z, int reach, ulong nameSeed, bool allowKeld)
        {
            ResolvedValley valley = WorldValley.Resolve(continent, drainage, keldMouth, reach, x, z);
            bool nearKeldMouth = keldMouth >= 0 && !double.IsNaN(keldMouthX)
                && Distance(x, z, keldMouthX, keldMouthZ) <= KeldEstuaryRadiusMetres;
            bool keldMouthAnchored = allowKeld && kind switch
            {
                SettlementKind.Port => nearKeldMouth && valley.Geography.HasFlag(ValleyGeography.Keld),
                SettlementKind.Village => nearKeldMouth && valley.Geography.HasFlag(ValleyGeography.Keld) && about?.Capital == true,
                _ => false,
            };
            bool keldAnchored = allowKeld && kind switch
            {
                SettlementKind.Port => valley.Geography.HasFlag(ValleyGeography.Keld),
                SettlementKind.Village => reach >= 0 && keldTrunk.Contains(reach),
                _ => false,
            };
            string name = SettlementNames.Shared.Pick(kind, valley.PrimaryShading, keldAnchored, nameSeed, usedNames, keldMouthAnchored);
            return (name, valley.PrimaryShading);
        }

        // Each kind: its candidates stood on usable ground, scored on the field there, then taken best first while they keep their spacing.
        IReadOnlyList<Settlement> Choose(SettlementKind kind, IEnumerable<PlaceCandidate> candidates,
            Func<Settlement?, double, double, int, Settlement> make, int? limit = null, Func<int, bool>? fits = null)
        {
            if (settled.Of(kind) is not DesignSettlementKind targets) return [];
            (double nearest, double farthest) = targets.WithinMetres is [double inner, double outer, ..] ? (inner, outer) : (0, double.PositiveInfinity);
            PlaceRules<Settlement> rules = new()
            {
                Most = Math.Min(limit ?? targets.Count, targets.Count) - placed.Count(s => s.Kind == kind),
                Good = i => field.At(i, kind), LeastGood = targets.LeastField, MostGood = targets.MostField,
                Fits = i => field.Land.IsDry(i) && Playable(grid.X(i), grid.Z(i)) && fits?.Invoke(i) != false,
                Apart = s => Spacing(settled, kind, s.Kind),
                Near = GathersAbout(kind).Length > 0 ? s => Gathers(kind, s) : null, NearLeast = nearest, NearMost = farthest,
                Chance = Sway, Draw = (long)kind,
                // As it always was here. Letting the strongest count moves places, and so takes a new generator version.
                FirstCounts = true,
            };
            // A candidate must itself lie where the design's areas have people.
            return finder.Choose(rules, candidates.Where(c => c.Node >= 0 && field.Density(grid.X(c.Node), grid.Z(c.Node), kind) >= targets.LeastField), found =>
            {
                Settlement place = make(found.Near, found.X, found.Z, found.Candidate.Reach) with
                {
                    X = found.X, Z = found.Z, Reach = found.Candidate.Reach, Reason = (SettlementReason)found.Candidate.Why, Score = found.Good, Parent = found.Near?.Name,
                    Field = found.Good, Farmed = Farms(settled, field, kind, found.Node),
                };
                laid.Add(place);
                return place;
            });
        }

        // Further port cities: calm, sheltered mouths on the open sea, by their river's flow.
        Choose(SettlementKind.Port,
            network.Mouths.Where(reach => reach.Class >= Navigability.Canoe && OnSaltWater(continent, network, reach)
                    && continent.Sample(grid.X(reach.Shore), grid.Z(reach.Shore)).Temperature is >= Settlements.CalmCoolest and <= Settlements.CalmWarmest)
                .Select(reach => new PlaceCandidate(reach.Shore, reach.Flow, StandCells, reach.Id, (int)SettlementReason.Mouth)),
            (about, x, z, reach) =>
            {
                (string name, string shading) = IdentityFor(SettlementKind.Port, about, x, z, reach, Settlements.NameSeed(continent), allowKeld: true);
                return new(name, SettlementKind.Port, 0, 0, -1, SettlementReason.Mouth, 0) { Shading = shading };
            });

        // Villages: where a stream joins a canoe river, and at fords on gentle canoe rivers.
        IEnumerable<PlaceCandidate> VillageSites()
        {
            foreach (Confluence confluence in network.Confluences)
                if (network.StreamJoins(confluence))
                    yield return new(confluence.Node, StreamMeetingWeight, StandCells, confluence.Outflow, (int)SettlementReason.StreamMeeting);
            foreach (Reach reach in network.Reaches.Where(reach => reach.Class == Navigability.Canoe))
                foreach (int ford in network.Fords(reach, FordStepNodes))
                    yield return new(ford, FordWeight, StandCells, reach.Id, (int)SettlementReason.Ford);
        }

        Settlement Village(Settlement? about, double x, double z, int reach)
        {
            (string name, string shading) = IdentityFor(SettlementKind.Village, about, x, z, reach, seed, allowKeld: true);
            return new(name, SettlementKind.Village, 0, 0, -1, SettlementReason.Ford, 0) { Shading = shading };
        }
        DesignTrails? trailDesign = settled.Trails;
        int villages = settled.Of(SettlementKind.Village)?.Count ?? 0;
        // Without trails every village stands by a river; with them some are kept for the crossroads the trails make (#11454).
        Choose(SettlementKind.Village, VillageSites(), Village, trailDesign is null ? null : villages - trailDesign.CrossroadsVillages);

        TrailNetwork? trails = null;
        TrailRouter? router = null;

        // Drops a place that could not be joined to the trails.
        void Drop(Settlement place)
        {
            placed.Remove(place);
            laid.Remove(place);
            usedNames.Remove(place.Name);
            trails?.Forget(place.Key);
        }

        if (trailDesign is not null)
        {
            Settlement[] hubs = [.. placed.Where(s => s.Kind is SettlementKind.Port or SettlementKind.Town)];
            router = TrailRules.Router(continent, drainage, trailDesign, hubs, Playable);
            trails = router.Network;
            HashSet<string> linked = [];

            // The backbone: the ports and towns, each joined to its nearest few and all joined by the shortest links that span them,
            // laid shortest first so the longer ones merge into them.
            router.LinkAll([.. hubs.Select(TrailRules.Place)], trailDesign.Links);
            // Each village to the port or town it gathers about, merging into the backbone where it runs near.
            void LinkVillages()
            {
                foreach (Settlement village in placed.Where(s => s.Kind == SettlementKind.Village).ToArray())
                {
                    if (!linked.Add(village.Key)) continue;
                    if (hubs.FirstOrDefault(h => h.Name == village.Parent) is Settlement parent) router.Link(TrailRules.Place(village), TrailRules.Place(parent));
                    else router.BeginAt(TrailRules.Place(village));
                }
            }

            LinkVillages();
            // Crossroads villages (#11454): where enough trail arms meet, in settled country within a day of a port or town.
            Choose(SettlementKind.Village,
                trails.Crossroads(trailDesign.CrossroadsArms).Select(node =>
                    new PlaceCandidate(node, (double)trails.Arms(node) / trailDesign.CrossroadsArms, CrossroadsStandCells, Why: (int)SettlementReason.Crossroads)), Village);
            // Any the crossroads left short are river villages after all.
            Choose(SettlementKind.Village, VillageSites(), Village);
            LinkVillages();
        }

        // Candidates in rings about a place, inner to outer (m), turned as the seed says.
        IEnumerable<int> RingSites(Settlement about, double inner, double outer, int rings, int bearings) =>
            finder.Rings(about.X, about.Z, inner, outer, rings, bearings, turn: MapNoise.Unit(seed, about.X.GetHashCode(), about.Z.GetHashCode()) * 2 * Math.PI);

        // Hamlets: a few households in a sea of fields, near a port, town or village. With trails (#11482), off a trail and set
        // back from the navigable rivers and lakes, a path leading to each; without, on farming ground beside a river or stream.
        DesignSettlementKind? hamlet = settled.Of(SettlementKind.Hamlet);
        double hamletReach = hamlet?.WithinMetres is [_, double most] ? most : double.MaxValue;
        Settlement Hamlet(Settlement? about, double x, double z, int reach)
        {
            (string name, string shading) = IdentityFor(SettlementKind.Hamlet, about, x, z, reach, seed, allowKeld: false);
            return new(name, SettlementKind.Hamlet, 0, 0, -1, SettlementReason.FarmingGround, 0) { Shading = shading };
        }
        // Where a path could be laid from the trails (#11482): a hamlet stands only there, and a trading post off the water is given one there.
        bool[]? reachable = router?.Reachable();
        if (trails is not null)
        {
            bool[] nearWater = NearWater(network, hamlet?.RiverSetbackMetres ?? 0);
            // Beside the trails first, then across the farmed country about each place the trails reach, since the trails keep
            // to the river valleys the setback rules out.
            IEnumerable<PlaceCandidate> TrailSites()
            {
                foreach (int node in trails.Nodes.Order())
                    if (Nearest(SettlementKind.Hamlet, grid.X(node), grid.Z(node)).Distance <= hamletReach)
                        yield return new(node, 1, HamletTrailCells, Why: (int)SettlementReason.TrailSide);
                double inner = hamlet?.WithinMetres is [double least, _] ? least : 0;
                foreach (Settlement about in placed.Where(s => GathersAbout(SettlementKind.Hamlet).Contains(s.Kind)).ToArray())
                    foreach (int node in RingSites(about, inner, Math.Min(hamletReach, grid.Radius), HamletRings, HamletBearings))
                        yield return new(node, HamletRingWeight, StandCells, Why: (int)SettlementReason.TrailSide);
            }

            foreach (Settlement place in Choose(SettlementKind.Hamlet, TrailSites(), Hamlet, fits: i => !nearWater[i] && reachable![i]))
                if (!router!.LinkToNearest(TrailRules.Place(place))) Drop(place);
        }
        else
        {
            IEnumerable<PlaceCandidate> HamletSites()
            {
                foreach (Reach reach in network.Reaches)
                {
                    if (reach.Flow < HamletFlow) continue;
                    for (int k = HamletStepNodes / 2; k < reach.Nodes.Length; k += HamletStepNodes)
                    {
                        int node = reach.Nodes[k];
                        if (Nearest(SettlementKind.Hamlet, grid.X(node), grid.Z(node)).Distance <= hamletReach)
                            yield return new(node, 1, StandCells, reach.Id, (int)SettlementReason.FarmingGround);
                    }
                }
            }

            Choose(SettlementKind.Hamlet, HamletSites(), Hamlet);
        }

        // Farmsteads: rings across each farmed port's, town's and village's outfield (#11482), at least one about each of them
        // before the rest are spread best first.
        DesignSettlementKind? farm = settled.Of(SettlementKind.Farmstead);
        Dictionary<string, int> farms = [];
        IEnumerable<PlaceCandidate> FarmSites(Settlement about) =>
            farm?.WithinMetres is [double inner, double outer]
                ? RingSites(about, inner, outer, FarmRings, FarmBearings).Select(node => new PlaceCandidate(node, 1, FarmStandCells, about.Reach, (int)SettlementReason.Outfield)) : [];

        Settlement Farmstead(Settlement? about, double x, double z, int reach)
        {
            string parent = about?.Name ?? "the wild";
            int n = farms[parent] = farms.GetValueOrDefault(parent) + 1;
            string shading = WorldValley.Resolve(continent, drainage, keldMouth, reach, x, z).PrimaryShading;
            return new($"{parent} farmstead {n}", SettlementKind.Farmstead, 0, 0, -1, SettlementReason.Outfield, 0) { Shading = shading };
        }

        Settlement[] farmed = [.. placed.Where(s => GathersAbout(SettlementKind.Farmstead).Contains(s.Kind) && s.Farmed)];
        // The first about each place stands where that place is the nearest it could gather about, so it is that place's own.
        foreach (Settlement about in farmed)
            Choose(SettlementKind.Farmstead, FarmSites(about), Farmstead, placed.Count(s => s.Kind == SettlementKind.Farmstead) + 1,
                fits: i => ReferenceEquals(Nearest(SettlementKind.Farmstead, grid.X(i), grid.Z(i)).About, about));
        Choose(SettlementKind.Farmstead, farmed.SelectMany(FarmSites), Farmstead);

        // Trading posts: where the settled country meets the wild.
        IEnumerable<PlaceCandidate> PostSites()
        {
            foreach (int head in network.BoatHeads.Concat(network.CanoeHeads).Distinct())
                yield return new(network.Reaches[head].Source, HeadWeight, StandCells, head, (int)SettlementReason.HeadPastTowns);
            foreach ((double x, double z) in PassFeet(design, radius))
                yield return new(grid.Nearest(x, z), PassFootWeight, StandCells, Why: (int)SettlementReason.PassFoot);
            foreach ((double x, double z) in TowerApproaches(design, radius))
                yield return new(grid.Nearest(x, z), TowerApproachWeight, StandCells, Why: (int)SettlementReason.TowerApproach);
            foreach ((double x, double z) in LakeShores(continent))
                yield return new(grid.Nearest(x, z), FarShoreWeight, StandCells, Why: (int)SettlementReason.FarShore);
        }

        // A trading post takes the field's thin edge: its most field value keeps it out of the settled heart. It stands on a river or
        // a lake's shore, or at a pass's foot or a tower's approach, where a trail is laid out to it if one can climb there (#11482);
        // the one kind allowed out in the wild, it stands there without one otherwise.
        foreach (Settlement post in Choose(SettlementKind.TradingPost, PostSites(),
            (about, x, z, reach) =>
            {
                (string name, string shading) = IdentityFor(SettlementKind.TradingPost, about, x, z, reach, seed, allowKeld: false);
                return new(name, SettlementKind.TradingPost, 0, 0, -1, SettlementReason.HeadPastTowns, 0) { Shading = shading };
            }))
            if (trails is not null && post.Reason is SettlementReason.PassFoot or SettlementReason.TowerApproach && router!.BeginAt(TrailRules.Place(post)) is int at && reachable?[at] == true)
                router.LinkToNearest(TrailRules.Place(post));

        return new SettledCountry(laid, trails, seed);
    }
}

/// <summary>A continent's settled land besides its seated ports and towns, and the trails between its places (#11454).</summary>
internal sealed record SettledCountry(IReadOnlyList<Settlement> Laid, TrailNetwork? Trails, ulong Seed)
{
    private readonly Lazy<TrailPaths?> paths = new(() => Trails is null ? null : new(Trails, Seed ^ TrailRules.PathSalt, TrailRules.Path));

    /// <summary>The trails as the walked ground draws them, worked out when somebody first asks.</summary>
    internal TrailPaths? Paths => paths.Value;

    internal static SettledCountry None { get; } = new([], null, 0);
}
