using System.Collections.ObjectModel;
using System.ComponentModel;
using Contracts;
using Diagnostic.Presentation.Mvvm;
using Diagnostic.Presentation.Services;
using Microsoft.Extensions.Logging;
using VehicleData;
using VerificationLevel = Diagnostic.Presentation.Services.VerificationLevel;

namespace Diagnostic.Presentation.ViewModels;

/// <summary>One definition the user can pick as the reference vehicle.</summary>
public sealed record ReferenceCandidate(string Text, VehicleVariantInfo Variant);

/// <summary>
/// Lets the user adopt one of the definitions matching the Vehicle Selection picker as the reference vehicle that
/// ECU Info looks up. Nothing is chosen automatically and nothing here talks to a vehicle.
/// It also says where the data on screen comes from (simulated session or connected device, whether the
/// definition file contains sample data) and how far the setup is verified, using only facts the session, the data
/// layer and the verification source report.
/// </summary>
public sealed class ReferenceVehicleViewModel : OperationScreenViewModel
{
    private readonly VehicleSelectionViewModel _picker;
    private readonly VehicleSelectionService _selection;
    private readonly VehicleDataService _vehicleData;
    private readonly AppSession _session;
    private readonly IDataVerificationSource _verification;
    private ReferenceCandidate? _selected;
    private bool _noMatch;

    public ReferenceVehicleViewModel(
        VehicleSelectionViewModel picker,
        VehicleSelectionService selection,
        VehicleDataService vehicleData,
        AppSession session,
        IDataVerificationSource? verification = null,
        ILogger<ReferenceVehicleViewModel>? logger = null)
        : base(logger)
    {
        _picker = picker ?? throw new ArgumentNullException(nameof(picker));
        _selection = selection ?? throw new ArgumentNullException(nameof(selection));
        _vehicleData = vehicleData ?? throw new ArgumentNullException(nameof(vehicleData));
        _session = session ?? throw new ArgumentNullException(nameof(session));
        _verification = verification ?? new SessionVerificationSource(session);

        LoadCommand = Track(new AsyncRelayCommand(
            LoadAsync, () => !IsBusy && !string.IsNullOrWhiteSpace(_picker.SelectedMake)));
        UseCommand = Track(new AsyncRelayCommand(
            () =>
            {
                if (_selected is not null)
                {
                    _session.SetReferenceVehicle(_selected.Variant);
                }

                return Task.CompletedTask;
            },
            () => !IsBusy && _selected is not null));
        ClearCommand = Track(new AsyncRelayCommand(
            () =>
            {
                _session.SetReferenceVehicle(null);
                return Task.CompletedTask;
            },
            () => !IsBusy && _session.ReferenceVehicle is not null));

        _picker.PropertyChanged += OnPickerChanged;
        _session.PropertyChanged += OnSessionChanged;
        _verification.Changed += (_, _) => RaiseVerificationChanged();
    }

    public ObservableCollection<ReferenceCandidate> Candidates { get; } = new();

    public ReferenceCandidate? SelectedCandidate
    {
        get => _selected;
        set
        {
            if (SetProperty(ref _selected, value))
            {
                RaiseCanExecuteChanged();
            }
        }
    }

    /// <summary>True after a search that found nothing.</summary>
    public bool HasNoMatch
    {
        get => _noMatch;
        private set => SetProperty(ref _noMatch, value);
    }

    public bool HasActive => _session.ReferenceVehicle is not null;

    public string? ActiveText => _session.ReferenceVehicle is { } variant ? Describe(variant) : null;

    /// <summary>
    /// Where the session's values come from: no session, the built-in simulator, or the connected device.
    /// "Connected device" says only where the values come from; it is not a statement that they were verified.
    /// </summary>
    public string SessionOriginKey => !_session.IsActive
        ? "OriginSession_None"
        : _session.IsSimulated
            ? "OriginSession_Simulated"
            : "OriginSession_Live";

    /// <summary>State of the reference definition file: not loaded, containing sample data, or loaded.</summary>
    public string DefinitionsOriginKey => _vehicleData.Reader is null
        ? "OriginDefs_Unavailable"
        : _vehicleData.Definitions?.ContainsSampleData == true
            ? "OriginDefs_Sample"
            : "OriginDefs_Loaded";

    /// <summary>
    /// The status that is shown. Rules: no session shows nothing; a simulated session is always Simulated, whatever a
    /// source says; a verified claim without a named source is shown as Unverified.
    /// </summary>
    public DataVerification? Verification
    {
        get
        {
            if (!_session.IsActive)
            {
                return null;
            }

            if (_session.IsSimulated)
            {
                return new DataVerification(VerificationLevel.Simulated);
            }

            var reported = _verification.Current;
            if (reported is null || reported.Level == VerificationLevel.Simulated)
            {
                // A real session that nothing marks as verified (or a source that contradicts the session).
                return new DataVerification(VerificationLevel.Unverified, null, reported?.Detail);
            }

            if (reported.Level == VerificationLevel.VerifiedOnHardware && string.IsNullOrWhiteSpace(reported.SourceName))
            {
                return reported with { Level = VerificationLevel.Unverified };
            }

            return reported;
        }
    }

    public string VerificationLevelKey => Verification?.Level switch
    {
        VerificationLevel.Simulated => "Verification_Simulated",
        VerificationLevel.Unverified => "Verification_Unverified",
        VerificationLevel.VerifiedOnHardware => "Verification_Verified",
        _ => "Verification_None",
    };

    /// <summary>The source line is shown for real setups only: it says who verified it, or that nothing is recorded.</summary>
    public bool HasVerificationSourceLine =>
        Verification?.Level is VerificationLevel.Unverified or VerificationLevel.VerifiedOnHardware;

    public string VerificationSourceKey => Verification?.Level == VerificationLevel.VerifiedOnHardware
        ? "VerificationSource_Named"
        : "VerificationSource_None";

    public string? VerificationSourceName => Verification?.Level == VerificationLevel.VerifiedOnHardware
        ? Verification.SourceName
        : null;

    public bool HasVerificationSourceName => !string.IsNullOrWhiteSpace(VerificationSourceName);

    /// <summary>Free text from the source, shown as written.</summary>
    public string? VerificationDetail => Verification?.Detail;

    public bool HasVerificationDetail => !string.IsNullOrWhiteSpace(VerificationDetail);

    public AsyncRelayCommand LoadCommand { get; }

    public AsyncRelayCommand UseCommand { get; }

    public AsyncRelayCommand ClearCommand { get; }

    private Task LoadAsync() => RunBusyAsync(async () =>
    {
        ClearCandidates();
        var make = _picker.SelectedMake;
        var model = _picker.SelectedModel;
        var year = _picker.SelectedYear;
        var engine = _picker.SelectedEngine;

        var result = await _selection.SearchVehiclesAsync(make, model, year, engine, CancellationToken.None);
        if (make != _picker.SelectedMake || model != _picker.SelectedModel
            || year != _picker.SelectedYear || engine != _picker.SelectedEngine)
        {
            return; // the picker moved on while searching
        }

        if (result.Status != OperationStatus.Success || result.Data is null)
        {
            SetStatus("OpStatus_Failed", result.Message);
            return;
        }

        foreach (var variant in result.Data.OrderByDescending(item => item.Confidence))
        {
            Candidates.Add(new ReferenceCandidate(Describe(variant), variant));
        }

        HasNoMatch = Candidates.Count == 0;
        SetStatus(null);
    });

    private void OnPickerChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(VehicleSelectionViewModel.SelectedMake)
            or nameof(VehicleSelectionViewModel.SelectedModel)
            or nameof(VehicleSelectionViewModel.SelectedYear)
            or nameof(VehicleSelectionViewModel.SelectedEngine))
        {
            ClearCandidates();
            RaiseCanExecuteChanged();
        }
    }

    private void OnSessionChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(AppSession.ReferenceVehicle))
        {
            OnPropertyChanged(nameof(HasActive));
            OnPropertyChanged(nameof(ActiveText));
            RaiseCanExecuteChanged();
        }
        else if (e.PropertyName is nameof(AppSession.IsActive) or nameof(AppSession.IsSimulated))
        {
            OnPropertyChanged(nameof(SessionOriginKey));
            RaiseVerificationChanged();
        }
    }

    private void RaiseVerificationChanged()
    {
        OnPropertyChanged(nameof(Verification));
        OnPropertyChanged(nameof(VerificationLevelKey));
        OnPropertyChanged(nameof(HasVerificationSourceLine));
        OnPropertyChanged(nameof(VerificationSourceKey));
        OnPropertyChanged(nameof(VerificationSourceName));
        OnPropertyChanged(nameof(HasVerificationSourceName));
        OnPropertyChanged(nameof(VerificationDetail));
        OnPropertyChanged(nameof(HasVerificationDetail));
    }

    private void ClearCandidates()
    {
        Candidates.Clear();
        SelectedCandidate = null;
        HasNoMatch = false;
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
}
