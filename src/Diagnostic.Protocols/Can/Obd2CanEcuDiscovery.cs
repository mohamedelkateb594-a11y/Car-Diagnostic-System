// 11-bit CAN identifiers and padding byte: Wikipedia, "OBD-II PIDs" (CC BY-SA 4.0), consulted 2026-11-30.
// 29-bit CAN identifiers: ISO 15765-4:2005, 6.3.2.3 (facts only), consulted 2026-12-11.
// Not tested on a real bus. See ../SOURCES.md.
using Contracts;

namespace Diagnostic.Protocols;

/// <summary>Standard OBD-II CAN identifiers.</summary>
public static class Obd2CanIds
{
    public const uint FunctionalRequest = 0x7DF;
    public const uint FirstResponse = 0x7E8;
    public const uint LastResponse = 0x7EF;

    /// <summary>An 11-bit response identifier is the physical request identifier plus this value.</summary>
    public const uint ResponseOffset = 8;

    /// <summary>29-bit functional request: target 33, tester F1.</summary>
    public const uint ExtendedFunctionalRequest = 0x18DB33F1;

    public const byte PaddingByte = 0xCC;

    private const uint ExtendedRequestBase = 0x18DA00F1;
    private const uint ExtendedResponseBase = 0x18DAF100;

    /// <summary>29-bit physical request identifier (18 DA xx F1) for the ECU address.</summary>
    public static uint ExtendedRequest(byte ecuAddress) => ExtendedRequestBase | ((uint)ecuAddress << 8);

    /// <summary>29-bit physical response identifier (18 DA F1 xx) for the ECU address.</summary>
    public static uint ExtendedResponse(byte ecuAddress) => ExtendedResponseBase | ecuAddress;

    /// <summary>True for 18 DA F1 xx: an ECU answering the tester.</summary>
    public static bool IsExtendedResponse(uint id) => (id & 0xFFFFFF00) == ExtendedResponseBase;
}

/// <summary>Identifiers of one ECU that answered the OBD-II functional request.</summary>
public sealed record Obd2CanEcuAddress(uint RequestId, uint ResponseId)
{
    /// <summary>True for 29-bit identifiers.</summary>
    public bool IsExtendedId { get; init; }

    /// <summary>Options for talking to this ECU alone through <see cref="IsoTpTransport"/>.</summary>
    public IsoTpOptions ToIsoTpOptions() =>
        new(RequestId, ResponseId, IsExtendedId) { PaddingByte = Obd2CanIds.PaddingByte };
}

/// <summary>
/// Finds the ECUs that answer the OBD-II functional request. It sends one read-only request
/// (service 01 PID 00) and listens for the whole window. Nothing else may read the channel meanwhile.
/// One instance uses one identifier size; a vehicle uses either 11-bit or 29-bit identifiers.
/// </summary>
public sealed class Obd2CanEcuDiscovery
{
    private const byte SupportPid = 0x00;
    private const int FrameLength = 8;

    private readonly ICanChannel _channel;
    private readonly TimeProvider _time;
    private readonly bool _extendedIds;

    public Obd2CanEcuDiscovery(ICanChannel channel, TimeProvider? timeProvider = null, bool extendedIds = false)
    {
        ArgumentNullException.ThrowIfNull(channel);
        _channel = channel;
        _time = timeProvider ?? TimeProvider.System;
        _extendedIds = extendedIds;
    }

    /// <summary>
    /// Success means that every ECU that replied answered positively. It does not prove that no other
    /// ECU exists. PartialSuccess means that at least one other ECU only rejected the request; see
    /// Message. No reply at all is a Timeout. A channel that is retired (see <see cref="CanChannelHealth"/>)
    /// is not used: nothing is sent and the result is a TransportError with the code CanChannelRetired.
    /// </summary>
    public async Task<ParseResult<IReadOnlyList<Obd2CanEcuAddress>>> DiscoverAsync(
        TimeSpan listenWindow, CancellationToken ct)
    {
        if (listenWindow <= TimeSpan.Zero)
        {
            return Fail(OperationStatus.Failed, "InvalidRequest", "The listen window must be positive.");
        }

        if (CanChannelHealth.IsRetired(_channel))
        {
            return Fail(OperationStatus.TransportError, "CanChannelRetired", CanChannelHealth.RetiredMessage);
        }

        var answered = new SortedSet<uint>();
        var rejected = new SortedDictionary<uint, byte[]>();
        var listening = false;
        using var window = new CancellationTokenSource(listenWindow, _time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, window.Token);
        try
        {
            linked.Token.ThrowIfCancellationRequested();

            // A late reply to an earlier request must not count as an answer to this one.
            await _channel.DiscardReceivedAsync(linked.Token).WaitAsync(linked.Token).ConfigureAwait(false);
            await _channel.SendAsync(Request(), linked.Token).WaitAsync(linked.Token).ConfigureAwait(false);
            listening = true;
            while (true)
            {
                // A busy bus must not keep the loop alive after the window closes.
                linked.Token.ThrowIfCancellationRequested();
                var frame = await CanChannelRead.NextAsync(_channel, linked.Token).ConfigureAwait(false);
                Collect(frame, answered, rejected);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return Fail(OperationStatus.Cancelled, "Cancelled", "The discovery was cancelled.");
        }
        catch (OperationCanceledException) when (window.IsCancellationRequested)
        {
            return listening
                ? Complete(answered, rejected)
                : Fail(OperationStatus.Timeout, "CanSendTimeout", "The request was not sent within the window.");
        }
        catch (Exception ex)
        {
            return Fail(OperationStatus.TransportError, "CanChannelError", $"{ex.GetType().Name}: {ex.Message}");
        }
    }

    private CanFrame Request()
    {
        var data = new byte[FrameLength];
        Array.Fill(data, Obd2CanIds.PaddingByte);
        data[0] = 0x02;
        data[1] = Obd2Service.CurrentData;
        data[2] = SupportPid;
        var id = _extendedIds ? Obd2CanIds.ExtendedFunctionalRequest : Obd2CanIds.FunctionalRequest;
        return new CanFrame(id, _extendedIds, data);
    }

    private bool IsResponse(CanFrame frame) =>
        frame.IsExtended == _extendedIds
        && (_extendedIds
            ? Obd2CanIds.IsExtendedResponse(frame.Id)
            : frame.Id is >= Obd2CanIds.FirstResponse and <= Obd2CanIds.LastResponse);

    private void Collect(CanFrame frame, SortedSet<uint> answered, SortedDictionary<uint, byte[]> rejected)
    {
        if (!IsResponse(frame))
        {
            return;
        }

        switch (frame.Data)
        {
            // Single frame of 6 bytes: positive response to service 01 PID 00.
            case [0x06, 0x41, SupportPid, _, _, _, _, ..]:
                answered.Add(frame.Id);
                break;
            case [0x03, 0x7F, Obd2Service.CurrentData, var code, ..]:
                rejected[frame.Id] = [0x7F, Obd2Service.CurrentData, code];
                break;
        }
    }

    private Obd2CanEcuAddress ToAddress(uint responseId) =>
        _extendedIds
            ? new(Obd2CanIds.ExtendedRequest((byte)(responseId & 0xFF)), responseId) { IsExtendedId = true }
            : new(responseId - Obd2CanIds.ResponseOffset, responseId);

    private ParseResult<IReadOnlyList<Obd2CanEcuAddress>> Complete(
        SortedSet<uint> answered, SortedDictionary<uint, byte[]> rejected)
    {
        // A positive answer replaces an earlier rejection, for example "response pending".
        foreach (var id in answered)
        {
            rejected.Remove(id);
        }

        var found = answered.Select(ToAddress).ToArray();
        var replies = string.Join("; ", rejected.Select(r => $"{r.Key:X3}: {ServiceResponse.Hex(r.Value)}"));

        if (rejected.Count == 0)
        {
            return found.Length > 0
                ? ParseResult<IReadOnlyList<Obd2CanEcuAddress>>.Ok(found)
                : Fail(OperationStatus.Timeout, "NoEcuResponse", "No ECU answered within the window.");
        }

        if (found.Length > 0)
        {
            return new(
                OperationStatus.PartialSuccess,
                found,
                $"Rejected by {replies}",
                ServiceResponse.NegativeResponseErrorCode);
        }

        // The first rejection decides the status; every reply is kept in the message.
        var first = ServiceResponse.CheckPositive<IReadOnlyList<Obd2CanEcuAddress>>(
            rejected.Values.First(), Obd2Service.CurrentData)!;
        return first with { Message = replies };
    }

    private static ParseResult<IReadOnlyList<Obd2CanEcuAddress>> Fail(
        OperationStatus status, string errorCode, string message) =>
        ParseResult<IReadOnlyList<Obd2CanEcuAddress>>.Fail(status, errorCode, message);
}
