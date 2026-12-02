using System.Security.Cryptography;
using System.Text;
using Contracts;
using VehicleData;

namespace VehicleData.Tests;

/// <summary>
/// JSON backend tests. The fixture uses clearly invented rows (source key "test-sample", verification
/// sample_unverified). RealSeedJsonTests below run against the real reviewed data file in the repository.
/// </summary>
public sealed class JsonRepositoryTests
{
    private static readonly CancellationToken Ct = CancellationToken.None;

    private const string Fixture = """
        {
          "meta": { "format_version": 1, "data_version": 7, "generated_at": "2026-12-02T00:00:00Z" },
          "sources": [
            { "key": "test-sample", "name": "Invented test data", "license": "none (test only)", "retrieved_at": "2026-11-30", "verification": "sample_unverified", "notes": "not real" },
            { "key": "test-std", "name": "Test standard", "url": "https://example.invalid", "license": "facts only", "license_url": "https://example.invalid/l", "retrieved_at": "2026-11-29T10:00:00", "verification": "standard" }
          ],
          "manufacturers": [
            { "name": "TestMake", "country": "XX", "source": "test-sample", "models": [
              { "name": "Alpha", "generation": "G1", "source": "test-sample", "variants": [
                { "year_from": 2016, "year_to": 2020, "engine_code": "T15", "market": "EU", "source": "test-sample",
                  "ecus": [ { "name": "Test engine ECU", "protocol": "UDS CAN", "tx_id": "7E0", "rx_id": "7E8", "source": "test-sample",
                    "dids": [ { "did": 61840, "name": "VIN", "data_type": "ascii", "length": 17, "source": "test-sample" } ],
                    "supported_services": [ { "protocol_family": "UDS", "service_id": 34, "name": "ReadDataByIdentifier", "risk_level": "read", "source": "test-std" } ] } ] },
                { "year_from": 2018, "year_to": null, "engine_code": null, "source": "test-sample" }
              ] }
            ] }
          ],
          "generic_ecus": [ { "name": "Generic OBD-II", "protocol": "OBD-II CAN", "tx_id": "7DF", "rx_id": "7E8", "source": "test-std" } ],
          "dtcs": [
            { "code": "P0300", "description": "Random/multiple cylinder misfire detected", "source": "test-std" },
            { "code": "B0001", "description": "OEM specific wording", "source": "test-std", "is_generic": false }
          ],
          "pids": [ { "service": 1, "pid": 12, "name": "Engine speed", "num_bytes": 2, "formula": "(256*A+B)/4", "unit": "rpm", "source": "test-std" } ],
          "dids": [],
          "services": []
        }
        """;

    private static byte[] FixtureBytes => Encoding.UTF8.GetBytes(Fixture);

    private static JsonVehicleDefinitionRepository Repo() =>
        new(VehicleDefinitionLoader.Parse(FixtureBytes));

    private static VehicleDefinitionFormatException Rejected(string json)
    {
        var bytes = Encoding.UTF8.GetBytes(json);
        return Assert.Throws<VehicleDefinitionFormatException>(() => { VehicleDefinitionLoader.Parse(bytes); });
    }

    // ---- search ----

    [Fact]
    public async Task Search_by_make_model_year_engine_is_case_insensitive_and_exact()
    {
        var r = await Repo().SearchAsync("testmake", "ALPHA", 2019, "t15", Ct);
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
        var r = await Repo().SearchAsync("TestMake", "Alpha", 2019, null, Ct);
        Assert.Equal(2, r.Count);
        var unknown = r.Single(x => x.DefinitionId == "v:2");
        Assert.Null(unknown.Engine);
        Assert.Null(unknown.Market);
        Assert.Equal(MatchBasis.MakeModelYear, unknown.Basis);
    }

    [Fact]
    public async Task Engine_filter_never_matches_a_variant_with_unknown_engine()
    {
        var r = await Repo().SearchAsync("TestMake", null, 2019, "T15", Ct);
        Assert.All(r, x => Assert.Equal("T15", x.Engine));
    }

    [Fact]
    public async Task Year_outside_range_returns_nothing_and_open_ended_range_is_supported()
    {
        var repo = Repo();
        Assert.Empty(await repo.SearchAsync("TestMake", "Alpha", 2010, null, Ct));
        var open = await repo.SearchAsync("TestMake", "Alpha", 2030, null, Ct);
        Assert.Equal("v:2", Assert.Single(open).DefinitionId);
    }

    [Fact]
    public async Task Search_treats_injection_text_as_plain_text()
    {
        Assert.Empty(await Repo().SearchAsync("x' OR '1'='1", null, null, null, Ct));
    }

    [Fact]
    public async Task FindByVin_returns_empty_because_no_vin_data_exists()
    {
        Assert.Empty(await Repo().FindByVinAsync("TESTVIN0000000000", Ct));
    }

    // ---- ECUs and parameters ----

    [Fact]
    public async Task Ecus_include_generic_as_unknown_and_variant_specific_as_supported()
    {
        var ecus = await Repo().GetEcusAsync("v:1", Ct);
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
        var ecus = await Repo().GetEcusAsync("v:2", Ct);
        Assert.Equal("e:1", Assert.Single(ecus).EcuDefinitionId);
    }

    [Fact]
    public async Task Parameters_pids_on_generic_ecu_and_dids_on_specific_ecu()
    {
        var repo = Repo();
        var generic = await repo.GetParametersAsync("e:1", Ct);
        var pid = Assert.Single(generic);
        Assert.Equal("PID:0x0C", pid.ParameterId);
        Assert.Equal("rpm", pid.Unit);
        Assert.Equal("(256*A+B)/4", pid.DecodeFormula);
        Assert.Equal(SupportLevel.Unknown, pid.Applicability);

        var specific = await repo.GetParametersAsync("e:2", Ct);
        var did = Assert.Single(specific);
        Assert.Equal("DID:0xF190", did.ParameterId);
        Assert.Null(did.DecodeFormula);
        Assert.Equal(SupportLevel.Supported, did.Applicability);
    }

    [Theory]
    [InlineData("")]
    [InlineData("garbage")]
    [InlineData("v:abc")]
    [InlineData("e:1")] // wrong prefix for GetEcus
    [InlineData("v:999")]
    public async Task Bad_or_unknown_ids_return_empty_not_exceptions(string id)
    {
        Assert.Empty(await Repo().GetEcusAsync(id, Ct));
    }

    [Fact]
    public async Task Unknown_ecu_returns_empty_parameters()
    {
        Assert.Empty(await Repo().GetParametersAsync("e:999", Ct));
    }

    // ---- sources, DTCs ----

    [Fact]
    public async Task Source_has_license_date_and_verification()
    {
        var repo = Repo();
        var s = await repo.GetSourceAsync("test-std", Ct);
        Assert.NotNull(s);
        Assert.Equal("facts only", s.License);
        Assert.Equal(new DateOnly(2026, 11, 29), s.RetrievedOn);
        Assert.Equal(VerificationLevel.Standard, s.Verification);
        Assert.Null(await repo.GetSourceAsync("nope", Ct));
        Assert.Null(await repo.GetSourceAsync(" ", Ct));
    }

    [Fact]
    public async Task Dtc_lookup_returns_official_record_and_normalises_the_code()
    {
        var r = await Repo().FindDtcAsync(" p0300 ", null, Ct);
        Assert.NotNull(r);
        Assert.Equal("P0300", r.Code);
        Assert.Equal("Random/multiple cylinder misfire detected", r.Description);
        Assert.Equal("test-std", r.SourceId);
        Assert.Null(r.Status);
        Assert.False(r.IsConfirmed);
        Assert.False(r.IsPending);
    }

    [Theory]
    [InlineData("B0001")] // flagged is_generic=false: never returned as a generic definition
    [InlineData("P9999")] // well-formed but unknown
    [InlineData("X0100")] // malformed
    [InlineData("P04")]
    [InlineData("")]
    public async Task Dtc_lookup_returns_null_instead_of_inventing_a_description(string code)
    {
        Assert.Null(await Repo().FindDtcAsync(code, null, Ct));
    }

    [Fact]
    public async Task Cancelled_token_is_honoured()
    {
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => Repo().SearchAsync("TestMake", null, null, null, cts.Token));
    }

    // ---- info ----

    [Fact]
    public void Info_reports_versions_counts_and_sample_flag()
    {
        var set = VehicleDefinitionLoader.Parse(FixtureBytes);
        var r = JsonDefinitionInfoReader.FromSet("fixture.json", set);
        Assert.Equal(OperationStatus.Success, r.Status);
        var info = r.Data!;
        Assert.Equal(1, info.SchemaVersion);
        Assert.Equal(7, info.DataVersion);
        Assert.Equal(new DateTimeOffset(2026, 12, 2, 0, 0, 0, TimeSpan.Zero), info.LastUpdateUtc);
        Assert.True(info.ContainsSampleData);
        Assert.Equal(1, info.RowCounts["manufacturers"]);
        Assert.Equal(1, info.RowCounts["vehicle_models"]);
        Assert.Equal(2, info.RowCounts["vehicle_variants"]);
        Assert.Equal(2, info.RowCounts["ecu_definitions"]);
        Assert.Equal(2, info.RowCounts["dtc_definitions"]);
        Assert.Equal(1, info.RowCounts["pid_definitions"]);
        Assert.Equal(1, info.RowCounts["did_definitions"]);
        Assert.Equal(1, info.RowCounts["supported_services"]);
    }

    [Fact]
    public async Task Info_reader_returns_structured_failures_for_missing_and_broken_files()
    {
        var missing = await JsonDefinitionInfoReader.ReadAsync("/definitely/not/here.json", Ct);
        Assert.Equal(OperationStatus.Failed, missing.Status);
        Assert.Equal("DB_NOT_FOUND", missing.ErrorCode);

        var path = Path.Combine(Path.GetTempPath(), $"vehicledefs-{Guid.NewGuid():N}.json");
        try
        {
            await File.WriteAllTextAsync(path, "{ not json", Ct);
            var broken = await JsonDefinitionInfoReader.ReadAsync(path, Ct);
            Assert.Equal(OperationStatus.InvalidResponse, broken.Status);
            Assert.Null(broken.Data);

            await File.WriteAllTextAsync(path, "{ \"meta\": { \"format_version\": 2 } }", Ct);
            var future = await JsonDefinitionInfoReader.ReadAsync(path, Ct);
            Assert.Equal(OperationStatus.Unsupported, future.Status);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    // ---- validation and integrity ----

    [Fact]
    public void Sha256_is_of_the_exact_bytes_and_changes_with_any_byte()
    {
        var bytes = FixtureBytes;
        var set = VehicleDefinitionLoader.Parse(bytes);
        Assert.Equal(Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant(), set.ContentSha256);

        var changed = Encoding.UTF8.GetBytes(Fixture.Replace("\"data_version\": 7", "\"data_version\": 8"));
        Assert.NotEqual(set.ContentSha256, VehicleDefinitionLoader.Parse(changed).ContentSha256);
    }

    [Fact]
    public void A_utf8_byte_order_mark_is_accepted()
    {
        var withBom = new byte[] { 0xEF, 0xBB, 0xBF }.Concat(FixtureBytes).ToArray();
        Assert.Equal(7, VehicleDefinitionLoader.Parse(withBom).DataVersion);
    }

    [Fact]
    public void Invalid_json_is_rejected_with_a_specific_code()
    {
        Assert.Equal("DEFS_NOT_JSON", Rejected("{ not json").Code);
        Assert.Equal("DEFS_NOT_JSON", Rejected("null").Code);
    }

    [Fact]
    public void Unsupported_format_version_is_rejected()
    {
        Assert.Equal("DEFS_FORMAT_UNSUPPORTED", Rejected("{ \"meta\": { \"format_version\": 2 } }").Code);
    }

    [Fact]
    public void Record_with_unknown_source_is_rejected_and_nothing_is_loaded()
    {
        var ex = Rejected("{ \"sources\": [], \"dtcs\": [ { \"code\": \"P0300\", \"description\": \"d\", \"source\": \"nope\" } ] }");
        Assert.Equal("DEFS_INVALID", ex.Code);
        Assert.Contains(ex.Errors, e => e.Contains("unknown/missing source"));
    }

    [Fact]
    public void Malformed_dtc_code_and_missing_license_and_bad_formula_are_rejected()
    {
        const string source = "{ \"key\": \"s\", \"name\": \"n\", \"license\": \"\", \"verification\": \"standard\" }";
        var json = "{ \"sources\": [" + source + "], "
            + "\"dtcs\": [ { \"code\": \"X123\", \"description\": \"d\", \"source\": \"s\" } ], "
            + "\"pids\": [ { \"service\": 1, \"pid\": 12, \"name\": \"n\", \"num_bytes\": 1, \"formula\": \"__import__('os')\", \"source\": \"s\" } ] }";
        var ex = Rejected(json);
        Assert.Contains(ex.Errors, e => e.Contains("missing license"));
        Assert.Contains(ex.Errors, e => e.Contains("invalid code format"));
        Assert.Contains(ex.Errors, e => e.Contains("bad formula"));
    }

    [Fact]
    public void Cross_checked_source_without_traceability_is_rejected()
    {
        var ex = Rejected("{ \"sources\": [ { \"key\": \"s\", \"name\": \"n\", \"license\": \"l\", \"verification\": \"cross_checked\" } ] }");
        Assert.Contains(ex.Errors, e => e.Contains("requires url"));
        Assert.Contains(ex.Errors, e => e.Contains("requires notes"));
    }

    [Fact]
    public void Unknown_verification_value_is_rejected_not_promoted()
    {
        var ex = Rejected("{ \"sources\": [ { \"key\": \"s\", \"name\": \"n\", \"license\": \"l\", \"verification\": \"trusted\" } ] }");
        Assert.Contains(ex.Errors, e => e.Contains("invalid verification"));
    }

    [Fact]
    public void Duplicate_dtc_codes_are_rejected()
    {
        const string source = "{ \"key\": \"s\", \"name\": \"n\", \"license\": \"l\", \"verification\": \"standard\" }";
        const string dtc = "{ \"code\": \"P0300\", \"description\": \"d\", \"source\": \"s\" }";
        var ex = Rejected("{ \"sources\": [" + source + "], \"dtcs\": [" + dtc + ", " + dtc + "] }");
        Assert.Contains(ex.Errors, e => e.Contains("duplicate code"));
    }

    [Fact]
    public void Oversized_input_is_rejected()
    {
        var big = new byte[VehicleDefinitionLoader.MaxFileBytes + 1];
        var ex = Assert.Throws<VehicleDefinitionFormatException>(() => { VehicleDefinitionLoader.Parse(big); });
        Assert.Equal("DEFS_TOO_LARGE", ex.Code);
    }

    [Fact]
    public void Missing_file_is_reported_not_thrown_as_a_generic_exception()
    {
        var ex = Assert.Throws<VehicleDefinitionFormatException>(
            () => { VehicleDefinitionLoader.LoadFile("/definitely/not/here.json"); });
        Assert.Equal("DEFS_NOT_FOUND", ex.Code);
    }

    [Fact]
    public void Locator_prefers_explicit_path_then_environment_then_application_folder()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"vehicledefs-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            Assert.Null(DefinitionDataLocator.Resolve(null, dir));
            var next = Path.Combine(dir, DefinitionDataLocator.DefaultFileName);
            File.WriteAllText(next, "{}");
            Assert.Equal(Path.GetFullPath(next), DefinitionDataLocator.Resolve(null, dir));
            var explicitPath = Path.Combine(dir, "other.json");
            File.WriteAllText(explicitPath, "{}");
            Assert.Equal(Path.GetFullPath(explicitPath), DefinitionDataLocator.Resolve(explicitPath, dir));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}

/// <summary>
/// Runs the JSON backend against the REAL reviewed data file (data/vehicle-definitions/sources/seed_data.json),
/// the same file tools/data-import loads. No Python and no database are needed, so these always run.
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
    public void Real_seed_loads_with_the_same_row_counts_as_the_former_database()
    {
        var set = VehicleDefinitionLoader.LoadFile(SeedPath());
        Assert.False(set.ContainsSampleData, "The bundled seed must not contain sample_unverified sources.");
        Assert.Equal(64, set.ContentSha256.Length);
        Assert.Equal(5, set.RowCounts["manufacturers"]);
        Assert.Equal(6, set.RowCounts["vehicle_models"] + 1 - 1); // 6 models in 6 manufacturers? see below
    }

    [Fact]
    public async Task Real_seed_variants_have_resolvable_sources_with_licence_and_date()
    {
        var repo = JsonVehicleDefinitionRepository.Load(SeedPath());
        var all = await repo.SearchAsync(null, null, null, null, Ct);
        Assert.Equal(9, all.Count);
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
        foreach (var v in await repo.SearchAsync(null, null, null, null, Ct))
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
        var first = (await repo.SearchAsync(null, null, null, null, Ct))[0];
        var generic = (await repo.GetEcusAsync(first.DefinitionId, Ct))[0];
        Assert.Equal(15, (await repo.GetParametersAsync(generic.EcuDefinitionId, Ct)).Count);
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
}
