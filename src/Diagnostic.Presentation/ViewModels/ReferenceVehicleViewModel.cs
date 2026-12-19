using System.Collections.ObjectModel;
using System.ComponentModel;
using Contracts;
using Diagnostic.Presentation.Mvvm;
using Microsoft.Extensions.Logging;
using VehicleData;

namespace Diagnostic.Presentation.ViewModels;

/// <summary>One definition the user can pick as the reference vehicle.</summary>
public sealed record ReferenceCandidate(string Text, VehicleVariantInfo Variant);

/// <summary>
/// Lets the user adopt one of the definitions matching the Vehicle Selection picker as the reference vehicle that
/// ECU Info looks up. Nothing is chosen automatically and nothing here talks to a vehicle.
/// It also says where the data on screen comes from (simulated session or connected device, and whether the
/// definition file contains sample data), using only facts the session and the data layer report.
/// </summary>
public sealed class ReferenceVehicleViewModel : OperationScreenViewModel
{
    private readonly VehicleSelectionViewModel _picker;
    private readonly VehicleSelectionService _selection;
    private readonly VehicleDataService _vehicleData;
    private readonly AppSession _session;
    private ReferenceCandidate? _selected;
    private bool _noMatch;

    public ReferenceVehicleViewModel(
        VehicleSelectionViewModel picker,
        VehicleSelectionService selection,
        VehicleDataService vehicleData,
        AppSession session,
        ILogger<ReferenceVehicleViewModel>? logger = null)
        : base(logger)
    {
        _picker = picker ?? throw new ArgumentNullException(nameof(picker));
        _selection = selection ?? throw new ArgumentNullException(nameof(selection));
        _vehicleData = vehicleData ?? throw new ArgumentNullException(nameof(vehicleData));
        _session = session ?? throw new ArgumentNullException(nameof(session));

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
        }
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
