using VehicleData;

namespace VehicleData.Tests;

/// <summary>
/// Records how the SQLite database built from the reviewed sources differs from the JSON data the application reads.
/// Skipped without VEHICLE_DEFS_DB (CI sets it). See docs/vehicle-data/SQLITE_AUDIT.md.
/// </summary>
[Collection(TestCollections.VehicleDefsEnvironment)]
public sealed class SqliteJsonParityTests
{
    private static readonly CancellationToken Ct = CancellationToken.None;

    private static (SqliteVehicleDefinitionRepository Sqlite, JsonVehicleDefinitionRepository Json) Open()
    {
        var path = DefinitionDatabaseLocator.Resolve();
        if (path is null)
            Assert.Skip("No real database; set VEHICLE_DEFS_DB.");
        return (
            new SqliteVehicleDefinitionRepository(path!),
            JsonVehicleDefinitionRepository.Load(
                RepoFiles.Find("data", "vehicle-definitions", "sources", "seed_data.json")));
    }

    private static string Key(VehicleVariantInfo v) =>
        $"{v.Make}|{v.Model}|{v.YearFrom}|{v.YearTo}|{v.Engine}|{v.Market}|{v.SourceId}";

    [Fact]
    public async Task Both_hold_the_same_vehicle_variants()
    {
        var (sqlite, json) = Open();

        var fromSqlite = (await sqlite.SearchAsync(null, null, null, null, Ct)).Select(Key).Order(StringComparer.Ordinal);
        var fromJson = (await json.SearchAsync(null, null, null, null, Ct)).Select(Key).Order(StringComparer.Ordinal);

        Assert.Equal(fromSqlite, fromJson);
    }

    [Fact]
    public async Task Json_lacks_only_the_three_pid_support_bitmaps()
    {
        var (sqlite, json) = Open();

        async Task<HashSet<string>> Pids(IEnumerable<string> ecuIds, Func<string, Task<IReadOnlyList<Contracts.ParameterInfo>>> read)
        {
            var set = new HashSet<string>(StringComparer.Ordinal);
            foreach (var id in ecuIds)
                set.UnionWith((await read(id)).Where(p => p.Id.StartsWith("PID:", StringComparison.Ordinal)).Select(p => p.Id));
            return set;
        }

        var sqliteVariant = (await sqlite.SearchAsync(null, null, null, null, Ct))[0].DefinitionId;
        var jsonVariant = (await json.SearchAsync(null, null, null, null, Ct))[0].DefinitionId;
        var sqlitePids = await Pids(
            (await sqlite.GetEcusAsync(sqliteVariant, Ct)).Select(e => e.EcuDefinitionId),
            id => sqlite.GetParametersAsync(id, Ct));
        var jsonPids = await Pids(
            (await json.GetEcusAsync(jsonVariant, Ct)).Select(e => e.EcuDefinitionId),
            id => json.GetParametersAsync(id, Ct));

        Assert.Empty(jsonPids.Except(sqlitePids));
        Assert.Equal(["PID:0x00", "PID:0x20", "PID:0x40"], sqlitePids.Except(jsonPids).Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData("B0001")]
    [InlineData("C0035")]
    public async Task Only_sqlite_returns_manufacturer_dependent_codes(string code)
    {
        var (sqlite, json) = Open();

        Assert.NotNull(await sqlite.FindDtcAsync(code, null, Ct));
        Assert.Null(await json.FindDtcAsync(code, null, Ct));
    }
}
