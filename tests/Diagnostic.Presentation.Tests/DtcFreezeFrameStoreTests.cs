using System.ComponentModel;
using Contracts;
using Diagnostic.Presentation.ViewModels;

namespace Diagnostic.Presentation.Tests;

/// <summary>
/// Freeze frames saved per code for the session: reading one, reading all, restoring a saved one, the per-row
/// indicator, and what clears them. The truth for every comparison is the engine's own answer for that code.
/// </summary>
public sealed class DtcFreezeFrameStoreTests
{
    private static async Task<(Harness Harness, DtcViewModel Vm)> ReadDtcsAsync()
    {
        var h = new Harness();
        // These tests exercise the simulated sedan's stored frame; opt in to the sample responder explicitly.
        h.Mock.Adapter.ResponseOverride = Adapters.Mock.SimulatedFreezeFrame.Sample.Respond;
        await h.ConnectAndScanAsync();
        var vm = new DtcViewModel(h.Diagnostics, h.Session);
        await vm.ReadCommand.ExecuteAsync();
        Assert.NotEmpty(vm.Rows);
        return (h, vm);
    }

    /// <summary>What the engine itself returns for each listed code (only codes that have a frame).</summary>
    private static async Task<Dictionary<string, (string? Reported, string[] ParameterIds)>> EngineFramesAsync(
        Harness h, DtcViewModel vm)
    {
        var truth = new Dictionary<string, (string? Reported, string[] ParameterIds)>();
        foreach (var row in vm.Rows)
        {
            var result = await h.Diagnostics.ReadFreezeFrameAsync(
                h.Session.Info!.SessionId, vm.SelectedEcu!.EcuId, row.Code, CancellationToken.None);
            if (result.Data is not null)
            {
                truth[row.Code] = (result.Data.DtcCode, result.Data.Values.Select(v => v.ParameterId).ToArray());
            }
        }

        return truth;
    }

    [Fact]
    public async Task ReadingTheFrameOfOneCode_SavesItAndFlagsOnlyThatRow()
    {
        var (h, vm) = await ReadDtcsAsync();
        var truth = await EngineFramesAsync(h, vm);
        Assert.True(truth.ContainsKey("P0300"), "the simulated engine is expected to store a frame for P0300");

        vm.SelectedRow = vm.Rows.Single(r => r.Code == "P0300");
        await vm.ReadFreezeFrameCommand.ExecuteAsync();

        Assert.Equal(1, vm.SavedFrameCount);
        Assert.All(vm.Rows, row => Assert.Equal(row.Code == "P0300", row.HasFreezeFrame));
        Assert.Equal(truth["P0300"].Reported, vm.FreezeFrameCode);
        Assert.Equal(truth["P0300"].ParameterIds, vm.FreezeFrameRows.Select(r => r.ParameterId).ToArray());
    }

    [Fact]
    public async Task ASavedFrame_IsRestoredWhenTheCodeIsSelectedAgain_EvenAfterTheLinkIsLost()
    {
        var (h, vm) = await ReadDtcsAsync();
        var truth = await EngineFramesAsync(h, vm);
        Assert.True(truth.ContainsKey("P0300"));
        var first = vm.Rows.Single(r => r.Code == "P0300");
        var other = vm.Rows.First(r => r.Code != "P0300");

        vm.SelectedRow = first;
        await vm.ReadFreezeFrameCommand.ExecuteAsync();

        // The other code has no saved frame, so nothing is shown for it.
        vm.SelectedRow = other;
        Assert.Null(vm.FreezeFrameCode);
        Assert.Empty(vm.FreezeFrameRows);

        // Nothing can be asked of the ECU any more, so what comes back is the session's saved copy.
        await h.Adapter.DisconnectAsync(CancellationToken.None);
        vm.SelectedRow = first;

        Assert.Equal(truth["P0300"].Reported, vm.FreezeFrameCode);
        Assert.Equal(truth["P0300"].ParameterIds, vm.FreezeFrameRows.Select(r => r.ParameterId).ToArray());
    }

    [Fact]
    public async Task ReadingAllFrames_SavesEachOneUnderItsOwnCode_AndFlagsExactlyTheCodesThatHaveOne()
    {
        var (h, vm) = await ReadDtcsAsync();
        var truth = await EngineFramesAsync(h, vm);
        Assert.NotEmpty(truth);

        await vm.ReadAllFreezeFramesCommand.ExecuteAsync();

        Assert.Equal(truth.Count, vm.SavedFrameCount);
        foreach (var row in vm.Rows)
        {
            Assert.Equal(truth.ContainsKey(row.Code), row.HasFreezeFrame);

            vm.SelectedRow = row;
            if (truth.TryGetValue(row.Code, out var expected))
            {
                Assert.Equal(expected.Reported, vm.FreezeFrameCode);
                Assert.Equal(expected.ParameterIds, vm.FreezeFrameRows.Select(r => r.ParameterId).ToArray());
            }
            else
            {
                Assert.Null(vm.FreezeFrameCode);
                Assert.Empty(vm.FreezeFrameRows);
            }
        }

        Assert.Contains(vm.StatusKey, new[] { "DtcFramesDone", "DtcFramesPartial" });
        Assert.Equal($"{truth.Count} / {vm.Rows.Count}", vm.StatusDetail);
    }

    [Fact]
    public async Task ReadingAllFrames_RefreshesTheFrameShownForTheSelectedCode()
    {
        var (h, vm) = await ReadDtcsAsync();
        var truth = await EngineFramesAsync(h, vm);
        Assert.True(truth.ContainsKey("P0300"));
        vm.SelectedRow = vm.Rows.Single(r => r.Code == "P0300");

        await vm.ReadAllFreezeFramesCommand.ExecuteAsync();

        Assert.Equal(truth["P0300"].Reported, vm.FreezeFrameCode);
        Assert.NotEmpty(vm.FreezeFrameRows);
    }

    [Fact]
    public async Task WhenTheLinkIsLostWhileReadingAllFrames_ItStopsReportsNotConnectedAndClearsEverything()
    {
        var (h, vm) = await ReadDtcsAsync();

        await h.Adapter.DisconnectAsync(CancellationToken.None);
        await vm.ReadAllFreezeFramesCommand.ExecuteAsync();

        Assert.False(h.Session.IsActive);
        Assert.Equal("OpStatus_NotConnected", vm.StatusKey);
        Assert.Empty(vm.Rows);
        Assert.Equal(0, vm.SavedFrameCount);
        Assert.Null(vm.FreezeFrameCode);
    }

    [Fact]
    public async Task ReadingTheCodesAgain_DropsTheSavedFramesAndTheFlags()
    {
        var (_, vm) = await ReadDtcsAsync();
        await vm.ReadAllFreezeFramesCommand.ExecuteAsync();
        Assert.True(vm.SavedFrameCount > 0);

        await vm.ReadCommand.ExecuteAsync();

        Assert.Equal(0, vm.SavedFrameCount);
        Assert.All(vm.Rows, row => Assert.False(row.HasFreezeFrame));
        vm.SelectedRow = vm.Rows[0];
        Assert.Null(vm.FreezeFrameCode);
    }

    [Fact]
    public async Task WhenTheSessionEnds_TheSavedFramesAreGone()
    {
        var (h, vm) = await ReadDtcsAsync();
        await vm.ReadAllFreezeFramesCommand.ExecuteAsync();
        Assert.True(vm.SavedFrameCount > 0);

        h.Session.Clear();

        Assert.Equal(0, vm.SavedFrameCount);
        Assert.Empty(vm.Rows);
        Assert.Null(vm.SelectedRow);
        Assert.Null(vm.FreezeFrameCode);
    }

    [Fact]
    public async Task TheReadAllCommand_NeedsListedCodes()
    {
        var h = new Harness();
        await h.ConnectAndScanAsync();
        var vm = new DtcViewModel(h.Diagnostics, h.Session);

        Assert.False(vm.ReadAllFreezeFramesCommand.CanExecute(null));

        await vm.ReadCommand.ExecuteAsync();

        Assert.True(vm.ReadAllFreezeFramesCommand.CanExecute(null));
    }

    [Fact]
    public void TheSavedFrameFlag_RaisesPropertyChanged_ButIsNotPartOfTheRowsIdentity()
    {
        var a = new DtcRow("P0300", "d", null, "s", "k", "st", true, false);
        var b = new DtcRow("P0300", "d", null, "s", "k", "st", true, false);
        var raised = new List<string?>();
        ((INotifyPropertyChanged)a).PropertyChanged += (_, e) => raised.Add(e.PropertyName);

        a.HasFreezeFrame = true;
        a.HasFreezeFrame = true;

        Assert.Single(raised);
        Assert.Equal(nameof(DtcRow.HasFreezeFrame), raised[0]);
        Assert.Equal(b, a);
        Assert.Equal(b.GetHashCode(), a.GetHashCode());
    }
}
