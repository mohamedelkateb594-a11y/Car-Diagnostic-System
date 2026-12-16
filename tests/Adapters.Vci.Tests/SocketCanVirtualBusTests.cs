using System.Diagnostics;
using Adapters.Vci.SocketCan;
using Contracts;
using Diagnostic.Core;
using Diagnostic.Protocols;

namespace Adapters.Vci.Tests;

/// <summary>
/// Real Linux kernel sockets on a virtual CAN interface (vcan). They need an interface named by the
/// environment variable CDS_VCAN. When it is missing they do nothing, unless CDS_REQUIRE_VCAN=1 (set by CI), in
/// which case a missing interface fails the test. A virtual interface is a software loopback: this is not a
/// test of any physical device.
/// </summary>
public class SocketCanVirtualBusTests
{
    private static readonly CancellationToken None = CancellationToken.None;

    private static readonly DiagnosticOptions Options = new()
    {
        EcuDiscoveryWindow = TimeSpan.FromMilliseconds(300),
        RequestTimeout = TimeSpan.FromMilliseconds(500),
    };

    private static string? Vcan()
    {
        var name = Environment.GetEnvironmentVariable("CDS_VCAN");
        if (string.IsNullOrWhiteSpace(name))
        {
            if (Environment.GetEnvironmentVariable("CDS_REQUIRE_VCAN") == "1")
            {
                Assert.Fail("CDS_REQUIRE_VCAN=1, but CDS_VCAN is not set: the virtual CAN interface is missing.");
            }

            return null;
        }

        return name;
    }

    private static CancellationToken Within(int seconds) => new CancellationTokenSource(TimeSpan.FromSeconds(seconds)).Token;

    [Fact]
    public async Task The_provider_finds_the_virtual_interface_as_a_simulated_device()
    {
        if (Vcan() is not { } name)
        {
            return;
        }

        var devices = await new SocketCanProvider().DiscoverAsync(None);

        var device = Assert.Single(devices, d => d.DeviceId == name);
        Assert.Equal(VciVerificationLevel.Simulated, device.Verification);
        Assert.Equal($"socketcan:{name}", device.AdapterId);
        Assert.Contains("SIMULATED", device.ToAdapterInfo().DisplayName);
    }

    [Fact]
    public async Task Frames_travel_between_two_sockets_with_their_identifier_size_and_data()
    {
        if (Vcan() is not { } name)
        {
            return;
        }

        using var sender = SocketCanChannel.Open(name);
        using var receiver = SocketCanChannel.Open(name);

        await sender.SendAsync(new CanFrame(0x123, false, [1, 2, 3]), None);
        var standard = await receiver.ReceiveAsync(Within(2));
        await sender.SendAsync(new CanFrame(0x18DAF110, true, [9, 8, 7, 6, 5, 4, 3, 2]), None);
        var extended = await receiver.ReceiveAsync(Within(2));

        Assert.Equal((0x123u, false), (standard.Id, standard.IsExtended));
        Assert.Equal(new byte[] { 1, 2, 3 }, standard.Data);
        Assert.Equal((0x18DAF110u, true), (extended.Id, extended.IsExtended));
        Assert.Equal(new byte[] { 9, 8, 7, 6, 5, 4, 3, 2 }, extended.Data);
    }

    [Fact]
    public async Task A_socket_does_not_receive_its_own_frames()
    {
        if (Vcan() is not { } name)
        {
            return;
        }

        using var channel = SocketCanChannel.Open(name);
        await channel.SendAsync(new CanFrame(0x321, false, [1]), None);

        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => channel.ReceiveAsync(cts.Token));
    }

    [Fact]
    public async Task Discard_removes_frames_received_earlier()
    {
        if (Vcan() is not { } name)
        {
            return;
        }

        using var sender = SocketCanChannel.Open(name);
        using var receiver = SocketCanChannel.Open(name);
        await sender.SendAsync(new CanFrame(0x100, false, [1]), None);
        await sender.SendAsync(new CanFrame(0x101, false, [2]), None);
        Assert.Equal(0x100u, (await receiver.ReceiveAsync(Within(2))).Id);
        await Task.Delay(100);

        await receiver.DiscardReceivedAsync(None);
        await sender.SendAsync(new CanFrame(0x102, false, [3]), None);

        Assert.Equal(0x102u, (await receiver.ReceiveAsync(Within(2))).Id);
    }

    [Fact]
    public async Task A_cancelled_receive_ends_quickly_and_takes_no_later_frame()
    {
        if (Vcan() is not { } name)
        {
            return;
        }

        using var sender = SocketCanChannel.Open(name);
        using var receiver = SocketCanChannel.Open(name);
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));
        var watch = Stopwatch.StartNew();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => receiver.ReceiveAsync(cts.Token));

        Assert.True(watch.Elapsed < TimeSpan.FromMilliseconds(400), $"took {watch.Elapsed}");
        await sender.SendAsync(new CanFrame(0x200, false, [5]), None);
        Assert.Equal(0x200u, (await receiver.ReceiveAsync(Within(2))).Id);
    }

    [Fact]
    public void An_unknown_interface_fails_with_a_system_error_and_a_bad_name_is_refused()
    {
        if (Vcan() is null)
        {
            return;
        }

        var missing = Assert.Throws<IOException>(() => SocketCanChannel.Open("nocan99"));
        Assert.Contains("system error", missing.Message);
        Assert.Throws<ArgumentException>(() => SocketCanChannel.Open("bad name/../x"));
        Assert.Throws<ArgumentException>(() => SocketCanChannel.Open(new string('a', 16)));
    }

    [Fact]
    public async Task The_core_discovers_scans_and_reads_several_simulated_ecus_over_real_sockets()
    {
        if (Vcan() is not { } name)
        {
            return;
        }

        await using var responder = new EcuResponder(
            name, (0x7E8, TestEcus.Engine), (0x7E9, TestEcus.Rejecting), (0x7EA, TestEcus.Silent));
        await using var router = VciProviders.CreateDefaultRouter();
        await using var manager = new VciConnectionManager(router, Options);
        var service = new DiagnosticService(manager);

        var session = await service.StartSessionAsync($"socketcan:{name}", null, None);
        Assert.Equal(OperationStatus.Success, session.Status);
        Assert.True(session.IsSimulated);
        var id = session.Data!.SessionId;
        var found = await service.DiscoverEcusAsync(id, None);
        var scan = await service.FullScanAsync(id, None);
        var live = await service.ReadLiveDataAsync(id, "can:7E8", [], None);
        var rejected = await service.ReadLiveDataAsync(id, "can:7E9", [], None);

        Assert.Equal(OperationStatus.Success, found.Status);
        Assert.Equal(new[] { "can:7E8", "can:7E9", "can:7EA" }, found.Data!.Select(e => e.EcuId).Order());
        Assert.Equal(OperationStatus.PartialSuccess, scan.Status);
        var byId = scan.Data!.ToDictionary(e => e.EcuId);
        Assert.Equal(EcuScanStatus.Responded, byId["can:7E8"].Status);
        Assert.Equal("P0133", Assert.Single(byId["can:7E8"].Dtcs).Code);
        Assert.Equal(EcuScanStatus.Unsupported, byId["can:7E9"].Status);
        Assert.Equal(EcuScanStatus.NoResponse, byId["can:7EA"].Status);
        Assert.Equal(OperationStatus.Success, live.Status);
        Assert.Equal(1726, Assert.Single(live.Data!).Value);
        Assert.Equal(OperationStatus.Unsupported, rejected.Status);
        Assert.Null(rejected.Data);
    }

    [Fact]
    public async Task Disconnect_releases_the_socket_and_the_device_can_be_connected_again()
    {
        if (Vcan() is not { } name)
        {
            return;
        }

        await using var responder = new EcuResponder(name, (0x7E8, TestEcus.Engine));
        await using var router = VciProviders.CreateDefaultRouter();
        await using var manager = new VciConnectionManager(router, Options);
        var service = new DiagnosticService(manager);
        var first = await service.StartSessionAsync($"socketcan:{name}", null, None);
        Assert.Equal(OperationStatus.Success, first.Status);

        var ended = await service.EndSessionAsync(first.Data!.SessionId, None);
        var second = await service.StartSessionAsync($"socketcan:{name}", null, None);
        var dtcs = await service.ReadDtcsAsync(second.Data!.SessionId, "can:7E8", None);

        Assert.Equal(OperationStatus.Success, ended.Status);
        Assert.Equal(OperationStatus.Success, second.Status);
        Assert.Equal("P0133", Assert.Single(dtcs.Data!).Code);
    }

    /// <summary>Simulated ECUs on the same virtual interface, answering from their own socket.</summary>
    private sealed class EcuResponder : IAsyncDisposable
    {
        private readonly SocketCanChannel _channel;
        private readonly CancellationTokenSource _stop = new();
        private readonly Task _loop;
        private readonly (uint ResponseId, Func<byte[], byte[]?> Respond)[] _ecus;

        public EcuResponder(string interfaceName, params (uint ResponseId, Func<byte[], byte[]?> Respond)[] ecus)
        {
            _ecus = ecus;
            _channel = SocketCanChannel.Open(interfaceName);
            _loop = Task.Run(RunAsync);
        }

        public async ValueTask DisposeAsync()
        {
            await _stop.CancelAsync();
            await _loop;
            _channel.Dispose();
            _stop.Dispose();
        }

        private async Task RunAsync()
        {
            try
            {
                while (true)
                {
                    var frame = await _channel.ReceiveAsync(_stop.Token);
                    if (frame.IsExtended || TestEcus.SingleFramePayload(frame) is not { } request)
                    {
                        continue;
                    }

                    foreach (var (responseId, respond) in _ecus)
                    {
                        if (frame.Id == Obd2CanIds.FunctionalRequest)
                        {
                            await _channel.SendAsync(
                                TestEcus.Reply(responseId, [0x41, 0x00, 0x00, 0x00, 0x00, 0x00]), None);
                        }
                        else if (frame.Id == responseId - Obd2CanIds.ResponseOffset && respond(request) is { } response)
                        {
                            await _channel.SendAsync(TestEcus.Reply(responseId, response), None);
                        }
                    }
                }
            }
            catch (OperationCanceledException)
            {
                // Stopped.
            }
        }
    }
}
