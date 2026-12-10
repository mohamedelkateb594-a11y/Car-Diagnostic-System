using Contracts;
using VehicleData;

namespace VehicleData.Tests;

/// <summary>Service tests use invented minimal files (meta + sources only) and the real bundled seed; no vehicle is involved.</summary>
public sealed class VehicleDataServiceTests : IDisposable
{
    private static readonly CancellationToken Ct = CancellationToken.None;

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "vd-service-" + Guid.NewGuid().ToString("N"));

    public VehicleDataServiceTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_dir, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private static string Json(int dataVersion) =>
        "{ \"meta\": {\"format_version\": 1, \"data_version\": " + dataVersion + "}, "
        + "\"sources\": [ {\"key\": \"s1\", \"name\": \"invented test source\", \"license\": \"test-only\", "
        + "\"verification\": \"standard\"} ] }";

    private string Write(string name, string content)
    {
        var path = Path.Combine(_dir, name);
        File.WriteAllText(path, content);
        return path;
    }

    private static string RealSeedPath()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, "data", "vehicle-definitions", "sources", "seed_data.json");
            if (File.Exists(candidate)) return candidate;
            dir = dir.Parent;
        }

        throw new FileNotFoundException("seed_data.json not found above " + AppContext.BaseDirectory);
    }

    [Fact]
    public void Missing_file_reports_db_not_found_and_exposes_no_reader()
    {
        var service = new VehicleDataService(Path.Combine(_dir, "missing.json"));

        var r = service.Load();

        Assert.Equal(OperationStatus.Failed, r.Status);
        Assert.Equal("DB_NOT_FOUND", r.ErrorCode);
        Assert.Null(service.Reader);
        Assert.Null(service.Definitions);
    }

    [Fact]
    public void Valid_file_loads_and_a_replaced_file_is_picked_up_by_reload()
    {
        var path = Write("vehicle-definitions.json", Json(1));
        var service = new VehicleDataService(path);

        Assert.Equal(OperationStatus.Success, service.Load().Status);
        Assert.NotNull(service.Reader);
        Assert.Equal(1, service.Definitions!.DataVersion);

        File.WriteAllText(path, Json(2));
        Assert.Equal(OperationStatus.Success, service.Load().Status);
        Assert.Equal(2, service.Definitions!.DataVersion);
    }

    [Fact]
    public void Failed_reload_keeps_the_previously_loaded_data()
    {
        var path = Write("vehicle-definitions.json", Json(1));
        var service = new VehicleDataService(path);
        service.Load();

        File.WriteAllText(path, "not json");
        var r = service.Load();

        Assert.Equal("DB_UNREADABLE", r.ErrorCode);
        Assert.Equal(1, service.Definitions!.DataVersion);
        Assert.NotNull(service.Reader);
    }

    [Fact]
    public void Package_folder_without_files_is_rejected_and_data_is_unchanged()
    {
        var path = Write("vehicle-definitions.json", Json(1));
        var service = new VehicleDataService(path);
        service.Load();
        var empty = Path.Combine(_dir, "empty-package");
        Directory.CreateDirectory(empty);
        var verifier = new DefinitionPackageVerifier(new[] { new byte[32] });

        var r = service.ApplyPackage(empty, verifier);

        Assert.Equal(DefinitionUpdateOutcome.Rejected, r.Outcome);
        Assert.Equal("PACKAGE_FILE_MISSING", r.Code);
        Assert.Equal(1, service.Definitions!.DataVersion);
    }

    [Fact]
    public void Default_paths_are_per_user_and_use_the_standard_file_name()
    {
        var service = VehicleDataService.CreateDefault();

        Assert.EndsWith(DefinitionDataLocator.DefaultFileName, service.DefinitionFilePath);
        Assert.StartsWith(Path.GetFullPath(VehicleDataService.DefaultDataDirectory()), service.DefinitionFilePath);
    }

    [Fact]
    public void LoadOrSeed_copies_the_seed_on_first_run_and_never_overwrites_a_user_file()
    {
        var seed = Write("seed.json", Json(1));
        var target = Path.Combine(_dir, "user", "vehicle-definitions.json");
        var service = new VehicleDataService(target);

        var first = service.LoadOrSeed(seed);

        Assert.Equal(OperationStatus.Success, first.Status);
        Assert.True(File.Exists(target));
        Assert.True(File.Exists(seed));
        Assert.Equal(1, service.Definitions!.DataVersion);
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(target)!, "*.tmp"));

        File.WriteAllText(target, Json(5));
        var second = new VehicleDataService(target).LoadOrSeed(seed);

        Assert.Equal(OperationStatus.Success, second.Status);
        Assert.Equal(5, VehicleDefinitionLoader.LoadFile(target).DataVersion);
    }

    [Fact]
    public void LoadOrSeed_does_not_replace_a_damaged_user_file()
    {
        var seed = Write("seed.json", Json(1));
        var target = Write("vehicle-definitions.json", "damaged");
        var service = new VehicleDataService(target);

        var r = service.LoadOrSeed(seed);

        Assert.Equal("DB_UNREADABLE", r.ErrorCode);
        Assert.Equal("damaged", File.ReadAllText(target));
        Assert.Null(service.Reader);
    }

    [Fact]
    public void LoadOrSeed_reports_a_missing_or_invalid_seed_and_creates_no_user_file()
    {
        var target = Path.Combine(_dir, "user", "vehicle-definitions.json");
        var service = new VehicleDataService(target);

        var missing = service.LoadOrSeed(Path.Combine(_dir, "no-seed.json"));
        var invalid = service.LoadOrSeed(Write("bad-seed.json", "not json"));

        Assert.Equal("DB_SEED_NOT_FOUND", missing.ErrorCode);
        Assert.Equal("DB_SEED_INVALID", invalid.ErrorCode);
        Assert.False(File.Exists(target));
        Assert.Null(service.Reader);
    }

    [Fact]
    public async Task Real_bundled_seed_is_seeded_and_answers_a_search_through_the_service()
    {
        var target = Path.Combine(_dir, "user", "vehicle-definitions.json");
        var service = new VehicleDataService(target);

        var r = service.LoadOrSeed(RealSeedPath());

        Assert.Equal(OperationStatus.Success, r.Status);
        Assert.False(service.Definitions!.ContainsSampleData);
        var found = await service.Reader!.SearchAsync("toyota", "corolla", 2021, "2zr-fxe", Ct);
        Assert.Single(found);
    }
}
