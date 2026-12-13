using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;

namespace VehicleData;

/// <summary>
/// Loads and validates a JSON definition file (same payload format as tools/data-import). All-or-nothing:
/// any problem throws <see cref="VehicleDefinitionFormatException"/> and no data is exposed. The rules mirror
/// tools/data-import/vehicle_db/importer.py validate_payload (defence in depth: the app does not trust the file).
/// No code is ever executed from data; PID formulas are only checked against a character whitelist here.
/// </summary>
public static class VehicleDefinitionLoader
{
    public const int SupportedFormatVersion = 1;
    public const long MaxFileBytes = 16L * 1024 * 1024;
    private const int MaxErrors = 50;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        ReadCommentHandling = JsonCommentHandling.Disallow,
        AllowTrailingCommas = false,
        MaxDepth = 32,
    };

    public static VehicleDefinitionSet LoadFile(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var info = new FileInfo(path);
        if (!info.Exists)
            throw new VehicleDefinitionFormatException("DEFS_NOT_FOUND", "Vehicle definition file was not found.");
        if (info.Length > MaxFileBytes)
            throw new VehicleDefinitionFormatException("DEFS_TOO_LARGE", "Vehicle definition file is too large.");
        return Parse(File.ReadAllBytes(path));
    }

    public static VehicleDefinitionSet Parse(ReadOnlySpan<byte> utf8Json)
    {
        if (utf8Json.Length > MaxFileBytes)
            throw new VehicleDefinitionFormatException("DEFS_TOO_LARGE", "Vehicle definition data is too large.");

        // Hash the exact bytes received (integrity check; not authenticity).
        var sha256 = Convert.ToHexString(SHA256.HashData(utf8Json)).ToLowerInvariant();

        // A UTF-8 byte order mark (common when saved on Windows) is not accepted by the JSON reader.
        var body = utf8Json;
        if (body.Length >= 3 && body[0] == 0xEF && body[1] == 0xBB && body[2] == 0xBF)
            body = body[3..];

        DefinitionFileDto? dto;
        try
        {
            dto = JsonSerializer.Deserialize<DefinitionFileDto>(body, JsonOptions);
        }
        catch (JsonException ex)
        {
            throw new VehicleDefinitionFormatException("DEFS_NOT_JSON", "Definition file is not valid JSON: " + ex.Message, null, ex);
        }
        if (dto is null)
            throw new VehicleDefinitionFormatException("DEFS_NOT_JSON", "Definition file is empty or null.");

        return Build(dto, sha256);
    }

    private static VehicleDefinitionSet Build(DefinitionFileDto dto, string sha256)
    {
        var errors = new List<string>();
        void Err(string message)
        {
            if (errors.Count < MaxErrors) errors.Add(message);
        }

        var formatVersion = dto.Meta?.FormatVersion ?? SupportedFormatVersion;
        if (formatVersion != SupportedFormatVersion)
            throw new VehicleDefinitionFormatException("DEFS_FORMAT_UNSUPPORTED",
                $"Definition format version {formatVersion} is not supported (expected {SupportedFormatVersion}).");

        var dataVersion = dto.Meta?.DataVersion ?? 0;
        if (dataVersion < 0) Err("meta.data_version must not be negative");

        DateTimeOffset? generatedAt = null;
        var generatedText = dto.Meta?.GeneratedAt;
        if (!string.IsNullOrEmpty(generatedText))
        {
            if (DateTimeOffset.TryParse(generatedText, CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var parsedGenerated))
                generatedAt = parsedGenerated;
            else
                Err("meta.generated_at is not a valid date");
        }

        // ---- sources ----
        var sources = new Dictionary<string, DataSourceRecord>(StringComparer.Ordinal);
        foreach (var s in dto.Sources ?? new List<SourceDto?>())
        {
            if (s is null) { Err("null source entry"); continue; }
            var key = s.Key;
            if (string.IsNullOrWhiteSpace(key)) { Err("source without key"); continue; }
            if (sources.ContainsKey(key)) { Err($"duplicate source '{key}'"); continue; }
            if (string.IsNullOrWhiteSpace(s.Name)) Err($"source '{key}': missing name");
            if (string.IsNullOrWhiteSpace(s.License)) Err($"source '{key}': missing license");
            if (!TryParseVerification(s.Verification, out var verification))
            {
                Err($"source '{key}': invalid verification");
                continue;
            }
            var retrieved = ParseDate(s.RetrievedAt);
            if (verification is VerificationLevel.CrossChecked or VerificationLevel.Verified or VerificationLevel.Official)
            {
                // Documented claims must be traceable (same rule as the import tool).
                if (string.IsNullOrWhiteSpace(s.Url)) Err($"source '{key}': {s.Verification} requires url");
                if (retrieved is null) Err($"source '{key}': {s.Verification} requires a valid retrieved_at (yyyy-MM-dd)");
                if (string.IsNullOrWhiteSpace(s.Notes)) Err($"source '{key}': {s.Verification} requires notes");
            }
            sources[key] = new DataSourceRecord(
                key, s.Name ?? string.Empty, s.Url, s.License ?? string.Empty, s.LicenseUrl, retrieved, verification, s.Notes);
        }

        bool SourceOk(string? key, string where)
        {
            if (key is not null && sources.ContainsKey(key)) return true;
            Err($"{where}: unknown/missing source '{key}'");
            return false;
        }

        // ---- helpers for records shared by several places ----
        var allowedDataTypes = new HashSet<string>(StringComparer.Ordinal) { "ascii", "hex", "uint", "bool" };
        var allowedRisk = new HashSet<string>(StringComparer.Ordinal) { "read", "write", "actuate" };

        DidRow? ToDid(DidDto? d, string where)
        {
            if (d is null) { Err($"{where}: null did entry"); return null; }
            var w = $"{where}/did {d.Did}";
            var ok = true;
            if (d.Did is null or < 0 or > 0xFFFF) { Err($"{w}: did out of range"); ok = false; }
            if (string.IsNullOrWhiteSpace(d.Name)) { Err($"{w}: missing name"); ok = false; }
            if (d.DataType is null || !allowedDataTypes.Contains(d.DataType)) { Err($"{w}: bad data_type"); ok = false; }
            if (!SourceOk(d.Source, w)) ok = false;
            return ok ? new DidRow(d.Did!.Value, d.Name!, d.Source!) : null;
        }

        ServiceRow? ToService(ServiceDto? d, string where)
        {
            if (d is null) { Err($"{where}: null service entry"); return null; }
            var w = $"{where}/service {d.ProtocolFamily}/{d.ServiceId}";
            var ok = true;
            if (d.ProtocolFamily is not ("OBD" or "UDS")) { Err($"{w}: bad protocol_family"); ok = false; }
            if (d.RiskLevel is null || !allowedRisk.Contains(d.RiskLevel)) { Err($"{w}: bad risk_level"); ok = false; }
            if (d.ServiceId is null or < 0 or > 255) { Err($"{w}: bad service_id"); ok = false; }
            if (string.IsNullOrWhiteSpace(d.Name)) { Err($"{w}: missing name"); ok = false; }
            if (!SourceOk(d.Source, w)) ok = false;
            return ok ? new ServiceRow(d.ProtocolFamily!, d.ServiceId!.Value) : null;
        }

        // ---- ECUs (generic first, then variant-specific; ids are assigned in file order) ----
        var ecus = new List<EcuRow>();
        long nextEcuId = 1;
        var ecuDidCount = 0;
        var ecuServiceCount = 0;

        void AddEcu(EcuDto? e, long? variantId, string where)
        {
            if (e is null) { Err($"{where}: null ecu entry"); return; }
            var w = $"{where}/ecu '{e.Name}'";
            var ok = true;
            if (string.IsNullOrWhiteSpace(e.Name) || string.IsNullOrWhiteSpace(e.Protocol))
            {
                Err($"{w}: name and protocol required");
                ok = false;
            }
            if (!IsOptionalHex(e.TxId)) { Err($"{w}: tx_id not hex"); ok = false; }
            if (!IsOptionalHex(e.RxId)) { Err($"{w}: rx_id not hex"); ok = false; }
            if (!SourceOk(e.Source, w)) ok = false;

            var dids = new List<DidRow>();
            foreach (var d in e.Dids ?? new List<DidDto?>())
            {
                var row = ToDid(d, w);
                if (row is not null) dids.Add(row);
            }
            var services = new List<ServiceRow>();
            foreach (var sv in e.SupportedServices ?? new List<ServiceDto?>())
            {
                var row = ToService(sv, w);
                if (row is not null) services.Add(row);
            }

            var id = nextEcuId++;
            if (!ok) return;
            ecuDidCount += dids.Count;
            ecuServiceCount += services.Count;
            ecus.Add(new EcuRow(
                id, variantId, e.Name!, e.Protocol!, e.TxId, e.RxId, e.Source!,
                services.OrderBy(x => x.ProtocolFamily, StringComparer.Ordinal).ThenBy(x => x.ServiceId).ToList(),
                dids.OrderBy(x => x.Did).ToList()));
        }

        var genericIndex = 0;
        foreach (var e in dto.GenericEcus ?? new List<EcuDto?>())
            AddEcu(e, null, $"generic_ecu #{genericIndex++}");

        // ---- manufacturers / models / variants ----
        var variants = new List<VariantRow>();
        var seenVariants = new HashSet<string>(StringComparer.Ordinal);
        var seenManufacturers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long nextVariantId = 1;
        var modelCount = 0;
        foreach (var m in dto.Manufacturers ?? new List<ManufacturerDto?>())
        {
            if (m is null) { Err("null manufacturer entry"); continue; }
            var wm0 = $"manufacturer '{m.Name}'";
            if (string.IsNullOrWhiteSpace(m.Name)) { Err("manufacturer without name"); continue; }
            if (!seenManufacturers.Add(m.Name)) Err($"{wm0}: duplicate manufacturer");
            SourceOk(m.Source, wm0);
            foreach (var mo in m.Models ?? new List<ModelDto?>())
            {
                if (mo is null) { Err($"{wm0}: null model entry"); continue; }
                var wm = $"{wm0}/model '{mo.Name}'";
                if (string.IsNullOrWhiteSpace(mo.Name)) { Err($"{wm0}: model without name"); continue; }
                SourceOk(mo.Source, wm);
                modelCount++;
                foreach (var v in mo.Variants ?? new List<VariantDto?>())
                {
                    if (v is null) { Err($"{wm}: null variant entry"); continue; }
                    var wv = $"{wm}/variant '{v.EngineCode}'";
                    var ok = SourceOk(v.Source, wv);
                    var yearFrom = v.YearFrom;
                    if (yearFrom is null or < 1980 or > 2100) { Err($"{wv}: bad year_from"); ok = false; }
                    else if (v.YearTo is not null && v.YearTo < yearFrom) { Err($"{wv}: bad year_to"); ok = false; }
                    // Missing engine (null) is allowed = not available from the source; an empty string is not.
                    if (v.EngineCode is not null && string.IsNullOrWhiteSpace(v.EngineCode)) { Err($"{wv}: invalid engine_code"); ok = false; }

                    var market = string.IsNullOrEmpty(v.Market) ? null : v.Market;
                    var dupKey = string.Join('|', m.Name.ToUpperInvariant(), mo.Name.ToUpperInvariant(),
                        mo.Generation ?? string.Empty, yearFrom?.ToString(CultureInfo.InvariantCulture),
                        v.EngineCode ?? string.Empty, market ?? string.Empty);
                    if (!seenVariants.Add(dupKey)) { Err($"{wv}: duplicate variant"); ok = false; }

                    var variantId = nextVariantId++;
                    if (ok)
                        variants.Add(new VariantRow(variantId, m.Name, mo.Name, yearFrom!.Value, v.YearTo, v.EngineCode, market, v.Source!));

                    var ecuIndex = 0;
                    foreach (var e in v.Ecus ?? new List<EcuDto?>())
                        AddEcu(e, variantId, $"{wv}#{ecuIndex++}");
                }
            }
        }

        // ---- DTCs ----
        var dtcs = new List<DtcRow>();
        var seenCodes = new HashSet<string>(StringComparer.Ordinal);
        foreach (var d in dto.Dtcs ?? new List<DtcDto?>())
        {
            if (d is null) { Err("null dtc entry"); continue; }
            var w = $"dtc '{d.Code}'";
            var ok = true;
            if (!IsDtcCode(d.Code)) { Err($"{w}: invalid code format"); ok = false; }
            if (string.IsNullOrWhiteSpace(d.Description)) { Err($"{w}: missing description"); ok = false; }
            if (!SourceOk(d.Source, w)) ok = false;
            if (ok && !seenCodes.Add(d.Code!)) { Err($"{w}: duplicate code"); ok = false; }
            if (ok) dtcs.Add(new DtcRow(d.Code!, d.Description!, d.Source!, d.IsGeneric != false));
        }

        // ---- PIDs ----
        var pids = new List<PidRow>();
        var seenPids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var d in dto.Pids ?? new List<PidDto?>())
        {
            if (d is null) { Err("null pid entry"); continue; }
            var w = $"pid {d.Service}/{d.Pid}";
            var ok = true;
            if (d.Pid is null or < 0 or > 255) { Err($"{w}: pid out of range"); ok = false; }
            if (d.Service is null or < 0 or > 255) { Err($"{w}: bad service"); ok = false; }
            if (d.NumBytes is null or < 1 or > 4) { Err($"{w}: bad num_bytes"); ok = false; }
            if (string.IsNullOrWhiteSpace(d.Name)) { Err($"{w}: missing name"); ok = false; }
            if (!IsSafeFormula(d.Formula)) { Err($"{w}: bad formula"); ok = false; }
            // The defined range is optional, but never half given and never inverted.
            if ((d.MinValue is null) != (d.MaxValue is null)) { Err($"{w}: min_value and max_value must be given together"); ok = false; }
            else if (d.MinValue is double lowest && d.MaxValue is double highest && lowest > highest) { Err($"{w}: min_value is greater than max_value"); ok = false; }
            if (!SourceOk(d.Source, w)) ok = false;
            if (ok && !seenPids.Add($"{d.Service}/{d.Pid}")) { Err($"{w}: duplicate pid"); ok = false; }
            if (ok)
                pids.Add(new PidRow(
                    d.Service!.Value, d.Pid!.Value, d.Name!, d.Unit, d.Formula!, d.Source!,
                    d.NumBytes!.Value, d.MinValue, d.MaxValue));
        }

        // ---- global DIDs and services (validated and counted; they are not tied to an ECU) ----
        var globalDids = 0;
        foreach (var d in dto.Dids ?? new List<DidDto?>())
            if (ToDid(d, "dids") is not null) globalDids++;
        var globalServices = 0;
        foreach (var d in dto.Services ?? new List<ServiceDto?>())
            if (ToService(d, "services") is not null) globalServices++;

        if (errors.Count > 0)
        {
            var shown = string.Join("; ", errors.Take(10));
            var more = errors.Count > 10 ? $" (+{errors.Count - 10} more)" : string.Empty;
            throw new VehicleDefinitionFormatException("DEFS_INVALID", "Vehicle definition data is invalid: " + shown + more, errors);
        }

        var counts = new Dictionary<string, int>
        {
            ["manufacturers"] = seenManufacturers.Count,
            ["vehicle_models"] = modelCount,
            ["vehicle_variants"] = variants.Count,
            ["ecu_definitions"] = ecus.Count,
            ["dtc_definitions"] = dtcs.Count,
            ["pid_definitions"] = pids.Count,
            ["did_definitions"] = globalDids + ecuDidCount,
            ["supported_services"] = globalServices + ecuServiceCount,
        };

        return new VehicleDefinitionSet(
            formatVersion, dataVersion, generatedAt, sha256, sources, variants, ecus, pids, dtcs, counts);
    }

    private static bool TryParseVerification(string? value, out VerificationLevel level)
    {
        switch (value)
        {
            case "standard": level = VerificationLevel.Standard; return true;
            case "cross_checked": level = VerificationLevel.CrossChecked; return true;
            case "official": level = VerificationLevel.Official; return true;
            case "verified": level = VerificationLevel.Verified; return true;
            case "sample_unverified": level = VerificationLevel.SampleUnverified; return true;
            default: level = VerificationLevel.SampleUnverified; return false; // unknown values are rejected, never promoted
        }
    }

    private static DateOnly? ParseDate(string? text)
    {
        if (string.IsNullOrEmpty(text)) return null;
        var datePart = text.Length >= 10 ? text[..10] : text;
        if (DateOnly.TryParseExact(datePart, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
            return parsed;
        return null;
    }

    // SAE J2012 shape: [PBCU][0-3][0-9A-F]{3}, upper case.
    internal static bool IsDtcCode(string? code)
    {
        if (code is not { Length: 5 }) return false;
        if ("PBCU".IndexOf(code[0]) < 0) return false;
        if (code[1] < '0' || code[1] > '3') return false;
        for (var i = 2; i < 5; i++)
        {
            var c = code[i];
            var hex = (c >= '0' && c <= '9') || (c >= 'A' && c <= 'F');
            if (!hex) return false;
        }
        return true;
    }

    private static bool IsOptionalHex(string? value)
    {
        if (string.IsNullOrEmpty(value)) return true;
        if (value.Length > 8) return false;
        foreach (var c in value)
            if (!Uri.IsHexDigit(c)) return false;
        return true;
    }

    // Formulas are only ever decoded by a restricted arithmetic evaluator (A..D, + - * / and parentheses).
    private static bool IsSafeFormula(string? formula)
    {
        if (string.IsNullOrWhiteSpace(formula) || formula.Length > 100) return false;
        foreach (var c in formula)
        {
            var allowed = (c >= 'A' && c <= 'D') || (c >= '0' && c <= '9')
                || c == '.' || c == '+' || c == '-' || c == '*' || c == '/' || c == '(' || c == ')' || c == ' ';
            if (!allowed) return false;
        }
        return true;
    }
}
