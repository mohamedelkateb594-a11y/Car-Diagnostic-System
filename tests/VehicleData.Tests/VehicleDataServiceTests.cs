using Contracts;
using VehicleData;

namespace VehicleData.Tests;

/// <summary>Service tests use invented minimal files (meta + sources only); no real vehicle is involved.</summary>
public sealed class VehicleDataServiceTests : IDisposable
{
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
}
