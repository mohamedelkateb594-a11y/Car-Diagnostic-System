using System.Net;
using Contracts;
using Diagnostic.Presentation.Reports;
using Xunit;

namespace Diagnostic.Presentation.Tests;

public class ReportModelBuilderTests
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
    public void WithoutASession_TheModelHasANoticeAndNoSections()
    {
        var model = ReportModelBuilder.Build(new AppSession(), Identity, false, Now);

        Assert.Equal("NotConnectedHint", model.Notice);
        Assert.Empty(model.Sections);
        Assert.Equal("RepGenerated: 2026-12-01 08:30 UTC", model.GeneratedText);
    }

    [Fact]
    public void TheSimulationBanner_IsPresentOnlyForASimulatedSession()
    {
        var vehicle = new VehicleIdentity("VIN1", null, null, null, null, null);

        Assert.Equal("SimulatedBadge", ReportModelBuilder.Build(SessionWith(vehicle, true), Identity, false, Now).Banner);
        Assert.Null(ReportModelBuilder.Build(SessionWith(vehicle, false), Identity, false, Now).Banner);
    }

    [Fact]
    public void ValuesThatWereNotRead_AreUnknown_NotInvented()
    {
        var model = ReportModelBuilder.Build(
            SessionWith(new VehicleIdentity(null, null, null, null, null, null), false), Identity, false, Now);

        var vehicle = model.Sections.Single(s => s.Heading == "RepSectionVehicle").Table!;
        Assert.All(vehicle.Rows, row => Assert.Equal(ReportBuilder.Unknown, row[1]));
        Assert.True(vehicle.FirstColumnIsLabel);
        Assert.Equal("DashNoScan", model.Sections.Single(s => s.Heading == "RepSectionScan").Text);
        Assert.DoesNotContain(model.Sections, s => s.Heading == "RepSectionDtc");
    }

    [Fact]
    public void TheDirection_FollowsTheLanguage()
    {
        var session = SessionWith(new VehicleIdentity("VIN1", null, null, null, null, null), false);

        Assert.True(ReportModelBuilder.Build(session, Identity, true, Now).IsRtl);
        Assert.False(ReportModelBuilder.Build(session, Identity, false, Now).IsRtl);
    }

    // Keeps the PDF model and the HTML report in step: nothing the PDF shows may be missing from the HTML.
    [Fact]
    public async Task EveryTextOfThePdfModel_AlsoAppearsInTheHtmlReport()
    {
        var harness = new Harness();
        await harness.ConnectAndScanAsync();

        var model = ReportModelBuilder.Build(harness.Session, Identity, false, Now);
        var html = ReportBuilder.BuildHtml(harness.Session, Identity, false, Now);

        Assert.NotEmpty(model.Sections);
        foreach (var section in model.Sections)
        {
            Assert.Contains(WebUtility.HtmlEncode(section.Heading), html);
            if (section.Text is not null)
            {
                Assert.Contains(WebUtility.HtmlEncode(section.Text), html);
            }

            if (section.Table is null)
            {
                continue;
            }

            foreach (var header in section.Table.Header)
            {
                Assert.Contains(WebUtility.HtmlEncode(header), html);
            }

            foreach (var cell in section.Table.Rows.SelectMany(row => row))
            {
                Assert.Contains(WebUtility.HtmlEncode(cell), html);
            }
        }
    }

    [Fact]
    public async Task AfterAScan_EveryEcuAndEveryDtcFromTheSessionIsInTheModel()
    {
        var harness = new Harness();
        await harness.ConnectAndScanAsync();

        var model = ReportModelBuilder.Build(harness.Session, Identity, false, Now);

        var scanCells = model.Sections.Single(s => s.Heading == "RepSectionScan").Table!.Rows.SelectMany(r => r).ToList();
        foreach (var ecu in harness.Session.LastScan)
        {
            Assert.Contains(ecu.EcuId, scanCells);
        }

        var dtcCodes = harness.Session.LastScan.SelectMany(ecu => ecu.Dtcs).Select(dtc => dtc.Code).ToList();
        if (dtcCodes.Count > 0)
        {
            var dtcCells = model.Sections.Single(s => s.Heading == "RepSectionDtc").Table!.Rows.SelectMany(r => r).ToList();
            foreach (var code in dtcCodes)
            {
                Assert.Contains(code, dtcCells);
            }
        }
    }
}
