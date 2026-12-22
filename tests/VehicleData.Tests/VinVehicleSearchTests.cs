using System.Text;
using Contracts;
using VehicleData;

namespace VehicleData.Tests;

public sealed class VinVehicleSearchTests : IDisposable
{
    private static readonly CancellationToken Ct = CancellationToken.None;
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "vinsearch-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir))
            Directory.Delete(_dir, recursive: true);
    }

    private VehicleDataService Loaded()
    {
        var data = new VehicleDataService(Path.Combine(_dir, "defs.json"));
        var result = data.LoadOrSeed(RepoFiles.Find("data", "vehicle-definitions", "sources", "seed_data.json"));
        Assert.Equal(OperationStatus.Success, result.Status);
        return data;
    }

    // Invented TEST DATA: these WMIs are not really assigned to the given names.
    private static WmiRegistry Wmi(string manufacturer, params string[] codes)
    {
        if (codes.Length == 0)
            codes = ["1M8"];
        var rows = string.Join(",", codes.Select(code =>
            $$"""{"wmi":"{{code}}","manufacturer":"{{manufacturer}}","source":"test-src","retrieved_on":"2026-12-12"}"""));
        var json = """
            {"format_version":1,"data_version":1,
            "sources":[{"key":"test-src","title":"Invented","url":"https://example.invalid/wmi","license":"test only","verification":"sample_unverified","use":"data","reviewed_on":"2026-12-12"}],
            "wmi":[ROWS]}
            """.Replace("ROWS", rows);
        return WmiRegistry.Parse(Encoding.UTF8.GetBytes(json));
    }

    // Position 10 is the year code ('A' = 1980, 30-year cycle).
    private static string VinFor(int year, string wmi = "1M8") =>
        wmi + "GDM9AX" + "ABCDEFGHJKLMNPRSTVWXY123456789"[(year - 1980) % 30] + "P042788";

    [Fact]
    public async Task Vin_finds_variants_of_the_named_make_for_its_model_year()
    {
        var service = new VehicleSelectionService(Loaded(), Wmi("TOYOTA TEST CORPORATION"));
        var all = (await service.SearchVehiclesAsync("Toyota", null, null, null, Ct)).Data!;
        var target = all.First(v => v.YearFrom is >= 1980);

        var result = await service.SearchByVinAsync(VinFor(target.YearFrom!.Value), Ct, 2027);

        Assert.Equal(OperationStatus.Success, result.Status);
        Assert.Contains(result.Data!.Candidates, v => v.DefinitionId == target.DefinitionId);
        Assert.All(result.Data.Candidates, v => Assert.Equal("Toyota", v.Make));
        Assert.All(result.Data.Candidates, v => Assert.Equal(0.4, v.Confidence));
    }

    [Fact]
    public async Task A_variant_matching_several_candidate_years_is_listed_once()
    {
        // With latestYear 2060 the year code of 2019 also means 2049; open-ended variants match both.
        var service = new VehicleSelectionService(Loaded(), Wmi("TOYOTA TEST CORPORATION"));

        var result = await service.SearchByVinAsync(VinFor(2019), Ct, 2060);

        var ids = result.Data!.Candidates.Select(v => v.DefinitionId).ToList();
        Assert.NotEmpty(ids);
        Assert.Equal(ids.Distinct().Count(), ids.Count);
    }

    [Fact]
    public async Task Two_wmis_of_one_manufacturer_find_the_same_variants()
    {
        var service = new VehicleSelectionService(Loaded(), Wmi("TOYOTA TEST CORPORATION", "1M8", "2M8"));

        var first = await service.SearchByVinAsync(VinFor(2019), Ct, 2027);
        var second = await service.SearchByVinAsync(VinFor(2019, "2M8"), Ct, 2027);

        Assert.NotEmpty(first.Data!.Candidates);
        Assert.Equal(
            first.Data.Candidates.Select(v => v.DefinitionId),
            second.Data!.Candidates.Select(v => v.DefinitionId));
    }

    [Theory]
    [InlineData("Unlisted Test Maker")]
    [InlineData("TOYOTALIKE")]
    public async Task An_unmatched_manufacturer_gives_no_candidates(string manufacturer)
    {
        var service = new VehicleSelectionService(Loaded(), Wmi(manufacturer));

        var result = await service.SearchByVinAsync(VinFor(2019), Ct, 2027);

        Assert.Equal(OperationStatus.Success, result.Status);
        Assert.Equal(manufacturer, result.Data!.Lookup.Manufacturer?.Manufacturer);
        Assert.Empty(result.Data.Candidates);
    }

    [Fact]
    public async Task An_unknown_wmi_in_the_shipped_table_names_no_manufacturer()
    {
        var shipped = WmiRegistry.LoadFile(RepoFiles.Find("data", "vin", "vin_sources.json"));
        var service = new VehicleSelectionService(Loaded(), shipped);

        var result = await service.SearchByVinAsync(VinFor(2019, "ZZZ"), Ct, 2027);

        Assert.Equal(OperationStatus.Success, result.Status);
        Assert.True(result.Data!.Lookup.ManufacturerTableLoaded);
        Assert.Null(result.Data.Lookup.Manufacturer);
        Assert.Empty(result.Data.Candidates);
    }

    [Fact]
    public async Task Without_a_wmi_table_nothing_is_guessed()
    {
        var result = await new VehicleSelectionService(Loaded()).SearchByVinAsync(VinFor(2019), Ct, 2027);

        Assert.Equal(OperationStatus.Success, result.Status);
        Assert.Empty(result.Data!.Candidates);
        Assert.False(result.Data.Lookup.ManufacturerTableLoaded);
    }

    [Fact]
    public async Task Bad_vin_and_missing_data_are_reported()
    {
        var notLoaded = new VehicleSelectionService(new VehicleDataService(Path.Combine(_dir, "none.json")));

        Assert.Equal("INVALID_VIN", (await notLoaded.SearchByVinAsync("SHORT", Ct)).ErrorCode);
        Assert.Equal("DATA_NOT_LOADED", (await notLoaded.SearchByVinAsync(VinFor(2019), Ct)).ErrorCode);
    }
}
