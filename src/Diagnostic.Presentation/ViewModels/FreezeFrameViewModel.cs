using System.Collections.ObjectModel;
using System.Globalization;
using Contracts;
using Diagnostic.Presentation.Mvvm;
using Microsoft.Extensions.Logging;

namespace Diagnostic.Presentation.ViewModels;

public sealed record FreezeFrameRow(string ParameterId, string Name, string ValueText, string Unit);

/// <summary>Reads the stored freeze frame. Read-only.</summary>
public sealed class FreezeFrameViewModel : EcuScopedViewModel
{
    private readonly IDiagnosticService _diagnostics;
    private string _dtcCodeText = string.Empty;
    private string? _triggerCode;

    public FreezeFrameViewModel(
        IDiagnosticService diagnostics,
        AppSession session,
        ILogger<FreezeFrameViewModel>? logger = null)
        : base(session, logger)
    {
        _diagnostics = diagnostics ?? throw new ArgumentNullException(nameof(diagnostics));

        ReadCommand = Track(new AsyncRelayCommand(
            ReadAsync, () => !IsBusy && Session.IsActive && SelectedEcu is not null));
    }

    public ObservableCollection<FreezeFrameRow> Rows { get; } = new();

    /// <summary>Optional trigger code to ask for. Empty asks for whatever frame is stored.</summary>
    public string DtcCodeText
    {
        get => _dtcCodeText;
        set => SetProperty(ref _dtcCodeText, value);
    }

    /// <summary>Code that triggered the stored frame, as reported by the ECU; null when none was read.</summary>
    public string? TriggerCode
    {
        get => _triggerCode;
        private set => SetProperty(ref _triggerCode, value);
    }

    public AsyncRelayCommand ReadCommand { get; }

    protected override void OnEcusRefreshed()
    {
        Rows.Clear();
        TriggerCode = null;
    }

    private Task ReadAsync() => RunBusyAsync(async () =>
    {
        var info = Session.Info;
        var ecu = SelectedEcu;
        if (info is null || ecu is null)
        {
            return;
        }

        var code = string.IsNullOrWhiteSpace(DtcCodeText) ? null : DtcCodeText.Trim();
        var result = await _diagnostics.ReadFreezeFrameAsync(info.SessionId, ecu.EcuId, code, CancellationToken.None);

        Rows.Clear();
        TriggerCode = null;
        var usable = result.Status is OperationStatus.Success or OperationStatus.PartialSuccess;
        if (usable && result.Data is not null)
        {
            TriggerCode = result.Data.DtcCode;
            foreach (var value in result.Data.Values)
            {
                Rows.Add(new FreezeFrameRow(
                    value.ParameterId,
                    value.Name,
                    value.Value.ToString("0.##", CultureInfo.CurrentCulture),
                    value.Unit));
            }
        }

        // Success with no data means the ECU stores no frame (for this code); it is not an error.
        if (result.Status == OperationStatus.Success && result.Data is null)
        {
            SetStatus("FreezeNone", result.Message);
        }
        else
        {
            SetResultStatus(result);
        }
    });
}
