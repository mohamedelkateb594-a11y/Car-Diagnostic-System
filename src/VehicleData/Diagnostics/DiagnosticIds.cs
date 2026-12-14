using System.Globalization;

namespace VehicleData.Diagnostics;

/// <summary>Parsing and normalising of the ids that the definition repository and the diagnostic service exchange.</summary>
internal static class DiagnosticIds
{
    /// <summary>Upper case, no "0x" prefix, no leading zeros ("07E8" and "0x7e8" become "7E8"). Null for blank.</summary>
    public static string? NormalizeAddress(string? address)
    {
        var text = address?.Trim().ToUpperInvariant();
        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        if (text.StartsWith("0X", StringComparison.Ordinal))
        {
            text = text[2..];
        }

        text = text.TrimStart('0');
        return text.Length == 0 ? "0" : text;
    }

    /// <summary>
    /// Parses "PID:0x0C" (service 1) and "PID:0x02:0x05" (service 2, PID 5), the forms written by
    /// <see cref="JsonVehicleDefinitionRepository"/>.
    /// </summary>
    public static bool TryParsePid(string? id, out int service, out int pid)
    {
        service = 0;
        pid = 0;
        if (id is null)
        {
            return false;
        }

        var parts = id.Trim().Split(':');
        if (parts.Length is < 2 or > 3 || !parts[0].Equals("PID", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (parts.Length == 2)
        {
            service = 1;
            return TryHexByte(parts[1], out pid);
        }

        return TryHexByte(parts[1], out service) && TryHexByte(parts[2], out pid);
    }

    private static bool TryHexByte(string text, out int value)
    {
        value = 0;
        var hex = text.Trim();
        if (hex.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            hex = hex[2..];
        }

        return hex.Length is >= 1 and <= 2
               && int.TryParse(hex, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out value);
    }
}
