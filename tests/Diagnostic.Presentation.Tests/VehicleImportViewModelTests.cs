using System.Text;
using Diagnostic.Presentation.ViewModels;
using VehicleData;
using VehicleData.Import;

namespace Diagnostic.Presentation.Tests;

/// <summary>Import screen tests over the real import service. All vehicles are invented TEST DATA.</summary>
public sealed class VehicleImportViewModelTests : IDisposable
{
    private const string Seed = """
        {"meta":{"format_version":1,"data_version":1},
         "sources":[{"key":"s","name":"test","license":"test-only","verification":"standard"}],
         "generic_ecus":[{"name":"Generic","protocol":"OBD-II","source":"s"}],
         "manufacturers":[{"name":"SeedMake","source":"s","models":[{"name":"One","source":"s",
           "variants":[{"year_from":2010,"year_to":2012,"engine_code":"A1","source":"s"}]}]}]}
        """;

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "impvm-" + Guid.NewGuid().ToString("N"));
    private readonly VehicleDataService _data;
    private readonly VehicleImportService _service;
    private readonly VehicleImportViewModel _vm;
    private int _changes;

    public VehicleImportViewModelTests()
    {
        Directory.CreateDirectory(_dir);
        var path = Path.Combine(_dir, "vehicle-definitions.json");
        File.WriteAllText(path, Seed);
        _data = new VehicleDataService(path);
        _data.Load();
        _service = new VehicleImportService(_data, () => null);
        _vm = new VehicleImportViewModel(_service);
        _vm.DataChanged += () => _changes++;
    }

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, recursive: true);
        }
    }

    private string Write(string name, string content)
    {
        var path = Path.Combine(_dir, name);
        File.WriteAllBytes(path, Encoding.UTF8.GetBytes(content));
        return path;
    }

    private string Vehicle(string file, string make, string model, int yearTo, string engine) => Write(file,
        "{\"sources\":[{\"key\":\"u\",\"name\":\"mine\",\"license\":\"own\",\"verification\":\"sample_unverified\"}],"
        + "\"manufacturers\":[{\"name\":\"" + make + "\",\"source\":\"u\",\"models\":[{\"name\":\"" + model
        + "\",\"source\":\"u\",\"variants\":[{\"year_from\":2010,\"year_to\":" + yearTo
        + ",\"engine_code\":\"" + engine + "\",\"source\":\"u\"}]}]}]}");

    private byte[] Active() => File.ReadAllBytes(_data.DefinitionFilePath);

    [Fact]
    public async Task Preview_WritesNothing_AndImportNeedsConfirmation()
    {
        var before = Active();

        await _vm.LoadFileAsync(Vehicle("a.json", "New", "Car", 2012, "Z"));

        Assert.True(_vm.HasPreview);
        Assert.Equal(1, _vm.AddCount);
        Assert.Equal("ImpStatus_Ready", _vm.StatusKey);
        Assert.False(_vm.ImportCommand.CanExecute(null));
        Assert.Equal(before, Active());
        Assert.Equal(0, _changes);
    }

    [Fact]
    public async Task ConfirmedImport_Writes_ThenUndoRestores()
    {
        var before = Active();
        await _vm.LoadFileAsync(Vehicle("a.json", "New", "Car", 2012, "Z"));
        _vm.IsConfirmed = true;

        await _vm.ImportCommand.ExecuteAsync();

        Assert.Equal("ImpStatus_Done", _vm.StatusKey);
        Assert.False(_vm.HasPreview);
        Assert.NotEqual(before, Active());
        Assert.Equal(1, _changes);
        Assert.True(_vm.UndoCommand.CanExecute(null));

        await _vm.UndoCommand.ExecuteAsync();

        Assert.Equal("ImpStatus_Undone", _vm.StatusKey);
        Assert.Equal(before, Active());
        Assert.Equal(2, _changes);
        Assert.True(_vm.IsIdle);
    }

    [Fact]
    public async Task Cancel_ClearsThePreview_AndChangesNothing()
    {
        var before = Active();
        await _vm.LoadFileAsync(Vehicle("a.json", "New", "Car", 2012, "Z"));

        await _vm.CancelCommand.ExecuteAsync();

        Assert.Equal("ImpStatus_Cancelled", _vm.StatusKey);
        Assert.False(_vm.HasPreview);
        Assert.Null(_vm.FilePath);
        Assert.Empty(_vm.Rows);
        Assert.Equal(before, Active());
    }

    [Theory]
    [InlineData("bad.txt", "hello", "ImpErr_IMPORT_UNSUPPORTED_FORMAT")]
    [InlineData("bad.json", "{ not json", "ImpErr_IMPORT_MALFORMED")]
    public async Task ARefusedFile_ShowsAReadableReason(string name, string content, string hint)
    {
        await _vm.LoadFileAsync(Write(name, content));

        Assert.Equal("ImpStatus_Failed", _vm.StatusKey);
        Assert.Equal(hint, _vm.ErrorHintKey);
        Assert.False(_vm.HasPreview);
        Assert.False(_vm.ImportCommand.CanExecute(null));
    }

    [Fact]
    public async Task AConflict_Blocks_AndChangingThePolicyRecomputes()
    {
        await _vm.LoadFileAsync(Vehicle("c.json", "seedmake", "one", 2015, "A1"));

        Assert.Equal("ImpStatus_Blocked", _vm.StatusKey);
        Assert.Equal(1, _vm.ConflictCount);
        _vm.IsConfirmed = true;
        Assert.False(_vm.ImportCommand.CanExecute(null));

        _vm.PolicyIndex = (int)ImportPolicy.KeepExisting;
        await _vm.SettledAsync();

        Assert.Equal("ImpStatus_Nothing", _vm.StatusKey);
        Assert.False(_vm.IsConfirmed);
    }

    [Fact]
    public async Task AStalePreview_IsNotReportedAsSuccess()
    {
        await _vm.LoadFileAsync(Vehicle("a.json", "New", "Car", 2012, "Z"));
        var other = UserFileReader.Read(Vehicle("b.json", "Other", "Car", 2012, "Y"));
        Assert.True(_service.Apply(_service.Plan(other, ImportPolicy.AbortOnConflict)).Success);
        var installed = Active();
        _vm.IsConfirmed = true;

        await _vm.ImportCommand.ExecuteAsync();

        Assert.Equal("ImpStatus_Failed", _vm.StatusKey);
        Assert.Equal("ImpErr_IMPORT_PREVIEW_STALE", _vm.ErrorHintKey);
        Assert.False(_vm.HasPreview);
        Assert.Equal(installed, Active());
        Assert.Equal(0, _changes);
    }

    [Fact]
    public async Task Drop_AcceptsExactlyOneFile()
    {
        var file = Vehicle("a.json", "New", "Car", 2012, "Z");

        await _vm.LoadDroppedAsync(new[] { file, file });

        Assert.Equal("ImpStatus_OneFile", _vm.StatusKey);
        Assert.False(_vm.HasPreview);

        await _vm.LoadDroppedAsync(new[] { file });

        Assert.Equal("ImpStatus_Ready", _vm.StatusKey);
        Assert.True(_vm.HasPreview);
    }
}
