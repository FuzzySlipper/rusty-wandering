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

        bool Rule(Settlement place)
        {
            DesignSettlementKind targets = settled.Of(place.Kind)!;
            SettlementKind[] about = SettledLand.GathersAbout(place.Kind);
            if (about.Length > 0)
            {
                double nearest = places.Where(p => about.Contains(p.Kind)).Min(p => Distance(p, place));
                if (targets.WithinMetres is [double least, double most] && (nearest < least - SeatedSlackMetres || nearest > most)) return false;
            }

            bool reason = place.Kind switch
            {
                SettlementKind.Port => place.Reason == SettlementReason.Mouth,
                SettlementKind.Village => place.Reason is SettlementReason.StreamMeeting or SettlementReason.Ford,
                SettlementKind.Hamlet => place.Reason == SettlementReason.FarmingGround,
                SettlementKind.Farmstead => place.Reason == SettlementReason.Outfield,
                SettlementKind.TradingPost => place.Reason is SettlementReason.HeadPastTowns or SettlementReason.PassFoot or SettlementReason.TowerApproach or SettlementReason.FarShore,
                _ => true,
            };
            return reason && place.Field >= targets.LeastField && place.Field <= targets.MostField;
        }

        Settlement[] laid = [.. SettledLand.For(map)];
        Settlement[] broken = [.. laid.Where(place => !Rule(place))];
        Check.That(laid.Length > 0 && broken.Length == 0,
            $"seed {seed}: each laid settlement stands by its kind's site rule and field ({broken.Length} of {laid.Length} do not{(broken.Length > 0 ? $", first {broken[0].Kind} {broken[0].Name}" : "")})");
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
        Check.That(SettledLand.Lay(map, design, drainage, Settlements.For(map)).Select(p => p.Key).SequenceEqual(laid.Select(p => p.Key)),
            $"seed {seed}: the settled land is laid the same way every time");
        Check.That(places.Select(p => p.Key).Distinct().Count() == places.Length, $"seed {seed}: every settlement's key is its own");
    }
}
