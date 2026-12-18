using Adapters.Abstractions;
using Contracts;

namespace Diagnostic.Core.Tests;

public class VciSupervisorTests
{
    private static readonly CancellationToken None = CancellationToken.None;

    private static readonly ReconnectPolicy Fast = new()
    {
        MaxAttempts = 3,
        InitialDelay = TimeSpan.FromMilliseconds(10),
        MaxDelay = TimeSpan.FromMilliseconds(40),
        CheckInterval = TimeSpan.FromMilliseconds(20),
    };

    private static async Task WaitAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "Timed out waiting for the condition.");
            await Task.Delay(10);
        }
    }

    [Fact]
    public async Task A_lost_connection_is_restored_and_logged()
    {
        var adapter = new FakeVciAdapter();
        var log = new ConnectionLog();
        await using var manager = new VciConnectionManager(adapter);
        await using var supervisor = new VciSupervisor(manager, log, Fast);
        var reconnected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        supervisor.Reconnected += (_, _) => reconnected.TrySetResult();
        Assert.Equal(OperationStatus.Success, (await supervisor.ConnectAsync("fake", None)).Status);

        adapter.Drop();
        await reconnected.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(VciConnectionState.Connected, supervisor.State);
        Assert.True(adapter.IsConnected);
        Assert.Equal(2, adapter.ConnectCalls);
        var events = log.Snapshot().Select(e => e.Event).ToList();
        Assert.Contains("ConnectionLost", events);
        Assert.Contains("Reconnected", events);
    }

    [Fact]
    public async Task It_gives_up_after_the_configured_attempts()
    {
        var adapter = new FakeVciAdapter();
        var log = new ConnectionLog();
        await using var manager = new VciConnectionManager(adapter);
        await using var supervisor = new VciSupervisor(manager, log, Fast);
        await supervisor.ConnectAsync("fake", None);

        adapter.FailConnects(100);
        adapter.Drop();
        await WaitAsync(() => supervisor.State == VciConnectionState.Failed);

        Assert.Equal(1 + Fast.MaxAttempts, adapter.ConnectCalls);
        Assert.Contains(log.Snapshot(), e => e.Event == "ReconnectGaveUp" && e.Level == ConnectionLogLevel.Error);
    }

    [Fact]
    public async Task A_deliberate_disconnect_is_not_undone()
    {
        var adapter = new FakeVciAdapter();
        await using var manager = new VciConnectionManager(adapter);
        await using var supervisor = new VciSupervisor(manager, new ConnectionLog(), Fast);
        await supervisor.ConnectAsync("fake", None);

        await supervisor.DisconnectAsync(None);
        await Task.Delay(150);

        Assert.Equal(VciConnectionState.Disconnected, supervisor.State);
        Assert.False(adapter.IsConnected);
        Assert.Equal(1, adapter.ConnectCalls);
    }

    [Fact]
    public async Task A_failed_first_connect_is_reported_and_not_retried()
    {
        var adapter = new FakeVciAdapter();
        adapter.FailConnects(1);
        var log = new ConnectionLog();
        await using var manager = new VciConnectionManager(adapter);
        await using var supervisor = new VciSupervisor(manager, log, Fast);

        var result = await supervisor.ConnectAsync("fake", None);
        await Task.Delay(150);

        Assert.Equal(OperationStatus.TransportError, result.Status);
        Assert.Equal(VciConnectionState.Failed, supervisor.State);
        Assert.Equal(1, adapter.ConnectCalls);
        Assert.Contains(log.Snapshot(), e => e.Event == "ConnectFailed");
    }

    [Fact]
    public async Task The_logging_adapter_records_connect_and_logs_a_repeated_failure_once()
    {
        var fake = new FakeVciAdapter();
        var log = new ConnectionLog();
        var adapter = new LoggingVciAdapter(fake, log);

        await adapter.ConnectAsync("fake", None);
        for (var i = 0; i < 3; i++)
        {
            await adapter.SendAsync([0x01, 0x0C], TimeSpan.FromMilliseconds(50), None);
        }

        var events = log.Snapshot().Select(e => e.Event).ToList();
        Assert.Contains("Connected", events);
        Assert.Single(events, "RequestFailed");
        Assert.False(adapter.CanAddress("can:7E8"));
        var ecus = await adapter.DiscoverEcusAsync(TimeSpan.FromMilliseconds(10), None);
        Assert.Equal("DiscoveryNotSupported", ecus.ErrorCode);
    }
}
