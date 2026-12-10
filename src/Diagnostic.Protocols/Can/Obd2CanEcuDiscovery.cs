// CAN identifiers and padding byte: Wikipedia, "OBD-II PIDs" (CC BY-SA 4.0), consulted 2026-11-30.
// 11-bit identifiers only. Not tested on a real bus. See ../SOURCES.md.
using Contracts;

namespace Diagnostic.Protocols;

/// <summary>Standard 11-bit OBD-II identifiers.</summary>
public static class Obd2CanIds
{
    public const uint FunctionalRequest = 0x7DF;
    public const uint FirstResponse = 0x7E8;
    public const uint LastResponse = 0x7EF;

    /// <summary>A response identifier is the physical request identifier plus this value.</summary>
    public const uint ResponseOffset = 8;

    public const byte PaddingByte = 0xCC;
}

/// <summary>Identifiers of one ECU that answered the OBD-II functional request.</summary>
public sealed record Obd2CanEcuAddress(uint RequestId, uint ResponseId)
{
    /// <summary>Options for talking to this ECU alone through <see cref="IsoTpTransport"/>.</summary>
    public IsoTpOptions ToIsoTpOptions() =>
        new(RequestId, ResponseId, false) { PaddingByte = Obd2CanIds.PaddingByte };
}

/// <summary>
/// Finds the ECUs that answer the OBD-II functional request. It sends one read-only request
/// (service 01 PID 00) and listens for the whole window. Nothing else may read the channel meanwhile.
/// </summary>
public sealed class Obd2CanEcuDiscovery
{
    private const byte SupportPid = 0x00;
    private const int FrameLength = 8;

    private readonly ICanChannel _channel;
    private readonly TimeProvider _time;

    public Obd2CanEcuDiscovery(ICanChannel channel, TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(channel);
        _channel = channel;
        _time = timeProvider ?? TimeProvider.System;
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

    private static CanFrame Request()
    {
        var data = new byte[FrameLength];
        Array.Fill(data, Obd2CanIds.PaddingByte);
        data[0] = 0x02;
        data[1] = Obd2Service.CurrentData;
        data[2] = SupportPid;
        return new CanFrame(Obd2CanIds.FunctionalRequest, false, data);
    }

    private static void Collect(CanFrame frame, SortedSet<uint> answered, SortedDictionary<uint, byte[]> rejected)
    {
        if (frame.IsExtended || frame.Id is < Obd2CanIds.FirstResponse or > Obd2CanIds.LastResponse)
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

    private static ParseResult<IReadOnlyList<Obd2CanEcuAddress>> Complete(
        SortedSet<uint> answered, SortedDictionary<uint, byte[]> rejected)
    {
        // A positive answer replaces an earlier rejection, for example "response pending".
        foreach (var id in answered)
        {
            rejected.Remove(id);
        }

        var found = answered
            .Select(id => new Obd2CanEcuAddress(id - Obd2CanIds.ResponseOffset, id))
            .ToArray();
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
