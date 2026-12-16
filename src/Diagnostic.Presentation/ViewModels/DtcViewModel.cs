using System.Collections.ObjectModel;
using System.Globalization;
using Contracts;
using Diagnostic.Presentation.Mvvm;
using Microsoft.Extensions.Logging;
using VehicleData;

namespace Diagnostic.Presentation.ViewModels;

/// <summary>
/// One trouble code as the DTC screen shows it. The description is whatever the engine returned for the code
/// (the description service fills it from the vehicle definition data); a code without one shows
/// <paramref name="MissingKey"/> ("No definition", or "Definitions unavailable" when no definition data is loaded).
/// <paramref name="SourceName"/> is the data source's own name; <paramref name="SourceKey"/> is a localization key.
/// </summary>
public sealed record DtcRow(
    string Code,
    string? Description,
    string? MissingKey,
    string? SourceName,
    string? SourceKey,
    string? Status,
    bool IsConfirmed,
    bool IsPending)
{
    public bool HasDescription => Description is not null;

    public bool LacksDescription => Description is null;

    public bool HasSourceName => SourceName is not null;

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
}

/// <summary>Reads and shows DTCs, and the freeze frame stored for a selected code. Read-only: clearing DTCs is not in the approved contracts.</summary>
public sealed class DtcViewModel : EcuScopedViewModel
{
    private readonly IDiagnosticService _diagnostics;
    private readonly VehicleDataService? _vehicleData;
    private int _storedCount;
    private int _pendingCount;
    private DtcRow? _selectedRow;
    private string? _freezeFrameCode;

    /// <param name="vehicleData">
    /// Used only to name the data source of a description and to tell "no definition" from "no definition data".
    /// It never supplies a description: those come from the engine's result.
    /// </param>
    public DtcViewModel(
        IDiagnosticService diagnostics,
        AppSession session,
        VehicleDataService? vehicleData = null,
        ILogger<DtcViewModel>? logger = null)
        : base(session, logger)
    {
        _diagnostics = diagnostics ?? throw new ArgumentNullException(nameof(diagnostics));
        _vehicleData = vehicleData;

        ReadCommand = Track(new AsyncRelayCommand(
            ReadAsync, () => !IsBusy && Session.IsActive && SelectedEcu is not null));
        ReadFreezeFrameCommand = Track(new AsyncRelayCommand(
            ReadFreezeFrameAsync, () => !IsBusy && Session.IsActive && SelectedEcu is not null && SelectedRow is not null));
    }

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

    /// <summary>The row the user picked; its freeze frame is what <see cref="ReadFreezeFrameCommand"/> asks for.</summary>
    public DtcRow? SelectedRow
    {
        get => _selectedRow;
        set
        {
            if (SetProperty(ref _selectedRow, value))
            {
                // A frame on screen belongs to the previously selected code.
                ClearFreezeFrame();
                ReadFreezeFrameCommand.RaiseCanExecuteChanged();
            }
        }
    }

    /// <summary>The freeze frame values the ECU returned for the selected code; empty when none was read or none is stored.</summary>
    public ObservableCollection<FreezeFrameRow> FreezeFrameRows { get; } = new();

    /// <summary>Code the ECU reported as the trigger of the frame shown; null when no frame is shown.</summary>
    public string? FreezeFrameCode
    {
        get => _freezeFrameCode;
        private set => SetProperty(ref _freezeFrameCode, value);
    }

    public AsyncRelayCommand ReadCommand { get; }

    public AsyncRelayCommand ReadFreezeFrameCommand { get; }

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

    private void ClearRows()
    {
        Dtcs.Clear();
        Rows.Clear();
        ClearFreezeFrame();
        StoredCount = 0;
        PendingCount = 0;
    }

    private Task ReadAsync() => RunBusyAsync(async () =>
    {
        var info = Session.Info;
        var ecu = SelectedEcu;
        if (info is null || ecu is null)
        {
            return;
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
    });

    private Task ReadFreezeFrameAsync() => RunBusyAsync(async () =>
    {
        var info = Session.Info;
        var ecu = SelectedEcu;
        var row = SelectedRow;
        if (info is null || ecu is null || row is null)
        {
            return;
        }

        var result = await _diagnostics.ReadFreezeFrameAsync(info.SessionId, ecu.EcuId, row.Code, CancellationToken.None);

        ClearFreezeFrame();
        var usable = result.Status is OperationStatus.Success or OperationStatus.PartialSuccess;
        if (usable && result.Data is not null)
        {
            FreezeFrameCode = result.Data.DtcCode;
            foreach (var value in result.Data.Values)
            {
                FreezeFrameRows.Add(new FreezeFrameRow(
                    value.ParameterId,
                    value.Name,
                    value.Value.ToString("0.##", CultureInfo.CurrentCulture),
                    value.Unit));
            }
        }

        // Success with no data means the ECU stores no frame for this code; it is not an error.
        if (result.Status == OperationStatus.Success && result.Data is null)
        {
            SetStatus("FreezeNone", result.Message);
        }
        else
        {
            SetResultStatus(result);
        }
    });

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
