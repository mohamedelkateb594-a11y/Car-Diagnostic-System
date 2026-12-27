using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using Contracts;
using Diagnostic.Presentation.Mvvm;
using Microsoft.Extensions.Logging;
using VehicleData;

namespace Diagnostic.Presentation.ViewModels;

/// <summary>One vehicle definition found by the make / model / year / engine search. Keys are resolved in the view.</summary>
public sealed record VehicleMatchRow(string Text, string SourceName, string VerificationKey, string ConfidenceText);

/// <summary>One trouble code DEFINITION. It is reference data, not a code read from a vehicle.</summary>
public sealed record DtcDefinitionRow(string Code, string Description, string SourceId);

/// <summary>One possible variant for a VIN. It is not the identified vehicle until the user confirms it.</summary>
public sealed record VinCandidateRow(
    string Text, string YearsText, string EngineText, string VerificationKey, VehicleVariantInfo Variant);

/// <summary>
/// Vehicle selection from the definition data (make, model, year, engine), the VIN search and the trouble code
/// search box, all through <see cref="VehicleSelectionService"/>. Nothing here talks to a vehicle. A missing value is
/// shown as a dash, a failure is shown with its code, and nothing is substituted for data that is not there.
/// </summary>
public sealed class VehicleSelectionViewModel : OperationScreenViewModel
{
    public const string NoValue = "\u2014";
    public const int DtcResultLimit = 50;

    private readonly VehicleSelectionService _selection;
    private readonly VehicleDataService _data;
    private readonly VehicleDataLoadStatus _loadStatus;
    private readonly AppSession? _session;
    private readonly Func<string?, CancellationToken, Task<OperationResult<VinVehicleSearch>>> _searchByVin;
    private readonly Dictionary<string, string> _sourceNames = new();

    private Task _pending = Task.CompletedTask;
    private string? _selectedMake;
    private string? _selectedModel;
    private int? _selectedYear;
    private string? _selectedEngine;

    private bool _hasData;
    private string? _dataStatusKey;
    private string? _dataDetail;
    private bool _containsSampleData;
    private int? _definitionDataVersion;
    private bool _searched;

    private string? _vinText;
    private string? _vinStateKey;
    private string? _vinWmi;
    private string? _vinYearsText;
    private string? _vinCheckDigitKey;
    private string? _vinManufacturerKey;
    private string? _vinManufacturerText;

    private CancellationTokenSource? _vinSearch;
    private bool _isVinSearching;
    private string? _vinSearchStateKey;
    private string? _vinSearchDetail;
    private bool _vinHasMultipleYears;
    private VinCandidateRow? _selectedVinCandidate;
    private VinCandidateRow? _confirmedVin;

    private string? _dtcQuery;
    private string? _dtcStateKey;
    private string? _dtcStateDetail;

    /// <param name="session">Receives the variant the user confirms, as the reference vehicle.</param>
    /// <param name="vinSearch">Null = <see cref="VehicleSelectionService.SearchByVinAsync"/>. Tests replace it.</param>
    public VehicleSelectionViewModel(
        VehicleSelectionService selection,
        VehicleDataService data,
        VehicleDataLoadStatus loadStatus,
        UpdateTrustStatus trust,
        VinTableStatus vinTable,
        ILogger<VehicleSelectionViewModel>? logger = null,
        AppSession? session = null,
        Func<string?, CancellationToken, Task<OperationResult<VinVehicleSearch>>>? vinSearch = null)
        : base(logger)
    {
        _selection = selection ?? throw new ArgumentNullException(nameof(selection));
        _data = data ?? throw new ArgumentNullException(nameof(data));
        _loadStatus = loadStatus ?? throw new ArgumentNullException(nameof(loadStatus));
        Trust = trust ?? throw new ArgumentNullException(nameof(trust));
        VinTable = vinTable ?? throw new ArgumentNullException(nameof(vinTable));
        _session = session;
        _searchByVin = vinSearch ?? ((vin, ct) => selection.SearchByVinAsync(vin, ct));

        RefreshCommand = Track(new AsyncRelayCommand(RefreshAsync, () => !IsBusy));
        SearchVehiclesCommand = Track(new AsyncRelayCommand(
            SearchVehiclesAsync, () => !IsBusy && _hasData && !string.IsNullOrWhiteSpace(_selectedMake)));
        DecodeVinCommand = Track(new AsyncRelayCommand(
            SearchVinAsync, () => !_isVinSearching && !string.IsNullOrWhiteSpace(_vinText)));
        CancelVinSearchCommand = Track(new AsyncRelayCommand(
            () =>
            {
                _vinSearch?.Cancel();
                return Task.CompletedTask;
            },
            () => _isVinSearching));
        ConfirmVinCandidateCommand = Track(new AsyncRelayCommand(
            () =>
            {
                ConfirmVinCandidate();
                return Task.CompletedTask;
            },
            () => _selectedVinCandidate is not null));

        if (_session is not null)
        {
            _session.PropertyChanged += OnSessionChanged;
        }

        _pending = RefreshAsync();
    }

    /// <summary>Localization keys this screen produces in code (the view adds the ones it names in XAML).</summary>
    public static IReadOnlyList<string> LocalizationKeys { get; } = new[]
    {
        "Sel_DATA_NOT_LOADED", "Sel_INVALID_ARGUMENT", "Sel_INVALID_VIN",
        "VinSel_Valid", "VinSel_Invalid", "VinSel_CheckOk", "VinSel_CheckMismatch",
        "VinSel_MfrFound", "VinSel_MfrUnknown", "VinSel_MfrNoTable",
        "SelDtc_NoResult", "SelDtc_Limit",
        "SelTrust_Provisioned", "SelTrust_None", "SelTrust_Error",
        "SelVinTable_NotLoaded", "SelVinTable_NoRows", "SelVinTable_Rows",
        "DefState_Unavailable", "OpStatus_Failed",
    };

    /// <summary>Keys of the VIN search states; their strings are in Strings.VinSearch.*.xaml.</summary>
    public static IReadOnlyList<string> VinSearchLocalizationKeys { get; } = new[]
    {
        "VinSearch_Running", "VinSearch_Cancelled", "VinSearch_Failed",
        "VinSearch_UnknownWmi", "VinSearch_NoTable", "VinSearch_NoYear", "VinSearch_NoResult",
        "VinSearch_ConfirmOne", "VinSearch_ChooseOne",
    };

    public UpdateTrustStatus Trust { get; }

    public VinTableStatus VinTable { get; }

    public ObservableCollection<string> Makes { get; } = new();

    public ObservableCollection<string> Models { get; } = new();

    public ObservableCollection<int> Years { get; } = new();

    public ObservableCollection<string> Engines { get; } = new();

    public ObservableCollection<VehicleMatchRow> Matches { get; } = new();

    public ObservableCollection<VinCandidateRow> VinCandidates { get; } = new();

    public ObservableCollection<DtcDefinitionRow> DtcResults { get; } = new();

    /// <summary>Reloads the data status and the make list, and clears the selection.</summary>
    public AsyncRelayCommand RefreshCommand { get; }

    public AsyncRelayCommand SearchVehiclesCommand { get; }

    /// <summary>Checks the VIN, then searches the definitions for candidate variants.</summary>
    public AsyncRelayCommand DecodeVinCommand { get; }

    public AsyncRelayCommand CancelVinSearchCommand { get; }

    public AsyncRelayCommand ConfirmVinCandidateCommand { get; }

    /// <summary>Completes when the selection list load started by the last change has finished (used by tests).</summary>
    public Task SettledAsync() => _pending;

    // ---- vehicle picker ----

    public string? SelectedMake
    {
        get => _selectedMake;
        set
        {
            if (!SetProperty(ref _selectedMake, value))
            {
                return;
            }

            Models.Clear();
            Years.Clear();
            Engines.Clear();
            SelectedModel = null;
            SelectedYear = null;
            SelectedEngine = null;
            RaiseCanExecuteChanged();
            _pending = value is string make && !string.IsNullOrWhiteSpace(make)
                ? SafeAsync(() => LoadModelsAsync(make))
                : Task.CompletedTask;
        }
    }

    public string? SelectedModel
    {
        get => _selectedModel;
        set
        {
            if (!SetProperty(ref _selectedModel, value))
            {
                return;
            }

            Years.Clear();
            Engines.Clear();
            SelectedYear = null;
            SelectedEngine = null;
            _pending = _selectedMake is string make && value is string model && !string.IsNullOrWhiteSpace(model)
                ? SafeAsync(() => LoadYearsAsync(make, model))
                : Task.CompletedTask;
        }
    }

    public int? SelectedYear
    {
        get => _selectedYear;
        set
        {
            if (!SetProperty(ref _selectedYear, value))
            {
                return;
            }

            Engines.Clear();
            SelectedEngine = null;
            _pending = value is int year && _selectedMake is string make && _selectedModel is string model
                ? SafeAsync(() => LoadEnginesAsync(make, model, year))
                : Task.CompletedTask;
        }
    }

    public string? SelectedEngine
    {
        get => _selectedEngine;
        set => SetProperty(ref _selectedEngine, value);
    }

    public bool HasData
    {
        get => _hasData;
        private set
        {
            if (SetProperty(ref _hasData, value))
            {
                RaiseCanExecuteChanged();
            }
        }
    }

    /// <summary>"DefState_Unavailable" when no definition data is loaded; otherwise null.</summary>
    public string? DataStatusKey
    {
        get => _dataStatusKey;
        private set => SetProperty(ref _dataStatusKey, value);
    }

    /// <summary>Error code and message of a failed load, shown as-is.</summary>
    public string? DataDetail
    {
        get => _dataDetail;
        private set => SetProperty(ref _dataDetail, value);
    }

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

    /// <summary>True after a search that found nothing.</summary>
    public bool HasNoMatch => _searched && Matches.Count == 0;

    // ---- VIN ----

    public string? VinText
    {
        get => _vinText;
        set
        {
            if (SetProperty(ref _vinText, value))
            {
                ClearVin();
                RaiseCanExecuteChanged();
            }
        }
    }

    /// <summary>"VinSel_Valid" or "VinSel_Invalid" after a decode; null before.</summary>
    public string? VinStateKey
    {
        get => _vinStateKey;
        private set
        {
            if (SetProperty(ref _vinStateKey, value))
            {
                OnPropertyChanged(nameof(HasVinResult));
                OnPropertyChanged(nameof(VinIsValid));
            }
        }
    }

    public bool HasVinResult => _vinStateKey is not null;

    public bool VinIsValid => _vinStateKey == "VinSel_Valid";

    public string? VinWmi
    {
        get => _vinWmi;
        private set => SetProperty(ref _vinWmi, value);
    }

    /// <summary>Candidate model years from the VIN year code, newest first. Not confirmed: the user picks the year.</summary>
    public string? VinYearsText
    {
        get => _vinYearsText;
        private set => SetProperty(ref _vinYearsText, value);
    }

    public string? VinCheckDigitKey
    {
        get => _vinCheckDigitKey;
        private set => SetProperty(ref _vinCheckDigitKey, value);
    }

    /// <summary>"VinSel_MfrFound", "VinSel_MfrUnknown" (table loaded, no row) or "VinSel_MfrNoTable".</summary>
    public string? VinManufacturerKey
    {
        get => _vinManufacturerKey;
        private set => SetProperty(ref _vinManufacturerKey, value);
    }

    public string? VinManufacturerText
    {
        get => _vinManufacturerText;
        private set => SetProperty(ref _vinManufacturerText, value);
    }

    public bool IsVinSearching
    {
        get => _isVinSearching;
        private set
        {
            if (SetProperty(ref _isVinSearching, value))
            {
                RaiseCanExecuteChanged();
            }
        }
    }

    /// <summary>One of <see cref="VinSearchLocalizationKeys"/> or a "Sel_" error key; null before a search.</summary>
    public string? VinSearchStateKey
    {
        get => _vinSearchStateKey;
        private set => SetProperty(ref _vinSearchStateKey, value);
    }

    public string? VinSearchDetail
    {
        get => _vinSearchDetail;
        private set => SetProperty(ref _vinSearchDetail, value);
    }

    /// <summary>True when the VIN year code allows more than one model year.</summary>
    public bool VinHasMultipleYears
    {
        get => _vinHasMultipleYears;
        private set => SetProperty(ref _vinHasMultipleYears, value);
    }

    public bool HasVinCandidates => VinCandidates.Count > 0;

    /// <summary>Never set by the search: only the user selects a candidate.</summary>
    public VinCandidateRow? SelectedVinCandidate
    {
        get => _selectedVinCandidate;
        set
        {
            if (SetProperty(ref _selectedVinCandidate, value))
            {
                RaiseCanExecuteChanged();
            }
        }
    }

    public bool HasConfirmedVin => _confirmedVin is not null;

    public string? ConfirmedVinText => _confirmedVin is { } row ? $"{row.Text} {row.YearsText} {row.EngineText}" : null;

    // ---- trouble code search ----

    /// <summary>Typing searches at once (code prefix, then description words).</summary>
    public string? DtcQuery
    {
        get => _dtcQuery;
        set
        {
            if (SetProperty(ref _dtcQuery, value))
            {
                SearchDtcs();
            }
        }
    }

    public string? DtcStateKey
    {
        get => _dtcStateKey;
        private set => SetProperty(ref _dtcStateKey, value);
    }

    public string? DtcStateDetail
    {
        get => _dtcStateDetail;
        private set => SetProperty(ref _dtcStateDetail, value);
    }

    // ---- update trust and VIN table (status only) ----

    public string TrustStateKey => Trust.HasKeys
        ? "SelTrust_Provisioned"
        : Trust.ErrorCode is null ? "SelTrust_None" : "SelTrust_Error";

    public string? TrustDetail => Trust.ErrorCode is null ? null : $"{Trust.ErrorCode}: {Trust.Message}";

    public string VinTableStateKey => !VinTable.IsLoaded
        ? "SelVinTable_NotLoaded"
        : VinTable.RowCount == 0 ? "SelVinTable_NoRows" : "SelVinTable_Rows";

    public string? VinTableDetail => VinTable.IsLoaded ? null : $"{VinTable.ErrorCode}: {VinTable.Message}";

    // ---- loading ----

    private Task RefreshAsync() => RunBusyAsync(async () =>
    {
        UpdateDataStatus();
        ClearVin();
        SelectedMake = null;
        Makes.Clear();
        if (!HasData)
        {
            return;
        }

        var result = await _selection.GetMakesAsync(CancellationToken.None);
        if (Fill(result, Makes))
        {
            SetStatus(null);
        }
    });

    private void UpdateDataStatus()
    {
        var reader = _data.Reader;
        HasData = reader is not null;
        DataStatusKey = reader is null ? "DefState_Unavailable" : null;
        DataDetail = reader is null && !_loadStatus.IsLoaded ? $"{_loadStatus.ErrorCode}: {_loadStatus.Message}" : null;
        ContainsSampleData = _data.Definitions?.ContainsSampleData ?? false;
        DefinitionDataVersion = _data.Definitions?.DataVersion;
    }

    private async Task LoadModelsAsync(string make)
    {
        var result = await _selection.GetModelsAsync(make, CancellationToken.None);
        if (_selectedMake != make)
        {
            return; // a newer selection replaced this one
        }

        if (Fill(result, Models))
        {
            SetStatus(null);
        }
    }

    private async Task LoadYearsAsync(string make, string model)
    {
        var result = await _selection.GetYearsAsync(make, model, CancellationToken.None);
        if (_selectedMake != make || _selectedModel != model)
        {
            return;
        }

        if (Fill(result, Years))
        {
            SetStatus(null);
        }
    }

    private async Task LoadEnginesAsync(string make, string model, int year)
    {
        var result = await _selection.GetEnginesAsync(make, model, year, CancellationToken.None);
        if (_selectedMake != make || _selectedModel != model || _selectedYear != year)
        {
            return;
        }

        // An empty list means "engine not recorded"; the search still works without one.
        if (Fill(result, Engines))
        {
            SetStatus(null);
        }
    }

    private async Task SafeAsync(Func<Task> work)
    {
        try
        {
            await work();
        }
        catch (OperationCanceledException)
        {
            SetStatus("OpStatus_Cancelled");
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "{Screen}: unexpected failure", nameof(VehicleSelectionViewModel));
            SetStatus("OpStatus_Failed", ex.Message);
        }
    }

    private bool Fill<T>(OperationResult<IReadOnlyList<T>> result, ObservableCollection<T> target)
    {
        target.Clear();
        if (result.Status == OperationStatus.Success && result.Data is not null)
        {
            foreach (var item in result.Data)
            {
                target.Add(item);
            }

            return true;
        }

        ShowFailure(result);
        return false;
    }

    private void ShowFailure<T>(OperationResult<T> result)
        => SetStatus(FailureKey(result), result.Message);

    private static string FailureKey<T>(OperationResult<T> result)
        => result.ErrorCode is null ? "OpStatus_Failed" : $"Sel_{result.ErrorCode}";

    // ---- vehicle search ----

    private Task SearchVehiclesAsync() => RunBusyAsync(async () =>
    {
        Matches.Clear();
        SetSearched(false);

        var result = await _selection.SearchVehiclesAsync(
            _selectedMake, _selectedModel, _selectedYear, _selectedEngine, CancellationToken.None);
        if (result.Status != OperationStatus.Success || result.Data is null)
        {
            ShowFailure(result);
            return;
        }

        foreach (var variant in result.Data.OrderByDescending(item => item.Confidence))
        {
            Matches.Add(new VehicleMatchRow(
                Describe(variant),
                await SourceNameAsync(variant.SourceId),
                VerificationKeyFor(variant),
                variant.Confidence.ToString("0.##", CultureInfo.InvariantCulture)));
        }

        SetSearched(true);
        SetStatus(null);
    });

    private void SetSearched(bool value)
    {
        _searched = value;
        OnPropertyChanged(nameof(HasNoMatch));
    }

    private async Task<string> SourceNameAsync(string sourceId)
    {
        if (_sourceNames.TryGetValue(sourceId, out var cached))
        {
            return cached;
        }

        var reader = _data.Reader;
        var source = reader is null ? null : await reader.GetSourceAsync(sourceId, CancellationToken.None);
        var name = source?.Name ?? sourceId;
        _sourceNames[sourceId] = name;
        return name;
    }

    private static string Describe(VehicleVariantInfo variant)
        => string.Join(
            ' ',
            new[] { variant.Make, variant.Model, DescribeYears(variant), variant.Engine ?? string.Empty }
                .Where(part => part.Length > 0));

    // An imported vehicle is shown as identification data, never with a verification level that suggests support.
    private static string VerificationKeyFor(VehicleVariantInfo variant) =>
        DiagnosticCompatibility.IsIdentityOnly(variant.SourceId)
            ? "DefVerification_IdentityOnly"
            : $"DefVerification_{variant.Verification}";

    private static string DescribeYears(VehicleVariantInfo variant)
        => variant.YearFrom is null
            ? string.Empty
            : variant.YearTo is null
                ? $"{variant.YearFrom}+"
                : $"{variant.YearFrom}\u2013{variant.YearTo}";

    // ---- VIN ----

    private async Task SearchVinAsync()
    {
        var vin = _vinText;
        if (!DecodeVin())
        {
            return;
        }

        var search = new CancellationTokenSource();
        _vinSearch = search;
        var token = search.Token;
        IsVinSearching = true;
        VinSearchStateKey = "VinSearch_Running";
        try
        {
            // WaitAsync lets Cancel take effect even when the search itself does not watch the token.
            var result = await _searchByVin(vin, token).WaitAsync(token);
            token.ThrowIfCancellationRequested();
            if (_vinSearch == search)
            {
                ShowVinSearch(result);
            }
        }
        catch (OperationCanceledException)
        {
            if (_vinSearch == search)
            {
                VinSearchStateKey = "VinSearch_Cancelled";
            }
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "{Screen}: VIN search failed", nameof(VehicleSelectionViewModel));
            if (_vinSearch == search)
            {
                VinSearchStateKey = "VinSearch_Failed";
                VinSearchDetail = ex.Message;
            }
        }
        finally
        {
            // When the VIN was edited meanwhile, ClearVin already reset the state.
            if (_vinSearch == search)
            {
                _vinSearch = null;
                IsVinSearching = false;
            }

            search.Dispose();
        }
    }

    private void ShowVinSearch(OperationResult<VinVehicleSearch> result)
    {
        if (result.Status != OperationStatus.Success || result.Data is null)
        {
            VinSearchStateKey = result.ErrorCode is "DATA_NOT_LOADED" or "INVALID_VIN"
                ? FailureKey(result)
                : "VinSearch_Failed";
            VinSearchDetail = result.Message;
            return;
        }

        var lookup = result.Data.Lookup;
        VinHasMultipleYears = lookup.Vin.ModelYearCandidates.Count > 1;
        foreach (var variant in result.Data.Candidates
                     .OrderBy(item => item.Make).ThenBy(item => item.Model).ThenByDescending(item => item.YearFrom))
        {
            var years = DescribeYears(variant);
            VinCandidates.Add(new VinCandidateRow(
                $"{variant.Make} {variant.Model}",
                years.Length == 0 ? NoValue : years,
                string.IsNullOrWhiteSpace(variant.Engine) ? NoValue : variant.Engine,
                VerificationKeyFor(variant),
                variant));
        }

        OnPropertyChanged(nameof(HasVinCandidates));
        VinSearchStateKey = VinCandidates.Count switch
        {
            1 => "VinSearch_ConfirmOne",
            > 1 => "VinSearch_ChooseOne",
            _ when lookup.Manufacturer is null =>
                lookup.ManufacturerTableLoaded ? "VinSearch_UnknownWmi" : "VinSearch_NoTable",
            _ when lookup.Vin.ModelYearCandidates.Count == 0 => "VinSearch_NoYear",
            _ => "VinSearch_NoResult",
        };
    }

    private void ConfirmVinCandidate()
    {
        if (_selectedVinCandidate is not { } row)
        {
            return;
        }

        _session?.SetReferenceVehicle(row.Variant);
        SetConfirmedVin(row);
    }

    private void SetConfirmedVin(VinCandidateRow? row)
    {
        _confirmedVin = row;
        OnPropertyChanged(nameof(HasConfirmedVin));
        OnPropertyChanged(nameof(ConfirmedVinText));
    }

    // The reference vehicle can be changed or removed elsewhere; do not keep saying it is the confirmed one.
    private void OnSessionChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(AppSession.ReferenceVehicle)
            && _confirmedVin is { } row
            && !Equals(_session?.ReferenceVehicle, row.Variant))
        {
            SetConfirmedVin(null);
        }
    }

    private bool DecodeVin()
    {
        ClearVin();
        var result = _selection.DecodeVin(_vinText);
        if (result.Status != OperationStatus.Success || result.Data is null)
        {
            VinStateKey = "VinSel_Invalid";
            return false;
        }

        var lookup = result.Data;
        VinWmi = lookup.Vin.Wmi;
        VinYearsText = lookup.Vin.ModelYearCandidates.Count == 0
            ? NoValue
            : string.Join(", ", lookup.Vin.ModelYearCandidates.Select(year => year.ToString(CultureInfo.InvariantCulture)));
        VinCheckDigitKey = lookup.Vin.CheckDigitMatches ? "VinSel_CheckOk" : "VinSel_CheckMismatch";
        if (lookup.Manufacturer is not null)
        {
            VinManufacturerKey = "VinSel_MfrFound";
            VinManufacturerText = lookup.Manufacturer.Manufacturer;
        }
        else
        {
            VinManufacturerKey = lookup.ManufacturerTableLoaded ? "VinSel_MfrUnknown" : "VinSel_MfrNoTable";
            VinManufacturerText = null;
        }

        VinStateKey = "VinSel_Valid";
        return true;
    }

    private void ClearVin()
    {
        var running = _vinSearch;
        _vinSearch = null;
        running?.Cancel();
        IsVinSearching = false;

        VinStateKey = null;
        VinWmi = null;
        VinYearsText = null;
        VinCheckDigitKey = null;
        VinManufacturerKey = null;
        VinManufacturerText = null;

        VinCandidates.Clear();
        OnPropertyChanged(nameof(HasVinCandidates));
        SelectedVinCandidate = null;
        VinSearchStateKey = null;
        VinSearchDetail = null;
        VinHasMultipleYears = false;
        SetConfirmedVin(null);
    }

    // ---- trouble code search ----

    private void SearchDtcs()
    {
        DtcResults.Clear();
        DtcStateKey = null;
        DtcStateDetail = null;
        if (string.IsNullOrWhiteSpace(_dtcQuery))
        {
            return;
        }

        var result = _selection.SearchDtcs(_dtcQuery, DtcResultLimit);
        if (result.Status != OperationStatus.Success || result.Data is null)
        {
            DtcStateKey = FailureKey(result);
            DtcStateDetail = result.Message;
            return;
        }

        foreach (var record in result.Data)
        {
            DtcResults.Add(new DtcDefinitionRow(
                record.Code,
                string.IsNullOrWhiteSpace(record.Description) ? NoValue : record.Description,
                string.IsNullOrWhiteSpace(record.SourceId) ? NoValue : record.SourceId));
        }

        DtcStateKey = result.Data.Count == 0
            ? "SelDtc_NoResult"
            : result.Data.Count >= DtcResultLimit ? "SelDtc_Limit" : null;
    }
}
