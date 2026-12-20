using Adapters.Abstractions;
using Adapters.Mock;
using Contracts;
using Diagnostic.Cli;

namespace Diagnostic.Core.Tests;

/// <summary>
/// TEST DATA: the scanner always ends the diagnostic session it started. "Closed" is observed on the shared
/// connection: it is no longer connected and a new connection to the same adapter succeeds (it would be refused
/// as busy if the session were left open).
/// </summary>
public class CliSessionTests
{
    private static readonly CancellationToken None = CancellationToken.None;
    private static readonly DiagnosticOptions Fast = new() { RequestTimeout = TimeSpan.FromMilliseconds(100) };
    private static readonly string AdapterId = SimulatedVehicles.Sedan.AdapterId;

    private static (VciConnectionManager Manager, MockVciAdapter Adapter) Create()
    {
        var adapter = new MockVciAdapter();
        return (new VciConnectionManager(adapter, Fast), adapter);
    }

    private static async Task AssertClosedAsync(VciConnectionManager manager)
    {
        Assert.False(manager.IsConnected);
        var again = await manager.ConnectAsync(AdapterId, None);
        Assert.Equal(OperationStatus.Success, again.Status);
    }

    [Fact]
    public async Task The_session_is_open_while_scanning_and_closed_after_success()
    {
        var (manager, _) = Create();
        await using var owner = manager;
        var connectedWhileRunning = false;
        var output = new HookWriter(line =>
        {
            if (line.StartsWith("VIN:", StringComparison.Ordinal))
            {
                connectedWhileRunning = manager.IsConnected;
            }
        });

        var exit = await CliRunner.ScanAsync(manager, AdapterId, false, output, None);

        Assert.Equal(0, exit);
        Assert.True(connectedWhileRunning);
        await AssertClosedAsync(manager);
    }

    [Fact]
    public async Task The_session_is_closed_when_the_connection_to_the_adapter_fails()
    {
        var (manager, _) = Create();
        await using var owner = manager;
        var output = new StringWriter();

        var exit = await CliRunner.ScanAsync(manager, "nothing:1", false, output, None);

        Assert.Equal(2, exit);
        Assert.Contains("Connection failed", output.ToString(), StringComparison.Ordinal);
        await AssertClosedAsync(manager);
    }

    [Fact]
    public async Task The_session_is_closed_when_the_vehicle_stops_answering_during_a_watch()
    {
        var (manager, adapter) = Create();
        await using var owner = manager;
        var headers = 0;
        var output = new HookWriter(line =>
        {
            // The second header is the first repeated read of the watch loop: the ECU goes silent there.
            if (line.StartsWith("== ECU", StringComparison.Ordinal) && ++headers == 2)
            {
                adapter.Fault = MockFault.NoResponse;
            }
        });

        var exit = await CliRunner.ScanAsync(manager, AdapterId, true, output, None);

        Assert.Equal(2, exit);
        Assert.Contains("No live data", output.ToString(), StringComparison.Ordinal);
        await AssertClosedAsync(manager);
    }

    [Fact]
    public async Task The_session_is_closed_when_the_scan_is_cancelled()
    {
        var (manager, _) = Create();
        await using var owner = manager;
        using var cts = new CancellationTokenSource();
        var armed = false;
        var output = new HookWriter(line =>
        {
            if (!armed && line.StartsWith("== ECU", StringComparison.Ordinal))
            {
                armed = true;
                cts.Cancel();
            }
        });

        try
        {
            await CliRunner.ScanAsync(manager, AdapterId, true, output, cts.Token);
        }
        catch (OperationCanceledException)
        {
            // Cancellation may reach the caller as an exception; the session must be closed either way.
        }

        Assert.True(armed);
        await AssertClosedAsync(manager);
    }


    [Fact]
    public async Task A_failed_disconnect_is_reported_and_returns_failure()
    {
        var adapter = new DisconnectFailingAdapter(new MockVciAdapter());
        await using var manager = new VciConnectionManager(adapter, Fast);
        var output = new StringWriter();

        var exit = await CliRunner.ScanAsync(manager, AdapterId, false, output, None);

        Assert.Equal(2, exit);
        Assert.Contains("Session close failed: TransportError", output.ToString(), StringComparison.Ordinal);
        Assert.True(manager.IsConnected);
    }

    private sealed class DisconnectFailingAdapter(MockVciAdapter inner) : IVciAdapter
    {
        public bool IsConnected => inner.IsConnected;

        public Task<IReadOnlyList<AdapterInfo>> DiscoverAsync(CancellationToken ct) =>
            inner.DiscoverAsync(ct);

        public Task<OperationResult<bool>> ConnectAsync(string adapterId, CancellationToken ct) =>
            inner.ConnectAsync(adapterId, ct);

        public Task<OperationResult<bool>> DisconnectAsync(CancellationToken ct) =>
            Task.FromResult(new OperationResult<bool>(
                OperationStatus.TransportError,
                false,
                "Simulated disconnect failure.",
                "DisconnectFailed",
                DateTimeOffset.UtcNow,
                true));

        public Task<OperationResult<byte[]>> SendAsync(byte[] request, TimeSpan timeout, CancellationToken ct) =>
            inner.SendAsync(request, timeout, ct);

        public ValueTask DisposeAsync() => inner.DisposeAsync();
    }

    /// <summary>A writer that tells the test about each line while the scan is still running.</summary>
    private sealed class HookWriter(Action<string> onLine) : StringWriter
    {
        public override void WriteLine(string? value)
        {
            base.WriteLine(value);
            onLine(value ?? string.Empty);
        }
    }
}
