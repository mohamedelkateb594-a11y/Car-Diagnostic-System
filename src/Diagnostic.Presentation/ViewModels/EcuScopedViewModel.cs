using System.Collections.ObjectModel;
using System.ComponentModel;
using Contracts;
using Microsoft.Extensions.Logging;

namespace Diagnostic.Presentation.ViewModels;

/// <summary>
/// Base for screens that act on one ECU chosen from the last full scan. The choice is shared through
/// <see cref="AppSession.SelectedEcuId"/>: picking an ECU on one screen picks it on all of them.
/// </summary>
public abstract class EcuScopedViewModel : OperationScreenViewModel
{
    private EcuScanResult? _selectedEcu;
    private bool _hasScan;

    protected EcuScopedViewModel(AppSession session, ILogger? logger)
        : base(logger)
    {
        Session = session ?? throw new ArgumentNullException(nameof(session));
        ObserveSession(Session);
        Session.PropertyChanged += OnSessionChanged;
        RefreshEcus();
    }

    public AppSession Session { get; }

    /// <summary>Only ECUs that responded in the last scan are offered.</summary>
    public ObservableCollection<EcuScanResult> AvailableEcus { get; } = new();

    public EcuScanResult? SelectedEcu
    {
        get => _selectedEcu;
        set
        {
            if (SetProperty(ref _selectedEcu, value))
            {
                if (value is not null)
                {
                    Session.SelectEcu(value.EcuId);
                }

                RaiseCanExecuteChanged();
            }
        }
    }

    public bool HasScan
    {
        get => _hasScan;
        private set => SetProperty(ref _hasScan, value);
    }

    protected virtual void OnEcusRefreshed()
    {
    }

    private void OnSessionChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(AppSession.LastScan) or nameof(AppSession.Info))
        {
            RefreshEcus();
            OnEcusRefreshed();
        }
        else if (e.PropertyName == nameof(AppSession.SelectedEcuId))
        {
            // Another screen (or the scan list) picked an ECU.
            var match = AvailableEcus.FirstOrDefault(candidate => candidate.EcuId == Session.SelectedEcuId);
            if (match is not null)
            {
                SelectedEcu = match;
            }
        }
    }

    private void RefreshEcus()
    {
        var preferredId = Session.SelectedEcuId ?? SelectedEcu?.EcuId;
        AvailableEcus.Clear();
        foreach (var ecu in Session.LastScan.Where(candidate => candidate.Status == EcuScanStatus.Responded))
        {
            AvailableEcus.Add(ecu);
        }

        HasScan = Session.LastScan.Count > 0;
        SelectedEcu = AvailableEcus.FirstOrDefault(candidate => candidate.EcuId == preferredId)
                      ?? AvailableEcus.FirstOrDefault();
    }
}
