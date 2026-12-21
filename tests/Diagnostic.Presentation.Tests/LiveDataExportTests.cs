using Diagnostic.Presentation.Services;
using Diagnostic.Presentation.ViewModels;

namespace Diagnostic.Presentation.Tests;

public class LiveDataExportTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 8, 30, 15, TimeSpan.Zero);

    private sealed class FakeExport : IExportFileService
    {
        public string? PathToReturn { get; set; }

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

    private static async Task<(LiveDataViewModel Vm, FakeExport Export)> CreateWithReadingsAsync(bool withExport = true)
    {
        var h = new Harness();
        await h.ConnectAndScanAsync();
        var export = new FakeExport { PathToReturn = "C:\\data\\live.csv" };
        var vm = new LiveDataViewModel(h.Diagnostics, h.Session, null, withExport ? export : null, () => Now);
        Assert.True(await vm.PollOnceAsync(CancellationToken.None));
        return (vm, export);
    }

    [Fact]
    public async Task WithoutAnExportService_TheButtonIsNotOffered_AndTheCommandStaysDisabled()
    {
        var (vm, _) = await CreateWithReadingsAsync(withExport: false);

        Assert.False(vm.CanExport);
        Assert.False(vm.ExportCsvCommand.CanExecute(null));
    }

    [Fact]
    public async Task ExportIsDisabledUntilAReadingExists_ThenEnabled()
    {
        var h = new Harness();
        await h.ConnectAndScanAsync();
        var vm = new LiveDataViewModel(h.Diagnostics, h.Session, null, new FakeExport(), () => Now);

        Assert.True(vm.CanExport);
        Assert.False(vm.ExportCsvCommand.CanExecute(null));

        await vm.PollOnceAsync(CancellationToken.None);

        Assert.True(vm.ExportCsvCommand.CanExecute(null));
    }

    [Fact]
    public async Task Export_WritesTheReadingsOnScreenToThePickedPath()
    {
        var (vm, export) = await CreateWithReadingsAsync();

        vm.ExportCsvCommand.Execute(null);

        Assert.Equal("live-data-20261201-083015.csv", export.SuggestedName);
        Assert.Equal("C:\\data\\live.csv", export.WrittenPath);
        Assert.Equal(LiveDataCsvBuilder.Build(vm.Series), export.WrittenText);
        Assert.Equal("LiveExportSaved", vm.StatusKey);
        Assert.Equal("C:\\data\\live.csv", vm.StatusDetail);
    }

    [Fact]
    public async Task TheExportedFile_MarksSimulatedReadings()
    {
        var (vm, export) = await CreateWithReadingsAsync();

        vm.ExportCsvCommand.Execute(null);

        Assert.True(vm.HasSimulatedData);
        Assert.Contains(",true\r\n", export.WrittenText);
    }

    [Fact]
    public async Task CancellingTheDialog_WritesNothing()
    {
        var (vm, export) = await CreateWithReadingsAsync();
        export.PathToReturn = null;

        vm.ExportCsvCommand.Execute(null);

        Assert.Null(export.WrittenText);
        Assert.Equal("LiveExportCancelled", vm.StatusKey);
    }

    [Fact]
    public async Task AWriteFailure_IsReported_NotThrown()
    {
        var (vm, export) = await CreateWithReadingsAsync();
        export.ThrowOnWrite = true;

        vm.ExportCsvCommand.Execute(null);

        Assert.Equal("LiveExportFailed", vm.StatusKey);
        Assert.Equal("disk full", vm.StatusDetail);
    }
}
