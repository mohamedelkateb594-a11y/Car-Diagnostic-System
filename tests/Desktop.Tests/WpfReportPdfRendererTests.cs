using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Diagnostic.Desktop.Services;
using Diagnostic.Presentation.Reports;
using Xunit;

namespace Desktop.Tests;

/// <summary>
/// Draws real reports with WPF and checks the PDF that comes out. WPF drawing needs an STA thread, so every render runs
/// on one the test starts itself.
/// </summary>
public class WpfReportPdfRendererTests
{
    private static T RunOnThread<T>(ApartmentState apartment, Func<T> work)
    {
        T result = default!;
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try
            {
                result = work();
            }
            catch (Exception ex)
            {
                error = ex;
            }
        });
        thread.SetApartmentState(apartment);
        thread.Start();
        thread.Join();
        if (error is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw();
        }

        return result;
    }

    private static ReportModel Model(bool rtl, int dtcRows)
    {
        var dtcs = new List<IReadOnlyList<string>>();
        for (var i = 0; i < dtcRows; i++)
        {
            dtcs.Add(new[]
            {
                rtl ? "وحدة المحرك" : "Engine ECU",
                "P" + (100 + i).ToString("D4", CultureInfo.InvariantCulture),
                rtl ? "وصف تجريبي للعطل" : "Sample description",
                "—",
            });
        }

        var sections = new List<ReportSection>
        {
            new(
                rtl ? "المركبة" : "Vehicle",
                null,
                new ReportTable(
                    Array.Empty<string>(),
                    new List<IReadOnlyList<string>> { new[] { "VIN", "WVWZZZ1JZXW000001" } },
                    true)),
            new(
                rtl ? "الأعطال" : "Trouble codes",
                null,
                new ReportTable(new[] { "ECU", "Code", "Description", "Status" }, dtcs)),
        };

        return new ReportModel(
            rtl ? "تقرير التشخيص" : "Diagnostic report",
            rtl,
            "SIMULATED",
            "Generated: 2026-12-01 08:30 UTC",
            null,
            sections);
    }

    private static int PageCount(byte[] pdf)
        => int.Parse(Regex.Match(Encoding.Latin1.GetString(pdf), @"/Count (\d+)").Groups[1].Value, CultureInfo.InvariantCulture);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ARealReport_BecomesAPdfWithAtLeastOnePage(bool rtl)
    {
        var pdf = RunOnThread(ApartmentState.STA, () => new WpfReportPdfRenderer().Render(Model(rtl, 3)));

        var text = Encoding.Latin1.GetString(pdf);
        Assert.StartsWith("%PDF-1.4", text);
        Assert.EndsWith("%%EOF\n", text);
        Assert.True(PageCount(pdf) >= 1);
        Assert.Contains("/Filter /DCTDecode", text);
    }

    [Fact]
    public void ALongReport_IsSplitOverSeveralPages()
    {
        var pdf = RunOnThread(ApartmentState.STA, () => new WpfReportPdfRenderer().Render(Model(false, 150)));

        Assert.True(PageCount(pdf) > 1);
    }

    [Fact]
    public void ANoticeOnlyReport_StillRenders()
    {
        var model = new ReportModel("Diagnostic report", false, null, "Generated: now", "Not connected.", Array.Empty<ReportSection>());

        var pdf = RunOnThread(ApartmentState.STA, () => new WpfReportPdfRenderer().Render(model));

        Assert.Equal(1, PageCount(pdf));
    }

    [Fact]
    public void OffTheUiThread_TheRendererRefusesWithAClearError()
    {
        var error = Assert.Throws<PdfRenderException>(
            () => RunOnThread(ApartmentState.MTA, () => new WpfReportPdfRenderer().Render(Model(false, 1))));

        Assert.Contains("user-interface thread", error.Message);
    }
}
