using System.Text;
using Contracts;
using VehicleData;

namespace VehicleData.Tests;

public sealed class VehicleSelectionServiceTests : IDisposable
{
    private static readonly CancellationToken Ct = CancellationToken.None;
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "vsel-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir))
            Directory.Delete(_dir, recursive: true);
    }

    private VehicleDataService NotLoaded() => new(Path.Combine(_dir, "defs.json"));

    private VehicleDataService Loaded()
    {
        var data = NotLoaded();
        var result = data.LoadOrSeed(RepoFiles.Find("data", "vehicle-definitions", "sources", "seed_data.json"));
        Assert.Equal(OperationStatus.Success, result.Status);
        return data;
    }

    [Fact]
    public async Task Before_data_is_loaded_queries_report_DATA_NOT_LOADED_and_nothing_throws()
    {
        var service = new VehicleSelectionService(NotLoaded());

        var makes = await service.GetMakesAsync(Ct);

        Assert.Equal(OperationStatus.Failed, makes.Status);
        Assert.Equal("DATA_NOT_LOADED", makes.ErrorCode);
        Assert.Equal("DATA_NOT_LOADED", service.SearchDtcs("P0").ErrorCode);
        Assert.Equal("DATA_NOT_LOADED", (await service.SearchVehiclesAsync("Toyota", null, null, null, Ct)).ErrorCode);
    }

    [Fact]
    public async Task The_selection_chain_works_on_the_real_seed()
    {
        var service = new VehicleSelectionService(Loaded());

        var makes = await service.GetMakesAsync(Ct);
        Assert.Equal(OperationStatus.Success, makes.Status);
        Assert.Contains("Toyota", makes.Data!);

        var models = (await service.GetModelsAsync("Toyota", Ct)).Data!;
        Assert.NotEmpty(models);

        var years = (await service.GetYearsAsync("Toyota", models[0], Ct)).Data!;
        Assert.NotEmpty(years);

        var engines = await service.GetEnginesAsync("Toyota", models[0], years[0], Ct);
        Assert.Equal(OperationStatus.Success, engines.Status);

        var found = await service.SearchVehiclesAsync("Toyota", models[0], years[0], null, Ct);
        Assert.NotEmpty(found.Data!);
    }

    [Fact]
    public async Task Bad_arguments_return_INVALID_ARGUMENT()
    {
        var service = new VehicleSelectionService(Loaded());

        Assert.Equal("INVALID_ARGUMENT", (await service.GetModelsAsync(" ", Ct)).ErrorCode);
        Assert.Equal("INVALID_ARGUMENT", (await service.GetYearsAsync("Toyota", null, Ct)).ErrorCode);
        Assert.Equal("INVALID_ARGUMENT", (await service.GetEnginesAsync("Toyota", "X", 1800, Ct)).ErrorCode);
        Assert.Equal("INVALID_ARGUMENT", service.SearchDtcs("P0", 0).ErrorCode);
    }

    [Fact]
    public void Dtc_search_returns_definitions()
    {
        var service = new VehicleSelectionService(Loaded());

        var result = service.SearchDtcs("p0300");

        Assert.Equal(OperationStatus.Success, result.Status);
        Assert.Contains(result.Data!, r => r.Code == "P0300");
    }

    [Fact]
    public void Vin_without_a_wmi_table_gives_structure_and_years_but_no_manufacturer()
    {
        var service = new VehicleSelectionService(NotLoaded());

        var result = service.DecodeVin("1M8GDM9AXKP042788", 2027);

        Assert.Equal(OperationStatus.Success, result.Status);
        Assert.False(result.Data!.ManufacturerTableLoaded);
        Assert.Null(result.Data.Manufacturer);
        Assert.Equal(new[] { 2019, 1989 }, result.Data.Vin.ModelYearCandidates);
    }

    [Fact]
    public void Vin_with_a_wmi_table_names_the_manufacturer_only_when_a_row_exists()
    {
        // Invented TEST DATA, not a real manufacturer.
        const string json = """
            {"format_version":1,"data_version":1,
            "sources":[{"key":"test-src","title":"Invented","url":"https://example.invalid/wmi","license":"test only","verification":"sample_unverified","use":"data","reviewed_on":"2026-12-12"}],
            "wmi":[{"wmi":"1M8","manufacturer":"Test Maker","source":"test-src","retrieved_on":"2026-12-12"}]}
            """;
        var service = new VehicleSelectionService(NotLoaded(), WmiRegistry.Parse(Encoding.UTF8.GetBytes(json)));

        var known = service.DecodeVin("1M8GDM9AXKP042788", 2027).Data!;
        var unknown = service.DecodeVin("11111111111111111", 2027).Data!;

        Assert.True(known.ManufacturerTableLoaded);
        Assert.Equal("Test Maker", known.Manufacturer?.Manufacturer);
        Assert.True(unknown.ManufacturerTableLoaded);
        Assert.Null(unknown.Manufacturer);
    }

    [Fact]
    public void A_malformed_vin_returns_INVALID_VIN()
    {
        var result = new VehicleSelectionService(NotLoaded()).DecodeVin("TOO-SHORT");

        Assert.Equal(OperationStatus.Failed, result.Status);
        Assert.Equal("INVALID_VIN", result.ErrorCode);
    }
}
