using Contracts;
using Diagnostic.Presentation.Services;
using Diagnostic.Presentation.ViewModels;

namespace Diagnostic.Presentation.Tests;

/// <summary>Clearing codes from the DTC screen: confirmation, what is sent, what is shown, and every failure path.</summary>
public sealed class DtcClearTests
{
    private sealed class FakeClear : IDtcClearService
    {
        public int Calls { get; private set; }

        public bool? LastConfirmed { get; private set; }

        public OperationStatus Status { get; set; } = OperationStatus.Success;

        /// <summary>Runs inside the clear call, e.g. to drop the link while the request is "in flight".</summary>
        public Func<Task>? OnClear { get; set; }

        public async Task<OperationResult<bool>> ClearAsync(bool confirmed, CancellationToken cancellationToken)
        {
            Calls++;
            LastConfirmed = confirmed;
            if (OnClear is not null)
            {
                await OnClear();
            }

            return new OperationResult<bool>(
                Status, Status == OperationStatus.Success, null, null, DateTimeOffset.UtcNow, true);
        }
    }

    private sealed class FakeConfirmation : IConfirmationService
    {
        public bool Answer { get; set; } = true;

        public int Asked { get; private set; }

        public string? MessageKey { get; private set; }

        public string? TitleKey { get; private set; }

        public bool Confirm(string messageKey, string titleKey)
        {
            Asked++;
            MessageKey = messageKey;
            TitleKey = titleKey;
            return Answer;
        }
    }

    private static async Task<(Harness H, DtcViewModel Vm, FakeClear Clear, FakeConfirmation Confirm)> ReadDtcsAsync()
    {
        var h = new Harness();
        await h.ConnectAndScanAsync();
        var clear = new FakeClear();
        var confirm = new FakeConfirmation();
        var vm = new DtcViewModel(h.Diagnostics, h.Session, null, null, clear, confirm);
        await vm.ReadCommand.ExecuteAsync();
        Assert.NotEmpty(vm.Rows);
        return (h, vm, clear, confirm);
    }

    [Fact]
    public async Task WhenTheUserSaysNo_NothingIsSent_AndTheCodesStay()
    {
        var (_, vm, clear, confirm) = await ReadDtcsAsync();
        var before = vm.Rows.Select(r => r.Code).ToList();
        confirm.Answer = false;

        await vm.ClearCommand.ExecuteAsync();

        Assert.Equal(1, confirm.Asked);
        Assert.Equal(0, clear.Calls);
        Assert.Equal("DtcClearCancelled", vm.StatusKey);
        Assert.Equal(before, vm.Rows.Select(r => r.Code).ToList());
    }

    [Fact]
    public async Task TheQuestionAsked_UsesTheClearConfirmationAndTitleKeys()
    {
        var (_, vm, _, confirm) = await ReadDtcsAsync();

        await vm.ClearCommand.ExecuteAsync();

        Assert.Equal("DtcClearConfirm", confirm.MessageKey);
        Assert.Equal("DtcClearTitle", confirm.TitleKey);
    }

    [Fact]
    public async Task WhenTheUserSaysYes_ItIsSentConfirmedOnce_AndTheCodesAreReadAgain()
    {
        var (h, vm, clear, _) = await ReadDtcsAsync();
        // This fixture does not advertise a freeze frame by default; opt in to the real sample ECU response.
        h.Mock.Adapter.ResponseOverride = Adapters.Mock.SimulatedFreezeFrame.Sample.Respond;
        await vm.ReadAllFreezeFramesCommand.ExecuteAsync();
        Assert.True(vm.SavedFrameCount > 0);
        var codesBefore = vm.Rows.Count;

        await vm.ClearCommand.ExecuteAsync();

        Assert.Equal(1, clear.Calls);
        Assert.True(clear.LastConfirmed);
        Assert.True(h.Session.IsActive);
        Assert.Equal("DtcClearDone", vm.StatusKey);

        // The list is what the engine returns when asked again (the simulation has no clear, so the codes are still
        // there), the detail says how many, and what was saved before belongs to the old list.
        Assert.Equal(codesBefore, vm.Rows.Count);
        Assert.Equal(vm.Rows.Count.ToString(System.Globalization.CultureInfo.CurrentCulture), vm.StatusDetail);
        Assert.Equal(0, vm.SavedFrameCount);
        Assert.All(vm.Rows, row => Assert.False(row.HasFreezeFrame));
    }

    [Fact]
    public async Task WhenTheEngineCannotClear_TheScreenSaysSo_AndKeepsTheCodes()
    {
        var (_, vm, clear, _) = await ReadDtcsAsync();
        clear.Status = OperationStatus.Unsupported;
        var before = vm.Rows.Count;

        await vm.ClearCommand.ExecuteAsync();

        Assert.Equal(1, clear.Calls);
        Assert.Equal("DtcClearUnsupported", vm.StatusKey);
        Assert.Equal(before, vm.Rows.Count);
    }

    [Theory]
    [InlineData(OperationStatus.Timeout)]
    [InlineData(OperationStatus.Failed)]
    [InlineData(OperationStatus.TransportError)]
    [InlineData(OperationStatus.InvalidResponse)]
    public async Task WhenTheClearFails_TheEngineStatusIsShown_AndTheCodesAreNotReadAgainOrChanged(OperationStatus failure)
    {
        var (h, vm, clear, _) = await ReadDtcsAsync();
        clear.Status = failure;
        var before = vm.Rows.Select(r => r.Code).ToList();

        await vm.ClearCommand.ExecuteAsync();

        Assert.Equal($"OpStatus_{failure}", vm.StatusKey);
        Assert.True(h.Session.IsActive);
        Assert.Equal(before, vm.Rows.Select(r => r.Code).ToList());
    }

    [Fact]
    public async Task WhenTheLinkIsAlreadyLost_TheScreenReportsNotConnected_EndsTheSession_AndClearsTheList()
    {
        var (h, vm, clear, _) = await ReadDtcsAsync();
        clear.Status = OperationStatus.NotConnected;

        await vm.ClearCommand.ExecuteAsync();

        Assert.Equal("OpStatus_NotConnected", vm.StatusKey);
        Assert.False(h.Session.IsActive);
        Assert.Empty(vm.Rows);
    }

    [Fact]
    public async Task WhenTheLinkDropsRightAfterTheEcuAccepted_TheScreenNeverClaimsTheCodesWereRead()
    {
        var (h, vm, clear, _) = await ReadDtcsAsync();
        clear.OnClear = () => h.Adapter.DisconnectAsync(CancellationToken.None);

        await vm.ClearCommand.ExecuteAsync();

        Assert.Equal("OpStatus_NotConnected", vm.StatusKey);
        Assert.False(h.Session.IsActive);
        Assert.Empty(vm.Rows);
    }

    [Fact]
    public async Task TheClearCommand_NeedsCodesAnActiveSessionAndBothServices()
    {
        var h = new Harness();
        await h.ConnectAndScanAsync();
        var clear = new FakeClear();
        var confirm = new FakeConfirmation();

        var withoutServices = new DtcViewModel(h.Diagnostics, h.Session);
        await withoutServices.ReadCommand.ExecuteAsync();
        Assert.False(withoutServices.ClearCommand.CanExecute(null));

        var withoutConfirmation = new DtcViewModel(h.Diagnostics, h.Session, null, null, clear, null);
        await withoutConfirmation.ReadCommand.ExecuteAsync();
        Assert.False(withoutConfirmation.ClearCommand.CanExecute(null));

        var vm = new DtcViewModel(h.Diagnostics, h.Session, null, null, clear, confirm);
        Assert.False(vm.ClearCommand.CanExecute(null)); // no codes read yet: nothing is cleared blind

        await vm.ReadCommand.ExecuteAsync();
        Assert.True(vm.ClearCommand.CanExecute(null));

        h.Session.Clear();
        Assert.False(vm.ClearCommand.CanExecute(null));
    }
}
