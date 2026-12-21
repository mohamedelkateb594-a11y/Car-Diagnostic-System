using Contracts;
using Diagnostic.Presentation.ViewModels;

namespace Diagnostic.Presentation.Tests;

/// <summary>The freeze frame of a code selected on the DTC screen, over the real engine and simulated adapter.</summary>
public sealed class DtcFreezeFrameTests
{
    private static async Task<(Harness Harness, DtcViewModel Vm)> ReadDtcsAsync()
    {
        var h = new Harness();
        await h.ConnectAndScanAsync();
        var vm = new DtcViewModel(h.Diagnostics, h.Session);
        await vm.ReadCommand.ExecuteAsync();
        Assert.NotEmpty(vm.Rows);
        return (h, vm);
    }

    [Fact]
    public async Task WithNoCodeSelected_TheFreezeFrameCannotBeRead()
    {
        var (_, vm) = await ReadDtcsAsync();

        Assert.Null(vm.SelectedRow);
        Assert.False(vm.ReadFreezeFrameCommand.CanExecute(null));

        vm.SelectedRow = vm.Rows[0];
        Assert.True(vm.ReadFreezeFrameCommand.CanExecute(null));
    }

    [Fact]
    public async Task TheFreezeFrameShown_IsExactlyWhatTheEngineReturnsForTheSelectedCode()
    {
        var (h, vm) = await ReadDtcsAsync();
        var row = vm.Rows.Single(r => r.Code == "P0300");
        var expected = await h.Diagnostics.ReadFreezeFrameAsync(
            h.Session.Info!.SessionId, vm.SelectedEcu!.EcuId, "P0300", CancellationToken.None);

        vm.SelectedRow = row;
        await vm.ReadFreezeFrameCommand.ExecuteAsync();

        Assert.Equal(expected.Data?.DtcCode, vm.FreezeFrameCode);
        Assert.Equal(expected.Data?.Values.Count ?? 0, vm.FreezeFrameRows.Count);
        if (expected.Data is not null)
        {
            Assert.Equal(
                expected.Data.Values.Select(v => v.ParameterId),
                vm.FreezeFrameRows.Select(r => r.ParameterId));
        }
    }

    [Fact]
    public async Task SelectingAnotherCode_ClearsTheFrameOfThePreviousOne()
    {
        var (_, vm) = await ReadDtcsAsync();
        vm.SelectedRow = vm.Rows[0];
        await vm.ReadFreezeFrameCommand.ExecuteAsync();

        vm.SelectedRow = vm.Rows[1];

        Assert.Empty(vm.FreezeFrameRows);
        Assert.Null(vm.FreezeFrameCode);
    }

    [Fact]
    public async Task ReadingTheCodesAgain_ClearsTheSelectionAndTheFrame()
    {
        var (_, vm) = await ReadDtcsAsync();
        vm.SelectedRow = vm.Rows[0];
        await vm.ReadFreezeFrameCommand.ExecuteAsync();

        await vm.ReadCommand.ExecuteAsync();

        Assert.Null(vm.SelectedRow);
        Assert.Empty(vm.FreezeFrameRows);
        Assert.Null(vm.FreezeFrameCode);
    }

    [Fact]
    public async Task WhenTheSessionEnds_TheSelectionAndTheFrameAreCleared()
    {
        var (h, vm) = await ReadDtcsAsync();
        vm.SelectedRow = vm.Rows[0];
        await vm.ReadFreezeFrameCommand.ExecuteAsync();

        h.Session.Clear();

        Assert.Null(vm.SelectedRow);
        Assert.Empty(vm.FreezeFrameRows);
        Assert.Null(vm.FreezeFrameCode);
    }

    [Fact]
    public async Task WhenTheConnectionIsLostBeforeReadingTheFrame_TheScreenReportsNotConnected_AndEndsTheSession()
    {
        var (h, vm) = await ReadDtcsAsync();
        vm.SelectedRow = vm.Rows[0];

        await h.Adapter.DisconnectAsync(CancellationToken.None);
        await vm.ReadFreezeFrameCommand.ExecuteAsync();

        Assert.Empty(vm.FreezeFrameRows);
        Assert.Null(vm.FreezeFrameCode);
        Assert.Equal("OpStatus_NotConnected", vm.StatusKey);
        Assert.False(h.Session.IsActive);
    }
}
