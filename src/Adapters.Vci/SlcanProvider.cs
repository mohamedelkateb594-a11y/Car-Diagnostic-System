using System.IO.Ports;
using Adapters.Slcan;
using Diagnostic.Protocols;

namespace Adapters.Vci;

/// <summary>
/// Which serial port names may be an SLCAN adapter. On Linux <c>SerialPort.GetPortNames</c> returns every
/// <c>/dev/ttyS*</c> (phantom UARTs), modems and other serial devices; opening one would send SLCAN commands to
/// whatever is there. Only USB-serial names are accepted: <c>COM&lt;n&gt;</c> (Windows), <c>ttyUSB&lt;n&gt;</c> and
/// <c>ttyACM&lt;n&gt;</c> (Linux), <c>cu.usbmodem*</c> and <c>cu.usbserial*</c> (macOS). Decided by name only, so it
/// behaves the same on every OS.
/// </summary>
public static class SlcanPortFilter
{
    public static bool IsCandidate(string? portName)
    {
        if (string.IsNullOrWhiteSpace(portName))
        {
            return false;
        }

        var name = portName.Trim();
        var separator = name.LastIndexOfAny(['/', '\\']);
        var leaf = separator >= 0 ? name[(separator + 1)..] : name;

        return IsNumbered(leaf, "COM", StringComparison.OrdinalIgnoreCase)
            || IsNumbered(leaf, "ttyUSB", StringComparison.Ordinal)
            || IsNumbered(leaf, "ttyACM", StringComparison.Ordinal)
            || (leaf.StartsWith("cu.usbmodem", StringComparison.Ordinal) && leaf.Length > "cu.usbmodem".Length)
            || (leaf.StartsWith("cu.usbserial", StringComparison.Ordinal) && leaf.Length > "cu.usbserial".Length);
    }

    private static bool IsNumbered(string leaf, string prefix, StringComparison comparison) =>
        leaf.StartsWith(prefix, comparison)
        && leaf.Length > prefix.Length
        && leaf.AsSpan(prefix.Length).IndexOfAnyExceptInRange('0', '9') < 0;
}

/// <summary>
/// Enumerates SLCAN serial adapters (USB-serial ports only, see <see cref="SlcanPortFilter"/>) and exposes them to
/// AutoCanVciAdapter. <paramref name="openChannel"/> exists so tests can put a fake device behind a port name;
/// the default opens the real serial port.
/// </summary>
public sealed class SlcanProvider(
    Func<string[]>? getPortNames = null,
    SlcanBitrate bitrate = SlcanBitrate.Kbps500,
    Func<string, SlcanBitrate, SlcanCanChannel>? openChannel = null) : ICanChannelSourceProvider
{
    private readonly Func<string[]> _getPortNames = getPortNames ?? SerialPort.GetPortNames;
    private readonly Func<string, SlcanBitrate, SlcanCanChannel> _open =
        openChannel ?? ((name, rate) => SlcanCanChannel.OpenSerial(name, rate));

    public string Name => "SLCAN";

    public IReadOnlyList<CanChannelSource> Enumerate()
    {
        try
        {
            return _getPortNames()
                .Where(static name => SlcanPortFilter.IsCandidate(name))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Order(StringComparer.OrdinalIgnoreCase)
                .Select(name => new CanChannelSource(
                    $"slcan:{name}",
                    $"SLCAN {name} (not verified on hardware)",
                    () => new SlcanLinkAwareChannel(_open(name, bitrate)),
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
