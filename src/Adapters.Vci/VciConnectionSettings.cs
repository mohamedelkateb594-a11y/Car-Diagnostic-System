using Diagnostic.Protocols;

namespace Adapters.Vci;

/// <summary>
/// Bus settings that do not belong to one vendor. The bit rate is not here: a provider cannot change it for
/// every kind of device (SocketCAN, for example, takes it from the interface setup done by the system).
/// </summary>
public sealed record VciConnectionSettings
{
    /// <summary>True for 29-bit identifiers, false for 11-bit. There is no automatic detection yet.</summary>
    public bool ExtendedIds { get; init; }

    /// <summary>Request identifier of the generic ECU id obd2. Defaults to 7E0, or 18DA10F1 for 29-bit.</summary>
    public uint? RequestId { get; init; }

    /// <summary>Response identifier of the generic ECU id obd2. Defaults to 7E8, or 18DAF110 for 29-bit.</summary>
    public uint? ResponseId { get; init; }

    /// <summary>Pads short frames to 8 bytes with the OBD-II padding byte (see SOURCES.md).</summary>
    public bool PadFrames { get; init; } = true;

    public IsoTpOptions ToIsoTpOptions()
    {
        var request = RequestId ?? (ExtendedIds ? Obd2CanIds.ExtendedRequest(0x10) : 0x7E0u);
        var response = ResponseId ?? (ExtendedIds ? Obd2CanIds.ExtendedResponse(0x10) : 0x7E8u);
        return new IsoTpOptions(request, response, ExtendedIds)
        {
            PaddingByte = PadFrames ? (byte?)Obd2CanIds.PaddingByte : null,
        };
    }
}
