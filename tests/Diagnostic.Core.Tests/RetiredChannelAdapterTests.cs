using Adapters.IsoTp;
using Adapters.Mock;
using Contracts;
using Diagnostic.Protocols;

namespace Diagnostic.Core.Tests;

/// <summary>TEST DATA: in-memory channels only.</summary>
public class RetiredChannelAdapterTests
{
    private const string AdapterId = "test-can";
    private static readonly CancellationToken None = CancellationToken.None;

    private static IsoTpVciAdapter CreateAdapter(Func<ICanChannel> open) =>
        new(
            new AdapterInfo(AdapterId, "TEST adapter", "Test", "Test", "1", ["TEST"]),
            open,
            new IsoTpOptions(0x100, 0x200, false),
            isSimulated: true);

    [Fact]
    public async Task A_retired_channel_makes_the_adapter_not_connected_until_a_new_channel_is_opened()
    {
        var ignoring = new IgnoringChannel();
        var fresh = new SimulatedCanEcu(0x100, 0x200, _ => null);
        var channels = new Queue<ICanChannel>([ignoring, fresh]);
        await using var adapter = CreateAdapter(channels.Dequeue);
        Assert.Equal(OperationStatus.Success, (await adapter.ConnectAsync(AdapterId, None)).Status);

        var sent = await adapter.SendAsync([0x01, 0x0C], TimeSpan.FromMilliseconds(100), None);

        Assert.Equal(OperationStatus.Timeout, sent.Status);
        Assert.False(adapter.IsConnected);

        var reconnect = await adapter.ConnectAsync(AdapterId, None);

        Assert.Equal(OperationStatus.Success, reconnect.Status);
        Assert.True(adapter.IsConnected);
    }

    [Fact]
    public async Task A_factory_that_returns_the_retired_channel_again_is_refused()
    {
        var ignoring = new IgnoringChannel();
        await using var adapter = CreateAdapter(() => ignoring);
        await adapter.ConnectAsync(AdapterId, None);
        await adapter.SendAsync([0x01, 0x0C], TimeSpan.FromMilliseconds(100), None);

        var reconnect = await adapter.ConnectAsync(AdapterId, None);

        Assert.Equal(OperationStatus.TransportError, reconnect.Status);
        Assert.Equal("CanChannelRetired", reconnect.ErrorCode);
        Assert.False(adapter.IsConnected);
    }

    // Its read ignores the cancellation token and never ends.
    private sealed class IgnoringChannel : ICanChannel
    {
        private readonly TaskCompletionSource<CanFrame> _read = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task SendAsync(CanFrame frame, CancellationToken ct) => Task.CompletedTask;

        public Task<CanFrame> ReceiveAsync(CancellationToken ct) => _read.Task;

        public Task DiscardReceivedAsync(CancellationToken ct) => Task.CompletedTask;
    }
}
