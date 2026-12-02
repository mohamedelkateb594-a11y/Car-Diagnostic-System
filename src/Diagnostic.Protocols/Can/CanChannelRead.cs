namespace Diagnostic.Protocols;

internal static class CanChannelRead
{
    // Temporary decision: how long a cancelled read may take to end before the channel is retired.
    private static readonly TimeSpan CancelGrace = TimeSpan.FromMilliseconds(500);

    /// <summary>
    /// Receives one frame. After a cancellation it returns only when the channel has ended its read,
    /// because a read that is still pending would take the next frame, for example the first frame of
    /// the next reply. A channel that has not ended the read after the grace period is retired and is
    /// never read again (see <see cref="CanChannelHealth"/>).
    /// </summary>
    public static async Task<CanFrame> NextAsync(ICanChannel channel, CancellationToken ct)
    {
        if (CanChannelHealth.IsRetired(channel))
        {
            throw new InvalidOperationException(CanChannelHealth.RetiredMessage);
        }

        var receive = channel.ReceiveAsync(ct);
        try
        {
            return await receive.WaitAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!receive.IsCompleted)
        {
            await ((Task)receive).WaitAsync(CancelGrace, CancellationToken.None)
                .ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            if (!receive.IsCompleted)
            {
                // The read is still outstanding and could take a later frame: never use this channel again.
                CanChannelHealth.Retire(channel);
            }

            throw;
        }
    }
}
