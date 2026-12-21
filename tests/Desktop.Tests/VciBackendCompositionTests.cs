using System.IO;
using Adapters.Abstractions;
using Adapters.Vci;
using Adapters.Vci.J2534;
using Adapters.Vci.Simulated;
using Contracts;
using Diagnostic.Core;
using Diagnostic.Desktop.Composition;
using Diagnostic.Desktop.Navigation;
using Diagnostic.Desktop.ViewModels;
using Diagnostic.Presentation;
using Diagnostic.Presentation.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Desktop.Tests;

/// <summary>
/// The real VCI layer wired through the desktop composition, with the SIMULATED Mock VCI devices behind it:
/// the screen, the supervised adapter, a scan, a pulled cable and the automatic recovery, as the app runs them.
/// </summary>
public class VciBackendCompositionTests
{
    private static readonly CancellationToken None = CancellationToken.None;

    private static ServiceProvider Build(bool realVci)
    {
        var dir = Path.Combine(Path.GetTempPath(), "desktop-vci-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var services = new ServiceCollection();
        services.AddDesktopServices(
            Path.Combine(dir, "user", "vehicle-definitions.json"),
            Path.Combine(dir, "no-seed.json"),
            useVciBackend: realVci);
        return services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateOnBuild = true,
            ValidateScopes = true,
        });
    }

    private static async Task WaitAsync(Func<bool> condition, TimeSpan limit)
    {
        var deadline = DateTime.UtcNow + limit;
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "Timed out waiting for the condition.");
            await Task.Delay(50);
        }
    }

    [Fact]
    public void The_real_backend_offers_socketcan_j2534_and_the_simulated_mock_devices()
    {
        var providers = RealVciBackend.CreateProviders(new MockCanProvider());

        Assert.Contains(providers, p => p is SocketCanProvider);
        Assert.Contains(providers, p => p is J2534Provider);
        Assert.Contains(providers, p => p is MockCanProvider);
    }

    [Fact]
    public async Task The_real_backend_adds_the_vci_screen_and_the_supervised_adapter()
    {
        await using var provider = Build(realVci: true);
        _ = provider.GetRequiredService<MainViewModel>();
        var navigation = provider.GetRequiredService<INavigationService>();

        Assert.IsType<RealVciBackend>(provider.GetRequiredService<IDiagnosticBackend>());
        Assert.IsType<SupervisedVciAdapter>(provider.GetRequiredService<IVciAdapter>());
        Assert.True(navigation.NavigateTo("vcistatus"));
        Assert.IsType<VciStatusViewModel>(navigation.Current);
    }

    [Fact]
    public async Task The_real_backend_shares_its_connection_with_clear_dtc()
    {
        await using var provider = Build(realVci: true);

        Assert.NotNull(provider.GetRequiredService<DtcClearer>());
    }

    [Fact]
    public async Task The_simulated_backend_has_no_vci_screen()
    {
        await using var provider = Build(realVci: false);
        _ = provider.GetRequiredService<MainViewModel>();
        var navigation = provider.GetRequiredService<INavigationService>();

        Assert.DoesNotContain(navigation.Items, item => item.Key == "vcistatus");
    }

    [Fact]
    public async Task A_pulled_cable_is_survived_and_the_session_and_log_follow_the_connection()
    {
        await using var provider = Build(realVci: true);
        _ = provider.GetRequiredService<MainViewModel>();
        var adapter = provider.GetRequiredService<IVciAdapter>();
        var diagnostics = provider.GetRequiredService<IDiagnosticService>();
        var session = provider.GetRequiredService<AppSession>();
        var status = provider.GetRequiredService<VciStatusViewModel>();

        var devices = await adapter.DiscoverAsync(None);
        Assert.Contains(devices, d => d.AdapterId == "mock:vehicle");
        Assert.Equal(OperationStatus.Success, (await adapter.ConnectAsync("mock:vehicle", None)).Status);
        var started = await diagnostics.StartSessionAsync("mock:vehicle", null, None);
        Assert.NotNull(started.Data);
        session.SetSession(started.Data);
        var firstSession = started.Data.SessionId;

        var scan = await diagnostics.FullScanAsync(firstSession, None);
        Assert.Equal(OperationStatus.PartialSuccess, scan.Status);
        Assert.NotNull(scan.Data);
        Assert.Equal(new[] { "can:7E8", "can:7E9", "can:7EA" }, scan.Data.Select(e => e.EcuId));

        status.SimulateUnplugCommand.Execute(null);
        var whileLost = await diagnostics.ReadDtcsAsync(firstSession, "can:7E8", None);
        await WaitAsync(
            () => session.Info is { } info && info.SessionId != firstSession,
            TimeSpan.FromSeconds(60));

        Assert.Equal(OperationStatus.NotConnected, whileLost.Status);
        Assert.Equal(VciConnectionState.Connected, status.State);
        Assert.True(session.IsActive);
        var events = status.Entries.Select(e => e.Event).ToList();
        Assert.Contains("ConnectionLost", events);
        Assert.Contains("Reconnected", events);
        Assert.Contains("SessionRestored", events);
    }
}
