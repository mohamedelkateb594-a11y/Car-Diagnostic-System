namespace Diagnostic.Presentation.Services;

/// <summary>CSV text rules shared by the CSV exports (RFC 4180 quoting plus a guard against spreadsheet formulas).</summary>
internal static class CsvEscaper
{
    /// <summary>
    /// A text cell. A value a spreadsheet would read as a formula (starts with = + - @ tab or CR) gets a leading
    /// apostrophe; a value with a comma, quote or line break is quoted. Do not use it for numbers.
    /// </summary>
    public static string Text(string value)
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
