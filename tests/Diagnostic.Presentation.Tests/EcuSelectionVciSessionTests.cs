using Contracts;
using Diagnostic.Presentation.ViewModels;

namespace Diagnostic.Presentation.Tests;

/// <summary>
/// ECU selection against how the VCI status screen (#50) drives the session: it calls <c>Session.Clear()</c> when the
/// link is lost or fails, and <c>Session.SetSession(info)</c> when the link is restored. Nothing about the old
/// connection may survive that, and the next scan must select an ECU again.
/// </summary>
public sealed class EcuSelectionVciSessionTests
{
    [Fact]
    public async Task WhenTheLinkIsLostAndRestored_NoStaleEcuSurvives_AndTheNextScanSelectsAgain()
    {
        var h = new Harness();
        await h.ConnectAndScanAsync();
        var dtc = new DtcViewModel(h.Diagnostics, h.Session);
        var scan = new ScanViewModel(h.Diagnostics, h.Session);
        await scan.RunCommand.ExecuteAsync();
        var info = h.Session.Info!;
        Assert.NotNull(h.Session.SelectedEcuId);
        Assert.NotNull(dtc.SelectedEcu);

        // What VciStatusViewModel does when the connection goes to Reconnecting or Failed.
        h.Session.Clear();

        Assert.Null(h.Session.SelectedEcuId);
        Assert.Null(dtc.SelectedEcu);
        Assert.Empty(dtc.AvailableEcus);
        Assert.False(scan.HasRows);
        Assert.False(scan.HasSelectedEcu);
        Assert.False(dtc.ReadCommand.CanExecute(null));

        // What it does when the connection is restored: a new session, with nothing scanned yet.
        h.Session.SetSession(info);

        Assert.Null(h.Session.SelectedEcuId);
        Assert.Empty(dtc.AvailableEcus);
        Assert.False(dtc.HasScan);
        Assert.False(scan.HasRows);

        var rescan = await h.Diagnostics.FullScanAsync(info.SessionId, CancellationToken.None);
        Assert.NotNull(rescan.Data);
        h.Session.SetScan(rescan.Data!);

        Assert.NotNull(h.Session.SelectedEcuId);
        Assert.Equal(h.Session.SelectedEcuId, dtc.SelectedEcu?.EcuId);
    }

    [Fact]
    public async Task ARestoredSession_DoesNotKeepTheEcuOfTheOldOne_EvenIfTheSameEcuRespondsAgain()
    {
        var h = new Harness();
        await h.ConnectAndScanAsync();
        var dtc = new DtcViewModel(h.Diagnostics, h.Session);
        var info = h.Session.Info!;
        var chosen = dtc.AvailableEcus.Last();
        dtc.SelectedEcu = chosen;
        Assert.Equal(chosen.EcuId, h.Session.SelectedEcuId);

        h.Session.Clear();
        h.Session.SetSession(info);
        var rescan = await h.Diagnostics.FullScanAsync(info.SessionId, CancellationToken.None);
        h.Session.SetScan(rescan.Data!);

        // The choice was made on a connection that no longer exists: the new session starts from the first ECU
        // that responded, not from the old selection.
        var firstResponded = rescan.Data!.First(ecu => ecu.Status == EcuScanStatus.Responded).EcuId;
        Assert.Equal(firstResponded, h.Session.SelectedEcuId);
        Assert.Equal(firstResponded, dtc.SelectedEcu?.EcuId);
    }

    [Fact]
    public async Task AnEcuThatGoesSilentAfterARescan_IsNoLongerSelectedOnAnyScreen()
    {
        var h = new Harness();
        await h.ConnectAndScanAsync();
        var first = new DtcViewModel(h.Diagnostics, h.Session);
        var second = new DtcViewModel(h.Diagnostics, h.Session);
        var scanned = h.Session.LastScan;
        var selectedId = h.Session.SelectedEcuId!;

        // The same ECUs, but the selected one no longer answers (as the simulated multi-ECU device does for one ECU).
        h.Session.SetScan(scanned
            .Select(ecu => ecu.EcuId == selectedId
                ? new EcuScanResult(ecu.EcuId, ecu.DisplayName, EcuScanStatus.NoResponse, Array.Empty<DtcRecord>(), null)
                : ecu)
            .ToList());

        Assert.NotEqual(selectedId, h.Session.SelectedEcuId);
        Assert.DoesNotContain(first.AvailableEcus, ecu => ecu.EcuId == selectedId);
        Assert.Equal(h.Session.SelectedEcuId, first.SelectedEcu?.EcuId);
        Assert.Equal(h.Session.SelectedEcuId, second.SelectedEcu?.EcuId);
    }
}
