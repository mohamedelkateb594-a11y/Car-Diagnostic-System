using System.Globalization;
using Contracts;

namespace Diagnostic.Presentation.Reports;

/// <summary>
/// Builds the <see cref="ReportModel"/> of the current <see cref="AppSession"/>. It reads the same fields in the same
/// order as <see cref="ReportBuilder.BuildHtml"/>; a test keeps the two in step.
/// </summary>
public static class ReportModelBuilder
{
    public static ReportModel Build(
        AppSession session,
        Func<string, string> localize,
        bool isRtl,
        DateTimeOffset generatedAtUtc)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(localize);

        var generated = localize("RepGenerated") + ": "
            + generatedAtUtc.UtcDateTime.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) + " UTC";
        var banner = session.IsSimulated ? localize("SimulatedBadge") : null;

        if (session.Info is not { } info)
        {
            return new ReportModel(
                localize("RepTitle"), isRtl, banner, generated, localize("NotConnectedHint"), Array.Empty<ReportSection>());
        }

        var sections = new List<ReportSection>
        {
            SessionSection(info, localize),
            VehicleSection(session.Vehicle, localize),
            ScanSection(session.LastScan, localize),
        };

        if (session.LastScan.Count > 0)
        {
            sections.Add(DtcSection(session.LastScan, localize));
        }

        return new ReportModel(localize("RepTitle"), isRtl, banner, generated, null, sections);
    }

    private static ReportSection SessionSection(DiagnosticSessionInfo info, Func<string, string> t)
    {
        var rows = new List<IReadOnlyList<string>>
        {
            Row(t("DashAdapter"), Value(info.Adapter.DisplayName)),
            Row(t("DashProtocols"),
                Value(info.Adapter.SupportedProtocols.Count > 0 ? string.Join(", ", info.Adapter.SupportedProtocols) : null)),
            Row(t("DashStarted"),
                info.StartedAtUtc.UtcDateTime.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) + " UTC"),
        };
        return new ReportSection(t("RepSectionSession"), null, new ReportTable(Array.Empty<string>(), rows, true));
    }

    private static ReportSection VehicleSection(VehicleIdentity? vehicle, Func<string, string> t)
    {
        var rows = new List<IReadOnlyList<string>>
        {
            Row(t("VehVin"), Value(vehicle?.Vin)),
            Row(t("VehMake"), Value(vehicle?.Make)),
            Row(t("VehModel"), Value(vehicle?.Model)),
            Row(t("VehYear"), Value(vehicle?.ModelYear?.ToString(CultureInfo.InvariantCulture))),
            Row(t("VehEngine"), Value(vehicle?.Engine)),
            Row(t("VehMarket"), Value(vehicle?.Market)),
        };
        return new ReportSection(t("RepSectionVehicle"), null, new ReportTable(Array.Empty<string>(), rows, true));
    }

    private static ReportSection ScanSection(IReadOnlyList<EcuScanResult> scan, Func<string, string> t)
    {
        if (scan.Count == 0)
        {
            return new ReportSection(t("RepSectionScan"), t("DashNoScan"));
        }

        var rows = new List<IReadOnlyList<string>>();
        foreach (var ecu in scan)
        {
            rows.Add(Row(
                ecu.EcuId,
                ecu.DisplayName,
                t("EcuStatus_" + ecu.Status),
                ecu.Dtcs.Count.ToString(CultureInfo.InvariantCulture),
                Value(ecu.Notes)));
        }

        var header = new[] { t("ScanEcu"), t("ScanName"), t("ScanStatus"), t("ScanDtcCount"), t("ScanNotes") };
        return new ReportSection(t("RepSectionScan"), null, new ReportTable(header, rows));
    }

    private static ReportSection DtcSection(IReadOnlyList<EcuScanResult> scan, Func<string, string> t)
    {
        if (scan.All(ecu => ecu.Dtcs.Count == 0))
        {
            return new ReportSection(t("RepSectionDtc"), t("DtcNone"));
        }

        var rows = new List<IReadOnlyList<string>>();
        foreach (var ecu in scan)
        {
            foreach (var dtc in ecu.Dtcs)
            {
                var flags = new List<string>();
                if (dtc.IsConfirmed)
                {
                    flags.Add(t("DtcConfirmed"));
                }

                if (dtc.IsPending)
                {
                    flags.Add(t("DtcPending"));
                }

                if (!string.IsNullOrWhiteSpace(dtc.Status))
                {
                    flags.Add(dtc.Status!);
                }

                rows.Add(Row(
                    ecu.DisplayName,
                    dtc.Code,
                    Value(dtc.Description),
                    flags.Count > 0 ? string.Join(", ", flags) : ReportBuilder.Unknown));
            }
        }

        var header = new[] { t("DtcEcu"), t("DtcCode"), t("DtcDescription"), t("DtcStatus") };
        return new ReportSection(t("RepSectionDtc"), null, new ReportTable(header, rows));
    }

    private static string[] Row(params string[] cells) => cells;

    private static string Value(string? value)
        => string.IsNullOrWhiteSpace(value) ? ReportBuilder.Unknown : value;
}
