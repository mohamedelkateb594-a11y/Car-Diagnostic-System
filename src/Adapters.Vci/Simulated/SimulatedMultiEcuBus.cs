using System.Threading.Channels;
using Adapters.Mock;
using Diagnostic.Protocols;

namespace Adapters.Vci.Simulated;

/// <summary>
/// SIMULATION: several simulated ECUs on one CAN bus, seen through one <see cref="ICanChannel"/>. Every frame
/// sent reaches every ECU; every ECU's answers come back in one queue. <see cref="Unplug"/> ends the link, as a
/// pulled cable does: later sends fail and later receives end with an error.
/// </summary>
public sealed class SimulatedMultiEcuBus : ICanChannel, ICanChannelLinkState, IAsyncDisposable
{
    private readonly SimulatedCanEcu[] _ecus;
    private readonly Channel<CanFrame> _received = Channel.CreateUnbounded<CanFrame>();
    private readonly CancellationTokenSource _stop = new();
    private readonly Task[] _pumps;
    private volatile bool _linkUp = true;

    public SimulatedMultiEcuBus(IEnumerable<SimulatedCanEcu> ecus)
    {
        ArgumentNullException.ThrowIfNull(ecus);
        _ecus = ecus.ToArray();
        _pumps = _ecus.Select(ecu => Task.Run(() => PumpAsync(ecu))).ToArray();
    }

    public bool IsLinkUp => _linkUp;

    public void Unplug()
    {
        _linkUp = false;
        _received.Writer.TryComplete(new IOException("The simulated adapter was unplugged."));
    }

    public async Task SendAsync(CanFrame frame, CancellationToken ct)
    {
        if (!_linkUp)
        {
            throw new IOException("The simulated adapter was unplugged.");
        }

        foreach (var ecu in _ecus)
        {
            await ecu.SendAsync(frame, ct).ConfigureAwait(false);
        }
    }

    public async Task<CanFrame> ReceiveAsync(CancellationToken ct) =>
        await _received.Reader.ReadAsync(ct).ConfigureAwait(false);

    public async Task DiscardReceivedAsync(CancellationToken ct)
    {
        while (_received.Reader.TryRead(out _))
        {
        }

        foreach (var ecu in _ecus)
        {
            await ecu.DiscardReceivedAsync(ct).ConfigureAwait(false);
        }
    }

    public async ValueTask DisposeAsync()
    {
        _linkUp = false;
        await _stop.CancelAsync().ConfigureAwait(false);
        _received.Writer.TryComplete();
        try
        {
            await Task.WhenAll(_pumps).WaitAsync(TimeSpan.FromSeconds(1)).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            // A pump that does not end is left to the finalizer; nothing here may block the caller.
        }

        _stop.Dispose();
    }

    private async Task PumpAsync(SimulatedCanEcu ecu)
    {
        try
        {
            while (!_stop.IsCancellationRequested)
            {
                var frame = await ecu.ReceiveAsync(_stop.Token).ConfigureAwait(false);
                _received.Writer.TryWrite(frame);
            }
        }
        catch (OperationCanceledException)
        {
            // Stopped on purpose.
        }
    }
}
