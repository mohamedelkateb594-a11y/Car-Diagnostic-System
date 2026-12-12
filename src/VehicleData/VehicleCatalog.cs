namespace VehicleData;

/// <summary>
/// Selection lists for the vehicle picker (make, model, model year, engine), built only on
/// <see cref="IVehicleDefinitionReader.SearchAsync"/>, so it works with any definition backend.
/// </summary>
public static class VehicleCatalog
{
    public static async Task<IReadOnlyList<string>> GetMakesAsync(
        this IVehicleDefinitionReader reader, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(reader);
        var variants = await reader.SearchAsync(null, null, null, null, ct).ConfigureAwait(false);
        return DistinctSorted(variants.Select(v => v.Make));
    }

    public static async Task<IReadOnlyList<string>> GetModelsAsync(
        this IVehicleDefinitionReader reader, string make, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(reader);
        // A blank value means "no filter" in SearchAsync, which would mix all makes into one list.
        ArgumentException.ThrowIfNullOrWhiteSpace(make);
        var variants = await reader.SearchAsync(make, null, null, null, ct).ConfigureAwait(false);
        return DistinctSorted(variants.Select(v => v.Model));
    }

    /// <summary>
    /// Model years, newest first. A variant with no end year is still in production and is listed up to
    /// <paramref name="latestYear"/> (default: next calendar year). Variants with no start year are skipped.
    /// </summary>
    public static async Task<IReadOnlyList<int>> GetYearsAsync(
        this IVehicleDefinitionReader reader, string make, string model, int? latestYear, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentException.ThrowIfNullOrWhiteSpace(make);
        ArgumentException.ThrowIfNullOrWhiteSpace(model);
        var variants = await reader.SearchAsync(make, model, null, null, ct).ConfigureAwait(false);
        var openEnd = latestYear ?? DateTime.UtcNow.Year + 1;

        var years = new SortedSet<int>();
        foreach (var variant in variants)
        {
            if (variant.YearFrom is not int from) continue;
            var to = variant.YearTo ?? Math.Max(openEnd, from);
            for (var year = from; year <= to; year++)
                years.Add(year);
        }
        return years.Reverse().ToList();
    }

    /// <summary>
    /// Known engines for a make, model and year. The list can be empty even though the vehicle exists (engine not
    /// recorded): the caller should then use the make/model/year search result directly.
    /// </summary>
    public static async Task<IReadOnlyList<string>> GetEnginesAsync(
        this IVehicleDefinitionReader reader, string make, string model, int year, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentException.ThrowIfNullOrWhiteSpace(make);
        ArgumentException.ThrowIfNullOrWhiteSpace(model);
        var variants = await reader.SearchAsync(make, model, year, null, ct).ConfigureAwait(false);
        return DistinctSorted(variants.Select(v => v.Engine).OfType<string>());
    }

    private static IReadOnlyList<string> DistinctSorted(IEnumerable<string> values) =>
        values.Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(v => v, StringComparer.OrdinalIgnoreCase)
            .ToList();
}
