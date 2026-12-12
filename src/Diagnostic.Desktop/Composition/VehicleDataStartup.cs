using System.IO;
using Diagnostic.Presentation;
using VehicleData;

namespace Diagnostic.Desktop.Composition;

/// <summary>The single shared <see cref="VehicleDataService"/> and how its start-up load went.</summary>
public sealed record VehicleDataStartupResult(VehicleDataService Service, VehicleDataLoadStatus Status);

/// <summary>
/// Loads the vehicle definition data once, at application start. A failure is kept as a status (code and message)
/// for the screens to show; it never stops the application and nothing is substituted for the missing data.
/// </summary>
public static class VehicleDataStartup
{
    /// <summary>The seed file the build ships next to the executable.</summary>
    public static string DefaultSeedPath() => Path.Combine(AppContext.BaseDirectory, DefinitionDataLocator.DefaultFileName);

    /// <param name="definitionFilePath">Null = the per-user file (VehicleDataService.CreateDefault). Tests pass a temp file.</param>
    /// <param name="seedFilePath">Null = <see cref="DefaultSeedPath"/>.</param>
    public static VehicleDataStartupResult Load(string? definitionFilePath = null, string? seedFilePath = null)
    {
        var service = definitionFilePath is null
            ? VehicleDataService.CreateDefault()
            : new VehicleDataService(definitionFilePath);

        // Copies the seed on first run only, then loads. Bad data is reported through the result, never thrown.
        var result = service.LoadOrSeed(seedFilePath ?? DefaultSeedPath());
        return new VehicleDataStartupResult(service, VehicleDataLoadStatus.From(result, service.Reader is not null));
    }
}
