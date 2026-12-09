using System.Text;
using Contracts;
using Diagnostic.Presentation.ViewModels;

namespace Diagnostic.Presentation.Tests;

/// <summary>
/// The adapter over the approved contract (IDiagnosticService.ReadEcuInfoAsync / EcuInfo), tested against
/// the real engine over the SIMULATED adapter, plus a service that does not implement the method.
/// </summary>
public class DiagnosticServiceEcuInfoSourceTests
{
    private static async Task<OperationResult<IReadOnlyList<EcuInfoRow>>> ReadAsync(Harness h)
    {
        var source = new DiagnosticServiceEcuInfoSource(h.Diagnostics);
        return await source.ReadAsync(h.Session.Info!.SessionId, "obd2", CancellationToken.None);
    }

    [Fact]
    public void EveryContractField_HasARowLabel_SoANewFieldFailsHereUntilItIsLocalized()
    {
        // The screen shows a label per field (EcuInfoField_<name> in the Strings files).
        // If this fails, a field was added to the contract: add its label in English and Arabic.
        Assert.Equal(
            new[] { "PartNumber", "SoftwareVersion", "HardwareNumber", "Supplier", "CalibrationId", "EcuName" },
            Enum.GetNames<EcuInfoField>());
    }

    [Fact]
    public async Task SimulatedSedan_PassesEveryEntryThroughUnchanged()
    {
        var h = new Harness();
        await h.ConnectAndScanAsync();

        var direct = await h.Diagnostics.ReadEcuInfoAsync(h.Session.Info!.SessionId, "obd2", CancellationToken.None);
        var adapted = await ReadAsync(h);

        Assert.Equal(OperationStatus.Success, adapted.Status);
        Assert.True(adapted.IsSimulated);
        Assert.Equal(direct.Message, adapted.Message);
        Assert.Equal(direct.ErrorCode, adapted.ErrorCode);
        Assert.NotNull(adapted.Data);
        Assert.Equal(direct.Data!.Entries.Count, adapted.Data!.Count);
        for (var i = 0; i < adapted.Data.Count; i++)
        {
            var entry = direct.Data.Entries[i];
            var row = adapted.Data[i];
            Assert.Equal(entry.Field.ToString(), row.Field);
            Assert.Equal(entry.Status, row.Status);
            Assert.Equal(entry.Value, row.Value);
            Assert.Equal(entry.RawValue, row.RawValue);
            Assert.Equal(entry.Identifier, row.Identifier);
            Assert.Equal(entry.Message, row.Message);
        }

        Assert.All(adapted.Data, row => Assert.StartsWith("SIMULATED", row.Value));
    }

    [Fact]
    public async Task LimitedVehicle_KeepsUnsupportedFieldsWithoutAValue_AndThePartialStatus()
    {
        var h = new Harness();
        await h.ConnectAndScanAsync(1);

        var result = await ReadAsync(h);

        Assert.Equal(OperationStatus.PartialSuccess, result.Status);
        Assert.NotNull(result.Data);
        var unsupported = result.Data!.Where(row => row.Status == OperationStatus.Unsupported).ToList();
        Assert.NotEmpty(unsupported);
        Assert.All(unsupported, row =>
        {
            Assert.Null(row.Value);
            Assert.Null(row.RawValue);
        });
        Assert.Contains(result.Data!, row => row.Status == OperationStatus.Success);
    }

    [Fact]
    public async Task DataThatIsNotText_StaysRawAndGetsNoValue()
    {
        var h = new Harness();
        h.Mock.Adapter.ResponseOverride = sent =>
            Convert.ToHexString(sent) == "22F189" ? new byte[] { 0x62, 0xF1, 0x89, 0x01, 0x02 } : null;
        await h.ConnectAndScanAsync();

        var result = await ReadAsync(h);

        var row = Assert.Single(result.Data!, r => r.Field == "SoftwareVersion");
        Assert.Equal(OperationStatus.PartialSuccess, row.Status);
        Assert.Null(row.Value);
        Assert.Equal("01 02", row.RawValue);
        Assert.Equal(OperationStatus.PartialSuccess, result.Status);
    }

    [Fact]
    public async Task SeveralCalibrationIds_BecomeSeveralRows()
    {
        var items = Encoding.ASCII.GetBytes("SIMULATED-CAL-0ASIMULATED-CAL-0B");
        var reply = new byte[] { 0x49, 0x04, 0x02 }.Concat(items).ToArray();
        var h = new Harness();
        h.Mock.Adapter.ResponseOverride = sent => Convert.ToHexString(sent) == "0904" ? reply : null;
        await h.ConnectAndScanAsync();

        var result = await ReadAsync(h);

        var values = result.Data!.Where(r => r.Field == "CalibrationId").Select(r => r.Value).ToArray();
        Assert.Equal(new[] { "SIMULATED-CAL-0A", "SIMULATED-CAL-0B" }, values);
    }

    [Fact]
    public async Task ATransportError_IsPassedThrough_NotTurnedIntoSuccess()
    {
        var h = new Harness();
        await h.ConnectAndScanAsync();
        h.Mock.Adapter.Fault = Adapters.Mock.MockFault.TransportError;

        var result = await ReadAsync(h);

        Assert.Equal(OperationStatus.TransportError, result.Status);
        Assert.All(result.Data ?? Array.Empty<EcuInfoRow>(), row => Assert.Null(row.Value));
    }

    [Fact]
    public async Task AnUnknownSession_ReturnsNoRows_AndNoSuccess()
    {
        var h = new Harness();
        var source = new DiagnosticServiceEcuInfoSource(h.Diagnostics);

        var result = await source.ReadAsync(Guid.NewGuid(), "obd2", CancellationToken.None);

        Assert.NotEqual(OperationStatus.Success, result.Status);
        Assert.Null(result.Data);
    }

    [Fact]
    public async Task AServiceWithoutTheMethod_IsUnsupported_AndInventsNothing()
    {
        var source = new DiagnosticServiceEcuInfoSource(new ServiceWithoutEcuInfo());

        var result = await source.ReadAsync(Guid.NewGuid(), "obd2", CancellationToken.None);

        Assert.Equal(OperationStatus.Unsupported, result.Status);
        Assert.Null(result.Data);
        Assert.Equal("NotImplemented", result.ErrorCode);
        Assert.False(result.IsSimulated);
    }

    [Fact]
    public async Task TheViewModel_ShowsTheEngineResultThroughTheAdapter()
    {
        var h = new Harness();
        await h.ConnectAndScanAsync();
        var vm = new EcuInfoViewModel(new DiagnosticServiceEcuInfoSource(h.Diagnostics), h.Session);

        await vm.ReadCommand.ExecuteAsync();

        Assert.Equal("OpStatus_Success", vm.StatusKey);
        Assert.True(vm.IsSimulated);
        Assert.NotEmpty(vm.Rows);
        Assert.All(vm.Rows, row => Assert.StartsWith("SIMULATED", row.Value));
    }

    // Implements only what the interface requires, so ReadEcuInfoAsync is the contract's default.
    private sealed class ServiceWithoutEcuInfo : IDiagnosticService
    {
        public Task<OperationResult<DiagnosticSessionInfo>> StartSessionAsync(
            string adapterId, VehicleIdentity? manualVehicle, CancellationToken ct) => throw new NotSupportedException();

        public Task<OperationResult<VehicleIdentity>> ReadVehicleIdentityAsync(
            Guid sessionId, CancellationToken ct) => throw new NotSupportedException();

        public Task<OperationResult<IReadOnlyList<EcuScanResult>>> FullScanAsync(
            Guid sessionId, CancellationToken ct) => throw new NotSupportedException();

        public Task<OperationResult<IReadOnlyList<DtcRecord>>> ReadDtcsAsync(
            Guid sessionId, string ecuId, CancellationToken ct) => throw new NotSupportedException();

        public Task<OperationResult<IReadOnlyList<LiveDataPoint>>> ReadLiveDataAsync(
            Guid sessionId, string ecuId, IReadOnlyList<string> parameterIds, CancellationToken ct)
            => throw new NotSupportedException();

        public Task<OperationResult<FreezeFrameRecord?>> ReadFreezeFrameAsync(
            Guid sessionId, string ecuId, string? dtcCode, CancellationToken ct) => throw new NotSupportedException();
    }
}
