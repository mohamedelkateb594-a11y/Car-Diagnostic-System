using System.IO;
using Diagnostic.Presentation;
using VehicleData;

namespace Diagnostic.Desktop.Composition;

/// <summary>The selection service plus how its two optional inputs loaded.</summary>
public sealed record VehicleSelectionStartupResult(
    VehicleSelectionService Service,
    UpdateTrustStatus Trust,
    VinTableStatus VinTable);

/// <summary>
/// Builds <see cref="VehicleSelectionService"/> once, at application start, from the shared VehicleDataService and the
/// two data files the build ships next to the executable: vin_sources.json (documented VIN sources, no private data)
/// and root-public-keys.json (root PUBLIC keys only; private keys are never shipped). A file that is missing or
/// invalid is kept as a status with its code; it never stops the application and nothing is substituted for it.
/// </summary>
public static class VehicleSelectionStartup
{
    public const string VinSourcesFileName = "vin_sources.json";
    public const string RootKeysFileName = "root-public-keys.json";

    public static string DefaultVinSourcesPath() => Path.Combine(AppContext.BaseDirectory, VinSourcesFileName);

    public static string DefaultRootKeysPath() => Path.Combine(AppContext.BaseDirectory, RootKeysFileName);

    /// <param name="vinSourcesPath">Null = <see cref="DefaultVinSourcesPath"/>.</param>
    /// <param name="rootKeysPath">Null = <see cref="DefaultRootKeysPath"/>.</param>
    public static VehicleSelectionStartupResult Load(
        VehicleDataService data,
        string? vinSourcesPath = null,
        string? rootKeysPath = null)
    {
        ArgumentNullException.ThrowIfNull(data);

        WmiRegistry? wmi = null;
        VinTableStatus table;
        try
        {
            wmi = WmiRegistry.LoadFile(vinSourcesPath ?? DefaultVinSourcesPath());
            table = VinTableStatus.From(wmi);
        }
        catch (VehicleDefinitionFormatException ex)
        {
            table = VinTableStatus.Failed(ex.Code, ex.Message);
        }

        UpdateTrustStatus trust;
        try
        {
            trust = UpdateTrustStatus.From(TrustedRootKeys.LoadFile(rootKeysPath ?? DefaultRootKeysPath()));
        }
        catch (VehicleDefinitionFormatException ex)
        {
            trust = UpdateTrustStatus.Failed(ex.Code, ex.Message);
        }

        return new VehicleSelectionStartupResult(new VehicleSelectionService(data, wmi), trust, table);
    }
}
