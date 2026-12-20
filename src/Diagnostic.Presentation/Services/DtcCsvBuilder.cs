using System.Text;
using Contracts;

namespace Diagnostic.Presentation.Services;

/// <summary>
/// Builds a CSV of the trouble codes of a scan (RFC 4180, CRLF line ends). One row per code: ecu_id, ecu_name, code,
/// description, stored, pending, status, simulated. A description or status the engine did not return is an empty
/// cell, never a made-up text. A simulated session is marked on every row, so an exported file can never pass for real data.
/// </summary>
public static class DtcCsvBuilder
{
    public static string Build(IEnumerable<EcuScanResult> scan, bool simulated)
    {
        ArgumentNullException.ThrowIfNull(scan);

        var sb = new StringBuilder("ecu_id,ecu_name,code,description,stored,pending,status,simulated\r\n");
        foreach (var ecu in scan)
        {
            foreach (var dtc in ecu.Dtcs)
            {
                sb.Append(CsvEscaper.Text(ecu.EcuId))
                  .Append(',').Append(CsvEscaper.Text(ecu.DisplayName))
                  .Append(',').Append(CsvEscaper.Text(dtc.Code))
                  .Append(',').Append(CsvEscaper.Text(dtc.Description ?? string.Empty))
                  .Append(',').Append(dtc.IsConfirmed ? "true" : "false")
                  .Append(',').Append(dtc.IsPending ? "true" : "false")
                  .Append(',').Append(CsvEscaper.Text(dtc.Status ?? string.Empty))
                  .Append(',').Append(simulated ? "true" : "false")
                  .Append("\r\n");
            }
        }

        return sb.ToString();
    }
}
