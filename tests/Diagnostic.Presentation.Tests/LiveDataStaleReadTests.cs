using Contracts;
using Diagnostic.Presentation.ViewModels;

namespace Diagnostic.Presentation.Tests;

public class LiveDataStaleReadTests
{
    private sealed record Call(
        string EcuId, CancellationToken Token,
        TaskCompletionSource<OperationResult<IReadOnlyList<LiveDataPoint>>> Reply);

    /// <summary>Holds every live data read until the test completes it. TEST ONLY.</summary>
    private sealed class GatedDiagnostics : IDiagnosticService
    {
        public List<Call> Calls { get; } = new();

        public bool HonorToken { get; set; }

        public Task<OperationResult<IReadOnlyList<LiveDataPoint>>> ReadLiveDataAsync(
            Guid sessionId, string ecuId, IReadOnlyList<string> parameterIds, CancellationToken ct)
        {
            var reply = new TaskCompletionSource<OperationResult<IReadOnlyList<LiveDataPoint>>>();
            if (HonorToken)
            {
                ct.Register(() => reply.TrySetCanceled(ct));
            }

            Calls.Add(new Call(ecuId, ct, reply));
            return reply.Task;
        }

        public Task<OperationResult<DiagnosticSessionInfo>> StartSessionAsync(
            string adapterId, VehicleIdentity? manualVehicle, CancellationToken ct) => throw new NotSupportedException();

        public Task<OperationResult<VehicleIdentity>> ReadVehicleIdentityAsync(
            Guid sessionId, CancellationToken ct) => throw new NotSupportedException();

        public Task<OperationResult<IReadOnlyList<EcuScanResult>>> FullScanAsync(
            Guid sessionId, CancellationToken ct) => throw new NotSupportedException();

        public Task<OperationResult<IReadOnlyList<DtcRecord>>> ReadDtcsAsync(
            Guid sessionId, string ecuId, CancellationToken ct) => throw new NotSupportedException();

        public Task<OperationResult<FreezeFrameRecord?>> ReadFreezeFrameAsync(
            Guid sessionId, string ecuId, string? dtcCode, CancellationToken ct) => throw new NotSupportedException();
    }

    private static async Task<(Harness H, GatedDiagnostics Gate, LiveDataViewModel Vm,
        OperationResult<IReadOnlyList<LiveDataPoint>> Good)> CreateAsync()
    {
        var h = new Harness();
        await h.ConnectAndScanAsync();
        var gate = new GatedDiagnostics();
        var vm = new LiveDataViewModel(gate, h.Session) { PollInterval = TimeSpan.FromMilliseconds(10) };

        // A real (simulated) reply, delivered late by the gate.
        var good = await h.Diagnostics.ReadLiveDataAsync(
            h.Session.Info!.SessionId, vm.SelectedEcu!.EcuId, Array.Empty<string>(), CancellationToken.None);
        Assert.NotEmpty(good.Data!);
        return (h, gate, vm, good);
    }

    private static void Change(string what, Harness h, LiveDataViewModel vm)
    {
        switch (what)
        {
            case "ecu":
                vm.SelectedEcu = vm.SelectedEcu! with { EcuId = "other" };
                break;
            case "session":
                h.Session.Clear();
                break;
            case "scan":
                h.Session.SetScan(h.Session.LastScan.ToList());
                break;
            default:
                vm.Dispose();
                break;
        }
    }

    private static async Task ReadAsync(
        LiveDataViewModel vm, GatedDiagnostics gate, OperationResult<IReadOnlyList<LiveDataPoint>> reply)
    {
        var read = vm.PollOnceAsync(CancellationToken.None);
        gate.Calls[^1].Reply.SetResult(reply);
        Assert.True(await read);
    }

    private static void AssertUntouched(LiveDataViewModel vm)
    {
        Assert.Empty(vm.Series);
        Assert.False(vm.HasSimulatedData);
        Assert.Null(vm.StatusKey);
        Assert.Null(vm.StatusDetail);
    }

    [Fact]
    public async Task ChangingTheEcu_ClearsItsSamples_AndTheNewEcuStartsFresh()
    {
        var (h, gate, vm, good) = await CreateAsync();
        await ReadAsync(vm, gate, good);
        await ReadAsync(vm, gate, good);
        Assert.True(vm.HasSimulatedData);

        Change("ecu", h, vm);

        Assert.Empty(vm.Series);
        Assert.False(vm.HasSimulatedData);

        await ReadAsync(vm, gate, good);

        Assert.Equal("other", gate.Calls[^1].EcuId);
        Assert.Equal(good.Data!.Count, vm.Series.Count);
        Assert.All(vm.Series, series => Assert.Single(series.Values));
        Assert.True(vm.HasSimulatedData);
    }

    [Fact]
    public async Task ALateReplyFromTheOldEcu_DoesNotBringItsSamplesBack()
    {
        var (h, gate, vm, good) = await CreateAsync();
        await ReadAsync(vm, gate, good);
        var pending = vm.PollOnceAsync(CancellationToken.None);

        Change("ecu", h, vm);
        gate.Calls[^1].Reply.SetResult(good);

        Assert.True(await pending);
        Assert.Empty(vm.Series);
        Assert.False(vm.HasSimulatedData);
    }

    [Fact]
    public async Task SelectingNoEcu_ClearsTheSamples_AndReadsNothing()
    {
        var (_, gate, vm, good) = await CreateAsync();
        await ReadAsync(vm, gate, good);

        vm.SelectedEcu = null;

        Assert.Empty(vm.Series);
        Assert.False(vm.HasSimulatedData);
        Assert.False(vm.StartCommand.CanExecute(null));
        Assert.False(await vm.PollOnceAsync(CancellationToken.None));
        Assert.Single(gate.Calls);
    }

    [Fact]
    public async Task NormalReads_KeepAddingToTheSamples()
    {
        var (_, gate, vm, good) = await CreateAsync();
        await ReadAsync(vm, gate, good);

        vm.SelectedEcu = vm.SelectedEcu; // choosing the same ECU is not a change
        await ReadAsync(vm, gate, good);

        Assert.All(vm.Series, series => Assert.Equal(2, series.Values.Count));
    }

    [Theory]
    [InlineData("ecu")]
    [InlineData("session")]
    [InlineData("scan")]
    [InlineData("dispose")]
    public async Task ALateSuccess_IsIgnored(string what)
    {
        var (h, gate, vm, good) = await CreateAsync();
        var read = vm.PollOnceAsync(CancellationToken.None);

        Change(what, h, vm);
        Assert.True(gate.Calls[0].Token.IsCancellationRequested);
        gate.Calls[0].Reply.SetResult(good);

        Assert.True(await read);
        AssertUntouched(vm);
    }

    [Theory]
    [InlineData("ecu")]
    [InlineData("session")]
    public async Task ALateFailure_IsIgnored(string what)
    {
        var (h, gate, vm, _) = await CreateAsync();
        var read = vm.PollOnceAsync(CancellationToken.None);

        Change(what, h, vm);
        gate.Calls[0].Reply.SetException(new InvalidOperationException("late"));

        Assert.True(await read);
        AssertUntouched(vm);
    }

    [Theory]
    [InlineData("ecu")]
    [InlineData("scan")]
    public async Task CancellationCausedByAChange_IsNotShownAsAFailure(string what)
    {
        var (h, gate, vm, _) = await CreateAsync();
        gate.HonorToken = true;
        var read = vm.PollOnceAsync(CancellationToken.None);

        Change(what, h, vm);

        Assert.True(await read);
        AssertUntouched(vm);
    }

    [Fact]
    public async Task ChangingTheEcuWhilePolling_DropsTheOldRead_AndReadsTheNewEcu()
    {
        var (h, gate, vm, good) = await CreateAsync();
        var run = vm.StartCommand.ExecuteAsync();

        Change("ecu", h, vm);
        gate.Calls[0].Reply.SetResult(good);
        await Harness.WaitUntilAsync(() => gate.Calls.Count >= 2);

        Assert.Equal("other", gate.Calls[1].EcuId);
        Assert.True(vm.IsRunning);
        AssertUntouched(vm);

        vm.Stop();
        gate.Calls[1].Reply.SetCanceled();
        await run;

        Assert.False(vm.IsRunning);
    }
}
