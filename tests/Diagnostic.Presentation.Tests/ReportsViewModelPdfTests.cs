using Contracts;
using Diagnostic.Presentation.Reports;
using Diagnostic.Presentation.ViewModels;
using Xunit;

namespace Diagnostic.Presentation.Tests;

public class ReportsViewModelPdfTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 8, 30, 0, TimeSpan.Zero);

    private sealed class FakeFiles : IReportFileService
    {
        public string? PdfPathToReturn { get; set; }

        public bool ThrowOnWriteBytes { get; set; }

        public string? SuggestedPdfName { get; private set; }

        public string? WrittenPath { get; private set; }

        public byte[]? WrittenBytes { get; private set; }

        public string? PickSavePath(string suggestedFileName) => null;

        public void Write(string path, string content)
        {
        }

        public string? PickPdfSavePath(string suggestedFileName)
        {
            SuggestedPdfName = suggestedFileName;
            return PdfPathToReturn;
        }

        public void WriteBytes(string path, byte[] content)
        {
            if (ThrowOnWriteBytes)
            {
                throw new IOException("disk full");
            }

            WrittenPath = path;
            WrittenBytes = content;
        }
    }

    private sealed class FakeRenderer : IReportPdfRenderer
    {
        public bool Fail { get; set; }

        public ReportModel? Model { get; private set; }

        public byte[] Render(ReportModel model)
        {
            Model = model;
            return Fail ? throw new PdfRenderException("no pages") : new byte[] { 1, 2, 3 };
        }
    }

    private static void Connect(AppSession session)
        => session.SetSession(new DiagnosticSessionInfo(
            Guid.NewGuid(),
            new VehicleIdentity("VIN1", null, null, null, null, null),
            new AdapterInfo("a1", "Test adapter", "m", "m", "1", Array.Empty<string>()),
            Now,
            true));

    private static ReportsViewModel Create(AppSession session, FakeFiles files, IReportPdfRenderer? pdf)
        => new(session, files, key => key, () => true, () => Now, pdf);

    [Fact]
    public void WithoutARenderer_PdfIsNotOffered_AndTheCommandStaysDisabled()
    {
        var session = new AppSession();
        Connect(session);
        var vm = Create(session, new FakeFiles(), null);

        Assert.False(vm.CanSavePdf);
        Assert.False(vm.SavePdfCommand.CanExecute(null));
    }

    [Fact]
    public void PdfIsDisabledUntilASessionIsActive_ThenEnabled()
    {
        var session = new AppSession();
        var vm = Create(session, new FakeFiles(), new FakeRenderer());
        var raised = 0;
        vm.SavePdfCommand.CanExecuteChanged += (_, _) => raised++;

        Assert.True(vm.CanSavePdf);
        Assert.False(vm.SavePdfCommand.CanExecute(null));

        Connect(session);

        Assert.True(vm.SavePdfCommand.CanExecute(null));
        Assert.True(raised > 0);
    }

    [Fact]
    public void SavingAPdf_RendersTheModelAndWritesTheBytesToThePickedPath()
    {
        var session = new AppSession();
        Connect(session);
        var files = new FakeFiles { PdfPathToReturn = "C:\\reports\\r.pdf" };
        var renderer = new FakeRenderer();
        var vm = Create(session, files, renderer);

        vm.SavePdfCommand.Execute(null);

        Assert.Equal("diagnostic-report-20261201-0830.pdf", files.SuggestedPdfName);
        Assert.Equal("C:\\reports\\r.pdf", files.WrittenPath);
        Assert.Equal(new byte[] { 1, 2, 3 }, files.WrittenBytes);
        Assert.True(renderer.Model!.IsRtl);
        Assert.Equal("RepSaved", vm.StatusKey);
        Assert.Equal("C:\\reports\\r.pdf", vm.StatusDetail);
    }

    [Fact]
    public void CancellingTheDialog_RendersAndWritesNothing()
    {
        var session = new AppSession();
        Connect(session);
        var files = new FakeFiles { PdfPathToReturn = null };
        var renderer = new FakeRenderer();
        var vm = Create(session, files, renderer);

        vm.SavePdfCommand.Execute(null);

        Assert.Null(renderer.Model);
        Assert.Null(files.WrittenBytes);
        Assert.Equal("RepCancelled", vm.StatusKey);
    }

    [Fact]
    public void ARenderFailure_IsReported_NotThrown_AndNothingIsWritten()
    {
        var session = new AppSession();
        Connect(session);
        var files = new FakeFiles { PdfPathToReturn = "C:\\r.pdf" };
        var vm = Create(session, files, new FakeRenderer { Fail = true });

        vm.SavePdfCommand.Execute(null);

        Assert.Null(files.WrittenBytes);
        Assert.Equal("RepFailed", vm.StatusKey);
        Assert.Equal("no pages", vm.StatusDetail);
    }

    [Fact]
    public void AWriteFailure_IsReported_NotThrown()
    {
        var session = new AppSession();
        Connect(session);
        var files = new FakeFiles { PdfPathToReturn = "C:\\r.pdf", ThrowOnWriteBytes = true };
        var vm = Create(session, files, new FakeRenderer());

        vm.SavePdfCommand.Execute(null);

        Assert.Equal("RepFailed", vm.StatusKey);
        Assert.Equal("disk full", vm.StatusDetail);
    }
}
