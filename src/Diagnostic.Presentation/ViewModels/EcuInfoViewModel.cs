using System.Collections.ObjectModel;
using Contracts;
using Diagnostic.Presentation.Mvvm;
using Microsoft.Extensions.Logging;

namespace Diagnostic.Presentation.ViewModels;

/// <summary>
/// One identification field of an ECU, shown with its own engine status.
/// <paramref name="FieldKey"/> and <paramref name="StatusKey"/> are localization keys resolved in the view;
/// <paramref name="Message"/> is the engine's text and is shown as-is.
/// </summary>
public sealed record EcuInfoRow(
    EcuInfoField Field,
    string FieldKey,
    OperationStatus Status,
    string StatusKey,
    string ValueText,
    string Identifier,
    string? Message);

/// <summary>Reads the identification fields of one ECU (part number, software version, ...). Read-only.</summary>
public sealed class EcuInfoViewModel : EcuScopedViewModel
{
    /// <summary>Shown where the ECU sent no value. A missing value is never replaced by a default.</summary>
    public const string NoValue = "\u2014";

    private readonly IDiagnosticService _diagnostics;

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

    public ObservableCollection<EcuInfoRow> Rows { get; } = new();

    public AsyncRelayCommand ReadCommand { get; }

    protected override void OnEcusRefreshed() => Rows.Clear();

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

        // Data is present even when the overall status is a failure (each entry carries its own status),
        // and null only when no read was possible.
        if (result.Data is not null)
        {
            foreach (var entry in result.Data.Entries)
            {
                Rows.Add(new EcuInfoRow(
                    entry.Field,
                    $"EcuField_{entry.Field}",
                    entry.Status,
                    $"OpStatus_{entry.Status}",
                    ValueFor(entry),
                    entry.Identifier,
                    entry.Message));
            }
        }

        SetResultStatus(result);
    });

    // Success: the text. PartialSuccess: data arrived but is not readable text, so the hex is shown.
    // Any other status: there is no value.
    private static string ValueFor(EcuInfoEntry entry) => entry.Status switch
    {
        OperationStatus.Success => entry.Value ?? NoValue,
        OperationStatus.PartialSuccess => entry.RawValue ?? NoValue,
        _ => NoValue,
    };
}
