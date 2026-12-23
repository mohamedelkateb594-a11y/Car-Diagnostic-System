using System.Collections.ObjectModel;
using Contracts;
using Diagnostic.Presentation.Mvvm;
using Diagnostic.Presentation.Services;
using Microsoft.Extensions.Logging;

namespace Diagnostic.Presentation.ViewModels;

public sealed class LiveDataViewModel : EcuScopedViewModel, IDisposable
{
    private readonly IDiagnosticService _diagnostics;
    private readonly IExportFileService? _export;
    private readonly ILiveParameterSource? _parameterSource;
    private readonly Func<DateTimeOffset> _clock;
    private CancellationTokenSource? _cts;
    private CancellationTokenSource? _read;
    private CancellationTokenSource? _parameterLoad;
    private string _parameterIdsText = string.Empty;
    private bool _isRunning;
    private bool _hasSimulatedData;

    public LiveDataViewModel(
        IDiagnosticService diagnostics,
        AppSession session,
        ILogger<LiveDataViewModel>? logger = null,
        IExportFileService? export = null,
        Func<DateTimeOffset>? clock = null,
        ILiveParameterSource? parameterSource = null)
        : base(session, logger)
    {
        _diagnostics = diagnostics ?? throw new ArgumentNullException(nameof(diagnostics));
        _export = export;
        _parameterSource = parameterSource;
        _clock = clock ?? (() => DateTimeOffset.UtcNow);

        StartCommand = Track(new AsyncRelayCommand(
            StartAsync, () => Session.IsActive && SelectedEcu is not null && !IsRunning));
        StopCommand = Track(new RelayCommand(_ => Stop(), _ => IsRunning));
        ExportCsvCommand = Track(new RelayCommand(_ => ExportCsv(), _ => HasSamples));
        LoadParametersCommand = Track(new AsyncRelayCommand(
            LoadParametersAsync,
            () => _parameterSource is not null && Session.IsActive && SelectedEcu is not null
                  && !IsRunning && _parameterLoad is null));

        // Samples are added to existing series without changing this collection; PollOnceAsync raises the commands then.
        Series.CollectionChanged += (_, _) => RaiseCanExecuteChanged();

        // A read, its samples and the parameter ids belong to one ECU.
        PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(SelectedEcu))
            {
                CancelRead();
                ClearSamples();
                ForgetParameters();
            }
        };
    }

    public TimeSpan PollInterval { get; set; } = TimeSpan.FromSeconds(1);

    public ObservableCollection<LiveSeriesViewModel> Series { get; } = new();

    /// <summary>The parameters the selected ECU reports as supported, once loaded.</summary>
    public ObservableCollection<LiveParameterChoice> Parameters { get; } = new();

    /// <summary>
    /// Comma-separated parameter ids. Empty asks the engine for every supported parameter. Cleared, typed ids
    /// included, when the ECU, scan or session changes.
    /// </summary>
    public string ParameterIdsText
    {
        get => _parameterIdsText;
        set => SetProperty(ref _parameterIdsText, value);
    }

    public bool IsRunning
    {
        get => _isRunning;
        private set
        {
            if (SetProperty(ref _isRunning, value))
            {
                RaiseCanExecuteChanged();
            }
        }
    }

    public bool HasSimulatedData
    {
        get => _hasSimulatedData;
        private set => SetProperty(ref _hasSimulatedData, value);
    }

    public AsyncRelayCommand StartCommand { get; }

    public RelayCommand StopCommand { get; }

    public AsyncRelayCommand LoadParametersCommand { get; }

    /// <summary>Saves the readings on screen as CSV. Disabled until at least one reading exists.</summary>
    public RelayCommand ExportCsvCommand { get; }

    /// <summary>True when an export service is available, so the screen can hide the button where it cannot work.</summary>
    public bool CanExport => _export is not null;

    private bool HasSamples => _export is not null && Series.Any(series => series.Samples.Count > 0);

    public void Stop() => _cts?.Cancel();

    public void Dispose()
    {
        CancelRead();
        Stop();
        ResetParameterList();
    }

    protected override void OnEcusRefreshed()
    {
        // Before Stop, so that the read in flight is already marked as outdated when its token is cancelled.
        CancelRead();
        Stop();
        ClearSamples();
        ForgetParameters();
    }

    private void ClearSamples()
    {
        Series.Clear();
        HasSimulatedData = false;
    }

    // Cancels the read in flight. Whatever it still returns or throws is ignored.
    private void CancelRead()
    {
        var pending = _read;
        _read = null;
        pending?.Cancel();
    }

    // The ECU, scan or session changed: nothing chosen for the previous one is kept.
    private void ForgetParameters()
    {
        ResetParameterList();
        ParameterIdsText = string.Empty;
    }

    // Cancels a pending load and empties the list. The id text is left to the caller.
    private void ResetParameterList()
    {
        var pending = _parameterLoad;
        _parameterLoad = null;
        pending?.Cancel();
        Parameters.Clear();
        RaiseCanExecuteChanged();
    }

    private async Task LoadParametersAsync()
    {
        var info = Session.Info;
        var ecu = SelectedEcu;
        if (_parameterSource is null || info is null || ecu is null)
        {
            return;
        }

        ResetParameterList();
        var load = new CancellationTokenSource();
        var token = load.Token;
        _parameterLoad = load;
        RaiseCanExecuteChanged();
        try
        {
            // WaitAsync ends the wait even when the source does not watch the token.
            var result = await _parameterSource.GetSupportedAsync(info.SessionId, ecu.EcuId, token).WaitAsync(token);
            if (_parameterLoad != load)
            {
                return;
            }

            SetResultStatus(result);
            if (!IsUsable(result))
            {
                return;
            }

            // Ids already in the text box for this ECU show as ticked.
            var typed = ParameterIdsText
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            foreach (var parameter in result.Data!)
            {
                Parameters.Add(new LiveParameterChoice(
                    parameter, ApplySelection, typed.Contains(parameter.ParameterId)));
            }
        }
        catch (OperationCanceledException)
        {
            if (_parameterLoad == load)
            {
                SetStatus("OpStatus_Cancelled");
            }
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Loading the supported parameters failed.");
            if (_parameterLoad == load)
            {
                SetStatus("OpStatus_Failed", ex.Message);
            }
        }
        finally
        {
            if (_parameterLoad == load)
            {
                _parameterLoad = null;
                RaiseCanExecuteChanged();
            }

            load.Dispose();
        }
    }

    private void ApplySelection()
        => ParameterIdsText = string.Join(
            ",", Parameters.Where(choice => choice.IsSelected).Select(choice => choice.Info.ParameterId));

    private void ExportCsv()
    {
        if (_export is null)
        {
            return;
        }

        var now = _clock();
        var path = _export.PickCsvSavePath($"live-data-{now.UtcDateTime:yyyyMMdd-HHmmss}.csv");
        if (path is null)
        {
            SetStatus("LiveExportCancelled");
            return;
        }

        try
        {
            _export.WriteText(path, LiveDataCsvBuilder.Build(Series));
            SetStatus("LiveExportSaved", path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            SetStatus("LiveExportFailed", ex.Message);
        }
    }

    private async Task StartAsync()
    {
        using var cts = new CancellationTokenSource();
        _cts = cts;
        IsRunning = true;
        try
        {
            while (!cts.Token.IsCancellationRequested)
            {
                if (!await PollOnceAsync(cts.Token))
                {
                    break;
                }

                await Task.Delay(PollInterval, cts.Token);
            }
        }
        catch (OperationCanceledException)
        {
            // Stop requested.
        }
        finally
        {
            _cts = null;
            IsRunning = false;
        }
    }

    /// <summary>
    /// Reads one sample set for the session and ECU selected when it starts. Returns false when polling should stop
    /// (failure or no session). An outdated read changes nothing and returns true.
    /// </summary>
    internal async Task<bool> PollOnceAsync(CancellationToken ct)
    {
        var info = Session.Info;
        var ecu = SelectedEcu;
        if (info is null || ecu is null)
        {
            return false;
        }

        using var read = CancellationTokenSource.CreateLinkedTokenSource(ct);
        _read = read;
        try
        {
            var ids = ParameterIdsText
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var result = await _diagnostics.ReadLiveDataAsync(info.SessionId, ecu.EcuId, ids, read.Token);
            if (_read != read)
            {
                return true; // the session, scan or ECU changed meanwhile
            }

            SetResultStatus(result);
            if (!IsUsable(result))
            {
                return false;
            }

            foreach (var point in result.Data!)
            {
                var series = Series.FirstOrDefault(candidate => candidate.ParameterId == point.ParameterId);
                if (series is null)
                {
                    series = new LiveSeriesViewModel(point.ParameterId, point.Name, point.Unit);
                    Series.Add(series);
                }

                series.Add(point);
            }

            HasSimulatedData = Series.Any(candidate => candidate.IsSimulated);
            RaiseCanExecuteChanged();
            return true;
        }
        catch (Exception ex) when (_read != read)
        {
            // Includes the cancellation caused by the change: not a failure to show.
            Logger.LogDebug(ex, "An outdated live data read ended with an exception.");
            return true;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Live data polling failed.");
            SetStatus("OpStatus_Failed", ex.Message);
            return false;
        }
        finally
        {
            if (_read == read)
            {
                _read = null;
            }
        }
    }
}
