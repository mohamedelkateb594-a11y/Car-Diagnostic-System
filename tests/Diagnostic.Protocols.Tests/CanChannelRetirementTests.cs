using System.Threading.Channels;
using Contracts;

namespace Diagnostic.Protocols.Tests;

/// <summary>Runs against in-memory channels only. CAN identifiers are arbitrary test values.</summary>
public class CanChannelRetirementTests
{
    private static readonly CancellationToken None = CancellationToken.None;

    [Fact]
    public async Task Channel_that_ignores_cancellation_is_retired_and_not_used_for_the_next_request()
    {
        var channel = new IgnoringChannel();
        var transport = new IsoTpTransport(channel, new IsoTpOptions(0x100, 0x200, false));

        var first = await transport.ExchangeAsync([0x01, 0x0C], TimeSpan.FromMilliseconds(100), None);
        Assert.Equal(OperationStatus.Timeout, first.Status);
        Assert.True(CanChannelHealth.IsRetired(channel));

        // A frame that arrives after the grace period goes to the read that is still outstanding.
        channel.Deliver(new CanFrame(0x200, false, [0x04, 0x41, 0x0C, 0x22, 0x22]));
        var second = await transport.ExchangeAsync([0x01, 0x0C], TimeSpan.FromSeconds(2), None);

        Assert.Equal(OperationStatus.TransportError, second.Status);
        Assert.Equal("CanChannelRetired", second.ErrorCode);
        Assert.Null(second.Value);
        Assert.Equal(1, channel.ReceiveCalls);
        Assert.Single(channel.Sent);
    }

    [Fact]
    public async Task Channel_that_ends_a_cancelled_read_within_the_grace_period_stays_usable()
    {
        var channel = new SlowCancelChannel();
        var transport = new IsoTpTransport(channel, new IsoTpOptions(0x100, 0x200, false));

        var first = await transport.ExchangeAsync([0x01, 0x0C], TimeSpan.FromMilliseconds(100), None);
        channel.Reply = [0x04, 0x41, 0x0C, 0x22, 0x22];
        var second = await transport.ExchangeAsync([0x01, 0x0C], TimeSpan.FromSeconds(2), None);

        Assert.Equal(OperationStatus.Timeout, first.Status);
        Assert.False(CanChannelHealth.IsRetired(channel));
        Assert.NotNull(second.Value);
        Assert.Equal("410C2222", Convert.ToHexString(second.Value));
    }

    [Fact]
    public async Task Discovery_retires_a_channel_that_ignores_cancellation_and_refuses_it_afterwards()
    {
        var channel = new IgnoringChannel();
        var discovery = new Obd2CanEcuDiscovery(channel);

        var first = await discovery.DiscoverAsync(TimeSpan.FromMilliseconds(100), None);
        Assert.Equal(OperationStatus.Timeout, first.Status);
        Assert.True(CanChannelHealth.IsRetired(channel));

        var second = await discovery.DiscoverAsync(TimeSpan.FromMilliseconds(100), None);

        Assert.Equal(OperationStatus.TransportError, second.Status);
        Assert.Equal("CanChannelRetired", second.ErrorCode);
        Assert.Null(second.Value);
        Assert.Equal(1, channel.ReceiveCalls);
        Assert.Single(channel.Sent);
    }

    // Its read never ends and ignores the cancellation token until the test delivers a frame.
    private sealed class IgnoringChannel : ICanChannel
    {
        private readonly TaskCompletionSource<CanFrame> _read = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _receiveCalls;

        public List<CanFrame> Sent { get; } = [];

        public int ReceiveCalls => Volatile.Read(ref _receiveCalls);

        public void Deliver(CanFrame frame) => _read.TrySetResult(frame);

        public Task SendAsync(CanFrame frame, CancellationToken ct)
        {
            Sent.Add(frame);
            return Task.CompletedTask;
        }

        public Task<CanFrame> ReceiveAsync(CancellationToken ct)
        {
            Interlocked.Increment(ref _receiveCalls);
            return _read.Task;
        }

        public Task DiscardReceivedAsync(CancellationToken ct) => Task.CompletedTask;
    }

    // Honours cancellation, but only after 100 ms, which is inside the grace period.
    private sealed class SlowCancelChannel : ICanChannel
    {
        private readonly Channel<CanFrame> _incoming = Channel.CreateUnbounded<CanFrame>();

        public byte[]? Reply { get; set; }

        public Task SendAsync(CanFrame frame, CancellationToken ct)
        {
            if (Reply is not null)
            {
                _incoming.Writer.TryWrite(new CanFrame(0x200, false, Reply));
            }

            return Task.CompletedTask;
        }

        public async Task<CanFrame> ReceiveAsync(CancellationToken ct)
        {
            try
            {
                return await _incoming.Reader.ReadAsync(ct);
            }
            catch (OperationCanceledException)
            {
                await Task.Delay(100, CancellationToken.None);
                throw;
            }
        }

        public Task DiscardReceivedAsync(CancellationToken ct)
        {
            while (_incoming.Reader.TryRead(out _))
            {
            }

            return Task.CompletedTask;
        }
    }
}
