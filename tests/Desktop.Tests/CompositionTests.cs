using Contracts;
using Diagnostic.Desktop.Composition;
using Diagnostic.Desktop.Navigation;
using Diagnostic.Desktop.ViewModels;
using Diagnostic.Presentation;
using Diagnostic.Presentation.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Desktop.Tests;

public class CompositionTests
{
    private static ServiceProvider BuildProvider()
    {
        var services = new ServiceCollection();
        services.AddDesktopServices();
        return services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateOnBuild = true,
            ValidateScopes = true,
        });
    }

    [Fact]
    public async Task EveryRegisteredServiceCanBeResolved_AndTheBackendIsSimulated()
    {
        await using var provider = BuildProvider();

        var backend = provider.GetRequiredService<IDiagnosticBackend>();
        var main = provider.GetRequiredService<MainViewModel>();

        Assert.IsType<SimulatedBackend>(backend);
        Assert.Contains("Simulated", main.BackendName);
    }

    [Fact]
    public async Task EveryNavigationScreen_ResolvesToARealViewModel_NotAPlaceholder()
    {
        await using var provider = BuildProvider();
        _ = provider.GetRequiredService<MainViewModel>();
        var navigation = provider.GetRequiredService<INavigationService>();

        foreach (var key in new[] { "dashboard", "connection", "vehicle", "scan", "dtc", "livedata", "freezeframe", "ecuinfo", "reports" })
        {
            Assert.True(navigation.NavigateTo(key));
            Assert.IsNotType<PlaceholderViewModel>(navigation.Current);
        }
    }

    [Fact]
    public async Task AScreenKeepsItsInstance_SoResultsSurviveNavigation()
    {
        await using var provider = BuildProvider();
        _ = provider.GetRequiredService<MainViewModel>();
        var navigation = provider.GetRequiredService<INavigationService>();

        navigation.NavigateTo("scan");
        var first = navigation.Current;
        navigation.NavigateTo("dtc");
        navigation.NavigateTo("scan");

        Assert.Same(first, navigation.Current);
    }

    [Fact]
    public async Task EcuInformation_IsReadFromTheEngine_NotFromAPlaceholderSource()
    {
        await using var provider = BuildProvider();
        var source = provider.GetRequiredService<IEcuInfoSource>();
        var diagnostics = provider.GetRequiredService<IDiagnosticService>();
        var session = await diagnostics.StartSessionAsync("mock-sedan", null, CancellationToken.None);
        Assert.NotNull(session.Data);

        var result = await source.ReadAsync(session.Data.SessionId, "obd2", CancellationToken.None);

        Assert.IsType<DiagnosticEcuInfoSource>(source);
        Assert.Equal(OperationStatus.Success, result.Status);
        Assert.True(result.IsSimulated);
        Assert.NotNull(result.Data);
        Assert.Equal(6, result.Data.Count);
        Assert.Contains(result.Data, row => row.Field == "PartNumber" && row.Value == "SIMULATED-PN-0001");
    }
}
