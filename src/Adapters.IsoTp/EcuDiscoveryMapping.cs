using System.Globalization;
using Contracts;
using Diagnostic.Protocols;

namespace Adapters.IsoTp;

/// <summary>Builds the shared discovery DTO from CAN identifiers (11 or 29 bit), and reads them back.</summary>
public static class EcuDiscoveryMapping
{
    private const string Prefix = "can:";

    /// <summary>
    /// The id and the display name come from the response identifier only. No meaning (such as engine
    /// or transmission) is guessed from the address.
    /// </summary>
    public static DiscoveredEcu FromCanAddress(uint requestId, uint responseId, bool simulated) =>
        new(
            $"{Prefix}{responseId:X3}",
            simulated ? $"SIMULATED CAN ECU {responseId:X3}" : $"CAN ECU {responseId:X3}",
            $"{requestId:X3}",
            $"{responseId:X3}",
            false);

    /// <summary>
    /// The physical identifiers of an ECU id made by <see cref="FromCanAddress"/>. Only the standard OBD-II
    /// ranges are accepted: 7E8 to 7EF (11 bit) or 18DAF1xx (29 bit).
    /// </summary>
    public static bool TryGetCanAddress(string? ecuId, bool extendedIds, out uint requestId, out uint responseId)
    {
        requestId = 0;
        responseId = 0;
        if (ecuId is null
            || !ecuId.StartsWith(Prefix, StringComparison.Ordinal)
            || !uint.TryParse(
                ecuId.AsSpan(Prefix.Length), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var id)
            || ecuId != $"{Prefix}{id:X3}")
        {
            return false;
        }

        if (extendedIds)
        {
            if (!Obd2CanIds.IsExtendedResponse(id))
            {
                return false;
            }

            requestId = Obd2CanIds.ExtendedRequest((byte)(id & 0xFF));
        }
        else
        {
            if (id is < Obd2CanIds.FirstResponse or > Obd2CanIds.LastResponse)
            {
                return false;
            }

            requestId = id - Obd2CanIds.ResponseOffset;
        }

        responseId = id;
        return true;
    }
}
