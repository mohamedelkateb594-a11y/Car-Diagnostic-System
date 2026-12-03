using System.Collections.ObjectModel;
using Contracts;
using Diagnostic.Presentation.Mvvm;
using Microsoft.Extensions.Logging;

namespace Diagnostic.Presentation.ViewModels;

/// <summary>
/// One identification value of an ECU, shown by its own status (not by the overall result).
/// Nothing is invented: a field without a value shows a dash and the reason in <see cref="StateKey"/>.
/// </summary>
public sealed record EcuInfoRow(
    EcuInfoField Field,
    OperationStatus Status,
    string? Value,
    string? RawValue,
    string Identifier,
    string? Message)
{
    /// <summary>Localization key of the field name.</summary>
    public string FieldKey => $"EcuInfoField_{Field}";

    /// <summary>Localization key that says what the status means for this row.</summary>
    public string StateKey => Status switch
    {
        OperationStatus.Success => "EcuInfoRow_Ok",
        OperationStatus.PartialSuccess => "EcuInfoRow_Raw",
        OperationStatus.Unsupported => "EcuInfoRow_Unsupported",
        OperationStatus.NotApplicable => "EcuInfoRow_NotApplicable",
        OperationStatus.Timeout or OperationStatus.TransportError => "EcuInfoRow_Unreadable",
        _ => "EcuInfoRow_Failed",
    };

    /// <summary>Text from the ECU, else its raw bytes (hex), else a dash. Never a default value.</summary>
    public string DisplayValue => Value ?? RawValue ?? "\u2014";
}

/// <summary>Reads the ECU identification fields (part number, software version, ...). Read-only.</summary>
public sealed class EcuInfoViewModel : EcuScopedViewModel
{
    private readonly IDiagnosticService _diagnostics;
    private bool _isSimulated;

    public EcuInfoViewModel(
        IDiagnosticService diagnostics,
        AppSession session,
        ILogger<EcuInfoViewModel>? logger = null)
        : base(session, logger)
    {
        _diagnostics = diagnostics ?? throw new ArgumentNullException(nameof(diagnostics));

        ReadCommand = Track(new AsyncRelayCommand(
            ReadAsync, () => !IsBusy && Session.IsActive && SelectedEcu is not null));
    }

    /// <summary>One row per entry the engine returned; a field may repeat (several calibration ids).</summary>
    public ObservableCollection<EcuInfoRow> Rows { get; } = new();

    /// <summary>True when the last result came from the simulated engine.</summary>
    public bool IsSimulated
    {
        get => _isSimulated;
        private set => SetProperty(ref _isSimulated, value);
    }

    public AsyncRelayCommand ReadCommand { get; }

    protected override void OnEcusRefreshed()
    {
        Rows.Clear();
        IsSimulated = false;
    }

    private Task ReadAsync() => RunBusyAsync(async () =>
    {
        var info = Session.Info;
        var ecu = SelectedEcu;
        if (info is null || ecu is null)
        {
            return;
        }

        var result = await _diagnostics.ReadEcuInfoAsync(info.SessionId, ecu.EcuId, CancellationToken.None);

        Rows.Clear();
        IsSimulated = result.Data is not null && result.IsSimulated;
        if (result.Data is not null)
        {
            foreach (var entry in result.Data.Entries)
            {
                Rows.Add(new EcuInfoRow(
                    entry.Field,
                    entry.Status,
                    entry.Value,
                    entry.RawValue,
                    entry.Identifier,
                    entry.Message));
            }
        }

        // The overall status is shown as returned: a partial result is never presented as complete.
        SetResultStatus(result);
    });
}
