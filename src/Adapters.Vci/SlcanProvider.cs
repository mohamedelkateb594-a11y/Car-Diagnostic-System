using System.IO.Ports;
using Adapters.Slcan;
using Diagnostic.Protocols;

namespace Adapters.Vci;

/// <summary>Enumerates SLCAN serial adapters and exposes them to AutoCanVciAdapter.</summary>
public sealed class SlcanProvider(
    Func<string[]>? getPortNames = null,
    SlcanBitrate bitrate = SlcanBitrate.Kbps500) : ICanChannelSourceProvider
{
    private readonly Func<string[]> _getPortNames = getPortNames ?? SerialPort.GetPortNames;

    public string Name => "SLCAN";

    public IReadOnlyList<CanChannelSource> Enumerate()
    {
        try
        {
            return _getPortNames()
                .Where(static name => !string.IsNullOrWhiteSpace(name))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Order(StringComparer.OrdinalIgnoreCase)
                .Select(name => new CanChannelSource(
                    $"slcan:{name}",
                    $"SLCAN {name} (not verified on hardware)",
                    () => new SlcanLinkAwareChannel(SlcanCanChannel.OpenSerial(name, bitrate)),
                    IsSimulated: false))
                .ToArray();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or PlatformNotSupportedException)
        {
            return [];
        }
    }

    private sealed class SlcanLinkAwareChannel(SlcanCanChannel inner) :
        ICanChannel, ICanChannelLinkState, IAsyncDisposable
    {
        public bool IsLinkUp => inner.IsLinkUp;
        public Task SendAsync(CanFrame frame, CancellationToken ct) => inner.SendAsync(frame, ct);
        public Task<CanFrame> ReceiveAsync(CancellationToken ct) => inner.ReceiveAsync(ct);
        public Task DiscardReceivedAsync(CancellationToken ct) => inner.DiscardReceivedAsync(ct);
        public ValueTask DisposeAsync() => inner.DisposeAsync();
    }
}
