namespace Diagnostic.Protocols;

/// <summary>One classical CAN frame (up to 8 data bytes).</summary>
public sealed record CanFrame(uint Id, bool IsExtended, byte[] Data);

/// <summary>
/// Temporary, replaceable frame-level abstraction. It is not part of the shared contracts; a hardware
/// adapter can implement it, or it can be replaced once a frame-level contract is approved.
/// </summary>
public interface ICanChannel
{
    Task SendAsync(CanFrame frame, CancellationToken ct);

    /// <summary>
    /// Waits for the next frame. It must end soon after <paramref name="ct"/> is cancelled, and a
    /// cancelled call must not take a frame that arrives later.
    /// </summary>
    Task<CanFrame> ReceiveAsync(CancellationToken ct);

    /// <summary>
    /// Discards every frame received before this call (for example by clearing the driver's receive
    /// buffer). It must return without waiting for new frames.
    /// </summary>
    Task DiscardReceivedAsync(CancellationToken ct);
}
