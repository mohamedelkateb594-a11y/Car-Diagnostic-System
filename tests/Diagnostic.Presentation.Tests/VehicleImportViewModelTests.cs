using Diagnostic.Presentation.ViewModels;
using VehicleData;
using VehicleData.Import;
using Xunit;

namespace Diagnostic.Presentation.Tests;

/// <summary>The guided workflow: preview, confirmation, cancel, import and undo.</summary>
public sealed class VehicleImportViewModelTests : IDisposable
{
    private const string Seed = """
        {"meta":{"format_version":1,"data_version":1},
         "sources":[{"key":"s","name":"test","license":"test-only","verification":"standard"}],
         "manufacturers":[]}
        """;

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "vd-vm-" + Guid.NewGuid().ToString("N"));
    private readonly string _data;
    private readonly string _file;
    private readonly VehicleImportViewModel _viewModel;
    private int _changes;

    public VehicleImportViewModelTests()
    {
        Directory.CreateDirectory(_dir);
        _data = Path.Combine(_dir, "vehicle-definitions.json");
        _file = Path.Combine(_dir, "user.json");
        File.WriteAllText(_data, Seed);
        File.WriteAllBytes(_file, ImportTemplates.Json());
        var service = new VehicleDataService(_data);
        service.Load();
        _viewModel = new VehicleImportViewModel(new VehicleImportService(service, () => null));
        _viewModel.DataChanged += () => _changes++;
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static async Task WaitFor(Func<bool> condition)
    {
        for (var i = 0; i < 500 && !condition(); i++)
        {
            await Task.Delay(10);
        }

        Assert.True(condition());
    }

    [Fact]
    public async Task Import_needs_confirmation_and_cancel_changes_nothing()
    {
        await _viewModel.LoadFileAsync(_file);

        Assert.True(_viewModel.HasPreview);
        Assert.Equal(2, _viewModel.AddCount);
        Assert.False(_viewModel.ImportCommand.CanExecute(null));
        _viewModel.IsConfirmed = true;
        Assert.True(_viewModel.ImportCommand.CanExecute(null));

        _viewModel.CancelCommand.Execute(null);

        await WaitFor(() => !_viewModel.HasPreview);
        Assert.False(_viewModel.IsConfirmed);
        Assert.Empty(_viewModel.Rows);
        Assert.Equal(Seed, File.ReadAllText(_data));
        Assert.Equal(0, _changes);
    }

    [Fact]
    public async Task Confirmed_import_reports_and_can_be_undone()
    {
        await _viewModel.LoadFileAsync(_file);
        _viewModel.IsConfirmed = true;

        _viewModel.ImportCommand.Execute(null);
        await WaitFor(() => _changes == 1 && _viewModel.UndoCommand.CanExecute(null));
        Assert.NotEqual(Seed, File.ReadAllText(_data));

        _viewModel.UndoCommand.Execute(null);
        await WaitFor(() => _changes == 2);
        Assert.Equal(Seed, File.ReadAllText(_data));
    }
}
