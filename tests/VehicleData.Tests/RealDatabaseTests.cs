using Microsoft.Data.Sqlite;
using VehicleData;

namespace VehicleData.Tests;

/// <summary>
/// Integration with the REAL database built by tools/data-import from the reviewed datasets.
/// CI builds it and sets VEHICLE_DEFS_DB (and optionally REQUIRE_REAL_DB=1). Locally the test is skipped (visibly) when
/// no database is given; it fails if REQUIRE_REAL_DB=1 and the file is missing.
/// In the serial collection because it reads VEHICLE_DEFS_DB, which other tests temporarily change.
/// </summary>
[Collection(TestCollections.VehicleDefsEnvironment)]
public sealed class RealDatabaseTests
{
    private static readonly CancellationToken Ct = CancellationToken.None;

    private static string? RealDbPath()
    {
        var path = DefinitionDatabaseLocator.Resolve();
        if (path is not null) return path;
        if (Environment.GetEnvironmentVariable("REQUIRE_REAL_DB") == "1")
            Assert.Fail("REQUIRE_REAL_DB=1 but no database was found via VEHICLE_DEFS_DB.");
        Assert.Skip("No real database. Build one: cd tools/data-import && python3 -m vehicle_db init --db <file>; set VEHICLE_DEFS_DB.");
        return null;
    }

    [Fact]
    public async Task Real_database_has_supported_schema_reviewed_data_and_no_demo_data()
    {
        var path = RealDbPath()!;
        var r = await DefinitionDatabaseInfoReader.ReadAsync(path, Ct);
        Assert.Equal(Contracts.OperationStatus.Success, r.Status);
        var info = r.Data!;
        Assert.Equal(DefinitionDatabaseInfoReader.SupportedSchemaVersion, info.SchemaVersion);
        Assert.False(info.ContainsSampleData, "The bundled seed must not contain sample_unverified sources.");
        Assert.True(info.RowCounts["manufacturers"] > 0);
        Assert.True(info.RowCounts["vehicle_variants"] > 0);
        Assert.True(info.RowCounts["dtc_definitions"] > 0);
        Assert.True(info.RowCounts["pid_definitions"] > 0);
    }

    [Fact]
    public async Task Every_real_variant_has_a_resolvable_source_with_licence_and_is_not_demo()
    {
        var repo = new SqliteVehicleDefinitionRepository(RealDbPath()!);
        var all = await repo.SearchAsync(null, null, null, null, Ct);
        Assert.NotEmpty(all);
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
    public async Task Real_database_ecus_and_parameters_resolve_for_the_first_variant()
    {
        var repo = new SqliteVehicleDefinitionRepository(RealDbPath()!);
        var first = (await repo.SearchAsync(null, null, null, null, Ct))[0];
        var ecus = await repo.GetEcusAsync(first.DefinitionId, Ct);
        Assert.NotEmpty(ecus);
        foreach (var e in ecus)
        {
            Assert.NotNull(await repo.GetSourceAsync(e.SourceId, Ct));
            foreach (var p in await repo.GetParametersAsync(e.EcuDefinitionId, Ct))
                Assert.NotNull(await repo.GetSourceAsync(p.SourceId, Ct));
        }
    }
}
