using Diagnostic.Presentation.Vehicles;
using VehicleData;

namespace Diagnostic.Presentation.Tests;

/// <summary>A scratch folder that is removed afterwards. Tests never touch the real LocalAppData.</summary>
internal sealed class TempFolder : IDisposable
{
    public TempFolder()
    {
        Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "cds-vehicle-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path);
    }

    public string Path { get; }

    public string File(string name) => System.IO.Path.Combine(Path, name);

    public void Dispose()
    {
        try
        {
            Directory.Delete(Path, recursive: true);
        }
        catch (IOException)
        {
            // Best-effort cleanup of a temp folder.
        }
    }
}

internal static class VehicleTestData
{
    /// <summary>
    /// The real seed that the application ships (data/vehicle-definitions/sources/seed_data.json), found by walking up
    /// from the test binaries. The tests fail, not skip, when it is missing: that file is what the app depends on.
    /// </summary>
    public static string SeedPath()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var candidate = System.IO.Path.Combine(dir.FullName, "data", "vehicle-definitions", "sources", "seed_data.json");
            if (File.Exists(candidate))
            {
                return candidate;
            }

            dir = dir.Parent;
        }

        throw new FileNotFoundException("data/vehicle-definitions/sources/seed_data.json was not found above " + AppContext.BaseDirectory);
    }

    /// <summary>A catalog over a fresh per-user file in <paramref name="folder"/> (the file does not exist yet).</summary>
    public static VehicleCatalog NewCatalog(TempFolder folder, string seedPath, out string userFile)
    {
        userFile = folder.File("user-data/vehicle-definitions.json");
        return new VehicleCatalog(new VehicleDataService(userFile), seedPath);
    }
}

public class VehicleCatalogTests
{
    [Fact]
    public void BeforeStart_NothingIsLoaded_AndNoFileIsTouched()
    {
        using var folder = new TempFolder();
        var catalog = VehicleTestData.NewCatalog(folder, VehicleTestData.SeedPath(), out var userFile);

        Assert.Equal(CatalogState.NotLoaded, catalog.Status.State);
        Assert.False(File.Exists(userFile));
    }

    [Fact]
    public async Task Initialize_SeedsTheUserFileFromTheRealSeed_AndLoadsIt()
    {
        using var folder = new TempFolder();
        var seed = VehicleTestData.SeedPath();
        var catalog = VehicleTestData.NewCatalog(folder, seed, out var userFile);

        var status = await catalog.InitializeAsync();

        Assert.Equal(CatalogState.Loaded, status.State);
        Assert.Null(status.ErrorCode);
        Assert.False(status.ContainsSampleData);
        Assert.NotNull(status.DataVersion);
        Assert.Equal(userFile, Path.GetFullPath(status.FilePath!));
        Assert.True(File.Exists(userFile));
        Assert.Equal(File.ReadAllBytes(seed), File.ReadAllBytes(userFile));
        Assert.Equal(status, catalog.Status);
    }

    [Fact]
    public async Task Initialize_NeverOverwritesAnExistingUserFile_EvenWhenItIsDamaged()
    {
        using var folder = new TempFolder();
        var catalog = VehicleTestData.NewCatalog(folder, VehicleTestData.SeedPath(), out var userFile);
        Directory.CreateDirectory(Path.GetDirectoryName(userFile)!);
        const string damaged = "{ this is the user's file, and it is damaged";
        File.WriteAllText(userFile, damaged);

        var status = await catalog.InitializeAsync();

        Assert.Equal(CatalogState.Unavailable, status.State);
        Assert.False(string.IsNullOrWhiteSpace(status.ErrorCode));
        Assert.Equal(damaged, File.ReadAllText(userFile));
        Assert.Empty(await catalog.GetVariantsAsync(CancellationToken.None));
    }

    [Fact]
    public async Task Initialize_KeepsAValidUserFileAsIs()
    {
        using var folder = new TempFolder();
        var seed = VehicleTestData.SeedPath();
        var catalog = VehicleTestData.NewCatalog(folder, seed, out var userFile);
        await catalog.InitializeAsync();
        var before = File.ReadAllBytes(userFile);
        var writtenAt = File.GetLastWriteTimeUtc(userFile);

        // A second start-up (new catalog over the same user file) must reuse it, not copy the seed again.
        var second = new VehicleCatalog(new VehicleDataService(userFile), seed);
        var status = await second.InitializeAsync();

        Assert.Equal(CatalogState.Loaded, status.State);
        Assert.Equal(before, File.ReadAllBytes(userFile));
        Assert.Equal(writtenAt, File.GetLastWriteTimeUtc(userFile));
    }

    [Fact]
    public async Task Initialize_ReportsAMissingSeed_AndCreatesNoUserFile()
    {
        using var folder = new TempFolder();
        var catalog = VehicleTestData.NewCatalog(folder, folder.File("no-such-seed.json"), out var userFile);

        var status = await catalog.InitializeAsync();

        Assert.Equal(CatalogState.Unavailable, status.State);
        Assert.Equal("DB_SEED_NOT_FOUND", status.ErrorCode);
        Assert.False(File.Exists(userFile));
        Assert.Empty(await catalog.GetVariantsAsync(CancellationToken.None));
    }

    [Fact]
    public async Task Initialize_RejectsAnInvalidSeed_AndCopiesNothing()
    {
        using var folder = new TempFolder();
        var badSeed = folder.File("bad-seed.json");
        File.WriteAllText(badSeed, "this is not a definition file");
        var catalog = VehicleTestData.NewCatalog(folder, badSeed, out var userFile);

        var status = await catalog.InitializeAsync();

        Assert.Equal(CatalogState.Unavailable, status.State);
        Assert.False(string.IsNullOrWhiteSpace(status.ErrorCode));
        Assert.False(File.Exists(userFile));
    }

    [Fact]
    public async Task Initialize_RaisesLoadingThenLoaded()
    {
        using var folder = new TempFolder();
        var catalog = VehicleTestData.NewCatalog(folder, VehicleTestData.SeedPath(), out _);
        var seen = new List<CatalogState>();
        catalog.StatusChanged += (_, _) => seen.Add(catalog.Status.State);

        await catalog.InitializeAsync();

        Assert.Equal(new[] { CatalogState.Loading, CatalogState.Loaded }, seen);
    }

    [Fact]
    public async Task Initialize_CanBeRetried_AfterTheSeedAppears()
    {
        using var folder = new TempFolder();
        var seed = folder.File("late-seed.json");
        var catalog = VehicleTestData.NewCatalog(folder, seed, out _);
        Assert.Equal(CatalogState.Unavailable, (await catalog.InitializeAsync()).State);

        File.Copy(VehicleTestData.SeedPath(), seed);

        Assert.Equal(CatalogState.Loaded, (await catalog.InitializeAsync()).State);
    }

    [Fact]
    public async Task Queries_AreEmpty_BeforeLoading()
    {
        using var folder = new TempFolder();
        var catalog = VehicleTestData.NewCatalog(folder, VehicleTestData.SeedPath(), out _);

        Assert.Empty(await catalog.GetVariantsAsync(CancellationToken.None));
        Assert.Empty(await catalog.GetEcusAsync("anything", CancellationToken.None));
    }

    [Fact]
    public async Task Queries_ReturnTheRealSeedData_AndAnUnknownVariantHasNoEcus()
    {
        using var folder = new TempFolder();
        var catalog = VehicleTestData.NewCatalog(folder, VehicleTestData.SeedPath(), out _);
        await catalog.InitializeAsync();

        var variants = await catalog.GetVariantsAsync(CancellationToken.None);

        Assert.NotEmpty(variants);
        Assert.All(variants, v =>
        {
            Assert.False(string.IsNullOrWhiteSpace(v.DefinitionId));
            Assert.False(string.IsNullOrWhiteSpace(v.Make));
            Assert.False(string.IsNullOrWhiteSpace(v.Model));
        });
        Assert.NotNull(await catalog.GetEcusAsync(variants[0].DefinitionId, CancellationToken.None));
        Assert.Empty(await catalog.GetEcusAsync("no-such-variant-id", CancellationToken.None));
        Assert.Empty(await catalog.GetEcusAsync("  ", CancellationToken.None));
    }
}
