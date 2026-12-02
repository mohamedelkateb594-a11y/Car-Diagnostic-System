using System.Globalization;
using Contracts;

namespace VehicleData;

/// <summary>
/// Read-only repository over a validated JSON definition set (no SQLite, no native code). The data is immutable
/// after loading, so the application can never modify definitions; an update replaces the file and takes effect on
/// the next start, without rebuilding the application.
/// IDs are unchanged from the SQLite version: variant = "v:&lt;n&gt;", ECU = "e:&lt;n&gt;" (n = 1-based position in
/// the file: generic ECUs first, then variant ECUs; variants in file order), source id = source key.
/// IDs are only stable for one file version; do not persist them across data updates.
/// </summary>
public sealed class JsonVehicleDefinitionRepository : IVehicleDefinitionReader
{
    private readonly VehicleDefinitionSet _set;

    public JsonVehicleDefinitionRepository(VehicleDefinitionSet definitions)
    {
        ArgumentNullException.ThrowIfNull(definitions);
        _set = definitions;
    }

    /// <summary>Loads and validates the file; throws <see cref="VehicleDefinitionFormatException"/> if unusable.</summary>
    public static JsonVehicleDefinitionRepository Load(string path) =>
        new(VehicleDefinitionLoader.LoadFile(path));

    public VehicleDefinitionSet Definitions => _set;

    // Decision (temporary, unchanged): the data has no VIN/WMI table, so a VIN cannot be matched to a definition.
    // Returning an empty list is the honest answer; callers fall back to manual selection.
    public Task<IReadOnlyList<VehicleVariantInfo>> FindByVinAsync(string vin, CancellationToken ct)
    {
        if (ct.IsCancellationRequested) return Task.FromCanceled<IReadOnlyList<VehicleVariantInfo>>(ct);
        return Task.FromResult<IReadOnlyList<VehicleVariantInfo>>(Array.Empty<VehicleVariantInfo>());
    }

    public Task<IReadOnlyList<VehicleVariantInfo>> SearchAsync(
        string? make, string? model, int? year, string? engine, CancellationToken ct)
    {
        if (ct.IsCancellationRequested) return Task.FromCanceled<IReadOnlyList<VehicleVariantInfo>>(ct);

        var makeFilter = Normalize(make);
        var modelFilter = Normalize(model);
        var engineFilter = Normalize(engine);

        IEnumerable<VariantRow> query = _set.Variants;
        if (makeFilter is not null)
            query = query.Where(v => string.Equals(v.Make, makeFilter, StringComparison.OrdinalIgnoreCase));
        if (modelFilter is not null)
            query = query.Where(v => string.Equals(v.Model, modelFilter, StringComparison.OrdinalIgnoreCase));
        if (year is not null)
        {
            // YearTo null means open-ended (still in production), same meaning as tools/data-import search.py.
            var y = year.Value;
            query = query.Where(v => v.YearFrom <= y && (v.YearTo is null || v.YearTo >= y));
        }
        // A variant whose engine is unknown (null) never matches an engine filter.
        if (engineFilter is not null)
            query = query.Where(v => v.Engine is not null && string.Equals(v.Engine, engineFilter, StringComparison.OrdinalIgnoreCase));

        var (basis, confidence) = Classify(year, engineFilter);
        var results = query
            .OrderBy(v => v.Make, StringComparer.Ordinal)
            .ThenBy(v => v.Model, StringComparer.Ordinal)
            .ThenBy(v => v.YearFrom)
            .ThenBy(v => v.Id)
            .Select(v => new VehicleVariantInfo(
                DefinitionId: "v:" + v.Id.ToString(CultureInfo.InvariantCulture),
                Make: v.Make,
                Model: v.Model,
                YearFrom: v.YearFrom,
                YearTo: v.YearTo,
                Engine: v.Engine,
                Market: v.Market,
                Confidence: confidence,
                Basis: basis,
                SourceId: v.SourceKey,
                Verification: _set.Sources[v.SourceKey].Verification))
            .ToList();
        return Task.FromResult<IReadOnlyList<VehicleVariantInfo>>(results);
    }

    public Task<IReadOnlyList<EcuInfo>> GetEcusAsync(string vehicleDefinitionId, CancellationToken ct)
    {
        if (ct.IsCancellationRequested) return Task.FromCanceled<IReadOnlyList<EcuInfo>>(ct);

        // The generic OBD-II ECU is only returned for a vehicle that exists; an unknown id yields nothing.
        if (!TryParseId(vehicleDefinitionId, 'v', out var variantId) || _set.Variants.All(v => v.Id != variantId))
            return Task.FromResult<IReadOnlyList<EcuInfo>>(Array.Empty<EcuInfo>());

        // Generic ECUs (no variant) apply to any existing OBD-II vehicle; variant-specific ones only to this variant.
        var results = _set.Ecus
            .Where(e => e.VariantId is null || e.VariantId == variantId)
            .OrderBy(e => e.Id)
            .Select(e => new EcuInfo(
                EcuDefinitionId: "e:" + e.Id.ToString(CultureInfo.InvariantCulture),
                DisplayName: e.Name,
                System: e.Protocol,
                RequestCanId: e.TxId,
                ResponseCanId: e.RxId,
                SupportedServices: e.Services.Select(s => $"0x{s.ServiceId:X2}").ToList(),
                // Variant-specific rows are defined for this vehicle; generic rows are only a default.
                Applicability: e.VariantId is null ? SupportLevel.Unknown : SupportLevel.Supported,
                SourceId: e.SourceKey))
            .ToList();
        return Task.FromResult<IReadOnlyList<EcuInfo>>(results);
    }

    public Task<IReadOnlyList<ParameterInfo>> GetParametersAsync(string ecuDefinitionId, CancellationToken ct)
    {
        if (ct.IsCancellationRequested) return Task.FromCanceled<IReadOnlyList<ParameterInfo>>(ct);

        if (!TryParseId(ecuDefinitionId, 'e', out var ecuId))
            return Task.FromResult<IReadOnlyList<ParameterInfo>>(Array.Empty<ParameterInfo>());
        var ecu = _set.Ecus.FirstOrDefault(e => e.Id == ecuId);
        if (ecu is null)
            return Task.FromResult<IReadOnlyList<ParameterInfo>>(Array.Empty<ParameterInfo>());

        var results = new List<ParameterInfo>();

        // Standard OBD-II PIDs are attached to the generic OBD-II ECUs only (Decision, temporary: the data does not
        // link PIDs to ECUs). Applicability stays Unknown: the data does not say that a particular vehicle supports a
        // PID; the live PID-support bitmaps decide that.
        if (ecu.VariantId is null)
        {
            foreach (var p in _set.Pids.OrderBy(p => p.Service).ThenBy(p => p.Pid))
            {
                var id = p.Service == 1
                    ? $"PID:0x{p.Pid:X2}"
                    : $"PID:0x{p.Service:X2}:0x{p.Pid:X2}";
                results.Add(new ParameterInfo(
                    id, p.Name, p.Unit,
                    Description: null,
                    DecodeFormula: p.Formula,
                    Applicability: SupportLevel.Unknown,
                    SourceId: p.SourceKey));
            }
        }

        foreach (var d in ecu.Dids.OrderBy(d => d.Did))
        {
            results.Add(new ParameterInfo(
                $"DID:0x{d.Did:X4}", d.Name,
                Unit: null, Description: null, DecodeFormula: null,
                Applicability: SupportLevel.Supported,
                SourceId: d.SourceKey));
        }
        return Task.FromResult<IReadOnlyList<ParameterInfo>>(results);
    }

    public Task<DataSourceRecord?> GetSourceAsync(string sourceId, CancellationToken ct)
    {
        if (ct.IsCancellationRequested) return Task.FromCanceled<DataSourceRecord?>(ct);
        if (string.IsNullOrWhiteSpace(sourceId)) return Task.FromResult<DataSourceRecord?>(null);
        return Task.FromResult(_set.Sources.TryGetValue(sourceId, out var source) ? source : null);
    }

    /// <summary>
    /// Looks up a DTC definition and returns it as the official <see cref="DtcRecord"/>. This is a definition lookup,
    /// not a read from a vehicle: Status/EcuId are null and IsConfirmed/IsPending are false. Returns null for
    /// malformed codes and for codes with no definition (never an invented description).
    /// Intentional change from the SQLite version: entries flagged is_generic=false (manufacturer-specific wording,
    /// not checked) are NOT returned as a generic definition. <paramref name="make"/> is accepted for compatibility;
    /// the data format has no manufacturer-specific DTC entries yet.
    /// </summary>
    public Task<DtcRecord?> FindDtcAsync(string code, string? make, CancellationToken ct)
    {
        if (ct.IsCancellationRequested) return Task.FromCanceled<DtcRecord?>(ct);

        var normalized = NormalizeDtcCode(code);
        if (normalized is null) return Task.FromResult<DtcRecord?>(null);
        var row = _set.Dtcs.FirstOrDefault(d => d.IsGeneric && d.Code == normalized);
        if (row is null) return Task.FromResult<DtcRecord?>(null);

        var record = new DtcRecord(
            Code: row.Code,
            Description: row.Description,
            Status: null,
            EcuId: null,
            SourceId: row.SourceKey,
            IsConfirmed: false,
            IsPending: false);
        return Task.FromResult<DtcRecord?>(record);
    }

    // Confidence describes how specifically the query pinned the vehicle, not whether it supports a function.
    private static (MatchBasis, double) Classify(int? year, string? engine) =>
        (year, engine) switch
        {
            (not null, not null) => (MatchBasis.MakeModelYearEngine, 1.0),
            (not null, null) => (MatchBasis.MakeModelYear, 0.7),
            _ => (MatchBasis.MakeModel, 0.4),
        };

    private static string? Normalize(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string? NormalizeDtcCode(string? code)
    {
        var c = code?.Trim().ToUpperInvariant();
        return VehicleDefinitionLoader.IsDtcCode(c) ? c : null;
    }

    private static bool TryParseId(string id, char prefix, out long value)
    {
        value = 0;
        return id is { Length: > 2 } && id[0] == prefix && id[1] == ':'
            && long.TryParse(id.AsSpan(2), NumberStyles.None, CultureInfo.InvariantCulture, out value);
    }
}
