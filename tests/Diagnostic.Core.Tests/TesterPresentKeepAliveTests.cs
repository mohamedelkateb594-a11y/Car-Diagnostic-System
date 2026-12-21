using Adapters.Mock;
using Contracts;
using Diagnostic.Protocols;

namespace Diagnostic.Core.Tests;

/// <summary>TEST DATA: TesterPresent keep-alive against the simulated adapter.</summary>
public class TesterPresentKeepAliveTests
{
    private static readonly CancellationToken None = CancellationToken.None;

    private static async Task<(VciConnectionManager Manager, MockVciAdapter Adapter)> ConnectAsync()
    {
        var adapter = new MockVciAdapter();
        adapter.ResponseOverride = request => request[0] switch
        {
            0x3E => new byte[] { 0x7E, 0x00 },
            0x22 => new byte[] { 0x62, request[1], request[2], 0xAA },
            _ => new byte[] { 0x7F, request[0], 0x11 },
        };
        var manager = new VciConnectionManager(adapter);
        var connected = await manager.ConnectAsync(SimulatedVehicles.Sedan.AdapterId, None);
        Assert.Equal(OperationStatus.Success, connected.Status);
        return (manager, adapter);
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "The condition was not reached in time.");
            await Task.Delay(10);
        }
    }

    [Fact]
    public async Task Rejects_a_non_positive_interval_and_a_second_start()
    {
        var (manager, _) = await ConnectAsync();
        await using var owner = manager;
        var reader = new UdsReader(manager);

        var bad = Record.Exception(() => new TesterPresentKeepAlive(reader, TimeSpan.Zero));
        Assert.IsType<ArgumentOutOfRangeException>(bad);

        await using var keepAlive = new TesterPresentKeepAlive(reader, TimeSpan.FromMilliseconds(50));
        keepAlive.Start();
        var second = Record.Exception(() => keepAlive.Start());
        Assert.IsType<InvalidOperationException>(second);
    }

    [Fact]
    public async Task Pings_until_stopped_and_then_stays_quiet()
    {
        var (manager, _) = await ConnectAsync();
        await using var owner = manager;
        await using var keepAlive = new TesterPresentKeepAlive(new UdsReader(manager), TimeSpan.FromMilliseconds(30));

        keepAlive.Start();
        await WaitUntilAsync(() => keepAlive.Sent >= 3);
        await keepAlive.StopAsync();
        var sentAtStop = keepAlive.Sent;
        await Task.Delay(200);

        Assert.False(keepAlive.IsRunning);
        Assert.Equal(sentAtStop, keepAlive.Sent);
        Assert.Equal(0, keepAlive.Failed);
        Assert.True(keepAlive.LastStatus == OperationStatus.Success);
    }

    [Fact]
    public async Task Stops_when_the_connection_is_gone()
    {
        var (manager, _) = await ConnectAsync();
        await using var owner = manager;
        await using var keepAlive = new TesterPresentKeepAlive(new UdsReader(manager), TimeSpan.FromMilliseconds(30));
        keepAlive.Start();
        await WaitUntilAsync(() => keepAlive.Sent >= 1);

        await manager.DisconnectAsync(None);
        await WaitUntilAsync(() => !keepAlive.IsRunning);

        Assert.True(keepAlive.LastStatus == OperationStatus.NotConnected);
    }
}
