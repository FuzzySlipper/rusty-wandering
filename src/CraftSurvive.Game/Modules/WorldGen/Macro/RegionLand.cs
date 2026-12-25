using RustyWorlds.Land;

namespace CraftSurvive.Game.Modules.WorldGen;

/// <summary>
/// This game's numbers for the land that is walked on a continent: hills and spurs a few hundred metres across that its kilometre lattice
/// can't carry, the rivers of its whole drainage, and the valleys down to them. Rusty Worlds makes it (<see cref="MapDrainage"/>,
/// <see cref="MapRegions"/>).
/// </summary>
internal static class RegionLand
{
    internal static FineLandSettings Numbers(ValleyRecipe valleys) => new()
    {
        Wavelength = 2400,
        Octaves = 5,
        Persistence = 0.5,
        Rough = 70,
        LevelShare = 0.2,
        // Steep country carries spurs and ravines strong enough to break drainage into a branching network, not parallel rills down one face.
        RoughOnSlopes = 1200,
        CoastFade = 20,
        LeastCut = 9,
        DryRain = 0.4,
        DampRain = 0.8,
        NetworkSpacing = MapDrainage.Spacing,
        NetworkSteps = 8,
        NetworkErosion = new() { RiversSoften = valleys.ValleyRock, SoftensFrom = ValleyRules.SoftFromKm2, SoftensInFull = ValleyRules.SoftFullKm2 },
        RiverFrom = RiverShaping.Water.RiverFrom,
        Valleys = new()
        {
            Share = valleys.Incision,
            ReliefShare = ValleyRules.ReliefShare,
            ReliefFrom = ValleyRules.ReliefFromKm2,
            ReliefInFull = ValleyRules.ReliefFullKm2,
            ReliefReach = ValleyRules.ReliefReachMetres,
            LevelDepth = ValleyRules.RiverMetres,
            LevelCatchment = ValleyRules.RiverReferenceKm2,
            LevelPower = ValleyRules.RiverExponent,
            Deepest = ValleyRules.DeepestMetres,
            GentlestSide = ValleyRules.GentlestSide,
            SidePerRough = ValleyRules.SidePerRuggedMetre,
            SteepestSide = ValleyRules.SteepestSide,
            NetworkSide = ValleyRules.DrainageSideShare,
            OpensFrom = ValleyRules.SeedKm2,
        },
        PieceSize = MapRegions.TileSpacing,
        PieceBlend = MapRegions.BlendHalfWidth,
        PieceMargin = MapRegions.TileMargin,
        PieceSpacing = MapGrid.TargetSpacing,
        PieceSteps = 14,
        Steepest = 0.84,
        SlidePasses = 12,
        RiverHold = 24,
        BankGuard = ValleyRules.BankGuardMetres,
    };
}
