using System.Globalization;
using CraftSurvive.Game.Modules.Content;
using CraftSurvive.Game.Modules.WorldGen;
using CraftSurvive.Game.Modules.Terrain;
using CraftSurvive.Game.Modules.Towns;
using CraftSurvive.Game.Tests;
using Rusty.Engine;
using RustyWorlds.Land;

/// <summary>
/// The water network as data and the settlements chosen on it (#9875), on the default continent: reaches
/// join downstream with their flow growing, navigability follows the thresholds, the heads of navigation end
/// what the sea reaches, the floodplain is land; one sea port and the river towns stand on the playable
/// peninsula off the floodplain, spaced apart, the same every time.
/// </summary>
internal static class NetworkChecks
{
    /// <summary>How far past its reach's half width an estimated seat (#9895) may stand from the centre line (m): the old flat pad's radius.</summary>
    private const double EstimatedSeatMetres = 24;

    private static readonly Lazy<TownContent> SharedTowns = new(() =>
    {
        string directory = Path.Combine(AppContext.BaseDirectory, "Content");
        return TownContent.Read(new ProductContent(Directory.GetFiles(directory, "*", SearchOption.AllDirectories)
            .Select(file => new ProductContentFile(System.Text.Encoding.UTF8.GetBytes(Path.GetRelativePath(directory, file).Replace('\\', '/')), File.ReadAllBytes(file)))
            .ToArray()));
    });

    /// <summary>The bankfull stage and where a settlement stands, as pure rules (#9875 review).</summary>
    internal static void Rules()
    {
        SeatOnMeasuredShore();
        // A canoe river at the least depth the sizing allows still rises to its bank in a flood.
        double canoe = RiverShaping.Waterways.CanoeFlow, width = 2 * RiverGeometry.HalfWidth(canoe);
        double bank = RiverGeometry.Stage(3 * canoe, width, 0.001) - RiverGeometry.Stage(canoe, width, 0.001);
        Check.That(RiverGeometry.Depth(canoe) == RiverGeometry.MinimumDepth && bank > 0.3,
            $"a clamped-depth canoe river still has a bank to its bankfull stage ({bank:F2} m)");
        double gentle = RiverGeometry.Stage(800, 64, 0.0003) - RiverGeometry.Stage(200, 64, 0.0003);
        double steep = RiverGeometry.Stage(800, 64, 0.003) - RiverGeometry.Stage(200, 64, 0.003);
        double wide = RiverGeometry.Stage(800, 128, 0.0003) - RiverGeometry.Stage(200, 128, 0.0003);
        Check.That(steep < gentle && wide < gentle, $"a steeper or wider channel rises less to the same flood ({gentle:F2} m, steeper {steep:F2} m, wider {wide:F2} m)");

        // A settlement moved off its river keeps every rule where it ends up: the nearest dry cell lies
        // inside another settlement's spacing, so it stands on the nearest cell outside it instead.
        LandGrid grid = new(20, 250, 2500);
        int candidate = (10 * grid.Side) + 10;
        double crowdX = grid.X(candidate) - 300, crowdZ = grid.Z(candidate);
        bool Usable(int i) => i != candidate && Math.Sqrt(Math.Pow(grid.X(i) - crowdX, 2) + Math.Pow(grid.Z(i) - crowdZ, 2)) >= 500;
        int? stood = grid.NearestWhere(candidate, Usable, Settlements.StandSearchCells);
        Check.That(stood is int site && Usable(site) && site == candidate + 1,
            $"a relocated settlement stands on the nearest cell where every rule holds ({stood})");
    }

    internal static void Run(WorldMap continent)
    {
        MapDrainage drainage = MapRegions.For(continent).Drainage;
        Waterways network = drainage.Network;
        MapGrid grid = MapSteps.Of(network.Grid);
        Check.That(network.Reaches.Count > 0 && network.Mouths.Any(), $"the network has reaches ({network.Reaches.Count}) and mouths");

        bool joined = true, growing = true, classes = true, routing = true;
        foreach (Reach reach in network.Reaches)
        {
            if (reach.Downstream >= 0)
            {
                Reach next = network.Reaches[reach.Downstream];
                joined &= next.Source == reach.Outlet && !reach.Mouth;
                growing &= next.Flow + 1e-9 >= reach.Flow;
            }

            joined &= !reach.Mouth || drainage.ElevationAt(reach.Outlet) < GenerationConstants.WaterLevel;
            classes &= reach.Class == Navigability.None || reach.Flow >= RiverShaping.Waterways.CanoeFlow;
            classes &= reach.Class < Navigability.Boat || reach.Flow >= RiverShaping.Waterways.BoatFlow;
            classes &= reach.Class < Navigability.Great || reach.Flow >= RiverShaping.Waterways.GreatFlow;
            routing &= reach.FullFlow >= reach.Flow && reach.BankHeight >= 0 && reach.Velocity > 0 && reach.Length > 0;
        }

        Check.That(joined, "each reach flows into the reach starting at its outlet, and a mouth's outlet is the sea");
        Check.That(growing, "flow never falls downstream");
        Check.That(classes, "navigability follows the least flows a canoe, a boat and a great river need");
        Check.That(routing, "every reach carries what routing the stage needs: bankfull flow over the mean, a bank, a speed and a storage time");

        bool heads = network.BoatHeads.All(h => network.BoatFromSea(h) && network.CanoeFromSea(h))
            && network.Reaches.Where(r => r.Downstream >= 0 && network.BoatFromSea(r.Id)).All(r => network.BoatFromSea(r.Downstream))
            && network.BoatHeads.All(h => !network.Reaches.Any(r => r.Downstream == h && network.BoatFromSea(r.Id)));
        Check.That(heads, "a boat reach is reached from the sea through boat reaches, and a head of navigation has none above it");
        bool plainIsLand = true;
        for (int i = 0; i < grid.Count; i++) plainIsLand &= !network.OnFloodPlain(i) || drainage.ElevationAt(i) >= GenerationConstants.WaterLevel;
        Check.That(plainIsLand, "the floodplain is land");

        IReadOnlyList<Settlement> settlements = Settlements.For(continent);
        ContinentDesign design = ContinentDesign.For(continent.Configuration.Size)!;
        Settlement[] ports = [.. settlements.Where(s => s.Kind == SettlementKind.Port)], towns = [.. settlements.Where(s => s.Kind == SettlementKind.Town)];
        Check.That(ports.Length == 1 && network.Reaches[ports[0].Reach].Mouth && network.Reaches[ports[0].Reach].SeaNode >= 0, "one sea port stands at a river's mouth on the open sea");
        Check.That(towns.Length == Settlements.TownCountFor(design), $"the continent has its {Settlements.TownCountFor(design)} river towns ({towns.Length})");
        double radius = continent.Radius;
        Check.That(settlements.All(s => !design.InNeck(s.X / radius, s.Z / radius) && !design.BeyondFrontier(s.X / radius, s.Z / radius)
            && design.LandAt(s.X / radius, s.Z / radius) is not { Forbidden: true }), "every settlement stands on the playable peninsula, out of the neck");
        // Settlements are chosen on dry ground off the floodplain, spaced apart; each town then stands at a
        // seat beside the water it serves (#9895), so the choice rules hold at the chosen sites.
        IReadOnlyList<Settlement> chosen = Settlements.Choose(continent, design, drainage);
        Check.That(chosen.All(s => !network.OnFloodPlain(grid.Nearest(s.X, s.Z)) && drainage.ElevationAt(grid.Nearest(s.X, s.Z)) >= GenerationConstants.WaterLevel),
            "every settlement is chosen on dry ground off the floodplain");
        bool spaced = true;
        for (int a = 0; a < chosen.Count; a++)
            for (int b = a + 1; b < chosen.Count; b++)
                spaced &= Math.Sqrt(Math.Pow(chosen[a].X - chosen[b].X, 2) + Math.Pow(chosen[a].Z - chosen[b].Z, 2)) >= Settlements.SpacingFor(design);
        foreach (PlacedSite hold in FrontierBound.For(continent)!.Sites.Where(site => site.Kind == nameof(SettlementKind.Hold)))
            spaced &= chosen.Where(t => t.Kind == SettlementKind.Town).All(t => Math.Sqrt(Math.Pow(t.X - hold.X, 2) + Math.Pow(t.Z - hold.Z, 2)) >= Settlements.SpacingFor(design));
        Check.That(spaced, $"settlements, and the hold, are chosen at least {Settlements.SpacingFor(design) / 1000:F0} km apart");
        Check.That(settlements.Select(s => s.Name).Distinct().Count() == settlements.Count, "every settlement has its own name");
        Check.That(Settlements.Choose(continent, design, drainage).SequenceEqual(chosen), "settlements are chosen the same way every time");
        Check.That(settlements.Select(s => s with { X = 0, Z = 0, Ground = default, ShoreMeasured = false, Walked = false }).SequenceEqual(chosen.Select(s => s with { X = 0, Z = 0, Ground = default })),
            "seating moves a settlement without changing which it is");
        bool seated = true;
        foreach ((Settlement site, Settlement seat) in chosen.Zip(settlements))
        {
            TownGround ground = seat.Ground;
            RiverPoint[] course = drainage.Shaped(seat.Reach);
            double fromSite = Math.Sqrt(Math.Pow(seat.X - site.X, 2) + Math.Pow(seat.Z - site.Z, 2));
            // The waterfront, a waterfront's width toward the water from the seat, is at the river's bank.
            double frontX = seat.X + (ground.FacingX * TownGround.Waterfront), frontZ = seat.Z + (ground.FacingZ * TownGround.Waterfront);
            RiverPoint nearest = course.MinBy(p => Math.Pow(p.X - frontX, 2) + Math.Pow(p.Z - frontZ, 2));
            double toCentre = Math.Sqrt(Math.Pow(nearest.X - frontX, 2) + Math.Pow(nearest.Z - frontZ, 2));
            // A measured town stands on the drawn shore, which may lie well off the reach's centre line; Shores checks it there.
            seated &= ground.X == seat.X && ground.Z == seat.Z && Math.Abs(Math.Sqrt((ground.FacingX * ground.FacingX) + (ground.FacingZ * ground.FacingZ)) - 1) < 1e-9
                && fromSite <= Settlements.StandReachMetres(network, seat.Reach) + MapDrainage.Spacing + nearest.HalfWidth && (seat.ShoreMeasured || toCentre <= nearest.HalfWidth + EstimatedSeatMetres)
                && ground.Height >= GenerationConstants.WaterLevel + TownGround.QuayMetres - 1e-9;
        }

        Check.That(seated, "each town is seated on its reach's bank, facing the water, its pad a quay's height over it");
        Check.That(towns.Count(t => network.MouthOf(t.Reach) == ports[0].Reach) >= 1, "towns spread up the port's own river first");
        Check.That(ports[0].Shelter is >= 0 and <= 1 && ports[0].Flat is >= 0 and <= 1 && ports[0].Score > 0, "the port is scored on its shelter and flat land as well as its flow");
        Console.WriteLine($"network: {network.Reaches.Count} reaches, {network.Mouths.Count()} mouths, {network.Confluences.Count} confluences, heads boat {network.BoatHeads.Count} canoe {network.CanoeHeads.Count}; "
            + string.Join("; ", settlements.Select(s => $"{s.Name} {s.Kind} {s.Reason} {network.Reaches[s.Reach].Flow:F0} m3/s at ({s.X / 1000:F0},{s.Z / 1000:F0}) km")));
    }

    /// <summary>A town stands on its measured shore (#10004): a synthetic river whose drawn water is off its centre line.</summary>
    private static void SeatOnMeasuredShore()
    {
        // A river running north-south, its centre line at x = 100 with an 8 m half width; the drawn water ends at x = 93.3, short of
        // where the estimate puts the bank (the half width and a margin back from the centre: x = 90).
        const double Waterline = 93.3, Surface = 20;
        RiverPoint[] course = [new(100, -500, Surface, 8, 2), new(100, 500, Surface, 8, 2)];
        Settlement site = new("Shoreham", SettlementKind.Town, 0, 40, 0, SettlementReason.Confluence, 1);
        static Settlements.ShoreSample River(double x, double z) => new(x > Waterline && x < 200 - Waterline, Surface);
        Settlement estimated = Settlements.Seat(site, course);
        Settlement measured = Settlements.Seat(site, course, River);
        double Front(Settlement s) => s.Ground.X + (s.Ground.FacingX * TownGround.Waterfront);
        Check.That(!estimated.ShoreMeasured && Math.Abs(Front(estimated) - 90) < 1e-9, "without a water reading the bank is estimated from the river's width");
        Check.That(measured.ShoreMeasured && Math.Abs(Front(measured) - Waterline) < .02, $"the waterfront stands where the water meets dry ground ({Front(measured):F2} m)");
        Check.That(Math.Abs(measured.Ground.Height - (Surface + TownGround.QuayMetres)) < 1e-9, "the pad stands a quay's height over the measured water");
        Check.That(measured.Ground.FacingX > Math.Cos(Math.PI / 180) && Math.Abs(measured.Ground.Z + (measured.Ground.FacingZ * TownGround.Waterfront) - 40) < 1e-9,
            "a straight shore across the reach keeps the town facing it, its waterfront on the line the shore was measured on");
        // The centre line may sit off the drawn water: water found past it, or only off to the near side, still finds the same shore.
        Check.That(Math.Abs(Front(Settlements.Seat(site, course, (x, z) => new(x > Waterline && x < 98, Surface))) - Waterline) < .02,
            "water found short of the centre line measures the same shore");
        Check.That(Math.Abs(Front(Settlements.Seat(site, course, (x, z) => new(x > 104, Surface))) - 104) < .02,
            "water found only past the centre line measures the shore there");
        Check.That(!Settlements.Seat(site, course, (x, z) => new(false, Surface)).ShoreMeasured, "where no water is found the estimate stands");
        // A shore at a slant across the reach: the town turns square onto it, its waterfront on the waterline it measured.
        const double Slant = 0.3;
        Settlement turned = Settlements.Seat(site, course, (x, z) => new(x > Waterline + (Slant * (z - 40)), Surface));
        double length = Math.Sqrt(1 + (Slant * Slant));
        double turnedFrontX = turned.Ground.X + (turned.Ground.FacingX * TownGround.Waterfront), turnedFrontZ = turned.Ground.Z + (turned.Ground.FacingZ * TownGround.Waterfront);
        Check.That(Math.Abs(turned.Ground.FacingX - (1 / length)) < .01 && Math.Abs(turned.Ground.FacingZ + (Slant / length)) < .01,
            $"a town faces square onto a slanting shore ({turned.Ground.FacingX:F3}, {turned.Ground.FacingZ:F3})");
        Check.That(Math.Abs(turnedFrontX - (Waterline + (Slant * (turnedFrontZ - 40)))) < .05, "its waterfront stands on the slanting shore's waterline");
        // However steeply the reach's centre line crosses the shore, the town faces square onto the shore.
        Settlement steep = Settlements.Seat(site, course, (x, z) => new(x > Waterline + (3 * (z - 40)), Surface));
        Check.That(Math.Abs(steep.Ground.FacingX - (1 / Math.Sqrt(10))) < .035 && Math.Abs(steep.Ground.FacingZ + (3 / Math.Sqrt(10))) < .035,
            $"a town faces square onto a shore its reach crosses steeply ({steep.Ground.FacingX:F3}, {steep.Ground.FacingZ:F3})");
    }

    /// <summary>
    /// Every seated town's waterfront lies where the drawn ground meets its water (#10004): along its facing, the recipe's walked
    /// ground (pad and all) crosses the water surface within the pad's shore fade of the waterfront, where the estimate it replaced
    /// could miss by metres.
    /// </summary>
    /// <summary>
    /// Every town's blocks meet the walked ground without a seam (#11402): the ground on each block is its level, neighbouring blocks
    /// are a metre apart at most and each step carries its edge, and where the pad meets the apron the ground rises no more than a
    /// metre a metre. These are the seams that broke rusty-dagger's towns.
    /// </summary>
    /// <summary>
    /// Every major port and town plus a representative sample of every walked settlement kind (sorted by region tile
    /// so heavy column-level checks do not thrash the region cache across all 200+ settlements).
    /// </summary>
    private static Settlement[] SampledWalked(WorldMap continent)
    {
        HashSet<string> majorKeys = [.. Settlements.For(continent).Select(s => s.Key)];
        IReadOnlyList<Settlement> all = Settlements.Walked(continent);
        List<Settlement> picked = [.. all.Where(s => majorKeys.Contains(s.Key) || s.Kind == SettlementKind.Port)];
        HashSet<string> seen = [.. picked.Select(s => s.Key)];
        foreach (IGrouping<SettlementKind, Settlement> group in all.Where(s => !seen.Contains(s.Key) && s.Kind != SettlementKind.Hold).GroupBy(s => s.Kind))
            picked.AddRange(group.OrderBy(s => (s.X * s.X) + (s.Z * s.Z)).Take(3));
        return [.. picked.OrderBy(s => MapRegions.TileAt(s.X, s.Z))];
    }

    internal static void Seams(WorldMap continent, TerrainRecipe recipe)
    {
        const double Tolerance = 1e-6, EdgeMetres = 4, PerimeterStep = 2;
        List<string> report = [];
        foreach (Settlement seat in SampledWalked(continent))
        {
            TownGround ground = seat.Ground;
            TownGrid grid = ground.Grid;
            Check.That(grid.Fit is TownFit.Level or TownFit.Dropped, $"{seat.Name}: its grid is levelled ({grid.Fit})");

            // On the grid, short of the quay's face at the waterfront, every column of the walked ground is its block's level.
            int off = 0, columns = 0;
            for (double along = ground.Landward + .5; along < (ground.Inland ? TownGround.Waterfront : TownGround.Waterfront - TownGround.ShoreFade); along += 1)
            for (double across = grid.AcrossMin + .5; across < ground.AcrossMax; across += 1)
            {
                (double wx, double wz) = ground.World(along, across);
                long x = (long)Math.Round(wx), z = (long)Math.Round(wz);
                (double la, double lc) = ground.Local(x, z);
                if ((!ground.Inland && la >= TownGround.Waterfront - TownGround.ShoreFade) || ground.LevelAt(x, z) is not double level) continue;
                columns++;
                if (Math.Abs(recipe.ContinuousHeightAt(x, z) - level) > Tolerance) off++;
            }

            Check.That(columns > 0 && off == 0, $"{seat.Name}: the walked ground on every block is its level ({off} of {columns} columns off)");

            // A metre between neighbours at most, and walls and steps the length of every step.
            bool stepped = true, edged = true;
            TownEdgePiece[] edges = [.. TownEdges.For(ground)];
            foreach (TownStep step in ground.Steps())
            {
                stepped &= step.High - step.Low <= TownGround.StepMetres;
                double length = Math.Sqrt(Square(step.ToAlong - step.FromAlong) + Square(step.ToAcross - step.FromAcross));
                double[] along = [.. edges.Where(e => e.Level == step.High && OnLine(step, e.Along, e.Across))
                    .Select(e => Math.Sqrt(Square(e.Along - step.FromAlong) + Square(e.Across - step.FromAcross))).Order()];
                edged &= along.SequenceEqual([TownEdges.WallMetres / 2, length / 2, length - (TownEdges.WallMetres / 2)]);
            }

            Check.That(stepped, $"{seat.Name}: no block stands more than a metre over its neighbour");
            Check.That(edged, $"{seat.Name}: every step carries its walls and steps end to end");

            // Out from the pad's land edges: the walked ground's steepest metre in the first few past the grid.
            double worst = 0;
            foreach ((double along, double across, double outAlong, double outAcross) in Perimeter(ground, PerimeterStep))
            {
                double last = Height(along, across);
                for (double t = 1; t <= EdgeMetres; t++)
                {
                    double here = Height(along + (outAlong * t), across + (outAcross * t));
                    worst = Math.Max(worst, Math.Abs(here - last));
                    last = here;
                }
            }

            Check.That(worst <= TownGround.StepMetres, $"{seat.Name}: where its pad meets the apron the ground steps a metre at most ({worst:F2} m)");
            report.Add(string.Create(CultureInfo.InvariantCulture,
                $"{seat.Name} {grid.Columns}x{grid.Rows} {grid.Fit} levels {grid.Levels.Min():F0}-{grid.Levels.Max():F0}, {ground.Steps().Count()} steps, apron edge {worst:F2} m"));

            double Height(double along, double across)
            {
                (double wx, double wz) = ground.World(along, across);
                return recipe.ContinuousHeightAt((long)Math.Round(wx), (long)Math.Round(wz));
            }
        }

        Console.WriteLine("town seams: " + string.Join("; ", report));

        static bool OnLine(TownStep step, double along, double across) =>
            Math.Abs(((step.ToAlong - step.FromAlong) * (across - step.FromAcross)) - ((step.ToAcross - step.FromAcross) * (along - step.FromAlong))) < 1e-6
            && along >= Math.Min(step.FromAlong, step.ToAlong) - 1e-6 && along <= Math.Max(step.FromAlong, step.ToAlong) + 1e-6
            && across >= Math.Min(step.FromAcross, step.ToAcross) - 1e-6 && across <= Math.Max(step.FromAcross, step.ToAcross) + 1e-6;
    }

    /// <summary>Points along a town grid's land edges (landward and both sides, short of the quay's face), each with its outward direction.</summary>
    /// <summary>
    /// Every settlement's town as the game stands it (#11402, R11402-2): its buildings each on one block, its doors and keepers on the
    /// walked ground, and its arrival point dry and level enough to stand on.
    /// </summary>
    internal static void Standing(WorldMap continent, TerrainRecipe recipe)
    {
        TownContent towns = SharedTowns.Value;
        double GroundAt(double x, double z) => recipe.ContinuousHeightAt((long)Math.Floor(x), (long)Math.Floor(z)) + FarGround.GroundTopFace;
        double DepthAt(double x, double z) =>
            recipe.WaterSurfaceAt((long)Math.Floor(x), (long)Math.Floor(z)) - recipe.ContinuousHeightAt((long)Math.Floor(x), (long)Math.Floor(z));
        int stood = 0;
        foreach (Settlement settlement in SampledWalked(continent))
        {
            if (TownSite.For(settlement, towns, GroundAt, DepthAt) is not TownSite site) continue;
            stood++;
            Check.That(towns.PalettesFor(settlement.Shading).Contains(site.Palette),
                $"{site.Name} ({settlement.Shading}): town architectural palette '{site.Palette}' is eligible for its valley shading (#11726 R11726-2)");
            IReadOnlyList<string> problems = TownStanding.Problems(site, towns.Kit, GroundAt, DepthAt);
            Check.That(problems.Count == 0, problems.Count == 0
                ? $"{site.Name}: its buildings stand on one block each, its doors, keepers and arrival on its ground"
                : string.Join("; ", problems));
        }

        Check.That(stood > 0, $"the continent's towns stand ({stood})");
    }

    /// <summary>
    /// Every village, hamlet, farmstead, trading post and further port of the settled land stands on the walked ground (#11452, #11453):
    /// seated beside its water on a measured shore, or inland where it has none, on a grid of its own size or smaller, none passed
    /// over, each with a sound plan laid by the country's rules for its own kind or from the port plan.
    /// </summary>
    internal static void Walked(WorldMap continent)
    {
        TownContent towns = SharedTowns.Value;
        Settlement[] placed = [.. SettledLand.For(continent).Where(settlement => Settlements.Walks(settlement.Kind))];
        Settlement[] walked = [.. Settlements.Walked(continent).Where(settlement => !Settlements.For(continent).Contains(settlement))];
        Check.That(placed.Length > 0 && placed.Select(s => s.Key).SequenceEqual(walked.Select(s => s.Key)),
            $"every one of the settled land's {string.Join(", ", placed.GroupBy(s => s.Kind).Select(kind => $"{kind.Count()} {kind.Key}"))} stands on the walked ground ({walked.Length} walked)");
        Check.That(Settlements.WalkedPassedOver(continent).Count == Settlements.PassedOver(continent).Count,
            $"no village, hamlet, farmstead, trading post or further port is passed over ({string.Join(", ", Settlements.WalkedPassedOver(continent).Except(Settlements.PassedOver(continent)).Select(s => $"{s.Name} ({s.Kind})"))})");
        int inland = 0, estimated = 0;
        foreach (Settlement settlement in walked)
        {
            TownGround ground = settlement.Ground;
            (int columns, int rows) = TownGround.Sized(settlement.Kind, settlement.Key);
            Check.That(settlement.Walked && ground.Grid.Fit is TownFit.Level or TownFit.Dropped && ground.Grid.Columns <= columns && ground.Grid.Rows <= rows,
                $"{settlement.Name} ({settlement.Kind}) stands levelled on {ground.Grid.Columns}x{ground.Grid.Rows} of its {columns}x{rows}");
            // A trading post (#11453) or a village (#11519) whose bank is under water stands back on its site.
            Check.That(ground.Inland == (settlement.Reach < 0 || Settlements.Farm(settlement.Kind)) || (ground.Inland && Settlements.StandsBack(settlement.Kind)),
                $"{settlement.Name} ({settlement.Kind}) stands inland only where it has no water or is a farm ({settlement.Reason})");
            if (ground.Inland) inland++;
            else if (!settlement.ShoreMeasured) estimated++;
            TownPlan? plan = TownPlanner.For(settlement, towns);
            IReadOnlyList<string> problems = plan is null ? ["no plan"] : [.. TownPlanner.Problems(plan, towns), .. plan.Source == "rules" ? TownPlanner.RoleProblems(plan, towns) : []];
            Check.That(problems.Count == 0 && (settlement.Kind != SettlementKind.Port ? plan!.Rural && plan.Kind == settlement.Kind : plan!.Source.StartsWith("port", StringComparison.Ordinal) || plan.Source == "rules"),
                problems.Count == 0 ? $"{settlement.Name}: {plan!.Source} {plan.Describe}" : $"{settlement.Name}: " + string.Join("; ", problems));
        }

        Console.WriteLine($"walked: {walked.Length} villages, hamlets, farmsteads, trading posts and further ports, {inland} inland, {estimated} on an estimated shore");

        // Each place seats within the bounds it was indexed by before it was seated (#11514): a seat or pad past them would never be
        // asked for where it stands, so its ground and its farmland would go unlaid there.
        List<string> strays = [];
        double tightest = double.PositiveInfinity;
        foreach (WalkedPlace place in Settlements.Walking(continent).All)
        {
            Settlement seated = place.Seated;
            TownGround ground = seated.Ground;
            double moved = Math.Sqrt(Math.Pow(seated.X - place.Site.X, 2) + Math.Pow(seated.Z - place.Site.Z, 2));
            double middle = Math.Sqrt(Math.Pow(ground.X - place.Site.X, 2) + Math.Pow(ground.Z - place.Site.Z, 2));
            double reach = middle + ground.ReachMetres;
            tightest = Math.Min(tightest, Math.Min(place.MoveMetres - Math.Max(moved, middle), place.ReachMetres - reach));
            if (moved > place.MoveMetres + BoundToleranceMetres || middle > place.MoveMetres + BoundToleranceMetres || reach > place.ReachMetres + BoundToleranceMetres)
                strays.Add(FormattableString.Invariant($"{seated.Name} ({seated.Kind}) moved {moved:F0}/{middle:F0} of {place.MoveMetres:F0} m, reaches {reach:F0} of {place.ReachMetres:F0} m"));
        }

        Console.WriteLine(FormattableString.Invariant($"walked bounds: {strays.Count} strays, tightest {tightest:F1} m to spare"));
        Check.That(strays.Count == 0, FormattableString.Invariant($"every walked place seats within its bounds (tightest {tightest:F1} m to spare){(strays.Count == 0 ? "" : ": " + string.Join("; ", strays))}"));
    }

    /// <summary>How far past its bounds (m) a seat may stand and still be within them: rounding only.</summary>
    private const double BoundToleranceMetres = 1e-6;

    /// <summary>
    /// Every settlement's town gets a sound plan (#11403): the rules every town keeps, and a rule-laid town's roles too; its streets
    /// drawn as the terrain's paving, its lanes, yards and gardens as trodden earth (#11423) and its grass as the country's topsoil,
    /// with no drapes, on a recipe that lays the plans' ground.
    /// </summary>
    internal static void Plans(WorldMap continent)
    {
        TownContent towns = SharedTowns.Value;
        TerrainRecipe recipe = continent.Configuration.CreateRecipe(EngineTerrainDraws.Shared, continent, TownPlanner.Laid(towns));
        List<string> report = [];
        foreach (Settlement settlement in SampledWalked(continent))
        {
            TownPlan? plan = TownPlanner.For(settlement, towns);
            Check.That(plan is not null, $"{settlement.Name} ({settlement.Kind}, {settlement.Ground.Grid.Columns}x{settlement.Ground.Grid.Rows}) gets a plan");
            if (plan is null) continue;
            IReadOnlyList<string> problems = [.. TownPlanner.Problems(plan, towns), .. plan.Source == "rules" ? TownPlanner.RoleProblems(plan, towns) : []];
            Check.That(problems.Count == 0, problems.Count == 0 ? $"{settlement.Name}: {plan.Source} {plan.Describe}" : string.Join("; ", problems));

            int streets = 0, paved = 0, yards = 0, earthen = 0, grass = 0, grassed = 0, farKept = 0;
            TownGround ground = settlement.Ground;
            foreach ((int column, int row, PlanCell cell) in plan.All())
            {
                TownBlock block = towns.Variants[cell.Variant];
                for (int x = 0; x < TownBlock.Tiles; x++)
                    for (int z = 0; z < TownBlock.Tiles; z++)
                    {
                        if (block.Ground[z, x] is BlockTile.Terrain or BlockTile.Water) continue;
                        System.Numerics.Vector2 middle = TownPlanner.InFrame(ground, column, row, new((x + .5f) * TownBlock.TileMetres, (z + .5f) * TownBlock.TileMetres));
                        (double wx, double wz) = ground.World(middle.X, middle.Y);
                        long cx = (long)Math.Floor(wx), cz = (long)Math.Floor(wz);
                        MapSample geography = recipe.Geography(cx, cz);
                        BlockId? top = recipe.TownTop(cx, cz, geography);
                        // The far field's ground at the tile, as its sampler decides a vertex there (#11423): the same paving
                        // and trodden earth, and the country's own ground on grass.
                        BlockId far = FarGround.At(recipe, wx, wz, geography, 0, recipe.ContinuousHeightAt(cx, cz), FarGround.CellMetres,
                            FarmSeason.EarlySummer).Block;
                        if (block.Ground[z, x] == BlockTile.Street) { streets++; if (top == BlockId.Paving) paved++; if (far == BlockId.Paving) farKept++; }
                        else if (block.Ground[z, x] == BlockTile.Grass) { grass++; if (top is BlockId.Grass or BlockId.DryGrass or BlockId.Dirt) grassed++; if (far is not (BlockId.Paving or BlockId.TrodEarth)) farKept++; }
                        else { yards++; if (top == BlockId.TrodEarth) earthen++; if (far == BlockId.TrodEarth) farKept++; }
                    }
            }

            // The country is paved only where a village's market stands (#11452, #11453); its ways are trodden lanes.
            Check.That((streets > 0 || plan.Rural) && paved == streets && earthen == yards && grassed == grass,
                $"{settlement.Name}: {paved} of {streets} street tiles paved, {earthen} of {yards} lane, yard and garden tiles trodden earth, {grassed} of {grass} grass tiles the country's topsoil");
            Check.That(farKept == streets + yards + grass,
                $"{settlement.Name}: the far field keeps {farKept} of {streets + yards + grass} tiles' town ground (paving, trodden earth, the country's own on grass)");
            report.Add($"{settlement.Name} {plan.Source} {plan.Columns}x{plan.Rows} arrival {plan.Arrival}: {plan.Describe}");
        }

        Console.WriteLine("town plans: " + string.Join("; ", report));
    }

    private static IEnumerable<(double Along, double Across, double OutAlong, double OutAcross)> Perimeter(TownGround ground, double step)
    {
        double waterside = ground.Inland ? TownGround.Waterfront : TownGround.Waterfront - TownGround.ShoreFade;
        for (double across = ground.Grid.AcrossMin; across <= ground.AcrossMax; across += step) yield return (ground.Landward, across, -1, 0);
        // An inland village's every side is land (#11452).
        if (ground.Inland)
            for (double across = ground.Grid.AcrossMin; across <= ground.AcrossMax; across += step) yield return (TownGround.Waterfront, across, 1, 0);
        for (double along = ground.Landward; along <= waterside; along += step)
        {
            yield return (along, ground.Grid.AcrossMin, 0, -1);
            yield return (along, ground.AcrossMax, 0, 1);
        }
    }

    private static double Square(double value) => value * value;

    internal static void Shores(WorldMap continent, TerrainRecipe recipe)
    {
        const double Look = 30, Step = 0.25, Tolerance = TownGround.ShoreFade + 0.5;
        MapDrainage drainage = MapRegions.For(continent).Drainage;
        bool Wet(double x, double z)
        {
            long column = (long)Math.Floor(x), row = (long)Math.Floor(z);
            return recipe.WaterSurfaceAt(column, row) > recipe.ContinuousHeightAt(column, row);
        }

        // How far from the waterfront, along the facing, the drawn ground first goes under water; none within the look.
        double? Drawn(TownGround ground, double frontX, double frontZ)
        {
            for (double t = -Look; t <= Look; t += Step)
                if (Wet(frontX + (ground.FacingX * t), frontZ + (ground.FacingZ * t)))
                    return t;
            return null;
        }

        IReadOnlyList<Settlement> settlements = Settlements.For(continent);
        List<string> report = [];
        bool measured = true, onShore = true;
        foreach (Settlement seat in settlements)
        {
            TownGround ground = seat.Ground;
            double frontX = ground.X + (ground.FacingX * TownGround.Waterfront), frontZ = ground.Z + (ground.FacingZ * TownGround.Waterfront);
            double? off = Drawn(ground, frontX, frontZ);
            // Half a block either side along the waterfront: how far the drawn shore strays from the waterfront's line.
            double? side = new[] { -16.0, 16.0 }.Select(across => Drawn(ground, frontX - (ground.FacingZ * across), frontZ + (ground.FacingX * across)))
                .Aggregate((double?)0, (worst, metres) => worst is double w && metres is double m ? Math.Max(w, Math.Abs(m)) : null);
            Settlement estimate = Settlements.Seat(Settlements.Choose(continent, ContinentDesign.For(continent.Configuration.Size), drainage)
                .Single(s => s.Name == seat.Name), drainage.Shaped(seat.Reach));
            double estimateOff = ((estimate.Ground.X - ground.X) * ground.FacingX) + ((estimate.Ground.Z - ground.Z) * ground.FacingZ);
            measured &= seat.ShoreMeasured;
            onShore &= off is double metres && Math.Abs(metres) <= Tolerance;
            report.Add($"{seat.Name} {(seat.ShoreMeasured ? "measured" : "ESTIMATED")} water {(off is double o ? $"{o:+0.0;-0.0} m" : "none")} from the waterfront ({(side is double w ? $"{w:F1} m" : "none")} half a block either side), estimate {estimateOff:+0.0;-0.0} m off");
        }

        Console.WriteLine("shores: " + string.Join("; ", report));
        Check.That(measured, "every town's shore is measured, not estimated");
        Check.That(onShore, $"every town's waterfront is within {Tolerance} m of where the drawn ground meets its water");
    }
}
