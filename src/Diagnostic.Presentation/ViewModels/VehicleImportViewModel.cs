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

    private static readonly string[] KnownCodes =
    {
        "IMPORT_NOT_FOUND", "IMPORT_TOO_LARGE", "IMPORT_UNSUPPORTED_FORMAT", "IMPORT_MALFORMED", "IMPORT_IO_ERROR",
        "IMPORT_MISSING_PART", "IMPORT_ZIP_ENTRY", "IMPORT_SCHEMA_UNSUPPORTED", "IMPORT_XLSX_FORMULA",
        "IMPORT_UNKNOWN_SHEET", "IMPORT_COLUMNS", "IMPORT_VALUE", "IMPORT_NO_SOURCES", "IMPORT_ORPHAN_ROW",
        "IMPORT_DUPLICATE_ROW", "IMPORT_NO_ACTIVE_DATA", "IMPORT_PREVIEW_STALE", "IMPORT_LOAD_FAILED_ROLLED_BACK",
        "IMPORT_UNDO_STALE", "TRUST_NO_KEYS", "UPDATE_NOT_NEWER", "DEFS_INVALID", "PAYLOAD_HASH_MISMATCH",
    };

    private readonly VehicleImportService _service;
    private ImportDocument? _document;
    private ImportPlan? _plan;
    private Task _pending = Task.CompletedTask;
    private string? _filePath;
    private int _policyIndex;
    private bool _confirmed;
    private string? _formatKey;
    private string? _errorHintKey;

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
        PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(IsBusy))
            {
                OnPropertyChanged(nameof(IsIdle));
            }
        };
    }

    /// <summary>Raised after the installed data changed, so other screens can reload.</summary>
    public event Action? DataChanged;

    /// <summary>Keys of the readable error explanations; their strings are in Strings.Import.*.xaml.</summary>
    public static IReadOnlyList<string> ErrorHintKeys { get; } =
        KnownCodes.Append("Other").Select(code => $"ImpErr_{code}").ToArray();

    public ObservableCollection<ImportRowView> Rows { get; } = new();

    public AsyncRelayCommand ImportCommand { get; }

    public AsyncRelayCommand CancelCommand { get; }

    public AsyncRelayCommand UndoCommand { get; }

    /// <summary>False while a file is read or written; the view locks the policy and the confirmation then.</summary>
    public bool IsIdle => !IsBusy;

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

    /// <summary>Readable explanation of the last failure; the code and service message stay in StatusDetail.</summary>
    public string? ErrorHintKey
    {
        get => _errorHintKey;
        private set => SetProperty(ref _errorHintKey, value);
    }

    /// <summary>Index of <see cref="ImportPolicy"/>; changing it recomputes the preview. Ignored while busy.</summary>
    public int PolicyIndex
    {
        get => _policyIndex;
        set
        {
            if (IsBusy)
            {
                OnPropertyChanged();
                return;
            }

            if (SetProperty(ref _policyIndex, value) && _document is not null)
            {
                _pending = RunBusyAsync(PreviewAsync);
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

    /// <summary>Completes when the preview started by the last policy change has finished (used by tests).</summary>
    public Task SettledAsync() => _pending;

    /// <summary>Drag and drop: exactly one file is accepted; anything else is reported and changes nothing.</summary>
    public Task LoadDroppedAsync(IReadOnlyList<string>? files)
    {
        if (IsBusy)
        {
            return Task.CompletedTask;
        }

        if (files is not { Count: 1 })
        {
            ErrorHintKey = null;
            SetStatus("ImpStatus_OneFile");
            return Task.CompletedTask;
        }

        return LoadFileAsync(files[0]);
    }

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
                Fail("ImpStatus_Failed", ex.Code, ex.Message);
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
            Fail("ImpStatus_Failed", ex.Code, ex.Message);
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
            // The preview no longer describes what would happen: the file has to be analyzed again.
            _document = null;
            ClearPlan();
            Fail("ImpStatus_Failed", result.Code, result.Message);
            return;
        }

        _document = null;
        ClearPlan();
        SetStatus("ImpStatus_Done", $"+{result.Added} / ~{result.Replaced} / ={result.Skipped}");
        DataChanged?.Invoke();
    });

    private Task UndoAsync() => RunBusyAsync(async () =>
    {
        ErrorHintKey = null;
        var result = await Task.Run(_service.Undo);
        if (!result.Success)
        {
            Fail("ImpStatus_UndoFailed", result.Code, result.Message);
            return;
        }

        Reset();
        SetStatus("ImpStatus_Undone");
        DataChanged?.Invoke();
    });

    private void Fail(string statusKey, string code, string message)
    {
        SetStatus(statusKey, $"{code}: {message}");
        ErrorHintKey = KnownCodes.Contains(code) ? $"ImpErr_{code}" : "ImpErr_Other";
    }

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
        ErrorHintKey = null;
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
