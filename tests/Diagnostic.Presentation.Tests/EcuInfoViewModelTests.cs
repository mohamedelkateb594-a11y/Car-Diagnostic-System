using Contracts;
using Diagnostic.Presentation.ViewModels;

namespace Diagnostic.Presentation.Tests;

public class EcuInfoViewModelTests
{
    [Fact]
    public async Task Read_ShowsOneRowPerEntry_EachWithItsOwnEngineStatus()
    {
        var h = new Harness();
        await h.ConnectAndScanAsync();
        var vm = new EcuInfoViewModel(h.Diagnostics, h.Session);

        await vm.ReadCommand.ExecuteAsync();

        Assert.NotEmpty(vm.Rows);
        Assert.All(vm.Rows, row =>
        {
            Assert.StartsWith("OpStatus_", row.StatusKey);
            Assert.StartsWith("EcuField_", row.FieldKey);
        });
        Assert.StartsWith("OpStatus_", vm.StatusKey);
    }

    [Fact]
    public async Task AnEntryWithoutAValue_ShowsADash_NeverADefault()
    {
        var h = new Harness();
        await h.ConnectAndScanAsync();
        var vm = new EcuInfoViewModel(h.Diagnostics, h.Session);

        await vm.ReadCommand.ExecuteAsync();

        var withoutValue = vm.Rows.Where(row =>
            row.Status is not (OperationStatus.Success or OperationStatus.PartialSuccess)).ToList();
        Assert.All(withoutValue, row => Assert.Equal(EcuInfoViewModel.NoValue, row.ValueText));
    }

    [Fact]
    public async Task TheSimulatedSedan_ReportsAtLeastOneValue()
    {
        var h = new Harness();
        await h.ConnectAndScanAsync();
        var vm = new EcuInfoViewModel(h.Diagnostics, h.Session);

        await vm.ReadCommand.ExecuteAsync();

        Assert.Contains(vm.Rows, row => row.ValueText != EcuInfoViewModel.NoValue);
    }

    [Fact]
    public void Read_IsDisabled_WithoutASession()
    {
        var h = new Harness();
        var vm = new EcuInfoViewModel(h.Diagnostics, h.Session);

        Assert.False(vm.ReadCommand.CanExecute(null));
    }
}
