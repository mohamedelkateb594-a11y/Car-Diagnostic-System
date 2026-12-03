using System.Text;
using Contracts;
using Diagnostic.Presentation.ViewModels;

namespace Diagnostic.Presentation.Tests;

/// <summary>ECU information screen over the SIMULATED engine (Diagnostic.Core + mock adapter).</summary>
public class EcuInfoViewModelTests
{
    [Fact]
    public async Task SimulatedSedan_ShowsAllSixFields_AndTheSimulationFlag()
    {
        var h = new Harness();
        await h.ConnectAndScanAsync();
        var vm = new EcuInfoViewModel(h.Diagnostics, h.Session);

        await vm.ReadCommand.ExecuteAsync();

        Assert.Equal(6, vm.Rows.Count);
        Assert.True(vm.IsSimulated);
        Assert.Equal("OpStatus_Success", vm.StatusKey);
        Assert.All(vm.Rows, row =>
        {
            Assert.Equal(OperationStatus.Success, row.Status);
            Assert.StartsWith("SIMULATED", row.Value);
            Assert.Equal("EcuInfoRow_Ok", row.StateKey);
        });
    }

    [Fact]
    public async Task LimitedVehicle_ShowsUnsupportedFieldsWithoutAValue_AndAPartialOverallStatus()
    {
        var h = new Harness();
        await h.ConnectAndScanAsync(1);
        var vm = new EcuInfoViewModel(h.Diagnostics, h.Session);

        await vm.ReadCommand.ExecuteAsync();

        Assert.Equal(6, vm.Rows.Count);
        Assert.Equal("OpStatus_PartialSuccess", vm.StatusKey);
        var calibration = Assert.Single(vm.Rows, row => row.Field == EcuInfoField.CalibrationId);
        Assert.Equal("SIMULATED-CAL-02", calibration.Value);
        var missing = vm.Rows.Where(row => row.Field != EcuInfoField.CalibrationId).ToList();
        Assert.Equal(5, missing.Count);
        Assert.All(missing, row =>
        {
            Assert.Null(row.Value);
            Assert.Equal("EcuInfoRow_Unsupported", row.StateKey);
            Assert.Equal("\u2014", row.DisplayValue);
        });
    }

    [Fact]
    public async Task DataThatIsNotText_IsShownAsRawBytes_NotAsAValue()
    {
        var h = new Harness();
        h.Mock.Adapter.ResponseOverride = sent =>
            Convert.ToHexString(sent) == "22F189" ? new byte[] { 0x62, 0xF1, 0x89, 0x01, 0x02 } : null;
        await h.ConnectAndScanAsync();
        var vm = new EcuInfoViewModel(h.Diagnostics, h.Session);

        await vm.ReadCommand.ExecuteAsync();

        var version = Assert.Single(vm.Rows, row => row.Field == EcuInfoField.SoftwareVersion);
        Assert.Null(version.Value);
        Assert.Equal("01 02", version.RawValue);
        Assert.Equal("01 02", version.DisplayValue);
        Assert.Equal("EcuInfoRow_Raw", version.StateKey);
        Assert.Equal("OpStatus_PartialSuccess", vm.StatusKey);
    }

    [Fact]
    public async Task SeveralCalibrationIds_AreSeveralRows()
    {
        var items = Encoding.ASCII.GetBytes("SIMULATED-CAL-0ASIMULATED-CAL-0B");
        var reply = new byte[] { 0x49, 0x04, 0x02 }.Concat(items).ToArray();
        var h = new Harness();
        h.Mock.Adapter.ResponseOverride = sent => Convert.ToHexString(sent) == "0904" ? reply : null;
        await h.ConnectAndScanAsync();
        var vm = new EcuInfoViewModel(h.Diagnostics, h.Session);

        await vm.ReadCommand.ExecuteAsync();

        var values = vm.Rows.Where(row => row.Field == EcuInfoField.CalibrationId).Select(row => row.Value).ToList();
        Assert.Equal(new[] { "SIMULATED-CAL-0A", "SIMULATED-CAL-0B" }, values);
    }

    [Fact]
    public async Task ATransportError_ShowsNoValues_AndTheEnginesStatus()
    {
        var h = new Harness();
        await h.ConnectAndScanAsync();
        var vm = new EcuInfoViewModel(h.Diagnostics, h.Session);
        h.Mock.Adapter.Fault = Adapters.Mock.MockFault.TransportError;

        await vm.ReadCommand.ExecuteAsync();

        Assert.Equal("OpStatus_TransportError", vm.StatusKey);
        Assert.NotEmpty(vm.Rows);
        Assert.All(vm.Rows, row =>
        {
            Assert.Null(row.Value);
            Assert.Equal("EcuInfoRow_Unreadable", row.StateKey);
        });
    }

    [Fact]
    public void Read_IsDisabled_WithoutASession()
    {
        var h = new Harness();
        var vm = new EcuInfoViewModel(h.Diagnostics, h.Session);

        Assert.False(vm.ReadCommand.CanExecute(null));
    }

    [Theory]
    [InlineData(OperationStatus.Success, "EcuInfoRow_Ok")]
    [InlineData(OperationStatus.PartialSuccess, "EcuInfoRow_Raw")]
    [InlineData(OperationStatus.Unsupported, "EcuInfoRow_Unsupported")]
    [InlineData(OperationStatus.NotApplicable, "EcuInfoRow_NotApplicable")]
    [InlineData(OperationStatus.Timeout, "EcuInfoRow_Unreadable")]
    [InlineData(OperationStatus.TransportError, "EcuInfoRow_Unreadable")]
    [InlineData(OperationStatus.InvalidResponse, "EcuInfoRow_Failed")]
    [InlineData(OperationStatus.Failed, "EcuInfoRow_Failed")]
    public void EveryRowStatus_MapsToItsOwnLabel(OperationStatus status, string expectedKey)
    {
        var row = new EcuInfoRow(EcuInfoField.Supplier, status, null, null, "x", null);

        Assert.Equal(expectedKey, row.StateKey);
    }
}
