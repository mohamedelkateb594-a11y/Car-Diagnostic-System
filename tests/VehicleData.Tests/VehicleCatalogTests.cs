using Contracts;
using VehicleData;

namespace VehicleData.Tests;

public sealed class VehicleCatalogTests
{
    private static readonly CancellationToken Ct = CancellationToken.None;

    // Invented TEST DATA, not real vehicles.
    private static readonly FakeReader Reader = new(
        Row("v:1", "Zeta", "One", 2018, 2020, "E2"),
        Row("v:2", "Zeta", "One", 2020, null, "E1"),
        Row("v:3", "Zeta", "Two", null, null, null),
        Row("v:4", "Alpha", "Solo", 2015, 2015, null));

    [Fact]
    public async Task Makes_and_models_are_distinct_and_sorted()
    {
        Assert.Equal(new[] { "Alpha", "Zeta" }, await Reader.GetMakesAsync(Ct));
        Assert.Equal(new[] { "One", "Two" }, await Reader.GetModelsAsync("Zeta", Ct));
    }

    [Fact]
    public async Task Years_merge_ranges_newest_first_and_open_end_stops_at_latest_year()
    {
        Assert.Equal(new[] { 2022, 2021, 2020, 2019, 2018 }, await Reader.GetYearsAsync("Zeta", "One", 2022, Ct));
        Assert.Empty(await Reader.GetYearsAsync("Zeta", "Two", 2022, Ct));
    }

    [Fact]
    public async Task Engines_follow_the_selected_year_and_skip_unknown()
    {
        Assert.Equal(new[] { "E1", "E2" }, await Reader.GetEnginesAsync("Zeta", "One", 2020, Ct));
        Assert.Equal(new[] { "E1" }, await Reader.GetEnginesAsync("Zeta", "One", 2021, Ct));
        Assert.Empty(await Reader.GetEnginesAsync("Alpha", "Solo", 2015, Ct));
    }

    [Fact]
    public async Task Blank_selection_is_rejected_instead_of_matching_everything()
    {
        await Assert.ThrowsAsync<ArgumentException>(() => Reader.GetModelsAsync(" ", Ct));
        await Assert.ThrowsAsync<ArgumentException>(() => Reader.GetYearsAsync("Zeta", "", null, Ct));
    }

    [Fact]
    public async Task Every_catalog_choice_from_the_real_seed_leads_to_a_vehicle()
    {
        var repo = JsonVehicleDefinitionRepository.Load(SeedPath());
        var makes = await repo.GetMakesAsync(Ct);
        Assert.Contains("Toyota", makes);

        foreach (var make in makes)
        foreach (var model in await repo.GetModelsAsync(make, Ct))
        foreach (var year in await repo.GetYearsAsync(make, model, 2027, Ct))
        {
            Assert.NotEmpty(await repo.SearchAsync(make, model, year, null, Ct));
            foreach (var engine in await repo.GetEnginesAsync(make, model, year, Ct))
                Assert.NotEmpty(await repo.SearchAsync(make, model, year, engine, Ct));
        }
    }

    private static string SeedPath()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, "data", "vehicle-definitions", "sources", "seed_data.json");
            if (File.Exists(candidate)) return candidate;
            dir = dir.Parent;
        }
        throw new FileNotFoundException("seed_data.json not found above " + AppContext.BaseDirectory);
    }

    private static VehicleVariantInfo Row(
        string id, string make, string model, int? from, int? to, string? engine) =>
        new(id, make, model, from, to, engine, null, 1.0, MatchBasis.MakeModel, "test",
            VerificationLevel.SampleUnverified);

    private sealed class FakeReader(params VehicleVariantInfo[] rows) : IVehicleDefinitionReader
    {
        public Task<IReadOnlyList<VehicleVariantInfo>> SearchAsync(
            string? make, string? model, int? year, string? engine, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<VehicleVariantInfo>>(rows
                .Where(r => make is null || r.Make == make)
                .Where(r => model is null || r.Model == model)
                .Where(r => year is null || (r.YearFrom <= year && (r.YearTo is null || r.YearTo >= year)))
                .Where(r => engine is null || r.Engine == engine)
                .ToList());

        public Task<IReadOnlyList<VehicleVariantInfo>> FindByVinAsync(string vin, CancellationToken ct) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<EcuInfo>> GetEcusAsync(string vehicleDefinitionId, CancellationToken ct) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<ParameterInfo>> GetParametersAsync(string ecuDefinitionId, CancellationToken ct) =>
            throw new NotSupportedException();

        public Task<DataSourceRecord?> GetSourceAsync(string sourceId, CancellationToken ct) =>
            throw new NotSupportedException();

        public Task<DtcRecord?> FindDtcAsync(string code, string? make, CancellationToken ct) =>
            throw new NotSupportedException();
    }
}
