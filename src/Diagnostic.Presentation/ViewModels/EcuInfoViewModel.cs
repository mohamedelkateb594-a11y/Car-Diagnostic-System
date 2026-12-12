using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using Contracts;
using Diagnostic.Presentation.Mvvm;
using Microsoft.Extensions.Logging;
using VehicleData;

namespace Diagnostic.Presentation.ViewModels;

/// <summary>
/// One identification field of an ECU, shown with its own engine status.
/// <paramref name="FieldKey"/> and <paramref name="StatusKey"/> are localization keys resolved in the view;
/// <paramref name="Message"/> is the engine's text and is shown as-is.
/// </summary>
public sealed record EcuInfoRow(
    EcuInfoField Field,
    string FieldKey,
    OperationStatus Status,
    string StatusKey,
    string ValueText,
    string Identifier,
    string? Message);

/// <summary>Where the reference-definition lookup stands. Never implies anything about the connected car.</summary>
public enum DefinitionState
{
    NotLookedUp,
    Unavailable,
    NoVehicle,
    NoMatch,
    Ambiguous,
    Matched,
    Error,
}

/// <summary>Where loading the make / model / year / engine lists stands.</summary>
public enum SelectionLoadState
{
    NotLoaded,
    Loading,
    Ready,
    Empty,
    Unavailable,
    Error,
}

/// <summary>
/// One ECU DEFINITION from the definition file. It is reference data, not an ECU found in the scan.
/// <paramref name="NameMatchKey"/> only says whether its name equals the name of the ECU selected from the last scan.
/// </summary>
public sealed record EcuDefinitionRow(
    string DisplayName,
    string SystemName,
    string CanIds,
    string SourceName,
    string VerificationKey,
    string ApplicabilityKey,
    string NameMatchKey);

/// <summary>
/// Shows two clearly separate things for the ECU selected from the last full scan:
/// (1) what the ECU itself reported, read through <see cref="IDiagnosticService.ReadEcuInfoAsync"/>, and
/// (2) reference definitions for a vehicle, from <see cref="VehicleDataService"/>. The second never replaces,
/// fills in or corrects the first. The vehicle for (2) is the make / model / year / engine the user chose from the
/// definition lists (<see cref="VehicleSelectionService"/>), or else the vehicle identity of the current session.
/// Read-only.
/// </summary>
public sealed class EcuInfoViewModel : EcuScopedViewModel
{
    /// <summary>Shown where there is no value. A missing value is never replaced by a default.</summary>
    public const string NoValue = "\u2014";

    private const string SourceSession = "DefVehicleSrcSession";
    private const string SourceManual = "DefVehicleSrcManual";

    private readonly IDiagnosticService _diagnostics;
    private readonly VehicleDataService _vehicleData;
    private readonly VehicleDataLoadStatus _loadStatus;
    private readonly VehicleSelectionService _selection;

    private IReadOnlyList<EcuDefinitionRow> _definitionRows = Array.Empty<EcuDefinitionRow>();
    private DefinitionState _definitionState = DefinitionState.NotLookedUp;
    private string? _definitionDetail;
    private string? _definitionVehicleSourceKey;
    private string? _variantText;
    private string? _variantSourceName;
    private string? _variantVerificationKey;
    private bool _containsSampleData;
    private int? _definitionDataVersion;

    private SelectionLoadState _selectionState = SelectionLoadState.NotLoaded;
    private string? _selectionDetail;
    private string? _selectedMake;
    private string? _selectedModel;
    private int? _selectedYear;
    private string? _selectedEngine;

    public EcuInfoViewModel(
        IDiagnosticService diagnostics,
        AppSession session,
        VehicleDataService vehicleData,
        VehicleDataLoadStatus loadStatus,
        VehicleSelectionService? selection = null,
        ILogger<EcuInfoViewModel>? logger = null)
        : base(session, logger)
    {
        _diagnostics = diagnostics ?? throw new ArgumentNullException(nameof(diagnostics));
        _vehicleData = vehicleData ?? throw new ArgumentNullException(nameof(vehicleData));
        _loadStatus = loadStatus ?? throw new ArgumentNullException(nameof(loadStatus));
        _selection = selection ?? new VehicleSelectionService(vehicleData);

        ReadCommand = Track(new AsyncRelayCommand(
            ReadAsync, () => !IsBusy && Session.IsActive && SelectedEcu is not null));
        LookupDefinitionsCommand = Track(new AsyncRelayCommand(
            LookupDefinitionsAsync, () => !IsBusy));
        LoadSelectionCommand = Track(new AsyncRelayCommand(
            LoadSelectionAsync, () => !IsBusy));
        UseSessionVehicleCommand = Track(new AsyncRelayCommand(
            () => SelectMakeAsync(null), () => !IsBusy && _selectedMake is not null));

        PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(SelectedEcu))
            {
                RefreshNameMatches();
            }
        };
        Session.PropertyChanged += OnSessionChanged;
    }

    /// <summary>What the ECU reported (one row per field, each with its own engine status).</summary>
    public ObservableCollection<EcuInfoRow> Rows { get; } = new();

    /// <summary>Reference ECU definitions of the matched vehicle. Separate from <see cref="Rows"/> on purpose.</summary>
    public ObservableCollection<EcuDefinitionRow> EcuDefinitions { get; } = new();

    /// <summary>Makes listed in the definition data.</summary>
    public ObservableCollection<string> Makes { get; } = new();

    /// <summary>Models of <see cref="SelectedMake"/> listed in the definition data.</summary>
    public ObservableCollection<string> Models { get; } = new();

    /// <summary>Model years of the selected make and model, newest first.</summary>
    public ObservableCollection<int> Years { get; } = new();

    /// <summary>Engines recorded for the selection. Empty means "not recorded", not "no engine".</summary>
    public ObservableCollection<string> Engines { get; } = new();

    /// <summary>Reads the ECU through the engine, then looks up reference definitions.</summary>
    public AsyncRelayCommand ReadCommand { get; }

    /// <summary>Looks up reference definitions only (works without an ECU read).</summary>
    public AsyncRelayCommand LookupDefinitionsCommand { get; }

    /// <summary>(Re)loads the list of makes and clears the choice below it.</summary>
    public AsyncRelayCommand LoadSelectionCommand { get; }

    /// <summary>Drops the chosen make / model / year / engine, so the session vehicle is used again.</summary>
    public AsyncRelayCommand UseSessionVehicleCommand { get; }

    /// <summary>Source label of the rows above: the real engine, or the simulated one.</summary>
    public string LiveSourceKey => Session.IsSimulated ? "EcuSrcLiveSimulated" : "EcuSrcLive";

    // ---- make / model / year / engine ----

    public SelectionLoadState SelectionLoad => _selectionState;

    public string SelectionStateKey => $"SelState_{_selectionState}";

    public bool NeedsSelectionLoad => _selectionState != SelectionLoadState.Ready;

    public bool CanSelect => _selectionState == SelectionLoadState.Ready;

    public string? SelectionDetail
    {
        get => _selectionDetail;
        private set
        {
            if (SetProperty(ref _selectionDetail, value))
            {
                OnPropertyChanged(nameof(HasSelectionDetail));
            }
        }
    }

    public bool HasSelectionDetail => !string.IsNullOrWhiteSpace(_selectionDetail);

    // The setters are what the combo boxes call. Each change cascades through the Select...Async methods, which
    // tests await directly. Fields are updated before any list is cleared, so the clearing cannot re-enter a setter.
    public string? SelectedMake
    {
        get => _selectedMake;
        set
        {
            if (_selectedMake != value)
            {
                _ = SelectMakeAsync(value);
            }
        }
    }

    public string? SelectedModel
    {
        get => _selectedModel;
        set
        {
            if (_selectedModel != value)
            {
                _ = SelectModelAsync(value);
            }
        }
    }

    public int? SelectedYear
    {
        get => _selectedYear;
        set
        {
            if (_selectedYear != value)
            {
                _ = SelectYearAsync(value);
            }
        }
    }

    public string? SelectedEngine
    {
        get => _selectedEngine;
        set => SelectEngine(value);
    }

    /// <summary>A year is chosen but the definition data records no engine for it.</summary>
    public bool EnginesNotRecorded => _selectedYear is not null && Engines.Count == 0 && CanSelect;

    // ---- reference definitions ----

    public DefinitionState DefinitionLookup => _definitionState;

    public string DefinitionStatusKey => $"DefState_{_definitionState}";

    public bool HasMatchedVariant => _definitionState == DefinitionState.Matched;

    /// <summary>Where the vehicle of the last lookup came from: the user's choice or the session. Null before a lookup.</summary>
    public string? DefinitionVehicleSourceKey
    {
        get => _definitionVehicleSourceKey;
        private set
        {
            if (SetProperty(ref _definitionVehicleSourceKey, value))
            {
                OnPropertyChanged(nameof(HasDefinitionVehicleSource));
            }
        }
    }

    public bool HasDefinitionVehicleSource => _definitionVehicleSourceKey is not null;

    /// <summary>Technical text from the data layer (error code and message) or a count; shown as-is.</summary>
    public string? DefinitionDetail
    {
        get => _definitionDetail;
        private set
        {
            if (SetProperty(ref _definitionDetail, value))
            {
                OnPropertyChanged(nameof(HasDefinitionDetail));
            }
        }
    }

    public bool HasDefinitionDetail => !string.IsNullOrWhiteSpace(_definitionDetail);

    public string? VariantText
    {
        get => _variantText;
        private set => SetProperty(ref _variantText, value);
    }

    public string? VariantSourceName
    {
        get => _variantSourceName;
        private set => SetProperty(ref _variantSourceName, value);
    }

    public string? VariantVerificationKey
    {
        get => _variantVerificationKey;
        private set => SetProperty(ref _variantVerificationKey, value);
    }

    /// <summary>True when the loaded definition file contains sample (unverified) data.</summary>
    public bool ContainsSampleData
    {
        get => _containsSampleData;
        private set => SetProperty(ref _containsSampleData, value);
    }

    public int? DefinitionDataVersion
    {
        get => _definitionDataVersion;
        private set => SetProperty(ref _definitionDataVersion, value);
    }

    protected override void OnEcusRefreshed()
    {
        Rows.Clear();
        ClearDefinitions();
    }

    private void OnSessionChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(AppSession.Vehicle))
        {
            // The definitions were matched to a vehicle that is no longer the current one.
            ClearDefinitions();
        }
        else if (e.PropertyName == nameof(AppSession.Info))
        {
            OnPropertyChanged(nameof(LiveSourceKey));
        }
    }

    // ---- selection lists ----

    private async Task LoadSelectionAsync()
    {
        ResetSelection();
        SetSelectionState(SelectionLoadState.Loading, null);

        if (!await FillAsync(_selection.GetMakesAsync(CancellationToken.None), Makes))
        {
            return;
        }

        SetSelectionState(Makes.Count == 0 ? SelectionLoadState.Empty : SelectionLoadState.Ready, null);
    }

    public async Task SelectMakeAsync(string? make)
    {
        if (_selectedMake == make)
        {
            return;
        }

        _selectedMake = make;
        OnPropertyChanged(nameof(SelectedMake));
        ClearBelow(models: true, years: true, engines: true);
        ClearDefinitions();
        RaiseCanExecuteChanged();

        if (!string.IsNullOrWhiteSpace(make))
        {
            await FillAsync(_selection.GetModelsAsync(make, CancellationToken.None), Models);
        }
    }

    public async Task SelectModelAsync(string? model)
    {
        if (_selectedModel == model)
        {
            return;
        }

        _selectedModel = model;
        OnPropertyChanged(nameof(SelectedModel));
        ClearBelow(models: false, years: true, engines: true);
        ClearDefinitions();

        if (!string.IsNullOrWhiteSpace(model))
        {
            await FillAsync(_selection.GetYearsAsync(_selectedMake, model, CancellationToken.None), Years);
        }
    }

    public async Task SelectYearAsync(int? year)
    {
        if (_selectedYear == year)
        {
            return;
        }

        _selectedYear = year;
        OnPropertyChanged(nameof(SelectedYear));
        ClearBelow(models: false, years: false, engines: true);
        ClearDefinitions();

        if (year is not null)
        {
            await FillAsync(
                _selection.GetEnginesAsync(_selectedMake, _selectedModel, year.Value, CancellationToken.None), Engines);
        }

        OnPropertyChanged(nameof(EnginesNotRecorded));
    }

    public void SelectEngine(string? engine)
    {
        if (_selectedEngine == engine)
        {
            return;
        }

        _selectedEngine = engine;
        OnPropertyChanged(nameof(SelectedEngine));
        ClearDefinitions();
    }

    private void ResetSelection()
    {
        _selectedMake = null;
        OnPropertyChanged(nameof(SelectedMake));
        Makes.Clear();
        ClearBelow(models: true, years: true, engines: true);
        ClearDefinitions();
        RaiseCanExecuteChanged();
    }

    // Fields first, then the lists: clearing a list makes its combo box write null back into the setter, which
    // then finds nothing to do.
    private void ClearBelow(bool models, bool years, bool engines)
    {
        if (models)
        {
            _selectedModel = null;
            OnPropertyChanged(nameof(SelectedModel));
        }

        if (models || years)
        {
            _selectedYear = null;
            OnPropertyChanged(nameof(SelectedYear));
        }

        if (models || years || engines)
        {
            _selectedEngine = null;
            OnPropertyChanged(nameof(SelectedEngine));
        }

        if (models)
        {
            Models.Clear();
        }

        if (models || years)
        {
            Years.Clear();
        }

        Engines.Clear();
        OnPropertyChanged(nameof(EnginesNotRecorded));
    }

    private async Task<bool> FillAsync<T>(Task<OperationResult<IReadOnlyList<T>>> query, ObservableCollection<T> target)
    {
        target.Clear();
        try
        {
            var result = await query;
            if (result.Status != OperationStatus.Success || result.Data is null)
            {
                SetSelectionState(
                    result.ErrorCode == "DATA_NOT_LOADED" ? SelectionLoadState.Unavailable : SelectionLoadState.Error,
                    $"{result.ErrorCode}: {result.Message}");
                return false;
            }

            foreach (var item in result.Data)
            {
                target.Add(item);
            }

            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            SetSelectionState(SelectionLoadState.Error, ex.Message);
            return false;
        }
    }

    private void SetSelectionState(SelectionLoadState state, string? detail)
    {
        SelectionDetail = detail;
        if (_selectionState != state)
        {
            _selectionState = state;
            OnPropertyChanged(nameof(SelectionLoad));
            OnPropertyChanged(nameof(SelectionStateKey));
            OnPropertyChanged(nameof(NeedsSelectionLoad));
            OnPropertyChanged(nameof(CanSelect));
        }
    }

    // ---- the live read and reference definitions ----

    private Task ReadAsync() => RunBusyAsync(async () =>
    {
        var info = Session.Info;
        var ecu = SelectedEcu;
        if (info is null || ecu is null)
        {
            return;
        }

        var result = await _diagnostics.ReadEcuInfoAsync(info.SessionId, ecu.EcuId, CancellationToken.None);

        Rows.Clear();

        // Data is present even when the overall status is a failure (each entry carries its own status),
        // and null only when no read was possible.
        if (result.Data is not null)
        {
            foreach (var entry in result.Data.Entries)
            {
                Rows.Add(new EcuInfoRow(
                    entry.Field,
                    $"EcuField_{entry.Field}",
                    entry.Status,
                    $"OpStatus_{entry.Status}",
                    ValueFor(entry),
                    entry.Identifier,
                    entry.Message));
            }
        }

        // Reference definitions are independent of the read above and never feed into its rows.
        await LoadDefinitionsAsync();

        SetResultStatus(result);
    });

    private Task LookupDefinitionsAsync() => RunBusyAsync(LoadDefinitionsAsync);

    // The user's choice wins; otherwise the vehicle identity the session holds. Nothing else is ever assumed.
    private (string? Vin, string? Make, string? Model, int? Year, string? Engine, string SourceKey)? ResolveVehicle()
    {
        if (!string.IsNullOrWhiteSpace(_selectedMake) && !string.IsNullOrWhiteSpace(_selectedModel))
        {
            return (null, _selectedMake, _selectedModel, _selectedYear, _selectedEngine, SourceManual);
        }

        var vehicle = Session.Vehicle;
        return vehicle is null
            ? null
            : (vehicle.Vin, vehicle.Make, vehicle.Model, vehicle.ModelYear, vehicle.Engine, SourceSession);
    }

    private async Task LoadDefinitionsAsync()
    {
        ClearDefinitions();

        var reader = _vehicleData.Reader;
        if (reader is null)
        {
            // No data was loaded: say so, with the reason, and show nothing in its place.
            SetState(
                DefinitionState.Unavailable,
                _loadStatus.IsLoaded ? null : $"{_loadStatus.ErrorCode}: {_loadStatus.Message}");
            return;
        }

        DefinitionDataVersion = _vehicleData.Definitions?.DataVersion;
        ContainsSampleData = _vehicleData.Definitions?.ContainsSampleData ?? false;

        var resolved = ResolveVehicle();
        var hasVin = !string.IsNullOrWhiteSpace(resolved?.Vin);
        var hasMakeModel = !string.IsNullOrWhiteSpace(resolved?.Make) && !string.IsNullOrWhiteSpace(resolved?.Model);
        if (resolved is null || (!hasVin && !hasMakeModel))
        {
            SetState(DefinitionState.NoVehicle, null);
            return;
        }

        var vehicle = resolved.Value;
        DefinitionVehicleSourceKey = vehicle.SourceKey;

        try
        {
            IReadOnlyList<VehicleVariantInfo> variants = Array.Empty<VehicleVariantInfo>();
            if (hasVin)
            {
                variants = await reader.FindByVinAsync(vehicle.Vin!, CancellationToken.None);
            }

            if (variants.Count == 0 && hasMakeModel)
            {
                variants = await reader.SearchAsync(
                    vehicle.Make, vehicle.Model, vehicle.Year, vehicle.Engine, CancellationToken.None);
            }

            var ordered = variants.OrderByDescending(variant => variant.Confidence).ToList();
            if (ordered.Count == 0)
            {
                SetState(DefinitionState.NoMatch, null);
                return;
            }

            // Two equally good candidates: picking one would be a guess, so none is shown.
            if (ordered.Count > 1 && ordered[0].Confidence == ordered[1].Confidence)
            {
                SetState(DefinitionState.Ambiguous, ordered.Count.ToString(CultureInfo.InvariantCulture));
                return;
            }

            var best = ordered[0];
            var sources = new Dictionary<string, DataSourceRecord?>();

            async Task<DataSourceRecord?> SourceAsync(string sourceId)
            {
                if (!sources.TryGetValue(sourceId, out var cached))
                {
                    cached = await reader.GetSourceAsync(sourceId, CancellationToken.None);
                    sources[sourceId] = cached;
                }

                return cached;
            }

            var variantSource = await SourceAsync(best.SourceId);
            VariantText = Describe(best);
            VariantSourceName = variantSource?.Name ?? best.SourceId;
            VariantVerificationKey = $"DefVerification_{best.Verification}";

            var ecus = await reader.GetEcusAsync(best.DefinitionId, CancellationToken.None);
            var rows = new List<EcuDefinitionRow>();
            foreach (var ecu in ecus)
            {
                var source = await SourceAsync(ecu.SourceId);
                rows.Add(new EcuDefinitionRow(
                    ecu.DisplayName,
                    ecu.System ?? NoValue,
                    ecu.RequestCanId is null && ecu.ResponseCanId is null
                        ? NoValue
                        : $"{ecu.RequestCanId ?? NoValue} / {ecu.ResponseCanId ?? NoValue}",
                    source?.Name ?? ecu.SourceId,
                    source is null ? "DefVerification_Unknown" : $"DefVerification_{source.Verification}",
                    $"DefSupport_{ecu.Applicability}",
                    "DefMatchNoEcu"));
            }

            _definitionRows = rows;
            SetState(DefinitionState.Matched, null);
            RefreshNameMatches();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            var sourceKey = DefinitionVehicleSourceKey;
            ClearDefinitions();
            DefinitionVehicleSourceKey = sourceKey;
            SetState(DefinitionState.Error, ex.Message);
        }
    }

    // Only a hint: the definition is not the ECU found in the scan, and says nothing about what this car supports.
    private void RefreshNameMatches()
    {
        var selectedName = SelectedEcu?.DisplayName?.Trim();

        EcuDefinitions.Clear();
        foreach (var row in _definitionRows)
        {
            var key = string.IsNullOrEmpty(selectedName)
                ? "DefMatchNoEcu"
                : string.Equals(row.DisplayName.Trim(), selectedName, StringComparison.OrdinalIgnoreCase)
                    ? "DefMatchYes"
                    : "DefMatchNo";
            EcuDefinitions.Add(row with { NameMatchKey = key });
        }
    }

    private void ClearDefinitions()
    {
        _definitionRows = Array.Empty<EcuDefinitionRow>();
        EcuDefinitions.Clear();
        VariantText = null;
        VariantSourceName = null;
        VariantVerificationKey = null;
        ContainsSampleData = false;
        DefinitionDataVersion = null;
        DefinitionVehicleSourceKey = null;
        SetState(DefinitionState.NotLookedUp, null);
    }

    private void SetState(DefinitionState state, string? detail)
    {
        DefinitionDetail = detail;
        if (_definitionState != state)
        {
            _definitionState = state;
            OnPropertyChanged(nameof(DefinitionLookup));
            OnPropertyChanged(nameof(DefinitionStatusKey));
            OnPropertyChanged(nameof(HasMatchedVariant));
        }
    }

    private static string Describe(VehicleVariantInfo variant)
    {
        var years = variant.YearFrom is null
            ? string.Empty
            : variant.YearTo is null
                ? $"{variant.YearFrom}+"
                : $"{variant.YearFrom}\u2013{variant.YearTo}";
        return string.Join(
            ' ',
            new[] { variant.Make, variant.Model, years, variant.Engine ?? string.Empty }.Where(part => part.Length > 0));
    }

    // Success: the text. PartialSuccess: data arrived but is not readable text, so the hex is shown.
    // Any other status: there is no value.
    private static string ValueFor(EcuInfoEntry entry) => entry.Status switch
    {
        OperationStatus.Success => entry.Value ?? NoValue,
        OperationStatus.PartialSuccess => entry.RawValue ?? NoValue,
        _ => NoValue,
    };
}
