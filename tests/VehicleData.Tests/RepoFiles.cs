namespace VehicleData.Tests;

/// <summary>Finds files of the checked-out repository from the test output folder.</summary>
internal static class RepoFiles
{
    public static string Root()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "CarDiagnosticSystem.sln")))
                return dir.FullName;
            dir = dir.Parent;
        }

        throw new FileNotFoundException("CarDiagnosticSystem.sln not found above " + AppContext.BaseDirectory);
    }

    public static string Find(params string[] relativeParts)
    {
        var path = Path.Combine(Root(), Path.Combine(relativeParts));
        if (!File.Exists(path))
            throw new FileNotFoundException("Repository file not found: " + path);
        return path;
    }
}
