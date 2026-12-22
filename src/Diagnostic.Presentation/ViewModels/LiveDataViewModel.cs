using System.Collections.ObjectModel;
using Contracts;
using Diagnostic.Presentation.Mvvm;
using Diagnostic.Presentation.Services;
using Microsoft.Extensions.Logging;

namespace Diagnostic.Presentation.ViewModels;

public sealed class LiveDataViewModel : EcuScopedViewModel
{
    private readonly IDiagnosticService _diagnostics;
    private readonly IExportFileService? _export;
    private readonly ILiveParameterSource? _parameterSource;
    private readonly Func<DateTimeOffset> _clock;
    private CancellationTokenSource? _cts;
    private string _parameterIdsText = string.Empty;
    private bool _isRunning;
    private bool _hasSimulatedData;
    private bool _isLoadingParameters;
    private int _parameterGeneration;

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
                  && !IsRunning && !_isLoadingParameters));

        // Samples are added to existing series without changing this collection; PollOnceAsync raises the commands then.
        Series.CollectionChanged += (_, _) => RaiseCanExecuteChanged();

        // A parameter list belongs to one ECU.
        PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(SelectedEcu))
            {
                ClearParameters();
            }
        };
    }

    public TimeSpan PollInterval { get; set; } = TimeSpan.FromSeconds(1);

    public ObservableCollection<LiveSeriesViewModel> Series { get; } = new();

    /// <summary>The parameters the selected ECU reports as supported, once loaded.</summary>
    public ObservableCollection<LiveParameterChoice> Parameters { get; } = new();

    /// <summary>Comma-separated parameter ids. Empty asks the engine for every supported parameter.</summary>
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

    protected override void OnEcusRefreshed()
    {
        Stop();
        Series.Clear();
        HasSimulatedData = false;
        ClearParameters();
    }

    private void ClearParameters()
    {
        _parameterGeneration++;
        if (Parameters.Count > 0)
        {
            Parameters.Clear();
            ParameterIdsText = string.Empty;
        }
    }

    private async Task LoadParametersAsync()
    {
        var info = Session.Info;
        var ecu = SelectedEcu;
        if (_parameterSource is null || info is null || ecu is null)
        {
            return;
        }

        ClearParameters();
        var generation = _parameterGeneration;
        _isLoadingParameters = true;
        RaiseCanExecuteChanged();
        try
        {
            var result = await _parameterSource.GetSupportedAsync(info.SessionId, ecu.EcuId, CancellationToken.None);
            if (generation != _parameterGeneration)
            {
                return; // the ECU or session changed meanwhile
            }

            SetResultStatus(result);
            if (!IsUsable(result))
            {
                return;
            }

            foreach (var parameter in result.Data!)
            {
                Parameters.Add(new LiveParameterChoice(parameter, ApplySelection));
            }
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Loading the supported parameters failed.");
            SetStatus("OpStatus_Failed", ex.Message);
        }
        finally
        {
            _isLoadingParameters = false;
            RaiseCanExecuteChanged();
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

    /// <summary>Reads one sample set. Returns false when polling should stop (failure or no session).</summary>
    internal async Task<bool> PollOnceAsync(CancellationToken ct)
    {
        var info = Session.Info;
        var ecu = SelectedEcu;
        if (info is null || ecu is null)
        {
            return false;
        }

        try
        {
            var ids = ParameterIdsText
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var result = await _diagnostics.ReadLiveDataAsync(info.SessionId, ecu.EcuId, ids, ct);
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
    }
}
