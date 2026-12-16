using Adapters.Mock;
using Adapters.Vci;
using Contracts;
using Diagnostic.Protocols;

namespace Diagnostic.Core.Tests;

/// <summary>TEST DATA: simulated ECUs behind channels that a provider lists.</summary>
public class AutoCanVciAdapterTests
{
    private static readonly CancellationToken None = CancellationToken.None;
    private static readonly TimeSpan Window = TimeSpan.FromMilliseconds(150);

    private static byte[]? Engine(byte[] request) => request switch
    {
        [0x01, 0x00] => [0x41, 0x00, 0x00, 0x00, 0x00, 0x00],
        [0x03] => [0x43, 0x01, 0x01, 0x33],
        [0x07] => [0x47, 0x00],
        _ => null,
    };

    private static byte[]? Silent(byte[] request) => null;

    [Theory]
    [InlineData(0x7E0u, 0x7E8u, "can:7E8")]
    [InlineData(0x18DA10F1u, 0x18DAF110u, "can:18DAF110")]
    public async Task The_identifier_size_is_detected_and_the_ecu_is_scanned(uint request, uint response, string ecuId)
    {
        var provider = new FakeProvider(() => new SimulatedCanEcu(request, response, Engine));
        await using var manager = new VciConnectionManager(
            new AutoCanVciAdapter([provider], Window),
            new DiagnosticOptions { EcuDiscoveryWindow = Window });
        var service = new DiagnosticService(manager);

        var session = await service.StartSessionAsync("test:1", null, None);
        Assert.NotNull(session.Data);
        var scan = await service.FullScanAsync(session.Data.SessionId, None);

        Assert.True(session.Data.IsSimulated);
        Assert.Equal(OperationStatus.Success, scan.Status);
        Assert.NotNull(scan.Data);
        var ecu = Assert.Single(scan.Data);
        Assert.Equal(ecuId, ecu.EcuId);
        Assert.Equal("P0133", Assert.Single(ecu.Dtcs).Code);
    }

    [Fact]
    public async Task A_vehicle_that_does_not_answer_is_reported_and_leaves_nothing_open()
    {
        var provider = new FakeProvider(() => new SimulatedCanEcu(0x7E0, 0x7E8, Silent));
        var adapter = new AutoCanVciAdapter([provider], Window);

        var result = await adapter.ConnectAsync("test:1", None);

        Assert.Equal(OperationStatus.Timeout, result.Status);
        Assert.Equal("NoEcuResponse", result.ErrorCode);
        Assert.False(adapter.IsConnected);
    }

    [Fact]
    public async Task An_unknown_channel_and_a_failing_open_are_reported()
    {
        var broken = new FakeProvider(() => throw new IOException("no such device"));
        var adapter = new AutoCanVciAdapter([broken], Window);

        var unknown = await adapter.ConnectAsync("nothing", None);
        var failed = await adapter.ConnectAsync("test:1", None);

        Assert.Equal("AdapterNotFound", unknown.ErrorCode);
        Assert.Equal(OperationStatus.TransportError, failed.Status);
        Assert.Equal("ChannelOpenFailed", failed.ErrorCode);
    }

    [Fact]
    public async Task Discovery_lists_every_provider_and_skips_one_that_fails()
    {
        var adapter = new AutoCanVciAdapter(
            [new ThrowingProvider(), new FakeProvider(() => new SimulatedCanEcu(0x7E0, 0x7E8, Engine))], Window);

        var found = await adapter.DiscoverAsync(None);

        Assert.Equal("test:1", Assert.Single(found).AdapterId);
    }

    [Fact]
    public async Task The_connection_ends_when_the_channel_reports_that_the_link_is_gone()
    {
        LinkChannel? channel = null;
        var provider = new FakeProvider(() => channel = new LinkChannel(new SimulatedCanEcu(0x7E0, 0x7E8, Engine)));
        var adapter = new AutoCanVciAdapter([provider], Window);
        Assert.Equal(OperationStatus.Success, (await adapter.ConnectAsync("test:1", None)).Status);
        Assert.True(adapter.IsConnected);

        channel!.IsLinkUp = false;

        Assert.False(adapter.IsConnected);
    }

    private sealed class FakeProvider(Func<ICanChannel> open) : ICanChannelSourceProvider
    {
        public string Name => "Test";

        public IReadOnlyList<CanChannelSource> Enumerate() =>
            [new CanChannelSource("test:1", "SIMULATED test channel", open, true)];
    }

    private sealed class ThrowingProvider : ICanChannelSourceProvider
    {
        public string Name => "Broken";

        public IReadOnlyList<CanChannelSource> Enumerate() => throw new IOException("driver missing");
    }

    private sealed class LinkChannel(ICanChannel inner) : ICanChannel, ICanChannelLinkState
    {
        public bool IsLinkUp { get; set; } = true;

        public Task SendAsync(CanFrame frame, CancellationToken ct) => inner.SendAsync(frame, ct);

        public Task<CanFrame> ReceiveAsync(CancellationToken ct) => inner.ReceiveAsync(ct);

        public Task DiscardReceivedAsync(CancellationToken ct) => inner.DiscardReceivedAsync(ct);
    }
}
