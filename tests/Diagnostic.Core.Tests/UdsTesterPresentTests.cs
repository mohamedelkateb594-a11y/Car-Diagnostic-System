using System.Collections.Concurrent;
using Adapters.Mock;
using Contracts;
using Diagnostic.Protocols;

namespace Diagnostic.Core.Tests;

/// <summary>TEST DATA: UDS TesterPresent (3E 00) with scripted simulated responses.</summary>
public class UdsTesterPresentTests
{
    private static readonly CancellationToken None = CancellationToken.None;
    private static readonly DiagnosticOptions Fast = new() { RequestTimeout = TimeSpan.FromMilliseconds(100) };

    private sealed record Setup(VciConnectionManager Manager, MockVciAdapter Adapter, ConcurrentQueue<byte[]> Seen);

    private static async Task<Setup> ConnectAsync(
        DiagnosticOptions? options = null, Func<byte[], byte[]?>? responder = null)
    {
        var adapter = new MockVciAdapter();
        var seen = new ConcurrentQueue<byte[]>();
        adapter.ResponseOverride = request =>
        {
            seen.Enqueue(request);
            return responder?.Invoke(request) ?? DefaultResponse(request);
        };
        var manager = new VciConnectionManager(adapter, options);
        var connected = await manager.ConnectAsync(SimulatedVehicles.Sedan.AdapterId, None);
        Assert.Equal(OperationStatus.Success, connected.Status);
        return new Setup(manager, adapter, seen);
    }

    private static byte[] DefaultResponse(byte[] request)
    {
        return request[0] switch
        {
            0x3E => new byte[] { 0x7E, 0x00 },
            0x22 => new byte[] { 0x62, request[1], request[2], 0xAA },
            _ => new byte[] { 0x7F, request[0], 0x11 },
        };
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "The condition was not reached in time.");
            await Task.Delay(10);
        }
    }

    [Fact]
    public void Request_is_3E_00()
    {
        Assert.Equal(new byte[] { 0x3E, 0x00 }, UdsRequest.TesterPresent());
    }

    [Fact]
    public void Positive_response_is_accepted()
    {
        var parsed = UdsParser.ParseTesterPresent([0x7E, 0x00]);

        Assert.Equal(OperationStatus.Success, parsed.Status);
        Assert.True(parsed.Value);
    }

    [Theory]
    [InlineData("")]
    [InlineData("7E")]
    [InlineData("7E01")]
    [InlineData("7E80")]
    [InlineData("7E0000")]
    [InlineData("6200")]
    [InlineData("00")]
    [InlineData("7F3E")]
    [InlineData("7F2212")]
    public void Malformed_or_wrong_responses_are_invalid(string hex)
    {
        var parsed = UdsParser.ParseTesterPresent(Convert.FromHexString(hex));

        Assert.Equal(OperationStatus.InvalidResponse, parsed.Status);
        Assert.False(parsed.Value);
    }

    [Theory]
    [InlineData(0x11, OperationStatus.Unsupported)]
    [InlineData(0x12, OperationStatus.Unsupported)]
    [InlineData(0x13, OperationStatus.Failed)]
    [InlineData(0x22, OperationStatus.Failed)]
    [InlineData(0x78, OperationStatus.Failed)]
    public void Negative_response_is_never_success(int code, OperationStatus status)
    {
        var parsed = UdsParser.ParseTesterPresent([0x7F, 0x3E, (byte)code]);

        Assert.Equal(status, parsed.Status);
        Assert.False(parsed.Value);
        Assert.Equal(ServiceResponse.NegativeResponseErrorCode, parsed.ErrorCode);
    }

    [Fact]
    public async Task Reader_sends_3E_00_and_reports_success()
    {
        var setup = await ConnectAsync();
        await using var owner = setup.Manager;

        var result = await new UdsReader(setup.Manager).TesterPresentAsync(None);

        Assert.Equal(OperationStatus.Success, result.Status);
        Assert.True(result.Data);
        Assert.True(result.IsSimulated);
        var request = Assert.Single(setup.Seen);
        Assert.Equal(new byte[] { 0x3E, 0x00 }, request);
    }

    [Fact]
    public async Task Reader_reports_unsupported_when_the_ecu_rejects_the_service()
    {
        var setup = await ConnectAsync(responder: _ => new byte[] { 0x7F, 0x3E, 0x11 });
        await using var owner = setup.Manager;

        var result = await new UdsReader(setup.Manager).TesterPresentAsync(None);

        Assert.Equal(OperationStatus.Unsupported, result.Status);
        Assert.False(result.Data);
    }

    [Fact]
    public async Task Reader_reports_timeout_for_a_silent_ecu()
    {
        var setup = await ConnectAsync(Fast);
        await using var owner = setup.Manager;
        setup.Adapter.Fault = MockFault.NoResponse;

        var result = await new UdsReader(setup.Manager).TesterPresentAsync(None);

        Assert.Equal(OperationStatus.Timeout, result.Status);
    }

    [Fact]
    public async Task Reader_reports_cancelled_and_not_connected()
    {
        var setup = await ConnectAsync();
        await using var owner = setup.Manager;
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        var reader = new UdsReader(setup.Manager);

        var cancelled = await reader.TesterPresentAsync(cts.Token);
        await setup.Manager.DisconnectAsync(None);
        var notConnected = await reader.TesterPresentAsync(None);

        Assert.Equal(OperationStatus.Cancelled, cancelled.Status);
        Assert.Equal(OperationStatus.NotConnected, notConnected.Status);
    }

    [Fact]
    public async Task Keep_alive_rejects_a_non_positive_interval_and_a_second_start()
    {
        var setup = await ConnectAsync();
        await using var owner = setup.Manager;
        var reader = new UdsReader(setup.Manager);

        var bad = Record.Exception(() => new TesterPresentKeepAlive(reader, TimeSpan.Zero));
        Assert.IsType<ArgumentOutOfRangeException>(bad);

        await using var keepAlive = new TesterPresentKeepAlive(reader, TimeSpan.FromMilliseconds(50));
        keepAlive.Start();
        var second = Record.Exception(() => keepAlive.Start());
        Assert.IsType<InvalidOperationException>(second);
    }

    [Fact]
    public async Task Keep_alive_pings_until_stopped_and_then_stays_quiet()
    {
        var setup = await ConnectAsync();
        await using var owner = setup.Manager;
        await using var keepAlive = new TesterPresentKeepAlive(
            new UdsReader(setup.Manager), TimeSpan.FromMilliseconds(30));

        keepAlive.Start();
        await WaitUntilAsync(() => keepAlive.Sent >= 3);
        await keepAlive.StopAsync();
        var sentAtStop = keepAlive.Sent;
        await Task.Delay(200);

        Assert.False(keepAlive.IsRunning);
        Assert.Equal(sentAtStop, keepAlive.Sent);
        Assert.Equal(0, keepAlive.Failed);
        Assert.True(keepAlive.LastStatus == OperationStatus.Success);
        Assert.All(setup.Seen, request => Assert.Equal(new byte[] { 0x3E, 0x00 }, request));
    }

    [Fact]
    public async Task Keep_alive_survives_failed_pings()
    {
        var setup = await ConnectAsync(responder: _ => new byte[] { 0x7F, 0x3E, 0x12 });
        await using var owner = setup.Manager;
        await using var keepAlive = new TesterPresentKeepAlive(
            new UdsReader(setup.Manager), TimeSpan.FromMilliseconds(30));

        keepAlive.Start();
        await WaitUntilAsync(() => keepAlive.Failed >= 3);

        Assert.True(keepAlive.IsRunning);
        Assert.True(keepAlive.ConsecutiveFailures >= 3);
        Assert.True(keepAlive.LastStatus == OperationStatus.Unsupported);
    }

    [Fact]
    public async Task Keep_alive_stops_when_the_connection_is_gone()
    {
        var setup = await ConnectAsync();
        await using var owner = setup.Manager;
        await using var keepAlive = new TesterPresentKeepAlive(
            new UdsReader(setup.Manager), TimeSpan.FromMilliseconds(30));
        keepAlive.Start();
        await WaitUntilAsync(() => keepAlive.Sent >= 1);

        await setup.Manager.DisconnectAsync(None);
        await WaitUntilAsync(() => !keepAlive.IsRunning);

        Assert.True(keepAlive.LastStatus == OperationStatus.NotConnected);
    }

    [Fact]
    public async Task Keep_alive_does_not_disturb_other_requests_on_the_same_connection()
    {
        var setup = await ConnectAsync();
        await using var owner = setup.Manager;
        var reader = new UdsReader(setup.Manager);
        await using var keepAlive = new TesterPresentKeepAlive(reader, TimeSpan.FromMilliseconds(5));
        keepAlive.Start();

        for (var i = 0; i < 20; i++)
        {
            var read = await reader.ReadDataByIdentifierAsync(0x1234, None);

            Assert.Equal(OperationStatus.Success, read.Status);
            Assert.Equal(new byte[] { 0xAA }, read.Data);
        }

        await keepAlive.StopAsync();
        Assert.True(keepAlive.Sent > 0);
        Assert.Equal(0, keepAlive.Failed);
    }
}
