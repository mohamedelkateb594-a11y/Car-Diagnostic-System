using System.Windows;
using Diagnostic.Desktop.Composition;
using Diagnostic.Desktop.Services;
using Diagnostic.Desktop.ViewModels;
using Diagnostic.Desktop.Views;
using Diagnostic.Presentation.Services;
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
        // The user's last choice wins; without one the system setting is used. Later changes are saved.
        new SettingsCoordinator(
            new JsonSettingsStore(JsonSettingsStore.DefaultPath),
            services.GetRequiredService<ThemeService>(),
            services.GetRequiredService<LocalizationService>()).Start();

        // Vehicle definition data is loaded here, once, at start. A failure does not stop the app: the ECU
        // information screen reports it and shows nothing in its place.
        var vehicleData = services.GetRequiredService<VehicleDataStartupResult>();
        if (!vehicleData.Status.IsLoaded)
        {
            services.GetService<ILogger<App>>()?.LogWarning(
                "Vehicle definition data is unavailable: {Code} {Message}",
                vehicleData.Status.ErrorCode,
                vehicleData.Status.Message);
        }

        var window = services.GetRequiredService<MainWindow>();
        window.DataContext = services.GetRequiredService<MainViewModel>();
        window.Show();

        services.GetService<ILogger<App>>()?.LogInformation(
            "Started. Engine: {Backend}", services.GetRequiredService<IDiagnosticBackend>().DisplayName);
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
