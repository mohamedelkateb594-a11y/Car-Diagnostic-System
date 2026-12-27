using System.IO;
using Adapters.Abstractions;
using Adapters.Mock;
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
using VehicleData.Import;

namespace Diagnostic.Desktop.Composition;

public static class ServiceRegistration
{
    /// <summary>Selects the real VCI layer (RealVciBackend). Anything else, or nothing, keeps the simulated engine.</summary>
    public const string BackendVariable = "CARDIAG_BACKEND";

    /// <summary>Registers everything the desktop app needs. Used by App and by the composition test.</summary>
    /// <param name="vehicleDataFilePath">Null = the per-user definition file. Tests pass a temp file.</param>
    /// <param name="vehicleDataSeedPath">Null = the seed file shipped next to the executable.</param>
    /// <param name="vinSourcesPath">Null = vin_sources.json shipped next to the executable.</param>
    /// <param name="rootKeysPath">Null = root-public-keys.json (public keys only) shipped next to the executable.</param>
    /// <param name="useVciBackend">Null = decided by the CARDIAG_BACKEND environment variable (vci selects the real layer).</param>
    public static IServiceCollection AddDesktopServices(
        this IServiceCollection services,
        string? vehicleDataFilePath = null,
        string? vehicleDataSeedPath = null,
        string? vinSourcesPath = null,
        string? rootKeysPath = null,
        bool? useVciBackend = null)
    {
        services.AddLogging(builder => builder
            .AddDebug()
            .SetMinimumLevel(LogLevel.Information));

        // SWAP POINT: the simulated engine is the default; CARDIAG_BACKEND=vci selects the real VCI layer.
        var realVci = useVciBackend
            ?? string.Equals(Environment.GetEnvironmentVariable(BackendVariable), "vci", StringComparison.OrdinalIgnoreCase);
        if (realVci)
        {
            services.AddSingleton<RealVciBackend>();
            services.AddSingleton<IDiagnosticBackend>(sp => sp.GetRequiredService<RealVciBackend>());
        }
        else
        {
            services.AddSingleton<IDiagnosticBackend, SimulatedBackend>();
        }

        services.AddSingleton<IVciAdapter>(sp => sp.GetRequiredService<IDiagnosticBackend>().Adapter);

        // Clear DTC stays outside IDiagnosticService. Use the active backend's own connection manager so reads and
        // service 04 are serialized on the same VCI session; the simulated ECU correctly answers Unsupported.
        // The audit file sits next to the vehicle data, so it survives a restart of the application.
        services.AddSingleton(sp => new DtcClearer(
            sp.GetRequiredService<IDiagnosticBackend>() switch
            {
                SimulatedBackend simulated => simulated.Connection,
                RealVciBackend real => real.Connection,
                _ => throw new InvalidOperationException("The registered backend has no shared connection for Clear DTC."),
            },
            new FileServiceAuditLog(Path.Combine(
                Path.GetDirectoryName(sp.GetRequiredService<VehicleDataService>().DefinitionFilePath)!,
                "service-audit.log"))));
        // Every path that reaches the vehicle is refused while the chosen vehicle has no compatibility profile.
        services.AddSingleton<IDiagnosticCompatibility, ReferenceVehicleCompatibility>();
        services.AddSingleton<IDtcClearService>(sp => new CompatibilityGatedDtcClearService(
            new DtcClearServiceAdapter(sp.GetRequiredService<DtcClearer>()),
            sp.GetRequiredService<IDiagnosticCompatibility>()));
        services.AddSingleton<IConfirmationService, WpfConfirmationService>();

        // The supported-parameters call is also outside IDiagnosticService; ask the backend's own service.
        services.AddSingleton<ILiveParameterSource>(sp => new CompatibilityGatedLiveParameterSource(
            sp.GetRequiredService<IDiagnosticBackend>().Diagnostics switch
            {
                MockDiagnosticService mock => new LiveParameterSourceAdapter(mock.GetSupportedParametersAsync),
                DiagnosticService core => new LiveParameterSourceAdapter(core.GetSupportedParametersAsync),
                _ => throw new InvalidOperationException("The registered backend cannot list supported parameters."),
            },
            sp.GetRequiredService<IDiagnosticCompatibility>()));

        // The engine's trouble code descriptions come from the vehicle definition data (confirmed generic codes only).
        // The description service wraps whatever backend is registered; the backend keeps ownership of its service.
        services.AddSingleton<IDtcDefinitionSource, VehicleDataDtcDefinitionSource>();
        services.AddSingleton<IDiagnosticService>(sp => new CompatibilityGatedDiagnosticService(
            new DtcDescribingDiagnosticService(
                sp.GetRequiredService<IDiagnosticBackend>().Diagnostics,
                sp.GetRequiredService<IDtcDefinitionSource>()),
            sp.GetRequiredService<IDiagnosticCompatibility>()));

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

        // Vehicle data import. Without provisioned root keys, signed packages are refused (fail closed).
        services.AddSingleton(sp => new VehicleImportService(
            sp.GetRequiredService<VehicleDataService>(),
            () =>
            {
                try
                {
                    var keys = TrustedRootKeys.LoadFile(rootKeysPath ?? VehicleSelectionStartup.DefaultRootKeysPath());
                    return keys.HasKeys ? keys.CreateVerifier() : null;
                }
                catch (VehicleDefinitionFormatException)
                {
                    return null;
                }
            }));

        services.AddSingleton<AppSession>();
        services.AddSingleton<ThemeService>();
        services.AddSingleton(LocalizationService.Instance);
        services.AddSingleton<INavigationService, NavigationService>();
        services.AddSingleton<IReportFileService, ReportFileService>();
        services.AddSingleton<IExportFileService, ExportFileService>();

        // SWAP POINT: the PDF renderer. WpfReportPdfRenderer needs no third-party library; replace this registration
        // with a text-based PDF library once one with a suitable license is chosen.
        services.AddSingleton<IReportPdfRenderer, WpfReportPdfRenderer>();

        // Singletons so a screen keeps its results while the user moves between screens.
        services.AddSingleton<DashboardViewModel>();
        services.AddSingleton<ConnectionViewModel>();
        services.AddSingleton<VehicleViewModel>();
        services.AddSingleton<VehicleSelectionViewModel>();
        services.AddSingleton<ReferenceVehicleViewModel>();
        services.AddSingleton(sp =>
        {
            var viewModel = new VehicleImportViewModel(
                sp.GetRequiredService<VehicleImportService>(),
                sp.GetService<ILogger<VehicleImportViewModel>>());
            viewModel.DataChanged += () =>
            {
                // Definition ids are only stable for one data version, so the chosen reference vehicle is dropped.
                sp.GetRequiredService<AppSession>().SetReferenceVehicle(null);
                sp.GetRequiredService<VehicleSelectionViewModel>().RefreshCommand.Execute(null);
            };
            return viewModel;
        });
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
                () => localization.Current == AppLanguage.Arabic,
                pdf: sp.GetRequiredService<IReportPdfRenderer>(),
                export: sp.GetRequiredService<IExportFileService>());
        });

        // Only with the real VCI layer: connection state and log, and the link between the connection and the session.
        if (realVci)
        {
            services.AddSingleton(sp =>
            {
                var backend = sp.GetRequiredService<RealVciBackend>();
                return new VciStatusViewModel(
                    backend.Supervisor,
                    backend.SupervisedAdapter,
                    backend.Log,
                    sp.GetRequiredService<IDiagnosticService>(),
                    sp.GetRequiredService<AppSession>(),
                    () => backend.Mock.UnplugActive());
            });
        }

        services.AddSingleton(sp =>
        {
            var screens = new Dictionary<string, Func<ViewModelBase>>
            {
                ["dashboard"] = () => sp.GetRequiredService<DashboardViewModel>(),
                ["connection"] = () => sp.GetRequiredService<ConnectionViewModel>(),
                ["vehicle"] = () => sp.GetRequiredService<VehicleViewModel>(),
                ["vehicleselect"] = () => sp.GetRequiredService<VehicleSelectionViewModel>(),
                ["vehicleimport"] = () => sp.GetRequiredService<VehicleImportViewModel>(),
                ["scan"] = () => sp.GetRequiredService<ScanViewModel>(),
                ["dtc"] = () => sp.GetRequiredService<DtcViewModel>(),
                ["livedata"] = () => sp.GetRequiredService<LiveDataViewModel>(),
                ["freezeframe"] = () => sp.GetRequiredService<FreezeFrameViewModel>(),
                ["ecuinfo"] = () => sp.GetRequiredService<EcuInfoViewModel>(),
                ["reports"] = () => sp.GetRequiredService<ReportsViewModel>(),
            };

            if (realVci)
            {
                screens["vcistatus"] = () => sp.GetRequiredService<VciStatusViewModel>();

                // Created now, on the UI thread, so that it follows the connection even before its screen is opened.
                _ = sp.GetRequiredService<VciStatusViewModel>();
            }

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
