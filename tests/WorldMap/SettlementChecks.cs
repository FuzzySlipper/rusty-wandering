using CraftSurvive.Game.Modules.WorldGen;
using CraftSurvive.Game.Tests;

/// <summary>
/// The settled land (#11425) on a generated continent: every kind the design asks for stands somewhere, each keeps its spacing
/// from its own kind and every bigger one, every port is on salt water, each kind stands by its site rule, and the land is
/// clustered as designed - mostly in the densest country, never in the frontier, the neck, the high country or where the
/// design's areas give no density.
/// </summary>
internal static class SettlementChecks
{
    /// <summary>A seated port or town stands a little off where it was chosen; pairs of them are spaced by the network checks.</summary>
    private const double SeatedSlackMetres = 2_500;

    /// <summary>At least this share of a kind's target is laid, for the kinds the river west has room for.</summary>
    private const double LeastShareOfTarget = 0.5;

    /// <summary>At least this share of the settled land stands in the densest country, the river west and the great river's basin.</summary>
    private const double LeastDenseShare = 0.5;

    private const double DenseCountry = 0.9;

    internal static void Continent(WorldMap map)
    {
        ulong seed = map.Configuration.Seed;
        ContinentDesign design = ContinentDesign.For(map.Configuration.Size)!;
        DesignSettlements settled = design.Settlements!;
        MapDrainage drainage = MapRegions.For(map).Drainage;
        SettlementField field = SettlementField.For(map, design, drainage)!;
        Settlement[] places = [.. SettledLand.All(map)];
        double radius = map.Radius;
        Console.WriteLine($"settled land, seed {seed}: " + string.Join(", ", SettledLand.Order.Select(kind => $"{places.Count(p => p.Kind == kind)} {kind}")));

        foreach (SettlementKind kind in SettledLand.Order)
        {
            int count = places.Count(p => p.Kind == kind), target = settled.Of(kind)?.Count ?? 0;
            bool plentiful = kind is SettlementKind.Village or SettlementKind.Hamlet or SettlementKind.Farmstead;
            Check.That(target == 0 || (count >= 1 && (!plentiful || count >= target * LeastShareOfTarget)) && count <= Math.Max(target, 1),
                $"seed {seed}: {kind.ToString().ToLowerInvariant()}s are laid toward their target ({count} of {target})");
        }

        double Distance(Settlement a, Settlement b) => Math.Sqrt(((a.X - b.X) * (a.X - b.X)) + ((a.Z - b.Z) * (a.Z - b.Z)));
        int crowded = 0;
        string? firstCrowded = null;
        for (int i = 0; i < places.Length; i++)
            for (int j = i + 1; j < places.Length; j++)
            {
                Settlement a = places[i], b = places[j];
                bool bothSeated = Settlement.IsTown(a.Kind) && Settlement.IsTown(b.Kind) && a.Field == 0 && b.Field == 0;
                double least = SettledLand.Spacing(settled, a.Kind, b.Kind) - (Settlement.IsTown(a.Kind) || Settlement.IsTown(b.Kind) ? SeatedSlackMetres : 0);
                if (bothSeated || Distance(a, b) >= least) continue;
                crowded++;
                firstCrowded ??= $"{a.Kind} {a.Name} and {b.Kind} {b.Name} {Distance(a, b):F0} m apart";
            }

        Check.That(crowded == 0, $"seed {seed}: every settlement keeps its spacing from its own kind and every bigger one ({crowded} pairs too close{(firstCrowded is null ? "" : $", first {firstCrowded}")})");

        WaterNetwork network = drainage.Network;
        Settlement[] ports = [.. places.Where(p => p.Kind == SettlementKind.Port)];
        Check.That(ports.Length > 0 && ports.All(p => p.Reach >= 0 && SettledLand.OnSaltWater(map, network, network.Reaches[p.Reach])),
            $"seed {seed}: every port city stands at a mouth on the open sea, never a lake ({ports.Length} ports)");

        // Each laid settlement's site rule, read from the land where it stands, not from the reason it carries: its ground and its
        // field there, and the junction, ford, river, mouth, landmark or farm it stands by, within the cells its stand search may
        // move it. A failure says what is missing.
        MapGrid grid = drainage.Grid;
        (double X, double Z)[] passFeet = [.. SettledLand.PassFeet(design, radius)], approaches = [.. SettledLand.TowerApproaches(design, radius)];
        (double X, double Z)[] shores = [.. SettledLand.LakeShores(map)];
        HashSet<int> heads = [.. network.BoatHeads.Concat(network.CanoeHeads)];
        // Where enough trails meet (#11454), a crossroads village's site.
        TrailNetwork? trails = TrailNetwork.For(map);
        int[] crossroads = trails is null ? [] : [.. trails.Crossroads(settled.Trails!.CrossroadsArms).Select(c => c.Node)];
        // How far back from a canoe river or lake a hamlet off the trails stands (#11482), read from the water network.
        double setback = settled.Of(SettlementKind.Hamlet)?.RiverSetbackMetres ?? 0;
        int[] water = [.. network.Reaches.Where(r => r.Class >= Navigability.Canoe).SelectMany(r => r.Nodes).Concat(network.Lakes.SelectMany(l => l.Nodes)).Distinct()];
        double FromWater(double x, double z) => water.Min(n => Math.Sqrt(Math.Pow(grid.X(n) - x, 2) + Math.Pow(grid.Z(n) - z, 2)));
        // Whether a place's trails start where a trail runs.
        bool OnTrail(Settlement place) => trails is not null && trails.Anchors.TryGetValue(place.Key, out int anchor) && trails.Arms(anchor) > 0;
        string? Wrong(Settlement place)
        {
            DesignSettlementKind targets = settled.Of(place.Kind)!;
            int node = grid.Nearest(place.X, place.Z);
            double slack = ((place.Kind == SettlementKind.Farmstead ? SettledLand.FarmStandCells : SettledLand.StandCells) * grid.Spacing * Math.Sqrt(2)) + 1;
            bool Near(double x, double z) => Math.Sqrt(((x - place.X) * (x - place.X)) + ((z - place.Z) * (z - place.Z))) <= slack;
            bool NearNode(int n) => Near(grid.X(n), grid.Z(n));
            bool NearPoint((double X, double Z) point) => NearNode(grid.Nearest(point.X, point.Z));
            Reach? reach = place.Reach >= 0 && place.Reach < network.Reaches.Count ? network.Reaches[place.Reach] : null;

            if (drainage.ElevationAt(node) < GenerationConstants.WaterLevel + 1 || network.OnFloodplain(node)) return "not on dry ground off the floodplain";
            if (field.Fitness(node) <= 0) return "on land unfit to live on";
            double at = field.At(node, place.Kind);
            if (at < targets.LeastField || at > targets.MostField) return FormattableString.Invariant($"the field where it stands is {at:F2}, outside {targets.LeastField:F2}-{targets.MostField:F2}");
            if (Math.Abs(at - place.Field) > 1e-9) return FormattableString.Invariant($"its field {place.Field:F2} is not the land's {at:F2}");
            SettlementKind[] about = SettledLand.GathersAbout(place.Kind);
            if (about.Length > 0)
            {
                // A farmstead gathers only about a farmed place (#11482).
                Settlement nearest = places.Where(p => about.Contains(p.Kind) && SettledLand.Rank(p.Kind) < SettledLand.Rank(place.Kind)
                    && (place.Kind != SettlementKind.Farmstead || p.Farmed)).MinBy(p => Distance(p, place))!;
                if (targets.WithinMetres is [double least, double most] && (Distance(nearest, place) < least - SeatedSlackMetres || Distance(nearest, place) > most))
                    return FormattableString.Invariant($"{Distance(nearest, place) / 1000:F1} km from {nearest.Name}, outside its band");
            }

            return place.Kind switch
            {
                SettlementKind.Port when place.Reason != SettlementReason.Mouth || reach is null => "a port not at a mouth",
                SettlementKind.Port when !SettledLand.OnSaltWater(map, network, reach) => "a port whose mouth is not on the open sea",
                SettlementKind.Port when !NearNode(SettledLand.Shore(reach)) => "a port away from its river's mouth",
                SettlementKind.Village when place.Reason == SettlementReason.Crossroads
                    => crossroads.Any(c => Math.Sqrt(Math.Pow(grid.X(c) - place.X, 2) + Math.Pow(grid.Z(c) - place.Z, 2)) <= (SettledLand.CrossroadsStandCells * grid.Spacing * Math.Sqrt(2)) + 1)
                        ? null : "a crossroads village where no trails meet",
                SettlementKind.Village when reach is null || reach.Class < Navigability.Canoe => "a village on no canoe river",
                SettlementKind.Village when place.Reason == SettlementReason.StreamMeeting
                    && !network.Confluences.Any(c => c.Outflow == reach.Id && SettledLand.StreamMeeting(network, c) && NearNode(c.Node)) => "a village with no stream meeting its river beside it",
                SettlementKind.Village when place.Reason == SettlementReason.Ford
                    && (reach.Class != Navigability.Canoe || !Enumerable.Range(0, reach.Nodes.Length).Any(k => NearNode(reach.Nodes[k]) && SettledLand.Fordable(drainage, reach, k))) => "a village with no ford beside it",
                SettlementKind.Village when place.Reason is not (SettlementReason.StreamMeeting or SettlementReason.Ford) => "a village at neither a stream meeting, a ford nor a crossroads",
                SettlementKind.Hamlet when trails is not null && place.Reason != SettlementReason.TrailSide => "a hamlet off no trail",
                SettlementKind.Hamlet when trails is not null && FromWater(place.X, place.Z) < setback
                    => FormattableString.Invariant($"a hamlet {FromWater(place.X, place.Z):F0} m from a canoe river or lake, nearer than {setback:F0} m"),
                SettlementKind.Hamlet when trails is not null && !OnTrail(place) => "a hamlet no path reaches",
                SettlementKind.Hamlet when trails is null && (place.Reason != SettlementReason.FarmingGround || reach is null || reach.Flow < SettledLand.HamletFlow || !reach.Nodes.Any(NearNode))
                    => "a hamlet by no river or stream to farm beside",
                SettlementKind.Farmstead when place.Reason != SettlementReason.Outfield
                    || places.FirstOrDefault(p => p.Name == place.Parent && about.Contains(p.Kind)) is not Settlement parent
                    || !parent.Farmed || places.Where(p => about.Contains(p.Kind) && p.Farmed).MinBy(p => Distance(p, place)) != parent
                    => "a farmstead outside the outfield of the farmed settlement it names",
                SettlementKind.TradingPost when place.Reason == SettlementReason.HeadPastTowns && (reach is null || !heads.Contains(reach.Id) || !NearNode(reach.Source))
                    => "a trading post at no head of navigation",
                SettlementKind.TradingPost when place.Reason == SettlementReason.PassFoot && !passFeet.Any(NearPoint) => "a trading post at no pass's foot",
                SettlementKind.TradingPost when place.Reason == SettlementReason.TowerApproach && !approaches.Any(NearPoint) => "a trading post on no tower's approach",
                SettlementKind.TradingPost when place.Reason == SettlementReason.FarShore && !shores.Any(NearPoint) => "a trading post on no lake's far shore",
                SettlementKind.TradingPost when place.Reason is not (SettlementReason.HeadPastTowns or SettlementReason.PassFoot or SettlementReason.TowerApproach or SettlementReason.FarShore)
                    => "a trading post where the settled country meets no wild",
                _ => null,
            };
        }

        Settlement[] laid = [.. SettledLand.For(map)];
        string[] broken = [.. laid.Select(place => Wrong(place) is string why ? $"{place.Kind} {place.Name}: {why}" : null).OfType<string>()];
        Check.That(laid.Length > 0 && broken.Length == 0,
            $"seed {seed}: each laid settlement stands by its kind's site rule on the land ({broken.Length} of {laid.Length} do not{(broken.Length > 0 ? $"; first {broken[0]}" : "")})");

        // The rule reads the land: a settlement told to another river, another reason or another farm is turned away.
        Reach Far(Settlement place) => network.Reaches.Where(r => r.Class >= Navigability.Canoe && r.Flow >= SettledLand.HamletFlow)
            .MaxBy(r => r.Nodes.Min(n => Math.Abs(grid.X(n) - place.X) + Math.Abs(grid.Z(n) - place.Z)))!;
        List<string> accepted = [];
        foreach (SettlementKind kind in SettledLand.Order)
        {
            if (laid.FirstOrDefault(p => p.Kind == kind) is not Settlement place) continue;
            List<(string What, Settlement Broken)> wrongs = [];
            if (kind is SettlementKind.Port or SettlementKind.Village || (kind == SettlementKind.Hamlet && trails is null))
            {
                wrongs.Add(("with no reach", place with { Reach = -1 }));
                wrongs.Add(("on a far river", place with { Reach = Far(place).Id }));
            }

            if (kind == SettlementKind.Village) wrongs.Add(("as a trading post's reason", place with { Reason = SettlementReason.FarShore }));
            // A hamlet moved onto the nearest canoe river, or one no path reaches (#11482).
            if (kind == SettlementKind.Hamlet && trails is not null)
            {
                int river = water.MinBy(n => Math.Pow(grid.X(n) - place.X, 2) + Math.Pow(grid.Z(n) - place.Z, 2));
                wrongs.Add(("beside a river", place with { X = grid.X(river), Z = grid.Z(river) }));
                wrongs.Add(("with no path", place with { Name = place.Name + " unreached" }));
            }
            if (kind == SettlementKind.Farmstead && laid.FirstOrDefault(p => p.Kind == SettlementKind.Farmstead && p.Parent != place.Parent) is Settlement other)
                wrongs.Add(("in another settlement's outfield", place with { Parent = other.Parent }));
            if (kind == SettlementKind.TradingPost)
            {
                wrongs.Add(("on a far river's head", place with { Reason = SettlementReason.HeadPastTowns, Reach = Far(place).Id }));
                wrongs.Add(("given a field of its own", place with { Field = Math.Min(1, place.Field + 0.05) }));
            }

            accepted.AddRange(wrongs.Where(w => Wrong(w.Broken) is null).Select(w => $"{kind} {place.Name} {w.What}"));
        }

        Check.That(accepted.Count == 0, $"seed {seed}: a settlement whose river, reason, farm or field the land does not bear out is turned away ({(accepted.Count == 0 ? "every one" : string.Join(", ", accepted))})");
        double clear = settled.Of(SettlementKind.TradingPost)?.ClearOfTownsMetres ?? 0;
        Check.That(laid.Where(p => p.Kind == SettlementKind.TradingPost).All(post => places.Where(p => Settlement.IsTown(p.Kind)).All(town => Distance(town, post) >= clear)),
            $"seed {seed}: every trading post stands at least {clear / 1000:F0} km from any port or town");

        Settlement[] lived = [.. places.Where(p => p.Kind != SettlementKind.Hold)];
        int dense = lived.Count(p => field.Density(p.X, p.Z, p.Kind) >= DenseCountry);
        int wild = laid.Count(p => field.Density(p.X, p.Z, p.Kind) <= 0
            || design.BeyondFrontier(p.X / radius, p.Z / radius) || design.InNeck(p.X / radius, p.Z / radius)
            || drainage.GroundAt(p.X, p.Z) > settled.HighestGroundMetres);
        Console.WriteLine($"settled land, seed {seed}: {dense} of {lived.Length} in the densest country, {lived.Count(p => p.X < 0)} in the west");
        Check.That(dense >= lived.Length * LeastDenseShare,
            $"seed {seed}: the settled land clusters in the densest country ({dense} of {lived.Length}, at least {LeastDenseShare:P0})");
        Check.That(wild == 0, $"seed {seed}: nothing is laid in the frontier, the neck, the high country or where the design's areas give no density ({wild})");
        Check.That(SettledLand.Lay(map, design, drainage, Settlements.For(map)).Laid.SequenceEqual(laid),
            $"seed {seed}: the settled land is laid the same way every time");
        Check.That(places.Select(p => p.Key).Distinct().Count() == places.Length, $"seed {seed}: every settlement's key is its own");
        Types(map, design, field, places);
    }

    /// <summary>
    /// The settlement types (#11482; Patch 2026-12-08, board post den-01M9A6EMTZ39VQK9821P5V5ZYG): one capital, the start port; every
    /// river town on fresh water, farmed, with farmsteads about it; villages and hamlets farmed; a port farmed as its land bears;
    /// trading posts never farmed and no farmstead gathered about them.
    /// </summary>
    private static void Types(WorldMap map, ContinentDesign design, SettlementField field, Settlement[] places)
    {
        ulong seed = map.Configuration.Seed;
        WaterNetwork network = MapRegions.For(map).Drainage.Network;
        MapGrid grid = network.Grid;
        Settlement start = Settlements.For(map)[0];
        Settlement[] capitals = [.. places.Where(p => p.Capital)];
        Check.That(capitals.Length == 1 && capitals[0] == start && start.Kind == SettlementKind.Port,
            $"seed {seed}: one capital, the start port ({string.Join(", ", capitals.Select(p => p.Name))})");
        Check.Equal(SettlementNames.Shared.Capital, start.Name, $"seed {seed}: the capital takes its settled name (#11519)");
        string[] twice = [.. places.GroupBy(p => p.Name).Where(g => g.Count() > 1).Select(g => g.Key)];
        Check.That(twice.Length == 0, $"seed {seed}: every place's name, its key, is its own ({string.Join(", ", twice)} twice)");

        // Settlement names align with their valley's primary settler shading, and Keld-anchored sites draw both Keldmouth (at the Keld estuary) and Keld Crossing (on the Keld main stem) (#11726, R11726-1, R11726-5).
        MapDrainage drainage = MapRegions.For(map).Drainage;
        int keldMouth = WorldValley.KeldMouthReach(map, drainage);
        AssertKeldAnchors(map, drainage, places);
        List<string> shadingMismatches = [];
        foreach (Settlement place in places)
        {
            ResolvedValley valley = WorldValley.Resolve(map, drainage, keldMouth, place.Reach, place.X, place.Z);
            if (!string.Equals(place.Shading, valley.PrimaryShading, StringComparison.Ordinal))
                shadingMismatches.Add($"{place.Kind} {place.Name} (settlement.Shading={place.Shading} != valley {valley.PrimaryShading})");
            if (place.Capital || !SettlementNames.Named.Contains(place.Kind)) continue;
            string? pool = SettlementNames.Shared.PoolOf(place.Name);
            if (pool is null or "keld") continue;
            if (!string.Equals(pool, valley.PrimaryShading, StringComparison.Ordinal))
            {
                // Only allowed if that kind's valley shading pool was completely exhausted on this seed.
                int inPool = SettlementNames.Shared.Of(place.Kind, valley.PrimaryShading).Length;
                int usedFromPool = places.Count(p => p.Kind == place.Kind && SettlementNames.Shared.PoolOf(p.Name) == valley.PrimaryShading);
                if (usedFromPool < inPool)
                    shadingMismatches.Add($"{place.Kind} {place.Name} ({pool} != valley {valley.PrimaryShading})");
            }
        }

        Check.That(shadingMismatches.Count == 0,
            $"seed {seed}: every non-Keld settlement name matches its valley's primary shading ({string.Join(", ", shadingMismatches.Take(5))})");

        Settlement[] towns = [.. places.Where(p => p.Kind == SettlementKind.Town)];
        int Farmsteads(Settlement place) => places.Count(p => p.Kind == SettlementKind.Farmstead && p.Parent == place.Name);
        string[] salt = [.. towns.Where(t => t.Reach >= 0 && SettledLand.OnSaltWater(map, network, network.Reaches[t.Reach])).Select(t => t.Name)];
        string[] bare = [.. towns.Where(t => !t.Farmed || Farmsteads(t) == 0).Select(t => t.Name)];
        Console.WriteLine($"settlement types, seed {seed}: capital {start.Name}; towns' farmsteads {string.Join(", ", towns.Select(Farmsteads))}; "
            + $"ports {string.Join(", ", places.Where(p => p.Kind == SettlementKind.Port).Select(p => $"{p.Name} {(p.Farmed ? "farmed" : "unfarmed")}"))}");
        Check.That(towns.Length > 0 && salt.Length == 0, $"seed {seed}: every river town stands on fresh water, none at a mouth on the open sea ({string.Join(", ", salt)})");
        Check.That(bare.Length == 0, $"seed {seed}: every river town is farmed, with farmsteads in its outfield ({string.Join(", ", bare)})");

        string[] unfarmed = [.. places.Where(p => p.Kind is SettlementKind.Village or SettlementKind.Hamlet && !p.Farmed).Select(p => p.Name)];
        Check.That(unfarmed.Length == 0, $"seed {seed}: every village and hamlet is farmed ({string.Join(", ", unfarmed)})");
        Settlement[] posts = [.. places.Where(p => p.Kind == SettlementKind.TradingPost)];
        Check.That(posts.Length > 0 && posts.All(p => !p.Farmed && Farmsteads(p) == 0), $"seed {seed}: no trading post is farmed, and no farmstead gathers about one");
        // A port is farmed as its land bears: where the farmstead field reaches the farmstead's least.
        DesignSettlements settled = design.Settlements!;
        Settlement[] ports = [.. places.Where(p => p.Kind == SettlementKind.Port)];
        bool Bears(Settlement port) => field.At(grid.Nearest(port.X, port.Z), SettlementKind.Farmstead) >= settled.Of(SettlementKind.Farmstead)!.LeastField;
        Check.That(settled.Of(SettlementKind.Port)!.Farmland == SettlementFarmland.Optional && ports.All(p => p.Farmed == Bears(p) || Settlement.IsTown(p.Kind) && p.Field == 0),
            $"seed {seed}: a port is farmed where its land bears farming and not otherwise ({string.Join(", ", ports.Select(p => $"{p.Name} {p.Farmed}/{Bears(p)}"))})");
        Check.That(places.Where(p => p.Kind == SettlementKind.Farmstead).All(f => places.Any(p => p.Name == f.Parent && p.Farmed)),
            $"seed {seed}: every farmstead gathers about a farmed place");
    }

    internal static void KeldAnchors(WorldMap map)
    {
        MapDrainage drainage = MapRegions.For(map).Drainage;
        Settlement[] places = [.. SettledLand.All(map)];
        AssertKeldAnchors(map, drainage, places);
    }

    private static void AssertKeldAnchors(WorldMap map, MapDrainage drainage, Settlement[] places)
    {
        ulong seed = map.Configuration.Seed;
        WaterNetwork network = drainage.Network;
        MapGrid grid = network.Grid;
        Settlement start = places.Single(p => p.Capital);
        int keldMouth = WorldValley.KeldMouthReach(map, drainage);
        HashSet<int> keldTrunk = WorldValley.KeldTrunkReaches(map, drainage);
        double keldMouthX = keldMouth >= 0 && keldMouth < network.Reaches.Count ? grid.X(SettledLand.Shore(network.Reaches[keldMouth])) : start.X;
        double keldMouthZ = keldMouth >= 0 && keldMouth < network.Reaches.Count ? grid.Z(SettledLand.Shore(network.Reaches[keldMouth])) : start.Z;

        Settlement? keldmouth = places.FirstOrDefault(p => p.Name == "Keldmouth");
        Check.That(keldmouth is not null,
            $"seed {seed}: Keld-estuary site places Keldmouth (#11726 R11726-1)");
        if (keldmouth is not null)
        {
            double distKm = double.Hypot(keldmouth.X - keldMouthX, keldmouth.Z - keldMouthZ) / 1000.0;
            double maxKm = SettledLand.KeldEstuaryRadiusMetres / 1000.0;
            ResolvedValley kmValley = WorldValley.Resolve(map, drainage, keldMouth, keldmouth.Reach, keldmouth.X, keldmouth.Z);
            Console.WriteLine($"Keldmouth, seed {seed}: {keldmouth.Kind} at ({keldmouth.X:0}, {keldmouth.Z:0}), reach={keldmouth.Reach}, parent={keldmouth.Parent}, {distKm:0.0} km from Keld mouth ({keldMouth}), geography={kmValley.Geography}");
            Check.That(distKm <= maxKm && kmValley.Geography.HasFlag(ValleyGeography.Keld) && keldmouth.Parent == start.Name,
                $"seed {seed}: Keldmouth must stand at the Keld estuary beside {start.Name} (got {distKm:0.0} km from Keld mouth, parent={keldmouth.Parent}, geography={kmValley.Geography}, reach={keldmouth.Reach})");
        }

        Settlement? keldCrossing = places.FirstOrDefault(p => p.Name == "Keld Crossing");
        Check.That(keldCrossing is not null && keldCrossing.Reach >= 0 && keldTrunk.Contains(keldCrossing.Reach),
            $"seed {seed}: Keld Crossing must stand on the Keld main stem (found={keldCrossing is not null}, reach={keldCrossing?.Reach})");
    }
}
