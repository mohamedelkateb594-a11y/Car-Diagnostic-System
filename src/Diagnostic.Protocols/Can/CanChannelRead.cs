namespace Diagnostic.Protocols;

internal static class CanChannelRead
{
    // Temporary decision: how long a cancelled read may take to end before it is abandoned.
    private static readonly TimeSpan CancelGrace = TimeSpan.FromMilliseconds(500);

    /// <summary>
    /// Receives one frame. After a cancellation it returns only when the channel has ended its read,
    /// because a read that is still pending would take the next frame, for example the first frame of
    /// the next reply.
    /// </summary>
    public static async Task<CanFrame> NextAsync(ICanChannel channel, CancellationToken ct)
    {
        var receive = channel.ReceiveAsync(ct);
        try
        {
            return await receive.WaitAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!receive.IsCompleted)
        {
            // A channel that ignores cancellation is abandoned after the grace period.
            await ((Task)receive).WaitAsync(CancelGrace, CancellationToken.None)
                .ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            throw;
        }
    }
}
