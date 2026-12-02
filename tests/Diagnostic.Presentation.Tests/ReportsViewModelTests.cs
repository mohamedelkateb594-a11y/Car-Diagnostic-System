using Contracts;
using Diagnostic.Presentation.Reports;
using Diagnostic.Presentation.ViewModels;
using Xunit;

namespace Diagnostic.Presentation.Tests;

public class ReportsViewModelTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 8, 30, 0, TimeSpan.Zero);

    private sealed class FakeFiles : IReportFileService
    {
        public string? PathToReturn { get; set; }

        public bool ThrowOnWrite { get; set; }

        public string? SuggestedName { get; private set; }

        public string? WrittenPath { get; private set; }

        public string? WrittenContent { get; private set; }

        public string? PickSavePath(string suggestedFileName)
        {
            SuggestedName = suggestedFileName;
            return PathToReturn;
        }

        public void Write(string path, string content)
        {
            if (ThrowOnWrite)
            {
                throw new IOException("disk full");
            }

            WrittenPath = path;
            WrittenContent = content;
        }
    }

    private static ReportsViewModel Create(AppSession session, FakeFiles files)
        => new(session, files, key => key, () => false, () => Now);

    private static void Connect(AppSession session)
        => session.SetSession(new DiagnosticSessionInfo(
            Guid.NewGuid(),
            new VehicleIdentity("VIN1", null, null, null, null, null),
            new AdapterInfo("a1", "Test adapter", "m", "m", "1", Array.Empty<string>()),
            Now,
            true));

    [Fact]
    public void SaveIsDisabledUntilASessionIsActive_ThenEnabled()
    {
        var session = new AppSession();
        var vm = Create(session, new FakeFiles());
        var raised = 0;
        vm.SaveCommand.CanExecuteChanged += (_, _) => raised++;

        Assert.False(vm.SaveCommand.CanExecute(null));

        Connect(session);

        Assert.True(vm.SaveCommand.CanExecute(null));
        Assert.True(raised > 0);
    }

    [Fact]
    public void Saving_WritesTheReportToThePickedPath_AndReportsIt()
    {
        var session = new AppSession();
        Connect(session);
        var files = new FakeFiles { PathToReturn = "C:\\reports\\r.html" };
        var vm = Create(session, files);

        vm.SaveCommand.Execute(null);

        Assert.Equal("diagnostic-report-20261201-0830.html", files.SuggestedName);
        Assert.Equal("C:\\reports\\r.html", files.WrittenPath);
        Assert.Contains("VIN1", files.WrittenContent);
        Assert.Equal("RepSaved", vm.StatusKey);
        Assert.Equal("C:\\reports\\r.html", vm.StatusDetail);
    }

    [Fact]
    public void CancellingTheDialog_WritesNothing()
    {
        var session = new AppSession();
        Connect(session);
        var files = new FakeFiles { PathToReturn = null };
        var vm = Create(session, files);

        vm.SaveCommand.Execute(null);

        Assert.Null(files.WrittenPath);
        Assert.Equal("RepCancelled", vm.StatusKey);
    }

    [Fact]
    public void AWriteFailure_IsReported_NotThrown()
    {
        var session = new AppSession();
        Connect(session);
        var files = new FakeFiles { PathToReturn = "C:\\r.html", ThrowOnWrite = true };
        var vm = Create(session, files);

        vm.SaveCommand.Execute(null);

        Assert.Equal("RepFailed", vm.StatusKey);
        Assert.Equal("disk full", vm.StatusDetail);
    }
}
