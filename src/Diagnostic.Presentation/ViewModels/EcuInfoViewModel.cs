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
/// fills in or corrects the first. The vehicle for (2) is the make / model / year / engine chosen on the Vehicle
/// Selection screen (<see cref="VehicleSelectionViewModel"/>), else the vehicle identity of the current session, else
/// a VIN checked on the Vehicle Selection screen. Read-only.
/// </summary>
public sealed class EcuInfoViewModel : EcuScopedViewModel
{
    /// <summary>Shown where there is no value. A missing value is never replaced by a default.</summary>
    public const string NoValue = "\u2014";

    public const string SourceSelection = "DefVehicleSrcSelection";
    public const string SourceSession = "DefVehicleSrcSession";
    public const string SourceSelectionVin = "DefVehicleSrcSelectionVin";

    private readonly IDiagnosticService _diagnostics;
    private readonly VehicleDataService _vehicleData;
    private readonly VehicleDataLoadStatus _loadStatus;

    private IReadOnlyList<EcuDefinitionRow> _definitionRows = Array.Empty<EcuDefinitionRow>();
    private DefinitionState _definitionState = DefinitionState.NotLookedUp;
    private string? _definitionDetail;
    private string? _definitionVehicleSourceKey;
    private string? _variantText;
    private string? _variantSourceName;
    private string? _variantVerificationKey;
    private bool _containsSampleData;
    private int? _definitionDataVersion;

    /// <param name="selection">
    /// The Vehicle Selection screen's view model (a singleton shared with that screen). Null only where no such screen
    /// exists; then the session vehicle is the only source.
    /// </param>
    public EcuInfoViewModel(
        IDiagnosticService diagnostics,
        AppSession session,
        VehicleDataService vehicleData,
        VehicleDataLoadStatus loadStatus,
        VehicleSelectionViewModel? selection = null,
        ILogger<EcuInfoViewModel>? logger = null)
        : base(session, logger)
    {
        _diagnostics = diagnostics ?? throw new ArgumentNullException(nameof(diagnostics));
        _vehicleData = vehicleData ?? throw new ArgumentNullException(nameof(vehicleData));
        _loadStatus = loadStatus ?? throw new ArgumentNullException(nameof(loadStatus));
        Selection = selection;

        ReadCommand = Track(new AsyncRelayCommand(
            ReadAsync, () => !IsBusy && Session.IsActive && SelectedEcu is not null));
        LookupDefinitionsCommand = Track(new AsyncRelayCommand(
            LookupDefinitionsAsync, () => !IsBusy));

        PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(SelectedEcu))
            {
                RefreshNameMatches();
            }
        };
        Session.PropertyChanged += OnSessionChanged;

        if (selection is not null)
        {
            selection.PropertyChanged += OnSelectionChanged;
            selection.Makes.CollectionChanged += (_, _) => OnPropertyChanged(nameof(SelectionContextKey));
        }
    }

    /// <summary>What the ECU reported (one row per field, each with its own engine status).</summary>
    public ObservableCollection<EcuInfoRow> Rows { get; } = new();

    /// <summary>Reference ECU definitions of the matched vehicle. Separate from <see cref="Rows"/> on purpose.</summary>
    public ObservableCollection<EcuDefinitionRow> EcuDefinitions { get; } = new();

    /// <summary>Reads the ECU through the engine, then looks up reference definitions.</summary>
    public AsyncRelayCommand ReadCommand { get; }

    /// <summary>Looks up reference definitions only (works without an ECU read).</summary>
    public AsyncRelayCommand LookupDefinitionsCommand { get; }

    /// <summary>Source label of the rows above: the real engine, or the simulated one.</summary>
    public string LiveSourceKey => Session.IsSimulated ? "EcuSrcLiveSimulated" : "EcuSrcLive";

    // ---- the choice made on the Vehicle Selection screen (read only here) ----

    /// <summary>The Vehicle Selection screen's state: make / model / year / engine lists, VIN check, status.</summary>
    public VehicleSelectionViewModel? Selection { get; }

    /// <summary>
    /// Loading / Unavailable / Empty / Chosen / None, from the Vehicle Selection screen. Resolved in the view.
    /// </summary>
    public string SelectionContextKey
    {
        get
        {
            if (Selection is null)
            {
                return "EcuSelCtx_None";
            }

            if (Selection.IsBusy)
            {
                return "EcuSelCtx_Loading";
            }

            if (!Selection.HasData)
            {
                return "EcuSelCtx_Unavailable";
            }

            if (Selection.Makes.Count == 0)
            {
                return "EcuSelCtx_Empty";
            }

            return HasChosenVehicle ? "EcuSelCtx_Chosen" : "EcuSelCtx_None";
        }
    }

    /// <summary>A problem the Vehicle Selection screen reported (its own status key), else null.</summary>
    public string? SelectionErrorKey => Selection?.StatusKey;

    /// <summary>The service's own message for that problem, shown as-is.</summary>
    public string? SelectionErrorDetail => Selection?.StatusDetail;

    public bool HasSelectionError => !string.IsNullOrEmpty(Selection?.StatusKey);

    public bool HasChosenVehicle =>
        !string.IsNullOrWhiteSpace(Selection?.SelectedMake) && !string.IsNullOrWhiteSpace(Selection?.SelectedModel);

    /// <summary>Make, model, year and engine as chosen, e.g. "Make Model 2019 Engine"; null when nothing is chosen.</summary>
    public string? ChosenVehicleText => HasChosenVehicle
        ? string.Join(
            ' ',
            new[]
            {
                Selection!.SelectedMake,
                Selection.SelectedModel,
                Selection.SelectedYear?.ToString(CultureInfo.InvariantCulture),
                Selection.SelectedEngine,
            }.Where(part => !string.IsNullOrWhiteSpace(part)))
        : null;

    /// <summary>A VIN that passed the offline structure check on the Vehicle Selection screen.</summary>
    public bool HasSelectionVin => Selection is { VinIsValid: true };

    // ---- reference definitions ----

    public DefinitionState DefinitionLookup => _definitionState;

    public string DefinitionStatusKey => $"DefState_{_definitionState}";

    public bool HasMatchedVariant => _definitionState == DefinitionState.Matched;

    /// <summary>Where the vehicle of the last lookup came from. Null before a lookup.</summary>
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

    // Any change of the choice or of the checked VIN makes the definitions found earlier stale.
    private void OnSelectionChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(VehicleSelectionViewModel.SelectedMake):
            case nameof(VehicleSelectionViewModel.SelectedModel):
            case nameof(VehicleSelectionViewModel.SelectedYear):
            case nameof(VehicleSelectionViewModel.SelectedEngine):
                ClearDefinitions();
                OnPropertyChanged(nameof(HasChosenVehicle));
                OnPropertyChanged(nameof(ChosenVehicleText));
                OnPropertyChanged(nameof(SelectionContextKey));
                break;
            case nameof(VehicleSelectionViewModel.VinStateKey):
                ClearDefinitions();
                OnPropertyChanged(nameof(HasSelectionVin));
                break;
            case nameof(VehicleSelectionViewModel.IsBusy):
            case nameof(VehicleSelectionViewModel.HasData):
                OnPropertyChanged(nameof(SelectionContextKey));
                break;
            case nameof(VehicleSelectionViewModel.StatusKey):
            case nameof(VehicleSelectionViewModel.StatusDetail):
                OnPropertyChanged(nameof(SelectionErrorKey));
                OnPropertyChanged(nameof(SelectionErrorDetail));
                OnPropertyChanged(nameof(HasSelectionError));
                break;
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

    // Priority: what the user chose on the Vehicle Selection screen; else the session vehicle; else a VIN checked
    // there. Nothing else is ever assumed. A valid VIN from that screen accompanies a chosen vehicle.
    private (string? Vin, string? Make, string? Model, int? Year, string? Engine, string SourceKey)? ResolveVehicle()
    {
        var selection = Selection;
        var selectionVin = selection is { VinIsValid: true } ? selection.VinText?.Trim() : null;

        if (HasChosenVehicle)
        {
            return (selectionVin, selection!.SelectedMake, selection.SelectedModel, selection.SelectedYear,
                selection.SelectedEngine, SourceSelection);
        }

        var vehicle = Session.Vehicle;
        if (vehicle is not null)
        {
            return (vehicle.Vin, vehicle.Make, vehicle.Model, vehicle.ModelYear, vehicle.Engine, SourceSession);
        }

        return string.IsNullOrWhiteSpace(selectionVin)
            ? null
            : (selectionVin, null, null, null, null, SourceSelectionVin);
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
