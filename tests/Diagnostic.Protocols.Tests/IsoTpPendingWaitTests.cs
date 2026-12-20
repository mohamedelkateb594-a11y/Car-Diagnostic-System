using System.Threading.Channels;
using Contracts;

namespace Diagnostic.Protocols.Tests;

/// <summary>
/// NRC 0x78 waiting with replies that arrive over time (in-memory channel, real clock, wide margins).
/// The timing values are TEST DATA, not P2/P2* values of any ECU.
/// </summary>
public class IsoTpPendingWaitTests
{
    private static readonly byte[] Pending = [0x03, 0x7F, 0x22, 0x78];
    private static readonly byte[] Final = [0x04, 0x62, 0x12, 0x34, 0x56];
    private static readonly byte[] Request = [0x22, 0x12, 0x34];

    private static IsoTpOptions Options(
        TimeSpan? pendingTimeout = null, int maxPending = 64, TimeSpan? maxWait = null) =>
        new(0x100, 0x200, false)
        {
            PendingResponseTimeout = pendingTimeout ?? TimeSpan.FromSeconds(2),
            MaxPendingResponses = maxPending,
            MaxPendingWait = maxWait ?? TimeSpan.FromSeconds(10),
        };

    private static Task<ParseResult<byte[]>> ExchangeAsync(
        TimedChannel channel, IsoTpOptions options, TimeSpan timeout, CancellationToken ct) =>
        new IsoTpTransport(channel, options).ExchangeAsync(Request, timeout, ct);

    [Fact]
    public async Task Final_response_may_arrive_after_the_request_timeout_when_pending_was_received()
    {
        var channel = new TimedChannel((100, Pending), (700, Final));

        var result = await ExchangeAsync(
            channel, Options(), TimeSpan.FromMilliseconds(400), CancellationToken.None);

        Assert.Equal(OperationStatus.Success, result.Status);
        Assert.Equal("62123456", Convert.ToHexString(result.Value!));
    }

    [Fact]
    public async Task Repeated_pending_replies_keep_extending_the_wait()
    {
        var channel = new TimedChannel(
            (100, Pending), (400, Pending), (700, Pending), (1000, Pending), (1300, Final));

        var result = await ExchangeAsync(
            channel, Options(TimeSpan.FromMilliseconds(600)), TimeSpan.FromMilliseconds(400), CancellationToken.None);

        Assert.Equal(OperationStatus.Success, result.Status);
        Assert.Equal("62123456", Convert.ToHexString(result.Value!));
    }

    [Fact]
    public async Task Silence_after_pending_is_a_timeout_and_never_a_success()
    {
        var channel = new TimedChannel((50, Pending));

        var result = await ExchangeAsync(
            channel, Options(TimeSpan.FromMilliseconds(300)), TimeSpan.FromMilliseconds(300), CancellationToken.None);

        Assert.Equal(OperationStatus.Timeout, result.Status);
        Assert.Equal("ResponsePendingTimeout", result.ErrorCode);
        Assert.Null(result.Value);
    }

    [Fact]
    public async Task Too_many_pending_replies_end_the_wait()
    {
        var channel = new TimedChannel((10, Pending), (20, Pending), (30, Pending), (40, Pending), (50, Pending));

        var result = await ExchangeAsync(
            channel, Options(maxPending: 3), TimeSpan.FromSeconds(2), CancellationToken.None);

        Assert.Equal(OperationStatus.Timeout, result.Status);
        Assert.Equal("ResponsePendingLimit", result.ErrorCode);
        Assert.Null(result.Value);
    }

    [Fact]
    public async Task Endless_pending_replies_stop_at_the_overall_wait_limit()
    {
        var frames = Enumerable.Range(1, 40).Select(i => (i * 50, Pending)).ToArray();
        var channel = new TimedChannel(frames);

        var result = await ExchangeAsync(
            channel,
            Options(TimeSpan.FromSeconds(2), maxWait: TimeSpan.FromMilliseconds(400)),
            TimeSpan.FromSeconds(2),
            CancellationToken.None);

        Assert.Equal(OperationStatus.Timeout, result.Status);
        Assert.Null(result.Value);
    }

    [Fact]
    public async Task Cancellation_during_the_extended_wait_is_reported()
    {
        var channel = new TimedChannel((50, Pending));
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));

        var result = await ExchangeAsync(
            channel, Options(TimeSpan.FromSeconds(5)), TimeSpan.FromSeconds(5), cts.Token);

        Assert.Equal(OperationStatus.Cancelled, result.Status);
        Assert.Null(result.Value);
    }

    [Fact]
    public async Task Final_negative_response_after_pending_is_returned_unchanged()
    {
        var channel = new TimedChannel((50, Pending), (400, [0x03, 0x7F, 0x22, 0x31]));

        var result = await ExchangeAsync(
            channel, Options(), TimeSpan.FromMilliseconds(200), CancellationToken.None);

        Assert.Equal("7F2231", Convert.ToHexString(result.Value!));
    }

    [Fact]
    public async Task Reply_without_pending_still_uses_the_plain_timeout()
    {
        var channel = new TimedChannel((600, Final));

        var result = await ExchangeAsync(
            channel, Options(), TimeSpan.FromMilliseconds(200), CancellationToken.None);

        Assert.Equal(OperationStatus.Timeout, result.Status);
        Assert.Null(result.Value);
    }

    /// <summary>After each request, delivers the scripted frames at the given offsets (milliseconds).</summary>
    private sealed class TimedChannel(params (int DelayMs, byte[] Data)[] script) : ICanChannel
    {
        private readonly Channel<CanFrame> _incoming = Channel.CreateUnbounded<CanFrame>();

        public Task SendAsync(CanFrame frame, CancellationToken ct)
        {
            _ = Task.Run(async () =>
            {
                var elapsed = 0;
                foreach (var (delayMs, data) in script)
                {
                    await Task.Delay(delayMs - elapsed);
                    elapsed = delayMs;
                    _incoming.Writer.TryWrite(new CanFrame(0x200, false, data));
                }
            });
            return Task.CompletedTask;
        }

        public async Task<CanFrame> ReceiveAsync(CancellationToken ct) => await _incoming.Reader.ReadAsync(ct);

        public Task DiscardReceivedAsync(CancellationToken ct) => Task.CompletedTask;
    }
}
