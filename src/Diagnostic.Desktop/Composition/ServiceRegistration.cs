using Adapters.Abstractions;
using Contracts;
using Diagnostic.Core;
using Diagnostic.Desktop.Navigation;
using Diagnostic.Desktop.Services;
using Diagnostic.Desktop.ViewModels;
using Diagnostic.Desktop.Views;
using Diagnostic.Presentation;
using Diagnostic.Presentation.Reports;
using Diagnostic.Presentation.Services;
using Diagnostic.Presentation.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using VehicleData;

namespace Diagnostic.Desktop.Composition;

public static class ServiceRegistration
{
    /// <summary>Registers everything the desktop app needs. Used by App and by the composition test.</summary>
    /// <param name="vehicleDataFilePath">Null = the per-user definition file. Tests pass a temp file.</param>
    /// <param name="vehicleDataSeedPath">Null = the seed file shipped next to the executable.</param>
    /// <param name="vinSourcesPath">Null = vin_sources.json shipped next to the executable.</param>
    /// <param name="rootKeysPath">Null = root-public-keys.json (public keys only) shipped next to the executable.</param>
    public static IServiceCollection AddDesktopServices(
        this IServiceCollection services,
        string? vehicleDataFilePath = null,
        string? vehicleDataSeedPath = null,
        string? vinSourcesPath = null,
        string? rootKeysPath = null)
    {
        services.AddLogging(builder => builder
            .AddDebug()
            .SetMinimumLevel(LogLevel.Information));

        // SWAP POINT: register the real backend here once a real VCI engine is selected.
        services.AddSingleton<IDiagnosticBackend, SimulatedBackend>();
        services.AddSingleton<IVciAdapter>(sp => sp.GetRequiredService<IDiagnosticBackend>().Adapter);

        // Clear DTC stays outside IDiagnosticService. Use the active backend's own connection manager so reads and
        // service 04 are serialized on the same VCI session; the simulated ECU correctly answers Unsupported.
        services.AddSingleton(sp => new DtcClearer(((SimulatedBackend)sp.GetRequiredService<IDiagnosticBackend>()).Connection));
        services.AddSingleton<IDtcClearService, DtcClearServiceAdapter>();
        services.AddSingleton<IConfirmationService, WpfConfirmationService>();

        // The engine's trouble code descriptions come from the vehicle definition data (confirmed generic codes only).
        // The description service wraps whatever backend is registered; the backend keeps ownership of its service.
        services.AddSingleton<IDtcDefinitionSource, VehicleDataDtcDefinitionSource>();
        services.AddSingleton<IDiagnosticService>(sp => new DtcDescribingDiagnosticService(
            sp.GetRequiredService<IDiagnosticBackend>().Diagnostics,
            sp.GetRequiredService<IDtcDefinitionSource>()));

        // One shared VehicleDataService, loaded when first resolved (App resolves it at start-up).
        services.AddSingleton(_ => VehicleDataStartup.Load(vehicleDataFilePath, vehicleDataSeedPath));
        services.AddSingleton<VehicleDataService>(sp => sp.GetRequiredService<VehicleDataStartupResult>().Service);
        services.AddSingleton<VehicleDataLoadStatus>(sp => sp.GetRequiredService<VehicleDataStartupResult>().Status);

        // Vehicle selection / VIN check / trouble code search over the shared VehicleDataService, plus the status of the
        // two shipped data files (VIN source table, root public keys).
        services.AddSingleton(sp => VehicleSelectionStartup.Load(
            sp.GetRequiredService<VehicleDataService>(), vinSourcesPath, rootKeysPath));
        services.AddSingleton(sp => sp.GetRequiredService<VehicleSelectionStartupResult>().Service);
        services.AddSingleton(sp => sp.GetRequiredService<VehicleSelectionStartupResult>().Trust);
        services.AddSingleton(sp => sp.GetRequiredService<VehicleSelectionStartupResult>().VinTable);

        services.AddSingleton<AppSession>();
        services.AddSingleton<ThemeService>();
        services.AddSingleton(LocalizationService.Instance);
        services.AddSingleton<INavigationService, NavigationService>();
        services.AddSingleton<IReportFileService, ReportFileService>();

        // Singletons so a screen keeps its results while the user moves between screens.
        services.AddSingleton<DashboardViewModel>();
        services.AddSingleton<ConnectionViewModel>();
        services.AddSingleton<VehicleViewModel>();
        services.AddSingleton<VehicleSelectionViewModel>();
        services.AddSingleton<ReferenceVehicleViewModel>();
        services.AddSingleton<ScanViewModel>();
        services.AddSingleton<DtcViewModel>();
        services.AddSingleton<LiveDataViewModel>();
        services.AddSingleton<FreezeFrameViewModel>();
        services.AddSingleton<EcuInfoViewModel>();
        services.AddSingleton(sp =>
        {
            var localization = sp.GetRequiredService<LocalizationService>();
            return new ReportsViewModel(
                sp.GetRequiredService<AppSession>(),
                sp.GetRequiredService<IReportFileService>(),
                key => localization[key],
                () => localization.Current == AppLanguage.Arabic);
        });

        services.AddSingleton(sp =>
        {
            var screens = new Dictionary<string, Func<ViewModelBase>>
            {
                ["dashboard"] = () => sp.GetRequiredService<DashboardViewModel>(),
                ["connection"] = () => sp.GetRequiredService<ConnectionViewModel>(),
                ["vehicle"] = () => sp.GetRequiredService<VehicleViewModel>(),
                ["vehicleselect"] = () => sp.GetRequiredService<VehicleSelectionViewModel>(),
                ["scan"] = () => sp.GetRequiredService<ScanViewModel>(),
                ["dtc"] = () => sp.GetRequiredService<DtcViewModel>(),
                ["livedata"] = () => sp.GetRequiredService<LiveDataViewModel>(),
                ["freezeframe"] = () => sp.GetRequiredService<FreezeFrameViewModel>(),
                ["ecuinfo"] = () => sp.GetRequiredService<EcuInfoViewModel>(),
                ["reports"] = () => sp.GetRequiredService<ReportsViewModel>(),
            };

            return new MainViewModel(
                sp.GetRequiredService<INavigationService>(),
                sp.GetRequiredService<ThemeService>(),
                sp.GetRequiredService<LocalizationService>(),
                screens,
                sp.GetRequiredService<IDiagnosticBackend>().DisplayName);
        });

        services.AddSingleton<MainWindow>();
        return services;
    }
}
