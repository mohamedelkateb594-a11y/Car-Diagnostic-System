using VehicleData;

namespace Diagnostic.Presentation;

/// <summary>
/// Whether the root PUBLIC keys that update packages are verified against were loaded. With no keys the application
/// refuses every update package; screens say so and never imply that updates work.
/// </summary>
public sealed record UpdateTrustStatus(bool HasKeys, int KeyCount, string? ErrorCode, string? Message)
{
    public static UpdateTrustStatus From(TrustedRootKeys keys)
    {
        ArgumentNullException.ThrowIfNull(keys);
        return new UpdateTrustStatus(keys.HasKeys, keys.Keys.Count, null, null);
    }

    public static UpdateTrustStatus Failed(string errorCode, string? message) => new(false, 0, errorCode, message);
}

/// <summary>
/// State of the documented VIN source table (data/vin/vin_sources.json). A loaded table with zero rows is shown
/// as such: the application then cannot name a manufacturer from a VIN.
/// </summary>
public sealed record VinTableStatus(bool IsLoaded, int SourceCount, int RowCount, string? ErrorCode, string? Message)
{
    public static VinTableStatus From(WmiRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(registry);
        return new VinTableStatus(true, registry.Sources.Count, registry.Entries.Count, null, null);
    }

    public static VinTableStatus Failed(string errorCode, string? message) => new(false, 0, 0, errorCode, message);
}
