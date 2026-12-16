using System.Threading.Channels;
using Adapters.Vci;
using Contracts;
using Diagnostic.Protocols;

namespace Adapters.Vci.Tests;

/// <summary>TEST DATA: simulated ECU behaviours (single-frame OBD-II answers). Not verified ECU behaviour.</summary>
internal static class TestEcus
{
    // RPM only (PID 0C), raw 1A F8 = 1726, one stored code P0133.
    public static byte[]? Engine(byte[] request) => request switch
    {
        [0x01, 0x00] => [0x41, 0x00, 0x00, 0x10, 0x00, 0x00],
        [0x01, 0x0C] => [0x41, 0x0C, 0x1A, 0xF8],
        [0x03] => [0x43, 0x01, 0x01, 0x33],
        [0x07] => [0x47, 0x00],
        _ => null,
    };

    public static byte[]? Rejecting(byte[] request) => [0x7F, request[0], 0x11];

    public static byte[]? Silent(byte[] request) => null;

    /// <summary>Request payload of a single-frame CAN message, or null when the frame is not one.</summary>
    public static byte[]? SingleFramePayload(CanFrame frame)
    {
        if (frame.Data.Length < 1 || (frame.Data[0] >> 4) != 0)
        {
            return null;
        }

        var length = frame.Data[0] & 0x0F;
        return length is 0 or > 7 || frame.Data.Length < length + 1 ? null : frame.Data[1..(length + 1)];
    }

    public static CanFrame Reply(uint id, byte[] payload) =>
        new(id, false, [(byte)payload.Length, .. payload]);
}

/// <summary>An in-memory 11-bit CAN bus with simulated ECUs; every ECU answers the functional request.</summary>
internal sealed class FakeBus((uint ResponseId, Func<byte[], byte[]?> Respond)[] ecus) : ICanChannel
{
    private readonly Channel<CanFrame> _incoming = Channel.CreateUnbounded<CanFrame>();

    public Task SendAsync(CanFrame frame, CancellationToken ct)
    {
        if (TestEcus.SingleFramePayload(frame) is not { } request)
        {
            return Task.CompletedTask;
        }

        foreach (var (responseId, respond) in ecus)
        {
            if (frame.Id == Obd2CanIds.FunctionalRequest)
            {
                _incoming.Writer.TryWrite(TestEcus.Reply(responseId, [0x41, 0x00, 0x00, 0x00, 0x00, 0x00]));
            }
            else if (frame.Id == responseId - Obd2CanIds.ResponseOffset && respond(request) is { } response)
            {
                _incoming.Writer.TryWrite(TestEcus.Reply(responseId, response));
            }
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
