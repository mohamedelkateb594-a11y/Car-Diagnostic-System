using Contracts;
using Microsoft.Data.Sqlite;
using VehicleData;

namespace VehicleData.Tests;

/// <summary>Checks the mapping to official src/Contracts types (DtcRecord, VehicleIdentity). Invented rows only.</summary>
public sealed class OfficialContractTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"vehicledefs-oc-{Guid.NewGuid():N}.db");
    private readonly SqliteVehicleDefinitionRepository _repo;
    private static readonly CancellationToken Ct = CancellationToken.None;

    public OfficialContractTests()
    {
        using (var conn = new SqliteConnection($"Data Source={_path}"))
        {
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = File.ReadAllText(FindSchema()) + Seed;
            cmd.ExecuteNonQuery();
        }
        _repo = new SqliteVehicleDefinitionRepository(_path);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (File.Exists(_path)) File.Delete(_path);
    }

    private const string Seed = @"
INSERT INTO data_sources(id,key,name,license,verification) VALUES (1,'test-sample','Invented test data','none (test only)','sample_unverified');
INSERT INTO manufacturers(id,name,source_id) VALUES (1,'TestMake',1);
INSERT INTO vehicle_models(id,manufacturer_id,name,generation,source_id) VALUES (1,1,'Alpha','G1',1);
INSERT INTO vehicle_variants(id,model_id,year_from,year_to,engine_code,engine_status,market,source_id)
  VALUES (1,1,2016,2020,'T15','known','EU',1);
INSERT INTO dtc_definitions(id,code,system,is_generic,manufacturer_id,description,source_id) VALUES (1,'P0300','P',1,NULL,'Test generic description',1);
INSERT INTO dtc_definitions(id,code,system,is_generic,manufacturer_id,description,source_id) VALUES (2,'P0300','P',0,1,'Test make-specific description',1);
INSERT INTO dtc_definitions(id,code,system,is_generic,manufacturer_id,description,source_id) VALUES (3,'P1234','P',0,1,'Only for TestMake',1);
";

    private static string FindSchema()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var c = Path.Combine(dir.FullName, "data", "vehicle-definitions", "schemas", "vehicle-definitions.sql");
            if (File.Exists(c)) return c;
            dir = dir.Parent;
        }
        throw new FileNotFoundException("vehicle-definitions.sql not found");
    }

    [Fact]
    public async Task Generic_dtc_is_returned_as_official_DtcRecord_with_source_and_no_vehicle_state()
    {
        DtcRecord? d = await _repo.FindDtcAsync("P0300", null, Ct);
        Assert.NotNull(d);
        Assert.Equal("P0300", d.Code);
        Assert.Equal("Test generic description", d.Description);
        Assert.Equal("test-sample", d.SourceId);
        Assert.Null(d.Status);
        Assert.Null(d.EcuId);
        Assert.False(d.IsConfirmed);
        Assert.False(d.IsPending);
    }

    [Fact]
    public async Task Manufacturer_specific_dtc_wins_over_generic_and_code_is_normalised()
    {
        var d = await _repo.FindDtcAsync(" p0300 ", "testmake", Ct);
        Assert.NotNull(d);
        Assert.Equal("P0300", d.Code);
        Assert.Equal("Test make-specific description", d.Description);
    }

    [Fact]
    public async Task Manufacturer_specific_dtc_is_not_returned_without_its_make()
    {
        Assert.Null(await _repo.FindDtcAsync("P1234", null, Ct));
        Assert.Null(await _repo.FindDtcAsync("P1234", "OtherMake", Ct));
        Assert.NotNull(await _repo.FindDtcAsync("P1234", "TestMake", Ct));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("X0300")]
    [InlineData("P03")]
    [InlineData("P030G")]
    [InlineData("P03000")]
    [InlineData("P9999")] // well-formed but no definition: null, never an invented text
    public async Task Malformed_or_unknown_codes_return_null(string code)
    {
        Assert.Null(await _repo.FindDtcAsync(code, null, Ct));
    }

    [Fact]
    public async Task Variant_maps_to_official_VehicleIdentity_without_vin()
    {
        var variant = Assert.Single(await _repo.SearchAsync("TestMake", "Alpha", 2019, "T15", Ct));
        VehicleIdentity id = variant.ToVehicleIdentity(modelYear: 2019);
        Assert.Null(id.Vin);
        Assert.Equal("TestMake", id.Make);
        Assert.Equal("Alpha", id.Model);
        Assert.Equal(2019, id.ModelYear);
        Assert.Equal("T15", id.Engine);
        Assert.Equal("EU", id.Market);
    }

    [Fact]
    public async Task Year_is_null_unless_given_and_must_lie_inside_the_range()
    {
        var variant = Assert.Single(await _repo.SearchAsync("TestMake", "Alpha", 2019, "T15", Ct));
        Assert.Null(variant.ToVehicleIdentity().ModelYear);
        Assert.Throws<ArgumentOutOfRangeException>(() => variant.ToVehicleIdentity(modelYear: 2030));
    }
}
