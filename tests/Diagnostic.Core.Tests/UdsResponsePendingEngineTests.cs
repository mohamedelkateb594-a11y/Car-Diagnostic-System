using System.Threading.Channels;
using Adapters.IsoTp;
using Contracts;
using Diagnostic.Protocols;

namespace Diagnostic.Core.Tests;

/// <summary>
/// TEST DATA: a CAN ECU that answers NRC 0x78 first, through the whole engine (UdsReader, connection
/// manager guard, ISO-TP adapter). Timing values are not P2/P2* values of any ECU.
/// </summary>
public class UdsResponsePendingEngineTests
{
    private static readonly CancellationToken None = CancellationToken.None;
    private static readonly byte[] Pending = [0x03, 0x7F, 0x22, 0x78];
    private static readonly byte[] Final = [0x06, 0x62, 0x12, 0x34, 0x53, 0x49, 0x4D];

    private static async Task<VciConnectionManager> ConnectAsync(
        DiagnosticOptions options, IsoTpOptions isoTp, params (int DelayMs, byte[] Data)[] script)
    {
        var channel = new TimedChannel(script);
        var info = new AdapterInfo(
            "pending-test", "SIMULATED pending test", "Simulated", "MockVCI", "sim-1.0", ["SIMULATED-UDS"]);
        var adapter = new IsoTpVciAdapter(info, () => channel, isoTp, isSimulated: true);
        var manager = new VciConnectionManager(adapter, options);
        var connected = await manager.ConnectAsync("pending-test", None);
        Assert.Equal(OperationStatus.Success, connected.Status);
        return manager;
    }

    private static IsoTpOptions Iso(TimeSpan pendingTimeout) =>
        new(0x100, 0x200, false)
        {
            PendingResponseTimeout = pendingTimeout,
            MaxPendingWait = TimeSpan.FromSeconds(5),
        };

    [Fact]
    public async Task Read_succeeds_when_the_final_reply_follows_pending_replies_after_the_request_timeout()
    {
        var options = new DiagnosticOptions { RequestTimeout = TimeSpan.FromMilliseconds(300) };
        await using var manager = await ConnectAsync(
            options, Iso(TimeSpan.FromSeconds(2)), (100, Pending), (400, Pending), (800, Final));

        var result = await new UdsReader(manager).ReadDataByIdentifierAsync(0x1234, None);

        Assert.Equal(OperationStatus.Success, result.Status);
        Assert.True(result.IsSimulated);
        Assert.Equal(new byte[] { 0x53, 0x49, 0x4D }, result.Data);
    }

    [Fact]
    public async Task Read_times_out_when_the_ecu_stays_pending_and_then_silent()
    {
        var options = new DiagnosticOptions { RequestTimeout = TimeSpan.FromMilliseconds(200) };
        await using var manager = await ConnectAsync(options, Iso(TimeSpan.FromMilliseconds(300)), (50, Pending));

        var result = await new UdsReader(manager).ReadDataByIdentifierAsync(0x1234, None);

        Assert.Equal(OperationStatus.Timeout, result.Status);
        Assert.Null(result.Data);
    }

    [Fact]
    public async Task Cancelling_while_pending_gives_cancelled()
    {
        var options = new DiagnosticOptions { RequestTimeout = TimeSpan.FromSeconds(5) };
        await using var manager = await ConnectAsync(options, Iso(TimeSpan.FromSeconds(5)), (50, Pending));
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));

        var result = await new UdsReader(manager).ReadDataByIdentifierAsync(0x1234, cts.Token);

        Assert.Equal(OperationStatus.Cancelled, result.Status);
        Assert.Null(result.Data);
    }

    private sealed class TimedChannel((int DelayMs, byte[] Data)[] script) : ICanChannel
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
