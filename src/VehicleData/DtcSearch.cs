using Contracts;

namespace VehicleData;

/// <summary>Search-as-you-type over trouble code definitions, by code prefix or by words in the description.</summary>
public static class DtcSearch
{
    /// <summary>
    /// Code-prefix matches come first, then description matches, each ordered by code. Like
    /// <see cref="IVehicleDefinitionReader.FindDtcAsync"/>, only generic definitions are returned.
    /// A blank query returns nothing. These are definitions, not codes read from a vehicle.
    /// </summary>
    public static IReadOnlyList<DtcRecord> SearchDtcs(
        this VehicleDefinitionSet definitions, string? query, int limit = 50)
    {
        ArgumentNullException.ThrowIfNull(definitions);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);
        var text = query?.Trim();
        if (string.IsNullOrEmpty(text)) return Array.Empty<DtcRecord>();

        return definitions.Dtcs
            .Where(x => x.IsGeneric)
            .Select(x => (Row: x, ByCode: x.Code.StartsWith(text, StringComparison.OrdinalIgnoreCase)))
            .Where(x => x.ByCode || x.Row.Description.Contains(text, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(x => x.ByCode)
            .ThenBy(x => x.Row.Code, StringComparer.Ordinal)
            .Take(limit)
            .Select(x => new DtcRecord(
                Code: x.Row.Code,
                Description: x.Row.Description,
                Status: null,
                EcuId: null,
                SourceId: x.Row.SourceKey,
                IsConfirmed: false,
                IsPending: false))
            .ToList();
    }
}
