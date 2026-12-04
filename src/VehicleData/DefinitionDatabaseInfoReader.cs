using System.Globalization;
using Contracts;
using Microsoft.Data.Sqlite;

namespace VehicleData;

/// <summary>
/// Version and content summary of a definition database. API_CONTRACTS.md section 9 requires reports to
/// state the definition database version; the UI also needs to know whether demo data is present.
/// </summary>
public sealed record DefinitionDatabaseInfo(
    string Path,
    int SchemaVersion,
    int DataVersion,
    DateTimeOffset? LastUpdateUtc,
    bool ContainsSampleData,
    IReadOnlyDictionary<string, int> RowCounts);

public static class DefinitionDatabaseInfoReader
{
    /// <summary>Schema version this code understands (matches tools/data-import SCHEMA_VERSION).</summary>
    public const int SupportedSchemaVersion = 2;

    // Fixed whitelist: table names are never taken from outside.
    private static readonly string[] CountedTables =
    {
        "manufacturers", "vehicle_models", "vehicle_variants", "ecu_definitions",
        "dtc_definitions", "pid_definitions", "did_definitions", "supported_services",
    };

    public static async Task<OperationResult<DefinitionDatabaseInfo>> ReadAsync(string databasePath, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(databasePath) || !File.Exists(databasePath))
            return Fail(OperationStatus.Failed, "DB_NOT_FOUND", "Vehicle definition database file was not found.");

        try
        {
            var cs = new SqliteConnectionStringBuilder { DataSource = databasePath, Mode = SqliteOpenMode.ReadOnly }.ToString();
            await using var conn = new SqliteConnection(cs);
            await conn.OpenAsync(ct).ConfigureAwait(false);

            var schemaText = await ScalarStringAsync(conn, "SELECT value FROM schema_meta WHERE key='schema_version'", ct).ConfigureAwait(false);
            var dataText = await ScalarStringAsync(conn, "SELECT value FROM schema_meta WHERE key='data_version'", ct).ConfigureAwait(false);
            if (!int.TryParse(schemaText, NumberStyles.None, CultureInfo.InvariantCulture, out var schemaVersion)
                || !int.TryParse(dataText, NumberStyles.None, CultureInfo.InvariantCulture, out var dataVersion))
                return Fail(OperationStatus.InvalidResponse, "DB_META_INVALID", "schema_meta has no valid schema_version/data_version.");

            if (schemaVersion != SupportedSchemaVersion)
                return Fail(OperationStatus.Unsupported, "DB_SCHEMA_UNSUPPORTED",
                    $"Database schema version {schemaVersion} is not supported (expected {SupportedSchemaVersion}).");

            var counts = new Dictionary<string, int>();
            foreach (var table in CountedTables)
            {
                var n = await ScalarStringAsync(conn, $"SELECT COUNT(*) FROM {table}", ct).ConfigureAwait(false);
                counts[table] = int.Parse(n ?? "0", CultureInfo.InvariantCulture);
            }

            var sample = await ScalarStringAsync(conn,
                "SELECT COUNT(*) FROM data_sources WHERE verification = 'sample_unverified'", ct).ConfigureAwait(false);

            DateTimeOffset? lastUpdate = null;
            var applied = await ScalarStringAsync(conn, "SELECT MAX(applied_at) FROM db_updates", ct).ConfigureAwait(false);
            if (applied is not null
                && DateTime.TryParseExact(applied, "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var parsed))
                lastUpdate = new DateTimeOffset(parsed, TimeSpan.Zero);

            var info = new DefinitionDatabaseInfo(databasePath, schemaVersion, dataVersion, lastUpdate,
                ContainsSampleData: int.Parse(sample ?? "0", CultureInfo.InvariantCulture) > 0, counts);
            return new OperationResult<DefinitionDatabaseInfo>(
                OperationStatus.Success, info, null, null, DateTimeOffset.UtcNow, IsSimulated: false);
        }
        catch (SqliteException ex)
        {
            // Expected outcome at the data boundary (corrupt file, not a definition database): structured result.
            return Fail(OperationStatus.InvalidResponse, "DB_UNREADABLE", "Database could not be read: " + ex.Message);
        }
    }

    private static async Task<string?> ScalarStringAsync(SqliteConnection conn, string sql, CancellationToken ct)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        var value = await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return value is null or DBNull ? null : Convert.ToString(value, CultureInfo.InvariantCulture);
    }

    private static OperationResult<DefinitionDatabaseInfo> Fail(OperationStatus status, string code, string message) =>
        new(status, null, message, code, DateTimeOffset.UtcNow, IsSimulated: false);
}
