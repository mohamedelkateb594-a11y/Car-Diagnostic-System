namespace VehicleData;

/// <summary>
/// Finds the definition database file without rebuilding the application: an updated .db dropped in
/// one of these places is picked up on next start. Order: explicit path, VEHICLE_DEFS_DB environment
/// variable, then "vehicle-definitions.db" next to the application.
/// </summary>
public static class DefinitionDatabaseLocator
{
    public const string EnvironmentVariable = "VEHICLE_DEFS_DB";
    public const string DefaultFileName = "vehicle-definitions.db";

    public static string? Resolve(string? explicitPath = null, string? baseDirectory = null)
    {
        foreach (var candidate in Candidates(explicitPath, baseDirectory))
        {
            if (!string.IsNullOrWhiteSpace(candidate) && File.Exists(candidate))
                return Path.GetFullPath(candidate);
        }
        return null;
    }

    private static IEnumerable<string?> Candidates(string? explicitPath, string? baseDirectory)
    {
        yield return explicitPath;
        yield return Environment.GetEnvironmentVariable(EnvironmentVariable);
        yield return Path.Combine(baseDirectory ?? AppContext.BaseDirectory, DefaultFileName);
    }
}
