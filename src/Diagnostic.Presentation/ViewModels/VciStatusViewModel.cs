using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Input;
using Contracts;
using Diagnostic.Core;
using Diagnostic.Presentation.Mvvm;

namespace Diagnostic.Presentation.ViewModels;

/// <summary>One line of the connection log as the screen shows it.</summary>
public sealed record ConnectionLogLine(
    DateTimeOffset TimestampUtc, ConnectionLogLevel Level, string Event, string Message)
{
    public string TimeText => TimestampUtc.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture);
}

/// <summary>
/// State of the VCI connection and its log. It also keeps the diagnostic session in step with the connection:
/// when the connection is lost the session is cleared (it cannot work any more), and when the connection is
/// restored a new session is started. Nothing here throws into the UI: a failure becomes a log line.
/// Events come from background threads; they are handed to the thread that created this object.
/// </summary>
public sealed class VciStatusViewModel : ViewModelBase, IDisposable
{
    private const int MaxLines = 500;

    private readonly VciSupervisor _supervisor;
    private readonly SupervisedVciAdapter _adapter;
    private readonly ConnectionLog _log;
    private readonly IDiagnosticService _diagnostics;
    private readonly AppSession _session;
    private readonly Action? _simulateUnplug;
    private readonly SynchronizationContext? _context;
    private VciConnectionState _state;

    /// <param name="simulateUnplug">Only for a simulated device: ends its link. Null hides the command.</param>
    public VciStatusViewModel(
        VciSupervisor supervisor,
        SupervisedVciAdapter adapter,
        ConnectionLog log,
        IDiagnosticService diagnostics,
        AppSession session,
        Action? simulateUnplug = null)
    {
        _supervisor = supervisor ?? throw new ArgumentNullException(nameof(supervisor));
        _adapter = adapter ?? throw new ArgumentNullException(nameof(adapter));
        _log = log ?? throw new ArgumentNullException(nameof(log));
        _diagnostics = diagnostics ?? throw new ArgumentNullException(nameof(diagnostics));
        _session = session ?? throw new ArgumentNullException(nameof(session));
        _simulateUnplug = simulateUnplug;
        _context = SynchronizationContext.Current;
        _state = supervisor.State;

        foreach (var entry in log.Snapshot())
        {
            Entries.Add(ToLine(entry));
        }

        ClearLogCommand = new RelayCommand(_ => Entries.Clear());
        SimulateUnplugCommand = new RelayCommand(_ => _simulateUnplug?.Invoke(), _ => _simulateUnplug is not null);

        _supervisor.StateChanged += OnStateChanged;
        _supervisor.Reconnected += OnReconnected;
        _log.EntryAdded += OnEntryAdded;
    }

    public ObservableCollection<ConnectionLogLine> Entries { get; } = new();

    public VciConnectionState State => _state;

    /// <summary>Resource key of the state text.</summary>
    public string StateKey => $"VciState_{_state}";

    /// <summary>The device that is connected or being reconnected; empty when there is none.</summary>
    public string AdapterId => _adapter.CurrentAdapterId ?? string.Empty;

    public bool CanSimulateUnplug => _simulateUnplug is not null;

    public ICommand ClearLogCommand { get; }

    public ICommand SimulateUnplugCommand { get; }

    public void Dispose()
    {
        _supervisor.StateChanged -= OnStateChanged;
        _supervisor.Reconnected -= OnReconnected;
        _log.EntryAdded -= OnEntryAdded;
    }

    private static ConnectionLogLine ToLine(ConnectionLogEntry entry) =>
        new(entry.TimestampUtc, entry.Level, entry.Event, entry.Message);

    private void Post(Action action)
    {
        if (_context is null)
        {
            action();
        }
        else
        {
            _context.Post(_ => action(), null);
        }
    }

    private void OnEntryAdded(object? sender, ConnectionLogEntry entry) =>
        Post(() =>
        {
            Entries.Add(ToLine(entry));
            while (Entries.Count > MaxLines)
            {
                Entries.RemoveAt(0);
            }
        });

    private void OnStateChanged(object? sender, VciConnectionState state) =>
        Post(() =>
        {
            _state = state;
            OnPropertyChanged(nameof(State));
            OnPropertyChanged(nameof(StateKey));
            OnPropertyChanged(nameof(AdapterId));
            if (state is VciConnectionState.Reconnecting or VciConnectionState.Failed)
            {
                // The session's connection is gone; screens must not keep polling it.
                _session.Clear();
            }
        });

    private void OnReconnected(object? sender, EventArgs e) => _ = RestoreSessionAsync();

    private async Task RestoreSessionAsync()
    {
        var adapterId = _adapter.CurrentAdapterId;
        if (adapterId is null)
        {
            return;
        }

        try
        {
            var started = await _diagnostics.StartSessionAsync(adapterId, null, CancellationToken.None)
                .ConfigureAwait(false);
            if (started.Status == OperationStatus.Success && started.Data is { } info)
            {
                _log.Add(ConnectionLogLevel.Info, "SessionRestored", "A new diagnostic session was started.");
                Post(() => _session.SetSession(info));
            }
            else
            {
                _log.Add(
                    ConnectionLogLevel.Error,
                    "SessionRestoreFailed",
                    $"{started.Status} {started.ErrorCode}. {started.Message}");
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _log.Add(ConnectionLogLevel.Error, "SessionRestoreFailed", $"{ex.GetType().Name}: {ex.Message}");
        }
    }
}
