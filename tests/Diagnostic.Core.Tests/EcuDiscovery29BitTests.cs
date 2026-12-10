using System.Threading.Channels;
using Adapters.Mock;
using Contracts;
using Diagnostic.Protocols;

namespace Diagnostic.Core.Tests;

/// <summary>TEST DATA: OBD-II ECU discovery with 29-bit identifiers, simulated only.</summary>
public class EcuDiscovery29BitTests
{
    private static readonly CancellationToken None = CancellationToken.None;
    private static readonly TimeSpan Window = TimeSpan.FromMilliseconds(200);

    private static byte[]? Supported(byte[] request) =>
        request is [0x01, 0x00] ? [0x41, 0x00, 0x00, 0x00, 0x00, 0x00] : null;

    [Fact]
    public void Identifiers_follow_normal_fixed_addressing()
    {
        Assert.Equal(0x18DA10F1u, Obd2CanIds.ExtendedRequest(0x10));
        Assert.Equal(0x18DAF110u, Obd2CanIds.ExtendedResponse(0x10));
        Assert.True(Obd2CanIds.IsExtendedResponse(0x18DAF1FF));
        Assert.False(Obd2CanIds.IsExtendedResponse(0x18DA10F1));
    }

    [Fact]
    public async Task Service_discovers_a_29_bit_ecu_and_then_reads_the_vin()
    {
        var sedan = SimulatedVehicles.Sedan;
        var adapter = SimulatedCanAdapter.CreateObd2Extended(sedan);
        await using var manager = new VciConnectionManager(
            adapter, new DiagnosticOptions { EcuDiscoveryWindow = Window });
        var service = new DiagnosticService(manager);
        var session = await service.StartSessionAsync($"{sedan.AdapterId}-obd2-can29", null, None);
        Assert.NotNull(session.Data);

        var found = await service.DiscoverEcusAsync(session.Data.SessionId, None);
        var identity = await service.ReadVehicleIdentityAsync(session.Data.SessionId, None);

        Assert.Equal(OperationStatus.Success, found.Status);
        Assert.NotNull(found.Data);
        Assert.Equal(
            new DiscoveredEcu("can:18DAF110", "SIMULATED CAN ECU 18DAF110", "18DA10F1", "18DAF110", false),
            Assert.Single(found.Data));
        Assert.Equal(sedan.Vin, identity.Data?.Vin);
    }

    [Fact]
    public async Task Several_ecus_are_listed_and_unrelated_frames_are_ignored()
    {
        byte[] positive = [0x06, 0x41, 0x00, 0x00, 0x00, 0x00, 0x00, 0xCC];
        var channel = new ScriptedChannel(
            new CanFrame(0x18DAF118, true, positive),
            new CanFrame(0x18DAF210, true, positive), // answer to another tester
            new CanFrame(0x7E8, false, positive), // 11-bit traffic
            new CanFrame(0x18DAF110, true, positive));

        var found = await new Obd2CanEcuDiscovery(channel, extendedIds: true).DiscoverAsync(Window, None);

        Assert.Equal(OperationStatus.Success, found.Status);
        Assert.Equal(
            [
                new Obd2CanEcuAddress(0x18DA10F1, 0x18DAF110) { IsExtendedId = true },
                new Obd2CanEcuAddress(0x18DA18F1, 0x18DAF118) { IsExtendedId = true },
            ],
            found.Value);
        Assert.Equal(new CanFrame(0, false, []).Data, []);
        Assert.Equal(Obd2CanIds.ExtendedFunctionalRequest, channel.Sent?.Id);
        Assert.True(channel.Sent?.IsExtended);
    }

    [Theory]
    [InlineData(true, 0x7E0u, 0x7E8u)]
    [InlineData(false, 0x18DA10F1u, 0x18DAF110u)]
    public async Task The_other_identifier_size_gets_no_answer(bool extendedIds, uint request, uint response)
    {
        var ecu = new SimulatedCanEcu(request, response, Supported);

        var found = await new Obd2CanEcuDiscovery(ecu, extendedIds: extendedIds).DiscoverAsync(Window, None);

        Assert.Equal(OperationStatus.Timeout, found.Status);
        Assert.Null(found.Value);
    }

    /// <summary>Replies with fixed frames after the request is sent.</summary>
    private sealed class ScriptedChannel(params CanFrame[] replies) : ICanChannel
    {
        private readonly Channel<CanFrame> _incoming = Channel.CreateUnbounded<CanFrame>();

        public CanFrame? Sent { get; private set; }

        public Task SendAsync(CanFrame frame, CancellationToken ct)
        {
            Sent = frame;
            foreach (var reply in replies)
            {
                _incoming.Writer.TryWrite(reply);
            }

            return Task.CompletedTask;
        }

        public async Task<CanFrame> ReceiveAsync(CancellationToken ct) => await _incoming.Reader.ReadAsync(ct);

        public Task DiscardReceivedAsync(CancellationToken ct) => Task.CompletedTask;
    }
}
