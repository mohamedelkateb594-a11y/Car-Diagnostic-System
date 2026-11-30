using System.Globalization;
using Contracts;
using Microsoft.Data.Sqlite;

namespace VehicleData;

/// <summary>
/// Read-only access to the SQLite vehicle-definition database built by tools/data-import.
/// The file is opened read-only, so the application can never modify definition data; updates are
/// applied by the data-import tool (replace/patch the .db file), without rebuilding the application.
/// IDs: variant = "v:&lt;n&gt;", ECU = "e:&lt;n&gt;". Source id = data_sources.key.
/// </summary>
public sealed class SqliteVehicleDefinitionRepository : IVehicleDefinitionRepository
{
    private readonly string _connectionString;

    public SqliteVehicleDefinitionRepository(string databasePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            Mode = SqliteOpenMode.ReadOnly,
        }.ToString();
    }

    // Decision (temporary): the database has no VIN/WMI table, so a VIN cannot be matched to a
    // definition. Returning an empty list is the honest answer; callers fall back to manual selection.
    public Task<IReadOnlyList<VehicleMatch>> FindByVinAsync(string vin, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult<IReadOnlyList<VehicleMatch>>(Array.Empty<VehicleMatch>());
    }

    public async Task<IReadOnlyList<VehicleMatch>> SearchAsync(
        string? make, string? model, int? year, string? engine, CancellationToken ct)
    {
        make = Normalize(make);
        model = Normalize(model);
        engine = Normalize(engine);

        var sql = new System.Text.StringBuilder(
            "SELECT v.id, m.name, mo.name, v.year_from, v.year_to, v.engine_code, v.market, " +
            "s.key, s.verification " +
            "FROM vehicle_variants v " +
            "JOIN vehicle_models mo ON mo.id = v.model_id " +
            "JOIN manufacturers m ON m.id = mo.manufacturer_id " +
            "JOIN data_sources s ON s.id = v.source_id WHERE 1=1");

        await using var conn = new SqliteConnection(_connectionString);
        await conn.OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();

        if (make is not null) { sql.Append(" AND m.name = $make COLLATE NOCASE"); cmd.Parameters.AddWithValue("$make", make); }
        if (model is not null) { sql.Append(" AND mo.name = $model COLLATE NOCASE"); cmd.Parameters.AddWithValue("$model", model); }
        if (year is not null)
        {
            sql.Append(" AND v.year_from <= $year AND COALESCE(v.year_to, v.year_from) >= $year");
            cmd.Parameters.AddWithValue("$year", year.Value);
        }
        // A variant whose engine is unknown (NULL) never matches an engine filter.
        if (engine is not null) { sql.Append(" AND v.engine_code = $engine COLLATE NOCASE"); cmd.Parameters.AddWithValue("$engine", engine); }
        sql.Append(" ORDER BY m.name, mo.name, v.year_from, v.id");
        cmd.CommandText = sql.ToString();

        var (basis, confidence) = Classify(year, engine);
        var results = new List<VehicleMatch>();
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            var marketValue = reader.IsDBNull(6) ? null : reader.GetString(6);
            results.Add(new VehicleMatch(
                DefinitionId: "v:" + reader.GetInt64(0).ToString(CultureInfo.InvariantCulture),
                Make: reader.GetString(1),
                Model: reader.GetString(2),
                YearFrom: reader.GetInt32(3),
                YearTo: reader.IsDBNull(4) ? null : reader.GetInt32(4),
                Engine: reader.IsDBNull(5) ? null : reader.GetString(5),
                Market: string.IsNullOrEmpty(marketValue) ? null : marketValue,
                Confidence: confidence,
                Basis: basis,
                SourceId: reader.GetString(7),
                Verification: ParseVerification(reader.GetString(8))));
        }
        return results;
    }

    public async Task<IReadOnlyList<EcuDefinition>> GetEcusAsync(string vehicleDefinitionId, CancellationToken ct)
    {
        if (!TryParseId(vehicleDefinitionId, 'v', out var variantId))
            return Array.Empty<EcuDefinition>();

        await using var conn = new SqliteConnection(_connectionString);
        await conn.OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        // Generic ECUs (variant_id IS NULL) apply to any OBD-II vehicle; variant-specific ones only to this variant.
        cmd.CommandText =
            "SELECT e.id, e.name, e.protocol, e.tx_id, e.rx_id, e.variant_id, s.key " +
            "FROM ecu_definitions e JOIN data_sources s ON s.id = e.source_id " +
            "WHERE e.variant_id = $variant OR e.variant_id IS NULL ORDER BY e.id";
        cmd.Parameters.AddWithValue("$variant", variantId);

        var rows = new List<(long Id, string Name, string Protocol, string? Tx, string? Rx, bool Specific, string Source)>();
        await using (var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false))
        {
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                rows.Add((reader.GetInt64(0), reader.GetString(1), reader.GetString(2),
                    reader.IsDBNull(3) ? null : reader.GetString(3),
                    reader.IsDBNull(4) ? null : reader.GetString(4),
                    !reader.IsDBNull(5), reader.GetString(6)));
            }
        }

        var results = new List<EcuDefinition>(rows.Count);
        foreach (var r in rows)
        {
            var services = await GetServicesAsync(conn, r.Id, ct).ConfigureAwait(false);
            results.Add(new EcuDefinition(
                EcuDefinitionId: "e:" + r.Id.ToString(CultureInfo.InvariantCulture),
                DisplayName: r.Name,
                System: r.Protocol,
                RequestCanId: r.Tx,
                ResponseCanId: r.Rx,
                SupportedServices: services,
                // Variant-specific rows are defined for this vehicle; generic rows are only a default.
                Applicability: r.Specific ? SupportLevel.Supported : SupportLevel.Unknown,
                SourceId: r.Source));
        }
        return results;
    }

    public async Task<IReadOnlyList<ParameterDefinition>> GetParametersAsync(string ecuDefinitionId, CancellationToken ct)
    {
        if (!TryParseId(ecuDefinitionId, 'e', out var ecuId))
            return Array.Empty<ParameterDefinition>();

        await using var conn = new SqliteConnection(_connectionString);
        await conn.OpenAsync(ct).ConfigureAwait(false);

        bool? isGeneric = null;
        await using (var check = conn.CreateCommand())
        {
            check.CommandText = "SELECT variant_id IS NULL FROM ecu_definitions WHERE id = $id";
            check.Parameters.AddWithValue("$id", ecuId);
            var value = await check.ExecuteScalarAsync(ct).ConfigureAwait(false);
            if (value is not null && value is not DBNull) isGeneric = Convert.ToInt64(value, CultureInfo.InvariantCulture) == 1;
        }
        if (isGeneric is null) return Array.Empty<ParameterDefinition>();

        var results = new List<ParameterDefinition>();

        // Standard OBD-II PIDs are attached to the generic OBD-II ECU only (Decision, temporary: the
        // schema does not link PIDs to ECUs). Applicability stays Unknown: the data does not say that
        // a particular vehicle supports a PID; the live PID-support bitmaps decide that.
        if (isGeneric.Value)
        {
            await using var pids = conn.CreateCommand();
            pids.CommandText =
                "SELECT p.service, p.pid, p.name, p.unit, p.formula, s.key " +
                "FROM pid_definitions p JOIN data_sources s ON s.id = p.source_id ORDER BY p.service, p.pid";
            await using var reader = await pids.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                var service = reader.GetInt32(0);
                var pid = reader.GetInt32(1);
                var id = service == 1
                    ? $"PID:0x{pid:X2}"
                    : $"PID:0x{service:X2}:0x{pid:X2}";
                results.Add(new ParameterDefinition(
                    id, reader.GetString(2),
                    reader.IsDBNull(3) ? null : reader.GetString(3),
                    Description: null,
                    DecodeFormula: reader.GetString(4),
                    Applicability: SupportLevel.Unknown,
                    SourceId: reader.GetString(5)));
            }
        }

        await using (var dids = conn.CreateCommand())
        {
            dids.CommandText =
                "SELECT d.did, d.name, s.key FROM did_definitions d " +
                "JOIN data_sources s ON s.id = d.source_id WHERE d.ecu_id = $ecu ORDER BY d.did";
            dids.Parameters.AddWithValue("$ecu", ecuId);
            await using var reader = await dids.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                results.Add(new ParameterDefinition(
                    $"DID:0x{reader.GetInt32(0):X4}", reader.GetString(1),
                    Unit: null, Description: null, DecodeFormula: null,
                    Applicability: SupportLevel.Supported,
                    SourceId: reader.GetString(2)));
            }
        }
        return results;
    }

    public async Task<DataSourceInfo?> GetSourceAsync(string sourceId, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(sourceId)) return null;

        await using var conn = new SqliteConnection(_connectionString);
        await conn.OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText =
            "SELECT key, name, url, license, license_url, retrieved_at, verification, notes " +
            "FROM data_sources WHERE key = $key";
        cmd.Parameters.AddWithValue("$key", sourceId);
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await reader.ReadAsync(ct).ConfigureAwait(false)) return null;

        DateOnly? retrieved = null;
        if (!reader.IsDBNull(5))
        {
            var text = reader.GetString(5);
            var datePart = text.Length >= 10 ? text[..10] : text;
            if (DateOnly.TryParseExact(datePart, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
                retrieved = parsed;
        }

        return new DataSourceInfo(
            SourceId: reader.GetString(0),
            Name: reader.GetString(1),
            Url: reader.IsDBNull(2) ? null : reader.GetString(2),
            License: reader.GetString(3),
            Attribution: reader.IsDBNull(4) ? null : reader.GetString(4), // licence URL
            RetrievedOn: retrieved,
            Version: null,
            Verification: ParseVerification(reader.GetString(6)),
            Notes: reader.IsDBNull(7) ? null : reader.GetString(7));
    }

    private static async Task<IReadOnlyList<string>> GetServicesAsync(SqliteConnection conn, long ecuId, CancellationToken ct)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText =
            "SELECT service_id FROM supported_services WHERE ecu_id = $ecu ORDER BY protocol_family, service_id";
        cmd.Parameters.AddWithValue("$ecu", ecuId);
        var list = new List<string>();
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
            list.Add($"0x{reader.GetInt32(0):X2}");
        return list;
    }

    // Confidence describes how specifically the query pinned the vehicle, not whether it supports a function.
    private static (MatchBasis, double) Classify(int? year, string? engine) =>
        (year, engine) switch
        {
            (not null, not null) => (MatchBasis.MakeModelYearEngine, 1.0),
            (not null, null) => (MatchBasis.MakeModelYear, 0.7),
            _ => (MatchBasis.MakeModel, 0.4),
        };

    private static string? Normalize(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static bool TryParseId(string id, char prefix, out long value)
    {
        value = 0;
        return id is { Length: > 2 } && id[0] == prefix && id[1] == ':'
            && long.TryParse(id.AsSpan(2), NumberStyles.None, CultureInfo.InvariantCulture, out value);
    }

    private static VerificationLevel ParseVerification(string value) => value switch
    {
        "standard" => VerificationLevel.Standard,
        "cross_checked" => VerificationLevel.CrossChecked,
        "official" => VerificationLevel.Official,
        "verified" => VerificationLevel.Verified,
        _ => VerificationLevel.SampleUnverified, // unknown values are never promoted
    };
}
