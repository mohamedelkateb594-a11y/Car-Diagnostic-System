using System.Text;
using Contracts;
using Diagnostic.Presentation.ViewModels;
using VehicleData;

namespace Diagnostic.Presentation.Tests;

public sealed class VinSearchViewModelTests : IDisposable
{
    // Invented TEST DATA only. Not real vehicles or manufacturers.
    private const string Fixture = """
        {
          "meta": { "format_version": 1, "data_version": 1, "generated_at": "2026-12-02T00:00:00Z" },
          "sources": [
            { "key": "test-sample", "name": "Invented test data", "license": "none (test only)", "retrieved_at": "2026-11-30", "verification": "sample_unverified", "notes": "not real" }
          ],
          "manufacturers": [
            { "name": "TestMake", "country": "XX", "source": "test-sample", "models": [
              { "name": "Alpha", "generation": "G1", "source": "test-sample", "variants": [
                { "year_from": 2016, "year_to": 2020, "engine_code": "T15", "market": "EU", "source": "test-sample" },
                { "year_from": 2018, "year_to": null, "engine_code": null, "source": "test-sample" }
              ] }
            ] }
          ],
          "generic_ecus": [], "dtcs": [], "pids": [], "dids": [], "services": []
        }
        """;

    private const string Wmi = """
        {"format_version":1,"data_version":1,
        "sources":[{"key":"test-src","title":"Invented","url":"https://example.invalid/wmi","license":"test only","verification":"sample_unverified","use":"data","reviewed_on":"2026-12-12"}],
        "wmi":[{"wmi":"1M8","manufacturer":"TestMake Works","source":"test-src","retrieved_on":"2026-12-12"}]}
        """;

    private const string Vin2019 = "1M8GDM9AXKP042788";
    private const string Vin2016 = "1M8GDM9AXGP042788";
    private const string Vin2001 = "1M8GDM9AX1P042788";

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "vinui-" + Guid.NewGuid().ToString("N"));
    private readonly AppSession _session = new();

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, recursive: true);
        }
    }

    private async Task<VehicleSelectionViewModel> CreateAsync(
        bool withData = true,
        bool withWmi = true,
        Func<string?, CancellationToken, Task<OperationResult<VinVehicleSearch>>>? search = null)
    {
        Directory.CreateDirectory(_dir);
        var path = Path.Combine(_dir, Guid.NewGuid().ToString("N") + ".json");
        if (withData)
        {
            File.WriteAllText(path, Fixture);
        }

        var data = new VehicleDataService(path);
        var status = VehicleDataLoadStatus.From(data.Load(), data.Reader is not null);
        var registry = withWmi ? WmiRegistry.Parse(Encoding.UTF8.GetBytes(Wmi)) : null;
        var vm = new VehicleSelectionViewModel(
            new VehicleSelectionService(data, registry),
            data,
            status,
            new UpdateTrustStatus(false, 0, null, null),
            VinTableStatus.Failed("WMI_NOT_FOUND", "test"),
            session: _session,
            vinSearch: search);
        await vm.SettledAsync();
        return vm;
    }

    private static async Task SearchAsync(VehicleSelectionViewModel vm, string vin)
    {
        vm.VinText = vin;
        await vm.DecodeVinCommand.ExecuteAsync();
    }

    [Fact]
    public async Task SeveralCandidatesAndYears_AreListed_AndNothingIsSelectedOrAdopted()
    {
        var vm = await CreateAsync();

        await SearchAsync(vm, Vin2019);

        Assert.Equal(2, vm.VinCandidates.Count);
        Assert.Equal("VinSearch_ChooseOne", vm.VinSearchStateKey);
        Assert.True(vm.VinHasMultipleYears);
        Assert.Equal("TestMake Works", vm.VinManufacturerText);
        Assert.Contains(vm.VinCandidates, row => row.EngineText == VehicleSelectionViewModel.NoValue);
        Assert.Null(vm.SelectedVinCandidate);
        Assert.False(vm.ConfirmVinCandidateCommand.CanExecute(null));
        Assert.Null(_session.ReferenceVehicle);
    }

    [Fact]
    public async Task ASingleCandidate_StillNeedsConfirmation()
    {
        var vm = await CreateAsync();

        await SearchAsync(vm, Vin2016);

        var row = Assert.Single(vm.VinCandidates);
        Assert.Equal("VinSearch_ConfirmOne", vm.VinSearchStateKey);
        Assert.Null(vm.SelectedVinCandidate);
        Assert.Null(_session.ReferenceVehicle);

        vm.SelectedVinCandidate = row;
        await vm.ConfirmVinCandidateCommand.ExecuteAsync();

        Assert.Equal(row.Variant, _session.ReferenceVehicle);
        Assert.True(vm.HasConfirmedVin);

        _session.SetReferenceVehicle(null);
        Assert.False(vm.HasConfirmedVin);
    }

    [Theory]
    [InlineData("SHORT")]
    [InlineData("1M8GDM9AXKP04278I")]
    public async Task AnInvalidVin_IsNotSearched(string vin)
    {
        var calls = 0;
        var vm = await CreateAsync(search: (_, _) =>
        {
            calls++;
            throw new InvalidOperationException("must not be called");
        });

        await SearchAsync(vm, vin);

        Assert.Equal("VinSel_Invalid", vm.VinStateKey);
        Assert.Null(vm.VinSearchStateKey);
        Assert.Equal(0, calls);
    }

    [Theory]
    [InlineData("11111111111111111", true, "VinSearch_UnknownWmi")]
    [InlineData(Vin2019, false, "VinSearch_NoTable")]
    [InlineData(Vin2001, true, "VinSearch_NoResult")]
    public async Task WhenThereIsNoCandidate_TheReasonIsShown(string vin, bool withWmi, string expected)
    {
        var vm = await CreateAsync(withWmi: withWmi);

        await SearchAsync(vm, vin);

        Assert.Empty(vm.VinCandidates);
        Assert.Equal(expected, vm.VinSearchStateKey);
        Assert.False(vm.IsVinSearching);
    }

    [Fact]
    public async Task MissingData_IsReported()
    {
        var vm = await CreateAsync(withData: false);

        await SearchAsync(vm, Vin2019);

        Assert.Equal("Sel_DATA_NOT_LOADED", vm.VinSearchStateKey);
        Assert.Empty(vm.VinCandidates);
    }

    [Fact]
    public async Task AThrowingSearch_IsReportedAsFailed_AndCanBeRetried()
    {
        var vm = await CreateAsync(search: (_, _) => throw new InvalidOperationException("boom"));

        await SearchAsync(vm, Vin2019);

        Assert.Equal("VinSearch_Failed", vm.VinSearchStateKey);
        Assert.Equal("boom", vm.VinSearchDetail);
        Assert.False(vm.IsVinSearching);
        Assert.True(vm.DecodeVinCommand.CanExecute(null));
    }

    [Fact]
    public async Task Cancel_StopsARunningSearch()
    {
        var never = new TaskCompletionSource<OperationResult<VinVehicleSearch>>();
        var vm = await CreateAsync(search: (_, _) => never.Task);
        vm.VinText = Vin2019;

        var running = vm.DecodeVinCommand.ExecuteAsync();
        Assert.True(vm.IsVinSearching);
        Assert.Equal("VinSearch_Running", vm.VinSearchStateKey);
        Assert.False(vm.DecodeVinCommand.CanExecute(null));

        await vm.CancelVinSearchCommand.ExecuteAsync();
        await running;

        Assert.Equal("VinSearch_Cancelled", vm.VinSearchStateKey);
        Assert.False(vm.IsVinSearching);
        Assert.Empty(vm.VinCandidates);
        Assert.True(vm.DecodeVinCommand.CanExecute(null));
    }

    [Fact]
    public async Task EditingTheVinDuringASearch_DropsThatSearch()
    {
        var never = new TaskCompletionSource<OperationResult<VinVehicleSearch>>();
        var vm = await CreateAsync(search: (_, _) => never.Task);
        vm.VinText = Vin2019;
        var running = vm.DecodeVinCommand.ExecuteAsync();

        vm.VinText = Vin2016;
        await running;

        Assert.False(vm.IsVinSearching);
        Assert.Null(vm.VinSearchStateKey);
        Assert.Empty(vm.VinCandidates);
    }
}
