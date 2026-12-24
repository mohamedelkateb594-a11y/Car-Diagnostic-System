using Contracts;
using VehicleData;

namespace VehicleData.Tests;

/// <summary>
/// Runs the JSON backend against the REAL reviewed data file (data/vehicle-definitions/sources/seed_data.json),
/// the same file tools/data-import loads. No Python and no database are needed, so these always run.
/// Expected counts equal the rows the SQLite import produced from the same file.
/// </summary>
public sealed class RealSeedJsonTests
{
    private static readonly CancellationToken Ct = CancellationToken.None;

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

    [Fact]
    public void Real_seed_loads_with_the_expected_row_counts_and_no_demo_data()
    {
        var set = VehicleDefinitionLoader.LoadFile(SeedPath());
        Assert.False(set.ContainsSampleData, "The bundled seed must not contain sample_unverified sources.");
        Assert.Equal(64, set.ContentSha256.Length);
        Assert.Equal(6, set.RowCounts["manufacturers"]);
        Assert.Equal(7, set.RowCounts["vehicle_models"]);
        Assert.Equal(12, set.RowCounts["vehicle_variants"]);
        Assert.Equal(3, set.RowCounts["ecu_definitions"]);
        Assert.Equal(26, set.RowCounts["dtc_definitions"]);
        Assert.Equal(15, set.RowCounts["pid_definitions"]);
        Assert.Equal(9, set.RowCounts["did_definitions"]);
        Assert.Equal(20, set.RowCounts["supported_services"]);
    }

    [Fact]
    public async Task Real_seed_variants_have_resolvable_sources_with_licence_and_date()
    {
        var repo = JsonVehicleDefinitionRepository.Load(SeedPath());
        var all = await repo.SearchAsync(null, null, null, null, Ct);
        Assert.Equal(12, all.Count);
        foreach (var v in all)
        {
            Assert.NotEqual(VerificationLevel.SampleUnverified, v.Verification);
            var src = await repo.GetSourceAsync(v.SourceId, Ct);
            Assert.NotNull(src);
            Assert.False(string.IsNullOrWhiteSpace(src.License));
            Assert.NotNull(src.RetrievedOn);
        }
    }

    [Fact]
    public async Task Real_seed_search_finds_a_known_vehicle()
    {
        var repo = JsonVehicleDefinitionRepository.Load(SeedPath());
        var r = await repo.SearchAsync("toyota", "corolla", 2021, "2zr-fxe", Ct);
        var m = Assert.Single(r);
        Assert.Equal("Toyota", m.Make);
        Assert.Null(m.YearTo); // E210 is still in production: open-ended
    }

    [Fact]
    public async Task Real_seed_ecus_and_parameters_resolve_for_every_variant()
    {
        var repo = JsonVehicleDefinitionRepository.Load(SeedPath());
        var variants = await repo.SearchAsync(null, null, null, null, Ct);
        foreach (var v in variants)
        {
            var ecus = await repo.GetEcusAsync(v.DefinitionId, Ct);
            Assert.Equal(3, ecus.Count); // three generic OBD-II ECUs in the seed
            foreach (var e in ecus)
            {
                Assert.NotNull(await repo.GetSourceAsync(e.SourceId, Ct));
                foreach (var p in await repo.GetParametersAsync(e.EcuDefinitionId, Ct))
                    Assert.NotNull(await repo.GetSourceAsync(p.SourceId, Ct));
            }
        }
        var firstEcus = await repo.GetEcusAsync(variants[0].DefinitionId, Ct);
        Assert.Equal(15, (await repo.GetParametersAsync(firstEcus[0].EcuDefinitionId, Ct)).Count);
    }

    [Fact]
    public async Task Real_seed_dtcs_generic_found_and_oem_specific_not_returned()
    {
        var repo = JsonVehicleDefinitionRepository.Load(SeedPath());
        var misfire = await repo.FindDtcAsync("P0300", null, Ct);
        Assert.NotNull(misfire);
        Assert.Equal("dtc-p0300", misfire.SourceId);
        Assert.Null(await repo.FindDtcAsync("B0001", null, Ct));
        Assert.Null(await repo.FindDtcAsync("C0035", null, Ct));
    }

    [Fact]
    public async Task Real_seed_info_reports_success_and_unversioned_data()
    {
        var r = await JsonDefinitionInfoReader.ReadAsync(SeedPath(), Ct);
        Assert.Equal(OperationStatus.Success, r.Status);
        Assert.Equal(VehicleDefinitionLoader.SupportedFormatVersion, r.Data!.SchemaVersion);
        Assert.Equal(0, r.Data.DataVersion); // the bundled seed carries no meta block
    }
}
