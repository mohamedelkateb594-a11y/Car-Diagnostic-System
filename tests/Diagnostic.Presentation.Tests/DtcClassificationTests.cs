using Contracts;
using Diagnostic.Presentation.ViewModels;

namespace Diagnostic.Presentation.Tests;

/// <summary>Classification of DTC rows by system and reported state, over the real engine and simulated adapter.</summary>
public sealed class DtcClassificationTests
{
    [Theory]
    [InlineData("P0300", "DtcSys_P")]
    [InlineData("p0171", "DtcSys_P")]
    [InlineData("B1234", "DtcSys_B")]
    [InlineData("C0035", "DtcSys_C")]
    [InlineData("U0100", "DtcSys_U")]
    [InlineData("X0000", "DtcSys_Unknown")]
    [InlineData("", "DtcSys_Unknown")]
    public void TheSystem_ComesOnlyFromTheFirstLetterOfTheCode(string code, string expectedKey)
    {
        var row = new DtcRow(code, null, "DtcNoDefinition", null, null, null, true, false);

        Assert.Equal(expectedKey, row.SystemKey);
    }

    [Theory]
    [InlineData(true, false, "DtcState_Stored")]
    [InlineData(false, true, "DtcState_Pending")]
    [InlineData(true, true, "DtcState_StoredPending")]
    [InlineData(false, false, "DtcState_Unknown")]
    public void TheState_IsWhatTheEcuReported_NeverAssumed(bool confirmed, bool pending, string expectedKey)
    {
        var row = new DtcRow("P0300", null, "DtcNoDefinition", null, null, null, confirmed, pending);

        Assert.Equal(expectedKey, row.StateKey);
    }

    [Fact]
    public async Task AfterReading_TheCountsMatchTheRowsTheEcuReported()
    {
        var h = new Harness();
        await h.ConnectAndScanAsync();
        var vm = new DtcViewModel(h.Diagnostics, h.Session);

        await vm.ReadCommand.ExecuteAsync();

        Assert.NotEmpty(vm.Rows);
        Assert.Equal(vm.Dtcs.Count(d => d.IsConfirmed), vm.StoredCount);
        Assert.Equal(vm.Dtcs.Count(d => d.IsPending), vm.PendingCount);
        Assert.All(vm.Rows, row =>
        {
            var record = vm.Dtcs.Single(d => d.Code == row.Code);
            Assert.Equal(record.IsConfirmed, row.IsConfirmed);
            Assert.Equal(record.IsPending, row.IsPending);
        });
    }

    [Fact]
    public async Task WhenTheSessionEnds_TheRowsAndCountsAreCleared()
    {
        var h = new Harness();
        await h.ConnectAndScanAsync();
        var vm = new DtcViewModel(h.Diagnostics, h.Session);
        await vm.ReadCommand.ExecuteAsync();
        Assert.NotEmpty(vm.Rows);

        h.Session.Clear();

        Assert.Empty(vm.Rows);
        Assert.Empty(vm.Dtcs);
        Assert.Equal(0, vm.StoredCount);
        Assert.Equal(0, vm.PendingCount);
    }

    [Fact]
    public async Task WhenTheConnectionIsLostBeforeReading_TheScreenReportsNotConnected_AndEndsTheSession()
    {
        var h = new Harness();
        await h.ConnectAndScanAsync();
        var vm = new DtcViewModel(h.Diagnostics, h.Session);

        await h.Adapter.DisconnectAsync(CancellationToken.None);
        await vm.ReadCommand.ExecuteAsync();

        Assert.Empty(vm.Rows);
        Assert.Equal(0, vm.StoredCount);
        Assert.Equal("OpStatus_NotConnected", vm.StatusKey);
        Assert.False(h.Session.IsActive);
    }
}
