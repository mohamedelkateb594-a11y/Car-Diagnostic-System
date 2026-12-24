using System.Collections.Concurrent;
using System.Text;
using Adapters.Slcan;
using Adapters.Vci;
using Adapters.Vci.J2534;
using Diagnostic.Cli;

namespace Diagnostic.Core.Tests;

/// <summary>
/// TEST DATA: the bit rate given to the console scanner, observed where it leaves this project: the baud rate of
/// PassThruConnect (a fake J2534 driver) and the SLCAN S command (a recording stream). No DLL, port or device.
/// </summary>
public class CliBitrateTests
{
    [Theory]
    [InlineData("--bitrate 250", 250_000u)]
    [InlineData("--bitrate 500", 500_000u)]
    [InlineData("", 500_000u)]
    public async Task The_bit_rate_reaches_the_j2534_connect_call(string option, uint expected)
    {
        var api = new RecordingJ2534Api();

        var (code, _) = await RunAsync($"--device j2534:acme-link {option}", Seams(api));

        Assert.Equal(2, code); // the fake driver refuses to connect
        Assert.NotEmpty(api.BaudRates);
        Assert.All(api.BaudRates, rate => Assert.Equal(expected, rate));
    }

    [Theory]
    [InlineData("--device slcan:COM7 --bitrate 250", SlcanBitrate.Kbps250, "S5\r")]
    [InlineData("--device slcan:COM7", SlcanBitrate.Kbps500, "S6\r")]
    [InlineData("--port COM7 --bitrate 250", SlcanBitrate.Kbps250, "S5\r")]
    [InlineData("--port COM7", SlcanBitrate.Kbps500, "S6\r")]
    public async Task The_bit_rate_reaches_the_slcan_adapter(string line, SlcanBitrate expected, string command)
    {
        var rates = new ConcurrentQueue<SlcanBitrate>();
        var stream = new RecordingStream();
        var seams = new CanHardwareSeams(
            SerialPorts: () => ["COM7"],
            OpenSlcan: (_, rate) =>
            {
                rates.Enqueue(rate);
                return SlcanCanChannel.Open(stream, rate);
            });

        var (code, _) = await RunAsync(line, seams);

        Assert.Equal(2, code); // no ECU behind the stream
        Assert.Equal(expected, Assert.Single(rates));
        Assert.Contains(command, stream.Text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("--device j2534:acme-link --bitrate 125")]
    [InlineData("--device j2534:acme-link --bitrate 1000")]
    [InlineData("--device j2534:acme-link --bitrate 250000")]
    [InlineData("--device j2534:acme-link --bitrate fast")]
    [InlineData("--device j2534:acme-link --bitrate -250")]
    [InlineData("--device j2534:acme-link --bitrate")]
    [InlineData("--device j2534:acme-link --bitrate --info")]
    [InlineData("--device j2534:acme-link --bitrate 250 --bitrate 500")]
    [InlineData("--device j2534:acme-link --bitate 250")]
    [InlineData("--device j2534:acme-link 250")]
    [InlineData("--bitrate 250")]
    [InlineData("--device")]
    [InlineData("--device --bitrate 250")]
    [InlineData("--port --bitrate 250")]
    [InlineData("")]
    public async Task Bad_values_or_no_device_give_the_usage_and_open_nothing(string line)
    {
        var api = new RecordingJ2534Api();

        var (code, text) = await RunAsync(line, Seams(api));

        Assert.Equal(1, code);
        Assert.Contains("Usage:", text, StringComparison.Ordinal);
        Assert.Empty(api.BaudRates);
    }

    [Fact]
    public async Task A_bit_rate_for_socketcan_is_refused()
    {
        var (code, text) = await RunAsync("--device socketcan:can0 --bitrate 250", new CanHardwareSeams());

        Assert.Equal(1, code);
        Assert.Contains("SocketCAN takes the bit rate from the system", text, StringComparison.Ordinal);
    }

    private static CanHardwareSeams Seams(RecordingJ2534Api api) => new(
        J2534Catalog: new OneDevice(),
        LoadJ2534: _ => api,
        SerialPorts: () => []);

    private static async Task<(int Code, string Text)> RunAsync(string line, CanHardwareSeams seams)
    {
        var output = new StringWriter();
        var args = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var code = await CliRunner.RunAsync(args, output, seams, CancellationToken.None);
        return (code, output.ToString());
    }

    private sealed class OneDevice : IJ2534DeviceCatalog
    {
        public IReadOnlyList<J2534DeviceEntry> List() => [new J2534DeviceEntry("Acme", "Link", "acme.dll")];
    }

    private sealed class RecordingJ2534Api : IJ2534Api
    {
        public ConcurrentQueue<uint> BaudRates { get; } = new();

        public int Open(out uint deviceId)
        {
            deviceId = 1;
            return J2534Status.NoError;
        }

        public int Connect(uint deviceId, uint protocolId, uint flags, uint baudRate, out uint channelId)
        {
            BaudRates.Enqueue(baudRate);
            channelId = 0;
            return J2534Status.DeviceNotConnected;
        }

        public int Close(uint deviceId) => J2534Status.NoError;

        public int Disconnect(uint channelId) => J2534Status.NoError;

        public int ReadMsgs(
            uint channelId, uint protocolId, int maxMessages, uint timeoutMs, List<J2534Message> received) =>
            J2534Status.BufferEmpty;

        public int WriteMsg(uint channelId, J2534Message message, uint timeoutMs) => J2534Status.NoError;

        public int StartPassAllFilter(uint channelId, uint protocolId, uint txFlags, out uint filterId)
        {
            filterId = 0;
            return J2534Status.NoError;
        }

        public int ClearRxBuffer(uint channelId) => J2534Status.NoError;

        public string GetLastError() => "fake driver text";

        public void Dispose()
        {
        }
    }

    /// <summary>Keeps what is written and never answers.</summary>
    private sealed class RecordingStream : MemoryStream
    {
        private readonly object _sync = new();
        private readonly StringBuilder _written = new();

        public string Text
        {
            get
            {
                lock (_sync)
                {
                    return _written.ToString();
                }
            }
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
            lock (_sync)
            {
                _written.Append(Encoding.ASCII.GetString(buffer, offset, count));
            }
        }

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            Write(buffer, offset, count);
            return Task.CompletedTask;
        }

        public override ValueTask WriteAsync(
            ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var bytes = buffer.ToArray();
            Write(bytes, 0, bytes.Length);
            return ValueTask.CompletedTask;
        }

        public override async ValueTask<int> ReadAsync(
            Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return 0;
        }
    }
}
