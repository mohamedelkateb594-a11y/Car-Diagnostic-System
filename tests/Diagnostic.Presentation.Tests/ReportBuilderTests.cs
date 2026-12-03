using Contracts;
using Diagnostic.Presentation.Reports;
using Xunit;

namespace Diagnostic.Presentation.Tests;

public class ReportBuilderTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 8, 30, 0, TimeSpan.Zero);

    private static string Identity(string key) => key;

    private static AppSession SessionWith(VehicleIdentity vehicle, bool simulated)
    {
        var session = new AppSession();
        session.SetSession(new DiagnosticSessionInfo(
            Guid.NewGuid(),
            vehicle,
            new AdapterInfo("a1", "Test adapter", "maker", "model", "1.0", new[] { "CAN", "ISO-TP" }),
            Now,
            simulated));
        return session;
    }

    [Fact]
    public void EveryValueIsHtmlEncoded()
    {
        var session = SessionWith(new VehicleIdentity("VIN1", "<b>Make</b>", "A&B", 2020, null, null), false);

        var html = ReportBuilder.BuildHtml(session, Identity, false, Now);

        Assert.Contains("&lt;b&gt;Make&lt;/b&gt;", html);
        Assert.Contains("A&amp;B", html);
        Assert.DoesNotContain("<b>Make</b>", html);
    }

    [Fact]
    public void ValuesThatWereNotRead_ShowAsUnknown_NotInvented()
    {
        var session = SessionWith(new VehicleIdentity(null, null, null, null, null, null), false);

        var html = ReportBuilder.BuildHtml(session, Identity, false, Now);

        Assert.Contains(ReportBuilder.Unknown, html);
        Assert.Contains("DashNoScan", html);
        Assert.DoesNotContain("RepSectionDtc", html);
    }

    [Fact]
    public void SimulationNote_IsPresentOnlyWhenTheSessionIsSimulated()
    {
        var vehicle = new VehicleIdentity("VIN1", null, null, null, null, null);

        Assert.Contains("SimulatedBadge", ReportBuilder.BuildHtml(SessionWith(vehicle, true), Identity, false, Now));
        Assert.DoesNotContain("SimulatedBadge", ReportBuilder.BuildHtml(SessionWith(vehicle, false), Identity, false, Now));
    }

    [Fact]
    public void DirectionFollowsTheLanguage()
    {
        var session = SessionWith(new VehicleIdentity("VIN1", null, null, null, null, null), false);

        Assert.Contains("dir=\"rtl\"", ReportBuilder.BuildHtml(session, Identity, true, Now));
        Assert.Contains("dir=\"ltr\"", ReportBuilder.BuildHtml(session, Identity, false, Now));
    }

    [Fact]
    public void WithoutASession_ReportsNotConnected_AndNoSections()
    {
        var html = ReportBuilder.BuildHtml(new AppSession(), Identity, false, Now);

        Assert.Contains("NotConnectedHint", html);
        Assert.DoesNotContain("RepSectionSession", html);
    }

    [Fact]
    public async Task AfterAScan_EveryEcuAndEveryDtcFromTheSessionAppears()
    {
        var harness = new Harness();
        await harness.ConnectAndScanAsync();

        var html = ReportBuilder.BuildHtml(harness.Session, Identity, false, Now);

        Assert.Contains("RepSectionScan", html);
        foreach (var ecu in harness.Session.LastScan)
        {
            Assert.Contains(System.Net.WebUtility.HtmlEncode(ecu.EcuId), html);
            foreach (var dtc in ecu.Dtcs)
            {
                Assert.Contains(System.Net.WebUtility.HtmlEncode(dtc.Code), html);
            }
        }
    }
}
