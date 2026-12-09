using Contracts;
using Diagnostic.Desktop.Composition;
using Diagnostic.Presentation;
using Diagnostic.Presentation.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Desktop.Tests;

/// <summary>
/// ECU Information through the app's real wiring: DI, SimulatedBackend (including its freeze-frame
/// override) and the contract adapter. Everything is SIMULATED data from Adapters.Mock.
/// </summary>
public class EcuInformationSimulatedBackendTests
{
    private static ServiceProvider CreateProvider()
    {
        var services = new ServiceCollection();
        services.AddDesktopServices();
        return services.BuildServiceProvider();
    }

    private static async Task ConnectAndScanAsync(ServiceProvider provider, int deviceIndex)
    {
        var connection = provider.GetRequiredService<ConnectionViewModel>();
        await connection.DiscoverCommand.ExecuteAsync();
        connection.SelectedDevice = connection.Devices[deviceIndex];
        await connection.ConnectCommand.ExecuteAsync();
        Assert.True(
            provider.GetRequiredService<AppSession>().IsActive,
            $"Connect failed: {connection.StatusKey} {connection.StatusDetail}");

        await provider.GetRequiredService<ScanViewModel>().RunCommand.ExecuteAsync();
    }

    [Fact]
    public async Task SimulatedSedan_ShowsAllSixFields_FromBothUdsAndObdRequests()
    {
        await using var provider = CreateProvider();
        var vm = provider.GetRequiredService<EcuInfoViewModel>();
        await ConnectAndScanAsync(provider, 0);

        await vm.ReadCommand.ExecuteAsync();

        Assert.Equal("OpStatus_Success", vm.StatusKey);
        Assert.True(vm.IsSimulated);
        Assert.Equal(6, vm.Rows.Count);
        Assert.All(vm.Rows, row =>
        {
            Assert.Equal(OperationStatus.Success, row.Status);
            Assert.StartsWith("SIMULATED", row.Value);
        });

        // UDS ReadDataByIdentifier (0x22) and OBD Mode 09 must both reach the simulated vehicle,
        // i.e. the freeze-frame override of SimulatedBackend (Mode 02 only) must not intercept them.
        Assert.Contains(vm.Rows, row => row.Identifier.StartsWith("uds.did.", StringComparison.Ordinal));
        Assert.Contains(vm.Rows, row => row.Identifier.StartsWith("obd2.09.", StringComparison.Ordinal));
    }

    [Fact]
    public async Task LimitedVehicle_ShowsPartialResult_WithUnsupportedFieldsWithoutValues()
    {
        await using var provider = CreateProvider();
        var vm = provider.GetRequiredService<EcuInfoViewModel>();
        await ConnectAndScanAsync(provider, 1);

        await vm.ReadCommand.ExecuteAsync();

        Assert.Equal("OpStatus_PartialSuccess", vm.StatusKey);
        Assert.True(vm.IsSimulated);
        var unsupported = vm.Rows.Where(row => row.Status == OperationStatus.Unsupported).ToList();
        Assert.NotEmpty(unsupported);
        Assert.All(unsupported, row =>
        {
            Assert.Null(row.Value);
            Assert.Equal("—", row.DisplayValue);
            Assert.Equal("EcuInfoRow_Unsupported", row.StateKey);
        });
        Assert.Contains(vm.Rows, row => row.Status == OperationStatus.Success && row.Value is not null);
    }

    [Fact]
    public async Task FreezeFrameStillWorks_NextToEcuInformation()
    {
        await using var provider = CreateProvider();
        var info = provider.GetRequiredService<EcuInfoViewModel>();
        var freeze = provider.GetRequiredService<FreezeFrameViewModel>();
        await ConnectAndScanAsync(provider, 0);

        await info.ReadCommand.ExecuteAsync();
        await freeze.ReadCommand.ExecuteAsync();

        Assert.Equal("OpStatus_Success", info.StatusKey);
        // The sample freeze frame contains only a subset of the sedan's supported PIDs.
        // The engine correctly reports PartialSuccess while still returning the available rows.
        Assert.Equal("OpStatus_PartialSuccess", freeze.StatusKey);
        Assert.NotEmpty(freeze.Rows);
    }
}
