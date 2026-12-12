using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace VehicleData;

/// <param name="Use">"data" = rows may be taken from it; "reference_only" = consulted for structure, no rows copied.</param>
/// <param name="LicenseReviewed">True only after the project owner reviewed the licence terms for distribution.</param>
/// <param name="ReviewedOn">Date (yyyy-MM-dd) the source and its terms were looked at; required for data sources.</param>
public sealed record WmiSource(
    string Key, string Title, string? Url, string License, bool LicenseReviewed,
    string Verification, string Use, string? ReviewedOn, string? Notes);

/// <param name="RetrievedOn">Date (yyyy-MM-dd) this row was taken from <see cref="SourceKey"/>.</param>
public sealed record WmiEntry(string Wmi, string Manufacturer, string? Country, string SourceKey, string RetrievedOn);

/// <summary>
/// Documented table of World Manufacturer Identifiers (VIN positions 1-3). Every row names a data source that has a
/// licence statement, a URL and a review date; rows from a "reference_only" source are rejected. Loaded from
/// data/vin/vin_sources.json. Codes (thrown as <see cref="VehicleDefinitionFormatException"/>): WMI_NOT_FOUND,
/// WMI_UNREADABLE, WMI_TOO_LARGE, WMI_NOT_JSON, WMI_FORMAT_UNSUPPORTED, WMI_INVALID. Nothing is partially loaded.
/// </summary>
public sealed class WmiRegistry
{
    public const int MaxFileBytes = 2 * 1024 * 1024;
    private const int MaxReportedErrors = 20;

    private static readonly Regex KeyPattern = new("^[a-z0-9][a-z0-9._-]{0,63}$", RegexOptions.CultureInvariant);
    private static readonly Regex WmiPattern = new("^[A-HJ-NPR-Z0-9]{3}$", RegexOptions.CultureInvariant);
    private static readonly string[] Verifications = ["official", "cross_checked", "standard", "verified", "sample_unverified"];
    private static readonly string[] Uses = ["data", "reference_only"];

    private readonly Dictionary<string, WmiEntry> _byWmi;

    private WmiRegistry(int dataVersion, IReadOnlyList<WmiSource> sources, IReadOnlyList<WmiEntry> entries)
    {
        DataVersion = dataVersion;
        Sources = sources;
        Entries = entries;
        _byWmi = entries.ToDictionary(e => e.Wmi, StringComparer.Ordinal);
    }

    public int DataVersion { get; }

    public IReadOnlyList<WmiSource> Sources { get; }

    public IReadOnlyList<WmiEntry> Entries { get; }

    /// <summary>The manufacturer row for a WMI (3 characters, any case), or null when the table has none.</summary>
    public WmiEntry? Lookup(string? wmi)
    {
        var key = wmi?.Trim().ToUpperInvariant();
        return key is not null && _byWmi.TryGetValue(key, out var entry) ? entry : null;
    }

    public WmiSource? GetSource(string key) => Sources.FirstOrDefault(s => s.Key == key);

    public static WmiRegistry LoadFile(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (!File.Exists(path))
            throw new VehicleDefinitionFormatException("WMI_NOT_FOUND", "The VIN source file was not found.");

        byte[] bytes;
        try
        {
            if (new FileInfo(path).Length > MaxFileBytes)
                throw new VehicleDefinitionFormatException("WMI_TOO_LARGE", "The VIN source file is too large.");
            bytes = File.ReadAllBytes(path);
        }
        catch (Exception ex) when (ex is not VehicleDefinitionFormatException
                                   && (ex is IOException or UnauthorizedAccessException))
        {
            throw new VehicleDefinitionFormatException(
                "WMI_UNREADABLE", "The VIN source file could not be read: " + ex.Message, inner: ex);
        }

        return Parse(bytes);
    }

    public static WmiRegistry Parse(byte[] json)
    {
        ArgumentNullException.ThrowIfNull(json);
        if (json.Length > MaxFileBytes)
            throw new VehicleDefinitionFormatException("WMI_TOO_LARGE", "The VIN source file is too large.");

        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(json);
        }
        catch (JsonException ex)
        {
            throw new VehicleDefinitionFormatException("WMI_NOT_JSON", "The VIN source file is not valid JSON.", inner: ex);
        }

        using (doc)
        {
            return Build(doc.RootElement);
        }
    }

    private static WmiRegistry Build(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object)
            throw Invalid(new[] { "The file must be a JSON object." });
        if (!TryInt(root, "format_version", out var format))
            throw Invalid(new[] { "format_version is missing." });
        if (format != 1)
            throw new VehicleDefinitionFormatException("WMI_FORMAT_UNSUPPORTED", "format_version " + format + " is not supported.");

        var errors = new List<string>();
        if (!TryInt(root, "data_version", out var dataVersion) || dataVersion < 1)
            errors.Add("data_version must be a whole number >= 1.");

        var sources = new List<WmiSource>();
        var sourceByKey = new Dictionary<string, WmiSource>(StringComparer.Ordinal);
        if (!root.TryGetProperty("sources", out var sourceArray) || sourceArray.ValueKind != JsonValueKind.Array)
        {
            errors.Add("sources must be an array.");
        }
        else
        {
            var index = 0;
            foreach (var s in sourceArray.EnumerateArray())
            {
                index++;
                var key = Text(s, "key");
                if (key is null || !KeyPattern.IsMatch(key))
                {
                    errors.Add("sources[" + index + "]: key is missing or invalid.");
                    continue;
                }

                var label = "source " + key;
                if (sourceByKey.ContainsKey(key))
                {
                    errors.Add(label + ": duplicate key.");
                    continue;
                }

                var title = Text(s, "title");
                var license = Text(s, "license");
                var verification = Text(s, "verification");
                var use = Text(s, "use");
                var url = Text(s, "url");
                var reviewedOn = Text(s, "reviewed_on");
                var licenseReviewed = s.TryGetProperty("license_reviewed", out var flag) && flag.ValueKind == JsonValueKind.True;

                if (title is null)
                    errors.Add(label + ": title is required.");
                if (license is null)
                    errors.Add(label + ": license is required.");
                if (verification is null || !Verifications.Contains(verification))
                    errors.Add(label + ": verification is missing or unknown.");
                if (use is null || !Uses.Contains(use))
                    errors.Add(label + ": use must be data or reference_only.");
                if (url is not null && !(Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps))
                    errors.Add(label + ": url must be an absolute https URL.");
                if (use == "data")
                {
                    if (url is null)
                        errors.Add(label + ": a data source needs a url.");
                    if (!IsDate(reviewedOn))
                        errors.Add(label + ": a data source needs reviewed_on (yyyy-MM-dd).");
                }

                var source = new WmiSource(
                    key, title ?? string.Empty, url, license ?? string.Empty, licenseReviewed,
                    verification ?? string.Empty, use ?? string.Empty, reviewedOn, Text(s, "notes"));
                sources.Add(source);
                sourceByKey[key] = source;
            }
        }

        var entries = new List<WmiEntry>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        if (!root.TryGetProperty("wmi", out var wmiArray) || wmiArray.ValueKind != JsonValueKind.Array)
        {
            errors.Add("wmi must be an array.");
        }
        else
        {
            var index = 0;
            foreach (var e in wmiArray.EnumerateArray())
            {
                index++;
                var code = Text(e, "wmi")?.ToUpperInvariant();
                if (code is null || !WmiPattern.IsMatch(code))
                {
                    errors.Add("wmi[" + index + "]: wmi must be 3 characters from 0-9 and A-Z without I, O, Q.");
                    continue;
                }

                var label = "WMI " + code;
                if (!seen.Add(code))
                {
                    errors.Add(label + ": duplicate.");
                    continue;
                }

                var manufacturer = Text(e, "manufacturer");
                var sourceKey = Text(e, "source");
                var retrievedOn = Text(e, "retrieved_on");
                if (manufacturer is null || manufacturer.Length > 100)
                    errors.Add(label + ": manufacturer is required (max 100 characters).");
                if (sourceKey is null || !sourceByKey.TryGetValue(sourceKey, out var rowSource))
                    errors.Add(label + ": source is missing or not listed in sources.");
                else if (rowSource.Use != "data")
                    errors.Add(label + ": source " + sourceKey + " is reference_only and cannot provide rows.");
                if (!IsDate(retrievedOn))
                    errors.Add(label + ": retrieved_on (yyyy-MM-dd) is required.");

                entries.Add(new WmiEntry(
                    code, manufacturer ?? string.Empty, Text(e, "country"), sourceKey ?? string.Empty,
                    retrievedOn ?? string.Empty));
            }
        }

        if (errors.Count > 0)
            throw Invalid(errors);

        return new WmiRegistry(dataVersion, sources, entries);
    }

    private static VehicleDefinitionFormatException Invalid(IReadOnlyList<string> errors)
    {
        var shown = errors.Take(MaxReportedErrors).ToList();
        var message = "The VIN source file is invalid (" + errors.Count + " problem(s)): " + shown[0];
        return new VehicleDefinitionFormatException("WMI_INVALID", message, shown);
    }

    private static string? Text(JsonElement obj, string name)
    {
        if (obj.ValueKind != JsonValueKind.Object || !obj.TryGetProperty(name, out var e) || e.ValueKind != JsonValueKind.String)
            return null;
        var value = e.GetString()?.Trim();
        return string.IsNullOrEmpty(value) ? null : value;
    }

    private static bool TryInt(JsonElement obj, string name, out int value)
    {
        value = 0;
        return obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out var e)
            && e.ValueKind == JsonValueKind.Number && e.TryGetInt32(out value);
    }

    private static bool IsDate(string? text) =>
        text is not null && DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _);
}
