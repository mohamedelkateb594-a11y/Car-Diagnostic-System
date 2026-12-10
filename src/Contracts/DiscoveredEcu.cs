namespace Contracts;

/// <summary>An ECU that answered ECU discovery.</summary>
/// <param name="EcuId">Identifies the ECU in the discovery list, for example can:7E8.</param>
/// <param name="DisplayName">Text for display. It says SIMULATED for a simulated ECU.</param>
/// <param name="RequestAddress">The address that the tester sends to, as hex text, for example 7E0.</param>
/// <param name="ResponseAddress">The address that the ECU answers from, as hex text, for example 7E8.</param>
/// <param name="IsReadable">
/// True only when the other methods of <see cref="IDiagnosticService"/> accept <paramref name="EcuId"/>.
/// They currently accept only the generic ECU id obd2, so this is false for every discovered ECU.
/// </param>
public sealed record DiscoveredEcu(
    string EcuId,
    string DisplayName,
    string RequestAddress,
    string ResponseAddress,
    bool IsReadable);
