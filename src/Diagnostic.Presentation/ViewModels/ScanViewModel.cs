using System.Collections.ObjectModel;
using System.ComponentModel;
using Contracts;
using Diagnostic.Presentation.Mvvm;
using Microsoft.Extensions.Logging;

namespace Diagnostic.Presentation.ViewModels;

/// <param name="StatusKey">Localization key, e.g. EcuStatus_Responded.</param>
public sealed record EcuRow(string EcuId, string DisplayName, string StatusKey, int DtcCount, string? Notes);

public sealed class ScanViewModel : OperationScreenViewModel
{
    private const string RespondedKey = "EcuStatus_Responded";

    private readonly IDiagnosticService _diagnostics;
    private EcuRow? _selectedRow;

    public ScanViewModel(
        IDiagnosticService diagnostics,
        AppSession session,
        ILogger<ScanViewModel>? logger = null)
        : base(logger)
    {
        _diagnostics = diagnostics ?? throw new ArgumentNullException(nameof(diagnostics));
        Session = session ?? throw new ArgumentNullException(nameof(session));
        ObserveSession(Session);
        Session.PropertyChanged += OnSessionChanged;
        Rows.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasRows));

        RunCommand = Track(new AsyncRelayCommand(RunAsync, () => !IsBusy && Session.IsActive));
    }

    public AppSession Session { get; }

    public ObservableCollection<EcuRow> Rows { get; } = new();

    public bool HasRows => Rows.Count > 0;

    public AsyncRelayCommand RunCommand { get; }

    /// <summary>
    /// The row the user clicked. Choosing a row whose ECU responded selects that ECU for the trouble code, live data,
    /// freeze frame and ECU info screens; an ECU that did not respond cannot be selected.
    /// </summary>
    public EcuRow? SelectedRow
    {
        get => _selectedRow;
        set
        {
            if (!SetProperty(ref _selectedRow, value) || value is null)
            {
                return;
            }

            if (value.StatusKey == RespondedKey && Session.SelectEcu(value.EcuId))
            {
                RaiseSelectionChanged();
            }
            else
            {
                SetStatus("ScanNotSelectable");
            }
        }
    }

    /// <summary>The ECU the other screens are working with, as "name (id)"; null when none is selected.</summary>
    public string? SelectedEcuText => Rows.FirstOrDefault(row => row.EcuId == Session.SelectedEcuId) is { } row
        ? $"{row.DisplayName} ({row.EcuId})"
        : null;

    public bool HasSelectedEcu => SelectedEcuText is not null;

    private Task RunAsync() => RunBusyAsync(async () =>
    {
        var info = Session.Info;
        if (info is null)
        {
            return;
        }

        var result = await _diagnostics.FullScanAsync(info.SessionId, CancellationToken.None);

        // The engine returns the ECU list even when the ECU failed (Timeout, TransportError, ...),
        // so rows are shown whenever Data is present; the status line carries the result.
        if (result.Data is not null)
        {
            Rows.Clear();
            foreach (var ecu in result.Data)
            {
                Rows.Add(new EcuRow(ecu.EcuId, ecu.DisplayName, $"EcuStatus_{ecu.Status}", ecu.Dtcs.Count, ecu.Notes));
            }

            Session.SetScan(result.Data);
            SyncSelectedRow();
        }

        SetResultStatus(result);
    });

    private void OnSessionChanged(object? sender, PropertyChangedEventArgs e)
    {
        // A new or ended session makes the old rows meaningless.
        if (e.PropertyName == nameof(AppSession.Info))
        {
            Rows.Clear();
            _selectedRow = null;
            OnPropertyChanged(nameof(SelectedRow));
            RaiseSelectionChanged();
        }
        else if (e.PropertyName == nameof(AppSession.SelectedEcuId))
        {
            SyncSelectedRow();
        }
    }

    // Shows the shared selection in the list without writing it back.
    private void SyncSelectedRow()
    {
        var match = Rows.FirstOrDefault(row => row.EcuId == Session.SelectedEcuId);
        if (!Equals(match, _selectedRow))
        {
            _selectedRow = match;
            OnPropertyChanged(nameof(SelectedRow));
        }

        RaiseSelectionChanged();
    }

    private void RaiseSelectionChanged()
    {
        OnPropertyChanged(nameof(SelectedEcuText));
        OnPropertyChanged(nameof(HasSelectedEcu));
    }
}
