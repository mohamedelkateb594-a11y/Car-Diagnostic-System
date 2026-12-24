using System.Collections.ObjectModel;
using Diagnostic.Presentation.Mvvm;
using Microsoft.Extensions.Logging;
using VehicleData.Import;

namespace Diagnostic.Presentation.ViewModels;

/// <summary>One preview line. Keys are resolved in the view.</summary>
public sealed record ImportRowView(string KindKey, string Name, string ActionKey, string Detail);

/// <summary>Guided import: choose a file, preview, choose a policy, confirm, import, report, undo.</summary>
public sealed class VehicleImportViewModel : OperationScreenViewModel
{
    public const int PreviewLimit = 500;

    private readonly VehicleImportService _service;
    private ImportDocument? _document;
    private ImportPlan? _plan;
    private string? _filePath;
    private int _policyIndex;
    private bool _confirmed;
    private string? _formatKey;

    public VehicleImportViewModel(VehicleImportService service, ILogger<VehicleImportViewModel>? logger = null)
        : base(logger)
    {
        _service = service ?? throw new ArgumentNullException(nameof(service));
        ImportCommand = Track(new AsyncRelayCommand(
            ImportAsync, () => !IsBusy && _confirmed && _plan is { CanApply: true }));
        CancelCommand = Track(new AsyncRelayCommand(
            () =>
            {
                Reset();
                FilePath = null;
                SetStatus("ImpStatus_Cancelled");
                return Task.CompletedTask;
            },
            () => !IsBusy && _document is not null));
        UndoCommand = Track(new AsyncRelayCommand(UndoAsync, () => !IsBusy && _service.CanUndo));
    }

    /// <summary>Raised after the installed data changed, so other screens can reload.</summary>
    public event Action? DataChanged;

    public ObservableCollection<ImportRowView> Rows { get; } = new();

    public AsyncRelayCommand ImportCommand { get; }

    public AsyncRelayCommand CancelCommand { get; }

    public AsyncRelayCommand UndoCommand { get; }

    public string? FilePath
    {
        get => _filePath;
        private set => SetProperty(ref _filePath, value);
    }

    public string? FormatKey
    {
        get => _formatKey;
        private set => SetProperty(ref _formatKey, value);
    }

    /// <summary>Index of <see cref="ImportPolicy"/>; changing it recomputes the preview.</summary>
    public int PolicyIndex
    {
        get => _policyIndex;
        set
        {
            if (SetProperty(ref _policyIndex, value) && _document is not null && !IsBusy)
            {
                _ = RunBusyAsync(PreviewAsync);
            }
        }
    }

    /// <summary>The user's explicit confirmation; cleared whenever the preview changes.</summary>
    public bool IsConfirmed
    {
        get => _confirmed;
        set
        {
            if (SetProperty(ref _confirmed, value))
            {
                RaiseCanExecuteChanged();
            }
        }
    }

    public bool HasPreview => _plan is not null;

    public int AddCount => _plan?.Count(ImportAction.Add) ?? 0;

    public int DuplicateCount => _plan?.Count(ImportAction.Duplicate) ?? 0;

    public int ConflictCount => _plan?.Conflicts ?? 0;

    public int RemoveCount => _plan?.Count(ImportAction.Remove) ?? 0;

    public int IgnoredCount => _plan?.IgnoredDiagnosticEntries ?? 0;

    /// <summary>True when the list shows only the first <see cref="PreviewLimit"/> rows.</summary>
    public bool IsTruncated => _plan is not null && _plan.Rows.Count > PreviewLimit;

    public Task LoadFileAsync(string path)
    {
        if (IsBusy)
        {
            return Task.CompletedTask;
        }

        return RunBusyAsync(async () =>
        {
            Reset();
            FilePath = path;
            SetStatus("ImpStatus_Reading");
            try
            {
                _document = await Task.Run(() => UserFileReader.Read(path));
                FormatKey = $"ImpFormat_{_document.Format}";
            }
            catch (ImportException ex)
            {
                SetStatus("ImpStatus_Failed", $"{ex.Code}: {ex.Message}");
                return;
            }

            await PreviewAsync();
        });
    }

    private async Task PreviewAsync()
    {
        var document = _document!;
        var policy = (ImportPolicy)Math.Clamp(_policyIndex, 0, 2);
        ClearPlan();
        try
        {
            _plan = await Task.Run(() => _service.Plan(document, policy));
        }
        catch (ImportException ex)
        {
            SetStatus("ImpStatus_Failed", $"{ex.Code}: {ex.Message}");
            return;
        }

        // Conflicts and additions first, so a truncated list never hides them behind duplicates.
        foreach (var row in _plan.Rows.OrderBy(r => r.Action == ImportAction.Duplicate).Take(PreviewLimit))
        {
            Rows.Add(new ImportRowView($"ImpKind_{row.Kind}", row.Name, $"ImpAction_{row.Action}", row.Detail));
        }

        RaisePreview();
        SetStatus(_plan.CanApply
            ? "ImpStatus_Ready"
            : _plan.Count(ImportAction.Blocked) > 0 ? "ImpStatus_Blocked" : "ImpStatus_Nothing");
    }

    private Task ImportAsync() => RunBusyAsync(async () =>
    {
        var plan = _plan!;
        SetStatus("ImpStatus_Importing");
        var result = await Task.Run(() => _service.Apply(plan));
        if (!result.Success)
        {
            SetStatus("ImpStatus_Failed", $"{result.Code}: {result.Message}");
            return;
        }

        _document = null;
        ClearPlan();
        SetStatus("ImpStatus_Done", $"+{result.Added} / ~{result.Replaced} / ={result.Skipped}");
        DataChanged?.Invoke();
    });

    private Task UndoAsync() => RunBusyAsync(async () =>
    {
        var result = await Task.Run(_service.Undo);
        if (!result.Success)
        {
            SetStatus("ImpStatus_Failed", $"{result.Code}: {result.Message}");
            return;
        }

        Reset();
        SetStatus("ImpStatus_Undone");
        DataChanged?.Invoke();
    });

    private void Reset()
    {
        _document = null;
        FormatKey = null;
        ClearPlan();
        SetStatus(null);
    }

    private void ClearPlan()
    {
        _plan = null;
        Rows.Clear();
        IsConfirmed = false;
        RaisePreview();
    }

    private void RaisePreview()
    {
        OnPropertyChanged(nameof(HasPreview));
        OnPropertyChanged(nameof(AddCount));
        OnPropertyChanged(nameof(DuplicateCount));
        OnPropertyChanged(nameof(ConflictCount));
        OnPropertyChanged(nameof(RemoveCount));
        OnPropertyChanged(nameof(IgnoredCount));
        OnPropertyChanged(nameof(IsTruncated));
        RaiseCanExecuteChanged();
    }
}
