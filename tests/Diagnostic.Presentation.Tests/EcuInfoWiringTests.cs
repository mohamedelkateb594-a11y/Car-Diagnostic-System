using Adapters.Mock;
using Contracts;
using Diagnostic.Presentation.ViewModels;

namespace Diagnostic.Presentation.Tests;

/// <summary>
/// The ECU Information screen bound to the real engine (Diagnostic.Core) over the SIMULATED adapter, through
/// DiagnosticEcuInfoSource and IDiagnosticService.ReadEcuInfoAsync. All values are simulated test data.
/// </summary>
public class EcuInfoWiringTests
{
    private const string Ecu = "obd2";
    private static readonly CancellationToken None = CancellationToken.None;

    private static async Task<(Harness Harness, DiagnosticEcuInfoSource Source, EcuInfoViewModel Vm)> CreateAsync(
        int deviceIndex = 0)
    {
        var h = new Harness();
        await h.ConnectAndScanAsync(deviceIndex);
        var source = new DiagnosticEcuInfoSource(h.Diagnostics);
        return (h, source, new EcuInfoViewModel(source, h.Session));
    }

    // Answers one request with fixed bytes; every other request goes to the simulated vehicle.
    private static Func<byte[], byte[]?> Reply(string hexRequest, byte[] response) =>
        request => Convert.ToHexString(request) == hexRequest ? response : null;

    private static string Describe(IReadOnlyList<EcuInfoRow>? rows)
    {
        Assert.NotNull(rows);
        return string.Join('|', rows.Select(r => $"{r.Field}={r.Value}@{r.Identifier}"));
    }

    // ---- binding and data ----

    [Fact]
    public async Task TheSource_ReturnsEveryFieldOfTheSimulatedSedan_WithTheirIdentifiers()
    {
        var (h, source, _) = await CreateAsync();

        var result = await source.ReadAsync(h.Session.Info!.SessionId, Ecu, None);

        Assert.Equal(OperationStatus.Success, result.Status);
        Assert.True(result.IsSimulated);
        Assert.Null(result.Message);
        Assert.Null(result.ErrorCode);
        Assert.Equal(
            "PartNumber=SIMULATED-PN-0001@uds.did.F187"
            + "|SoftwareVersion=SIMULATED-SW-1.0@uds.did.F189"
            + "|HardwareNumber=SIMULATED-HW-0001@uds.did.F191"
            + "|Supplier=SIMULATED-SUPPLIER@uds.did.F18A"
            + "|CalibrationId=SIMULATED-CAL-01@obd2.09.04"
            + "|EcuName=SIMULATED-ECU@obd2.09.0A",
            Describe(result.Data));
        Assert.All(result.Data!, row => Assert.Equal(OperationStatus.Success, row.Status));
    }

    [Fact]
    public async Task TheSource_MapsTheEngineResultWithoutChangingIt()
    {
        var (h, source, _) = await CreateAsync();
        var sessionId = h.Session.Info!.SessionId;

        var direct = await h.Diagnostics.ReadEcuInfoAsync(sessionId, Ecu, None);
        var mapped = await source.ReadAsync(sessionId, Ecu, None);

        Assert.NotNull(direct.Data);
        Assert.NotNull(mapped.Data);
        Assert.Equal(direct.Status, mapped.Status);
        Assert.Equal(direct.IsSimulated, mapped.IsSimulated);
        Assert.Equal(direct.Data.Entries.Count, mapped.Data.Count);
        for (var i = 0; i < mapped.Data.Count; i++)
        {
            var entry = direct.Data.Entries[i];
            var row = mapped.Data[i];
            Assert.Equal(entry.Field.ToString(), row.Field);
            Assert.Equal(entry.Status, row.Status);
            Assert.Equal(entry.Value, row.Value);
            Assert.Equal(entry.RawValue, row.RawValue);
            Assert.Equal(entry.Identifier, row.Identifier);
            Assert.Equal(entry.Message, row.Message);
        }
    }

    [Fact]
    public async Task TheScreen_ShowsTheSimulatedSedanValues_AndTheSimulationFlag()
    {
        var (_, _, vm) = await CreateAsync();

        await vm.ReadCommand.ExecuteAsync();

        Assert.Equal(6, vm.Rows.Count);
        Assert.True(vm.IsSimulated);
        Assert.Equal("OpStatus_Success", vm.StatusKey);
        var partNumber = Assert.Single(vm.Rows, r => r.Field == "PartNumber");
        Assert.Equal("SIMULATED-PN-0001", partNumber.DisplayValue);
        Assert.Equal("EcuInfoRow_Ok", partNumber.StateKey);
        Assert.Equal("EcuInfoField_PartNumber", partNumber.FieldKey);
    }

    // ---- unsupported and partial ----

    [Fact]
    public async Task TheLimitedVehicle_ShowsOneValue_AndFiveUnsupportedFieldsWithoutValues()
    {
        var (_, _, vm) = await CreateAsync(deviceIndex: 1);

        await vm.ReadCommand.ExecuteAsync();

        Assert.Equal("OpStatus_PartialSuccess", vm.StatusKey);
        Assert.Equal(6, vm.Rows.Count);
        var calibration = Assert.Single(vm.Rows, r => r.Field == "CalibrationId");
        Assert.Equal("SIMULATED-CAL-02", calibration.DisplayValue);
        var unsupported = vm.Rows.Where(r => r.Field != "CalibrationId").ToArray();
        Assert.Equal(5, unsupported.Length);
        Assert.All(unsupported, row =>
        {
            Assert.Equal(OperationStatus.Unsupported, row.Status);
            Assert.Null(row.Value);
            Assert.Null(row.RawValue);
            Assert.Equal("—", row.DisplayValue);
            Assert.Equal("EcuInfoRow_Unsupported", row.StateKey);
        });
    }

    [Fact]
    public async Task DataThatIsNotText_ReachesTheScreenAsRawBytesOnly()
    {
        var (h, _, vm) = await CreateAsync();
        h.Mock.Adapter.ResponseOverride = Reply("22F189", [0x62, 0xF1, 0x89, 0x01, 0x02]);

        await vm.ReadCommand.ExecuteAsync();

        Assert.Equal("OpStatus_PartialSuccess", vm.StatusKey);
        var version = Assert.Single(vm.Rows, r => r.Field == "SoftwareVersion");
        Assert.Null(version.Value);
        Assert.Equal("01 02", version.DisplayValue);
        Assert.Equal("EcuInfoRow_Raw", version.StateKey);
    }

    [Fact]
    public async Task ARejectedIdentifier_IsShownAsUnsupported_AndTheOtherFieldsKeepTheirValues()
    {
        var (h, _, vm) = await CreateAsync();
        h.Mock.Adapter.ResponseOverride = Reply("22F18A", [0x7F, 0x22, 0x31]);

        await vm.ReadCommand.ExecuteAsync();

        Assert.Equal("OpStatus_PartialSuccess", vm.StatusKey);
        var supplier = Assert.Single(vm.Rows, r => r.Field == "Supplier");
        Assert.Equal(OperationStatus.Unsupported, supplier.Status);
        Assert.Equal("—", supplier.DisplayValue);
        Assert.Equal(5, vm.Rows.Count(r => r.Status == OperationStatus.Success));
    }

    // ---- no data and failures ----

    [Fact]
    public async Task AnUnknownEcu_ReturnsNoRows_AndTheEnginesCode()
    {
        var (h, source, _) = await CreateAsync();

        var result = await source.ReadAsync(h.Session.Info!.SessionId, "engine", None);

        Assert.Equal(OperationStatus.Unsupported, result.Status);
        Assert.Equal("UnknownEcu", result.ErrorCode);
        Assert.Null(result.Data);
    }

    [Fact]
    public async Task AnUnknownSession_ReturnsNoRows_AndTheEnginesCode()
    {
        var (_, source, _) = await CreateAsync();

        var result = await source.ReadAsync(Guid.NewGuid(), Ecu, None);

        Assert.Equal("UnknownSession", result.ErrorCode);
        Assert.Null(result.Data);
    }

    [Fact]
    public async Task ACancelledRead_ReturnsNoRows()
    {
        var (h, source, _) = await CreateAsync();

        var result = await source.ReadAsync(h.Session.Info!.SessionId, Ecu, new CancellationToken(true));

        Assert.Equal(OperationStatus.Cancelled, result.Status);
        Assert.Null(result.Data);
    }

    [Fact]
    public async Task ATransportError_ShowsEveryFieldWithoutAValue_AndKeepsTheSession()
    {
        var (h, _, vm) = await CreateAsync();
        h.Mock.Adapter.Fault = MockFault.TransportError;

        await vm.ReadCommand.ExecuteAsync();

        Assert.Equal($"OpStatus_{OperationStatus.TransportError}", vm.StatusKey);
        Assert.Equal(6, vm.Rows.Count);
        Assert.All(vm.Rows, row =>
        {
            Assert.Null(row.Value);
            Assert.Equal("—", row.DisplayValue);
        });
        Assert.True(h.Session.IsActive);
    }

    [Fact]
    public async Task ALostConnection_ShowsNoRows_AndEndsTheSessionInTheUi()
    {
        var (h, _, vm) = await CreateAsync();
        h.Mock.Adapter.Fault = MockFault.Disconnect;

        await vm.ReadCommand.ExecuteAsync();

        Assert.Equal($"OpStatus_{OperationStatus.NotConnected}", vm.StatusKey);
        Assert.Empty(vm.Rows);
        Assert.False(h.Session.IsActive);
    }

    [Fact]
    public async Task AServiceWithoutTheMethod_IsShownAsUnsupported_NeverAsEmptySuccess()
    {
        var h = new Harness();
        await h.ConnectAndScanAsync();
        var vm = new EcuInfoViewModel(new DiagnosticEcuInfoSource(new OlderService()), h.Session);

        await vm.ReadCommand.ExecuteAsync();

        Assert.Empty(vm.Rows);
        Assert.Equal("OpStatus_Unsupported", vm.StatusKey);
        Assert.False(vm.IsSimulated);
    }

    [Fact]
    public void TheSource_RequiresAService()
    {
        Assert.Throws<ArgumentNullException>(() =>
        {
            _ = new DiagnosticEcuInfoSource(null!);
        });
    }

    /// <summary>An implementation written before ReadEcuInfoAsync existed: it uses the default member.</summary>
    private sealed class OlderService : IDiagnosticService
    {
        public Task<OperationResult<DiagnosticSessionInfo>> StartSessionAsync(
            string adapterId, VehicleIdentity? manualVehicle, CancellationToken ct) =>
            throw new NotSupportedException();

        public Task<OperationResult<VehicleIdentity>> ReadVehicleIdentityAsync(
            Guid sessionId, CancellationToken ct) => throw new NotSupportedException();

        public Task<OperationResult<IReadOnlyList<EcuScanResult>>> FullScanAsync(
            Guid sessionId, CancellationToken ct) => throw new NotSupportedException();

        public Task<OperationResult<IReadOnlyList<DtcRecord>>> ReadDtcsAsync(
            Guid sessionId, string ecuId, CancellationToken ct) => throw new NotSupportedException();

        public Task<OperationResult<IReadOnlyList<LiveDataPoint>>> ReadLiveDataAsync(
            Guid sessionId, string ecuId, IReadOnlyList<string> parameterIds, CancellationToken ct) =>
            throw new NotSupportedException();

        public Task<OperationResult<FreezeFrameRecord?>> ReadFreezeFrameAsync(
            Guid sessionId, string ecuId, string? dtcCode, CancellationToken ct) =>
            throw new NotSupportedException();
    }
}
