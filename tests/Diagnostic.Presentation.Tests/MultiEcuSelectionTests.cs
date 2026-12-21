using Contracts;
using Diagnostic.Presentation.ViewModels;

namespace Diagnostic.Presentation.Tests;

/// <summary>One ECU is selected for the whole session: picked on any screen, it is picked on all of them.</summary>
public sealed class MultiEcuSelectionTests
{
    private static EcuScanResult Ecu(string id, string name, EcuScanStatus status = EcuScanStatus.Responded)
        => new(id, name, status, Array.Empty<DtcRecord>(), null);

    [Fact]
    public void TheFirstEcuThatResponded_IsSelected_AndEcusThatDidNotRespondAreSkipped()
    {
        var h = new Harness();
        var dtc = new DtcViewModel(h.Diagnostics, h.Session);

        h.Session.SetScan(new[]
        {
            Ecu("dead", "Dead ECU", EcuScanStatus.NoResponse),
            Ecu("a", "Engine"),
            Ecu("b", "Gearbox"),
        });

        Assert.Equal("a", h.Session.SelectedEcuId);
        Assert.Equal("a", dtc.SelectedEcu?.EcuId);
        Assert.Equal(new[] { "a", "b" }, dtc.AvailableEcus.Select(ecu => ecu.EcuId).ToArray());
    }

    [Fact]
    public void PickingAnEcuOnOneScreen_PicksItOnTheOthers()
    {
        var h = new Harness();
        var first = new DtcViewModel(h.Diagnostics, h.Session);
        var second = new DtcViewModel(h.Diagnostics, h.Session);
        h.Session.SetScan(new[] { Ecu("a", "Engine"), Ecu("b", "Gearbox") });

        first.SelectedEcu = first.AvailableEcus.Single(ecu => ecu.EcuId == "b");

        Assert.Equal("b", h.Session.SelectedEcuId);
        Assert.Equal("b", second.SelectedEcu?.EcuId);
    }

    [Fact]
    public void ARescan_KeepsTheSelectedEcuWhileItStillResponds_AndOtherwiseFallsToTheFirst()
    {
        var h = new Harness();
        var first = new DtcViewModel(h.Diagnostics, h.Session);
        var second = new DtcViewModel(h.Diagnostics, h.Session);
        h.Session.SetScan(new[] { Ecu("a", "Engine"), Ecu("b", "Gearbox") });
        first.SelectedEcu = first.AvailableEcus.Single(ecu => ecu.EcuId == "b");

        h.Session.SetScan(new[] { Ecu("a", "Engine"), Ecu("b", "Gearbox"), Ecu("c", "ABS") });
        Assert.Equal("b", h.Session.SelectedEcuId);
        Assert.Equal("b", first.SelectedEcu?.EcuId);
        Assert.Equal("b", second.SelectedEcu?.EcuId);

        h.Session.SetScan(new[] { Ecu("a", "Engine"), Ecu("b", "Gearbox", EcuScanStatus.NoResponse), Ecu("c", "ABS") });
        Assert.Equal("a", h.Session.SelectedEcuId);
        Assert.Equal("a", first.SelectedEcu?.EcuId);
        Assert.Equal("a", second.SelectedEcu?.EcuId);
    }

    [Fact]
    public void AnUnknownOrSilentEcuCannotBeSelected_AndNothingChanges()
    {
        var h = new Harness();
        h.Session.SetScan(new[] { Ecu("a", "Engine"), Ecu("dead", "Dead ECU", EcuScanStatus.NoResponse) });

        Assert.False(h.Session.SelectEcu("dead"));
        Assert.False(h.Session.SelectEcu("nope"));
        Assert.Equal("a", h.Session.SelectedEcuId);
    }

    [Fact]
    public async Task ChoosingARowInTheScanList_SelectsThatEcuOnTheOtherScreens()
    {
        var h = new Harness();
        await h.ConnectAndScanAsync();
        var dtc = new DtcViewModel(h.Diagnostics, h.Session);
        var scan = new ScanViewModel(h.Diagnostics, h.Session);
        await scan.RunCommand.ExecuteAsync();
        Assert.True(scan.HasRows);

        // The list shows the selection the other screens already have.
        Assert.Equal(h.Session.SelectedEcuId, scan.SelectedRow?.EcuId);
        Assert.True(scan.HasSelectedEcu);

        var target = scan.Rows.Last(row => row.StatusKey == "EcuStatus_Responded");
        scan.SelectedRow = target;

        Assert.Equal(target.EcuId, h.Session.SelectedEcuId);
        Assert.Equal(target.EcuId, dtc.SelectedEcu?.EcuId);
        Assert.Contains(target.EcuId, scan.SelectedEcuText);
    }

    [Fact]
    public void AnEcuThatDidNotRespondCannotBeChosenInTheScanList()
    {
        var h = new Harness();
        var scan = new ScanViewModel(h.Diagnostics, h.Session);
        h.Session.SetScan(new[] { Ecu("a", "Engine"), Ecu("dead", "Dead ECU", EcuScanStatus.NoResponse) });

        scan.SelectedRow = new EcuRow("dead", "Dead ECU", "EcuStatus_NoResponse", 0, null);

        Assert.Equal("a", h.Session.SelectedEcuId);
        Assert.Equal("ScanNotSelectable", scan.StatusKey);
    }

    [Fact]
    public async Task EndingTheSession_ClearsTheSelectionEverywhere()
    {
        var h = new Harness();
        await h.ConnectAndScanAsync();
        var dtc = new DtcViewModel(h.Diagnostics, h.Session);
        var scan = new ScanViewModel(h.Diagnostics, h.Session);
        await scan.RunCommand.ExecuteAsync();
        Assert.NotNull(h.Session.SelectedEcuId);

        h.Session.Clear();

        Assert.Null(h.Session.SelectedEcuId);
        Assert.Null(dtc.SelectedEcu);
        Assert.Null(scan.SelectedRow);
        Assert.False(scan.HasSelectedEcu);
    }
}
