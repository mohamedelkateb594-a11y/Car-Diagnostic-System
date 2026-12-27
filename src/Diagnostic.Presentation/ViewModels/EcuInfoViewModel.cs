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
/// (2) reference definitions for the vehicle, from <see cref="VehicleDataService"/>. The second never replaces,
/// fills in or corrects the first. Read-only.
/// The definitions follow the user's chosen reference vehicle by themselves: choosing, changing or removing it
/// refreshes them without a button press.
/// </summary>
public sealed class EcuInfoViewModel : EcuScopedViewModel
{
    /// <summary>Shown where there is no value. A missing value is never replaced by a default.</summary>
    public const string NoValue = "\u2014";

    private readonly IDiagnosticService _diagnostics;
    private readonly VehicleDataService _vehicleData;
    private readonly VehicleDataLoadStatus _loadStatus;

    private IReadOnlyList<EcuDefinitionRow> _definitionRows = Array.Empty<EcuDefinitionRow>();
    private DefinitionState _definitionState = DefinitionState.NotLookedUp;
    private bool _fromReference;
    private VehicleVariantInfo? _lastReference;
    private int _loadStamp;
    private int _requestGeneration;
    private Task _refreshTask = Task.CompletedTask;
    private string? _definitionDetail;
    private string? _variantText;
    private string? _variantSourceName;
    private string? _variantVerificationKey;
    private bool _containsSampleData;
    private int? _definitionDataVersion;

    public EcuInfoViewModel(
        IDiagnosticService diagnostics,
        AppSession session,
        VehicleDataService vehicleData,
        VehicleDataLoadStatus loadStatus,
        ILogger<EcuInfoViewModel>? logger = null)
        : base(session, logger)
    {
        _diagnostics = diagnostics ?? throw new ArgumentNullException(nameof(diagnostics));
        _vehicleData = vehicleData ?? throw new ArgumentNullException(nameof(vehicleData));
        _loadStatus = loadStatus ?? throw new ArgumentNullException(nameof(loadStatus));

        ReadCommand = Track(new AsyncRelayCommand(
            ReadAsync, () => !IsBusy && Session.IsActive && SelectedEcu is not null));
        LookupDefinitionsCommand = Track(new AsyncRelayCommand(
            LookupDefinitionsAsync, () => !IsBusy));

        _lastReference = Session.ReferenceVehicle;

        PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(SelectedEcu))
            {
                RefreshNameMatches();
                UpdateAvailabilityStatus();
            }
        };
        Session.PropertyChanged += OnSessionChanged;
    }

    /// <summary>What the ECU reported (one row per field, each with its own engine status).</summary>
    public ObservableCollection<EcuInfoRow> Rows { get; } = new();

    /// <summary>Reference ECU definitions of the matched vehicle. Separate from <see cref="Rows"/> on purpose.</summary>
    public ObservableCollection<EcuDefinitionRow> EcuDefinitions { get; } = new();

    /// <summary>Reads the ECU through the engine, then looks up reference definitions.</summary>
    public AsyncRelayCommand ReadCommand { get; }

    /// <summary>Looks up reference definitions only (works without an ECU read).</summary>
    public AsyncRelayCommand LookupDefinitionsCommand { get; }

    /// <summary>
    /// Completes when the last automatic refresh (started by a change of the reference vehicle) has finished.
    /// Lets tests and callers wait for the screen to settle; it never throws.
    /// </summary>
    public Task PendingRefresh => _refreshTask;

    /// <summary>Source label of the rows above: the real engine, or the simulated one.</summary>
    public string LiveSourceKey => Session.IsSimulated ? "EcuSrcLiveSimulated" : "EcuSrcLive";

    public DefinitionState DefinitionLookup => _definitionState;

    /// <summary>A match that came from the user's own choice is labelled as such.</summary>
    public string DefinitionStatusKey => _definitionState == DefinitionState.Matched && _fromReference
        ? "DefState_MatchedManual"
        : $"DefState_{_definitionState}";

    public bool HasMatchedVariant => _definitionState == DefinitionState.Matched;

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
        UpdateAvailabilityStatus();

        // A hand-picked reference does not depend on the scan, so it is shown again, now with the name hints.
        if (Session.ReferenceVehicle is not null)
        {
            ScheduleRefresh();
        }
    }

    private void OnSessionChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(AppSession.ReferenceVehicle))
        {
            var current = Session.ReferenceVehicle;
            if (!Equals(current, _lastReference))
            {
                _lastReference = current;
                ClearDefinitions();

                // Chosen, changed or removed: look the definitions up again by themselves. Without a reference
                // this falls back to the connected car's own identity, or says that there is no vehicle.
                ScheduleRefresh();
            }
        }
        else if (e.PropertyName == nameof(AppSession.Vehicle))
        {
            // The definitions of a hand-picked reference do not depend on the car, so they stay.
            if (_lastReference is null)
            {
                // They were matched to a vehicle that is no longer the current one.
                ClearDefinitions();
            }
        }
        else if (e.PropertyName == nameof(AppSession.Info))
        {
            OnPropertyChanged(nameof(LiveSourceKey));
            UpdateAvailabilityStatus();
        }
    }

    /// <summary>
    /// Says why there is nothing to show yet: no session, or an ECU that was not read. "No scan" has its own hint in the
    /// view. Never overwrites the status of a read that produced rows.
    /// </summary>
    private void UpdateAvailabilityStatus()
    {
        if (Rows.Count > 0 || IsBusy)
        {
            return;
        }

        if (!Session.IsActive)
        {
            SetStatus("EcuInfoNoSession");
        }
        else if (SelectedEcu is null)
        {
            SetStatus(null);
        }
        else
        {
            SetStatus("EcuInfoNotRead");
        }
    }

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

    // Refreshes run one after another, and a request that a newer one has replaced is skipped.
    private void ScheduleRefresh()
    {
        var generation = ++_requestGeneration;
        _refreshTask = RefreshAsync(_refreshTask, generation);
    }

    private async Task RefreshAsync(Task previous, int generation)
    {
        await previous;
        if (generation != _requestGeneration)
        {
            return;
        }

        try
        {
            await LoadDefinitionsAsync();
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "{Screen}: refreshing the definitions failed", nameof(EcuInfoViewModel));
            SetState(DefinitionState.Error, ex.Message);
        }
    }

    private async Task LoadDefinitionsAsync()
    {
        // A newer load started meanwhile makes this one stale: it must not write anything after that.
        var stamp = ++_loadStamp;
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

        var reference = Session.ReferenceVehicle;
        var vehicle = Session.Vehicle;
        var hasVin = !string.IsNullOrWhiteSpace(vehicle?.Vin);
        var hasMakeModel = !string.IsNullOrWhiteSpace(vehicle?.Make) && !string.IsNullOrWhiteSpace(vehicle?.Model);
        if (reference is null && (vehicle is null || (!hasVin && !hasMakeModel)))
        {
            SetState(DefinitionState.NoVehicle, null);
            return;
        }

        try
        {
            IReadOnlyList<VehicleVariantInfo> variants = Array.Empty<VehicleVariantInfo>();
            if (reference is not null)
            {
                // The user's explicit choice replaces the search; the car's own identity is left untouched.
                variants = new[] { reference };
            }
            else
            {
                if (hasVin)
                {
                    variants = await reader.FindByVinAsync(vehicle!.Vin!, CancellationToken.None);
                }

                if (variants.Count == 0 && hasMakeModel)
                {
                    variants = await reader.SearchAsync(
                        vehicle!.Make, vehicle.Model, vehicle.ModelYear, vehicle.Engine, CancellationToken.None);
                }
            }

            if (stamp != _loadStamp)
            {
                return;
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

            if (stamp != _loadStamp)
            {
                return;
            }

            VariantText = Describe(best);
            VariantSourceName = variantSource?.Name ?? best.SourceId;
            VariantVerificationKey = DiagnosticCompatibility.IsIdentityOnly(best.SourceId)
                ? "DefVerification_IdentityOnly"
                : $"DefVerification_{best.Verification}";
            _definitionRows = rows;
            _fromReference = reference is not null;
            SetState(DefinitionState.Matched, null);
            RefreshNameMatches();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            if (stamp != _loadStamp)
            {
                return;
            }

            ClearDefinitions();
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
        SetState(DefinitionState.NotLookedUp, null);
        _fromReference = false;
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
