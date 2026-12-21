namespace Diagnostic.Core;

public sealed record DiagnosticOptions
{
    /// <summary>Timeout passed to the adapter for one request.</summary>
    public TimeSpan RequestTimeout { get; init; } = TimeSpan.FromSeconds(2);

    public TimeSpan ConnectionTimeout { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>Extra time before the Core gives up on an adapter that ignores its own timeout.</summary>
    public TimeSpan AdapterGracePeriod { get; init; } = TimeSpan.FromMilliseconds(250);

    /// <summary>
    /// Extra time the Core allows for an ECU that answers response-pending (NRC 0x78) before its final reply.
    /// Must cover the adapter's pending-response wait; this default matches the current ISO-TP limit.
    /// </summary>
    public TimeSpan ResponsePendingWait { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// How long ECU discovery listens for answers. Temporary decision: ECUs answer an OBD-II request well
    /// inside this time; confirm with real hardware.
    /// </summary>
    public TimeSpan EcuDiscoveryWindow { get; init; } = TimeSpan.FromMilliseconds(500);
}
