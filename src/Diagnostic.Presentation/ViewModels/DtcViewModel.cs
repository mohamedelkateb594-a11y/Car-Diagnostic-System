using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using Contracts;
using Diagnostic.Presentation.Mvvm;
using Diagnostic.Presentation.Services;
using Microsoft.Extensions.Logging;
using VehicleData;

namespace Diagnostic.Presentation.ViewModels;

/// <summary>
/// One trouble code as the DTC screen shows it. The description is whatever the engine returned for the code
/// (the description service fills it from the vehicle definition data); a code without one shows
/// <paramref name="MissingKey"/> ("No definition", or "Definitions unavailable" when no definition data is loaded).
/// <paramref name="SourceName"/> is the data source's own name; <paramref name="SourceKey"/> is a localization key.
/// </summary>
/// <remarks>
/// <see cref="HasFreezeFrame"/> is the one mutable part: it tells the grid that a freeze frame for this code is saved
/// in the session. It is not part of the row's identity, so equality ignores it.
/// </remarks>
public sealed record DtcRow(
    string Code,
    string? Description,
    string? MissingKey,
    string? SourceName,
    string? SourceKey,
    string? Status,
    bool IsConfirmed,
    bool IsPending) : INotifyPropertyChanged
{
    private bool _hasFreezeFrame;

    public event PropertyChangedEventHandler? PropertyChanged;

    public bool HasDescription => Description is not null;

    public bool LacksDescription => Description is null;

    public bool HasSourceName => SourceName is not null;

    /// <summary>True when a freeze frame for this code has been read and is saved in the current session.</summary>
    public bool HasFreezeFrame
    {
        get => _hasFreezeFrame;
        set
        {
            if (_hasFreezeFrame != value)
            {
                _hasFreezeFrame = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(HasFreezeFrame)));
            }
        }
    }

    /// <summary>
    /// Localization key of the vehicle system named by the first letter of the code (SAE J2012: P powertrain,
    /// B body, C chassis, U network). Taken from the code itself; nothing is looked up or guessed.
    /// </summary>
    public string SystemKey => Code.Length > 0
        ? char.ToUpperInvariant(Code[0]) switch
        {
            'P' => "DtcSys_P",
            'B' => "DtcSys_B",
            'C' => "DtcSys_C",
            'U' => "DtcSys_U",
            _ => "DtcSys_Unknown",
        }
        : "DtcSys_Unknown";

    /// <summary>
    /// Localization key of the state the ECU reported: stored (confirmed), pending, or both. A code that is
    /// neither flagged is "unknown", never assumed to be stored. There is no severity: neither the engine nor the
    /// definition data carries one, so none is shown.
    /// </summary>
    public string StateKey => (IsConfirmed, IsPending) switch
    {
        (true, true) => "DtcState_StoredPending",
        (true, false) => "DtcState_Stored",
        (false, true) => "DtcState_Pending",
        _ => "DtcState_Unknown",
    };

    // Identity is what the ECU and the definition data said; the saved-frame flag does not change which code this is.
    public bool Equals(DtcRow? other) =>
        other is not null
        && Code == other.Code
        && Description == other.Description
        && MissingKey == other.MissingKey
        && SourceName == other.SourceName
        && SourceKey == other.SourceKey
        && Status == other.Status
        && IsConfirmed == other.IsConfirmed
        && IsPending == other.IsPending;

    public override int GetHashCode() =>
        HashCode.Combine(Code, Description, MissingKey, SourceName, SourceKey, Status, IsConfirmed, IsPending);
}

/// <summary>
/// Reads and shows DTCs, and the freeze frames of those codes. A frame read from the ECU is saved for its code for the
/// rest of the session (until the codes are read again or the session ends), so selecting the code again shows it
/// without asking the ECU. Codes can be cleared only after an explicit confirmation, through <see cref="IDtcClearService"/>.
/// </summary>
public sealed class DtcViewModel : EcuScopedViewModel
{
    private readonly IDiagnosticService _diagnostics;
    private readonly VehicleDataService? _vehicleData;
    private readonly IDtcClearService? _clearService;
    private readonly IConfirmationService? _confirmation;

    // Frames saved in this session, by the code they were read for. They hold exactly what the ECU returned.
    private readonly Dictionary<string, FreezeFrameSnapshot> _frames = new(StringComparer.OrdinalIgnoreCase);
    private object? _framesEcuId;

    private int _storedCount;
    private int _pendingCount;
    private DtcRow? _selectedRow;
    private string? _freezeFrameCode;

    /// <param name="vehicleData">
    /// Used only to name the data source of a description and to tell "no definition" from "no definition data".
    /// It never supplies a description: those come from the engine's result.
    /// </param>
    /// <param name="clearService">Clears the codes in the vehicle. Without it (or without <paramref name="confirmation"/>) the clear command is disabled.</param>
    /// <param name="confirmation">Asks the user before the codes are cleared.</param>
    public DtcViewModel(
        IDiagnosticService diagnostics,
        AppSession session,
        VehicleDataService? vehicleData = null,
        ILogger<DtcViewModel>? logger = null,
        IDtcClearService? clearService = null,
        IConfirmationService? confirmation = null)
        : base(session, logger)
    {
        _diagnostics = diagnostics ?? throw new ArgumentNullException(nameof(diagnostics));
        _vehicleData = vehicleData;
        _clearService = clearService;
        _confirmation = confirmation;

        ReadCommand = Track(new AsyncRelayCommand(
            ReadAsync, () => !IsBusy && Session.IsActive && SelectedEcu is not null));
        ReadFreezeFrameCommand = Track(new AsyncRelayCommand(
            ReadFreezeFrameAsync, () => !IsBusy && Session.IsActive && SelectedEcu is not null && SelectedRow is not null));
        ReadAllFreezeFramesCommand = Track(new AsyncRelayCommand(
            ReadAllFreezeFramesAsync, () => !IsBusy && Session.IsActive && SelectedEcu is not null && Rows.Count > 0));
        // Codes are read first so nothing is cleared blind: the user has seen what is about to be erased.
        ClearCommand = Track(new AsyncRelayCommand(
            ClearAsync,
            () => !IsBusy && Session.IsActive && SelectedEcu is not null && Rows.Count > 0
                && _clearService is not null && _confirmation is not null));
    }

    private sealed record FreezeFrameSnapshot(string? ReportedCode, IReadOnlyList<FreezeFrameRow> Rows);

    public ObservableCollection<DtcRecord> Dtcs { get; } = new();

    /// <summary>The same codes as <see cref="Dtcs"/>, each with its description state and data source.</summary>
    public ObservableCollection<DtcRow> Rows { get; } = new();

    /// <summary>Codes the ECU reported as stored (confirmed), including those that are also pending.</summary>
    public int StoredCount
    {
        get => _storedCount;
        private set => SetProperty(ref _storedCount, value);
    }

    /// <summary>Codes the ECU reported as pending, including those that are also stored.</summary>
    public int PendingCount
    {
        get => _pendingCount;
        private set => SetProperty(ref _pendingCount, value);
    }

    /// <summary>How many of the listed codes have a freeze frame saved in this session.</summary>
    public int SavedFrameCount => _frames.Count;

    /// <summary>
    /// The row the user picked. Its saved freeze frame, if any, is shown at once; otherwise the frame area is empty
    /// until <see cref="ReadFreezeFrameCommand"/> reads one.
    /// </summary>
    public DtcRow? SelectedRow
    {
        get => _selectedRow;
        set
        {
            if (SetProperty(ref _selectedRow, value))
            {
                ShowSavedFrameFor(value);
                ReadFreezeFrameCommand.RaiseCanExecuteChanged();
            }
        }
    }

    /// <summary>The freeze frame values shown for the selected code; empty when none is saved or none is stored.</summary>
    public ObservableCollection<FreezeFrameRow> FreezeFrameRows { get; } = new();

    /// <summary>Code the ECU reported as the trigger of the frame shown; null when no frame is shown.</summary>
    public string? FreezeFrameCode
    {
        get => _freezeFrameCode;
        private set => SetProperty(ref _freezeFrameCode, value);
    }

    public AsyncRelayCommand ReadCommand { get; }

    /// <summary>Reads the frame of the selected code from the ECU again and saves it, replacing any saved one.</summary>
    public AsyncRelayCommand ReadFreezeFrameCommand { get; }

    /// <summary>Reads the frame of every listed code, one after another, and saves each one the ECU returns.</summary>
    public AsyncRelayCommand ReadAllFreezeFramesCommand { get; }

    /// <summary>
    /// Asks for confirmation, then clears the codes in the vehicle and reads them again. Nothing is sent when the user
    /// says no. A success from the engine is never taken as proof: the list shown afterwards is the codes read again.
    /// </summary>
    public AsyncRelayCommand ClearCommand { get; }

    protected override void OnEcusRefreshed()
    {
        ClearRows();
        SelectedRow = null;
    }

    private void ClearFreezeFrame()
    {
        FreezeFrameRows.Clear();
        FreezeFrameCode = null;
    }

    private void ShowSavedFrameFor(DtcRow? row)
    {
        ClearFreezeFrame();
        if (row is not null && _frames.TryGetValue(row.Code, out var snapshot))
        {
            FreezeFrameCode = snapshot.ReportedCode;
            foreach (var frameRow in snapshot.Rows)
            {
                FreezeFrameRows.Add(frameRow);
            }
        }
    }

    private void ClearSavedFrames()
    {
        _frames.Clear();
        _framesEcuId = null;
        OnPropertyChanged(nameof(SavedFrameCount));
    }

    private void ClearRows()
    {
        Dtcs.Clear();
        Rows.Clear();
        ClearSavedFrames();
        ClearFreezeFrame();
        StoredCount = 0;
        PendingCount = 0;
    }

    private Task ReadAsync() => RunBusyAsync(async () =>
    {
        await ReadCoreAsync();
    });

    /// <summary>Reads the codes of the selected ECU into the list. Returns the engine's status, or null when there is no session.</summary>
    private async Task<OperationStatus?> ReadCoreAsync()
    {
        var info = Session.Info;
        var ecu = SelectedEcu;
        if (info is null || ecu is null)
        {
            return null;
        }

        var result = await _diagnostics.ReadDtcsAsync(info.SessionId, ecu.EcuId, CancellationToken.None);
        SelectedRow = null;
        ClearRows();
        if (IsUsable(result))
        {
            foreach (var dtc in result.Data!)
            {
                Dtcs.Add(dtc);
                Rows.Add(await ToRowAsync(dtc));
            }

            StoredCount = Rows.Count(row => row.IsConfirmed);
            PendingCount = Rows.Count(row => row.IsPending);
        }

        // "No codes" is claimed only for a complete Success. An empty list with PartialSuccess
        // does not mean the ECU has no codes (src/Diagnostic.Core/README.md), so the engine's
        // status and message are shown instead.
        if (result.Status == OperationStatus.Success && Dtcs.Count == 0)
        {
            SetStatus("DtcNone");
        }
        else
        {
            SetResultStatus(result);
        }

        return result.Status;
    }

    private Task ClearAsync() => RunBusyAsync(async () =>
    {
        if (_clearService is null || _confirmation is null || SelectedEcu is null || !Session.IsActive)
        {
            return;
        }

        if (!_confirmation.Confirm("DtcClearConfirm", "DtcClearTitle"))
        {
            // Nothing was sent.
            SetStatus("DtcClearCancelled");
            return;
        }

        var result = await _clearService.ClearAsync(confirmed: true, CancellationToken.None);

        switch (result.Status)
        {
            case OperationStatus.Success:
                // The ECU accepted the request. What is left is whatever it reports when asked again.
                var readStatus = await ReadCoreAsync();
                if (readStatus == OperationStatus.Success)
                {
                    SetStatus("DtcClearDone", Rows.Count.ToString(CultureInfo.CurrentCulture));
                }
                else if (readStatus is not null && Session.IsActive)
                {
                    SetStatus("DtcClearDoneReadFailed", $"OpStatus_{readStatus}");
                }

                break;

            case OperationStatus.Unsupported:
                SetStatus("DtcClearUnsupported", result.Message);
                break;

            default:
                // Includes NotConnected, which also ends the session and clears the screen.
                SetResultStatus(result);
                break;
        }
    });

    private Task ReadFreezeFrameAsync() => RunBusyAsync(async () =>
    {
        var row = SelectedRow;
        if (row is null)
        {
            return;
        }

        await FetchFrameAsync(row, reportStatus: true);
        ShowSavedFrameFor(SelectedRow);
    });

    private Task ReadAllFreezeFramesAsync() => RunBusyAsync(async () =>
    {
        var failed = 0;
        foreach (var row in Rows.ToList())
        {
            var status = await FetchFrameAsync(row, reportStatus: false);
            if (status is null || !Session.IsActive)
            {
                // The session ended (the link was lost): the screen was already cleared and the status set.
                return;
            }

            if (status != OperationStatus.Success && status != OperationStatus.PartialSuccess)
            {
                failed++;
            }
        }

        ShowSavedFrameFor(SelectedRow);

        // The count is what the ECU actually returned: a code with no stored frame is not counted.
        var detail = $"{SavedFrameCount} / {Rows.Count}";
        SetStatus(failed == 0 ? "DtcFramesDone" : "DtcFramesPartial", detail);
    });

    /// <summary>
    /// Asks the ECU for the frame of <paramref name="row"/>'s code and saves it when the ECU returns one. Returns the
    /// engine's status, or null when there is no session or no selected ECU. A lost connection always updates the
    /// status (and ends the session); other statuses are shown only when <paramref name="reportStatus"/> is set.
    /// </summary>
    private async Task<OperationStatus?> FetchFrameAsync(DtcRow row, bool reportStatus)
    {
        var info = Session.Info;
        var ecu = SelectedEcu;
        if (info is null || ecu is null)
        {
            return null;
        }

        // Frames belong to one ECU; if the selection moved to another, what was saved for the first is dropped.
        if (_framesEcuId is not null && !Equals(_framesEcuId, ecu.EcuId))
        {
            ClearSavedFrames();
            foreach (var other in Rows)
            {
                other.HasFreezeFrame = false;
            }
        }

        var result = await _diagnostics.ReadFreezeFrameAsync(info.SessionId, ecu.EcuId, row.Code, CancellationToken.None);

        var usable = result.Status is OperationStatus.Success or OperationStatus.PartialSuccess;
        if (usable && result.Data is not null)
        {
            var values = result.Data.Values
                .Select(value => new FreezeFrameRow(
                    value.ParameterId,
                    value.Name,
                    value.Value.ToString("0.##", CultureInfo.CurrentCulture),
                    value.Unit))
                .ToList();
            _frames[row.Code] = new FreezeFrameSnapshot(result.Data.DtcCode, values);
            _framesEcuId = ecu.EcuId;
            row.HasFreezeFrame = true;
            OnPropertyChanged(nameof(SavedFrameCount));
        }

        if (reportStatus)
        {
            // Success with no data means the ECU stores no frame for this code; it is not an error.
            if (result.Status == OperationStatus.Success && result.Data is null)
            {
                SetStatus("FreezeNone", result.Message);
            }
            else
            {
                SetResultStatus(result);
            }
        }
        else if (result.Status == OperationStatus.NotConnected)
        {
            SetResultStatus(result);
        }

        return result.Status;
    }

    private async Task<DtcRow> ToRowAsync(DtcRecord dtc)
    {
        var reader = _vehicleData?.Reader;

        if (dtc.Description is null)
        {
            return new DtcRow(
                dtc.Code, null, reader is null ? "DtcDefUnavailable" : "DtcNoDefinition",
                null, null, dtc.Status, dtc.IsConfirmed, dtc.IsPending);
        }

        // A description is shown with where it came from. Without a recorded source it is the engine's own text.
        string? sourceName = null;
        var sourceKey = "DtcSrcEngine";
        if (dtc.SourceId is not null)
        {
            DataSourceRecord? source = null;
            if (reader is not null)
            {
                try
                {
                    source = await reader.GetSourceAsync(dtc.SourceId, CancellationToken.None);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // The source's name is unavailable; its key is still shown.
                }
            }

            sourceName = source?.Name ?? dtc.SourceId;
            sourceKey = source is null ? "DefVerification_Unknown" : $"DefVerification_{source.Verification}";
        }

        return new DtcRow(
            dtc.Code, dtc.Description, null, sourceName, sourceKey, dtc.Status, dtc.IsConfirmed, dtc.IsPending);
    }
}
