using Contracts;
using Diagnostic.Presentation.Services;
using Diagnostic.Presentation.ViewModels;

namespace Diagnostic.Presentation.Tests;

public class LiveParameterPickerTests
{
    // TEST DATA only.
    private sealed class FakeSource : ILiveParameterSource
    {
        public OperationStatus Status { get; set; } = OperationStatus.Success;

        /// <summary>When set, the load stays pending until the test completes it. The token is ignored on purpose.</summary>
        public TaskCompletionSource<OperationResult<IReadOnlyList<LiveParameterInfo>>>? Pending { get; set; }

        public CancellationToken Token { get; private set; }

        public Task<OperationResult<IReadOnlyList<LiveParameterInfo>>> GetSupportedAsync(
            Guid sessionId, string ecuId, CancellationToken ct)
        {
            Token = ct;
            return Pending?.Task ?? Task.FromResult(Result(Status));
        }

        public static OperationResult<IReadOnlyList<LiveParameterInfo>> Result(OperationStatus status)
        {
            IReadOnlyList<LiveParameterInfo>? data = status == OperationStatus.Success
                ? new[] { new LiveParameterInfo("a", "A", "rpm"), new LiveParameterInfo("b", "B", "") }
                : null;
            return new OperationResult<IReadOnlyList<LiveParameterInfo>>(
                status, data, null, null, DateTimeOffset.UtcNow, true);
        }
    }

    private static async Task<(Harness Harness, LiveDataViewModel Vm)> CreateAsync(FakeSource source)
    {
        var h = new Harness();
        await h.ConnectAndScanAsync();
        return (h, new LiveDataViewModel(h.Diagnostics, h.Session, parameterSource: source));
    }

    private static FakeSource PendingSource() => new()
    {
        Pending = new TaskCompletionSource<OperationResult<IReadOnlyList<LiveParameterInfo>>>(),
    };

    private static void ChangeEcu(LiveDataViewModel vm)
        => vm.SelectedEcu = vm.SelectedEcu! with { EcuId = "other" };

    [Fact]
    public async Task TickingParameters_SetsTheIdsToRead()
    {
        var (_, vm) = await CreateAsync(new FakeSource());

        await vm.LoadParametersCommand.ExecuteAsync();

        Assert.Equal(2, vm.Parameters.Count);
        Assert.Equal(string.Empty, vm.ParameterIdsText);
        vm.Parameters[0].IsSelected = true;
        vm.Parameters[1].IsSelected = true;
        Assert.Equal("a,b", vm.ParameterIdsText);
        vm.Parameters[0].IsSelected = false;
        Assert.Equal("b", vm.ParameterIdsText);
    }

    [Fact]
    public async Task LoadingKeepsTypedIds_AndShowsThemTicked()
    {
        var (_, vm) = await CreateAsync(new FakeSource());
        vm.ParameterIdsText = "b";

        await vm.LoadParametersCommand.ExecuteAsync();

        Assert.Equal("b", vm.ParameterIdsText);
        Assert.False(vm.Parameters[0].IsSelected);
        Assert.True(vm.Parameters[1].IsSelected);
    }

    [Fact]
    public async Task ChangingTheEcu_ClearsTypedIds_WhenNoListWasLoaded()
    {
        var (_, vm) = await CreateAsync(new FakeSource());
        vm.ParameterIdsText = "typed_by_hand";

        ChangeEcu(vm);

        Assert.Equal(string.Empty, vm.ParameterIdsText);
    }

    [Fact]
    public async Task EndingTheSession_CancelsAPendingLoad_AndClearsTypedIds()
    {
        var source = PendingSource();
        var (h, vm) = await CreateAsync(source);
        vm.ParameterIdsText = "typed_by_hand";
        var running = vm.LoadParametersCommand.ExecuteAsync();

        h.Session.Clear();
        await running;

        Assert.True(source.Token.IsCancellationRequested);
        Assert.Empty(vm.Parameters);
        Assert.Equal(string.Empty, vm.ParameterIdsText);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ALateAnswerFromThePreviousEcu_ChangesNothing(bool fails)
    {
        var source = PendingSource();
        var (_, vm) = await CreateAsync(source);
        var running = vm.LoadParametersCommand.ExecuteAsync();
        var statusBefore = vm.StatusKey;

        ChangeEcu(vm);
        if (fails)
        {
            source.Pending!.SetException(new InvalidOperationException("late"));
        }
        else
        {
            source.Pending!.SetResult(FakeSource.Result(OperationStatus.Success));
        }

        await running;

        Assert.True(source.Token.IsCancellationRequested);
        Assert.Empty(vm.Parameters);
        Assert.Equal(statusBefore, vm.StatusKey);
        Assert.Null(vm.StatusDetail);
        Assert.True(vm.LoadParametersCommand.CanExecute(null));
    }

    [Fact]
    public async Task Dispose_CancelsAPendingLoad()
    {
        var source = PendingSource();
        var (_, vm) = await CreateAsync(source);
        var running = vm.LoadParametersCommand.ExecuteAsync();

        vm.Dispose();
        await running;

        Assert.True(source.Token.IsCancellationRequested);
        Assert.Empty(vm.Parameters);
    }

    [Fact]
    public async Task AFailedLoad_ShowsTheStatus_AndListsNothing()
    {
        var (_, vm) = await CreateAsync(new FakeSource { Status = OperationStatus.Unsupported });

        await vm.LoadParametersCommand.ExecuteAsync();

        Assert.Empty(vm.Parameters);
        Assert.Equal("OpStatus_Unsupported", vm.StatusKey);
        Assert.True(vm.LoadParametersCommand.CanExecute(null));
    }

    [Fact]
    public async Task WithoutASource_TheCommandIsDisabled()
    {
        var h = new Harness();
        await h.ConnectAndScanAsync();
        var vm = new LiveDataViewModel(h.Diagnostics, h.Session);

        Assert.False(vm.LoadParametersCommand.CanExecute(null));
    }
}
