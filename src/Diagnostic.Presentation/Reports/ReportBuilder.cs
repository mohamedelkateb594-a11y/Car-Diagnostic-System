using System.Globalization;
using System.Net;
using System.Text;
using Contracts;

namespace Diagnostic.Presentation.Reports;

/// <summary>
/// Builds a standalone HTML report from the current <see cref="AppSession"/>.
/// It contains only what services already returned; a value that was not read is shown as <see cref="Unknown"/>.
/// Every value is HTML-encoded. HTML is used until a PDF library with a suitable license is chosen.
/// </summary>
public static class ReportBuilder
{
    public const string Unknown = "\u2014";

    public static string BuildHtml(
        AppSession session,
        Func<string, string> localize,
        bool isRtl,
        DateTimeOffset generatedAtUtc)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(localize);

        var sb = new StringBuilder();
        sb.Append("<!DOCTYPE html>\n<html lang=\"").Append(isRtl ? "ar" : "en")
          .Append("\" dir=\"").Append(isRtl ? "rtl" : "ltr").Append("\">\n<head>\n<meta charset=\"utf-8\">\n<title>")
          .Append(Encode(localize("RepTitle"))).Append("</title>\n<style>\n")
          .Append("body{font-family:'Segoe UI',Tahoma,sans-serif;margin:24px;color:#1b1b1b}\n")
          .Append("h1{font-size:22px}h2{font-size:17px;margin-top:28px}\n")
          .Append("table{border-collapse:collapse;width:100%}\n")
          .Append("th,td{border:1px solid #bbb;padding:6px 10px;text-align:start;vertical-align:top}\n")
          .Append("th{background:#eee}\n")
          .Append(".sim{background:#fff3cd;border:1px solid #d6b656;padding:8px 12px;font-weight:600}\n")
          .Append("</style>\n</head>\n<body>\n");

        sb.Append("<h1>").Append(Encode(localize("RepTitle"))).Append("</h1>\n");

        if (session.IsSimulated)
        {
            sb.Append("<p class=\"sim\">").Append(Encode(localize("SimulatedBadge"))).Append("</p>\n");
        }

        sb.Append("<p>").Append(Encode(localize("RepGenerated"))).Append(": ")
          .Append(generatedAtUtc.UtcDateTime.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture))
          .Append(" UTC</p>\n");

        if (session.Info is not { } info)
        {
            sb.Append("<p>").Append(Encode(localize("NotConnectedHint"))).Append("</p>\n</body>\n</html>\n");
            return sb.ToString();
        }

        AppendSession(sb, info, localize);
        AppendVehicle(sb, session.Vehicle, localize);
        AppendScan(sb, session.LastScan, localize);
        AppendDtcs(sb, session.LastScan, localize);

        sb.Append("</body>\n</html>\n");
        return sb.ToString();
    }

    private static void AppendSession(StringBuilder sb, DiagnosticSessionInfo info, Func<string, string> t)
    {
        Heading(sb, t("RepSectionSession"));
        sb.Append("<table>\n");
        Row(sb, t("DashAdapter"), info.Adapter.DisplayName);
        Row(sb, t("DashProtocols"),
            info.Adapter.SupportedProtocols.Count > 0 ? string.Join(", ", info.Adapter.SupportedProtocols) : null);
        Row(sb, t("DashStarted"),
            info.StartedAtUtc.UtcDateTime.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) + " UTC");
        sb.Append("</table>\n");
    }

    private static void AppendVehicle(StringBuilder sb, VehicleIdentity? vehicle, Func<string, string> t)
    {
        Heading(sb, t("RepSectionVehicle"));
        sb.Append("<table>\n");
        Row(sb, t("VehVin"), vehicle?.Vin);
        Row(sb, t("VehMake"), vehicle?.Make);
        Row(sb, t("VehModel"), vehicle?.Model);
        Row(sb, t("VehYear"), vehicle?.ModelYear?.ToString(CultureInfo.InvariantCulture));
        Row(sb, t("VehEngine"), vehicle?.Engine);
        Row(sb, t("VehMarket"), vehicle?.Market);
        sb.Append("</table>\n");
    }

    private static void AppendScan(StringBuilder sb, IReadOnlyList<EcuScanResult> scan, Func<string, string> t)
    {
        Heading(sb, t("RepSectionScan"));
        if (scan.Count == 0)
        {
            sb.Append("<p>").Append(Encode(t("DashNoScan"))).Append("</p>\n");
            return;
        }

        sb.Append("<table>\n<tr><th>").Append(Encode(t("ScanEcu")))
          .Append("</th><th>").Append(Encode(t("ScanName")))
          .Append("</th><th>").Append(Encode(t("ScanStatus")))
          .Append("</th><th>").Append(Encode(t("ScanDtcCount")))
          .Append("</th><th>").Append(Encode(t("ScanNotes"))).Append("</th></tr>\n");
        foreach (var ecu in scan)
        {
            sb.Append("<tr><td>").Append(Encode(ecu.EcuId))
              .Append("</td><td>").Append(Encode(ecu.DisplayName))
              .Append("</td><td>").Append(Encode(t("EcuStatus_" + ecu.Status)))
              .Append("</td><td>").Append(ecu.Dtcs.Count.ToString(CultureInfo.InvariantCulture))
              .Append("</td><td>").Append(Encode(Value(ecu.Notes))).Append("</td></tr>\n");
        }

        sb.Append("</table>\n");
    }

    private static void AppendDtcs(StringBuilder sb, IReadOnlyList<EcuScanResult> scan, Func<string, string> t)
    {
        if (scan.Count == 0)
        {
            return;
        }

        Heading(sb, t("RepSectionDtc"));
        if (scan.All(ecu => ecu.Dtcs.Count == 0))
        {
            sb.Append("<p>").Append(Encode(t("DtcNone"))).Append("</p>\n");
            return;
        }

        sb.Append("<table>\n<tr><th>").Append(Encode(t("DtcEcu")))
          .Append("</th><th>").Append(Encode(t("DtcCode")))
          .Append("</th><th>").Append(Encode(t("DtcDescription")))
          .Append("</th><th>").Append(Encode(t("DtcStatus"))).Append("</th></tr>\n");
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

                sb.Append("<tr><td>").Append(Encode(ecu.DisplayName))
                  .Append("</td><td>").Append(Encode(dtc.Code))
                  .Append("</td><td>").Append(Encode(Value(dtc.Description)))
                  .Append("</td><td>").Append(Encode(flags.Count > 0 ? string.Join(", ", flags) : Unknown))
                  .Append("</td></tr>\n");
            }
        }

        sb.Append("</table>\n");
    }

    private static void Heading(StringBuilder sb, string text)
        => sb.Append("<h2>").Append(Encode(text)).Append("</h2>\n");

    private static void Row(StringBuilder sb, string label, string? value)
        => sb.Append("<tr><th>").Append(Encode(label)).Append("</th><td>")
             .Append(Encode(Value(value))).Append("</td></tr>\n");

    private static string Value(string? value)
        => string.IsNullOrWhiteSpace(value) ? Unknown : value;

    private static string Encode(string value) => WebUtility.HtmlEncode(value);
}
