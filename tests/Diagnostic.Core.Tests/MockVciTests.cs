using Adapters.Vci;
using Adapters.Vci.Simulated;
using Contracts;

namespace Diagnostic.Core.Tests;

/// <summary>TEST DATA: the Mock VCI provider, which stands in for a device and a vehicle.</summary>
public class MockVciTests
{
    private static readonly CancellationToken None = CancellationToken.None;
    private static readonly TimeSpan Window = TimeSpan.FromMilliseconds(150);

    private static readonly DiagnosticOptions Options = new()
    {
        EcuDiscoveryWindow = Window,
        RequestTimeout = TimeSpan.FromMilliseconds(300),
    };

    private static readonly ReconnectPolicy Fast = new()
    {
        MaxAttempts = 5,
        InitialDelay = TimeSpan.FromMilliseconds(10),
        MaxDelay = TimeSpan.FromMilliseconds(40),
        CheckInterval = TimeSpan.FromMilliseconds(20),
    };

    [Fact]
    public async Task The_three_mock_devices_are_listed_and_named_simulated()
    {
        var adapter = new AutoCanVciAdapter([new MockCanProvider()], Window);

        var found = await adapter.DiscoverAsync(None);

        Assert.Equal(new[] { "mock:vehicle", "mock:fragile", "mock:empty" }, found.Select(a => a.AdapterId));
        Assert.All(found, a => Assert.Contains("SIMULATED", a.DisplayName, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Each_ecu_is_read_on_its_own_and_the_silent_one_does_not_stop_the_scan()
    {
        await using var manager = new VciConnectionManager(
            new AutoCanVciAdapter([new MockCanProvider()], Window), Options);
        var service = new DiagnosticService(manager);
        var session = await service.StartSessionAsync("mock:vehicle", null, None);
        Assert.NotNull(session.Data);
        var id = session.Data.SessionId;

        var vin = await service.ReadVehicleIdentityAsync(id, None);
        var scan = await service.FullScanAsync(id, None);
        var live = await service.ReadLiveDataAsync(id, "can:7E8", [], None);

        Assert.True(session.Data.IsSimulated);
        Assert.Equal("TESTVEH0123456789", vin.Data?.Vin);
        Assert.Equal(OperationStatus.PartialSuccess, scan.Status);
        Assert.NotNull(scan.Data);
        Assert.Equal(new[] { "can:7E8", "can:7E9", "can:7EA" }, scan.Data.Select(e => e.EcuId));
        Assert.Equal(
            new[] { EcuScanStatus.Responded, EcuScanStatus.Responded, EcuScanStatus.NoResponse },
            scan.Data.Select(e => e.Status));
        Assert.Equal("P0133", Assert.Single(scan.Data[0].Dtcs).Code);
        Assert.Equal("P0700", Assert.Single(scan.Data[1].Dtcs).Code);
        Assert.Empty(scan.Data[2].Dtcs);
        Assert.NotNull(live.Data);
        var speed = Assert.Single(live.Data, p => p.Unit == "rpm");
        Assert.InRange(speed.Value, 900, 1200);
        Assert.True(live.Data.All(p => p.IsSimulated));
    }

    [Fact]
    public async Task A_device_without_a_vehicle_is_reported_and_nothing_is_left_connected()
    {
        var adapter = new AutoCanVciAdapter([new MockCanProvider()], Window);

        var result = await adapter.ConnectAsync("mock:empty", None);

        Assert.Equal("NoEcuResponse", result.ErrorCode);
        Assert.False(adapter.IsConnected);
    }

    [Fact]
    public async Task A_pulled_cable_gives_failed_results_and_never_an_exception()
    {
        var mock = new MockCanProvider();
        await using var manager = new VciConnectionManager(new AutoCanVciAdapter([mock], Window), Options);
        var service = new DiagnosticService(manager);
        var session = await service.StartSessionAsync("mock:vehicle", null, None);
        Assert.NotNull(session.Data);
        Assert.True(mock.UnplugActive());

        var dtcs = await service.ReadDtcsAsync(session.Data.SessionId, "can:7E8", None);
        var scan = await service.FullScanAsync(session.Data.SessionId, None);
        var live = await service.ReadLiveDataAsync(session.Data.SessionId, "can:7E8", [], None);

        Assert.False(manager.IsConnected);
        Assert.Equal(OperationStatus.NotConnected, dtcs.Status);
        Assert.Equal(OperationStatus.NotConnected, scan.Status);
        Assert.Equal(OperationStatus.NotConnected, live.Status);
    }

    [Fact]
    public async Task A_dropped_link_is_restored_through_the_supervised_adapter()
    {
        var mock = new MockCanProvider(TimeSpan.FromMilliseconds(600));
        var log = new ConnectionLog();
        await using var manager = new VciConnectionManager(
            new LoggingVciAdapter(new AutoCanVciAdapter([mock], Window), log), Options);
        await using var supervisor = new VciSupervisor(manager, log, Fast);
        var adapter = new SupervisedVciAdapter(manager, supervisor);
        var reconnected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        supervisor.Reconnected += (_, _) => reconnected.TrySetResult();

        var connected = await adapter.ConnectAsync("mock:fragile", None);
        await reconnected.Task.WaitAsync(TimeSpan.FromSeconds(15));

        Assert.Equal(OperationStatus.Success, connected.Status);
        Assert.Equal("mock:fragile", adapter.CurrentAdapterId);
        Assert.Equal(VciConnectionState.Connected, supervisor.State);
        var events = log.Snapshot().Select(e => e.Event).ToList();
        Assert.Contains("ConnectionLost", events);
        Assert.Contains("Reconnected", events);
    }

    [Fact]
    public async Task A_deliberate_disconnect_through_the_supervised_adapter_forgets_the_device()
    {
        await using var manager = new VciConnectionManager(
            new AutoCanVciAdapter([new MockCanProvider()], Window), Options);
        await using var supervisor = new VciSupervisor(manager, new ConnectionLog(), Fast);
        var adapter = new SupervisedVciAdapter(manager, supervisor);
        await adapter.ConnectAsync("mock:vehicle", None);

        await adapter.DisconnectAsync(None);

        Assert.Null(adapter.CurrentAdapterId);
        Assert.False(adapter.IsConnected);
        Assert.Equal(VciConnectionState.Disconnected, supervisor.State);
    }
}
