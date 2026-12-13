using System.Globalization;
using Contracts;

namespace VehicleData;

/// <summary>
/// Which definition data the application is using. The row counts and the per-source verification let a screen show
/// how much of it is documented and how much is sample data.
/// </summary>
public sealed record VehicleDataInfo(
    int DataVersion,
    DateTimeOffset? GeneratedAtUtc,
    string ContentSha256,
    bool ContainsSampleData,
    IReadOnlyDictionary<string, int> RowCounts,
    IReadOnlyList<DataSourceRecord> Sources);

/// <summary>
/// Stable, UI-facing API over the vehicle definition data (VehicleDataService): make, model, year and engine
/// lists, vehicle, ECU, PID, DTC and VIN queries. Every method returns an <see cref="OperationResult{T}"/> and never
/// throws for missing data or bad input. Error codes: DATA_NOT_LOADED, INVALID_ARGUMENT, INVALID_VIN, INVALID_DTC,
/// PID_UNKNOWN, PID_WRONG_LENGTH, PID_FORMULA_FAILED, SOURCE_UNKNOWN. The results describe definitions, not a
/// connected vehicle.
/// </summary>
public sealed class VehicleSelectionService
{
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

    // ---- vehicle ----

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

    // ---- ECU ----

    /// <summary>
    /// ECU definitions by text (name, protocol, CAN id) and/or vehicle. Generic OBD-II ECUs apply to any OBD-II vehicle
    /// (<see cref="EcuSearchHit.VehicleDefinitionId"/> is null); vehicle-specific ones are returned only for a matching vehicle.
    /// </summary>
    public OperationResult<IReadOnlyList<EcuSearchHit>> SearchEcus(
        string? text, string? make = null, string? model = null, int? year = null, string? engine = null, int limit = 50)
    {
        var definitions = _data.Definitions;
        if (definitions is null)
            return Fail<IReadOnlyList<EcuSearchHit>>("DATA_NOT_LOADED", "Vehicle data is not loaded.");
        if (limit <= 0)
            return Fail<IReadOnlyList<EcuSearchHit>>("INVALID_ARGUMENT", "limit must be greater than zero.");
        return Ok(definitions.SearchEcus(text, make, model, year, engine, limit));
    }

    /// <summary>ECU definitions of one vehicle definition (id from <see cref="SearchVehiclesAsync"/>).</summary>
    public async Task<OperationResult<IReadOnlyList<EcuInfo>>> GetEcusForVehicleAsync(
        string? vehicleDefinitionId, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(vehicleDefinitionId))
            return Fail<IReadOnlyList<EcuInfo>>("INVALID_ARGUMENT", "A vehicle definition id is required.");
        string id = vehicleDefinitionId;
        return await ReadAsync(reader => reader.GetEcusAsync(id, ct)).ConfigureAwait(false);
    }

    /// <summary>
    /// Parameters (PIDs with unit, formula and defined range; DIDs) of one ECU definition (id from <see cref="SearchEcus"/>
    /// or <see cref="GetEcusForVehicleAsync"/>).
    /// </summary>
    public async Task<OperationResult<IReadOnlyList<ParameterInfo>>> GetParametersAsync(
        string? ecuDefinitionId, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(ecuDefinitionId))
            return Fail<IReadOnlyList<ParameterInfo>>("INVALID_ARGUMENT", "An ECU definition id is required.");
        string id = ecuDefinitionId;
        return await ReadAsync(reader => reader.GetParametersAsync(id, ct)).ConfigureAwait(false);
    }

    // ---- PID ----

    public OperationResult<IReadOnlyList<PidDefinition>> ListPids(string? text = null)
    {
        var definitions = _data.Definitions;
        return definitions is null
            ? Fail<IReadOnlyList<PidDefinition>>("DATA_NOT_LOADED", "Vehicle data is not loaded.")
            : Ok(definitions.List(text));
    }

    public OperationResult<PidDefinition> FindPid(int service, int pid)
    {
        var definitions = _data.Definitions;
        if (definitions is null)
            return Fail<PidDefinition>("DATA_NOT_LOADED", "Vehicle data is not loaded.");
        var found = definitions.Find(service, pid);
        return found is null
            ? Fail<PidDefinition>("PID_UNKNOWN", "No definition for this PID.")
            : Ok(found);
    }

    /// <summary>
    /// Decodes the raw data bytes of a PID response (after the service and PID echo) with the recorded formula and
    /// reports whether the value is outside the recorded range. The byte count must match the definition.
    /// </summary>
    public OperationResult<PidDecodeResult> DecodePid(int service, int pid, byte[]? data)
    {
        var definitions = _data.Definitions;
        if (definitions is null)
            return Fail<PidDecodeResult>("DATA_NOT_LOADED", "Vehicle data is not loaded.");
        if (data is null || data.Length == 0)
            return Fail<PidDecodeResult>("INVALID_ARGUMENT", "The response data bytes are required.");

        var result = definitions.Decode(service, pid, data);
        return result.Status switch
        {
            PidDecodeStatus.Ok => Ok(result),
            PidDecodeStatus.UnknownPid => Fail<PidDecodeResult>("PID_UNKNOWN", "No definition for this PID."),
            PidDecodeStatus.WrongLength => Fail<PidDecodeResult>(
                "PID_WRONG_LENGTH", "The response has " + data.Length.ToString(CultureInfo.InvariantCulture)
                + " data bytes; the definition has " + result.Definition!.NumBytes.ToString(CultureInfo.InvariantCulture) + "."),
            _ => Fail<PidDecodeResult>("PID_FORMULA_FAILED", "The recorded formula could not be evaluated for this response."),
        };
    }

    // ---- DTC ----

    /// <summary>
    /// What a trouble code means: system and scope from the code structure, and the recorded definition with its source.
    /// <see cref="DtcExplanation.Definition"/> is null when the data has no generic definition for it.
    /// </summary>
    public OperationResult<DtcExplanation> ExplainDtc(string? code)
    {
        var explanation = _data.Definitions.Explain(code);
        return explanation is null
            ? Fail<DtcExplanation>("INVALID_DTC", "Not a trouble code: expected a letter P, B, C or U and four hex digits.")
            : Ok(explanation);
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

    // ---- VIN ----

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

    // ---- data and sources ----

    /// <summary>Version, integrity hash, row counts and sources (with licence and verification) of the loaded data.</summary>
    public OperationResult<VehicleDataInfo> GetDataInfo()
    {
        var definitions = _data.Definitions;
        if (definitions is null)
            return Fail<VehicleDataInfo>("DATA_NOT_LOADED", "Vehicle data is not loaded.");
        return Ok(new VehicleDataInfo(
            definitions.DataVersion,
            definitions.GeneratedAtUtc,
            definitions.ContentSha256,
            definitions.ContainsSampleData,
            definitions.RowCounts,
            definitions.Sources.Values.OrderBy(s => s.SourceId, StringComparer.Ordinal).ToList()));
    }

    public async Task<OperationResult<DataSourceRecord>> GetSourceAsync(string? sourceId, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(sourceId))
            return Fail<DataSourceRecord>("INVALID_ARGUMENT", "A source id is required.");
        var reader = _data.Reader;
        if (reader is null)
            return Fail<DataSourceRecord>("DATA_NOT_LOADED", "Vehicle data is not loaded.");
        var source = await reader.GetSourceAsync(sourceId, ct).ConfigureAwait(false);
        return source is null ? Fail<DataSourceRecord>("SOURCE_UNKNOWN", "No such source.") : Ok(source);
    }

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
