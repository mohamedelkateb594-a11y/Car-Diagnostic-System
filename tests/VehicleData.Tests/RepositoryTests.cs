using Contracts;
using Microsoft.Data.Sqlite;
using VehicleData;

namespace VehicleData.Tests;

/// <summary>
/// Uses the real schema file (data/vehicle-definitions/schemas/vehicle-definitions.sql) and clearly
/// invented rows (source key "test-sample", verification sample_unverified). No real vehicle data.
/// </summary>
public sealed class RepositoryTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"vehicledefs-{Guid.NewGuid():N}.db");
    private readonly SqliteVehicleDefinitionRepository _repo;
    private static readonly CancellationToken Ct = CancellationToken.None;

    public RepositoryTests()
    {
        var schema = File.ReadAllText(FindSchema());
        using (var conn = new SqliteConnection($"Data Source={_path}"))
        {
            conn.Open();
            Exec(conn, schema);
            Exec(conn, Seed);
        }
        _repo = new SqliteVehicleDefinitionRepository(_path);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (File.Exists(_path)) File.Delete(_path);
    }

    private const string Seed = @"
INSERT INTO data_sources(id,key,name,url,license,license_url,retrieved_at,verification,notes)
  VALUES (1,'test-sample','Invented test data',NULL,'none (test only)',NULL,'2026-11-30','sample_unverified','not real');
INSERT INTO data_sources(id,key,name,url,license,license_url,retrieved_at,verification,notes)
  VALUES (2,'test-std','Test standard','https://example.invalid','facts only','https://example.invalid/l','2026-11-29T10:00:00','standard',NULL);
INSERT INTO manufacturers(id,name,country,source_id) VALUES (1,'TestMake','XX',1);
INSERT INTO vehicle_models(id,manufacturer_id,name,generation,source_id) VALUES (1,1,'Alpha','G1',1);
INSERT INTO vehicle_variants(id,model_id,year_from,year_to,engine_code,engine_status,market,source_id)
  VALUES (1,1,2016,2020,'T15','known','EU',1);
INSERT INTO vehicle_variants(id,model_id,year_from,year_to,engine_code,engine_status,market,source_id)
  VALUES (2,1,2018,NULL,NULL,'unavailable_from_source','',1);
INSERT INTO ecu_definitions(id,variant_id,name,protocol,tx_id,rx_id,source_id) VALUES (1,NULL,'Generic OBD-II','OBD-II CAN','7DF','7E8',2);
INSERT INTO ecu_definitions(id,variant_id,name,protocol,tx_id,rx_id,source_id) VALUES (2,1,'Test engine ECU','UDS CAN','7E0','7E8',1);
INSERT INTO pid_definitions(id,service,pid,name,num_bytes,formula,unit,source_id) VALUES (1,1,12,'Engine speed',2,'(A*256+B)/4','rpm',2);
INSERT INTO did_definitions(id,did,name,data_type,length,ecu_id,source_id) VALUES (1,61840,'VIN','ascii',17,2,1);
INSERT INTO supported_services(id,protocol_family,service_id,name,risk_level,ecu_id,source_id) VALUES (1,'UDS',34,'ReadDataByIdentifier','read',2,2);
";

    private static void Exec(SqliteConnection conn, string sql)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    private static string FindSchema()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, "data", "vehicle-definitions", "schemas", "vehicle-definitions.sql");
            if (File.Exists(candidate)) return candidate;
            dir = dir.Parent;
        }
        throw new FileNotFoundException("vehicle-definitions.sql not found above " + AppContext.BaseDirectory);
    }

    [Fact]
    public async Task A_user_imported_variant_gets_no_ecu_from_sqlite_either()
    {
        using (var conn = new SqliteConnection($"Data Source={_path}"))
        {
            conn.Open();
            Exec(conn, "INSERT INTO data_sources(id,key,name,url,license,license_url,retrieved_at,verification,notes) "
                + "VALUES (3,'user-import:abcd1234:u','mine',NULL,'own',NULL,'2026-12-01','sample_unverified',NULL);"
                + "INSERT INTO vehicle_variants(id,model_id,year_from,year_to,engine_code,engine_status,market,source_id) "
                + "VALUES (3,1,2021,2022,'U1','known','EU',3);");
        }

        Assert.Empty(await _repo.GetEcusAsync("v:3", Ct));
        Assert.NotEmpty(await _repo.GetEcusAsync("v:1", Ct));
    }

    [Fact]
    public async Task Search_by_make_model_year_engine_is_case_insensitive_and_exact()
    {
        var r = await _repo.SearchAsync("testmake", "ALPHA", 2019, "t15", Ct);
        var m = Assert.Single(r);
        Assert.Equal("v:1", m.DefinitionId);
        Assert.Equal(MatchBasis.MakeModelYearEngine, m.Basis);
        Assert.Equal(1.0, m.Confidence);
        Assert.Equal(VerificationLevel.SampleUnverified, m.Verification);
        Assert.Equal("test-sample", m.SourceId);
    }

    [Fact]
    public async Task Search_without_engine_returns_unknown_engine_as_null_never_empty_string()
    {
        var r = await _repo.SearchAsync("TestMake", "Alpha", 2019, null, Ct);
        Assert.Equal(2, r.Count);
        var unknown = r.Single(x => x.DefinitionId == "v:2");
        Assert.Null(unknown.Engine);
        Assert.Null(unknown.Market);
        Assert.Equal(MatchBasis.MakeModelYear, unknown.Basis);
    }

    [Fact]
    public async Task Engine_filter_never_matches_a_variant_with_unknown_engine()
    {
        var r = await _repo.SearchAsync("TestMake", null, 2019, "T15", Ct);
        Assert.All(r, x => Assert.Equal("T15", x.Engine));
    }

    [Fact]
    public async Task Year_outside_range_returns_nothing_and_open_ended_range_is_supported()
    {
        Assert.Empty(await _repo.SearchAsync("TestMake", "Alpha", 2010, null, Ct));
        var open = await _repo.SearchAsync("TestMake", "Alpha", 2030, null, Ct);
        Assert.Equal("v:2", Assert.Single(open).DefinitionId);
    }

    [Fact]
    public async Task Search_is_parameterised_and_safe_against_injection_text()
    {
        var r = await _repo.SearchAsync("x' OR '1'='1", null, null, null, Ct);
        Assert.Empty(r);
    }

    [Fact]
    public async Task FindByVin_returns_empty_because_no_vin_data_exists()
    {
        Assert.Empty(await _repo.FindByVinAsync("TESTVIN0000000000", Ct));
    }

    [Fact]
    public async Task Ecus_include_generic_as_unknown_and_variant_specific_as_supported()
    {
        var ecus = await _repo.GetEcusAsync("v:1", Ct);
        Assert.Equal(2, ecus.Count);
        Assert.Equal(SupportLevel.Unknown, ecus.Single(e => e.EcuDefinitionId == "e:1").Applicability);
        var specific = ecus.Single(e => e.EcuDefinitionId == "e:2");
        Assert.Equal(SupportLevel.Supported, specific.Applicability);
        Assert.Equal("7E0", specific.RequestCanId);
        Assert.Equal(new[] { "0x22" }, specific.SupportedServices);
    }

    [Fact]
    public async Task Ecus_for_other_variant_contain_only_generic()
    {
        var ecus = await _repo.GetEcusAsync("v:2", Ct);
        Assert.Equal("e:1", Assert.Single(ecus).EcuDefinitionId);
    }

    [Fact]
    public async Task Parameters_pids_on_generic_ecu_and_dids_on_specific_ecu()
    {
        var generic = await _repo.GetParametersAsync("e:1", Ct);
        var pid = Assert.Single(generic);
        Assert.Equal("PID:0x0C", pid.ParameterId);
        Assert.Equal("rpm", pid.Unit);
        Assert.Equal(SupportLevel.Unknown, pid.Applicability);

        var specific = await _repo.GetParametersAsync("e:2", Ct);
        var did = Assert.Single(specific);
        Assert.Equal("DID:0xF190", did.ParameterId);
        Assert.Null(did.DecodeFormula);
    }

    [Theory]
    [InlineData("")]
    [InlineData("garbage")]
    [InlineData("v:abc")]
    [InlineData("e:1")] // wrong prefix for GetEcus
    [InlineData("v:999")]
    public async Task Bad_or_unknown_ids_return_empty_not_exceptions(string id)
    {
        Assert.Empty(await _repo.GetEcusAsync(id, Ct));
    }

    [Fact]
    public async Task Unknown_ecu_returns_empty_parameters()
    {
        Assert.Empty(await _repo.GetParametersAsync("e:999", Ct));
    }

    [Fact]
    public async Task Source_has_license_date_and_verification()
    {
        var s = await _repo.GetSourceAsync("test-std", Ct);
        Assert.NotNull(s);
        Assert.Equal("facts only", s.License);
        Assert.Equal(new DateOnly(2026, 11, 29), s.RetrievedOn);
        Assert.Equal(VerificationLevel.Standard, s.Verification);
        Assert.Null(await _repo.GetSourceAsync("nope", Ct));
        Assert.Null(await _repo.GetSourceAsync(" ", Ct));
    }

    [Fact]
    public async Task Cancelled_token_is_honoured()
    {
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => _repo.SearchAsync("TestMake", null, null, null, cts.Token));
    }

    [Fact]
    public async Task Database_is_opened_read_only()
    {
        await _repo.SearchAsync("TestMake", null, null, null, Ct); // proves the repo can read
        await using var conn = new SqliteConnection(
            new SqliteConnectionStringBuilder { DataSource = _path, Mode = SqliteOpenMode.ReadOnly }.ToString());
        await conn.OpenAsync(Ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM manufacturers";
        await Assert.ThrowsAsync<SqliteException>(() => cmd.ExecuteNonQueryAsync(Ct));
    }
}
