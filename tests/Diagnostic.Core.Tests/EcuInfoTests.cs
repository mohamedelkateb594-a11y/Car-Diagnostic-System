using System.Text;
using Adapters.Mock;
using Contracts;

namespace Diagnostic.Core.Tests;

/// <summary>ECU information over SIMULATED data only.</summary>
public class EcuInfoTests
{
    private const string Ecu = DiagnosticService.Obd2EcuId;
    private const string Sedan = "mock-sedan";
    private static readonly CancellationToken None = CancellationToken.None;

    private static async Task<Guid> StartAsync(IDiagnosticService service, string adapterId = Sedan)
    {
        var session = await service.StartSessionAsync(adapterId, null, None);
        Assert.NotNull(session.Data);
        return session.Data.SessionId;
    }

    private static EcuInfoEntry Entry(OperationResult<EcuInfo> result, EcuInfoField field)
    {
        Assert.NotNull(result.Data);
        return Assert.Single(result.Data.Entries, e => e.Field == field);
    }

    private static string Values(OperationResult<EcuInfo> result)
    {
        Assert.NotNull(result.Data);
        return string.Join('|', result.Data.Entries.Select(e => $"{e.Field}={e.Value}@{e.Identifier}"));
    }

    // Answers one request with fixed bytes; every other request goes to the simulated vehicle.
    private static async Task<OperationResult<EcuInfo>> ReadWithReplyAsync(string request, byte[] response)
    {
        await using var service = new MockDiagnosticService();
        service.Adapter.ResponseOverride = sent => Convert.ToHexString(sent) == request ? response : null;
        var id = await StartAsync(service);
        return await service.ReadEcuInfoAsync(id, Ecu, None);
    }

    [Fact]
    public async Task All_fields_are_read_from_the_simulated_ecu()
    {
        await using var service = new MockDiagnosticService();
        var id = await StartAsync(service);

        var result = await service.ReadEcuInfoAsync(id, Ecu, None);

        Assert.Equal(OperationStatus.Success, result.Status);
        Assert.True(result.IsSimulated);
        Assert.Null(result.Message);
        Assert.Null(result.ErrorCode);
        Assert.Equal(Ecu, result.Data?.EcuId);
        Assert.Equal(
            "PartNumber=SIMULATED-PN-0001@uds.did.F187"
            + "|SoftwareVersion=SIMULATED-SW-1.0@uds.did.F189"
            + "|HardwareNumber=SIMULATED-HW-0001@uds.did.F191"
            + "|Supplier=SIMULATED-SUPPLIER@uds.did.F18A"
            + "|CalibrationId=SIMULATED-CAL-01@obd2.09.04"
            + "|EcuName=SIMULATED-ECU@obd2.09.0A",
            Values(result));
        Assert.All(result.Data!.Entries, e => Assert.Equal(OperationStatus.Success, e.Status));
    }

    [Fact]
    public async Task Unsupported_fields_have_no_value()
    {
        await using var service = new MockDiagnosticService();
        var id = await StartAsync(service, "mock-limited");

        var result = await service.ReadEcuInfoAsync(id, Ecu, None);

        Assert.Equal(OperationStatus.PartialSuccess, result.Status);
        Assert.Equal("SIMULATED-CAL-02", Entry(result, EcuInfoField.CalibrationId).Value);
        EcuInfoField[] missing =
        [
            EcuInfoField.PartNumber,
            EcuInfoField.SoftwareVersion,
            EcuInfoField.HardwareNumber,
            EcuInfoField.Supplier,
            EcuInfoField.EcuName,
        ];
        foreach (var field in missing)
        {
            var entry = Entry(result, field);
            Assert.Equal(OperationStatus.Unsupported, entry.Status);
            Assert.Null(entry.Value);
            Assert.Null(entry.RawValue);
            Assert.NotNull(entry.Message);
        }
    }

    [Fact]
    public async Task A_rejected_service_and_unreported_types_are_not_requested()
    {
        var sent = new List<string>();
        await using var service = new MockDiagnosticService();
        service.Adapter.ResponseOverride = request =>
        {
            sent.Add(Convert.ToHexString(request));
            return null;
        };
        var id = await StartAsync(service, "mock-limited");

        await service.ReadEcuInfoAsync(id, Ecu, None);

        Assert.Equal("22F187,0900,0904", string.Join(',', sent));
    }

    [Fact]
    public async Task One_unsupported_identifier_does_not_hide_the_others()
    {
        var result = await ReadWithReplyAsync("22F18A", [0x7F, 0x22, 0x31]);

        Assert.Equal(OperationStatus.PartialSuccess, result.Status);
        Assert.Equal("NegativeResponse", result.ErrorCode);
        var supplier = Entry(result, EcuInfoField.Supplier);
        Assert.Equal(OperationStatus.Unsupported, supplier.Status);
        Assert.Equal("7F 22 31", supplier.Message);
        Assert.Null(supplier.Value);
        Assert.Equal(5, result.Data!.Entries.Count(e => e.Status == OperationStatus.Success));
    }

    [Fact]
    public async Task A_refused_identifier_is_a_failure_and_not_unsupported()
    {
        var result = await ReadWithReplyAsync("22F187", [0x7F, 0x22, 0x33]);

        Assert.Equal(OperationStatus.PartialSuccess, result.Status);
        var partNumber = Entry(result, EcuInfoField.PartNumber);
        Assert.Equal(OperationStatus.Failed, partNumber.Status);
        Assert.Equal("7F 22 33", partNumber.Message);
        Assert.Equal(OperationStatus.Success, Entry(result, EcuInfoField.SoftwareVersion).Status);
    }

    [Fact]
    public async Task An_ecu_that_offers_nothing_is_unsupported()
    {
        var vehicle = SimulatedVehicles.Sedan with { VehicleInfo = null, DataIdentifiers = null };
        await using var service = new MockDiagnosticService(new MockVciAdapter([vehicle]));
        var id = await StartAsync(service);

        var result = await service.ReadEcuInfoAsync(id, Ecu, None);

        Assert.Equal(OperationStatus.Unsupported, result.Status);
        Assert.NotNull(result.Data);
        Assert.Equal(6, result.Data.Entries.Count);
        Assert.All(result.Data.Entries, e =>
        {
            Assert.Equal(OperationStatus.Unsupported, e.Status);
            Assert.Null(e.Value);
        });
    }

    [Fact]
    public async Task Data_that_is_not_text_is_returned_raw_only()
    {
        var result = await ReadWithReplyAsync("22F189", [0x62, 0xF1, 0x89, 0x01, 0x02]);

        Assert.Equal(OperationStatus.PartialSuccess, result.Status);
        Assert.Equal("ValueNotText", result.ErrorCode);
        var version = Entry(result, EcuInfoField.SoftwareVersion);
        Assert.Equal(OperationStatus.PartialSuccess, version.Status);
        Assert.Null(version.Value);
        Assert.Equal("01 02", version.RawValue);
    }

    [Fact]
    public async Task An_empty_field_is_not_a_value()
    {
        var result = await ReadWithReplyAsync("22F191", [0x62, 0xF1, 0x91, 0x00, 0x00]);

        var hardware = Entry(result, EcuInfoField.HardwareNumber);
        Assert.Equal(OperationStatus.InvalidResponse, hardware.Status);
        Assert.Null(hardware.Value);
        Assert.Equal("00 00", hardware.RawValue);
    }

    [Fact]
    public async Task A_reply_for_another_identifier_is_invalid()
    {
        var result = await ReadWithReplyAsync("22F187", [0x62, 0xF1, 0x88, 0x41]);

        var partNumber = Entry(result, EcuInfoField.PartNumber);
        Assert.Equal(OperationStatus.InvalidResponse, partNumber.Status);
        Assert.Null(partNumber.Value);
    }

    [Fact]
    public async Task Several_calibration_ids_are_all_returned()
    {
        var items = Encoding.ASCII.GetBytes("SIMULATED-CAL-0ASIMULATED-CAL-0B");

        var result = await ReadWithReplyAsync("0904", [0x49, 0x04, 0x02, .. items]);

        Assert.NotNull(result.Data);
        Assert.Equal(
            "SIMULATED-CAL-0A,SIMULATED-CAL-0B",
            string.Join(
                ',',
                result.Data.Entries.Where(e => e.Field == EcuInfoField.CalibrationId).Select(e => e.Value)));
    }

    [Fact]
    public async Task A_silent_ecu_gives_timeouts_and_no_values()
    {
        await using var service = new MockDiagnosticService(
            options: new DiagnosticOptions { RequestTimeout = TimeSpan.FromMilliseconds(100) });
        var id = await StartAsync(service);
        service.Adapter.Fault = MockFault.NoResponse;

        var result = await service.ReadEcuInfoAsync(id, Ecu, None);

        Assert.Equal(OperationStatus.Timeout, result.Status);
        Assert.NotNull(result.Data);
        Assert.Equal(6, result.Data.Entries.Count);
        Assert.All(result.Data.Entries, e =>
        {
            Assert.Equal(OperationStatus.Timeout, e.Status);
            Assert.Null(e.Value);
        });
        Assert.Contains("not read", Entry(result, EcuInfoField.Supplier).Message);
    }

    [Fact]
    public async Task A_transport_error_is_reported()
    {
        await using var service = new MockDiagnosticService();
        var id = await StartAsync(service);
        service.Adapter.Fault = MockFault.TransportError;

        var result = await service.ReadEcuInfoAsync(id, Ecu, None);

        Assert.Equal(OperationStatus.TransportError, result.Status);
        Assert.NotNull(result.Data);
        Assert.All(result.Data.Entries, e => Assert.Null(e.Value));
    }

    [Fact]
    public async Task A_connection_lost_during_the_read_returns_no_data()
    {
        await using var service = new MockDiagnosticService();
        service.Adapter.ResponseOverride = _ =>
        {
            service.Adapter.Fault = MockFault.Disconnect;
            return null;
        };
        var id = await StartAsync(service);

        var result = await service.ReadEcuInfoAsync(id, Ecu, None);

        Assert.Equal(OperationStatus.NotConnected, result.Status);
        Assert.Null(result.Data);
    }

    [Fact]
    public async Task A_closed_connection_is_not_connected()
    {
        await using var service = new MockDiagnosticService();
        var id = await StartAsync(service);
        await service.Connection.DisconnectAsync(None);

        var result = await service.ReadEcuInfoAsync(id, Ecu, None);

        Assert.Equal(OperationStatus.NotConnected, result.Status);
        Assert.Null(result.Data);
    }

    [Fact]
    public async Task Unknown_session_and_unknown_ecu_are_rejected()
    {
        await using var service = new MockDiagnosticService();
        var id = await StartAsync(service);

        var session = await service.ReadEcuInfoAsync(Guid.NewGuid(), Ecu, None);
        var ecu = await service.ReadEcuInfoAsync(id, "engine", None);

        Assert.Equal("UnknownSession", session.ErrorCode);
        Assert.Equal(OperationStatus.Unsupported, ecu.Status);
        Assert.Equal("UnknownEcu", ecu.ErrorCode);
        Assert.Null(ecu.Data);
    }

    [Fact]
    public async Task A_cancelled_read_sends_nothing()
    {
        var requests = 0;
        await using var service = new MockDiagnosticService();
        service.Adapter.ResponseOverride = _ =>
        {
            requests++;
            return null;
        };
        var id = await StartAsync(service);

        var result = await service.ReadEcuInfoAsync(id, Ecu, new CancellationToken(true));

        Assert.Equal(OperationStatus.Cancelled, result.Status);
        Assert.Null(result.Data);
        Assert.Equal(0, requests);
    }

    [Fact]
    public async Task Cancelling_during_the_read_stops_it()
    {
        using var cancellation = new CancellationTokenSource();
        var requests = 0;
        await using var service = new MockDiagnosticService();
        service.Adapter.ResponseOverride = _ =>
        {
            requests++;
            cancellation.Cancel();
            return null;
        };
        var id = await StartAsync(service);

        var result = await service.ReadEcuInfoAsync(id, Ecu, cancellation.Token);

        Assert.Equal(OperationStatus.Cancelled, result.Status);
        Assert.Null(result.Data);
        Assert.Equal(1, requests);
    }

    [Fact]
    public async Task All_fields_are_read_over_can()
    {
        await using var manager = new VciConnectionManager(SimulatedCanAdapter.Create(SimulatedVehicles.Sedan));
        var service = new DiagnosticService(manager);
        var id = await StartAsync(service, "mock-sedan-can");

        var result = await service.ReadEcuInfoAsync(id, Ecu, None);

        Assert.Equal(OperationStatus.Success, result.Status);
        Assert.True(result.IsSimulated);
        Assert.Equal("SIMULATED-PN-0001", Entry(result, EcuInfoField.PartNumber).Value);
        Assert.Equal("SIMULATED-ECU", Entry(result, EcuInfoField.EcuName).Value);
    }

    [Fact]
    public async Task Identifiers_rejected_over_can_are_unsupported()
    {
        await using var manager = new VciConnectionManager(
            SimulatedCanAdapter.Create(SimulatedVehicles.Sedan, SimulatedUdsData.Sample));
        var service = new DiagnosticService(manager);
        var id = await StartAsync(service, "mock-sedan-can");

        var result = await service.ReadEcuInfoAsync(id, Ecu, None);

        Assert.Equal(OperationStatus.PartialSuccess, result.Status);
        Assert.Equal(OperationStatus.Unsupported, Entry(result, EcuInfoField.PartNumber).Status);
        Assert.Equal("SIMULATED-CAL-01", Entry(result, EcuInfoField.CalibrationId).Value);
    }

    [Fact]
    public async Task The_description_wrapper_forwards_ecu_information()
    {
        await using var mock = new MockDiagnosticService();
        IDiagnosticService service = new DtcDescribingDiagnosticService(mock, new NoDefinitions());
        var id = await StartAsync(service);

        var result = await service.ReadEcuInfoAsync(id, Ecu, None);

        Assert.Equal(OperationStatus.Success, result.Status);
    }

    [Fact]
    public async Task An_implementation_without_the_method_reports_unsupported()
    {
        IDiagnosticService service = new OlderService();

        var result = await service.ReadEcuInfoAsync(Guid.NewGuid(), Ecu, None);

        Assert.Equal(OperationStatus.Unsupported, result.Status);
        Assert.Equal("NotImplemented", result.ErrorCode);
        Assert.Null(result.Data);
    }

    private sealed class NoDefinitions : IDtcDefinitionSource
    {
        public ValueTask<DtcDefinition?> FindGenericAsync(string code, CancellationToken ct) =>
            ValueTask.FromResult<DtcDefinition?>(null);
    }

    /// <summary>An implementation written before ReadEcuInfoAsync existed.</summary>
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
