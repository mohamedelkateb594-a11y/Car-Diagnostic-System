using System.Text.RegularExpressions;
using Contracts;

namespace VehicleData;

/// <param name="Manufacturer">Row from the documented WMI table, or null when the table is missing or has no row for this WMI.</param>
/// <param name="ManufacturerTableLoaded">False when no WMI table was supplied: the UI must not imply the make is unknown or known.</param>
public sealed record VinLookup(VinInfo Vin, WmiEntry? Manufacturer, bool ManufacturerTableLoaded);

/// <param name="Lookup">The offline VIN check the search was based on.</param>
/// <param name="Candidates">Possible variants only. Empty when the make cannot be named from the VIN or nothing
/// matches; the user then selects the vehicle manually. The user must always confirm a candidate.</param>
public sealed record VinVehicleSearch(VinLookup Lookup, IReadOnlyList<VehicleVariantInfo> Candidates);

/// <summary>
/// UI-facing queries over the vehicle definitions: make, model, year and engine lists, vehicle search, VIN check and
/// trouble code search. Every method returns an <see cref="OperationResult{T}"/> and never throws for missing data or
/// bad input. Codes: DATA_NOT_LOADED, INVALID_ARGUMENT, INVALID_VIN. The results describe definitions, not a connected vehicle.
/// </summary>
public sealed class VehicleSelectionService
{
    // Year and make taken from a VIN are not confirmed, so candidates never rank higher than a make/model match.
    private const double VinCandidateConfidence = 0.4;

    private readonly VehicleDataService _data;
    private readonly WmiRegistry? _wmi;

    /// <param name="data">The application's vehicle data service (load it first).</param>
    /// <param name="wmiRegistry">Optional documented WMI table, see data/vin/README.md.</param>
    public VehicleSelectionService(VehicleDataService data, WmiRegistry? wmiRegistry = null)
    {
        ArgumentNullException.ThrowIfNull(data);
        _data = data;
        _wmi = wmiRegistry;
    }

    public Task<OperationResult<IReadOnlyList<string>>> GetMakesAsync(CancellationToken ct) =>
        ReadAsync(reader => reader.GetMakesAsync(ct));

    public async Task<OperationResult<IReadOnlyList<string>>> GetModelsAsync(string? make, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(make))
            return Fail<IReadOnlyList<string>>("INVALID_ARGUMENT", "Choose a make first.");
        string chosenMake = make;
        return await ReadAsync(reader => reader.GetModelsAsync(chosenMake, ct)).ConfigureAwait(false);
    }

    /// <summary>Model years, newest first.</summary>
    public async Task<OperationResult<IReadOnlyList<int>>> GetYearsAsync(string? make, string? model, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(make) || string.IsNullOrWhiteSpace(model))
            return Fail<IReadOnlyList<int>>("INVALID_ARGUMENT", "Choose a make and a model first.");
        string chosenMake = make;
        string chosenModel = model;
        return await ReadAsync(reader => reader.GetYearsAsync(chosenMake, chosenModel, null, ct)).ConfigureAwait(false);
    }

    /// <summary>Engines recorded for the selection. An empty list means "not recorded", not "no engine".</summary>
    public async Task<OperationResult<IReadOnlyList<string>>> GetEnginesAsync(
        string? make, string? model, int year, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(make) || string.IsNullOrWhiteSpace(model) || year is < 1900 or > 2200)
            return Fail<IReadOnlyList<string>>("INVALID_ARGUMENT", "Choose a make, a model and a valid year first.");
        string chosenMake = make;
        string chosenModel = model;
        return await ReadAsync(reader => reader.GetEnginesAsync(chosenMake, chosenModel, year, ct)).ConfigureAwait(false);
    }

    /// <summary>Vehicle variants for the selection, with the match basis and verification level of each.</summary>
    public Task<OperationResult<IReadOnlyList<VehicleVariantInfo>>> SearchVehiclesAsync(
        string? make, string? model, int? year, string? engine, CancellationToken ct) =>
        ReadAsync(reader => reader.SearchAsync(make, model, year, engine, ct));

    /// <summary>
    /// Offline VIN check. Works without loaded data. Model years are candidates only; the user must confirm one.
    /// </summary>
    public OperationResult<VinLookup> DecodeVin(string? vin, int? latestYear = null)
    {
        var info = VinDecoder.Decode(vin, latestYear);
        if (info is null)
            return Fail<VinLookup>("INVALID_VIN", "A VIN has 17 characters: digits and letters except I, O and Q.");
        return Ok(new VinLookup(info, _wmi?.Lookup(info.Wmi), _wmi is not null));
    }

    /// <summary>
    /// Candidate variants for a VIN: the make named by the WMI table, limited to the VIN's candidate model years.
    /// A make matches when it appears as a whole word in the manufacturer name ("Toyota" in
    /// "TOYOTA MOTOR CORPORATION"). Nothing is guessed when the WMI has no row.
    /// </summary>
    public async Task<OperationResult<VinVehicleSearch>> SearchByVinAsync(
        string? vin, CancellationToken ct, int? latestYear = null)
    {
        var decoded = DecodeVin(vin, latestYear);
        if (decoded.Data is not { } lookup)
            return Fail<VinVehicleSearch>("INVALID_VIN", "A VIN has 17 characters: digits and letters except I, O and Q.");

        var reader = _data.Reader;
        if (reader is null)
            return Fail<VinVehicleSearch>("DATA_NOT_LOADED", "Vehicle data is not loaded.");

        var candidates = new List<VehicleVariantInfo>();
        if (lookup.Manufacturer is { } manufacturer)
        {
            var makes = await reader.GetMakesAsync(ct).ConfigureAwait(false);
            foreach (var make in makes.Where(m => ContainsWord(manufacturer.Manufacturer, m)))
            {
                foreach (var year in lookup.Vin.ModelYearCandidates)
                {
                    var found = await reader.SearchAsync(make, null, year, null, ct).ConfigureAwait(false);
                    candidates.AddRange(found.Select(v => v with { Confidence = VinCandidateConfidence }));
                }
            }
        }

        IReadOnlyList<VehicleVariantInfo> unique = candidates.DistinctBy(v => v.DefinitionId).ToList();
        return Ok(new VinVehicleSearch(lookup, unique));
    }

    /// <summary>Search-as-you-type over trouble code definitions (code prefix or description text).</summary>
    public OperationResult<IReadOnlyList<DtcRecord>> SearchDtcs(string? query, int limit = 50)
    {
        var definitions = _data.Definitions;
        if (definitions is null)
            return Fail<IReadOnlyList<DtcRecord>>("DATA_NOT_LOADED", "Vehicle data is not loaded.");
        if (limit <= 0)
            return Fail<IReadOnlyList<DtcRecord>>("INVALID_ARGUMENT", "limit must be greater than zero.");
        return Ok(definitions.SearchDtcs(query, limit));
    }

    private static bool ContainsWord(string text, string word) =>
        Regex.IsMatch(
            text,
            @"(?<![\p{L}\p{N}])" + Regex.Escape(word) + @"(?![\p{L}\p{N}])",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private async Task<OperationResult<T>> ReadAsync<T>(Func<IVehicleDefinitionReader, Task<T>> query)
    {
        var reader = _data.Reader;
        if (reader is null)
            return Fail<T>("DATA_NOT_LOADED", "Vehicle data is not loaded.");
        return Ok(await query(reader).ConfigureAwait(false));
    }

    private static OperationResult<T> Ok<T>(T data) =>
        new(OperationStatus.Success, data, null, null, DateTimeOffset.UtcNow, false);

    private static OperationResult<T> Fail<T>(string code, string message) =>
        new(OperationStatus.Failed, default, message, code, DateTimeOffset.UtcNow, false);
}
