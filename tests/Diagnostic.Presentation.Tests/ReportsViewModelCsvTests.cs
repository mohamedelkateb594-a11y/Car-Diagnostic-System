using Contracts;
using Diagnostic.Presentation.Reports;
using Diagnostic.Presentation.Services;
using Diagnostic.Presentation.ViewModels;

namespace Diagnostic.Presentation.Tests;

public class ReportsViewModelCsvTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 8, 30, 15, TimeSpan.Zero);

    private sealed class NoFiles : IReportFileService
    {
        public string? PickSavePath(string suggestedFileName) => null;

        public void Write(string path, string content)
        {
        }
    }

    private sealed class FakeExport : IExportFileService
    {
        public string? PathToReturn { get; set; } = "C:\\data\\dtc.csv";

        public bool ThrowOnWrite { get; set; }

        public string? SuggestedName { get; private set; }

        public string? WrittenPath { get; private set; }

        public string? WrittenText { get; private set; }

        public string? PickCsvSavePath(string suggestedFileName)
        {
            SuggestedName = suggestedFileName;
            return PathToReturn;
        }

        public void WriteText(string path, string content)
        {
            if (ThrowOnWrite)
            {
                throw new IOException("disk full");
            }

            WrittenPath = path;
            WrittenText = content;
        }
    }

    private static ReportsViewModel Create(Harness h, IExportFileService? export)
        => new(h.Session, new NoFiles(), key => key, () => false, () => Now, null, export);

    [Fact]
    public async Task WithoutAnExportService_TheButtonIsNotOffered_AndTheCommandStaysDisabled()
    {
        var h = new Harness();
        await h.ConnectAndScanAsync();
        var vm = Create(h, null);

        Assert.False(vm.CanExportCsv);
        Assert.False(vm.ExportDtcCsvCommand.CanExecute(null));
    }

    [Fact]
    public void WithoutASession_ExportIsDisabled()
    {
        var h = new Harness();
        var vm = Create(h, new FakeExport());

        Assert.True(vm.CanExportCsv);
        Assert.False(vm.ExportDtcCsvCommand.CanExecute(null));
    }

    [Fact]
    public async Task ExportIsEnabledExactlyWhenTheLastScanFoundACode()
    {
        var h = new Harness();
        await h.ConnectAndScanAsync();
        var vm = Create(h, new FakeExport());

        var hasCodes = h.Session.LastScan.Any(ecu => ecu.Dtcs.Count > 0);

        Assert.Equal(hasCodes, vm.ExportDtcCsvCommand.CanExecute(null));
    }

    [Fact]
    public async Task Export_WritesTheCodesOfTheLastScanToThePickedPath()
    {
        var h = new Harness();
        await h.ConnectAndScanAsync();
        var export = new FakeExport();
        var vm = Create(h, export);

        vm.ExportDtcCsvCommand.Execute(null);

        Assert.Equal("dtc-20261201-083015.csv", export.SuggestedName);
        Assert.Equal("C:\\data\\dtc.csv", export.WrittenPath);
        Assert.Equal(DtcCsvBuilder.Build(h.Session.LastScan, h.Session.IsSimulated), export.WrittenText);
        Assert.Equal("LiveExportSaved", vm.StatusKey);
        Assert.Equal("C:\\data\\dtc.csv", vm.StatusDetail);
    }

    [Fact]
    public async Task CancellingTheDialog_WritesNothing()
    {
        var h = new Harness();
        await h.ConnectAndScanAsync();
        var export = new FakeExport { PathToReturn = null };
        var vm = Create(h, export);

        vm.ExportDtcCsvCommand.Execute(null);

        Assert.Null(export.WrittenText);
        Assert.Equal("LiveExportCancelled", vm.StatusKey);
    }

    [Fact]
    public async Task AWriteFailure_IsReported_NotThrown()
    {
        var h = new Harness();
        await h.ConnectAndScanAsync();
        var export = new FakeExport { ThrowOnWrite = true };
        var vm = Create(h, export);

        vm.ExportDtcCsvCommand.Execute(null);

        Assert.Equal("LiveExportFailed", vm.StatusKey);
        Assert.Equal("disk full", vm.StatusDetail);
    }
}
