using Diagnostic.Presentation.ViewModels;
using Xunit;

namespace Diagnostic.Presentation.Tests;

public class DashboardViewModelTests
{
    [Fact]
    public void BeforeConnecting_EveryValueIsUnknown_NothingIsInvented()
    {
        var harness = new Harness();
        var vm = new DashboardViewModel(harness.Session);

        Assert.Equal(DashboardViewModel.Unknown, vm.AdapterText);
        Assert.Equal(DashboardViewModel.Unknown, vm.ProtocolsText);
        Assert.Equal(DashboardViewModel.Unknown, vm.StartedText);
        Assert.Equal(DashboardViewModel.Unknown, vm.VehicleText);
        Assert.Equal(DashboardViewModel.Unknown, vm.VinText);
        Assert.Equal(DashboardViewModel.Unknown, vm.EcusRespondedText);
        Assert.Equal(DashboardViewModel.Unknown, vm.DtcTotalText);
        Assert.False(vm.HasScan);
    }

    [Fact]
    public async Task AfterConnecting_ShowsTheAdapterFromTheSession_AndRaisesChange()
    {
        var harness = new Harness();
        var vm = new DashboardViewModel(harness.Session);
        var changed = new List<string?>();
        vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        await harness.ConnectAsync();

        Assert.Equal(harness.Session.Info!.Adapter.DisplayName, vm.AdapterText);
        Assert.Contains(nameof(DashboardViewModel.AdapterText), changed);
        Assert.False(vm.HasScan);
    }

    [Fact]
    public async Task AfterScan_CountsMatchTheScanResultsHeldBySession()
    {
        var harness = new Harness();
        var vm = new DashboardViewModel(harness.Session);

        await harness.ConnectAndScanAsync();

        var scan = harness.Session.LastScan;
        Assert.True(vm.HasScan);
        Assert.Equal(scan.Sum(ecu => ecu.Dtcs.Count), vm.DtcTotal);
        Assert.Equal(
            scan.Count(ecu => ecu.Status == Contracts.EcuScanStatus.Responded),
            vm.EcusRespondedCount);
    }

    [Fact]
    public async Task AfterClear_ReturnsToUnknown()
    {
        var harness = new Harness();
        var vm = new DashboardViewModel(harness.Session);
        await harness.ConnectAndScanAsync();

        harness.Session.Clear();

        Assert.Equal(DashboardViewModel.Unknown, vm.AdapterText);
        Assert.False(vm.HasScan);
    }
}
