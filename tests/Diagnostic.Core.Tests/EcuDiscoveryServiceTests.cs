using Adapters.Abstractions;
using Adapters.Mock;
using Contracts;

namespace Diagnostic.Core.Tests;

/// <summary>TEST DATA: ECU discovery through the diagnostic service, simulated adapters only.</summary>
public class EcuDiscoveryServiceTests
{
    private static readonly CancellationToken None = CancellationToken.None;
    private static readonly DiagnosticOptions Fast = new() { EcuDiscoveryWindow = TimeSpan.FromMilliseconds(200) };
    private static readonly string Sedan = SimulatedVehicles.Sedan.AdapterId;

    private static async Task<Guid> StartAsync(IDiagnosticService service, string adapterId)
    {
        var session = await service.StartSessionAsync(adapterId, null, None);
        Assert.NotNull(session.Data);
        return session.Data.SessionId;
    }

    [Fact]
    public async Task Mock_service_lists_one_simulated_ecu()
    {
        await using var service = new MockDiagnosticService(options: Fast);
        var id = await StartAsync(service, Sedan);

        var found = await service.DiscoverEcusAsync(id, None);

        Assert.Equal(OperationStatus.Success, found.Status);
        Assert.True(found.IsSimulated);
        Assert.NotNull(found.Data);
        var ecu = Assert.Single(found.Data);
        Assert.Equal(new DiscoveredEcu("can:7E8", "SIMULATED CAN ECU 7E8", "7E0", "7E8", false), ecu);
    }

    [Fact]
    public async Task Discovery_over_can_finds_the_ecu_and_reads_still_work()
    {
        var adapter = SimulatedCanAdapter.CreateObd2(SimulatedVehicles.Sedan);
        await using var manager = new VciConnectionManager(adapter, Fast);
        var service = new DiagnosticService(manager);
        var id = await StartAsync(service, $"{Sedan}-obd2-can");

        var found = await service.DiscoverEcusAsync(id, None);
        var identity = await service.ReadVehicleIdentityAsync(id, None);

        Assert.NotNull(found.Data);
        Assert.Equal("can:7E8", Assert.Single(found.Data).EcuId);
        Assert.Equal(SimulatedVehicles.Sedan.Vin, identity.Data?.Vin);
    }

    [Fact]
    public async Task No_answer_is_a_timeout_without_data_and_the_session_stays_usable()
    {
        await using var service = new MockDiagnosticService(options: Fast);
        var id = await StartAsync(service, Sedan);
        service.Adapter.Fault = MockFault.NoResponse;

        var silent = await service.DiscoverEcusAsync(id, None);
        service.Adapter.Fault = MockFault.None;
        var again = await service.DiscoverEcusAsync(id, None);

        Assert.Equal(OperationStatus.Timeout, silent.Status);
        Assert.Null(silent.Data);
        Assert.Equal(OperationStatus.Success, again.Status);
    }

    [Fact]
    public async Task Adapter_without_discovery_is_unsupported()
    {
        await using var manager = new VciConnectionManager(new PlainAdapter(new MockVciAdapter()), Fast);
        var service = new DiagnosticService(manager);
        var id = await StartAsync(service, Sedan);

        var found = await service.DiscoverEcusAsync(id, None);

        Assert.Equal(OperationStatus.Unsupported, found.Status);
        Assert.Equal("DiscoveryNotSupported", found.ErrorCode);
        Assert.Null(found.Data);
    }

    [Fact]
    public async Task Unknown_session_and_cancellation_are_reported()
    {
        await using var service = new MockDiagnosticService(options: Fast);
        var unknown = await service.DiscoverEcusAsync(Guid.NewGuid(), None);
        var id = await StartAsync(service, Sedan);
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        var stopped = await service.DiscoverEcusAsync(id, cancelled.Token);

        Assert.Equal("UnknownSession", unknown.ErrorCode);
        Assert.Equal(OperationStatus.Cancelled, stopped.Status);
    }

    /// <summary>An adapter that does not offer the optional discovery capability.</summary>
    private sealed class PlainAdapter(IVciAdapter inner) : IVciAdapter
    {
        public bool IsConnected => inner.IsConnected;

        public Task<IReadOnlyList<AdapterInfo>> DiscoverAsync(CancellationToken ct) => inner.DiscoverAsync(ct);

        public Task<OperationResult<bool>> ConnectAsync(string adapterId, CancellationToken ct) =>
            inner.ConnectAsync(adapterId, ct);

        public Task<OperationResult<bool>> DisconnectAsync(CancellationToken ct) => inner.DisconnectAsync(ct);

        public Task<OperationResult<byte[]>> SendAsync(byte[] request, TimeSpan timeout, CancellationToken ct) =>
            inner.SendAsync(request, timeout, ct);

        public ValueTask DisposeAsync() => inner.DisposeAsync();
    }
}
