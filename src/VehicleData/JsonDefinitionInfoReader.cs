using Contracts;

namespace VehicleData;

/// <summary>
/// Version and content summary of a JSON definition file, reported through the same
/// <see cref="DefinitionDatabaseInfo"/> record as before (SchemaVersion = JSON format version,
/// LastUpdateUtc = meta.generated_at, RowCounts keep the former table names).
/// </summary>
public static class JsonDefinitionInfoReader
{
    public static Task<OperationResult<DefinitionDatabaseInfo>> ReadAsync(string path, CancellationToken ct)
    {
        if (ct.IsCancellationRequested) return Task.FromCanceled<OperationResult<DefinitionDatabaseInfo>>(ct);
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            return Task.FromResult(Fail(OperationStatus.Failed, "DB_NOT_FOUND", "Vehicle definition file was not found."));

        try
        {
            var set = VehicleDefinitionLoader.LoadFile(path);
            return Task.FromResult(FromSet(path, set));
        }
        catch (VehicleDefinitionFormatException ex)
        {
            // Expected outcome at the data boundary (corrupt file, not a definition file): structured result.
            var status = ex.Code == "DEFS_FORMAT_UNSUPPORTED" ? OperationStatus.Unsupported : OperationStatus.InvalidResponse;
            var code = ex.Code == "DEFS_FORMAT_UNSUPPORTED" ? "DB_SCHEMA_UNSUPPORTED" : "DB_UNREADABLE";
            return Task.FromResult(Fail(status, code, ex.Message));
        }
        catch (IOException ex)
        {
            return Task.FromResult(Fail(OperationStatus.Failed, "DB_UNREADABLE", "Definition file could not be read: " + ex.Message));
        }
        catch (UnauthorizedAccessException ex)
        {
            return Task.FromResult(Fail(OperationStatus.Failed, "DB_UNREADABLE", "Definition file could not be read: " + ex.Message));
        }
    }

    public static OperationResult<DefinitionDatabaseInfo> FromSet(string path, VehicleDefinitionSet set)
    {
        ArgumentNullException.ThrowIfNull(set);
        var info = new DefinitionDatabaseInfo(
            path, set.FormatVersion, set.DataVersion, set.GeneratedAtUtc, set.ContainsSampleData, set.RowCounts);
        return new OperationResult<DefinitionDatabaseInfo>(
            OperationStatus.Success, info, null, null, DateTimeOffset.UtcNow, IsSimulated: false);
    }

    private static OperationResult<DefinitionDatabaseInfo> Fail(OperationStatus status, string code, string message) =>
        new(status, null, message, code, DateTimeOffset.UtcNow, IsSimulated: false);
}
