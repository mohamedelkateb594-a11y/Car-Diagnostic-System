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

        public Task<OperationResult<IReadOnlyList<LiveParameterInfo>>> GetSupportedAsync(
            Guid sessionId, string ecuId, CancellationToken ct)
        {
            IReadOnlyList<LiveParameterInfo>? data = Status == OperationStatus.Success
                ? new[] { new LiveParameterInfo("a", "A", "rpm"), new LiveParameterInfo("b", "B", "") }
                : null;
            return Task.FromResult(new OperationResult<IReadOnlyList<LiveParameterInfo>>(
                Status, data, null, null, DateTimeOffset.UtcNow, true));
        }
    }

    private static async Task<(Harness Harness, LiveDataViewModel Vm)> CreateAsync(FakeSource source)
    {
        var h = new Harness();
        await h.ConnectAndScanAsync();
        return (h, new LiveDataViewModel(h.Diagnostics, h.Session, parameterSource: source));
    }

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
