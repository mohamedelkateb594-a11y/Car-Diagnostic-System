using System.Globalization;
using System.Text;
using Diagnostic.Presentation.ViewModels;

namespace Diagnostic.Presentation.Services;

/// <summary>
/// Builds a CSV (RFC 4180, CRLF line ends, invariant number format) from the live data history on screen.
/// One row per reading: timestamp_utc, parameter_id, name, value, unit, simulated. Simulated readings are marked in
/// the file itself, so an exported file can never pass for real data. Text cells that start with a character a
/// spreadsheet reads as a formula (= + - @) get a leading apostrophe.
/// </summary>
public static class LiveDataCsvBuilder
{
    public static string Build(IEnumerable<LiveSeriesViewModel> series)
    {
        ArgumentNullException.ThrowIfNull(series);

        var rows = series
            .SelectMany(s => s.Samples.Select(sample => (Series: s, Sample: sample)))
            .OrderBy(row => row.Sample.TimestampUtc)
            .ThenBy(row => row.Series.ParameterId, StringComparer.Ordinal)
            .ToList();

        var sb = new StringBuilder("timestamp_utc,parameter_id,name,value,unit,simulated\r\n");
        foreach (var (s, sample) in rows)
        {
            sb.Append(sample.TimestampUtc.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture))
              .Append(',').Append(Text(s.ParameterId))
              .Append(',').Append(Text(s.Name))
              .Append(',').Append(sample.Value.ToString("R", CultureInfo.InvariantCulture))
              .Append(',').Append(Text(s.Unit))
              .Append(',').Append(sample.IsSimulated ? "true" : "false")
              .Append("\r\n");
        }

        return sb.ToString();
    }

    private static string Text(string value)
    {
        if (value.Length > 0 && value[0] is '=' or '+' or '-' or '@' or '\t' or '\r')
        {
            value = "'" + value;
        }

        return value.IndexOfAny(new[] { ',', '"', '\r', '\n' }) >= 0
            ? "\"" + value.Replace("\"", "\"\"") + "\""
            : value;
    }
}
