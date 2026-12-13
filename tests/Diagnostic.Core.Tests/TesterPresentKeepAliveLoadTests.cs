using Adapters.Mock;
using Contracts;
using Diagnostic.Protocols;

namespace Diagnostic.Core.Tests;

/// <summary>TEST DATA: TesterPresent keep-alive with failing pings and interleaved reads.</summary>
public class TesterPresentKeepAliveLoadTests
{
    private static readonly CancellationToken None = CancellationToken.None;

    private static async Task<VciConnectionManager> ConnectAsync(Func<byte[], byte[]> responder)
    {
        var adapter = new MockVciAdapter();
        adapter.ResponseOverride = request => responder(request);
        var manager = new VciConnectionManager(adapter);
        var connected = await manager.ConnectAsync(SimulatedVehicles.Sedan.AdapterId, None);
        Assert.Equal(OperationStatus.Success, connected.Status);
        return manager;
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
    public async Task Survives_failed_pings()
    {
        await using var manager = await ConnectAsync(_ => new byte[] { 0x7F, 0x3E, 0x12 });
        await using var keepAlive = new TesterPresentKeepAlive(new UdsReader(manager), TimeSpan.FromMilliseconds(30));

        keepAlive.Start();
        await WaitUntilAsync(() => keepAlive.Failed >= 3);

        Assert.True(keepAlive.IsRunning);
        Assert.True(keepAlive.ConsecutiveFailures >= 3);
        Assert.True(keepAlive.LastStatus == OperationStatus.Unsupported);
    }

    [Fact]
    public async Task Does_not_disturb_other_requests_on_the_same_connection()
    {
        await using var manager = await ConnectAsync(request => request[0] switch
        {
            0x3E => new byte[] { 0x7E, 0x00 },
            0x22 => new byte[] { 0x62, request[1], request[2], 0xAA },
            _ => new byte[] { 0x7F, request[0], 0x11 },
        });
        var reader = new UdsReader(manager);
        await using var keepAlive = new TesterPresentKeepAlive(reader, TimeSpan.FromMilliseconds(10));
        keepAlive.Start();

        // Keep reading until several pings went out in between, so both kinds of request really interleave.
        var reads = 0;
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (keepAlive.Sent < 5 && DateTime.UtcNow < deadline)
        {
            var read = await reader.ReadDataByIdentifierAsync(0x1234, None);

            Assert.Equal(OperationStatus.Success, read.Status);
            Assert.Equal(new byte[] { 0xAA }, read.Data);
            reads++;
            await Task.Delay(1);
        }

        await keepAlive.StopAsync();
        Assert.True(reads > 0);
        Assert.True(keepAlive.Sent >= 5);
        Assert.Equal(0, keepAlive.Failed);
    }
}
