using Contracts;
using Microsoft.Data.Sqlite;
using VehicleData;

namespace VehicleData.Tests;

// In the serial collection because the locator test below changes VEHICLE_DEFS_DB (process-wide).
[Collection(TestCollections.VehicleDefsEnvironment)]
public sealed class DatabaseInfoTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "vehicledefs-info-" + Guid.NewGuid().ToString("N"));
    private static readonly CancellationToken Ct = CancellationToken.None;

    public DatabaseInfoTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        Directory.Delete(_dir, recursive: true);
    }

    private string CreateDb(string name, string extraSql)
    {
        var path = Path.Combine(_dir, name);
        using var conn = new SqliteConnection($"Data Source={path}");
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = File.ReadAllText(FindSchema()) + extraSql;
        cmd.ExecuteNonQuery();
        return path;
    }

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

    private const string Meta2 =
        "INSERT INTO schema_meta VALUES ('schema_version','2'); INSERT INTO schema_meta VALUES ('data_version','7');";

    [Fact]
    public async Task Reads_versions_counts_last_update_and_sample_flag()
    {
        var path = CreateDb("ok.db", Meta2 +
            "INSERT INTO data_sources(id,key,name,license,verification) VALUES (1,'s','Invented','test only','sample_unverified');" +
            "INSERT INTO manufacturers(id,name,source_id) VALUES (1,'TestMake',1);" +
            "INSERT INTO db_updates(package_version,sha256,applied_at) VALUES (7,'abc','2026-11-30 05:00:00');");

        var r = await DefinitionDatabaseInfoReader.ReadAsync(path, Ct);

        Assert.Equal(OperationStatus.Success, r.Status);
        var info = r.Data!;
        Assert.Equal(2, info.SchemaVersion);
        Assert.Equal(7, info.DataVersion);
        Assert.True(info.ContainsSampleData);
        Assert.Equal(1, info.RowCounts["manufacturers"]);
        Assert.Equal(0, info.RowCounts["dtc_definitions"]);
        Assert.Equal(new DateTimeOffset(2026, 11, 30, 5, 0, 0, TimeSpan.Zero), info.LastUpdateUtc);
        Assert.False(r.IsSimulated);
    }

    [Fact]
    public async Task Reviewed_only_database_does_not_report_sample_data()
    {
        var path = CreateDb("real.db", Meta2 +
            "INSERT INTO data_sources(id,key,name,license,verification) VALUES (1,'s','Std','facts','standard');");
        var r = await DefinitionDatabaseInfoReader.ReadAsync(path, Ct);
        Assert.False(r.Data!.ContainsSampleData);
        Assert.Null(r.Data.LastUpdateUtc);
    }

    [Fact]
    public async Task Missing_file_is_a_structured_failure()
    {
        var r = await DefinitionDatabaseInfoReader.ReadAsync(Path.Combine(_dir, "nope.db"), Ct);
        Assert.Equal(OperationStatus.Failed, r.Status);
        Assert.Equal("DB_NOT_FOUND", r.ErrorCode);
        Assert.Null(r.Data);
    }

    [Fact]
    public async Task Old_schema_version_is_unsupported_not_guessed()
    {
        var path = CreateDb("v1.db",
            "INSERT INTO schema_meta VALUES ('schema_version','1'); INSERT INTO schema_meta VALUES ('data_version','1');");
        var r = await DefinitionDatabaseInfoReader.ReadAsync(path, Ct);
        Assert.Equal(OperationStatus.Unsupported, r.Status);
        Assert.Equal("DB_SCHEMA_UNSUPPORTED", r.ErrorCode);
    }

    [Fact]
    public async Task Missing_meta_rows_are_invalid()
    {
        var path = CreateDb("nometa.db", "");
        var r = await DefinitionDatabaseInfoReader.ReadAsync(path, Ct);
        Assert.Equal(OperationStatus.InvalidResponse, r.Status);
        Assert.Equal("DB_META_INVALID", r.ErrorCode);
    }

    [Fact]
    public async Task Non_database_file_is_unreadable_not_an_exception()
    {
        var path = Path.Combine(_dir, "junk.db");
        await File.WriteAllTextAsync(path, "this is not sqlite, just text padding " + new string('x', 200), Ct);
        var r = await DefinitionDatabaseInfoReader.ReadAsync(path, Ct);
        Assert.Equal(OperationStatus.InvalidResponse, r.Status);
        Assert.Equal("DB_UNREADABLE", r.ErrorCode);
    }

    [Fact]
    public void Locator_prefers_explicit_path_then_falls_back_to_base_directory_and_returns_null_when_absent()
    {
        // CI sets VEHICLE_DEFS_DB for the real-database tests. The locator's own behaviour is unchanged; this test
        // only isolates itself: the original value is saved, the variable is removed for the duration of the test and
        // the original value is restored in finally (EnvironmentVariableScope.Dispose).
        var original = Environment.GetEnvironmentVariable(DefinitionDatabaseLocator.EnvironmentVariable);
        var scope = new EnvironmentVariableScope(DefinitionDatabaseLocator.EnvironmentVariable, null);
        try
        {
            Assert.Null(Environment.GetEnvironmentVariable(DefinitionDatabaseLocator.EnvironmentVariable));

            var explicitDb = CreateDb("explicit.db", "");
            Assert.Equal(Path.GetFullPath(explicitDb), DefinitionDatabaseLocator.Resolve(explicitDb, _dir));

            var baseDb = CreateDb(DefinitionDatabaseLocator.DefaultFileName, "");
            Assert.Equal(Path.GetFullPath(baseDb), DefinitionDatabaseLocator.Resolve(Path.Combine(_dir, "missing.db"), _dir));

            File.Delete(baseDb);
            SqliteConnection.ClearAllPools();
            Assert.Null(DefinitionDatabaseLocator.Resolve(null, Path.Combine(_dir, "empty")));
        }
        finally
        {
            scope.Dispose();
        }
        Assert.Equal(original, Environment.GetEnvironmentVariable(DefinitionDatabaseLocator.EnvironmentVariable));
    }

    [Fact]
    public void Locator_uses_the_environment_variable_when_no_explicit_path_is_given()
    {
        var envDb = CreateDb("from-env.db", "");
        using (new EnvironmentVariableScope(DefinitionDatabaseLocator.EnvironmentVariable, envDb))
        {
            Assert.Equal(Path.GetFullPath(envDb), DefinitionDatabaseLocator.Resolve(null, Path.Combine(_dir, "empty")));
        }
    }
}
