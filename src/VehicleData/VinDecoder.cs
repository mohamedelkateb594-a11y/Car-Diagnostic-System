namespace VehicleData;

/// <param name="Vin">Normalized (trimmed, upper case) VIN.</param>
/// <param name="Wmi">World manufacturer identifier (positions 1-3). Not mapped to a make: no sourced WMI table yet.</param>
/// <param name="ModelYearCandidates">Newest first. The year code repeats every 30 years, and outside North America
/// position 10 is not necessarily a year code, so the user must confirm the year.</param>
/// <param name="CheckDigitMatches">Position 9 check. Mandatory in North America only, so false does not by itself
/// mean the VIN is wrong.</param>
public sealed record VinInfo(
    string Vin,
    string Wmi,
    IReadOnlyList<int> ModelYearCandidates,
    bool CheckDigitMatches);

/// <summary>Offline VIN structure checks (ISO 3779 layout, 49 CFR 565 year code and check digit).</summary>
public static class VinDecoder
{
    private const string YearCodes = "ABCDEFGHJKLMNPRSTVWXY123456789"; // 'A' = 1980, 30-year cycle
    private const string Letters = "ABCDEFGHJKLMNPRSTUVWXYZ";
    private const string LetterValues = "12345678123457923456789";
    private static readonly int[] Weights = [8, 7, 6, 5, 4, 3, 2, 10, 0, 9, 8, 7, 6, 5, 4, 3, 2];

    /// <summary>Returns null unless the text is 17 characters of 0-9 and A-Z without I, O and Q.</summary>
    public static VinInfo? Decode(string? vin, int? latestYear = null)
    {
        var text = vin?.Trim().ToUpperInvariant();
        if (text is null || text.Length != 17) return null;

        var sum = 0;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            int value;
            if (c is >= '0' and <= '9')
            {
                value = c - '0';
            }
            else
            {
                var index = Letters.IndexOf(c, StringComparison.Ordinal);
                if (index < 0) return null;
                value = LetterValues[index] - '0';
            }
            sum += value * Weights[i];
        }

        var remainder = sum % 11;
        var expected = remainder == 10 ? 'X' : (char)('0' + remainder);

        var years = new List<int>();
        var code = YearCodes.IndexOf(text[9], StringComparison.Ordinal);
        if (code >= 0)
        {
            var limit = latestYear ?? DateTime.UtcNow.Year + 1;
            for (var year = 1980 + code; year <= limit; year += 30)
                years.Insert(0, year);
        }

        return new VinInfo(text, text[..3], years, text[8] == expected);
    }
}
