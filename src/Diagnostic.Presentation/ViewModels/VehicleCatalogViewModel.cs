using System.Collections.ObjectModel;
using System.Globalization;
using Diagnostic.Presentation.Mvvm;
using Diagnostic.Presentation.Vehicles;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using VehicleData;
using VdEcu = VehicleData.EcuInfo;

namespace Diagnostic.Presentation.ViewModels;

/// <summary>One vehicle variant from the definition data, formatted for display. Missing values are a dash.</summary>
public sealed record CatalogVariantItem(
    string DefinitionId,
    string Make,
    string Model,
    string YearsText,
    string EngineText,
    string MarketText,
    string SourceText,
    string VerificationKey)
{
    public string Label => YearsText + " · " + EngineText + " · " + MarketText;
}

/// <summary>One ECU definition for the selected variant, formatted for display.</summary>
public sealed record CatalogEcuItem(
    string DefinitionId,
    string Name,
    string ProtocolText,
    string RequestIdText,
    string ResponseIdText,
    string ServicesText,
    string ApplicabilityKey);

/// <summary>
/// Vehicle selection (make, model, variant) and the ECU definitions of the chosen variant, read from the vehicle
/// definition data. Read-only: nothing here is sent to a car, and a selection is not recorded as the connected
/// vehicle (that is only what the engine reads from the car). Loading, empty and error states are explicit.
/// </summary>
public sealed class VehicleCatalogViewModel : ObservableObject
{
    public const string Missing = "—";

    private readonly VehicleCatalog _catalog;
    private readonly ILogger _logger;

    private IReadOnlyList<VehicleVariantInfo> _all = Array.Empty<VehicleVariantInfo>();
    private CancellationTokenSource? _ecuCts;
    private CatalogState _state;
    private string? _queryFailure;
    private string? _selectedMake;
    private string? _selectedModel;
    private CatalogVariantItem? _selectedVariant;
    private string? _ecusStatusKey;
    private string? _ecusDetail;

    public VehicleCatalogViewModel(VehicleCatalog catalog, ILogger<VehicleCatalogViewModel>? logger = null)
    {
        _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        _logger = (ILogger?)logger ?? NullLogger.Instance;

        RetryCommand = new AsyncRelayCommand(
            async () => { await _catalog.InitializeAsync(); },
            () => State == CatalogState.Unavailable);

        _catalog.StatusChanged += OnCatalogStatusChanged;

        // The catalog may already be loaded (or have failed) before this screen is created.
        PendingRefresh = RefreshAsync();
    }

    public ObservableCollection<string> Makes { get; } = new();

    public ObservableCollection<string> Models { get; } = new();

    public ObservableCollection<CatalogVariantItem> Variants { get; } = new();

    public ObservableCollection<CatalogEcuItem> Ecus { get; } = new();

    public AsyncRelayCommand RetryCommand { get; }

    /// <summary>The last refresh, so tests (and callers) can wait for it.</summary>
    internal Task PendingRefresh { get; private set; }

    /// <summary>The last ECU load, so tests (and callers) can wait for it.</summary>
    internal Task PendingEcuLoad { get; private set; } = Task.CompletedTask;

    public CatalogState State
    {
        get => _state;
        private set
        {
            if (SetProperty(ref _state, value))
            {
                OnPropertyChanged(nameof(IsLoading));
                OnPropertyChanged(nameof(IsLoaded));
                OnPropertyChanged(nameof(IsUnavailable));
                RetryCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public bool IsLoading => State is CatalogState.Loading or CatalogState.NotLoaded;

    public bool IsLoaded => State == CatalogState.Loaded && _queryFailure is null;

    public bool IsUnavailable => State == CatalogState.Unavailable || _queryFailure is not null;

    /// <summary>Resource key for the one-line state of the data: loading, ready, empty or unavailable.</summary>
    public string StatusKey
    {
        get
        {
            if (_queryFailure is not null)
            {
                return "CatUnavailable";
            }

            return State switch
            {
                CatalogState.Loaded => _all.Count == 0 ? "CatEmpty" : "CatReady",
                CatalogState.Unavailable => "CatUnavailable",
                _ => "CatLoading",
            };
        }
    }

    /// <summary>Technical detail for an error (code and message from the data service); null when there is none.</summary>
    public string? StatusDetail
    {
        get
        {
            if (_queryFailure is not null)
            {
                return _queryFailure;
            }

            var status = _catalog.Status;
            return status.State == CatalogState.Unavailable
                ? string.Join(": ", new[] { status.ErrorCode, status.Message }.Where(x => !string.IsNullOrWhiteSpace(x)))
                : null;
        }
    }

    public string DataVersionText => State == CatalogState.Loaded
        ? (_catalog.Status.DataVersion?.ToString(CultureInfo.InvariantCulture) ?? Missing)
        : Missing;

    public string DefinitionFileText => _catalog.DefinitionFilePath;

    /// <summary>True when the loaded data contains rows marked as unverified samples.</summary>
    public bool ShowSampleWarning => State == CatalogState.Loaded && _catalog.Status.ContainsSampleData;

    public string? SelectedMake
    {
        get => _selectedMake;
        set
        {
            if (SetProperty(ref _selectedMake, value))
            {
                RebuildModels();
            }
        }
    }

    public string? SelectedModel
    {
        get => _selectedModel;
        set
        {
            if (SetProperty(ref _selectedModel, value))
            {
                RebuildVariants();
            }
        }
    }

    public CatalogVariantItem? SelectedVariant
    {
        get => _selectedVariant;
        set
        {
            if (SetProperty(ref _selectedVariant, value))
            {
                OnPropertyChanged(nameof(SelectedYearsText));
                OnPropertyChanged(nameof(SelectedEngineText));
                OnPropertyChanged(nameof(SelectedMarketText));
                OnPropertyChanged(nameof(SelectedSourceText));
                OnPropertyChanged(nameof(SelectedVerificationKey));
                PendingEcuLoad = LoadEcusAsync(value);
            }
        }
    }

    public string SelectedYearsText => _selectedVariant?.YearsText ?? Missing;

    public string SelectedEngineText => _selectedVariant?.EngineText ?? Missing;

    public string SelectedMarketText => _selectedVariant?.MarketText ?? Missing;

    public string SelectedSourceText => _selectedVariant?.SourceText ?? Missing;

    /// <summary>Resource key of the verification level of the selected variant's source; null when none is selected.</summary>
    public string? SelectedVerificationKey => _selectedVariant?.VerificationKey;

    /// <summary>Resource key explaining the ECU list (loading, none, failed); null when the list can be shown as is.</summary>
    public string? EcusStatusKey
    {
        get => _ecusStatusKey;
        private set => SetProperty(ref _ecusStatusKey, value);
    }

    public string? EcusDetail
    {
        get => _ecusDetail;
        private set => SetProperty(ref _ecusDetail, value);
    }

    /// <summary>Re-reads the catalog state and the variant list. Selections are cleared (ids are only stable per file).</summary>
    public async Task RefreshAsync()
    {
        _queryFailure = null;
        var status = _catalog.Status;
        State = status.State;

        IReadOnlyList<VehicleVariantInfo> variants = Array.Empty<VehicleVariantInfo>();
        if (status.State == CatalogState.Loaded)
        {
            try
            {
                variants = await _catalog.GetVariantsAsync(CancellationToken.None);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogError(ex, "Reading the vehicle definitions failed.");
                _queryFailure = "DB_QUERY_FAILED: " + ex.Message;
            }
        }

        _all = variants;
        SetSelectedVariantQuietly();
        ResetSelection();
        RebuildMakes();

        OnPropertyChanged(nameof(IsLoaded));
        OnPropertyChanged(nameof(IsUnavailable));
        OnPropertyChanged(nameof(StatusKey));
        OnPropertyChanged(nameof(StatusDetail));
        OnPropertyChanged(nameof(DataVersionText));
        OnPropertyChanged(nameof(ShowSampleWarning));
        RetryCommand.RaiseCanExecuteChanged();
    }

    private void OnCatalogStatusChanged(object? sender, EventArgs e) => PendingRefresh = RefreshAsync();

    private void ResetSelection()
    {
        SelectedMake = null;
    }

    private void SetSelectedVariantQuietly() => SelectedVariant = null;

    private void RebuildMakes()
    {
        Makes.Clear();
        foreach (var make in _all
                     .Select(v => v.Make)
                     .Distinct(StringComparer.OrdinalIgnoreCase)
                     .OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
        {
            Makes.Add(make);
        }

        RebuildModels();
    }

    private void RebuildModels()
    {
        Models.Clear();
        if (_selectedMake is not null)
        {
            foreach (var model in _all
                         .Where(v => string.Equals(v.Make, _selectedMake, StringComparison.OrdinalIgnoreCase))
                         .Select(v => v.Model)
                         .Distinct(StringComparer.OrdinalIgnoreCase)
                         .OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
            {
                Models.Add(model);
            }
        }

        SelectedModel = null;
        RebuildVariants();
    }

    private void RebuildVariants()
    {
        Variants.Clear();
        if (_selectedMake is not null && _selectedModel is not null)
        {
            foreach (var variant in _all.Where(v =>
                         string.Equals(v.Make, _selectedMake, StringComparison.OrdinalIgnoreCase)
                         && string.Equals(v.Model, _selectedModel, StringComparison.OrdinalIgnoreCase)))
            {
                Variants.Add(ToItem(variant));
            }
        }

        SelectedVariant = null;
    }

    private async Task LoadEcusAsync(CatalogVariantItem? variant)
    {
        // A newer selection supersedes any load still running.
        _ecuCts?.Cancel();
        Ecus.Clear();
        EcusDetail = null;

        if (variant is null)
        {
            EcusStatusKey = null;
            return;
        }

        var cts = new CancellationTokenSource();
        _ecuCts = cts;
        EcusStatusKey = "CatEcuLoading";
        try
        {
            var rows = await _catalog.GetEcusAsync(variant.DefinitionId, cts.Token);
            if (cts.IsCancellationRequested)
            {
                return;
            }

            foreach (var ecu in rows)
            {
                Ecus.Add(ToItem(ecu));
            }

            EcusStatusKey = Ecus.Count == 0 ? "CatEcuNone" : null;
        }
        catch (OperationCanceledException)
        {
            // Superseded by a newer selection.
        }
        catch (Exception ex)
        {
            if (cts.IsCancellationRequested)
            {
                return;
            }

            _logger.LogError(ex, "Reading the ECU definitions failed.");
            EcusStatusKey = "CatEcuFailed";
            EcusDetail = ex.Message;
        }
    }

    private static CatalogVariantItem ToItem(VehicleVariantInfo v)
    {
        var years = v.YearFrom switch
        {
            null => Missing,
            { } from when v.YearTo is { } to && to != from => from.ToString(CultureInfo.InvariantCulture) + "–" + to.ToString(CultureInfo.InvariantCulture),
            { } from when v.YearTo is null => from.ToString(CultureInfo.InvariantCulture) + "+",
            { } from => from.ToString(CultureInfo.InvariantCulture),
        };

        return new CatalogVariantItem(
            v.DefinitionId,
            v.Make,
            v.Model,
            years,
            Text(v.Engine),
            Text(v.Market),
            Text(v.SourceId),
            "CatVerification_" + v.Verification);
    }

    private static CatalogEcuItem ToItem(VdEcu e) => new(
        e.EcuDefinitionId,
        e.DisplayName,
        Text(e.System),
        Text(e.RequestCanId),
        Text(e.ResponseCanId),
        e.SupportedServices.Count > 0 ? string.Join(", ", e.SupportedServices) : Missing,
        "CatSupport_" + e.Applicability);

    private static string Text(string? value) => string.IsNullOrWhiteSpace(value) ? Missing : value;
}
