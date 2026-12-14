using System.Globalization;

namespace CraftSurvive.Game.Modules.WorldGen;

/// <summary>
/// Resolved continental valley identity, geography traits, and primary settler shading for a site (#11726), shared by
/// settlement naming (<see cref="Settlements"/>, <see cref="SettledLand"/>) and live town population resolution
/// (<c>CraftSurviveProduct</c>).
/// </summary>
internal readonly record struct ResolvedValley(
    string Key,
    int ValleyReach,
    ValleyGeography Geography,
    string PrimaryShading);

/// <summary>
/// Resolves a site's valley key, <see cref="ValleyGeography"/>, and primary settler shading against a continental
/// <see cref="WorldMap"/> and its walked <see cref="MapDrainage"/> (#11726).
/// </summary>
internal static class WorldValley
{
    /// <summary>Returns the Keld (Great River) mouth reach id on <paramref name="drainage"/>, or -1 if none exists.</summary>
    internal static int KeldMouthReach(WorldMap map, MapDrainage drainage)
    {
        if (ContinentDesign.For(map.Configuration.Size) is ContinentDesign design
            && GreatRiverCourse.For(design, map.Configuration.Contract.GeographyNoiseSeed) is GreatRiverCourse course
            && GreatRiverTrunk.MouthOf(drainage.Network, course, map.Radius) is Reach trunkMouth)
        {
            return trunkMouth.Id;
        }

        Reach? largest = drainage.Network.Mouths
            .OrderByDescending(r => r.CatchmentSquareKilometres)
            .ThenBy(r => r.Id)
            .FirstOrDefault();
        return largest?.Id ?? -1;
    }

    /// <summary>
    /// Returns the set of reach ids forming the Keld's main stem (from its mouth upstream along the largest tributary at
    /// each confluence), used to anchor Keld-named towns and villages directly on the Great River (#11726).
    /// </summary>
    internal static HashSet<int> KeldTrunkReaches(WorldMap map, MapDrainage drainage)
    {
        HashSet<int> stem = [];
        int mouth = KeldMouthReach(map, drainage);
        if (mouth < 0) return stem;

        WaterNetwork network = drainage.Network;
        Dictionary<int, Confluence> into = [];
        foreach (Confluence confluence in network.Confluences)
            into[confluence.Outflow] = confluence;

        int current = mouth;
        while (stem.Add(current) && into.TryGetValue(current, out Confluence? confluence) && confluence.Inflows.Length > 0)
        {
            Reach main = confluence.Inflows
                .Select(r => network.Reaches[r])
                .OrderByDescending(r => r.CatchmentSquareKilometres)
                .ThenBy(r => r.Id)
                .First();
            current = main.Id;
        }

        return stem;
    }

    /// <summary>Resolves the valley key, geography traits, and primary shading for a site at (<paramref name="x"/>, <paramref name="z"/>).</summary>
    internal static ResolvedValley Resolve(
        WorldMap map,
        MapDrainage drainage,
        int keldMouthReachId,
        int reach,
        double x,
        double z)
    {
        IReadOnlyList<Reach> reaches = drainage.Network.Reaches;
        int valleyReach = ValleyRegion.ValleyReach(
            reach,
            i => reaches[i].Downstream,
            i => reaches[i].CatchmentSquareKilometres,
            reaches.Count);

        string valleyKey;
        double vx, vz;
        if (valleyReach >= 0)
        {
            Reach vr = reaches[valleyReach];
            valleyKey = string.Create(CultureInfo.InvariantCulture,
                $"reach:{drainage.Grid.X(vr.Source):F0}:{drainage.Grid.Z(vr.Source):F0}");
            int midNode = vr.Nodes[vr.Nodes.Length / 2];
            vx = drainage.Grid.X(midNode);
            vz = drainage.Grid.Z(midNode);
        }
        else
        {
            valleyKey = ValleyRegion.Key(-1, _ => -1, _ => 0, _ => "", 0, x, z);
            (vx, vz) = ValleyRegion.CellCentre(x, z);
        }

        MapSample sample = map.Sample(vx, vz);
        MapBiome biome = WorldMap.Biome(sample);
        bool onKeld = valleyReach >= 0
            && keldMouthReachId >= 0
            && ValleyRegion.MouthReach(valleyReach, i => reaches[i].Downstream, reaches.Count) == keldMouthReachId;
        double catchment = valleyReach >= 0 ? reaches[valleyReach].CatchmentSquareKilometres : 0;
        bool isMouth = valleyReach >= 0 && reaches[valleyReach].Mouth;
        bool nearSea = isMouth || ValleyRegion.IsNearSea(vx, vz, (sx, sz) => map.Sample(sx, sz).Elevation < GenerationConstants.WaterLevel);
        double radius = map.Radius;
        double? normX = radius > 0 ? vx / radius : null;
        double? normZ = radius > 0 ? vz / radius : null;

        ValleyGeography geography = ValleyRegion.Classify(
            biome, sample.Elevation, sample.Moisture, onKeld, valleyReach >= 0, catchment, isMouth, nearSea, normX, normZ);
        string shading = ValleyRegion.PrimaryShading(valleyKey, geography);
        return new(valleyKey, valleyReach, geography, shading);
    }
}
