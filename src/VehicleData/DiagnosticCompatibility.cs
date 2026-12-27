namespace VehicleData;

/// <summary>
/// What a vehicle record may be used for. A user-imported record only names a vehicle: it is not evidence of any ECU,
/// protocol, PID, DID or service, whatever the imported file declares.
/// </summary>
public static class DiagnosticCompatibility
{
    /// <summary>True when the data source id belongs to a user import (identification data only).</summary>
    public static bool IsIdentityOnly(string? sourceId) =>
        sourceId?.StartsWith(Import.ImportMerger.UserPrefix, StringComparison.Ordinal) == true;
}
