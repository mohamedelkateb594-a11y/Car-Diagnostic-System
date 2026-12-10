using System.Windows;
using Diagnostic.Desktop.Composition;
using Diagnostic.Desktop.Services;
using Diagnostic.Desktop.ViewModels;
using Diagnostic.Desktop.Views;
using Diagnostic.Presentation.Vehicles;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Diagnostic.Desktop;

public partial class App : Application
{
    private ServiceProvider? _services;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        var collection = new ServiceCollection();
        collection.AddDesktopServices();
        var services = collection.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateOnBuild = true,
            ValidateScopes = true,
        });
        _services = services;

        DispatcherUnhandledException += (_, args) =>
        {
            services.GetService<ILogger<App>>()?.LogError(args.Exception, "Unhandled UI exception.");
            MessageBox.Show(args.Exception.Message, "Car Diagnostic System", MessageBoxButton.OK, MessageBoxImage.Error);
            args.Handled = true;
        };

        // Theme and language first: the main view model and the window read them when they are created.
        services.GetRequiredService<ThemeService>().Apply(ThemeService.DetectSystemTheme());
        services.GetRequiredService<LocalizationService>().Apply(LocalizationService.DetectSystemLanguage());

        // Vehicle definition data: seed on first run, then load. Runs in the background so the window opens at once;
        // the Vehicle screen shows "loading", "ready" or the error until it finishes.
        _ = StartVehicleDataAsync(services);

        var window = services.GetRequiredService<MainWindow>();
        window.DataContext = services.GetRequiredService<MainViewModel>();
        window.Show();

        services.GetService<ILogger<App>>()?.LogInformation(
            "Started. Engine: {Backend}", services.GetRequiredService<IDiagnosticBackend>().DisplayName);
    }

    private static async Task StartVehicleDataAsync(IServiceProvider services)
    {
        try
        {
            // InitializeAsync reports bad data through the catalog status; this catch is only for the unexpected.
            await services.GetRequiredService<VehicleCatalog>().InitializeAsync();
        }
        catch (Exception ex)
        {
            services.GetService<ILogger<App>>()?.LogError(ex, "Vehicle definition start-up failed.");
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        // OnExit cannot be async, so the UI thread waits here. The disposal runs on a pool thread so that
        // nothing the engine awaits has to resume on the (blocked) UI thread.
        var services = _services;
        if (services is not null)
        {
            Task.Run(() => services.DisposeAsync().AsTask()).GetAwaiter().GetResult();
        }

        base.OnExit(e);
    }
}
