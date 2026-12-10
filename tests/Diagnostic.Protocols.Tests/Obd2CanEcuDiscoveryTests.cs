using System.Threading.Channels;
using Contracts;

namespace Diagnostic.Protocols.Tests;

/// <summary>TEST DATA: runs against an in-memory bus with synthetic frames.</summary>
public class Obd2CanEcuDiscoveryTests
{
    private static readonly TimeSpan Window = TimeSpan.FromMilliseconds(300);
    private static readonly CancellationToken None = CancellationToken.None;

    private static CanFrame Frame(uint id, string hex, bool extended = false) =>
        new(id, extended, Convert.FromHexString(hex));

    private static CanFrame Positive(uint id) => Frame(id, "064100BE1FA813CC");

    private static string Describe(IReadOnlyList<Obd2CanEcuAddress>? found)
    {
        Assert.NotNull(found);
        return string.Join(',', found.Select(a => $"{a.RequestId:X3}>{a.ResponseId:X3}"));
    }

    [Fact]
    public async Task One_functional_support_request_is_sent()
    {
        var bus = new BusChannel(Positive(0x7E8));

        await new Obd2CanEcuDiscovery(bus).DiscoverAsync(Window, None);

        var sent = Assert.Single(bus.Sent);
        Assert.Equal(0x7DFu, sent.Id);
        Assert.False(sent.IsExtended);
        Assert.Equal("020100CCCCCCCCCC", Convert.ToHexString(sent.Data));
    }

    [Fact]
    public async Task Answering_ecus_are_listed_once_in_identifier_order()
    {
        var bus = new BusChannel(
            Positive(0x7EA),
            Positive(0x7E8),
            Positive(0x7E8),
            Positive(0x7E7),
            Positive(0x7F0),
            Frame(0x7E9, "064100BE1FA813CC", extended: true),
            Frame(0x7EB, "064120BE1FA813CC"),
            Frame(0x7EC, "0641"));

        var result = await new Obd2CanEcuDiscovery(bus).DiscoverAsync(Window, None);

        Assert.Equal(OperationStatus.Success, result.Status);
        Assert.Equal("7E0>7E8,7E2>7EA", Describe(result.Value));
    }

    [Fact]
    public async Task Frames_received_before_the_request_are_ignored()
    {
        var bus = new BusChannel(Positive(0x7E8));
        bus.Preload(Positive(0x7EB));

        var result = await new Obd2CanEcuDiscovery(bus).DiscoverAsync(Window, None);

        Assert.Equal("7E0>7E8", Describe(result.Value));
    }

    [Fact]
    public async Task Silent_bus_is_a_timeout_without_data()
    {
        var result = await new Obd2CanEcuDiscovery(new BusChannel()).DiscoverAsync(Window, None);

        Assert.Equal(OperationStatus.Timeout, result.Status);
        Assert.Equal("NoEcuResponse", result.ErrorCode);
        Assert.Null(result.Value);
    }

    [Fact]
    public async Task Only_rejections_are_not_a_success_and_keep_the_reply()
    {
        var bus = new BusChannel(Frame(0x7E8, "037F0111CCCCCCCC"));

        var result = await new Obd2CanEcuDiscovery(bus).DiscoverAsync(Window, None);

        Assert.Equal(OperationStatus.Unsupported, result.Status);
        Assert.Equal("NegativeResponse", result.ErrorCode);
        Assert.Equal("7E8: 7F 01 11", result.Message);
        Assert.Null(result.Value);
    }

    [Fact]
    public async Task Rejection_by_another_ecu_gives_partial_success()
    {
        var bus = new BusChannel(Positive(0x7E8), Frame(0x7E9, "037F0122CCCCCCCC"));

        var result = await new Obd2CanEcuDiscovery(bus).DiscoverAsync(Window, None);

        Assert.Equal(OperationStatus.PartialSuccess, result.Status);
        Assert.Equal("7E0>7E8", Describe(result.Value));
        Assert.Contains("7E9: 7F 01 22", result.Message);
    }

    [Fact]
    public async Task Positive_answer_after_response_pending_is_success()
    {
        var bus = new BusChannel(Frame(0x7E8, "037F0178CCCCCCCC"), Positive(0x7E8));

        var result = await new Obd2CanEcuDiscovery(bus).DiscoverAsync(Window, None);

        Assert.Equal(OperationStatus.Success, result.Status);
        Assert.Equal("7E0>7E8", Describe(result.Value));
    }

    [Fact]
    public async Task Cancelled_discovery_sends_nothing()
    {
        var bus = new BusChannel(Positive(0x7E8));

        var result = await new Obd2CanEcuDiscovery(bus).DiscoverAsync(Window, new CancellationToken(true));

        Assert.Equal(OperationStatus.Cancelled, result.Status);
        Assert.Empty(bus.Sent);
    }

    [Fact]
    public async Task Channel_failure_is_a_transport_error()
    {
        var bus = new BusChannel { SendFailure = new InvalidOperationException("test") };

        var result = await new Obd2CanEcuDiscovery(bus).DiscoverAsync(Window, None);

        Assert.Equal(OperationStatus.TransportError, result.Status);
        Assert.Equal("CanChannelError", result.ErrorCode);
    }

    [Fact]
    public async Task Empty_window_is_rejected()
    {
        var bus = new BusChannel();

        var result = await new Obd2CanEcuDiscovery(bus).DiscoverAsync(TimeSpan.Zero, None);

        Assert.Equal("InvalidRequest", result.ErrorCode);
        Assert.Empty(bus.Sent);
    }

    private sealed class BusChannel(params CanFrame[] replies) : ICanChannel
    {
        private readonly Channel<CanFrame> _incoming = Channel.CreateUnbounded<CanFrame>();

        public List<CanFrame> Sent { get; } = [];

        public Exception? SendFailure { get; init; }

        public void Preload(CanFrame frame) => _incoming.Writer.TryWrite(frame);

        public Task SendAsync(CanFrame frame, CancellationToken ct)
        {
            if (SendFailure is not null)
            {
                return Task.FromException(SendFailure);
            }

            Sent.Add(frame);
            foreach (var reply in replies)
            {
                _incoming.Writer.TryWrite(reply);
            }

            return Task.CompletedTask;
        }

        public async Task<CanFrame> ReceiveAsync(CancellationToken ct) => await _incoming.Reader.ReadAsync(ct);

        public Task DiscardReceivedAsync(CancellationToken ct)
        {
            while (_incoming.Reader.TryRead(out _))
            {
            }

            return Task.CompletedTask;
        }
    }
}
