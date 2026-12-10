using Diagnostic.Presentation.Vehicles;
using Microsoft.Extensions.Logging;
using VehicleData;

namespace Diagnostic.Desktop.Composition;

/// <summary>
/// Builds the application's <see cref="VehicleCatalog"/>: the per-user writable definition file in LocalAppData
/// (<see cref="VehicleDataService.CreateDefault"/>) plus the seed file shipped next to the executable.
/// Nothing is read or copied here; the load happens at start-up in <see cref="VehicleCatalog.InitializeAsync"/>.
/// </summary>
public static class VehicleCatalogFactory
{
    public static VehicleCatalog CreateDefault(ILogger<VehicleCatalog>? logger = null) =>
        new(VehicleDataService.CreateDefault(), ResolveSeedPath(), logger);

    /// <summary>
    /// The seed file: VEHICLE_DEFS_JSON when it points to an existing file, otherwise "vehicle-definitions.json" next to
    /// the application. When neither exists the next-to-the-app path is returned, so the start-up load reports a missing
    /// seed (DB_SEED_NOT_FOUND) instead of failing silently.
    /// </summary>
    internal static string ResolveSeedPath(string? baseDirectory = null) =>
        DefinitionDataLocator.Resolve(explicitPath: null, baseDirectory: baseDirectory)
        ?? Path.Combine(baseDirectory ?? AppContext.BaseDirectory, DefinitionDataLocator.DefaultFileName);
}
