using Adapters.Mock;
using Diagnostic.Presentation.ViewModels;

namespace Diagnostic.Presentation.Tests;

public class FreezeFrameViewModelTests
{
    [Fact]
    public async Task WhenTheEcuHasNoFreezeFrameSupport_ShowsTheEnginesStatus_AndNoRows()
    {
        // The mock adapter rejects service 02 unless a frame is configured.
        var h = new Harness();
        await h.ConnectAndScanAsync();
        var vm = new FreezeFrameViewModel(h.Diagnostics, h.Session);

        await vm.ReadCommand.ExecuteAsync();

        Assert.Empty(vm.Rows);
        Assert.Null(vm.TriggerCode);
        Assert.NotEqual("OpStatus_Success", vm.StatusKey);
        Assert.StartsWith("OpStatus_", vm.StatusKey);
    }

    [Fact]
    public async Task WithASimulatedFrame_ShowsTheTriggerCodeAndTheValuesTheEcuAnswered()
    {
        var h = new Harness();
        h.Mock.Adapter.ResponseOverride = SimulatedFreezeFrame.Sample.Respond;
        await h.ConnectAndScanAsync();
        var vm = new FreezeFrameViewModel(h.Diagnostics, h.Session);

        await vm.ReadCommand.ExecuteAsync();

        Assert.Equal("P0300", vm.TriggerCode);
        Assert.NotEmpty(vm.Rows);
        // The sedan supports more parameters than the sample frame holds, so the engine
        // reports PartialSuccess and says which ones were omitted.
        Assert.Equal("OpStatus_PartialSuccess", vm.StatusKey);
        Assert.False(string.IsNullOrEmpty(vm.StatusDetail));
    }

    [Fact]
    public async Task AskingForADifferentCode_IsReportedAsNoFrame_NotAsAnError()
    {
        var h = new Harness();
        h.Mock.Adapter.ResponseOverride = SimulatedFreezeFrame.Sample.Respond;
        await h.ConnectAndScanAsync();
        var vm = new FreezeFrameViewModel(h.Diagnostics, h.Session) { DtcCodeText = "P0100" };

        await vm.ReadCommand.ExecuteAsync();

        Assert.Empty(vm.Rows);
        Assert.Null(vm.TriggerCode);
        Assert.Equal("FreezeNone", vm.StatusKey);
        Assert.Contains("P0300", vm.StatusDetail);
    }

    [Fact]
    public void Read_IsDisabled_WithoutASession()
    {
        var h = new Harness();
        var vm = new FreezeFrameViewModel(h.Diagnostics, h.Session);

        Assert.False(vm.ReadCommand.CanExecute(null));
    }
}
