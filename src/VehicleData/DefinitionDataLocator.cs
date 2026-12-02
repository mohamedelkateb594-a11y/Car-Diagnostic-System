namespace VehicleData;

/// <summary>
/// Finds the JSON definition file without rebuilding the application: an updated file dropped in one of these
/// places is picked up on next start. Order: explicit path, VEHICLE_DEFS_JSON environment variable, then
/// "vehicle-definitions.json" next to the application.
/// </summary>
public static class DefinitionDataLocator
{
    public const string EnvironmentVariable = "VEHICLE_DEFS_JSON";
    public const string DefaultFileName = "vehicle-definitions.json";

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
