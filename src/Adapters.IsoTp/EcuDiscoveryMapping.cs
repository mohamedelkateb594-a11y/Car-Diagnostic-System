using Contracts;

namespace Adapters.IsoTp;

/// <summary>Builds the shared discovery DTO from 11-bit CAN identifiers.</summary>
public static class EcuDiscoveryMapping
{
    /// <summary>
    /// The id and the display name come from the response identifier only. No meaning (such as engine
    /// or transmission) is guessed from the address.
    /// </summary>
    public static DiscoveredEcu FromCanAddress(uint requestId, uint responseId, bool simulated) =>
        new(
            $"can:{responseId:X3}",
            simulated ? $"SIMULATED CAN ECU {responseId:X3}" : $"CAN ECU {responseId:X3}",
            $"{requestId:X3}",
            $"{responseId:X3}",
            false);
}
