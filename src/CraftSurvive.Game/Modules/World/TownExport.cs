using CraftSurvive.Game.Modules.Towns;
using CraftSurvive.Game.Modules.WorldGen;

namespace CraftSurvive.Game.Modules.World;

/// <summary>
/// Maps a seated <see cref="TownSite"/> to its <see cref="ExportedTown"/> record (#11125, #12640)
/// without pulling in <see cref="WorldExportDebugModule"/> or live <see cref="WorldCatalog"/> wiring.
/// </summary>
internal static class TownExport
{
    /// <summary>A town as the export writes it; the live debug module and offline exporter share this mapping.</summary>
    internal static ExportedTown From(TownSite town, Func<TownSite, string, string>? keeperName = null)
    {
        (double arrivalX, double arrivalZ) = town.Arrival;
        Settlement settlement = town.Settlement;
        Dictionary<string, string> keepers = town.ServiceNames.Keys.ToDictionary(
            service => service,
            service => keeperName?.Invoke(town, service) ?? service,
            StringComparer.Ordinal);
        return new(town.Key, town.Name, settlement.Kind, settlement.Reason, town.Frame.X, town.Frame.Z, town.Frame.Y,
            town.Frame.FacingX, town.Frame.FacingZ, arrivalX, arrivalZ, town.Recipe, town.Plan.Source, town.Plan.Describe, town.Palette,
            settlement.Reach, settlement.Score, settlement.Shelter, settlement.Flat, town.ServiceNames, keepers);
    }
}
