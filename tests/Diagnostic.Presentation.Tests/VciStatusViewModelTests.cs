using Adapters.Abstractions;
using Contracts;
using Diagnostic.Core;
using Diagnostic.Presentation.ViewModels;

namespace Diagnostic.Presentation.Tests;

public class VciStatusViewModelTests
{
    private static readonly CancellationToken None = CancellationToken.None;

    private static readonly ReconnectPolicy Fast = new()
    {
        MaxAttempts = 3,
        InitialDelay = TimeSpan.FromMilliseconds(10),
        MaxDelay = TimeSpan.FromMilliseconds(40),
        CheckInterval = TimeSpan.FromMilliseconds(20),
    };

    private static async Task WaitAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "Timed out waiting for the condition.");
            await Task.Delay(10);
        }
    }

    [Fact]
    public async Task A_lost_connection_is_logged_and_a_restored_one_starts_a_new_session()
    {
        var device = new FakeDevice();
        var log = new ConnectionLog();
        await using var manager = new VciConnectionManager(device);
        await using var supervisor = new VciSupervisor(manager, log, Fast);
        var adapter = new SupervisedVciAdapter(manager, supervisor);
        var service = new DiagnosticService(manager);
        var session = new AppSession();
        using var vm = new VciStatusViewModel(supervisor, adapter, log, service, session);
        Assert.Equal(OperationStatus.Success, (await adapter.ConnectAsync("fake", None)).Status);
        var started = await service.StartSessionAsync("fake", null, None);
        Assert.NotNull(started.Data);
        session.SetSession(started.Data);
        var firstSession = started.Data.SessionId;

        device.Drop();
        await WaitAsync(() => session.Info is { } info && info.SessionId != firstSession);

        Assert.True(session.IsActive);
        Assert.Equal(VciConnectionState.Connected, vm.State);
        Assert.Equal("VciState_Connected", vm.StateKey);
        Assert.Equal("fake", vm.AdapterId);
        var events = vm.Entries.Select(e => e.Event).ToList();
        Assert.Contains("ConnectionLost", events);
        Assert.Contains("Reconnected", events);
        Assert.Contains("SessionRestored", events);
    }

    [Fact]
    public async Task A_connection_that_cannot_be_restored_clears_the_session_and_ends_in_failed()
    {
        var device = new FakeDevice();
        var log = new ConnectionLog();
        await using var manager = new VciConnectionManager(device);
        await using var supervisor = new VciSupervisor(manager, log, Fast);
        var adapter = new SupervisedVciAdapter(manager, supervisor);
        var session = new AppSession();
        using var vm = new VciStatusViewModel(supervisor, adapter, log, new DiagnosticService(manager), session);
        await adapter.ConnectAsync("fake", None);
        var started = await new DiagnosticService(manager).StartSessionAsync("fake", null, None);
        Assert.NotNull(started.Data);
        session.SetSession(started.Data);

        device.FailConnects(100);
        device.Drop();
        await WaitAsync(() => vm.State == VciConnectionState.Failed);

        Assert.False(session.IsActive);
        Assert.Contains(vm.Entries, e => e.Event == "ReconnectGaveUp" && e.Level == ConnectionLogLevel.Error);
    }

    [Fact]
    public async Task The_unplug_command_exists_only_for_a_simulated_device()
    {
        var device = new FakeDevice();
        var log = new ConnectionLog();
        await using var manager = new VciConnectionManager(device);
        await using var supervisor = new VciSupervisor(manager, log, Fast);
        var adapter = new SupervisedVciAdapter(manager, supervisor);
        var unplugged = 0;

        using var plain = new VciStatusViewModel(
            supervisor, adapter, log, new DiagnosticService(manager), new AppSession());
        using var simulated = new VciStatusViewModel(
            supervisor, adapter, log, new DiagnosticService(manager), new AppSession(), () => unplugged++);
        simulated.SimulateUnplugCommand.Execute(null);

        Assert.False(plain.CanSimulateUnplug);
        Assert.False(plain.SimulateUnplugCommand.CanExecute(null));
        Assert.True(simulated.CanSimulateUnplug);
        Assert.Equal(1, unplugged);
    }

    [Fact]
    public async Task The_log_shows_earlier_lines_and_can_be_cleared()
    {
        var log = new ConnectionLog();
        log.Add(ConnectionLogLevel.Warning, "Earlier", "before the screen existed");
        await using var manager = new VciConnectionManager(new FakeDevice());
        await using var supervisor = new VciSupervisor(manager, log, Fast);
        using var vm = new VciStatusViewModel(
            supervisor,
            new SupervisedVciAdapter(manager, supervisor),
            log,
            new DiagnosticService(manager),
            new AppSession());

        Assert.Equal("Earlier", Assert.Single(vm.Entries).Event);
        vm.ClearLogCommand.Execute(null);
        Assert.Empty(vm.Entries);
    }

    /// <summary>TEST DOUBLE: a device whose connection can be dropped and whose connects can be made to fail.</summary>
    private sealed class FakeDevice : IVciAdapter
    {
        private static readonly AdapterInfo Info = new("fake", "Fake device", "Test", "Test", "0", []);
        private int _failures;
        private volatile bool _connected;

        public bool IsConnected => _connected;

        public void Drop() => _connected = false;

        public void FailConnects(int count) => Volatile.Write(ref _failures, count);

        public Task<IReadOnlyList<AdapterInfo>> DiscoverAsync(CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<AdapterInfo>>([Info]);

        public Task<OperationResult<bool>> ConnectAsync(string adapterId, CancellationToken ct)
        {
            if (Volatile.Read(ref _failures) > 0)
            {
                Interlocked.Decrement(ref _failures);
                return Task.FromResult(Result(OperationStatus.TransportError, false, "unplugged", "ChannelOpenFailed"));
            }

            _connected = true;
            return Task.FromResult(Result(OperationStatus.Success, true, null, null));
        }

        public Task<OperationResult<bool>> DisconnectAsync(CancellationToken ct)
        {
            _connected = false;
            return Task.FromResult(Result(OperationStatus.Success, true, null, null));
        }

        public Task<OperationResult<byte[]>> SendAsync(byte[] request, TimeSpan timeout, CancellationToken ct) =>
            Task.FromResult(Result<byte[]>(OperationStatus.NotConnected, null, "fake", "NotConnected"));

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;

        private static OperationResult<T> Result<T>(OperationStatus status, T? data, string? message, string? code) =>
            new(status, data, message, code, DateTimeOffset.UtcNow, false);
    }
}
